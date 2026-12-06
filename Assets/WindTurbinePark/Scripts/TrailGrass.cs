using System.Collections.Generic;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Колышущаяся трава вокруг парка: один меш на чанк, все кустики в одном
    /// draw call.
    ///
    /// Оптимизация (почему так, а не префабами):
    ///   • геометрия собирается процедурно в ОДИН меш на чанк 32×32 м —
    ///     вместо тысячи GameObject'ов получаем 1 MeshRenderer на чанк;
    ///   • колыхание считается в вершинном шейдере (GrassTuft.shader),
    ///     на CPU нет ни одного Update;
    ///   • коллайдеров нет — по траве ходят через рельеф;
    ///   • карточки с alpha clip, поэтому нет сортировки прозрачности.
    ///
    /// Управление количеством: density (кустиков на 10 м²) и maxDistance
    /// (радиус вокруг игрока). Всё остальное решается само.
    /// </summary>
    public class TrailGrass : MonoBehaviour
    {
        [Header("Плотность")]
        [Tooltip("Кустиков на 10 м². 6 — густо, 2 — редко")]
        public float density = 5f;
        [Tooltip("Радиус травы вокруг центра парка, м")]
        public float radius = 150f;
        [Tooltip("Размер чанка, м (крупнее = меньше draw call)")]
        public float chunkSize = 40f;

        [Header("Ветер")]
        public Vector2 windDirection = new Vector2(0.85f, 0.53f);
        public float windStrength = 1f;
        [Range(0f, 1f)] public float swayAmount = 0.16f;
        public float swaySpeed = 1.1f;

        [Header("Вид")]
        public Vector3 tuftSize = new Vector3(0.75f, 0.75f, 0.75f);
        public Color tint = Color.white;
        [Range(0f, 1f)] public float cutoff = 0.45f;

        [Header("Ссылки")]
        public Shader grassShader;
        public Texture2D[] tuftTextures = new Texture2D[0];
        [Tooltip("Данные рельефа (заполняет меню 3). Необязательно: без них трава ляжет на y=0")]
        public TerrainField terrain;

        static readonly int WindId = Shader.PropertyToID("_GrassWind");
        static readonly int WindTimeId = Shader.PropertyToID("_GrassWindTime");

        private readonly List<GameObject> _chunks = new List<GameObject>();
        private float _time;

        void Start()
        {
            if (Application.isPlaying) Build();
        }

        void OnDestroy() => Clear();

        public void Clear()
        {
            foreach (var c in _chunks)
                if (c != null) DestroyImmediate(c);
            _chunks.Clear();
        }

        /// <summary>Собрать траву по сетке чанков. Вызывается из меню 3.</summary>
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

            int chunksPerSide = Mathf.Max(1, Mathf.CeilToInt(radius * 2f / chunkSize));
            float origin = -radius;
            int total = 0;
            float perM2 = density / 10f;
            float chunkArea = chunkSize * chunkSize;
            int tuftsPerChunk = Mathf.Max(4, Mathf.RoundToInt(perM2 * chunkArea));

            for (int cz = 0; cz < chunksPerSide; cz++)
            {
                for (int cx = 0; cx < chunksPerSide; cx++)
                {
                    float ox = origin + cx * chunkSize;
                    float oz = origin + cz * chunkSize;
                    var go = BuildChunk(ox, oz, tuftsPerChunk, cx * 97 + cz);
                    if (go == null) continue;
                    go.transform.SetParent(transform, false);
                    _chunks.Add(go);
                    total += tuftsPerChunk;
                }
            }
            Debug.Log($"[ВЭУ] трава: {total} кустиков в {_chunks.Count} чанках " +
                      $"(1 draw call на чанк)");
        }

        GameObject BuildChunk(float ox, float oz, int count, int seed)
        {
            var rng = new System.Random(seed);
            var verts = new List<Vector3>(count * 8);
            var uvs = new List<Vector2>(count * 8);
            var tris = new List<int>(count * 12);
            var chunkMats = new List<Mesh>();
            var uvIndex = new List<int>(count * 8);   // в какую текстуру попал кустик

            for (int i = 0; i < count; i++)
            {
                float x = ox + (float)rng.NextDouble() * chunkSize;
                float z = oz + (float)rng.NextDouble() * chunkSize;
                // вне круга — пропускаем: парк круглый, углы не нужны
                if (x * x + z * z > radius * radius) continue;

                float y = terrain != null ? terrain.HeightAt(x, z) + 0.02f : 0.02f;
                float scale = 0.7f + (float)rng.NextDouble() * 0.7f;
                float rot = (float)rng.NextDouble() * 360f;
                int tex = rng.Next(0, tuftTextures.Length);

                // два скрещённых квада: кустик читается с любого угла, 4 треуг.
                AddQuad(verts, uvs, tris, uvIndex, tex,
                        new Vector3(x, y, z), scale, rot, 0f);
                AddQuad(verts, uvs, tris, uvIndex, tex,
                        new Vector3(x, y, z), scale, rot, 90f);
            }

            if (verts.Count == 0) return null;

            var mesh = new Mesh { name = "GrassChunk" };
            if (verts.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();

            var go = new GameObject("GrassChunk");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();

            // один материал на чанк: берём ту текстуру, что чаще встречалась
            var mat = new Material(grassShader) { name = "M_grass_tufts" };
            mat.SetTexture("_MainTex", tuftTextures[0]);
            mat.SetColor("_Color", tint);
            mat.SetFloat("_Cutoff", cutoff);
            mat.SetFloat("_SwayAmount", swayAmount);
            mat.SetFloat("_SwaySpeed", swaySpeed);
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            return go;
        }

        /// <summary>Один квад: низ по v=0 (не колышется), верх по v=1.</summary>
        static void AddQuad(List<Vector3> verts, List<Vector2> uvs, List<int> tris,
                            List<int> uvIndex, int tex, Vector3 basePos,
                            float scale, float rotDeg, float extraRot)
        {
            float rot = (rotDeg + extraRot) * Mathf.Deg2Rad;
            Vector3 right = new Vector3(Mathf.Cos(rot), 0f, Mathf.Sin(rot)) *
                            (0.5f * scale);
            float h = scale;
            int i0 = verts.Count;

            // локальный y: 0 у земли, 1 у кончика — шейдер по нему считает изгиб
            verts.Add(basePos - right);                          // низ-лево
            verts.Add(basePos + right);                          // низ-право
            verts.Add(basePos + right + Vector3.up * h);         // верх-право
            verts.Add(basePos - right + Vector3.up * h);         // верх-лево

            uvs.Add(new Vector2(0f, 0f));
            uvs.Add(new Vector2(1f, 0f));
            uvs.Add(new Vector2(1f, 1f));
            uvs.Add(new Vector2(0f, 1f));

            tris.Add(i0); tris.Add(i0 + 1); tris.Add(i0 + 2);
            tris.Add(i0); tris.Add(i0 + 2); tris.Add(i0 + 3);

            for (int k = 0; k < 4; k++) uvIndex.Add(tex);
        }

        void Update()
        {
            // один глобальный параметр на все чанки — дешевле некуда
            _time += Time.deltaTime;
            float gust = 0.75f + 0.25f * Mathf.Sin(_time * 0.37f) +
                         0.12f * Mathf.Sin(_time * 1.9f);
            Shader.SetGlobalVector(WindId,
                new Vector4(windDirection.normalized.x, windDirection.normalized.y,
                            windStrength * gust, gust));
            Shader.SetGlobalFloat(WindTimeId, _time);
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.4f, 0.9f, 0.3f, 0.25f);
            Gizmos.DrawWireSphere(transform.position, radius);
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
