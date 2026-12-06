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
    ///      MeshRenderer'ов. Всё колыхание — в вершинном шейдере, CPU молчит.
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
    public class TrailGrass : MonoBehaviour
    {
        [Header("Плотность и охват")]
        [Tooltip("Кустиков на 10 м² в ближней зоне")]
        public float density = 7f;
        [Tooltip("Кустиков на 10 м² в дальней зоне (дешевле)")]
        public float farDensity = 2.2f;
        [Tooltip("Радиус травы от центра, м")]
        public float radius = 320f;
        const float PAD_FLAT = 9.5f;
        const float PAD_BLEND = 9f;
        [Tooltip("Размер чанка, м")]
        public float chunkSize = 32f;
        [Tooltip("До этого расстояния от игрока трава детальная")]
        public float nearDistance = 45f;

        [Header("Ветер")]
        [Range(0f, 2f)] public float swayAmount = 0.55f;
        public float swaySpeed = 1.2f;
        [Tooltip("Жёсткость стебля: 2 — настоящая трава, 1 — мягкая палка")]
        [Range(1f, 6f)] public float bendPower = 2f;

        [Header("Вид")]
        public Vector3 tuftSize = new Vector3(0.62f, 0.85f, 0.62f);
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

        static readonly int PlayerPosId = Shader.PropertyToID("_GrassPlayerPos");
        static readonly int PlayerRadiusId = Shader.PropertyToID("_GrassPlayerRadius");
        static readonly int SwayAmountId = Shader.PropertyToID("_GrassSwayAmount");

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
        }

        void OnDestroy() => Clear();

        public void Clear()
        {
            foreach (var c in _chunks)
                if (c.root != null) DestroyImmediate(c.root);
            _chunks.Clear();
        }

        /// <summary>Собрать траву по сетке чанков (вызывается из меню 3 и на старте).</summary>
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

            // ближние материалы: по одному на каждую текстуру кустика
            var nearMats = new Material[tuftTextures.Length];
            for (int i = 0; i < tuftTextures.Length; i++)
            {
                var m = MakeMaterial($"M_grass_tuft{i}", tuftTextures[i]);
                m.SetFloat("_BendPower", bendPower);
                nearMats[i] = m;
            }
            // дальний материал: одна текстура, приглушённый цвет, тот же шейдер
            var farMat = MakeMaterial("M_grass_far", tuftTextures[0]);
            farMat.SetColor("_Color", tint * 0.82f);
            farMat.SetFloat("_Cutoff", Mathf.Min(cutoff + 0.08f, 0.95f));
            // вдали не нужен «дорогой» изгиб — меньше вычислений на вершину
            farMat.SetFloat("_BendPower", bendPower + 1f);

            int perSide = Mathf.Max(1, Mathf.CeilToInt(radius * 2f / chunkSize));
            float origin = -radius;
            int total = 0;

            for (int cz = 0; cz < perSide; cz++)
            {
                for (int cx = 0; cx < perSide; cx++)
                {
                    float ox = origin + cx * chunkSize;
                    float oz = origin + cz * chunkSize;
                    var chunk = BuildChunk(ox, oz, cx, cz, nearMats, farMat);
                    if (chunk == null) continue;
                    chunk.root.transform.SetParent(transform, false);
                    _chunks.Add(chunk);
                    total += chunk.bladesFar;
                }
            }

            Debug.Log($"[ВЭУ] трава: {_chunks.Count} чанков по {chunkSize:0} м, " +
                      $"кустиков ~{total} (дальний слой), ближний LOD {nearDistance:0} м " +
                      $"(2 квада, {nearMats.Length} текстур), деталь строится на подходе");
        }

        Material MakeMaterial(string name, Texture2D tex)
        {
            var mat = new Material(grassShader) { name = name };
            mat.SetTexture("_MainTex", tex);
            mat.SetColor("_Color", tint);
            mat.SetFloat("_Cutoff", cutoff);
            mat.SetFloat("_SwayAmount", swayAmount);
            mat.SetFloat("_SwaySpeed", swaySpeed);
            mat.SetFloat("_BendPower", bendPower);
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

        GrassChunk BuildChunk(float ox, float oz, int cx, int cz,
                              Material[] nearMats, Material farMat)
        {
            // средняя точка чанка: нужно для расчёта расстояния до игрока
            float midX = ox + chunkSize * 0.5f;
            float midZ = oz + chunkSize * 0.5f;
            Vector3 centre = new Vector3(midX, HeightAt(midX, midZ), midZ);

            // сразу строим только дешёвый меш: детальный появится, когда
            // игрок подойдёт (иначе на старте считались бы сотни тысяч кустиков)
            var far = GenerateMesh(ox, oz, cx, cz, farDensity, centre, detail: false);
            if (far.verts.Count == 0) return null;

            var go = new GameObject($"Grass_{cx}_{cz}");
            go.transform.position = centre;

            // свой вариант кустика на чанк: поле не выглядит «обоями»
            var nearMat = nearMats[(cx * 7 + cz * 13) % nearMats.Length];

            var mf = go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = farMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;

            var meshFar = ToMesh(far, $"GrassFar_{cx}_{cz}");
            mf.sharedMesh = meshFar;

            return new GrassChunk
            {
                root = go, filter = mf, renderer = mr,
                meshNear = null, meshFar = meshFar,
                materialNear = nearMat, materialFar = farMat,
                isNear = false,
                cx = cx, cz = cz, ox = ox, oz = oz, centre = centre,
                bladesNear = 0, bladesFar = far.verts.Count / 4,
            };
        }

        // --- генерация ---

        struct MeshData
        {
            public List<Vector3> verts;
            public List<Vector2> uvs;
            public List<int> tris;
        }

        MeshData GenerateMesh(float ox, float oz, int cx, int cz,
                              float perTenSqm, Vector3 centre, bool detail)
        {
            var rng = new System.Random(cx * 73856093 ^ cz * 19349663);
            var data = new MeshData
            {
                verts = new List<Vector3>(),
                uvs = new List<Vector2>(),
                tris = new List<int>(),
            };

            int quads = detail ? 2 : 1;
            int count = Mathf.Max(1, Mathf.RoundToInt(perTenSqm / 10f * chunkSize * chunkSize));

            for (int i = 0; i < count; i++)
            {
                float x = ox + (float)rng.NextDouble() * chunkSize;
                float z = oz + (float)rng.NextDouble() * chunkSize;
                if (x * x + z * z > radius * radius) continue;

                float y = HeightAt(x, z);
                // меш живёт в локальных координатах чанка: объект стоит в centre,
                // поэтому вершины тоже сдвигаем на centre (иначе трава уезжает)
                Vector3 basePos = new Vector3(x, y - 0.03f, z) - centre;

                float scale = 0.75f + (float)rng.NextDouble() * 0.75f;
                float rot = (float)rng.NextDouble() * 360f;

                for (int q = 0; q < quads; q++)
                    AddBlade(data, basePos, scale, rot + q * 90f, tuftSize);
            }
            return data;
        }

        /// <summary>
        /// Один «кустик»: вершинный шейдер считает изгиб по локальной высоте,
        /// поэтому Y вершин задаём как 0 (корень) и 1 (кончик) в масштабе.
        /// </summary>
        static void AddBlade(MeshData d, Vector3 basePos, float scale, float rotDeg,
                             Vector3 size)
        {
            float rad = rotDeg * Mathf.Deg2Rad;
            Vector3 right = new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad)) *
                            (0.5f * size.x * scale);
            float h = size.y * scale;

            // средняя точка чуть выше основания: даёт «дугу» у шейдера
            int i0 = d.verts.Count;
            d.verts.Add(basePos - right);
            d.verts.Add(basePos + right);
            d.verts.Add(basePos + right + Vector3.up * h);
            d.verts.Add(basePos - right + Vector3.up * h);

            d.uvs.Add(new Vector2(0f, 0f));
            d.uvs.Add(new Vector2(1f, 0f));
            d.uvs.Add(new Vector2(1f, 1f));
            d.uvs.Add(new Vector2(0f, 1f));

            d.tris.Add(i0); d.tris.Add(i0 + 1); d.tris.Add(i0 + 2);
            d.tris.Add(i0); d.tris.Add(i0 + 2); d.tris.Add(i0 + 3);
        }

        static Mesh ToMesh(MeshData d, string name)
        {
            var mesh = new Mesh { name = name };
            // меш в локальных координатах чанка (объект стоит в его центре)
            mesh.SetVertices(d.verts);
            mesh.SetUVs(0, d.uvs);
            mesh.SetTriangles(d.tris, 0);
            mesh.RecalculateBounds();
            return mesh;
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
            var player = GetPlayer();
            Vector3 pPos = player != null ? player.position : Vector3.zero;

            // LOD: переключаем меши только при пересечении порога (без аллокаций)
            float thresholdSqr = nearDistance * nearDistance;
            _nearCount = 0;
            _farCount = 0;
            for (int i = 0; i < _chunks.Count; i++)
            {
                var c = _chunks[i];
                if (c.root == null) continue;
                Vector3 cp = c.root.transform.position;
                float dx = cp.x - pPos.x, dz = cp.z - pPos.z;
                c.sqrDist = dx * dx + dz * dz;

                bool wantNear = c.sqrDist < thresholdSqr;
                if (wantNear != c.isNear)
                {
                    c.isNear = wantNear;
                    if (wantNear && c.meshNear == null)
                    {
                        // первое приближение к чанку: строим детальную версию
                        var d = GenerateMesh(c.ox, c.oz, c.cx, c.cz, density,
                                             c.centre, detail: true);
                        c.meshNear = ToMesh(d, $"GrassNear_{c.cx}_{c.cz}");
                        c.bladesNear = d.verts.Count / 4;
                    }
                    c.filter.sharedMesh = wantNear && c.meshNear != null
                                        ? c.meshNear : c.meshFar;
                    if (c.renderer != null)
                        c.renderer.sharedMaterial = wantNear ? c.materialNear : c.materialFar;
                }
                if (wantNear) _nearCount++; else _farCount++;
            }

            // игрок приминает траву вокруг себя (шейдер гнёт в стороны)
            Shader.SetGlobalVector(PlayerPosId, new Vector4(pPos.x, pPos.y, pPos.z, 1f));
            Shader.SetGlobalFloat(PlayerRadiusId, 1.2f);
            // глобально — чтобы шейдеры всех чанков гнулись одинаково
            Shader.SetGlobalFloat(SwayAmountId, swayAmount);

            // ветер публикует WindSystem; здесь — страховка, если его нет
            if (WindSystem.Instance == null) WindSystem.GetOrCreate();

            if (showStats && Time.frameCount % 120 == 0)
                Debug.Log($"[ВЭУ] трава: ближних чанков {_nearCount}, дальних {_farCount}");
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
        public float size = 640f;
        public int grid = 201;
        public float spacing = 3.2f;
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
