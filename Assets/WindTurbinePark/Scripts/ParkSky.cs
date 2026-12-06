using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Небо и облака. Работает БЕЗ внешних пакетов и без смены пайплайна:
    /// рисует купол неба мешем и «прокручивает» по нему сгенерированную
    /// процедурную текстуру облаков.
    ///
    /// Почему так, а не Skybox-материал: у проекта нет картинки неба, а
    /// генерировать 6 граней куба на лету дорого. Купол из ~600 треугольников
    /// даёт тот же вид, но полностью управляется из кода: цвет неба, закат,
    /// ночь и скорость ветра облаков меняются из DaylightCycle.
    /// </summary>
    [DisallowMultipleComponent]
    public class ParkSky : MonoBehaviour
    {
        [Header("Облака")]
        [Tooltip("Плотность облаков: 0 — чистое небо, 1 — сплошная пелена")]
        [Range(0f, 1f)] public float coverage = 0.45f;
        [Tooltip("Скорость движения облаков")]
        public float cloudSpeed = 0.006f;
        [Tooltip("Размер купола, м (должен быть больше карты)")]
        public float radius = 9000f;

        [Header("Цвета (обновляет DaylightCycle)")]
        public Color zenith = new Color(0.20f, 0.42f, 0.78f);
        public Color horizon = new Color(0.68f, 0.79f, 0.90f);
        public Color cloudLit = new Color(0.97f, 0.97f, 0.99f);
        public Color cloudShade = new Color(0.62f, 0.66f, 0.74f);

        const int TexSize = 256;
        static readonly int ZenithId = Shader.PropertyToID("_SkyZenith");
        static readonly int HorizonId = Shader.PropertyToID("_SkyHorizon");
        static readonly int CloudLitId = Shader.PropertyToID("_CloudLit");
        static readonly int CloudShadeId = Shader.PropertyToID("_CloudShade");
        static readonly int CloudTexId = Shader.PropertyToID("_CloudTex");
        static readonly int CloudOffsetId = Shader.PropertyToID("_CloudOffset");
        static readonly int CoverageId = Shader.PropertyToID("_CloudCoverage");

        Texture2D _clouds;
        Material _mat;
        float _t;

        void Awake()
        {
            BuildDome();
            _clouds = MakeCloudTexture();
            var sh = Shader.Find("WindTurbinePark/Sky");
            if (sh == null || !sh.isSupported)
            {
                Debug.LogWarning("[ВЭУ] шейдер неба не найден — останется стандартный фон камеры");
                return;
            }
            _mat = new Material(sh) { name = "M_park_sky" };
            _mat.SetTexture(CloudTexId, _clouds);
            var mr = GetComponent<MeshRenderer>();
            if (mr != null) mr.sharedMaterial = _mat;
        }

        void BuildDome()
        {
            // полусфера: 24 сектора × 8 колец = 384 треугольника
            const int seg = 24, rings = 8;
            var verts = new System.Collections.Generic.List<Vector3>();
            var uvs = new System.Collections.Generic.List<Vector2>();
            var tris = new System.Collections.Generic.List<int>();

            for (int r = 0; r <= rings; r++)
            {
                // от зенита (90°) к горизонту (0°), но горизонт опускаем ниже
                // нуля, чтобы купол закрывал и «низ» за краем карты
                float v = (float)r / rings;
                float phi = Mathf.Lerp(88f, -12f, v) * Mathf.Deg2Rad;
                for (int s = 0; s <= seg; s++)
                {
                    float th = (float)s / seg * Mathf.PI * 2f;
                    float x = Mathf.Cos(phi) * Mathf.Cos(th);
                    float z = Mathf.Cos(phi) * Mathf.Sin(th);
                    float y = Mathf.Sin(phi);
                    verts.Add(new Vector3(x, y, z) * radius);
                    uvs.Add(new Vector2((float)s / seg, v));
                }
            }
            int row = seg + 1;
            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < seg; s++)
                {
                    int i0 = r * row + s;
                    int i1 = i0 + 1;
                    int i2 = i0 + row;
                    int i3 = i2 + 1;
                    tris.Add(i0); tris.Add(i2); tris.Add(i1);
                    tris.Add(i1); tris.Add(i2); tris.Add(i3);
                }
            }

            var mesh = new Mesh { name = "SkyDome" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            // границы огромные — купол не должен отсекаться фрустумом
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * radius * 3f);

            var mf = GetComponent<MeshFilter>();
            if (mf == null) mf = gameObject.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = GetComponent<MeshRenderer>();
            if (mr == null) mr = gameObject.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        /// <summary>
        /// Бесшовная (по X) текстура облаков: сумма нескольких «клякс» разного
        /// размера + синусочный шум. Генерируется один раз на старте (~10 мс).
        /// </summary>
        static Texture2D MakeCloudTexture()
        {
            var tex = new Texture2D(TexSize, TexSize, TextureFormat.RGBA32, true)
            {
                name = "T_clouds",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
            };
            var px = new Color32[TexSize * TexSize];
            var rng = new System.Random(20251);
            // 40 клякс: каждая — круг со случайным центром и радиусом
            int n = 40;
            var cx = new float[n];
            var cy = new float[n];
            var cr = new float[n];
            var cw = new float[n];
            for (int i = 0; i < n; i++)
            {
                cx[i] = (float)rng.NextDouble();
                cy[i] = (float)rng.NextDouble();
                cr[i] = 0.06f + (float)rng.NextDouble() * 0.22f;
                cw[i] = 0.5f + (float)rng.NextDouble();
            }
            for (int y = 0; y < TexSize; y++)
            {
                for (int x = 0; x < TexSize; x++)
                {
                    float u = (float)x / TexSize;
                    float v = (float)y / TexSize;
                    float a = 0f;
                    for (int i = 0; i < n; i++)
                    {
                        // заворачиваем по X, чтобы шов не читался
                        float dx = Mathf.Abs(u - cx[i]);
                        dx = Mathf.Min(dx, 1f - dx);
                        float dy = v - cy[i];
                        float d = Mathf.Sqrt(dx * dx + dy * dy) / cr[i];
                        if (d < 1f) a += cw[i] * (1f - d) * (1f - d);
                    }
                    // мягкая «рябь» поверхности облака
                    a += 0.12f * Mathf.Sin(u * 38f + v * 11f)
                       + 0.08f * Mathf.Sin(v * 47f - u * 7f);
                    byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(a * 160f), 0, 255);
                    px[y * TexSize + x] = new Color32(b, b, b, 255);
                }
            }
            tex.SetPixels32(px);
            tex.Apply(true);
            return tex;
        }

        void Update()
        {
            if (_mat == null) return;
            _t += Time.deltaTime * cloudSpeed;
            // если есть WindSystem — облака идут по ветру, а не по +X
            var wind = WindSystem.Instance;
            Vector2 dir = wind != null ? new Vector2(wind.Direction.x, wind.Direction.z)
                                       : new Vector2(1f, 0.25f);
            _mat.SetVector(CloudOffsetId, new Vector4(dir.x * _t, dir.y * _t, 0f, 0f));
            _mat.SetFloat(CoverageId, coverage);
            _mat.SetColor(ZenithId, zenith);
            _mat.SetColor(HorizonId, horizon);
            _mat.SetColor(CloudLitId, cloudLit);
            _mat.SetColor(CloudShadeId, cloudShade);
        }

        /// <summary>Создать небо в сцене, если его ещё нет.</summary>
        public static ParkSky Ensure()
        {
#if UNITY_2022_2_OR_NEWER
            var existing = Object.FindAnyObjectByType<ParkSky>();
#else
            var existing = Object.FindObjectOfType<ParkSky>();
#endif
            if (existing != null) return existing;
            var go = new GameObject("Sky");
            go.transform.position = Vector3.zero;
            return go.AddComponent<ParkSky>();
        }
    }
}
