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
        [Tooltip("Масштаб облаков: меньше — крупнее клочья, больше — мельче и плотнее")]
        [Range(0.02f, 0.5f)] public float cloudScale = 0.075f;
        [Tooltip("Скорость движения облаков (относительно ветра)")]
        public float cloudSpeed = 1f;
        [Tooltip("Размер купола, м. ВАЖНО: купол должен попадать в дальнюю плоскость " +
                 "камеры (~8000 м), иначе небо не рисуется вообще и виден цвет заливки камеры " +
                 "(было 9000 — купол оказывался ЗА дальней плоскостью: ночью небо оставалось светлым)")]
        public float radius = 6500f;
        [Tooltip("Куда смотрит купол (в градусах): 0 — ровно над -Z")]
        [Range(0f, 360f)] public float yaw = 0f;

        [Header("Сменная погода")]
        [Tooltip("Погода меняется сама: ясно → облака → пасмурно → снова ясно")]
        public bool changeWeather = true;
        [Tooltip("Минимальная и максимальная плотность за цикл")]
        [Range(0f, 1f)] public float weatherMin = 0.12f;
        [Range(0f, 1f)] public float weatherMax = 0.86f;
        [Tooltip("Период смены погоды, секунды (60 = минута на полный цикл)")]
        public float weatherPeriod = 180f;

        [Header("Качество неба")]
        [Tooltip("Дымка у горизонта: 1 — как есть, больше — плотнее воздух у земли")]
        [Range(0f, 2f)] public float haze = 1f;
        [Tooltip("Яркость солнечного диска и ореола")]
        [Range(0f, 3f)] public float sunStrength = 1f;
        [Tooltip("Яркость звёзд ночью")]
        [Range(0f, 3f)] public float starBrightness = 1f;
        [Tooltip("Плотность звёзд: 0 — редкие, 1 — густое небо")]
        [Range(0f, 1f)] public float starDensity = 0.55f;
        [Tooltip("Яркость Млечного Пути (0 — выключить)")]
        [Range(0f, 2f)] public float milkyWay = 1f;

        [Header("Цвета (обновляет DaylightCycle)")]
        [Range(0f, 1f)] public float night;
        public Vector3 sunDirection = Vector3.up;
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
        static readonly int ScaleId = Shader.PropertyToID("_CloudScale");
        static readonly int HazeId = Shader.PropertyToID("_SkyHaze");
        static readonly int SunStrengthId = Shader.PropertyToID("_SunStrength");
        static readonly int StarBrightnessId = Shader.PropertyToID("_StarBrightness");
        static readonly int StarDensityId = Shader.PropertyToID("_StarDensity");
        static readonly int MilkyWayId = Shader.PropertyToID("_MilkyWay");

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
            // сумма нескольких октав «значения-шума» — облака плотные в центре
            // клочьев и расплывчатые по краям
            float[] oct = { 1.0f, 0.5f, 0.26f, 0.13f };
            int[] cellN = { 5, 9, 17, 33 };
            var rng = new System.Random(77713);
            var grids = new float[cellN.Length][];
            for (int o = 0; o < cellN.Length; o++)
            {
                var g = new float[cellN[o] * cellN[o]];
                for (int i = 0; i < g.Length; i++) g[i] = (float)rng.NextDouble();
                grids[o] = g;
            }

            for (int y = 0; y < TexSize; y++)
            {
                for (int x = 0; x < TexSize; x++)
                {
                    float u = (float)x / TexSize;
                    float v = (float)y / TexSize;
                    float a = 0f;
                    for (int o = 0; o < cellN.Length; o++)
                    {
                        int cn = cellN[o];
                        float gx = u * cn, gy = v * cn;
                        int i0 = (int)gx, j0 = (int)gy;
                        float tx = gx - i0, ty = gy - j0;
                        // сглаживание (smoothstep) — без углов
                        tx = tx * tx * (3f - 2f * tx);
                        ty = ty * ty * (3f - 2f * ty);
                        int i1 = (i0 + 1) % cn, j1 = (j0 + 1) % cn;
                        float v00 = grids[o][j0 * cn + i0];
                        float v10 = grids[o][j0 * cn + i1];
                        float v01 = grids[o][j1 * cn + i0];
                        float v11 = grids[o][j1 * cn + i1];
                        float top = Mathf.Lerp(v00, v10, tx);
                        float bot = Mathf.Lerp(v01, v11, tx);
                        a += Mathf.Lerp(top, bot, ty) * oct[o];
                    }
                    a /= 1.89f;   // сумма октав
                    a = Mathf.Clamp01((a - 0.35f) * 1.9f);   // контраст
                    byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255);
                    px[y * TexSize + x] = new Color32(b, b, b, 255);
                }
            }
            tex.SetPixels32(px);
            tex.Apply(true);
            return tex;
        }

        float _weatherT;

        void Update()
        {
            if (_mat == null) return;

            // --- сменная погода: плотность плавно «дышит» между ясным и
            // пасмурным. Две несинхронные волны — картина не повторяется.
            if (changeWeather)
            {
                _weatherT += Time.deltaTime;
                float w = Mathf.Sin(_weatherT / Mathf.Max(30f, weatherPeriod) * 6.2831f)
                        + 0.45f * Mathf.Sin(_weatherT * 0.0211f + 1.3f);
                w = Mathf.Clamp01(0.5f + w * 0.45f);
                coverage = Mathf.Lerp(weatherMin, weatherMax, w);
            }

            // облака идут ТУДА, КУДА ДУЕТ ВЕТЕР (тот же WindSystem, что
            // вращает роторы). Направление берём как вектор XZ.
            var wind = WindSystem.Instance;
            Vector2 dir = wind != null
                ? new Vector2(wind.Direction.x, wind.Direction.z)
                : new Vector2(1f, 0.25f);
            float speed = cloudSpeed * 0.02f
                        * (wind != null ? Mathf.Clamp(wind.Speed, 0.4f, 3f) : 1f);
            _t += Time.deltaTime * speed;

            // купол всегда вокруг камеры: иначе на карте 6.4 км его видно
            // только из центра
            var cam = Camera.main;
            if (cam != null)
            {
                var p = cam.transform.position;
                p.y = 0f;
                transform.position = p;
                // Надёжная страховка: купол обязан быть БЛИЖЕ дальней плоскости
                // камеры, иначе он не рисуется и небо выглядит как заливка
                // камеры (это и было «ночью небо светлое»). Масштаб трогаем
                // только когда камера действительно близко режет купол.
                float fit = cam.farClipPlane / Mathf.Max(1f, radius) * 0.85f;
                float scale = Mathf.Min(1f, fit);
                if (Mathf.Abs(transform.localScale.x - scale) > 0.001f)
                    transform.localScale = Vector3.one * scale;
            }

            // ОПТИМИЗАЦИЯ: значения уходят в материал только когда реально
            // изменились. Раньше каждый кадр пересылались все параметры неба
            // (включая цвета), хотя они меняются раз в несколько кадров — это
            // лишние аллокации и обновления материала.
            SetVector(CloudOffsetId, new Vector4(-dir.x * _t, -dir.y * _t, 0f, 0f));
            SetFloat(CoverageId, coverage);
            SetFloat(NightId, night);
            SetVector(SunDirId, new Vector4(sunDirection.x, sunDirection.y, sunDirection.z, 0f));
            SetFloat(ScaleId, cloudScale);
            SetColor(ZenithId, zenith);
            SetColor(HorizonId, horizon);
            SetColor(CloudLitId, cloudLit);
            SetColor(CloudShadeId, cloudShade);
            SetFloat(HazeId, haze);
            SetFloat(SunStrengthId, sunStrength);
            SetFloat(StarBrightnessId, starBrightness);
            SetFloat(StarDensityId, starDensity);
            SetFloat(MilkyWayId, milkyWay);
        }

        // --- кэш последних значений материала -------------------------------
        float _lastCoverage = float.NaN, _lastNight = float.NaN, _lastScale = float.NaN;
        float _lastHaze = float.NaN, _lastSunStrength = float.NaN, _lastStarBrightness = float.NaN;
        float _lastStarDensity = float.NaN, _lastMilkyWay = float.NaN;
        Vector4 _lastOffset, _lastSunDir;
        Color _lastZenith, _lastHorizon, _lastCloudLit, _lastCloudShade;
        static readonly int NightId = Shader.PropertyToID("_Night");
        static readonly int SunDirId = Shader.PropertyToID("_SunDir");

        void SetFloat(int id, float value)
        {
            if (id == CoverageId) { if (Mathf.Abs(_lastCoverage - value) < 1e-4f) return; _lastCoverage = value; }
            else if (id == NightId) { if (Mathf.Abs(_lastNight - value) < 1e-4f) return; _lastNight = value; }
            else if (id == ScaleId) { if (Mathf.Abs(_lastScale - value) < 1e-5f) return; _lastScale = value; }
            else if (id == HazeId) { if (Mathf.Abs(_lastHaze - value) < 1e-4f) return; _lastHaze = value; }
            else if (id == SunStrengthId) { if (Mathf.Abs(_lastSunStrength - value) < 1e-4f) return; _lastSunStrength = value; }
            else if (id == StarBrightnessId) { if (Mathf.Abs(_lastStarBrightness - value) < 1e-4f) return; _lastStarBrightness = value; }
            else if (id == StarDensityId) { if (Mathf.Abs(_lastStarDensity - value) < 1e-4f) return; _lastStarDensity = value; }
            else if (id == MilkyWayId) { if (Mathf.Abs(_lastMilkyWay - value) < 1e-4f) return; _lastMilkyWay = value; }
            _mat.SetFloat(id, value);
        }

        void SetVector(int id, Vector4 value)
        {
            if (id == CloudOffsetId) { if ((_lastOffset - value).sqrMagnitude < 1e-8f) return; _lastOffset = value; }
            else if (id == SunDirId) { if ((_lastSunDir - value).sqrMagnitude < 1e-8f) return; _lastSunDir = value; }
            _mat.SetVector(id, value);
        }

        void SetColor(int id, Color value)
        {
            if (id == ZenithId) { if (Same(_lastZenith, value)) return; _lastZenith = value; }
            else if (id == HorizonId) { if (Same(_lastHorizon, value)) return; _lastHorizon = value; }
            else if (id == CloudLitId) { if (Same(_lastCloudLit, value)) return; _lastCloudLit = value; }
            else if (id == CloudShadeId) { if (Same(_lastCloudShade, value)) return; _lastCloudShade = value; }
            _mat.SetColor(id, value);
        }

        static bool Same(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) < 1e-4f && Mathf.Abs(a.g - b.g) < 1e-4f &&
            Mathf.Abs(a.b - b.b) < 1e-4f && Mathf.Abs(a.a - b.a) < 1e-4f;

        /// <summary>Создать небо в сцене, если его ещё нет.</summary>
        public static ParkSky Ensure()
        {
            var existing = ParkFind.First<ParkSky>();
            if (existing != null) return existing;
            var go = new GameObject("Sky");
            go.transform.position = Vector3.zero;
            return go.AddComponent<ParkSky>();
        }
    }
}
