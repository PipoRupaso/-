using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Физика «буханки»: Rigidbody + 4 независимые подвески на лучах (пружина, амортизатор, отбойник, стабилизаторы),
    /// шина с кругом трения и срывом в юз, колёса с собственной угловой скоростью и инерцией, двигатель с кривой
    /// момента, автомат на 4 передачи + задний ход, раздатка с понижающей, тормоза с АБС и ручником, руль
    /// с Аккерманом и ограничением по скорости, сопротивление воздуха, стояночное удержание.
    ///
    /// Управление (читается ТОЛЬКО через ParkInput): W/S — газ и тормоз (на стоянке S даёт задний ход), A/D — руль,
    /// Пробел — ручник, L — фары, X — понижающая передача, H — сигнал, R (держать) — поставить на колёса.
    /// Машина слушает клавиатуру только пока в ней есть водитель (SetDriver(true), это делает UazVehicleEntry по F).
    ///
    /// Устройство модели: у корня должен быть дочерний объект с импортированной моделью, в которой есть узлы
    /// wheel_FL, wheel_FR, wheel_RL, wheel_RR (ступицы колёс). Всё остальное (геометрия подвески, коллайдеры,
    /// сторона водителя) считается по этим узлам.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Rigidbody))]
    [DefaultExecutionOrder(-80)]
    public class UazVehicle : MonoBehaviour
    {
        [Header("Модель и тюнинг")]
        [Tooltip("Корень импортированной модели. Если пусто — берётся дочерний объект, внутри которого есть wheel_FL")]
        public Transform model;
        public UazTuning tuning = new UazTuning();

        [Header("Ввод")]
        [Tooltip("Читать клавиатуру (когда в машине есть водитель). Выключить, если машиной управляет другой код")]
        public bool keyboardInput = true;
        [Tooltip("Собрать коллайдеры кузова, если их нет")]
        public bool buildColliders = true;
        public bool drawGizmos = true;

        // команды водителя (до сглаживания): с клавиатуры или извне (тесты, ИИ)
        [HideInInspector] public float cmdThrottle;
        [HideInInspector] public float cmdBrake;
        [HideInInspector] public float cmdSteer;
        [HideInInspector] public float cmdHandbrake;
        /// <summary>+1 — вперёд, -1 — назад (что водитель хочет; задаёт ReadKeyboard).</summary>
        [HideInInspector] public int cmdDirection = 1;

        // ------------------------------------------------------------------ состояние для других компонентов
        public Rigidbody Body { get { return _rb; } }
        public UazWheel[] Wheels { get { return _w; } }
        public UazDrivetrain Drive { get { return _drive; } }
        public bool IsReady { get { return _ready; } }
        public bool HasDriver { get { return _hasDriver; } }
        public bool EngineRunning { get { return _drive != null && _drive.EngineRunning; } }
        public float Throttle { get { return _throttle; } }
        public float Brake { get { return _brake; } }
        public float Steer { get { return _steer; } }
        public float Handbrake { get { return _handbrake; } }
        public float ForwardSpeed { get { return _forwardSpeed; } }
        public float LateralSpeed { get { return _lateralSpeed; } }
        public float Speed { get { return _speed; } }
        public float SpeedKmh { get { return _speed * 3.6f; } }
        public float YawRate { get { return _yawRate; } }
        public float Rpm { get { return _drive != null ? _drive.Rpm : 0f; } }
        public int Gear { get { return _drive != null ? _drive.Gear : 0; } }
        public string GearLabel { get { return _drive != null ? _drive.GearLabel() : "N"; } }
        public bool LowRange { get { return _drive != null && _drive.LowRange; } }
        public bool Shifting { get { return _drive != null && _drive.Shifting; } }
        public bool LimiterActive { get { return _drive != null && _drive.LimiterActive; } }
        public int GroundedWheels { get { return _grounded; } }
        public float MaxSkid { get { return _maxSkid; } }
        public bool Reversing { get { return _drive != null && _drive.Gear < 0; } }
        public bool BrakeLights { get { return _brake > 0.05f || _handbrake > 0.3f; } }
        public bool Headlights;
        public bool HornOn;
        public float ImpactEnergy;
        public float RollAngle { get { return _rollDeg; } }
        public float PitchAngle { get { return _pitchDeg; } }
        public bool Parked { get { return _parked; } }
        /// <summary>+1 — водитель справа от оси машины (локальный x &gt; 0), -1 — слева.</summary>
        public float DriverSide { get { return _driverSide; } }
        /// <summary>Глаза водителя в системе машины.</summary>
        public Vector3 EyeLocal { get { return _eyeLocal; } }
        public Transform Seat { get { return _seat; } }
        public string Status { get { return _statusTime > 0f ? _status : null; } }
        public float Wheelbase { get { return _wheelbase; } }
        public float Track { get { return _track; } }
        /// <summary>Скорость центра масс в мировых координатах.</summary>
        public Vector3 Velocity { get { return GetVelocity(); } }

        // ------------------------------------------------------------------ внутреннее
        Rigidbody _rb;
        UazWheel[] _w = new UazWheel[4];
        UazDrivetrain _drive;
        Transform _seat;
        bool _ready;
        bool _hasDriver;
        float _g = 9.81f;
        float _wheelbase = 2.3f, _track = 1.56f;
        float _driverSide = -1f;
        Vector3 _eyeLocal = new Vector3(-0.32f, 1.68f, 1.12f);
        float _frontZ, _rearZ;
        // соответствие «координаты модели (tools/uaz/dims.py) → система машины»: знак X (зеркало при импорте DAE) и сдвиг
        float _mapSx = 1f;
        Vector3 _mapOffset = Vector3.zero;

        float _throttle, _brake, _steer, _handbrake;
        float _forwardSpeed, _lateralSpeed, _speed, _yawRate, _upDot;
        float _rollDeg, _pitchDeg, _maxSkid;
        int _grounded;
        int _direction = 1;
        float[] _weight = new float[4];
        float[] _reflected = new float[4];

        // стояночное удержание
        bool _parked;
        Vector3 _parkAnchor;
        Quaternion _parkRot;
        // подстраховка
        Vector3 _safePos;
        Quaternion _safeRot = Quaternion.identity;
        float _safeTimer;
        float _uprightHold;
        bool _wantToggleLights, _wantToggleRange, _wantUpright;
        string _status;
        float _statusTime;

        // ================================================================== запуск
        void Awake()
        {
            _rb = GetComponent<Rigidbody>();
            tuning.Sanitize();
            SetupModel();
            if (!_ready) return;
            ConfigureBody();
            if (buildColliders) BuildBodyColliders();
            _drive = new UazDrivetrain(tuning);
            ResetWheels();
            _safePos = transform.position;
            _safeRot = transform.rotation;
            UazSurfaces.EnsureRoadColliders();
        }

        void OnValidate()
        {
            if (tuning == null) return;
            tuning.Sanitize();
            if (Application.isPlaying && _ready) ApplyTuning();      // правка числа в Инспекторе во время игры действует сразу
        }

        /// <summary>
        /// Применить изменённые числа Tuning к уже собранной машине: масса, центр масс, инерция, ход и прогиб подвески,
        /// жёсткость и демпфирование пружин. Всё остальное (шины, двигатель, коробка, тормоза, руль) читается из Tuning
        /// на каждом шаге и подхватывается без этого вызова. Радиус колеса и размеры модели меняются только при запуске.
        /// </summary>
        public void ApplyTuning()
        {
            if (!_ready || _rb == null) return;
            tuning.Sanitize();
            ConfigureBody();
            RecomputeSuspension();
        }

        /// <summary>Найти модель и колёса, посчитать геометрию подвески. Можно вызвать повторно после смены модели.</summary>
        public void SetupModel()
        {
            _ready = false;
            if (model == null) model = FindModelRoot();
            if (model == null)
            {
                Debug.LogError("[Буханка] нет модели: у объекта должен быть дочерний узел с wheel_FL/FR/RL/RR");
                enabled = false;
                return;
            }
            string[] names = { "wheel_FL", "wheel_FR", "wheel_RL", "wheel_RR" };
            for (int i = 0; i < 4; i++)
            {
                Transform wt = FindDeep(model, names[i]);
                if (wt == null)
                {
                    Debug.LogError("[Буханка] в модели нет узла " + names[i] + " — колёса не найдены, физика выключена");
                    enabled = false;
                    return;
                }
                if (_w[i] == null) _w[i] = new UazWheel();
                _w[i].name = names[i];
                _w[i].front = i < 2;
                _w[i].visual = wt;
            }

            // страховка: если Unity потеряла матрицы узлов колёс в DAE (как с ВЭУ — см. FixNodeTransforms в WtgTools),
            // все четыре колеса лежат в одной точке; тогда ставим их на место по размерам модели
            if (RepairWheelPoses(model))
                Debug.LogWarning("[Буханка] позы узлов колёс не совпали с расчётными (Unity потеряла матрицы DAE) — расставил по размерам модели");

            // нос модели должен смотреть в +Z корня: у импортёров бывает разворот на 180°
            Vector3 fl = transform.InverseTransformPoint(_w[0].visual.position);
            Vector3 fr = transform.InverseTransformPoint(_w[1].visual.position);
            Vector3 rl = transform.InverseTransformPoint(_w[2].visual.position);
            Vector3 rr = transform.InverseTransformPoint(_w[3].visual.position);
            if ((fl.z + fr.z) * 0.5f < (rl.z + rr.z) * 0.5f)
            {
                model.localRotation = Quaternion.Euler(0f, 180f, 0f) * model.localRotation;
                fl = transform.InverseTransformPoint(_w[0].visual.position);
                fr = transform.InverseTransformPoint(_w[1].visual.position);
                rl = transform.InverseTransformPoint(_w[2].visual.position);
                rr = transform.InverseTransformPoint(_w[3].visual.position);
            }
            // начало координат корня — в центре колёсной базы, на уровне земли при статической посадке
            Vector3 mid = (fl + fr + rl + rr) * 0.25f;
            Vector3 shift = new Vector3(mid.x, mid.y - tuning.wheelRadius, mid.z);
            if (shift.sqrMagnitude > 1e-6f)
            {
                model.localPosition -= shift;
                fl -= shift; fr -= shift; rl -= shift; rr -= shift;
            }
            Vector3[] hubs = { fl, fr, rl, rr };
            _frontZ = (fl.z + fr.z) * 0.5f;
            _rearZ = (rl.z + rr.z) * 0.5f;
            // Колесо wheel_FL в модели стоит в (+0,78; 0,46; +1,15): по тому, где оно оказалось, находим знак X (Unity при импорте
            // DAE отражает ось X, и тогда левый борт — это −X) и сдвиг начала координат. Нос уже развёрнут в +Z выше.
            _mapSx = fl.x >= 0f ? 1f : -1f;
            _mapOffset = new Vector3(fl.x - _mapSx * ModelHubX, fl.y - ModelHubY, fl.z - ModelHubZ);
            _wheelbase = Mathf.Max(0.5f, _frontZ - _rearZ);
            _track = Mathf.Max(0.5f, Mathf.Abs(fl.x - fr.x));

            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _w[i];
                w.radius = tuning.wheelRadius;
                w.restHubLocal = hubs[i];
                w.side = hubs[i].x >= 0f ? 1f : -1f;
                w.visualBaseRot = Quaternion.Inverse(transform.rotation) * w.visual.rotation;
            }
            RecomputeSuspension();

            // сторона водителя — по левой передней двери модели (в УАЗ левое руление)
            _driverSide = _w[0].side;
            Transform door = FindDeep(model, "door_front_L");
            if (door != null && door.GetComponent<MeshFilter>() != null)
                _driverSide = LocalCenterOf(door).x >= 0f ? 1f : -1f;
            _eyeLocal = FromModel(UazVehicleCockpit.Eye);                  // глаза водителя — точка из модели салона
            if (_seat == null)
            {
                var seatGo = new GameObject("Seat");
                _seat = seatGo.transform;
                _seat.SetParent(transform, false);
            }
            _seat.localPosition = _eyeLocal - Vector3.up * 1.55f;
            _seat.localRotation = Quaternion.identity;
            _ready = true;
        }

        /// <summary>
        /// Статические нагрузки на колёса по положению центра масс, верх хода, жёсткость и демпфирование пружин: всё, что
        /// зависит от массы, центра масс, хода, прогиба, springScale и демпфирования. Вызывается из SetupModel и ApplyTuning;
        /// ступицы (restHubLocal) и геометрию базы берёт уже посчитанные.
        /// </summary>
        void RecomputeSuspension()
        {
            _g = Mathf.Max(1f, Mathf.Abs(Physics.gravity.y));
            float frontFrac = Mathf.Clamp01((tuning.centerOfMass.z - _rearZ) / _wheelbase);
            float weight = tuning.mass * _g;
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _w[i];
                w.droop = w.front ? tuning.droopFront : tuning.droopRear;
                w.topLocal = w.restHubLocal + Vector3.up * (tuning.travel - w.droop);
                w.staticLoad = weight * (w.front ? frontFrac : 1f - frontFrac) * 0.5f;
                w.springRate = w.staticLoad / w.droop * tuning.springScale;
                float cornerMass = w.staticLoad / _g;
                float crit = 2f * Mathf.Sqrt(w.springRate * cornerMass);
                w.dampBump = crit * tuning.dampingBump;
                w.dampRebound = crit * tuning.dampingRebound;
            }
        }

        Transform FindModelRoot()
        {
            for (int i = 0; i < transform.childCount; i++)
            {
                Transform c = transform.GetChild(i);
                if (FindDeep(c, "wheel_FL") != null) return c;
            }
            if (FindDeep(transform, "wheel_FL") != null) return transform;
            return null;
        }

        /// <summary>Точка из координат модели (tools/uaz/dims.py: +X — левый борт, +Z — нос) в систему машины.</summary>
        public Vector3 FromModel(Vector3 p)
        {
            return new Vector3(_mapSx * p.x + _mapOffset.x, p.y + _mapOffset.y, p.z + _mapOffset.z);
        }

        /// <summary>Направление из координат модели в систему машины (без сдвига).</summary>
        public Vector3 FromModelDir(Vector3 d)
        {
            return new Vector3(_mapSx * d.x, d.y, d.z);
        }

        /// <summary>Поиск узла по имени на любой глубине (без учёта регистра).</summary>
        public static Transform FindDeep(Transform root, string nodeName)
        {
            if (root == null) return null;
            if (string.Equals(root.name, nodeName, System.StringComparison.OrdinalIgnoreCase)) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform r = FindDeep(root.GetChild(i), nodeName);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>Ступицы колёс в модели (tools/uaz/dims.py): ±0.78 м по X, 0.46 м по Y (= радиус шины), ±1.15 м по Z.</summary>
        public const float ModelHubX = 0.78f;
        public const float ModelHubY = 0.46f;
        public const float ModelHubZ = 1.15f;

        static readonly string[] WheelNodeNames = { "wheel_FL", "wheel_FR", "wheel_RL", "wheel_RR" };

        /// <summary>Центр меша узла в системе заданного узла-«рамки» (границы меша не зависят от поворота узла).</summary>
        static Vector3 CenterIn(Transform frame, Transform node)
        {
            var mf = node.GetComponent<MeshFilter>();
            Vector3 world = (mf != null && mf.sharedMesh != null) ? node.TransformPoint(mf.sharedMesh.bounds.center) : node.position;
            return frame.InverseTransformPoint(world);
        }

        /// <summary>
        /// Сверяет позы узлов wheel_* с расчётными (ступицы ±0.78 / 0.46 / ±1.15 м; левые колёса без поворота, правые —
        /// с поворотом на 180° вокруг Y, как записано в DAE, чтобы диск смотрел наружу) и, если хоть одно колесо
        /// не на месте, ставит все четыре. Так бывает, когда Unity теряет матрицы узлов DAE: колёса оказываются в одной
        /// точке (то же самое случалось с гондолой ВЭУ — см. FixNodeTransforms в WtgTools).
        /// Стороны и нос берутся из самих колёс, если они стоят «по углам», иначе — по мешам левых дверей модели, поэтому
        /// зеркальный импорт или разворот модели не мешают. Исправную модель не трогает.
        /// Вызывается из SetupModel (страховка в Play) и при сборке префаба, чтобы колёса были верны и в редакторе.
        /// Возвращает true, если пришлось чинить.
        /// </summary>
        public static bool RepairWheelPoses(Transform model)
        {
            if (model == null) return false;
            var nodes = new Transform[4];
            for (int i = 0; i < 4; i++)
            {
                nodes[i] = FindDeep(model, WheelNodeNames[i]);
                if (nodes[i] == null) return false;
            }
            // «рамка» — родитель колёс: в ней DAE записал их позы (разворот всей модели в неё не входит)
            Transform frame = nodes[0].parent != null ? nodes[0].parent : model;

            float leftSign = 1f, noseSign = 1f;
            Vector3 first = frame.InverseTransformPoint(nodes[0].position);
            if (Mathf.Abs(first.x) > 0.4f && Mathf.Abs(first.z) > 0.6f)
            {
                leftSign = first.x >= 0f ? 1f : -1f;                         // колесо FL уже стоит «по углу»
                noseSign = first.z >= 0f ? 1f : -1f;
            }
            else
            {
                Transform doorF = FindDeep(model, "door_front_L");
                Transform doorR = FindDeep(model, "door_rear_L");
                if (doorF != null && doorF.GetComponent<MeshFilter>() != null)
                {
                    Vector3 cf = CenterIn(frame, doorF);
                    if (Mathf.Abs(cf.x) > 0.05f) leftSign = cf.x >= 0f ? 1f : -1f;
                    if (doorR != null && doorR.GetComponent<MeshFilter>() != null)
                    {
                        Vector3 cr = CenterIn(frame, doorR);
                        if (Mathf.Abs(cf.z - cr.z) > 0.2f) noseSign = cf.z >= cr.z ? 1f : -1f;
                    }
                }
            }

            var targetPos = new Vector3[4];
            var targetRot = new Quaternion[4];
            bool inPlace = true;
            for (int i = 0; i < 4; i++)
            {
                bool front = i < 2;
                bool left = (i & 1) == 0;
                targetPos[i] = new Vector3((left ? leftSign : -leftSign) * ModelHubX, ModelHubY, (front ? noseSign : -noseSign) * ModelHubZ);
                targetRot[i] = left ? Quaternion.identity : Quaternion.Euler(0f, 180f, 0f);
                Vector3 lp = frame.InverseTransformPoint(nodes[i].position);
                Quaternion lq = Quaternion.Inverse(frame.rotation) * nodes[i].rotation;
                if ((lp - targetPos[i]).sqrMagnitude > 0.15f * 0.15f || Quaternion.Angle(lq, targetRot[i]) > 8f) inPlace = false;
            }
            if (inPlace) return false;

            for (int i = 0; i < 4; i++)
            {
                nodes[i].position = frame.TransformPoint(targetPos[i]);
                nodes[i].rotation = frame.rotation * targetRot[i];
            }
            return true;
        }

        void ConfigureBody()
        {
            _rb.mass = tuning.mass;
            _rb.automaticCenterOfMass = false;
            _rb.centerOfMass = tuning.centerOfMass;
            _rb.automaticInertiaTensor = false;
            _rb.inertiaTensor = tuning.inertia;
            _rb.inertiaTensorRotation = Quaternion.identity;
            _rb.useGravity = true;
            _rb.interpolation = RigidbodyInterpolation.Interpolate;
            _rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
            _rb.sleepThreshold = 0f;
            _rb.maxAngularVelocity = 6f;
        }

        /// <summary>
        /// Коллайдеры кузова — несколько боксов (нижняя часть, кабина, бамперы, «лыжа» под рамой). Лежат на слое
        /// Ignore Raycast, чтобы лучи колёс и камеры не упирались в свою же машину.
        /// </summary>
        void BuildBodyColliders()
        {
            if (transform.Find("Colliders") != null) return;
            var go = new GameObject("Colliders");
            go.transform.SetParent(transform, false);
            go.layer = 2;
            AddBox(go, new Vector3(0f, 1.02f, -0.03f), new Vector3(1.86f, 0.98f, 4.10f));      // нижняя часть кузова
            AddBox(go, new Vector3(0f, 1.82f, -0.10f), new Vector3(1.70f, 0.66f, 3.80f));      // кабина и крыша
            AddBox(go, new Vector3(0f, 0.64f, 2.06f), new Vector3(1.78f, 0.22f, 0.46f));       // передний бампер
            AddBox(go, new Vector3(0f, 0.64f, -2.12f), new Vector3(1.78f, 0.22f, 0.34f));      // задний бампер
            AddBox(go, new Vector3(0f, 0.39f, -0.10f), new Vector3(1.46f, 0.30f, 3.90f));      // рама и мосты
        }

        static void AddBox(GameObject parent, Vector3 center, Vector3 size)
        {
            var bc = parent.AddComponent<BoxCollider>();
            bc.center = center;
            bc.size = size;
        }

        void ResetWheels()
        {
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _w[i];
                w.compression = w.droop;
                w.compressionVelocity = 0f;
                w.omega = 0f;
                w.spinAngle = 0f;
                w.steerAngle = 0f;
                w.grounded = false;
                w.load = 0f;
                w.fx = 0f; w.fy = 0f; w.skid = 0f;
                w.surfaceType = UazSurfaceType.Default;
                w.surface = UazSurfaces.Get(UazSurfaceType.Default);
                w.visualDrop = w.droop;
            }
            _throttle = 0f; _brake = 0f; _steer = 0f; _handbrake = 1f;
            _parked = false;
        }

        // ================================================================== публичные команды
        /// <summary>Посадить/высадить водителя. С водителем — заводится двигатель и читается клавиатура.</summary>
        public void SetDriver(bool on)
        {
            if (!_ready || on == _hasDriver) return;
            _hasDriver = on;
            if (on)
            {
                _drive.StartEngine();
                cmdThrottle = 0f; cmdBrake = 0f; cmdSteer = 0f; cmdHandbrake = 0f; cmdDirection = 1;
            }
            else
            {
                _drive.StopEngine();
                cmdThrottle = 0f; cmdBrake = 0f; cmdSteer = 0f; cmdHandbrake = 1f;
                HornOn = false;
            }
        }

        public void ToggleHeadlights() { Headlights = !Headlights; }

        public void ToggleLowRange()
        {
            if (_drive == null) return;
            if (!_drive.LowRange && _speed > 7f)
            {
                SetStatus("Понижающую включают на малой скорости", 2.2f);
                return;
            }
            _drive.LowRange = !_drive.LowRange;
            SetStatus(_drive.LowRange ? "Включена понижающая (4L)" : "Включена прямая (4H)", 1.8f);
        }

        /// <summary>Поставить машину на колёса на том же месте (если перевернулась или застряла).</summary>
        public void Upright()
        {
            if (!_ready) return;
            Vector3 fwd = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
            if (fwd.sqrMagnitude < 0.05f) fwd = Vector3.ProjectOnPlane(transform.up, Vector3.up);
            if (fwd.sqrMagnitude < 0.05f) fwd = Vector3.forward;
            Teleport(_rb.position + Vector3.up * 1.4f, Quaternion.LookRotation(fwd.normalized, Vector3.up));
            SetStatus("Машина поставлена на колёса", 2f);
        }

        /// <summary>Переставить машину: скорости и колёса обнуляются, подвеска в положении покоя.</summary>
        public void Teleport(Vector3 position, Quaternion rotation)
        {
            if (!_ready) return;
            transform.SetPositionAndRotation(position, rotation);
            SetVelocity(Vector3.zero);
            _rb.angularVelocity = Vector3.zero;
            for (int i = 0; i < 4; i++)
            {
                _w[i].omega = 0f;
                _w[i].compression = _w[i].droop;
                _w[i].compressionVelocity = 0f;
            }
            _parked = false;
            _safePos = position;
            _safeRot = rotation;
        }

        void SetStatus(string text, float seconds)
        {
            _status = text;
            _statusTime = seconds;
        }

        /// <summary>Короткое сообщение на приборной панели (HUD показывает его пару секунд).</summary>
        public void Notify(string text, float seconds) { SetStatus(text, seconds); }

        /// <summary>Центр меша узла в системе машины (по локальным границам меша — не зависит от поворота).</summary>
        public Vector3 LocalCenterOf(Transform node)
        {
            if (node == null) return Vector3.zero;
            var mf = node.GetComponent<MeshFilter>();
            Vector3 world = (mf != null && mf.sharedMesh != null) ? node.TransformPoint(mf.sharedMesh.bounds.center) : node.position;
            return transform.InverseTransformPoint(world);
        }

        // ================================================================== Update: одиночные нажатия
        void Update()
        {
            if (!_ready) return;
            if (_statusTime > 0f) _statusTime -= Time.deltaTime;
            if (!_hasDriver || !keyboardInput) { HornOn = false; return; }

            if (ParkInput.Down(KeyCode.L)) _wantToggleLights = true;
            if (ParkInput.Down(KeyCode.X)) _wantToggleRange = true;
            HornOn = ParkInput.Held(KeyCode.H);

            // R, удерживаемая секунду, ставит машину на колёса
            if (ParkInput.Held(KeyCode.R))
            {
                _uprightHold += Time.deltaTime;
                if (_uprightHold > 1.0f) { _uprightHold = 0f; _wantUpright = true; }
            }
            else _uprightHold = 0f;

            if (_wantToggleLights) { _wantToggleLights = false; ToggleHeadlights(); }
            if (_wantToggleRange) { _wantToggleRange = false; ToggleLowRange(); }
            if (_wantUpright) { _wantUpright = false; Upright(); }
        }

        void OnCollisionEnter(Collision c)
        {
            float v = c.relativeVelocity.magnitude;
            if (v > ImpactEnergy) ImpactEnergy = v;
        }

        // ================================================================== FixedUpdate: физика
        void FixedUpdate()
        {
            if (!_ready) return;
            float dt = Time.fixedDeltaTime;
            if (dt < 1e-4f) return;
            _g = Mathf.Max(1f, Mathf.Abs(Physics.gravity.y));

            UpdateKinematics();
            if (_hasDriver && keyboardInput) ReadKeyboard();
            SmoothControls(dt);
            ComputeSteering(dt);
            CastWheels(dt);
            ApplyAntiRoll();
            ApplyDrivetrainAndBrakes(dt);
            ApplyTires(dt);
            ApplyBodyForces(dt);
            SafetyCheck(dt);
            ImpactEnergy = Mathf.MoveTowards(ImpactEnergy, 0f, 30f * dt);
        }

        Vector3 GetVelocity()
        {
            if (_rb == null) return Vector3.zero;
#if UNITY_6000_0_OR_NEWER
            return _rb.linearVelocity;
#else
            return _rb.velocity;
#endif
        }

        void SetVelocity(Vector3 v)
        {
#if UNITY_6000_0_OR_NEWER
            _rb.linearVelocity = v;
#else
            _rb.velocity = v;
#endif
        }

        void UpdateKinematics()
        {
            Vector3 v = GetVelocity();
            _forwardSpeed = Vector3.Dot(v, transform.forward);
            _lateralSpeed = Vector3.Dot(v, transform.right);
            _speed = v.magnitude;
            _upDot = Vector3.Dot(transform.up, Vector3.up);
            _yawRate = Vector3.Dot(_rb.angularVelocity, transform.up);
            // углы кузова — для HUD и отладки
            _rollDeg = Mathf.Atan2(Vector3.Dot(transform.right, Vector3.down), Mathf.Max(0.01f, _upDot)) * Mathf.Rad2Deg;
            _pitchDeg = Mathf.Atan2(Vector3.Dot(transform.forward, Vector3.down), Mathf.Max(0.01f, _upDot)) * Mathf.Rad2Deg;
        }

        // ------------------------------------------------------------------ управление
        void ReadKeyboard()
        {
            bool fwd = ParkInput.Held(KeyCode.W) || ParkInput.Held(KeyCode.UpArrow);
            bool back = ParkInput.Held(KeyCode.S) || ParkInput.Held(KeyCode.DownArrow);
            bool left = ParkInput.Held(KeyCode.A) || ParkInput.Held(KeyCode.LeftArrow);
            bool right = ParkInput.Held(KeyCode.D) || ParkInput.Held(KeyCode.RightArrow);

            float thr = 0f, brk = 0f;
            int dir = cmdDirection;
            if (fwd && !back)
            {
                if (_forwardSpeed < -tuning.reverseSpeed) brk = 1f;            // катимся назад — сначала тормозим
                else { dir = 1; thr = 1f; }
            }
            else if (back && !fwd)
            {
                if (_forwardSpeed > tuning.reverseSpeed) brk = 1f;             // катимся вперёд — это тормоз
                else { dir = -1; thr = 1f; }
            }
            else if (fwd && back) brk = 1f;

            cmdThrottle = thr;
            cmdBrake = brk;
            cmdDirection = dir;
            cmdSteer = (right ? 1f : 0f) - (left ? 1f : 0f);
            cmdHandbrake = ParkInput.Held(KeyCode.Space) ? 1f : 0f;
        }

        void SmoothControls(float dt)
        {
            float thrTarget = _hasDriver ? Mathf.Clamp01(cmdThrottle) : 0f;
            float brkTarget = _hasDriver ? Mathf.Clamp01(cmdBrake) : 0f;
            float hbTarget = _hasDriver ? Mathf.Clamp01(cmdHandbrake) : 1f;
            float steerTarget = _hasDriver ? Mathf.Clamp(cmdSteer, -1f, 1f) : 0f;

            _throttle = Mathf.MoveTowards(_throttle, thrTarget, (thrTarget > _throttle ? tuning.throttleRise : tuning.throttleFall) * dt);
            _brake = Mathf.MoveTowards(_brake, brkTarget, (brkTarget > _brake ? tuning.brakeRise : 9f) * dt);
            _handbrake = Mathf.MoveTowards(_handbrake, hbTarget, 14f * dt);
            _direction = cmdDirection >= 0 ? 1 : -1;

            // руль: быстрее на малой скорости, возвращается к центру быстрее, чем нарастает
            float speedK = Mathf.Clamp01(_speed / 30f);
            float rate = Mathf.Lerp(tuning.steerRate, tuning.steerRateFast, speedK);
            bool returning = Mathf.Abs(steerTarget) < Mathf.Abs(_steer) && steerTarget * _steer >= 0f;
            if (returning) rate *= tuning.steerReturn;
            _steer = Mathf.MoveTowards(_steer, steerTarget, rate * dt);
        }

        /// <summary>Предельный угол «среднего» колеса на текущей скорости, градусы.</summary>
        public float SteerLimitDegrees()
        {
            float v = Mathf.Abs(_forwardSpeed);
            float aLat = tuning.steerLateralLimit * 1.25f;
            float kin = Mathf.Atan(_wheelbase * aLat / (v * v + 4f)) * Mathf.Rad2Deg;
            return Mathf.Clamp(kin, tuning.minSteerAngle, tuning.maxSteerAngle);
        }

        void ComputeSteering(float dt)
        {
            float limit = SteerLimitDegrees();
            float centre = _steer * limit;

            // помощь при заносе: угол между скоростью и носом за мёртвой зоной — рулим в сторону скорости
            if (tuning.steerAssist > 0.01f && _hasDriver && _forwardSpeed > 5f)
            {
                float beta = Mathf.Atan2(_lateralSpeed, _forwardSpeed) * Mathf.Rad2Deg;
                float over = Mathf.Abs(beta) - 5f;
                if (over > 0f)
                {
                    float assist = Mathf.Sign(beta) * over * 0.9f * tuning.steerAssist;
                    centre += Mathf.Clamp(assist, -22f, 22f);
                }
            }
            centre = Mathf.Clamp(centre, -tuning.maxSteerAngle, tuning.maxSteerAngle);

            float delta = centre * Mathf.Deg2Rad;
            float absDelta = Mathf.Abs(delta);
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _w[i];
                if (!w.front) { w.steerAngle = 0f; continue; }
                if (absDelta < 1e-4f) { w.steerAngle = 0f; continue; }
                // Аккерман: внутреннее колесо (на стороне поворота) поворачивается сильнее внешнего
                float radius = _wheelbase / Mathf.Tan(absDelta);
                float half = _track * 0.5f;
                bool inner = (delta > 0f) == (w.side > 0f);
                float geo = Mathf.Atan(_wheelbase / Mathf.Max(0.05f, inner ? radius - half : radius + half));
                float a = Mathf.Lerp(absDelta, geo, tuning.ackermann);
                w.steerAngle = a * Mathf.Sign(delta);
            }
        }

        // ------------------------------------------------------------------ подвеска
        /// <summary>
        /// Поиск земли под колесом. Сфера (или луч, если groundCastRadius = 0) идёт вниз вдоль стойки. Свою машину она
        /// не видит (коллайдеры на слое Ignore Raycast), игрока-CharacterController пропускает.
        /// Возвращает длину пружины — расстояние от верха хода до ступицы, м.
        /// </summary>
        bool CastGround(Vector3 origin, Vector3 up, float wheelRadius, out RaycastHit hit, out float springLength)
        {
            springLength = 0f;
            Vector3 down = -up;
            float castR = tuning.groundCastRadius;
            float maxLen = tuning.travel + tuning.rayExtra;
            float dist;
            bool ok;
            if (castR > 0.01f)
            {
                // сфера меньше колеса: опускаем старт на разницу радиусов, чтобы низ сферы совпал с низом шины
                Vector3 start = origin - up * (wheelRadius - castR);
                ok = Sweep(start, castR, down, maxLen, out hit, out dist);
                springLength = dist;
            }
            else
            {
                ok = Sweep(origin, 0f, down, maxLen + wheelRadius, out hit, out dist);
                springLength = dist - wheelRadius;
            }
            return ok;
        }

        bool Sweep(Vector3 start, float radius, Vector3 dir, float length, out RaycastHit hit, out float distance)
        {
            distance = 0f;
            bool ok = radius > 0.01f
                ? Physics.SphereCast(start, radius, dir, out hit, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                : Physics.Raycast(start, dir, out hit, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (!ok) return false;
            distance = hit.distance;
            if (hit.collider is CharacterController)
            {
                // игрок не опора: ищем землю под ним
                float skip = hit.distance + 0.05f;
                RaycastHit second;
                if (length - skip <= 0.01f) return false;
                Vector3 s2 = start + dir * skip;
                bool ok2 = radius > 0.01f
                    ? Physics.SphereCast(s2, radius, dir, out second, length - skip, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                    : Physics.Raycast(s2, dir, out second, length - skip, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                if (!ok2) return false;
                hit = second;
                distance = skip + second.distance;
            }
            return true;
        }

        void CastWheels(float dt)
        {
            _grounded = 0;
            Vector3 up = transform.up;
            Vector3 down = -up;
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _w[i];
                Vector3 origin = transform.TransformPoint(w.topLocal);
                RaycastHit hit;
                float len;
                bool ok = CastGround(origin, up, w.radius, out hit, out len);
                float x = 0f;
                if (ok)
                {
                    w.surfaceType = UazSurfaces.Classify(hit.collider);
                    w.surface = UazSurfaces.Get(w.surfaceType);
                    if (w.surface.roughness > 0f) len += UazSurfaces.Bumps(hit.point.x, hit.point.z) * w.surface.roughness;
                    x = tuning.travel - len;
                    if (x <= 0f) ok = false;
                }

                if (ok)
                {
                    x = Mathf.Min(x, tuning.travel + 0.05f);
                    float rate = Mathf.Clamp((x - w.compression) / dt, -8f, 8f);
                    w.compressionVelocity = Mathf.Lerp(w.compressionVelocity, rate, 0.55f);
                    w.compression = x;
                    w.grounded = true;
                    // точка контакта — низ шины под ступицей (при сфере hit.point бывает на ребре ступеньки)
                    w.contactPoint = origin + down * (len + w.radius);
                    w.contactNormal = hit.normal;
                    w.ground = hit.collider;
                    _grounded++;

                    float spring = w.springRate * Mathf.Min(x, tuning.travel);
                    float stopStart = tuning.travel - tuning.bumpStopLength;
                    float stop = x > stopStart ? tuning.bumpStopStiffness * (x - stopStart) : 0f;
                    float damp = (w.compressionVelocity > 0f ? w.dampBump : w.dampRebound) * w.compressionVelocity;
                    w.load = spring + stop + damp;      // стабилизатор и обрезка по нулю — ниже
                }
                else
                {
                    w.grounded = false;
                    w.compression = Mathf.MoveTowards(w.compression, 0f, 1.6f * dt);
                    w.compressionVelocity = 0f;
                    w.load = 0f;
                    w.ground = null;
                }
            }
        }

        void ApplyAntiRoll()
        {
            AntiRollAxle(_w[0], _w[1], tuning.antiRollFront);
            AntiRollAxle(_w[2], _w[3], tuning.antiRollRear);
            Vector3 up = transform.up;
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _w[i];
                if (!w.grounded) continue;
                if (w.load < 0f) w.load = 0f;
                // вертикальная сила подвески действует вдоль оси стойки (вверх относительно кузова)
                _rb.AddForceAtPosition(up * w.load, w.contactPoint);
            }
        }

        static void AntiRollAxle(UazWheel a, UazWheel b, float stiffness)
        {
            if (!a.grounded || !b.grounded || stiffness <= 0f) return;
            float f = stiffness * (a.compression - b.compression);
            a.load += f;
            b.load -= f;
        }

        // ------------------------------------------------------------------ трансмиссия и тормоза
        void ApplyDrivetrainAndBrakes(float dt)
        {
            float fs = tuning.frontTorqueShare;
            float beta = tuning.torqueLoadBias;
            float sum = 0f;
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _w[i];
                float baseShare = (w.front ? fs : 1f - fs) * 0.5f;
                float factor = w.grounded ? Mathf.Clamp(w.load / Mathf.Max(1f, w.staticLoad), 0f, 2f) : 0f;
                _weight[i] = baseShare * (1f - beta + beta * factor);
                sum += _weight[i];
            }
            float drivenOmega = 0f;
            if (sum > 1e-5f)
            {
                for (int i = 0; i < 4; i++)
                {
                    _weight[i] /= sum;
                    drivenOmega += _weight[i] * _w[i].omega;
                }
            }
            else
            {
                for (int i = 0; i < 4; i++) _weight[i] = 0f;
            }

            float thr = _throttle;
            float total = _drive.Step(dt, thr, drivenOmega, _forwardSpeed, _direction);
            for (int i = 0; i < 4; i++)
            {
                _w[i].driveTorque = total * _weight[i];
                _reflected[i] = _drive.ReflectedInertia * _weight[i];
            }

            // тормоза: общий момент делится между осями, затем по колёсам; ручник — задние
            float bf = tuning.brakeTorque * _brake * tuning.brakeFrontBias * 0.5f;
            float br = tuning.brakeTorque * _brake * (1f - tuning.brakeFrontBias) * 0.5f;
            float hold = 0f;
            if (tuning.autoHold && _hasDriver && thr < 0.03f && _brake < 0.03f && Mathf.Abs(_forwardSpeed) < 0.7f)
                hold = tuning.brakeTorque * 0.07f;
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _w[i];
                float t = w.front ? bf : br;
                if (!w.front) t += tuning.handbrakeTorque * _handbrake;
                t += hold;
                // АБС: если колесо тормозит заметно быстрее земли — отпускаем момент (кроме ручника)
                if (tuning.abs && _brake > 0.05f && Mathf.Abs(_forwardSpeed) > 2.5f && w.grounded)
                {
                    float over = (-w.slipRatio - tuning.absSlip) / 0.08f;
                    float mod = 1f - Mathf.Clamp01(over) * 0.85f;
                    float abs = (w.front ? bf : br) * mod;
                    t = t - (w.front ? bf : br) + abs;
                }
                w.brakeTorque = t;
            }
        }

        // ------------------------------------------------------------------ шины
        void ApplyTires(float dt)
        {
            Vector3 up = transform.up;
            Vector3 body = transform.forward;
            Vector3 side = transform.right;
            float omegaCap = 1e9f;
            if (_drive.Gear != 0)
            {
                float ratio = Mathf.Abs(_drive.TotalRatio(_drive.Gear));
                if (ratio > 0.01f) omegaCap = tuning.limiterRpm * 1.08f * (2f * Mathf.PI / 60f) / ratio;
            }
            _maxSkid = 0f;
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _w[i];
                float inertia = tuning.wheelInertia + _reflected[i];
                Quaternion steer = Quaternion.AngleAxis(w.steerAngle * Mathf.Rad2Deg, up);
                w.forwardDir = steer * body;
                w.rightDir = steer * side;

                if (!w.grounded)
                {
                    // колесо в воздухе: крутится от момента двигателя, тормозится тормозом и подшипником
                    float om = w.omega + dt * w.driveTorque / inertia;
                    om = Mathf.MoveTowards(om, 0f, (w.brakeTorque / inertia + 0.4f) * dt);
                    w.omega = Mathf.Clamp(om, -omegaCap, omegaCap);
                    w.spinAngle = Mathf.Repeat(w.spinAngle + w.omega * dt, 2f * Mathf.PI);
                    w.fx = 0f; w.fy = 0f; w.skid = 0f; w.slipRatio = 0f; w.slipTan = 0f;
                    continue;
                }

                Vector3 vc = _rb.GetPointVelocity(w.contactPoint);
                float vLong = Vector3.Dot(vc, w.forwardDir);
                float vLat = Vector3.Dot(vc, w.rightDir);

                float fx0, fy0, kx;
                w.Tire(tuning, dt, _g, vLong, vLat, w.omega, out fx0, out fy0, out kx);

                // вращение колеса: момент двигателя минус реакция шины, шаг неявный по скольжению
                // (иначе на малой скорости колесо «звенит»); затем тормоз, который не может развернуть вращение
                float r = w.radius;
                float dOmega = dt * (w.driveTorque - r * fx0) / inertia / (1f + dt * r * r * kx / inertia);
                float newOmega = w.omega + dOmega;
                if (w.brakeTorque > 0f) newOmega = Mathf.MoveTowards(newOmega, 0f, w.brakeTorque * dt / inertia);
                w.omega = Mathf.Clamp(newOmega, -omegaCap, omegaCap);

                float fx, fy;
                w.Tire(tuning, dt, _g, vLong, vLat, w.omega, out fx, out fy, out kx);

                // сопротивление качению действует на кузов вдоль колеса
                float roll = -w.surface.rolling * w.load * Mathf.Clamp(vLong / 0.4f, -1f, 1f);
                w.fx = fx + roll;
                w.fy = fy;
                w.spinAngle = Mathf.Repeat(w.spinAngle + w.omega * dt, 2f * Mathf.PI);
                if (w.skid > _maxSkid) _maxSkid = w.skid;

                Vector3 force = w.forwardDir * w.fx + w.rightDir * w.fy;
                _rb.AddForceAtPosition(force, w.contactPoint + up * tuning.forceLift);
            }
        }

        // ------------------------------------------------------------------ кузов
        void ApplyBodyForces(float dt)
        {
            Vector3 v = GetVelocity();
            // сопротивление воздуха  F = ½ρ·Cx·S·v²
            float k = 0.5f * tuning.airDensity * tuning.dragCoefficient * tuning.frontalArea;
            _rb.AddForce(-v * (v.magnitude * k));

            // в воздухе вращение гасится, иначе после прыжка машина кувыркается бесконечно
            if (_grounded == 0)
            {
                Vector3 w = _rb.angularVelocity;
                float avg = (tuning.inertia.x + tuning.inertia.y + tuning.inertia.z) / 3f;
                _rb.AddTorque(-w * (tuning.airAngularDamping * avg));
            }

            UpdateParkLock(dt, v);
        }

        /// <summary>
        /// Стояночное удержание: у слипового трения на нулевой скорости силы нет, и на склоне машина ползёт.
        /// Пока она почти стоит, а водитель не даёт газ (или водителя нет), центр масс «привязан» к точке
        /// пружиной с демпфером, сила ограничена трением покоя. Отпустили ручник/дали газ — привязка снимается.
        /// </summary>
        void UpdateParkLock(float dt, Vector3 v)
        {
            bool wants = _grounded >= 3 && _upDot > 0.85f && _speed < tuning.parkSpeed && _throttle < 0.03f &&
                         (!_hasDriver ? true : (_handbrake > 0.5f || (tuning.autoHold && _brake < 0.03f)));
            if (wants && _hasDriver && _brake > 0.03f) wants = false;
            float slope = Mathf.Acos(Mathf.Clamp(_upDot, -1f, 1f)) * Mathf.Rad2Deg;
            if (slope > tuning.parkMaxSlope) wants = false;
            if (!wants)
            {
                _parked = false;
                return;
            }
            Vector3 com = _rb.worldCenterOfMass;
            if (!_parked)
            {
                _parked = true;
                _parkAnchor = com;
                _parkRot = _rb.rotation;
            }
            float m = tuning.mass;
            float kp = m * tuning.parkStiffness;
            float cp = 2f * Mathf.Sqrt(kp * m);
            Vector3 f = -(com - _parkAnchor) * kp - v * cp;
            f.y = 0f;
            float limit = 0.9f * m * _g * Mathf.Cos(slope * Mathf.Deg2Rad);
            if (f.magnitude > limit)
            {
                // сильнее трения покоя — машину сдвинули, привязка переезжает
                _parkAnchor = com;
                f = f.normalized * limit;
            }
            _rb.AddForce(f);

            // поворот вокруг вертикали
            Quaternion err = _rb.rotation * Quaternion.Inverse(_parkRot);
            float yawErr = Mathf.DeltaAngle(0f, err.eulerAngles.y) * Mathf.Deg2Rad;
            float yawKp = tuning.inertia.y * tuning.parkStiffness;
            float yawCp = 2f * Mathf.Sqrt(yawKp * tuning.inertia.y);
            float yawRate = Vector3.Dot(_rb.angularVelocity, Vector3.up);
            _rb.AddTorque(Vector3.up * (-yawErr * yawKp - yawRate * yawCp));
        }

        void SafetyCheck(float dt)
        {
            Vector3 p = transform.position;
            bool bad = float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z) || float.IsInfinity(p.y);
            Vector3 v = GetVelocity();
            if (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z)) bad = true;
            if (p.y < -200f) bad = true;
            if (bad)
            {
                Debug.LogWarning("[Буханка] машина улетела за пределы мира — возвращаю на последнее безопасное место");
                Teleport(_safePos + Vector3.up * 0.6f, _safeRot);
                return;
            }
            _safeTimer -= dt;
            if (_safeTimer <= 0f && _grounded >= 3 && _upDot > 0.7f && _speed < 25f)
            {
                _safeTimer = 0.5f;
                _safePos = p;
                _safeRot = transform.rotation;
            }
        }

        // ================================================================== отладка
        void OnDrawGizmosSelected()
        {
            if (!drawGizmos) return;
            Gizmos.color = new Color(1f, 0.3f, 0.2f, 0.9f);
            Gizmos.DrawWireSphere(transform.TransformPoint(tuning.centerOfMass), 0.12f);
            if (_w == null) return;
            for (int i = 0; i < 4; i++)
            {
                UazWheel w = _w[i];
                if (w == null) continue;
                Vector3 top = transform.TransformPoint(w.topLocal);
                Vector3 hubRest = transform.TransformPoint(w.restHubLocal);
                Gizmos.color = w.grounded ? new Color(0.3f, 1f, 0.4f, 0.9f) : new Color(1f, 0.8f, 0.2f, 0.9f);
                Gizmos.DrawLine(top, top - transform.up * (tuning.travel + w.radius));
                Gizmos.DrawWireSphere(hubRest, 0.05f);
                if (w.grounded) Gizmos.DrawWireSphere(w.contactPoint, 0.06f);
            }
        }

        /// <summary>Короткая сводка для консоли и тестов.</summary>
        public string DebugLine()
        {
            return "v=" + SpeedKmh.ToString("0.0") + " км/ч, передача " + GearLabel + ", " + Rpm.ToString("0") +
                   " об/мин, колёс на земле " + _grounded + (_parked ? ", стоит на удержании" : "");
        }
    }
}
