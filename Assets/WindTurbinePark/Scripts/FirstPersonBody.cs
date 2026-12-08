using System.Collections.Generic;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Тело техника для вида от первого лица: серый служебный комбинезон.
    ///
    /// Раньше это были шесть одинаковых восьмигранных «стаканов», растянутых
    /// масштабом, — при взгляде вниз читались только ноги-цилиндры. Теперь
    /// геометрия строится лофтом по сечениям: грудь шире пояса, пояс уже
    /// плеч, голени сужаются к ботинку, есть воротник, планка молнии,
    /// нагрудные и боковые карманы, ремень с пряжкой, манжеты, наколенники,
    /// светоотражающие полосы и ботинки с подошвой.
    ///
    /// Модель процедурная и намеренно low-poly (как в референсах): граней
    /// мало, форма читается силуэтом. Это НЕ скелетная модель и НЕ motion
    /// capture — анимация ходьбы, приседа и лазания считается здесь же,
    /// в LateUpdate. Тело — только для вида от первого лица; камера на него
    /// не смотрит снаружи, поэтому головы нет (она закрывала бы обзор).
    ///
    /// Пропорции подогнаны под FirstPersonRig: камера стоит на
    /// eyeHeight * 0.92 = 1.546 м, поэтому воротник (1.462 м) и плечи (1.40 м)
    /// гарантированно НИЖЕ глаз: при взгляде вниз видно грудь, руки, ноги и
    /// носки ботинок, но не изнанку собственной шеи.
    /// </summary>
    public class FirstPersonBody : MonoBehaviour
    {
        // ---- пропорции, м (ноги от земли, всё в системе координат игрока) ----
        const float HipY = 0.895f;      // тазобедренный сустав
        const float ShoulderY = 1.386f; // плечевой сустав (чуть ниже линии плеч)
        /// <summary>
        /// Общий масштаб тела. Камера стоит на 1.546 м, а плечи «эталонного»
        /// человека — на 1.40 м: без поправки грудь оказывается в 10 см от глаз
        /// и при взгляде вниз занимает весь экран. 0.955 даёт разницу ~20 см,
        /// как у живого человека.
        /// </summary>
        const float BodyScale = 0.955f;
        /// <summary>
        /// Сдвиг корпуса назад от камеры, м. Глаза у живого человека на 5–7 см
        /// позади передней поверхности груди: при 0 грудь оказывалась в 10 см
        /// перед глазами и закрывала вид вниз, при −0.125 корпус уходил за
        /// вертикаль камеры и вниз не было видно ничего.
        /// </summary>
        const float BodyBack = -0.020f;

        GameObject _body;
        PlayerClimber _player;
        Transform _torso, _hipL, _hipR, _kneeL, _kneeR, _ankleL, _ankleR,
                  _shoulderL, _shoulderR, _elbowL, _elbowR;
        readonly List<Object> _trash = new List<Object>();

        Material _suit, _dark, _trim, _reflect;
        Vector3 _last;
        float _phase, _swing, _bob;

        void Start()
        {
            _player = GetComponent<PlayerClimber>();
            Shader shader = Shader.Find("WindTurbinePark/RetroPS1");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) return;

            // Серый служебный комбинезон: холодный серый, тёмные ботинки и
            // перчатки, чуть светлее — кант и карманы, светлые — отражающие полосы.
            _suit = MakeMaterial(shader, "Coverall grey", new Color(0.375f, 0.400f, 0.405f));
            _dark = MakeMaterial(shader, "Boots, gloves, belt", new Color(0.105f, 0.115f, 0.120f));
            _trim = MakeMaterial(shader, "Coverall trim", new Color(0.235f, 0.255f, 0.262f));
            _reflect = MakeMaterial(shader, "Reflective bands", new Color(0.640f, 0.665f, 0.670f));

            _body = new GameObject("TechnicianBody");
            _body.transform.SetParent(transform, false);
            _body.transform.localScale = new Vector3(BodyScale, BodyScale, BodyScale);
            // Камера стоит В ПЕРЕДНЕЙ части головы, поэтому корпус сдвинут назад:
            // без этого грудь оказывается на 10 см впереди глаз и при взгляде
            // вниз закрывает собой и живот, и ноги.
            _body.transform.localPosition = new Vector3(0f, 0f, BodyBack);

            _torso = Joint(_body.transform, "pelvis", Vector3.zero);
            BuildTorso();

            _hipL = Joint(_torso, "hip L", new Vector3(-0.105f, HipY, 0f));
            _hipR = Joint(_torso, "hip R", new Vector3(0.105f, HipY, 0f));
            BuildLeg(_hipL, -1f, out _kneeL, out _ankleL);
            BuildLeg(_hipR, 1f, out _kneeR, out _ankleR);

            _shoulderL = Joint(_torso, "shoulder L", new Vector3(-0.196f, ShoulderY, -0.006f));
            _shoulderR = Joint(_torso, "shoulder R", new Vector3(0.196f, ShoulderY, -0.006f));
            BuildArm(_shoulderL, -1f, out _elbowL);
            BuildArm(_shoulderR, 1f, out _elbowR);

            _last = transform.position;
        }

        // ------------------------------------------------------------------
        //  материалы и мелкие помощники
        // ------------------------------------------------------------------

        Material MakeMaterial(Shader shader, string name, Color color)
        {
            var mat = new Material(shader) { name = name };
            mat.SetColor("_Color", color);
            _trash.Add(mat);
            return mat;
        }

        static Transform Joint(Transform parent, string name, Vector3 pos)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            return go.transform;
        }

        void Part(Transform parent, string name, Vector3 pos, Mesh mesh, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        Mesh Build(string name, Sculpt s)
        {
            Mesh m = s.ToMesh(name);
            _trash.Add(m);
            return m;
        }

        // ------------------------------------------------------------------
        //  корпус: грудь, пояс, воротник, молния, карманы, ремень
        // ------------------------------------------------------------------

        void BuildTorso()
        {
            var suit = new Sculpt();
            // Сечения сверху вниз заданы общим списком; лофт идёт снизу вверх.
            suit.Loft(new[]
            {
                new Slice(0.780f, 0.150f, 0.098f, 0.000f),   // низ куртки поверх бёдер
                new Slice(0.870f, 0.178f, 0.113f, 0.000f),   // таз
                new Slice(0.955f, 0.170f, 0.108f, 0.000f),
                new Slice(1.030f, 0.153f, 0.096f, 0.004f),   // талия — уже плеч
                new Slice(1.110f, 0.166f, 0.101f, 0.004f),
                new Slice(1.200f, 0.182f, 0.108f, 0.002f),
                new Slice(1.290f, 0.196f, 0.113f, 0.000f),   // грудь
                new Slice(1.356f, 0.198f, 0.108f, -0.004f),
                new Slice(1.396f, 0.186f, 0.100f, -0.008f),  // линия плеч
                new Slice(1.420f, 0.162f, 0.092f, -0.012f),  // скос к шее
                new Slice(1.443f, 0.112f, 0.074f, -0.014f),  // трапеции
                new Slice(1.458f, 0.074f, 0.058f, -0.015f),  // купол у воротника
            }, 10, true, true);

            // воротник-стойка: виден, когда смотришь вниз
            suit.Loft(new[]
            {
                new Slice(1.448f, 0.070f, 0.061f, -0.015f),
                new Slice(1.474f, 0.064f, 0.056f, -0.016f),
            }, 8, false, true);

            // Планка молнии — из того же сукна, что и комбинезон: тёмная полоса
            // на груди при взгляде сверху читалась «столбом», а не застёжкой.
            for (int i = 0; i < 6; i++)
            {
                float y0 = 0.950f + i * 0.079f;
                suit.Box(new Vector3(0f, y0 + 0.0395f, FrontZ(y0 + 0.0395f) + 0.003f),
                         new Vector3(0.048f, 0.079f, 0.005f));
            }

            Part(_torso, "coverall torso", Vector3.zero, Build("Coverall torso", suit), _suit);

            // тёмные детали корпуса: шея (чтобы не было дыры в воротнике) и ремень
            var dark = new Sculpt();
            dark.Loft(new[]
            {
                new Slice(1.330f, 0.052f, 0.048f, -0.012f),
                new Slice(1.392f, 0.049f, 0.045f, -0.014f),
            }, 8, false, true);
            dark.Loft(new[]
            {
                new Slice(0.892f, 0.184f, 0.118f, 0.000f),
                new Slice(0.958f, 0.182f, 0.117f, 0.000f),
            }, 10, false, false);
            Part(_torso, "neck and belt", Vector3.zero, Build("Neck and belt", dark), _dark);

            // кант: планка молнии, нагрудные карманы с клапанами, боковые карманы
            var trim = new Sculpt();
            trim.Box(new Vector3(0f, 0.925f, 0.124f), new Vector3(0.056f, 0.044f, 0.016f)); // пряжка
            // Сам замок молнии — узкая тёмная полоска поверх планки.
            for (int i = 0; i < 6; i++)
            {
                float y0 = 0.952f + i * 0.079f;
                float z = FrontZ(y0 + 0.0395f) + 0.005f;
                trim.Box(new Vector3(0f, y0 + 0.0395f, z), new Vector3(0.012f, 0.078f, 0.004f));
            }
            // Карманы лежат по фактической поверхности груди, а не по числу 0.116.
            float pz = FrontZ(1.252f) + 0.003f;
            trim.Box(new Vector3(-0.076f, 1.252f, pz), new Vector3(0.088f, 0.104f, 0.010f));
            trim.Box(new Vector3(0.076f, 1.252f, pz), new Vector3(0.088f, 0.104f, 0.010f));
            float fz = FrontZ(1.306f) + 0.004f;
            trim.Box(new Vector3(-0.076f, 1.306f, fz), new Vector3(0.094f, 0.024f, 0.012f));
            trim.Box(new Vector3(0.076f, 1.306f, fz), new Vector3(0.094f, 0.024f, 0.012f));
            trim.Box(new Vector3(-0.150f, 1.070f, 0.062f), new Vector3(0.030f, 0.120f, 0.052f));
            trim.Box(new Vector3(0.150f, 1.070f, 0.062f), new Vector3(0.030f, 0.120f, 0.052f));
            Part(_torso, "coverall details", Vector3.zero, Build("Coverall details", trim), _trim);

            // светоотражающая полоса по груди и спине — читается сверху вниз
            var reflect = new Sculpt();
            reflect.Loft(new[]
            {
                new Slice(1.212f, 0.184f, 0.110f, 0.002f),
                new Slice(1.244f, 0.187f, 0.111f, 0.001f),
            }, 10, false, false);
            Part(_torso, "chest band", Vector3.zero, Build("Chest band", reflect), _reflect);
        }

        /// <summary>Передняя поверхность корпуса на высоте y — по тем же сечениям.</summary>
        static float FrontZ(float y)
        {
            // (y, rz) — те же сечения, что в BuildTorso; линейная интерполяция.
            if (y <= 0.780f) return 0.098f;
            if (y <= 0.870f) return Mathf.Lerp(0.098f, 0.113f, (y - 0.780f) / 0.090f);
            if (y <= 0.955f) return Mathf.Lerp(0.113f, 0.108f, (y - 0.870f) / 0.085f);
            if (y <= 1.030f) return Mathf.Lerp(0.108f, 0.096f, (y - 0.955f) / 0.075f);
            if (y <= 1.110f) return Mathf.Lerp(0.096f, 0.101f, (y - 1.030f) / 0.080f);
            if (y <= 1.200f) return Mathf.Lerp(0.101f, 0.108f, (y - 1.110f) / 0.090f);
            if (y <= 1.290f) return Mathf.Lerp(0.108f, 0.113f, (y - 1.200f) / 0.090f);
            if (y <= 1.360f) return Mathf.Lerp(0.113f, 0.108f, (y - 1.290f) / 0.070f);
            if (y <= 1.402f) return Mathf.Lerp(0.108f, 0.099f, (y - 1.360f) / 0.042f);
            return Mathf.Lerp(0.099f, 0.079f, Mathf.Clamp01((y - 1.402f) / 0.032f));
        }

        // ------------------------------------------------------------------
        //  нога: бедро, карман, колено, наколенник, голень, полоса, ботинок
        // ------------------------------------------------------------------

        void BuildLeg(Transform hip, float side, out Transform knee, out Transform ankle)
        {
            var thigh = new Sculpt();
            thigh.Loft(new[]
            {
                new Slice(0.020f, 0.088f, 0.098f, 0.000f),
                new Slice(-0.140f, 0.081f, 0.092f, 0.002f),
                new Slice(-0.280f, 0.071f, 0.082f, 0.003f),
                new Slice(-0.400f, 0.062f, 0.072f, 0.002f),
            }, 8, true, false);
            Part(hip, "thigh", Vector3.zero, Build("Thigh", thigh), _suit);

            var pocket = new Sculpt();
            pocket.Box(new Vector3(side * 0.086f, -0.175f, 0.010f), new Vector3(0.018f, 0.150f, 0.100f));
            Part(hip, "thigh pocket", Vector3.zero, Build("Thigh pocket", pocket), _trim);

            knee = Joint(hip, "knee", new Vector3(0f, -0.415f, 0f));

            var shin = new Sculpt();
            shin.Loft(new[]
            {
                new Slice(0.005f, 0.062f, 0.070f, 0.000f),
                new Slice(-0.110f, 0.058f, 0.068f, 0.006f),   // икра
                new Slice(-0.250f, 0.050f, 0.058f, 0.002f),
                new Slice(-0.365f, 0.045f, 0.050f, 0.000f),
            }, 8, false, true);
            Part(knee, "shin", Vector3.zero, Build("Shin", shin), _suit);

            var pad = new Sculpt();
            pad.Box(new Vector3(0f, -0.052f, 0.052f), new Vector3(0.098f, 0.104f, 0.036f));
            Part(knee, "knee pad", Vector3.zero, Build("Knee pad", pad), _trim);

            var band = new Sculpt();
            band.Loft(new[]
            {
                new Slice(-0.276f, 0.051f, 0.059f, 0.003f),
                new Slice(-0.304f, 0.050f, 0.058f, 0.002f),
            }, 8, false, false);
            Part(knee, "shin band", Vector3.zero, Build("Shin band", band), _reflect);

            ankle = Joint(knee, "ankle", new Vector3(0f, -0.385f, 0f));

            var boot = new Sculpt();
            boot.Loft(new[]
            {
                new Slice(0.030f, 0.050f, 0.050f, 0.000f),
                new Slice(-0.040f, 0.056f, 0.058f, 0.004f),
            }, 8, false, true);
            boot.Box(new Vector3(0f, -0.062f, 0.038f), new Vector3(0.104f, 0.048f, 0.235f));   // носок/подъём
            boot.Box(new Vector3(0f, -0.086f, 0.042f), new Vector3(0.112f, 0.020f, 0.250f));   // подошва
            boot.Box(new Vector3(0f, -0.058f, 0.148f), new Vector3(0.096f, 0.034f, 0.052f));   // накат носка
            Part(ankle, "boot", Vector3.zero, Build("Boot", boot), _dark);
        }

        // ------------------------------------------------------------------
        //  рука: плечо, рукав, полоса, локоть, предплечье, манжета, перчатка
        // ------------------------------------------------------------------

        void BuildArm(Transform shoulder, float side, out Transform elbow)
        {
            // Рука начинается ВНУТРИ корпуса и без верхней крышки: плоский торец
            // на плече читался «погоном», а не плечом.
            var arm = new Sculpt();
            arm.Loft(new[]
            {
                new Slice(0.075f, 0.058f, 0.056f, 0.000f),
                new Slice(0.010f, 0.083f, 0.079f, 0.000f),   // дельтовидная мышца
                new Slice(-0.080f, 0.072f, 0.068f, 0.001f),
                new Slice(-0.190f, 0.061f, 0.058f, 0.002f),
                new Slice(-0.300f, 0.052f, 0.050f, 0.002f),
            }, 8, false, false);
            Part(shoulder, "upper arm", Vector3.zero, Build("Upper arm", arm), _suit);

            var band = new Sculpt();
            band.Loft(new[]
            {
                new Slice(-0.205f, 0.057f, 0.055f, 0.002f),
                new Slice(-0.232f, 0.056f, 0.054f, 0.002f),
            }, 8, false, false);
            Part(shoulder, "sleeve band", Vector3.zero, Build("Sleeve band", band), _reflect);

            elbow = Joint(shoulder, "elbow", new Vector3(0f, -0.300f, 0f));

            var fore = new Sculpt();
            fore.Loft(new[]
            {
                new Slice(0.010f, 0.051f, 0.049f, 0.000f),
                new Slice(-0.120f, 0.046f, 0.044f, 0.002f),
                new Slice(-0.250f, 0.040f, 0.038f, 0.000f),
            }, 8, false, false);
            Part(elbow, "forearm", Vector3.zero, Build("Forearm", fore), _suit);

            var cuff = new Sculpt();
            cuff.Loft(new[]
            {
                new Slice(-0.238f, 0.044f, 0.042f, 0.000f),
                new Slice(-0.262f, 0.043f, 0.041f, 0.000f),
            }, 8, false, true);
            Part(elbow, "cuff", Vector3.zero, Build("Cuff", cuff), _trim);

            var glove = new Sculpt();
            glove.Loft(new[]
            {
                new Slice(-0.250f, 0.041f, 0.039f, 0.000f),
                new Slice(-0.300f, 0.046f, 0.043f, 0.004f),
                new Slice(-0.360f, 0.040f, 0.036f, 0.006f),
            }, 8, false, true);
            // большой палец — к корпусу, поэтому знак зависит от стороны
            glove.Box(new Vector3(-side * 0.040f, -0.290f, 0.020f),
                      new Vector3(0.028f, 0.052f, 0.030f));
            Part(elbow, "glove", Vector3.zero, Build("Glove", glove), _dark);
        }

        // ------------------------------------------------------------------
        //  анимация
        // ------------------------------------------------------------------

        void LateUpdate()
        {
            if (_body == null) return;
            bool visible = _player != null && _player.enabled;
            if (_body.activeSelf != visible) _body.SetActive(visible);
            if (!visible) return;

            float dt = Mathf.Clamp(Time.deltaTime, 0.0005f, 0.05f);
            float speed = (transform.position - _last).magnitude / dt;
            _last = transform.position;

            bool climb = _player != null && _player.IsClimbing;
            // при лазании игрок движется по лестнице — шаг не считаем
            if (climb) speed = 0f;

            _phase += dt * Mathf.Min(speed, 6f) * 2.6f;
            _swing = Mathf.Lerp(_swing, Mathf.Clamp01(speed / 2.2f), Mathf.Clamp01(dt * 8f));
            _bob += dt * (1.1f + _swing * 1.6f);

            float step = Mathf.Sin(_phase);
            float amp = 26f * _swing;

            if (climb)
            {
                // Лазание: попеременный подъём рук и поджатые колени.
                float c = Mathf.Sin(_bob * 2.2f);
                _shoulderL.localRotation = Quaternion.Euler(-118f + c * 14f, 0f, -10f);
                _shoulderR.localRotation = Quaternion.Euler(-118f - c * 14f, 0f, 10f);
                _elbowL.localRotation = Quaternion.Euler(-46f - c * 12f, 0f, 0f);
                _elbowR.localRotation = Quaternion.Euler(-46f + c * 12f, 0f, 0f);
                // Ось X: положительный угол уводит бедро НАЗАД, поэтому на
                // лестнице колени поднимаются отрицательным углом.
                _hipL.localRotation = Quaternion.Euler(-18f - c * 10f, 0f, 2f);
                _hipR.localRotation = Quaternion.Euler(-18f + c * 10f, 0f, -2f);
                _kneeL.localRotation = Quaternion.Euler(48f - c * 14f, 0f, 0f);
                _kneeR.localRotation = Quaternion.Euler(48f + c * 14f, 0f, 0f);
                _ankleL.localRotation = Quaternion.Euler(-8f, 0f, 0f);
                _ankleR.localRotation = Quaternion.Euler(-8f, 0f, 0f);
                _torso.localRotation = Quaternion.Euler(6f, 0f, 0f);
                _torso.localPosition = new Vector3(0f, 0f, 0.02f);
                return;
            }

            // Шаг: бёдра качаются, колени сгибаются на задней фазе,
            // стопы чуть компенсируют, плечи идут в противофазе.
            _hipL.localRotation = Quaternion.Euler(step * amp, 0f, 1.6f);
            _hipR.localRotation = Quaternion.Euler(-step * amp, 0f, -1.6f);
            _kneeL.localRotation = Quaternion.Euler(Mathf.Max(0f, -step) * 42f * _swing + 4f, 0f, 0f);
            _kneeR.localRotation = Quaternion.Euler(Mathf.Max(0f, step) * 42f * _swing + 4f, 0f, 0f);
            _ankleL.localRotation = Quaternion.Euler(-Mathf.Max(0f, -step) * 16f * _swing, 0f, 0f);
            _ankleR.localRotation = Quaternion.Euler(-Mathf.Max(0f, step) * 16f * _swing, 0f, 0f);

            _shoulderL.localRotation = Quaternion.Euler(-step * amp * 0.72f, 0f, -7f);
            _shoulderR.localRotation = Quaternion.Euler(step * amp * 0.72f, 0f, 7f);
            _elbowL.localRotation = Quaternion.Euler(-10f - Mathf.Max(0f, step) * 16f * _swing, 0f, 0f);
            _elbowR.localRotation = Quaternion.Euler(-10f - Mathf.Max(0f, -step) * 16f * _swing, 0f, 0f);

            // дыхание на месте и лёгкий наклон вперёд на бегу
            float breath = Mathf.Sin(_bob * 1.7f) * 0.004f;
            _torso.localRotation = Quaternion.Euler(_swing * 4f, step * 2.4f * _swing, step * 1.2f * _swing);
            _torso.localPosition = new Vector3(0f, breath, _swing * 0.012f);
        }

        void OnDestroy()
        {
            for (int i = 0; i < _trash.Count; i++)
                if (_trash[i] != null) Destroy(_trash[i]);
            _trash.Clear();
        }

        // ==================================================================
        //  геометрия: сечения, лофт и коробки
        // ==================================================================

        /// <summary>Одно сечение лофта: высота и два радиуса (эллипс) + сдвиги.</summary>
        struct Slice
        {
            public float y, rx, rz, z, x;

            public Slice(float y, float rx, float rz, float z = 0f, float x = 0f)
            {
                this.y = y; this.rx = rx; this.rz = rz; this.z = z; this.x = x;
            }
        }

        /// <summary>Сборщик низкополигональной геометрии: вершины, UV, треугольники.</summary>
        sealed class Sculpt
        {
            readonly List<Vector3> _v = new List<Vector3>();
            readonly List<Vector2> _uv = new List<Vector2>();
            readonly List<int> _t = new List<int>();

            public void Loft(Slice[] s, int sides, bool capBottom, bool capTop)
            {
                if (s == null || s.Length < 2 || sides < 3) return;
                for (int k = 0; k < s.Length - 1; k++)
                {
                    for (int j = 0; j < sides; j++)
                    {
                        // У каждого квадрата свои вершины: RecalculateNormals даёт
                        // плоские грани — гранёный low-poly силуэт, как в референсах.
                        Vector3 a = Ring(s[k], sides, j);
                        Vector3 b = Ring(s[k], sides, j + 1);
                        Vector3 c = Ring(s[k + 1], sides, j + 1);
                        Vector3 d = Ring(s[k + 1], sides, j);
                        Vector2 uv = new Vector2((float)j / sides, (float)k / (s.Length - 1));
                        // обход (a, c, b) + (a, d, c) даёт нормаль НАРУЖУ
                        Tri(a, c, b, uv);
                        Tri(a, d, c, uv);
                    }
                }
                if (capBottom) Cap(s[0], sides, false);
                if (capTop) Cap(s[s.Length - 1], sides, true);
            }

            /// <summary>Точка кольца сечения; j может выйти за sides — берём по модулю.</summary>
            static Vector3 Ring(Slice c, int sides, int j)
            {
                float a = 2f * Mathf.PI * ((j % sides) + 0.5f) / sides;
                return new Vector3(c.x + Mathf.Cos(a) * c.rx, c.y, c.z + Mathf.Sin(a) * c.rz);
            }

            void Cap(Slice c, int sides, bool up)
            {
                Vector3 center = new Vector3(c.x, c.y, c.z);
                for (int j = 0; j < sides; j++)
                {
                    Vector3 a = Ring(c, sides, j);
                    Vector3 b = Ring(c, sides, j + 1);
                    // верхняя крышка смотрит вверх: (центр, b, a); нижняя — (центр, a, b)
                    if (up) Tri(center, b, a, new Vector2(0.5f, 0.5f));
                    else Tri(center, a, b, new Vector2(0.5f, 0.5f));
                }
            }

            void Tri(Vector3 a, Vector3 b, Vector3 c, Vector2 uv)
            {
                int i = _v.Count;
                _v.Add(a); _v.Add(b); _v.Add(c);
                _uv.Add(uv); _uv.Add(uv); _uv.Add(uv);
                _t.Add(i); _t.Add(i + 1); _t.Add(i + 2);
            }

            public void Box(Vector3 center, Vector3 size)
            {
                float hx = size.x * 0.5f, hy = size.y * 0.5f, hz = size.z * 0.5f;
                Vector3 c = center;
                Quad(c + new Vector3(hx, -hy, hz), c + new Vector3(hx, -hy, -hz),
                     c + new Vector3(hx, hy, -hz), c + new Vector3(hx, hy, hz));
                Quad(c + new Vector3(-hx, -hy, -hz), c + new Vector3(-hx, -hy, hz),
                     c + new Vector3(-hx, hy, hz), c + new Vector3(-hx, hy, -hz));
                Quad(c + new Vector3(-hx, hy, hz), c + new Vector3(hx, hy, hz),
                     c + new Vector3(hx, hy, -hz), c + new Vector3(-hx, hy, -hz));
                Quad(c + new Vector3(-hx, -hy, -hz), c + new Vector3(hx, -hy, -hz),
                     c + new Vector3(hx, -hy, hz), c + new Vector3(-hx, -hy, hz));
                Quad(c + new Vector3(-hx, -hy, hz), c + new Vector3(hx, -hy, hz),
                     c + new Vector3(hx, hy, hz), c + new Vector3(-hx, hy, hz));
                Quad(c + new Vector3(hx, -hy, -hz), c + new Vector3(-hx, -hy, -hz),
                     c + new Vector3(-hx, hy, -hz), c + new Vector3(hx, hy, -hz));
            }

            void Quad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
            {
                int i = _v.Count;
                _v.Add(p0); _v.Add(p1); _v.Add(p2); _v.Add(p3);
                _uv.Add(new Vector2(0f, 0f)); _uv.Add(new Vector2(1f, 0f));
                _uv.Add(new Vector2(1f, 1f)); _uv.Add(new Vector2(0f, 1f));
                _t.Add(i); _t.Add(i + 1); _t.Add(i + 2);
                _t.Add(i); _t.Add(i + 2); _t.Add(i + 3);
            }

            public Mesh ToMesh(string name)
            {
                var m = new Mesh { name = name };
                m.SetVertices(_v);
                m.SetUVs(0, _uv);
                m.SetTriangles(_t, 0);
                m.RecalculateNormals();
                return m;
            }
        }
    }
}
