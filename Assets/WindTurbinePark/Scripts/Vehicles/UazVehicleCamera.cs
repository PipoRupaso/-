using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Камера водителя. Берёт ту самую камеру игрока (на ней висит ретро-фильтр) и каждый кадр ставит её сама:
    ///  • «Cockpit» — из глаз водителя, ВИД ПО УМОЛЧАНИЮ: при каждой посадке начинается именно с него. Видны салон, руль,
    ///    приборы, педали, обшивка дверей; мышь вращает голову (назад через плечо — тоже можно), на дороге через пару секунд
    ///    без мыши взгляд сам возвращается вперёд. У камеры малая ближняя плоскость (иначе руль и торпедо обрезались бы);
    ///  • «Orbit» — снаружи, ОРБИТА ВОКРУГ ЦЕНТРА КУЗОВА (а не вокруг места водителя). Вращается без пределов: по горизонтали
    ///    сколько угодно оборотов, по вертикали — от взгляда снизу до взгляда строго сверху. Ничто не возвращает камеру назад:
    ///    где повернули, там она и стоит (вместе с машиной на поворотах). Землю камера не пробивает — подъезжает ближе к машине.
    /// C — сменить вид, колесо мыши — расстояние орбиты, ЛКМ — захватить мышь (при посадке она захватывается сама), Esc — отпустить.
    /// Поле зрения растёт со скоростью, при ударах камера вздрагивает.
    ///
    /// Выполняется раньше травы (порядок −60): трава строит плоскости отсечения по положению камеры этого кадра.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-60)]
    [RequireComponent(typeof(UazVehicle))]
    public class UazVehicleCamera : MonoBehaviour
    {
        public enum Mode { Cockpit, Orbit }

        [Header("Вид")]
        public Mode mode = Mode.Cockpit;
        [Tooltip("Расстояние орбиты до центра кузова, м (колесом мыши 3,5…14)")]
        public float orbitDistance = 7.4f;
        [Tooltip("Высота центра кузова над землёй, м (машина 2,2 м высотой) — вокруг этой точки, в середине машины, вращается внешняя камера")]
        public float orbitHeight = 1.10f;
        [Tooltip("Исходный наклон внешней камеры вниз, градусы")]
        public float orbitPitch = 12f;
        [Tooltip("Как быстро внешняя камера догоняет курс машины, 1/с")]
        public float followSpeed = 3.4f;
        [Tooltip("Чувствительность мыши")]
        public float mouseSensitivity = 2.2f;
        [Tooltip("В кабине в движении взгляд сам возвращается вперёд, когда мышь не трогали returnDelay секунд (на стоянке остаётся где оставили)")]
        public bool cockpitAutoReturn = true;
        [Tooltip("Внешняя камера сама возвращается за корму в движении (по умолчанию выключено: «без ограничений»)")]
        public bool orbitAutoReturn = false;
        [Tooltip("Через сколько секунд без мыши (в движении) взгляд возвращается")]
        public float returnDelay = 2.4f;
        [Tooltip("Быстрее этой скорости взгляд возвращается сам, м/с")]
        public float returnSpeed = 3f;
        [Tooltip("Прибавка поля зрения на максимальной скорости, градусы")]
        public float speedFov = 10f;
        [Tooltip("Прибавка поля зрения в кабине: внутри тесно, нужен обзор пошире, градусы")]
        public float cockpitFovBonus = 6f;
        [Tooltip("Ближняя плоскость отсечения в кабине, м")]
        public float cockpitNear = 0.05f;
        [Tooltip("Пределы поворота головы в кабине: вправо-влево и вниз-вверх, градусы")]
        public Vector2 headLimit = new Vector2(150f, 70f);

        Camera _cam;
        UazVehicle _car;
        float _fov0 = 62f;
        float _near0 = 0.3f;
        float _yaw;
        float _lookYaw, _lookPitch;
        float _idle;
        float _dist;
        float _distTarget;
        float _arm = 7.4f;                  // фактическая длина «штанги» орбиты с учётом земли
        float _switch;
        float _shake;
        float _fov;
        bool _active;

        public bool Active { get { return _active; } }
        /// <summary>Сколько градусов повёрнута голова/орбита (для тестов и HUD).</summary>
        public float LookYaw { get { return _lookYaw; } }
        public float LookPitch { get { return _lookPitch; } }

        void Awake()
        {
            _car = GetComponent<UazVehicle>();
            _distTarget = orbitDistance;
            _dist = orbitDistance;
            _arm = orbitDistance;
        }

        /// <summary>Взять камеру. fov0 — её обычное поле зрения (вернётся при Detach). Всегда начинает с вида из кабины.</summary>
        public void Attach(Camera cam, float fov0)
        {
            _cam = cam;
            _fov0 = fov0 > 1f ? fov0 : cam.fieldOfView;
            _near0 = cam.nearClipPlane;
            _fov = _fov0;
            _yaw = _car.transform.eulerAngles.y;
            _lookYaw = 0f; _lookPitch = 0f; _idle = 0f;
            _distTarget = orbitDistance;
            _dist = orbitDistance;
            _arm = orbitDistance;
            mode = Mode.Cockpit;                                // при КАЖДОЙ посадке — сразу первое лицо
            _switch = 0.35f;                                    // плавно подъехать от текущего положения
            _active = true;
            LockCursor(true);                                   // мышь сразу крутит голову, без дополнительного клика
        }

        public void Detach()
        {
            if (_cam != null)
            {
                _cam.fieldOfView = _fov0;
                _cam.nearClipPlane = _near0;
            }
            _active = false;
            _cam = null;
        }

        static void LockCursor(bool on)
        {
            Cursor.lockState = on ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !on;
        }

        void HandleCursor()
        {
            if (ParkInput.MouseDown(0)) LockCursor(true);
            if (ParkInput.Down(KeyCode.Escape)) LockCursor(false);
        }

        /// <summary>Приведённый к диапазону −180…180 угол: орбита крутится бесконечно, числа не растут.</summary>
        static float Wrap(float a)
        {
            a = Mathf.Repeat(a + 180f, 360f) - 180f;
            return a;
        }

        void LateUpdate()
        {
            if (!_active || _cam == null || _car == null) return;
            float dt = Time.deltaTime;
            HandleCursor();

            // ---- осмотр мышью
            float mx = 0f, my = 0f;
            if (Cursor.lockState == CursorLockMode.Locked)
            {
                mx = ParkInput.MouseX * mouseSensitivity;
                my = ParkInput.MouseY * mouseSensitivity;
            }
            if (Mathf.Abs(mx) + Mathf.Abs(my) > 0.01f)
            {
                _idle = 0f;
                _lookYaw += mx;
                _lookPitch -= my;
            }
            else _idle += dt;

            if (mode == Mode.Cockpit)
            {
                _lookYaw = Mathf.Clamp(Wrap(_lookYaw), -headLimit.x, headLimit.x);
                _lookPitch = Mathf.Clamp(_lookPitch, -headLimit.y + 5f, headLimit.y);
            }
            else
            {
                _lookYaw = Wrap(_lookYaw);                      // по горизонтали пределов нет: сколько угодно оборотов
                _lookPitch = Mathf.Clamp(_lookPitch, -89f - orbitPitch, 89f - orbitPitch);   // по вертикали — от «снизу» до «строго сверху»
            }

            // на дороге взгляд сам возвращается вперёд (в кабине); внешняя камера — только если включено orbitAutoReturn
            bool autoReturn = mode == Mode.Cockpit ? cockpitAutoReturn : orbitAutoReturn;
            if (autoReturn && _idle > returnDelay && _car.Speed > returnSpeed)
            {
                float k = 1f - Mathf.Exp(-2.6f * dt);
                _lookYaw = Mathf.Lerp(_lookYaw, 0f, k);
                _lookPitch = Mathf.Lerp(_lookPitch, 0f, k);
            }

            if (ParkInput.Down(KeyCode.C))
            {
                mode = mode == Mode.Cockpit ? Mode.Orbit : Mode.Cockpit;
                _lookYaw = 0f; _lookPitch = 0f;
                _switch = 0.4f;
            }
            float scroll = ParkInput.Scroll;
            if (Mathf.Abs(scroll) > 0.01f) _distTarget = Mathf.Clamp(_distTarget - scroll * 0.9f, 3.5f, 14f);
            _dist = Mathf.Lerp(_dist, _distTarget, 1f - Mathf.Exp(-6f * dt));

            Transform ct = _car.transform;
            Vector3 camPos;
            Quaternion camRot;

            if (mode == Mode.Cockpit)
            {
                camPos = ct.TransformPoint(_car.EyeLocal);
                camRot = ct.rotation * Quaternion.Euler(_lookPitch, _lookYaw, 0f);
                _cam.nearClipPlane = cockpitNear;
            }
            else
            {
                // курс камеры: по носу машины, а на скорости — по вектору скорости (камера «ведёт» занос)
                Vector3 fwd = Vector3.ProjectOnPlane(ct.forward, Vector3.up);
                if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
                float carYaw = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
                Vector3 vel = _car.Velocity;
                vel.y = 0f;
                float sp = vel.magnitude;
                float target = carYaw;
                if (sp > 3f && _car.ForwardSpeed > 0.5f)
                {
                    float velYaw = Mathf.Atan2(vel.x, vel.z) * Mathf.Rad2Deg;
                    target = Mathf.LerpAngle(carYaw, velYaw, 0.7f * Mathf.Clamp01((sp - 3f) / 8f));
                }
                _yaw = Mathf.LerpAngle(_yaw, target, 1f - Mathf.Exp(-followSpeed * dt));

                Quaternion orbit = Quaternion.Euler(orbitPitch + _lookPitch, _yaw + _lookYaw, 0f);
                // центр кузова: ось орбиты проходит через середину автомобиля (по осям X и Z — через начало координат модели,
                // оно в центре колёсной базы, по высоте — через половину высоты), а не через место водителя
                Vector3 pivot = ct.TransformPoint(_car.FromModel(new Vector3(0f, orbitHeight, 0f)));
                Vector3 dir = -(orbit * Vector3.forward);
                float len = _dist;
                RaycastHit hit;
                // коллайдеры самой машины лежат на слое Ignore Raycast, поэтому луч упирается только в землю и постройки
                if (Physics.SphereCast(pivot, 0.28f, dir, out hit, len, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    len = Mathf.Max(0.4f, hit.distance - 0.1f);
                // «пружинная штанга»: к машине камера подъезжает мгновенно (иначе земля закроет обзор), от неё отъезжает плавно
                _arm = len < _arm ? len : Mathf.Lerp(_arm, len, 1f - Mathf.Exp(-5f * dt));
                camPos = pivot + dir * _arm;
                camRot = orbit;
                _cam.nearClipPlane = _near0;
            }

            // вздрагивание от ударов
            if (_car.ImpactEnergy > 2f) _shake = Mathf.Max(_shake, Mathf.Clamp(_car.ImpactEnergy * 0.012f, 0f, 0.35f));
            if (_shake > 0.001f)
            {
                float t = Time.time;
                camPos += new Vector3(Mathf.Sin(t * 47f), Mathf.Cos(t * 53f), Mathf.Sin(t * 41f)) * (_shake * 0.35f);
                _shake = Mathf.MoveTowards(_shake, 0f, 0.9f * dt);
            }

            if (_switch > 0f)
            {
                _switch -= dt;
                float k = 1f - Mathf.Exp(-12f * dt);
                camPos = Vector3.Lerp(_cam.transform.position, camPos, k);
                camRot = Quaternion.Slerp(_cam.transform.rotation, camRot, k);
            }
            _cam.transform.position = camPos;
            _cam.transform.rotation = camRot;

            float wantFov = _fov0 + speedFov * Mathf.Clamp01(_car.Speed / 32f) + (mode == Mode.Cockpit ? cockpitFovBonus : 0f);
            _fov = Mathf.Lerp(_fov, wantFov, 1f - Mathf.Exp(-3f * dt));
            _cam.fieldOfView = _fov;
        }
    }
}
