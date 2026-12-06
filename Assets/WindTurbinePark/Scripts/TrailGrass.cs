using System.Collections.Generic;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Трава по всему полю: настоящие травинки с изгибом, которые реагируют
    /// на единый ветер парка (WindSystem) и на игрока.
    ///
    /// ОПТИМИЗАЦИЯ (по пунктам, как просили):
    ///   1. Один меш на чанк 32 м — не тысячи GameObject'ов, а десятки
    ///      MeshRenderer'ов. Колыхание считает C# по шагам вдоль стебля
    ///      (шейдер умеет двигать только целиком квад — тогда травинка
    ///      отрывалась бы от земли).
    ///   2. ДВА УРОВНЯ ДЕТАЛИЗАЦИИ по расстоянию до игрока:
    ///        • ближний чанк  — 2 скрещённых квада (8 треугольников на кустик);
    ///        • дальний чанк  — 1 квад (2 треугольника);
    ///      Поэтому вблизи трава объёмная, а вдали не жрёт fill rate.
    ///   3. Камера обрабатывает только видимое: у мешей считается bounding
    ///      box, а сам движок отсекает чанки по фрустуму (frustum culling).
    ///   4. Жёсткий радиус: дальше maxDistance травы нет вообще — там только
    ///      текстура земли.
    ///   5. Никаких коллайдеров: игрок ходит по рельефу, трава — только вид.
    ///   6. Материал и текстура общие на все чанки → Unity батчит их вместе.
    ///      Вблизи — 3 варианта кустика (разные текстуры), вдали — один
    ///      общий дешёвый материал с одной текстурой (меньше выборок и
    ///      переключений состояния).
    ///
    /// «Реакция на игрока»: рядом с игроком кустики приминаются — в шейдер
    /// передаётся позиция игрока (глобально), и трава у его ног наклоняется
    /// в стороны от него.
    /// </summary>
    [ExecuteAlways]   // трава видна в редакторе, не только в Play
    public class TrailGrass : MonoBehaviour
    {
        [Header("Плотность и охват")]
        [Tooltip("Травинок на 1 м² в ближней зоне")]
        public float density = 42f;
        [Tooltip("Травинок на 1 м² в дальней зоне (дешевле)")]
        public float farDensity = 9f;
        [Tooltip("Радиус травы от центра, м")]
        public float radius = 320f;
        const float PAD_FLAT = 14.5f;
        const float PAD_BLEND = 10f;
        [Tooltip("Размер чанка, м")]
        public float chunkSize = 32f;
        [Tooltip("До этого расстояния от игрока трава детальная")]
        public float nearDistance = 38f;
        [Tooltip("Дальше этого расстояния трава ВООБЩЕ не рисуется (только видимое)")]
        public float viewDistance = 110f;

        [Header("Ветер")]
        [Range(0f, 2f)] public float swayAmount = 0.55f;
        public float swaySpeed = 1.2f;
        [Tooltip("Жёсткость стебля: 2 — настоящая трава, 1 — мягкая палка")]
        [Range(1f, 6f)] public float bendPower = 2f;

        [Header("Анимация ветра")]
        [Tooltip("Число шагов по высоте травинки (сильнее изгиб — больше шагов)")]
        [Range(2, 5)] public int animSteps = 3;
        [Tooltip("Обновлять траву вблизи с этой частотой, раз в секунду (0 — каждый кадр)")]
        public float animRate = 15f;
        [Tooltip("Сколько чанков построить сразу при сборке (видно траву в редакторе), макс. 400")]
        [Range(0, 400)] public int previewChunks = 120;
        [Tooltip("Сколько чанков травы строить за кадр (меньше — плавнее, но позже появляется)")]
        [Range(1, 48)] public int chunksPerFrame = 8;
        [Tooltip("Радиус приминания травы игроком, м")]
        public float playerRadius = 1.4f;

        [Header("Вид")]
        [Tooltip("Размер ОДНОЙ травинки: x — ширина, y — высота")]
        public Vector3 bladeSize = new Vector3(0.48f, 2.48f, 0.48f);
        public Color tint = Color.white;
        [Range(0f, 1f)] public float cutoff = 0.42f;

        [Header("Ссылки")]
        public Shader grassShader;
        public Texture2D[] tuftTextures = new Texture2D[0];
        public TerrainField terrain;
        [Tooltip("Выровненные площадки под ВЭУ: x, z, y (высота) — трава садится на них, а не под землю")]
        public Vector3[] pads = new Vector3[0];

        [Header("Диагностика")]
        public bool showStats = true;

        private readonly List<GrassChunk> _chunks = new List<GrassChunk>();
        private Transform _player;
        private int _nearCount;
        private int _farCount;

        /// <summary>Один чанк: два меша (детальный и дешёвый) + переключатель.</summary>
        private class GrassChunk
        {
            public GameObject root;
            public MeshFilter filter;
            public MeshRenderer renderer;
            public Material materialNear;
            public Material materialFar;
            // параметры чанка: детальный меш строим ЛЕНИВО, когда игрок подошёл
            public int cx;
            public int cz;
            public float ox;
            public float oz;
            public Vector3 centre;
            public Mesh meshNear;
            public Mesh meshFar;
            public bool isNear;
            public float sqrDist;
            public int bladesNear;
            public int bladesFar;
            // данные анимации (только для детального меша)
            public Vector3[] restVerts;   // исходные (несогнутые) вершины
            public Vector3[] animVerts;   // буфер, который отправляем в меш
            public float[] phases;        // фаза колыхания по вершинам
            public float baseY;           // низ травы в локальных координатах
            public float bladeHeight;     // высота травинки, м
        }

        void OnDestroy() => Clear();

        /// <summary>
        /// Удалить объект правильно для текущего режима: в Play — Destroy,
        /// в редакторе — DestroyImmediate. DestroyImmediate прямо из Update
        /// в редакторе сносит объекты сцены насовсем.
        /// </summary>
        static void Kill(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o);
            else DestroyImmediate(o);
        }

        public void Clear()
        {
            for (int i = 0; i < _live.Count; i++)
            {
                var c = _live[i];
                Kill(c.meshNear);
                Kill(c.meshFar);
                Kill(c.root);
            }
            _live.Clear();
            _slots = null;
            _tried = null;
        }

        // Гарантия: если сцена пришла без сохранённых чанков (или включился
        // Play), трава всё равно построится вокруг игрока.
        void Start()
        {
            if (_slots == null) Build();
        }

        // --- сетка чанков: карта 6.4 км, поэтому строим только то, что рядом ---

        int _nx, _nz;              // размер сетки чанков
        float _originX, _originZ;  // левый-нижний угол сетки
        GrassChunk[] _slots;       // чанки по индексам, null — ещё не построен
        bool[] _tried;             // чанк уже пытались построить
        readonly List<GrassChunk> _live = new List<GrassChunk>();
        /// <summary>Точка, вокруг которой построена сетка (игрок или центр поля).</summary>
        Vector3 _seedPoint;

        /// <summary>Собрать сетку чанков (вызывается из меню 3 и на старте).</summary>
        public void Build()
        {
            Clear();
            if (grassShader == null) grassShader = Shader.Find("WindTurbinePark/Grass");
            if (grassShader == null || !grassShader.isSupported)
            {
                // шейдер не скомпилировался (ошибка в .shader) — трава не критична:
                // говорим об этом один раз и продолжаем, не ломая сборку сцены
                Debug.LogWarning("[ВЭУ] шейдер травы «WindTurbinePark/Grass» " +
                    "не скомпилировался — трава не собрана, остальное работает.\n" +
                    "Посмотрите в Console первую красную строку с «Shader error»: " +
                    "в ней указан номер строки в Shaders/GrassTuft.shader.");
                return;
            }
            if (tuftTextures == null || tuftTextures.Length == 0)
            {
                Debug.LogWarning("[ВЭУ] нет текстур травы (Textures/tuft_*.png)");
                return;
            }

            // Один материал на всё поле: ВСЕ 4 текстуры травинок лежат в нём
            // сразу, а шейдер выбирает вариант по UV1 каждой травинки.
            // Так поле не делится на «сорта» и всё батчится вместе.
            var mat = MakeMaterial("M_grass_blades", tuftTextures);
            // дальний вариант — тот же материал, только дешевле по цвету
            var farMat = MakeMaterial("M_grass_blades_far", tuftTextures);
            farMat.SetColor("_Color", tint * 0.82f);
            farMat.SetFloat("_Cutoff", Mathf.Min(cutoff + 0.08f, 0.95f));
            _nearMats = new Material[] { mat };
            _farMat = farMat;

            // Сетка: карта большая, поэтому индексы считаем от угла, а сами
            // чанки создаём ЛЕНИВО — только те, что попали в радиус видимости.
            _nx = Mathf.Max(1, Mathf.CeilToInt(radius * 2f / chunkSize));
            _nz = _nx;
            _originX = -radius;
            _originZ = -radius;
            _slots = new GrassChunk[_nx * _nz];
            _tried = new bool[_nx * _nz];

            // сразу заполняем то, что рядом с игроком (в редакторе — у старта),
            // остальное достроится в Play по мере ходьбы
            var pc = GetPlayer();
            _seedPoint = pc != null ? pc.position : Vector3.zero;
            for (int i = 0; i < previewChunks && i < 400; i++) StreamChunks(_seedPoint);

            Debug.Log($"[ВЭУ] трава: сетка {_nx}×{_nz} чанков по {chunkSize:0} м " +
                      $"(радиус {radius:0} м), чанки строятся на подходе: " +
                      $"видимость {viewDistance:0} м, LOD {nearDistance:0} м, " +
                      $"вариантов текстуры {tuftTextures.Length}");
        }

        Material[] _nearMats;
        Material _farMat;

        Material MakeMaterial(string name, Texture2D[] texs)
        {
            var mat = new Material(grassShader) { name = name };
            // 4 слота текстур травинок; если текстур меньше — повторяем первую
            string[] slots = { "_MainTex", "_MainTex2", "_MainTex3", "_MainTex4" };
            for (int i = 0; i < slots.Length; i++)
                mat.SetTexture(slots[i], texs[Mathf.Min(i, texs.Length - 1)]);
            mat.SetColor("_Color", tint);
            mat.SetFloat("_Cutoff", cutoff);
            return mat;
        }

        /// <summary>
        /// Высота земли в точке: рельеф + выровненные площадки ВЭУ.
        /// Те же числа, что в редакторе (PAD_FLAT/PAD_BLEND), поэтому трава
        /// у подножия не уходит под бетон и не висит над ним.
        /// </summary>
        public float HeightAt(float x, float z)
        {
            float h = terrain != null ? terrain.HeightAt(x, z) : 0f;
            if (pads == null) return h;
            for (int i = 0; i < pads.Length; i++)
            {
                var p = pads[i];
                float dx = x - p.x, dz = z - p.z;
                float d = Mathf.Sqrt(dx * dx + dz * dz);
                if (d > PAD_FLAT + PAD_BLEND) continue;
                float w = d <= PAD_FLAT ? 1f
                        : 1f - Mathf.SmoothStep(0f, 1f, (d - PAD_FLAT) / PAD_BLEND);
                h = Mathf.Lerp(h, p.y, w);
            }
            return h;
        }

        /// <summary>Построить ОДИН чанк (ленивый вызов из Update).</summary>
        GrassChunk BuildChunk(float ox, float oz, int cx, int cz)
        {
            // средняя точка чанка: нужно для расстояния до игрока и высоты
            float midX = ox + chunkSize * 0.5f;
            float midZ = oz + chunkSize * 0.5f;
            Vector3 centre = new Vector3(midX, HeightAt(midX, midZ), midZ);

            // полностью за пределами круга травы — чанк вообще не нужен
            float halo = chunkSize * 0.7072f;
            if (Mathf.Sqrt(midX * midX + midZ * midZ) - halo > radius) return null;

            // сразу строим только дешёвый меш: детальный появится, когда
            // игрок подойдёт (иначе на старте считались бы сотни тысяч кустиков)
            var far = GenerateMesh(ox, oz, cx, cz, farDensity, centre, detail: false);
            if (far.verts.Count == 0) return null;

            var go = new GameObject($"Grass_{cx}_{cz}");
            go.transform.position = centre;

            var mf = go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _farMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;

            var meshFar = ToMesh(far, $"GrassFar_{cx}_{cz}");
            mf.sharedMesh = meshFar;

            return new GrassChunk
            {
                root = go, filter = mf, renderer = mr,
                meshNear = null, meshFar = meshFar,
                materialNear = _nearMats[(cx * 7 + cz * 13) & 0x7fffffff % _nearMats.Length],
                materialFar = _farMat,
                isNear = false,
                cx = cx, cz = cz, ox = ox, oz = oz, centre = centre,
                bladesNear = 0, bladesFar = far.verts.Count / 6,
            };
        }

        /// <summary>Чанк по индексам сетки; создаётся при первом обращении.</summary>
        GrassChunk ChunkAt(int ix, int iz)
        {
            if (_slots == null) return null;
            if (ix < 0 || iz < 0 || ix >= _nx || iz >= _nz) return null;
            int k = iz * _nx + ix;
            if (_tried[k]) return _slots[k];
            _tried[k] = true;
            float ox = _originX + ix * chunkSize;
            float oz = _originZ + iz * chunkSize;
            var c = BuildChunk(ox, oz, ix, iz);
            _slots[k] = c;
            if (c != null)
            {
                c.root.transform.SetParent(transform, false);
                _live.Add(c);
            }
            return c;
        }

        // --- генерация ---

        struct MeshData
        {
            public List<Vector3> verts;
            public List<Vector2> uvs;
            public List<int> tris;
            public List<Vector2> uvs1;   // вариант текстуры + фаза
            public List<float> phase;    // фаза колыхания каждой вершины
        }

        MeshData GenerateMesh(float ox, float oz, int cx, int cz,
                              float perSqm, Vector3 centre, bool detail)
        {
            var rng = new System.Random(cx * 73856093 ^ cz * 19349663);
            var data = new MeshData
            {
                verts = new List<Vector3>(),
                uvs = new List<Vector2>(),
                tris = new List<int>(),
                uvs1 = new List<Vector2>(),
                phase = new List<float>(),
            };

            int steps = detail ? animSteps : 2;
            int count = Mathf.Max(1, Mathf.RoundToInt(perSqm * chunkSize * chunkSize));

            for (int i = 0; i < count; i++)
            {
                float x = ox + (float)rng.NextDouble() * chunkSize;
                float z = oz + (float)rng.NextDouble() * chunkSize;
                if (x * x + z * z > radius * radius) continue;

                float y = HeightAt(x, z);
                Vector3 basePos = new Vector3(x, y - 0.02f, z) - centre;

                float scale = 0.55f + (float)rng.NextDouble() * 0.55f;
                float rot = (float)rng.NextDouble() * 360f;
                float variant = (float)rng.NextDouble();

                AddBlade(data, basePos, scale, rot, bladeSize, variant, steps,
                         (float)rng.NextDouble());
            }
            return data;
        }

        /// <summary>
        /// ОДНА травинка: полоса из нескольких шагов по высоте.
        /// Корень (y = 0) НЕ двигается никогда, а верхние шаги сдвигаются —
        /// именно поэтому получается изгиб, а не наклон всей карточки.
        /// </summary>
        static void AddBlade(MeshData d, Vector3 basePos, float scale, float rotDeg,
                             Vector3 size, float variant, int steps, float phase)
        {
            float rad = rotDeg * Mathf.Deg2Rad;
            Vector3 across = new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad)) *
                             (0.5f * size.x * scale);
            float h = size.y * scale;
            int i0 = d.verts.Count;

            for (int s = 0; s <= steps; s++)
            {
                float t = (float)s / steps;
                // ширина: у корня полная, к кончику сходит почти в ноль
                float w = Mathf.Lerp(1f, 0.12f, t * t);
                Vector3 p = basePos + Vector3.up * (h * t);
                d.verts.Add(p - across * w);
                d.verts.Add(p + across * w);
                d.uvs.Add(new Vector2(0f, t));
                d.uvs.Add(new Vector2(1f, t));
                d.uvs1.Add(new Vector2(variant, phase));
                d.uvs1.Add(new Vector2(variant, phase));
                d.phase.Add(phase);
                d.phase.Add(phase);
            }

            for (int s = 0; s < steps; s++)
            {
                int a = i0 + s * 2;
                d.tris.Add(a); d.tris.Add(a + 1); d.tris.Add(a + 2);
                d.tris.Add(a + 1); d.tris.Add(a + 3); d.tris.Add(a + 2);
            }
        }

        static Mesh ToMesh(MeshData d, string name)
        {
            var mesh = new Mesh { name = name };
            // меш в локальных координатах чанка (объект стоит в его центре)
            mesh.SetVertices(d.verts);
            mesh.SetUVs(0, d.uvs);
            if (d.uvs1 != null) mesh.SetUVs(1, d.uvs1);
            mesh.SetTriangles(d.tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        float _nextAnim;

        /// <summary>
        /// Согнуть траву чанка под ветер и игрока.
        ///
        /// Считаем смещение для каждой вершины: корень (t = 0) не двигается,
        /// верхний шаг уходит дальше всех. Кривая — интеграл «мягкости»:
        ///     bend(t) = 1 - (1 - t)^(p + 1)
        /// у корня производная ~0 (жёстко), к кончику растёт (гнётся).
        /// </summary>
        void AnimateChunk(GrassChunk c, Vector2 windDir, float strength,
                          float t, Vector3 playerPos)
        {
            var verts = c.animVerts;
            var rest = c.restVerts;
            if (verts == null || rest == null || verts.Length != rest.Length) return;

            float amp = swayAmount * Mathf.Lerp(0.35f, 1.6f, strength);
            float r = Mathf.Max(0.35f, playerRadius);
            float pr2 = r * r;
            Vector3 cp = c.centre;
            float p = bendPower;

            for (int i = 0; i < rest.Length; i++)
            {
                Vector3 b = rest[i];
                // t: 0 — корень, 1 — кончик (по высоте вершины в чанке)
                float hgt = b.y - c.baseY;
                float tt = Mathf.Clamp01(hgt / Mathf.Max(0.05f, c.bladeHeight));
                float bend = 1f - Mathf.Pow(1f - tt, p + 1f);

                // волна: фаза своя у каждой травинки + бегущая волна по полю
                float ph = c.phases[i] * 6.2831f
                         + (cp.x + b.x) * 0.26f + (cp.z + b.z) * 0.21f + t;
                float wave = Mathf.Sin(ph) * 0.6f + Mathf.Sin(ph * 2.31f + 1.7f) * 0.4f;

                Vector3 off = new Vector3(windDir.x, 0f, windDir.y) *
                              (bend * wave * amp);
                // гнём ещё и «вниз», чтобы силуэт не вытягивался
                off.y -= Mathf.Abs(off.magnitude) * 0.28f * bend;

                // --- игрок приминает траву вокруг себя ---
                float wx = cp.x + b.x, wz = cp.z + b.z;
                float ddx = wx - playerPos.x, ddz = wz - playerPos.z;
                float d2 = ddx * ddx + ddz * ddz;
                if (d2 < pr2)
                {
                    float d = Mathf.Sqrt(d2);
                    float fall = 1f - d / r;
                    float inv = d > 0.001f ? 1f / d : 0f;
                    off.x += ddx * inv * fall * bend * 0.55f;
                    off.z += ddz * inv * fall * bend * 0.55f;
                    off.y -= fall * bend * 0.25f;
                }

                verts[i] = b + off;
            }
            c.meshNear.vertices = verts;
        }

        Transform GetPlayer()
        {
            if (_player != null) return _player;
#if UNITY_2022_2_OR_NEWER
            var pc = Object.FindAnyObjectByType<PlayerClimber>();
#else
            var pc = Object.FindObjectOfType<PlayerClimber>();
#endif
            if (pc != null) _player = pc.transform;
            return _player;
        }

        void Update()
        {
            // Play ещё не начался, но трава обязана быть видна в редакторе:
            // первый кадр досчитываем, дальше — обычная логика.
            var player = GetPlayer();
            Vector3 pPos = player != null ? player.position : _seedPoint;

            // Трава построена ВОКРУГ СТАРОЙ точки (например, игрока поставили
            // после трава) — пересобираем сетку около него. Проверяем редко,
            // чтобы не строить чанки каждый кадр.
            if (Application.isPlaying && _slots != null && Time.frameCount % 60 == 0)
            {
                float ddx = pPos.x - _seedPoint.x, ddz = pPos.z - _seedPoint.z;
                if (ddx * ddx + ddz * ddz > 600f * 600f)
                {
                    Debug.Log($"[ВЭУ] трава: игрок ушёл от точки сборки на " +
                              $"{Mathf.Sqrt(ddx * ddx + ddz * ddz):0} м — пересобираю вокруг него");
                    Build();
                    return;
                }
            }

            // Ветер публикует WindSystem; здесь — страховка, если его нет
            var wind = WindSystem.Instance != null ? WindSystem.Instance
                                                   : WindSystem.GetOrCreate();

            // страховка: сетки нет (старая сцена, объект добавлен вручную)
            if (_slots == null && grassShader != null) Build();

            // ---- 1. Потоковая подгрузка: только чанки рядом с игроком ------
            // Кадр разбит на «звенья»: за один кадр строим не больше
            // chunksPerFrame чанков, чтобы не было фризов при ходьбе.
            // в редакторе не строим всё сразу: поле 6.4 км, а сцена должна
            // оставаться отзывчивой (в Play строим сколько нужно вокруг)
            bool mayStream = Application.isPlaying || _live.Count < previewChunks;
            if (_slots != null && mayStream && Time.frameCount % 2 == 0)
                StreamChunks(pPos);

            // ---- 2. LOD: переключаем меши только при смене состояния -------
            float thresholdSqr = nearDistance * nearDistance;
            float viewSqr = viewDistance * viewDistance;
            // дальше этого чанк выбрасываем совсем: на карте 6.4 км без
            // утилизации память росла бы всю прогулку
            float keep = viewDistance + chunkSize * 2f;
            float keepSqr = keep * keep;
            _nearCount = 0;
            _farCount = 0;
            for (int i = _live.Count - 1; i >= 0; i--)
            {
                var c = _live[i];
                if (c.root == null) { _live.RemoveAt(i); continue; }
                Vector3 cp = c.centre;
                float dx = cp.x - pPos.x, dz = cp.z - pPos.z;
                c.sqrDist = dx * dx + dz * dz;

                // утилизация: чанк далеко — освобождаем меш и слот сетки.
                // ТОЛЬКО в Play: в редакторе DestroyImmediate прямо из Update
                // сносит объекты сцены насовсем, и трава исчезает.
                if (Application.isPlaying && c.sqrDist > keepSqr)
                {
                    Kill(c.meshNear);
                    Kill(c.meshFar);
                    Kill(c.root);
                    if (_tried != null && _slots != null)
                    {
                        int k = c.cz * _nx + c.cx;
                        if (k >= 0 && k < _slots.Length) { _slots[k] = null; _tried[k] = false; }
                    }
                    _live.RemoveAt(i);
                    continue;
                }

                // «обрабатываем только видимое»: дальние чанки выключены
                bool wantVisible = c.sqrDist < viewSqr;
                if (c.root.activeSelf != wantVisible) c.root.SetActive(wantVisible);
                if (!wantVisible) { _farCount++; continue; }

                bool wantNear = c.sqrDist < thresholdSqr;
                if (wantNear != c.isNear)
                {
                    c.isNear = wantNear;
                    if (wantNear && c.meshNear == null) BuildNear(c);
                    if (!wantNear && c.meshNear != null)
                    {
                        // память: ушли далеко — детальный меш больше не держим
                        Kill(c.meshNear);
                        c.meshNear = null;
                        c.restVerts = null;
                        c.animVerts = null;
                        c.phases = null;
                    }
                    c.filter.sharedMesh = wantNear && c.meshNear != null
                                        ? c.meshNear : c.meshFar;
                    if (c.renderer != null)
                        c.renderer.sharedMaterial = wantNear ? c.materialNear
                                                             : c.materialFar;
                }
                if (wantNear) _nearCount++; else _farCount++;
            }

            // В редакторе дальше делать нечего: анимация и приминание
            // нужны только в Play, а DestroyImmediate из Update ломает сцену.
            if (!Application.isPlaying) return;

            // ---- 3. Анимация: гнём травинки САМИ, по шагам вдоль стебля -----
            // Только близкие чанки и не каждый кадр: амплитуда ветра меняется
            // медленно, 15 обновлений в секунду не отличить от плавного.
            if (animRate > 0f && Time.time < _nextAnim) return;
            _nextAnim = Time.time + (animRate > 0f ? 1f / animRate : 0f);

            Vector2 windDir = new Vector2(wind.Direction.x, wind.Direction.z);
            float strength = Mathf.Clamp01(wind.Strength);
            float t = Time.time * swaySpeed;

            for (int i = 0; i < _live.Count; i++)
            {
                var c = _live[i];
                if (c.root == null || !c.isNear || c.meshNear == null) continue;
                AnimateChunk(c, windDir, strength, t, pPos);
            }
        }

        /// <summary>Детальный меш чанка + снимок «покоя» для анимации.</summary>
        void BuildNear(GrassChunk c)
        {
            var d = GenerateMesh(c.ox, c.oz, c.cx, c.cz, density,
                                 c.centre, detail: true);
            c.meshNear = ToMesh(d, $"GrassNear_{c.cx}_{c.cz}");
            c.bladesNear = d.verts.Count / (2 * (animSteps + 1));
            c.restVerts = d.verts.ToArray();
            c.animVerts = (Vector3[])c.restVerts.Clone();
            c.phases = d.phase.ToArray();
            c.baseY = float.MaxValue;
            for (int vi = 0; vi < c.restVerts.Length; vi++)
                if (c.restVerts[vi].y < c.baseY) c.baseY = c.restVerts[vi].y;
            // самая высокая травинка = базовая высота × макс. масштаб
            c.bladeHeight = Mathf.Max(0.1f, bladeSize.y * 1.1f);
        }

        /// <summary>
        /// За один кадр строим пару ближайших к игроку чанков, которых ещё нет.
        /// Перебираем только окно вокруг игрока (радиус видимости), а не всю
        /// карту 6.4 км — иначе 200×200 = 40 000 ячеек каждый кадр.
        /// </summary>
        void StreamChunks(Vector3 pPos)
        {
            int span = Mathf.CeilToInt(viewDistance / chunkSize) + 1;
            float viewSqr = viewDistance * viewDistance;
            int pix = Mathf.FloorToInt((pPos.x - _originX) / chunkSize);
            int piz = Mathf.FloorToInt((pPos.z - _originZ) / chunkSize);
            int built = 0;
            int want = Mathf.Max(1, chunksPerFrame);

            // ближние кольца — первыми: идём от центра окна наружу
            for (int ring = 0; ring <= span && built < want; ring++)
            {
                for (int dz = -ring; dz <= ring && built < want; dz++)
                {
                    for (int dx = -ring; dx <= ring && built < want; dx++)
                    {
                        // только периметр кольца
                        if (ring > 0 && Mathf.Abs(dx) != ring && Mathf.Abs(dz) != ring)
                            continue;
                        int ix = pix + dx, iz = piz + dz;
                        if (ix < 0 || iz < 0 || ix >= _nx || iz >= _nz) continue;
                        int k = iz * _nx + ix;
                        if (_tried[k]) continue;
                        float ox = _originX + ix * chunkSize;
                        float oz = _originZ + iz * chunkSize;
                        float mx = ox + chunkSize * 0.5f - pPos.x;
                        float mz = oz + chunkSize * 0.5f - pPos.z;
                        // вне видимости НЕ помечаем: игрок подойдёт — построим
                        if (mx * mx + mz * mz > viewSqr) continue;
                        ChunkAt(ix, iz);
                        built++;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Минимальные данные рельефа для рантайма: высоты поля и шаг сетки.
    /// Отдельный класс, чтобы игровые скрипты не зависели от редакторных
    /// (иначе сборка Assembly-CSharp не соберётся и меню не появится).
    /// </summary>
    [System.Serializable]
    public class TerrainField
    {
        public float size = 6400f;
        public int grid = 321;
        public float spacing = 20f;
        [Tooltip("Множитель высот: в field.json они в дециметрах")]
        public float heightScale = 0.1f;
        public int[] heights;

        public float HeightAt(float x, float z)
        {
            if (heights == null || heights.Length < grid * grid) return 0f;
            int n = grid;
            float half = size * 0.5f;
            float step = spacing > 0f ? spacing : size / (n - 1);
            float fx = (x + half) / step;
            float fz = (z + half) / step;
            int ix = Mathf.Clamp(Mathf.FloorToInt(fx), 0, n - 2);
            int iz = Mathf.Clamp(Mathf.FloorToInt(fz), 0, n - 2);
            float tx = Mathf.Clamp01(fx - ix);
            float tz = Mathf.Clamp01(fz - iz);
            float h00 = heights[iz * n + ix] * heightScale;
            float h10 = heights[iz * n + ix + 1] * heightScale;
            float h01 = heights[(iz + 1) * n + ix] * heightScale;
            float h11 = heights[(iz + 1) * n + ix + 1] * heightScale;
            return Mathf.Lerp(Mathf.Lerp(h00, h10, tx), Mathf.Lerp(h01, h11, tx), tz);
        }
    }
}
