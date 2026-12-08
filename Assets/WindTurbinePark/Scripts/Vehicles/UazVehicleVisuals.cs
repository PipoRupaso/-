using System.Collections.Generic;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Всё, что видно, но не влияет на физику: колёса (ход подвески, поворот, вращение), фары и стоп-сигналы,
    /// следы юза. Работает в LateUpdate, после физики и интерполяции Rigidbody.
    ///
    /// Колёсо в модели — узел wheel_XX (шина, диск и ступица внутри). Мы двигаем узел целиком:
    ///   положение = верх хода − ось стойки × (ход − сжатие);
    ///   поворот   = корень · руль (вокруг вертикали) · качение (вокруг оси X машины) · исходный поворот узла.
    /// Положительное вращение вокруг оси X в Unity катит колесо вперёд.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(UazVehicle))]
    public class UazVehicleVisuals : MonoBehaviour
    {
        [Header("Фары и сигналы")]
        public bool lights = true;
        [Tooltip("Дальность света фар, м")]
        public float headlightRange = 42f;
        public float headlightIntensity = 3.2f;
        public float headlightAngle = 64f;
        [Tooltip("Динамические тени двух фар дороги для видеокарты; включайте вручную после проверки производительности")]
        public bool headlightShadows = false;
        [Header("Стоп-сигналы")]
        [Tooltip("Дальность света стоп-сигналов, м")]
        public float tailLightRange = 7.5f;
        [Tooltip("Яркость стоп-сигналов: светят на землю и кузов сзади")]
        public float tailLightIntensity = 2.4f;
        [Tooltip("Угол конуса стоп-сигнала, градусы (широкий — светятся оба фонаря)")]
        public float tailLightAngle = 110f;
        [Tooltip("Габариты (задний свет при включённых фарах) тоже светят, но слабее")]
        public bool tailAsSidelights = true;

        [Tooltip("Мягкий ореол и расходящиеся лучи, когда камера смотрит на включённые фары")]
        [Range(0f, 2f)] public float headlightGlare = 0.55f;

        [Header("Трава")]
        [Tooltip("Приминать траву под машиной, не удаляя её")]
        public bool clearGrass = true;
        [Tooltip("Запас вокруг кузова по бокам и по длине, м")]
        public Vector2 clearMargin = new Vector2(0.28f, 0.22f);

        bool _grassBoxSet;

        [Header("Следы юза")]
        public bool skidMarks = true;
        [Tooltip("Сколько секунд держится след")]
        public float skidLifetime = 18f;
        [Tooltip("Порог скольжения шины, с которого рисуется след (0…1)")]
        public float skidThreshold = 0.4f;
        public int maxTrails = 80;

        UazVehicle _car;
        readonly float[] _visComp = new float[4];
        readonly Vector3[] _lastGrassContact = new Vector3[4];
        readonly bool[] _hasGrassContact = new bool[4];

        // свет
        Light[] _head = new Light[2];
        // Стоп-сигналы: два широких «фонаря» светят назад и подсвечивают
        // землю, траву и кузов сзади, когда нажат тормоз.
        Light[] _tail = new Light[2];
        float _tailFade;
        Renderer[] _headR = new Renderer[0];
        Renderer[] _tailR = new Renderer[0];
        MaterialPropertyBlock _mpb;
        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        int _lightState = -1;
        float _headlightFade;
        Mesh _glareMesh;
        Material _glareMaterial;
        MaterialPropertyBlock _glareBlock;
        readonly MeshRenderer[] _glare = new MeshRenderer[2];
        Camera _glareCamera;
        float _cameraRetry;
        static readonly int GlareStrengthId = Shader.PropertyToID("_Strength");

        // следы
        TrailRenderer[] _cur = new TrailRenderer[4];
        readonly Queue<TrailRenderer> _all = new Queue<TrailRenderer>();
        Transform _skidRoot;
        Material _skidMat;
        bool _skidReady;

        void Start()
        {
            _car = GetComponent<UazVehicle>();
            if (!_car.IsReady) { enabled = false; return; }
            ParkFind.ConfigureMetalGlints(GetComponentsInChildren<Renderer>(true));
            for (int i = 0; i < 4; i++) _visComp[i] = _car.Wheels[i].compression;
            if (lights) BuildLights();
            if (GetComponent<UazVehicleDebris>() == null) gameObject.AddComponent<UazVehicleDebris>();
        }

        void OnDestroy()
        {
            if (_skidRoot != null) Destroy(_skidRoot.gameObject);
            if (_glareMesh != null) Destroy(_glareMesh);
            if (_glareMaterial != null) Destroy(_glareMaterial);
            ReleaseGrassBox();
        }

        void OnDisable()
        {
            ReleaseGrassBox();
            GrassInstancer.ClearGrassHeadlights();
            for (int i = 0; i < _hasGrassContact.Length; i++) _hasGrassContact[i] = false;
        }

        /// <summary>Убрать «лысый» прямоугольник травы, если его поставила эта машина.</summary>
        void ReleaseGrassBox()
        {
            if (!_grassBoxSet) return;
            _grassBoxSet = false;
            GrassInstancer.ClearClearBox();
        }

        // ================================================================== свет
        Renderer[] FindRenderers(string a, string b)
        {
            var list = new List<Renderer>();
            string[] names = { a, b };
            for (int i = 0; i < 2; i++)
            {
                Transform t = UazVehicle.FindDeep(_car.model, names[i]);
                if (t == null) continue;
                Renderer r = t.GetComponent<Renderer>();
                if (r != null) list.Add(r);
            }
            return list.ToArray();
        }

        void BuildLights()
        {
            _mpb = new MaterialPropertyBlock();
            _headR = FindRenderers("headlight_L", "headlight_R");
            _tailR = FindRenderers("taillight_L", "taillight_R");
            string[] names = { "headlight_L", "headlight_R" };
            for (int i = 0; i < 2; i++)
            {
                Transform node = UazVehicle.FindDeep(_car.model, names[i]);
                Vector3 lp = node != null ? _car.LocalCenterOf(node) : new Vector3(i == 0 ? 0.5f : -0.5f, 1.04f, 2.1f);
                var go = new GameObject("Headlight_" + (i == 0 ? "L" : "R"));
                go.transform.SetParent(_car.transform, false);
                go.transform.localPosition = lp + new Vector3(0f, 0f, 0.12f);
                go.transform.localRotation = Quaternion.Euler(3f, 0f, 0f);
                var l = go.AddComponent<Light>();
                l.type = LightType.Spot;
                l.range = headlightRange;
                l.spotAngle = headlightAngle;
                l.innerSpotAngle = headlightAngle * 0.35f; // мягкий широкий переход от яркого центра к краю
                l.intensity = headlightIntensity;
                l.color = new Color(1f, 1f, 1f);
                l.shadows = headlightShadows ? LightShadows.Soft : LightShadows.None;
                l.enabled = false;
                _head[i] = l;
            }
            BuildTailLights();
            BuildGlare();
        }

        /// <summary>
        /// Два источника света в задних фонарях.
        ///
        /// Зачем: раньше стоп-сигналы были только «светящимися квадратиками»
        /// (эмиссия в текстуре) — они ничего не освещали. Нажал тормоз ночью,
        /// а земля и трава за машиной остаются чёрными. Теперь у каждого
        /// фонаря есть широкий конус назад: он подсвечивает землю, траву и
        /// корму кузова. Тени у них выключены — два лишних теневых источника
        /// дороги, а разница не видна.
        /// </summary>
        void BuildTailLights()
        {
            string[] names = { "taillight_L", "taillight_R" };
            for (int i = 0; i < 2; i++)
            {
                Transform node = UazVehicle.FindDeep(_car.model, names[i]);
                Vector3 lp = node != null ? _car.LocalCenterOf(node)
                          : new Vector3(i == 0 ? 0.62f : -0.62f, 0.98f, -2.2f);
                var go = new GameObject("Taillight_" + (i == 0 ? "L" : "R"));
                go.transform.SetParent(_car.transform, false);
                go.transform.localPosition = lp + new Vector3(0f, 0f, -0.10f);
                // Конус НАЗАД и немного вниз: разворот на 180° вокруг Y, иначе
                // конус смотрел бы вперёд, как у фар. Небольшой наклон вниз —
                // чтобы свет ложился на землю за кормой.
                go.transform.localRotation = Quaternion.Euler(14f, 180f + (i == 0 ? 8f : -8f), 0f);
                var l = go.AddComponent<Light>();
                l.type = LightType.Spot;
                l.range = tailLightRange;
                l.spotAngle = tailLightAngle;
                l.innerSpotAngle = tailLightAngle * 0.55f;
                l.intensity = tailLightIntensity;
                // красный стоп-сигнал: свет именно красный, не белый
                l.color = new Color(1f, 0.16f, 0.10f);
                l.shadows = LightShadows.None;
                l.renderMode = LightRenderMode.ForcePixel;   // вперёд по умолчанию — свет виден на всех поверхностях
                l.enabled = false;
                _tail[i] = l;
            }
        }

        void BuildGlare()
        {
            Shader shader = Resources.Load<Shader>("VehiclesFX/HeadlightGlare");
            if (shader == null) shader = Shader.Find("WindTurbinePark/HeadlightGlare");
            if (shader == null || !shader.isSupported) return;
            _glareMaterial = new Material(shader);
            _glareBlock = new MaterialPropertyBlock();
            _glareMesh = new Mesh { name = "HeadlightGlare" };
            _glareMesh.SetVertices(new List<Vector3> {
                new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, -0.5f, 0),
                new Vector3(0.5f, 0.5f, 0), new Vector3(-0.5f, 0.5f, 0) });
            _glareMesh.SetUVs(0, new List<Vector2> { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) });
            _glareMesh.SetTriangles(new List<int> { 0, 2, 1, 0, 3, 2 }, 0);
            _glareMesh.bounds = new Bounds(Vector3.zero, Vector3.one);
            for (int i = 0; i < 2; i++)
            {
                var go = new GameObject("HeadlightGlare_" + i);
                go.transform.SetParent(_head[i].transform, false);
                go.transform.localPosition = new Vector3(0f, 0f, -0.10f);
                go.AddComponent<MeshFilter>().sharedMesh = _glareMesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = _glareMaterial;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.enabled = false;
                _glare[i] = mr;
            }
        }

        void UpdateGlare(float dt)
        {
            if (_glareMaterial == null) return;
            if (_glareCamera == null)
            {
                _cameraRetry -= dt;
                if (_cameraRetry <= 0f)
                {
                    _cameraRetry = 0.5f;
                    var player = ParkFind.First<PlayerClimber>();
                    _glareCamera = player != null ? player.view : null;
                    if (_glareCamera == null) _glareCamera = Camera.main;
                }
            }
            for (int i = 0; i < _glare.Length; i++)
            {
                MeshRenderer mr = _glare[i];
                if (mr == null) continue;
                if (!lights || _headlightFade <= 0.001f || _glareCamera == null || headlightGlare <= 0f)
                { mr.enabled = false; continue; }
                Vector3 towardCamera = _glareCamera.transform.position - mr.transform.position;
                float distance = towardCamera.magnitude;
                if (distance < 0.2f) { mr.enabled = false; continue; }
                float facing = Vector3.Dot(_head[i].transform.forward, towardCamera / distance);
                float visible = Mathf.Clamp01((facing - 0.1f) / 0.55f);
                if (visible <= 0f) { mr.enabled = false; continue; }
                mr.enabled = true;
                mr.transform.rotation = Quaternion.LookRotation(towardCamera / distance, _glareCamera.transform.up);
                float size = Mathf.Clamp(distance * 0.42f, 1.6f, 25f);
                mr.transform.localScale = Vector3.one * size;
                _glareBlock.Clear();
                _glareBlock.SetFloat(GlareStrengthId, headlightGlare * visible * _headlightFade);
                mr.SetPropertyBlock(_glareBlock);
            }
        }

        void SetTint(Renderer[] rs, Color c, Color emission)
        {
            if (rs == null) return;
            for (int i = 0; i < rs.Length; i++)
            {
                if (rs[i] == null) continue;
                _mpb.Clear();
                _mpb.SetColor(ColorId, c);
                _mpb.SetColor(EmissionId, emission);
                rs[i].SetPropertyBlock(_mpb);
            }
        }

        void UpdateLights()
        {
            if (!lights || _mpb == null) return;
            int state = (_car.Headlights ? 1 : 0) | (_car.BrakeLights ? 2 : 0) | (_car.Reversing ? 4 : 0);
            _headlightFade = Mathf.MoveTowards(_headlightFade, _car.Headlights ? 1f : 0f, Time.deltaTime / 0.35f);
            for (int i = 0; i < 2; i++) if (_head[i] != null)
            {
                _head[i].enabled = _headlightFade > 0.001f;
                _head[i].intensity = headlightIntensity * _headlightFade;
            }
            // Яркость линз, бликов и светильников меняется синхронно.
            float glow = 2.2f * _headlightFade;
            SetTint(_headR, Color.white, new Color(glow, glow, glow, 1f));

            // ---- стоп-сигналы: светят, пока горит стоп (или габарит)
            float want = 0f;
            if (_car.BrakeLights) want = 1f;
            else if (tailAsSidelights && _car.Headlights) want = 0.35f;   // габаритный огонь
            float speed = want > _tailFade ? 18f : 9f;                    // вспыхивает быстро, гаснет мягче
            _tailFade = Mathf.MoveTowards(_tailFade, want, speed * Time.deltaTime);
            for (int i = 0; i < 2; i++)
            {
                if (_tail[i] == null) continue;
                _tail[i].enabled = _tailFade > 0.02f;
                _tail[i].intensity = tailLightIntensity * _tailFade;
            }
            if (state == _lightState) return;
            _lightState = state;
            Color tail = _car.BrakeLights ? new Color(2.8f, 0.55f, 0.5f, 1f)
                        : (_car.Headlights ? new Color(1.5f, 0.8f, 0.75f, 1f) : Color.white);
            SetTint(_tailR, tail, Color.black);
        }

        // ================================================================== колёса
        void LateUpdate()
        {
            if (_car == null || !_car.IsReady) return;
            float dt = Time.deltaTime;
            Transform root = _car.transform;
            float travel = _car.tuning.travel;
            float kSmooth = 1f - Mathf.Exp(-45f * dt);
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _car.Wheels[i];
                if (w.visual == null) continue;
                _visComp[i] = Mathf.Lerp(_visComp[i], w.compression, kSmooth);
                Vector3 hub = w.topLocal - Vector3.up * (travel - _visComp[i]);
                w.visual.position = root.TransformPoint(hub);
                w.visual.rotation = root.rotation
                                  * Quaternion.AngleAxis(w.steerAngle * Mathf.Rad2Deg, Vector3.up)
                                  * Quaternion.AngleAxis(w.spinAngle * Mathf.Rad2Deg, Vector3.right)
                                  * w.visualBaseRot;
            }
            UpdateGrassContacts();
            UpdateLights();
            UpdateGlare(dt);
            if (lights && _headlightFade > 0.001f && _head[0] != null && _head[1] != null)
                GrassInstancer.SetGrassHeadlights(_head[0].transform.position, _head[1].transform.position,
                                                _head[0].transform.forward, headlightRange, headlightIntensity * _headlightFade);
            else GrassInstancer.ClearGrassHeadlights();
            if (skidMarks) UpdateSkids();
            // габарит машины траве: «лысый» прямоугольник под кузовом (у модели кузов ±0,94 м по бокам, ±2,3 м с бамперами)
            if (clearGrass)
            {
                GrassInstancer.SetClearBox(root.position, root.forward, 0.94f + clearMargin.x, 2.30f + clearMargin.y);
                _grassBoxSet = true;
            }
            else ReleaseGrassBox();
        }

        void UpdateGrassContacts()
        {
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _car.Wheels[i];
                bool onGrass = w.grounded && w.surfaceType == UazSurfaceType.Grass;
                if (onGrass)
                {
                    Vector3 prev = _hasGrassContact[i] ? _lastGrassContact[i] : w.contactPoint;
                    Vector3 delta = w.contactPoint - prev;
                    if (!_hasGrassContact[i] || delta.sqrMagnitude >= 0.01f)
                    {
                        GrassInstancer.MarkWheel(prev, w.contactPoint, w.forwardDir);
                        _lastGrassContact[i] = w.contactPoint;
                    }
                }
                _hasGrassContact[i] = onGrass;
            }
        }

        // ================================================================== следы юза
        void PrepareSkids()
        {
            _skidReady = true;
            // ПОЧЕМУ НЕ RetroPS1 (было причиной ярко-розового прямоугольника
            // под машиной): у него _MainTex по умолчанию белая, текстуру ленте
            // никто не назначал, а шейдер писал в глубину (ZWrite On) — вместо
            // тёмного следа получался резкий по краям розовый блок. Теперь у
            // следа свой прозрачный unlit-шейдер в Resources (VehiclesFX/SkidMark):
            // его не срезает стриппинг шейдеров в собранной игре.
            Shader sh = Resources.Load<Shader>("VehiclesFX/SkidMark");
            if (sh == null) sh = Shader.Find("WindTurbinePark/SkidMark");
            // запасной путь, если папку Resources из проекта убрали
            if (sh == null) sh = Shader.Find("Sprites/Default");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null)
            {
                // без материала лента рисовалась бы магентой («нет шейдера»)
                skidMarks = false;
                _skidMat = null;
                return;
            }
            _skidMat = new Material(sh);
            _skidMat.name = "M_skid";
            // тёмный, но не абсолютно чёрный: на ночной траве след должен читаться
            if (_skidMat.HasProperty("_Color")) _skidMat.SetColor("_Color", new Color(0.045f, 0.045f, 0.05f, 0.8f));
            if (_skidMat.HasProperty("_TintColor")) _skidMat.SetColor("_TintColor", new Color(0.045f, 0.045f, 0.05f, 0.8f));
            if (_skidMat.HasProperty("_MainTex")) _skidMat.SetTexture("_MainTex", Texture2D.whiteTexture);
            _skidMat.renderQueue = 2450;                 // прозрачные следы — после земли и травы
            _skidMat.mainTexture = Texture2D.whiteTexture;
            var rootGo = new GameObject("SkidMarks");
            _skidRoot = rootGo.transform;
        }

        TrailRenderer NewTrail()
        {
            var go = new GameObject("Skid");
            go.transform.SetParent(_skidRoot, false);
            var tr = go.AddComponent<TrailRenderer>();
            if (_skidMat == null) { Destroy(go); return null; }
            tr.sharedMaterial = _skidMat;
            tr.time = skidLifetime;
            tr.startWidth = Mathf.Max(0.1f, _car.tuning.wheelRadius * 0.62f);
            tr.endWidth = tr.startWidth;
            tr.minVertexDistance = 0.3f;
            tr.alignment = LineAlignment.TransformZ;
            tr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            tr.emitting = true;
            _all.Enqueue(tr);
            while (_all.Count > maxTrails)
            {
                TrailRenderer old = _all.Dequeue();
                if (old != null) Destroy(old.gameObject);
            }
            return tr;
        }

        void UpdateSkids()
        {
            if (!_skidReady) PrepareSkids();
            if (!skidMarks) return;
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _car.Wheels[i];
                bool want = w.grounded && w.skid > skidThreshold && w.surface.marks && _car.Speed > 1.5f;
                if (want)
                {
                    if (_cur[i] == null) _cur[i] = NewTrail();
                    if (_cur[i] == null) continue;
                    Transform t = _cur[i].transform;
                    t.position = w.contactPoint + Vector3.up * 0.03f;
                    t.rotation = Quaternion.LookRotation(Vector3.up, w.forwardDir);
                }
                else if (_cur[i] != null)
                {
                    _cur[i].emitting = false;
                    _cur[i].autodestruct = true;     // уберётся сама, когда след догорит
                    _cur[i] = null;
                }
            }
        }
    }
}
