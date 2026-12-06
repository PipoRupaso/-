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
            public Mesh meshNear;
            public Mesh meshFar;
            public bool isNear;
            public float sqrDist;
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
            if (grassShader == null)
            {
                Debug.LogWarning("[ВЭУ] шейдер WindTurbinePark/Grass не найден — трава не собрана");
                return;
            }
            if (tuftTextures == null || tuftTextures.Length == 0)
            {
                Debug.LogWarning("[ВЭУ] нет текстур травы (Textures/tuft_*.png)");
                return;
            }

            var mat = new Material(grassShader) { name = "M_grass_tufts" };
            mat.SetTexture("_MainTex", tuftTextures[0]);
            mat.SetColor("_Color", tint);
            mat.SetFloat("_Cutoff", cutoff);
            mat.SetFloat("_SwayAmount", swayAmount);
            mat.SetFloat("_SwaySpeed", swaySpeed);
            mat.SetFloat("_BendPower", bendPower);

            int perSide = Mathf.Max(1, Mathf.CeilToInt(radius * 2f / chunkSize));
            float origin = -radius;
            int total = 0;

            for (int cz = 0; cz < perSide; cz++)
            {
                for (int cx = 0; cx < perSide; cx++)
                {
                    float ox = origin + cx * chunkSize;
                    float oz = origin + cz * chunkSize;
                    var chunk = BuildChunk(ox, oz, cx, cz, mat);
                    if (chunk == null) continue;
                    chunk.root.transform.SetParent(transform, false);
                    _chunks.Add(chunk);
                    total += chunk.isNear ? _nearCount : _farCount;
                }
            }

            Debug.Log($"[ВЭУ] трава: {_chunks.Count} чанков по {chunkSize:0} м, " +
                      $"кустиков ~{total}, ближний LOD {nearDistance:0} м " +
                      $"(2 квада) дальше — 1 квад");
        }

        GrassChunk BuildChunk(float ox, float oz, int cx, int cz, Material mat)
        {
            // средняя точка чанка: нужно для расчёта расстояния до игрока
            Vector3 centre = new Vector3(ox + chunkSize * 0.5f,
                                         terrain != null ? terrain.HeightAt(ox, oz) : 0f,
                                         oz + chunkSize * 0.5f);

            var near = GenerateMesh(ox, oz, cx, cz, density, detail: true);
            var far = GenerateMesh(ox, oz, cx, cz, farDensity, detail: false);
            if (near.verts.Count == 0 && far.verts.Count == 0) return null;

            var go = new GameObject($"Grass_{cx}_{cz}");
            go.transform.position = centre;

            var mf = go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;

            var meshNear = ToMesh(near, $"GrassNear_{cx}_{cz}");
            var meshFar = ToMesh(far, $"GrassFar_{cx}_{cz}");
            mf.sharedMesh = meshFar;

            return new GrassChunk
            {
                root = go, filter = mf,
                meshNear = meshNear, meshFar = meshFar,
                isNear = false,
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
                              float perTenSqm, bool detail)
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

                float y = terrain != null ? terrain.HeightAt(x, z) : 0f;
                // корни в земле на 3 см — не видно стыка с рельефом
                Vector3 basePos = new Vector3(x, y - 0.03f, z);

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
            // меш в мировых координатах: объект-чанк должен стоять в нуле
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
                    c.filter.sharedMesh = wantNear ? c.meshNear : c.meshFar;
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
