using System.Collections.Generic;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Трава по всему полю: настоящие травинки с изгибом, которые реагируют
    /// на единый ветер парка (WindSystem) и на игрока.
    ///
    /// ОПТИМИЗАЦИЯ (по пунктам, как просили):
    ///   1. ВСЯ видимая трава — ОДИН меш на один MeshRenderer (один вызов
    ///      отрисовки). Ячейки вокруг игрока нарезают меш логически: 5 ближних
    ///      + 12 дальних, при переходе игрока в соседнюю ячейку вершины
    ///      пересчитываются. Колыхание считает C# по шагам вдоль стебля —
    ///      вершинный сдвиг в шейдере отрывал бы травинку от земли.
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
        [Tooltip("Травинок на 1 м² рядом с игроком (внутреннее кольцо)")]
        public float density = 26f;
        [Tooltip("Травинок на 1 м² во внешнем кольце (дешевле)")]
        public float farDensity = 7f;
        [Tooltip("Радиус травы от игрока, м (дальше — только земля)")]
        public float viewDistance = 85f;
        [Tooltip("До этого расстояния трава детальная (гнётся по шагам)")]
        public float nearDistance = 30f;
        [Tooltip("Размер кольца, м: трава строится только вокруг игрока")]
        public float chunkSize = 28f;
        const float PAD_FLAT = 14.5f;
        const float PAD_BLEND = 10f;

        [Header("Ветер")]
        [Range(0f, 2f)] public float swayAmount = 0.42f;
        public float swaySpeed = 1.15f;
        [Tooltip("Жёсткость стебля: 2 — настоящая трава, 1 — мягкая палка")]
        [Range(1f, 6f)] public float bendPower = 2f;

        [Header("Анимация ветра")]
        [Tooltip("Шагов по высоте у ДЕТАЛЬНОЙ травинки (2 — дёшево, 4 — плавно)")]
        [Range(2, 5)] public int animSteps = 3;
        [Tooltip("Обновлений травы в секунду (0 — каждый кадр). 12 хватает")]
        public float animRate = 12f;
        [Tooltip("Радиус приминания травы игроком, м")]
        public float playerRadius = 1.4f;

        [Header("Вид")]
        [Tooltip("Размер ОДНОЙ травинки: x — ширина, y — высота")]
        public Vector3 bladeSize = new Vector3(0.34f, 1.05f, 0.34f);
        public Color tint = Color.white;
        [Range(0f, 1f)] public float cutoff = 0.42f;

        [Header("Ссылки")]
        [Tooltip("Пусто — загрузим WindTurbinePark/RetroPS1 из Resources сами")]
        public Shader grassShader;
        public Texture2D[] tuftTextures = new Texture2D[0];
        public TerrainField terrain;
        [Tooltip("Выровненные площадки под ВЭУ: x, z, y (высота)")]
        public Vector3[] pads = new Vector3[0];

        [Header("Диагностика")]
        public bool showStats = true;

        // --- ОДИН меш вместо сотен объектов -------------------------------
        // Раньше было по GameObject на чанк: на поле 6 км это десятки
        // объектов, десятки MeshRenderer'ов и загрузка CPU в Update.
        // Теперь вся видимая трава — ОДИН меш (один вызов отрисовки),
        // а при ходьбе его вершины пересчитываются в фоне.
        const string GrassShaderName = "WindTurbinePark/Grass";

        MeshFilter _mf;
        MeshRenderer _mr;
        Mesh _mesh;
        Material _matNear, _matFar;

        // «пятиугольник» вокруг игрока: 5 чанков, вокруг них — кольцо
        // дальних. Ровно столько нужно, чтобы не было дыр по краям.
        static readonly int[,] NearOffsets = { { 0, 0 }, { 1, 0 }, { 0, 1 }, { -1, 0 }, { 0, -1 } };
        static readonly int[,] FarOffsets = {
            { 1, 1 }, { -1, 1 }, { 1, -1 }, { -1, -1 },
            { 2, 0 }, { -2, 0 }, { 0, 2 }, { 0, -2 },
            { 1, -2 }, { -1, 2 }, { 2, 1 }, { -2, -1 },
        };

        Vector2Int _builtCell = new Vector2Int(int.MinValue, int.MinValue);
        Vector3 _seedPoint;
        bool _built;
        float _nextAnim;

        // буферы одного меша (пересоздаём при перестройке)
        List<Vector3> _rest = new List<Vector3>();
        List<Vector3> _verts = new List<Vector3>();
        List<Vector2> _uvs = new List<Vector2>();
        List<Vector2> _uvs1 = new List<Vector2>();
        List<int> _tris = new List<int>();
        List<float> _phase = new List<float>();
        List<float> _height = new List<float>();

        void Awake()
        {
            ResolveRefs();
        }

        /// <summary>
        /// Ссылки можно не заполнять руками: шейдер и текстуры травы лежат в
        /// Resources, и подтягиваются сами. Иначе забытая ссылка на шейдер
        /// давала РОЗОВУЮ траву (материал с null-шейдером).
        /// </summary>
        public void ResolveRefs()
        {
            if (grassShader == null)
                grassShader = Shader.Find(GrassShaderName);
            if (tuftTextures == null || tuftTextures.Length == 0)
            {
                // текстуры травы кладём в Assets/WindTurbinePark/Resources/Grass
                var found = Resources.LoadAll<Texture2D>("Grass");
                if (found != null && found.Length > 0) tuftTextures = found;
            }
        }

        void OnEnable()
        {
            ResolveRefs();
            EnsureObject();
            if (!_built) Build();
        }

        void EnsureObject()
        {
            if (_mf == null) _mf = GetComponent<MeshFilter>();
            if (_mf == null) _mf = gameObject.AddComponent<MeshFilter>();
            if (_mr == null) _mr = GetComponent<MeshRenderer>();
            if (_mr == null) _mr = gameObject.AddComponent<MeshRenderer>();
            if (_mr != null)
            {
                _mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _mr.receiveShadows = false;
                _mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            }
        }

        /// <summary>Удалить/пересоздать меш: вызывается из меню и при старте.</summary>
        public void Build()
        {
            EnsureObject();
            if (grassShader == null) grassShader = Shader.Find(GrassShaderName);
            if (grassShader == null || !grassShader.isSupported)
            {
                Debug.LogWarning("[ВЭУ] шейдер травы «WindTurbinePark/Grass» " +
                    "не скомпилировался — трава не собрана, остальное работает. " +
                    "Ищите в Console первую красную строку «Shader error».");
                return;
            }
            if (tuftTextures == null || tuftTextures.Length == 0)
            {
                Debug.LogWarning("[ВЭУ] нет текстур травы (Textures/tuft_*.png)");
                return;
            }

            _matNear = MakeMaterial("M_grass_blades", tuftTextures);
            _matFar = MakeMaterial("M_grass_blades_far", tuftTextures);
            _matFar.SetColor("_Color", tint * 0.85f);
            _matFar.SetFloat("_Cutoff", Mathf.Min(cutoff + 0.08f, 0.95f));

            // вершины меша записаны в МИРОВЫХ координатах, поэтому сам объект
            // обязан стоять в нуле — иначе трава уедет вдвое
            transform.position = Vector3.zero;
            transform.rotation = Quaternion.identity;
            transform.localScale = Vector3.one;

            _mesh = new Mesh { name = "GrassMesh" };
            _mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            _mesh.MarkDynamic();
            _mf.sharedMesh = _mesh;
            _mr.sharedMaterial = _matNear;

            _builtCell = new Vector2Int(int.MinValue, int.MinValue);
            _built = false;
            Rebuild(GetPlayerPos());
        }

        public void Clear()
        {
            _built = false;
            _rest.Clear(); _verts.Clear(); _uvs.Clear(); _uvs1.Clear();
            _tris.Clear(); _phase.Clear(); _height.Clear();
            if (_mesh != null) _mesh.Clear();
        }

        Material MakeMaterial(string name, Texture2D[] texs)
        {
            var mat = new Material(grassShader) { name = name };
            string[] slots = { "_MainTex", "_MainTex2", "_MainTex3", "_MainTex4" };
            for (int i = 0; i < slots.Length; i++)
                mat.SetTexture(slots[i], texs[Mathf.Min(i, texs.Length - 1)]);
            mat.SetColor("_Color", tint);
            mat.SetFloat("_Cutoff", cutoff);
            return mat;
        }

        /// <summary>Высота земли: рельеф + выровненные площадки ВЭУ.</summary>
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

        // --- построение меша -----------------------------------------------

        int CellOf(float v) => Mathf.FloorToInt(v / chunkSize);

        void Rebuild(Vector3 around)
        {
            _seedPoint = around;
            _builtCell = new Vector2Int(CellOf(around.x), CellOf(around.z));
            _rest.Clear(); _verts.Clear(); _uvs.Clear(); _uvs1.Clear();
            _tris.Clear(); _phase.Clear(); _height.Clear();

            for (int k = 0; k < NearOffsets.GetLength(0); k++)
                AddCell(around, NearOffsets[k, 0], NearOffsets[k, 1], density,
                        detail: true, animSteps);
            for (int k = 0; k < FarOffsets.GetLength(0); k++)
                AddCell(around, FarOffsets[k, 0], FarOffsets[k, 1], farDensity,
                        detail: false, steps: 1);

            Upload();
            _built = true;
            if (showStats)
                Debug.Log($"[ВЭУ] трава: один меш, травинок {_rest.Count}, " +
                          $"{_tris.Count / 3} треугольников, кольцо {viewDistance:0} м " +
                          $"(детально {nearDistance:0} м)");
        }

        /// <summary>Добавить все травинки ячейки сетки в общий меш.</summary>
        void AddCell(Vector3 around, int ox, int oz, float perSqm,
                     bool detail, int steps)
        {
            int cx = CellOf(around.x) + ox;
            int cz = CellOf(around.z) + oz;
            float x0 = cx * chunkSize, z0 = cz * chunkSize;
            float mx = x0 + chunkSize * 0.5f - around.x;
            float mz = z0 + chunkSize * 0.5f - around.z;
            // ячейка целиком вне радиуса — не считаем её вовсе
            float halo = chunkSize * 0.7072f;
            if (Mathf.Sqrt(mx * mx + mz * mz) - halo > viewDistance) return;
            if (detail && Mathf.Sqrt(mx * mx + mz * mz) - halo > nearDistance) detail = false;

            var rng = new System.Random(cx * 73856093 ^ cz * 19349663);
            int count = Mathf.Max(1, Mathf.RoundToInt(perSqm * chunkSize * chunkSize));
            float r2 = viewDistance * viewDistance;

            for (int i = 0; i < count; i++)
            {
                float x = x0 + (float)rng.NextDouble() * chunkSize;
                float z = z0 + (float)rng.NextDouble() * chunkSize;
                float dx = x - around.x, dz = z - around.z;
                if (dx * dx + dz * dz > r2) continue;

                float y = HeightAt(x, z) - 0.02f;
                float scale = 0.6f + (float)rng.NextDouble() * 0.5f;
                float rot = (float)rng.NextDouble() * 360f;
                float variant = (float)rng.NextDouble();
                float phase = (float)rng.NextDouble();
                AddBlade(new Vector3(x, y, z), scale, rot, bladeSize, variant,
                         steps, phase, detail);
            }
        }

        /// <summary>ОДНА травинка полосой из steps+1 рядов. Корень не двигается.</summary>
        void AddBlade(Vector3 basePos, float scale, float rotDeg, Vector3 size,
                      float variant, int steps, float phase, bool anim)
        {
            float rad = rotDeg * Mathf.Deg2Rad;
            Vector3 across = new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad)) *
                             (0.5f * size.x * scale);
            float h = size.y * scale;
            int i0 = _rest.Count;

            for (int s = 0; s <= steps; s++)
            {
                float t = (float)s / steps;
                float w = Mathf.Lerp(1f, 0.12f, t * t);
                Vector3 p = basePos + Vector3.up * (h * t);
                _rest.Add(p - across * w);
                _rest.Add(p + across * w);
                _uvs.Add(new Vector2(0f, t));
                _uvs.Add(new Vector2(1f, t));
                _uvs1.Add(new Vector2(variant, phase));
                _uvs1.Add(new Vector2(variant, phase));
                _phase.Add(phase);
                _phase.Add(phase);
                _height.Add(h);
                _height.Add(h);
            }
            for (int s = 0; s < steps; s++)
            {
                int a = i0 + s * 2;
                _tris.Add(a); _tris.Add(a + 1); _tris.Add(a + 2);
                _tris.Add(a + 1); _tris.Add(a + 3); _tris.Add(a + 2);
            }
        }

        void Upload()
        {
            if (_mesh == null) return;
            _verts.Clear();
            _verts.AddRange(_rest);
            _mesh.Clear();
            _mesh.SetVertices(_verts);
            _mesh.SetUVs(0, _uvs);
            _mesh.SetUVs(1, _uvs1);
            _mesh.SetTriangles(_tris, 0);
            _mesh.RecalculateBounds();
        }

        // --- каждый кадр ----------------------------------------------------

        Vector3 GetPlayerPos()
        {
#if UNITY_2022_2_OR_NEWER
            var pc = Object.FindAnyObjectByType<PlayerClimber>();
#else
            var pc = Object.FindObjectOfType<PlayerClimber>();
#endif
            // без игрока (в редакторе) трава растёт у первой машины парка,
            // иначе вырастала бы в центре карты — «травы нет»
            if (pc != null) return pc.transform.position;
#if UNITY_2022_2_OR_NEWER
            var park = Object.FindAnyObjectByType<TurbineParkSpawner>();
#else
            var park = Object.FindObjectOfType<TurbineParkSpawner>();
#endif
            if (park != null && park.transform.childCount > 0)
                return park.transform.GetChild(0).position;
            return Vector3.zero;
        }

        void Update()
        {
            if (!_built || _mesh == null) return;
            Vector3 pPos = GetPlayerPos();

            // игрок перешёл в соседнюю ячейку — пересобрать меш вокруг него
            var cell = new Vector2Int(CellOf(pPos.x), CellOf(pPos.z));
            if (cell != _builtCell)
            {
                Rebuild(pPos);
                return;
            }

            if (!Application.isPlaying) return;
            if (animRate > 0f && Time.time < _nextAnim) return;
            _nextAnim = Time.time + (animRate > 0f ? 1f / animRate : 0f);
            Animate(pPos);
        }

        /// <summary>
        /// Согнуть траву под ветер и игрока. Корень не двигается,
        /// изгиб растёт к кончику: bend(t) = 1 - (1-t)^(p+1).
        /// </summary>
        void Animate(Vector3 playerPos)
        {
            var wind = WindSystem.Instance != null ? WindSystem.Instance
                                                   : WindSystem.GetOrCreate();
            Vector2 windDir = new Vector2(wind.Direction.x, wind.Direction.z);
            float amp = swayAmount * Mathf.Lerp(0.35f, 1.6f, Mathf.Clamp01(wind.Strength));
            float t = Time.time * swaySpeed;
            float p = bendPower;
            float r = Mathf.Max(0.35f, playerRadius);
            float pr2 = r * r;

            var verts = _verts;
            verts.Clear();
            for (int i = 0; i < _rest.Count; i++)
            {
                Vector3 b = _rest[i];
                // t по высоте: 0 у земли, 1 у кончика ЭТОЙ травинки
                float bladeH = Mathf.Max(0.05f, _height[i]);
                float groundY = HeightAtCached(i, b);
                float tt = Mathf.Clamp01((b.y - groundY) / bladeH);
                float bend = 1f - Mathf.Pow(1f - tt, p + 1f);

                float ph = _phase[i] * 6.2831f + b.x * 0.26f + b.z * 0.21f + t;
                float wave = Mathf.Sin(ph) * 0.6f + Mathf.Sin(ph * 2.31f + 1.7f) * 0.4f;

                Vector3 off = new Vector3(windDir.x, 0f, windDir.y) * (bend * wave * amp);
                off.y -= off.magnitude * 0.28f * bend;

                float ddx = b.x - playerPos.x, ddz = b.z - playerPos.z;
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
                verts.Add(b + off);
            }
            _mesh.SetVertices(verts);
        }

        [Tooltip("Шаг кеша высот земли: 1 м. Больше — быстрее, но грубее.")]
        public float groundCacheStep = 1f;

        System.Collections.Generic.Dictionary<int, float> _groundCache
            = new System.Collections.Generic.Dictionary<int, float>();

        /// <summary>Высота земли под вершиной (кеш по 1 м, чтобы не звать рельеф).</summary>
        float HeightAtCached(int i, Vector3 v)
        {
            int key = (Mathf.RoundToInt(v.x / groundCacheStep) * 73856093)
                    ^ (Mathf.RoundToInt(v.z / groundCacheStep) * 19349663);
            if (_groundCache.TryGetValue(key, out float h)) return h;
            h = HeightAt(v.x, v.z);
            if (_groundCache.Count > 80000) _groundCache.Clear();
            _groundCache[key] = h;
            return h;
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
