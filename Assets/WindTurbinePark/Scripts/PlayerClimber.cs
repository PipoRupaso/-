using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Простой контроллер лазания для прототипа: WASD — идти, Space — прыжок,
    /// E — прилипнуть к лестнице / отлипнуть, на лестнице W/S — вверх/вниз.
    /// Работает с CharacterController; при желании замените на свой контроллер —
    /// важна только логика LadderClimbZone.
    ///
    /// ЛКМ — захват курсора, Esc — освободить.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public class PlayerClimber : MonoBehaviour
    {
        public float walkSpeed = 3.6f;
        public float runSpeed = 6.0f;
        public float jumpHeight = 1.1f;
        public float gravity = -19.0f;
        public float climbSpeed = 1.9f;
        public KeyCode interractKey = KeyCode.E;
        public Camera view;
        public float mouseSensitivity = 2.2f;
        [Tooltip("Длительность анимации «подойти и взяться за лестницу», с")]
        public float approachTime = 0.55f;

        private CharacterController _cc;
        private Vector3 _velocity;
        private float _yaw, _pitch;
        private LadderClimbZone _ladder;
        private float _climbH;
        private float _exitCooldown;
        // состояние «подхожу к лестнице и берусь за неё»
        private float _approachT;
        private Vector3 _approachFrom;
        private LadderClimbZone _approachZone;
        private LadderClimbZone[] _ladderZones = new LadderClimbZone[0];
        private float _ladderRetry;

        public bool IsClimbing => _ladder != null || _approachZone != null;
        public string CurrentPrompt { get; private set; }

        /// <summary>Поворот тела по горизонтали, градусы.</summary>
        public float Yaw => _yaw;
        /// <summary>Наклон головы, градусы (вниз +).</summary>
        public float Pitch => _pitch;

        /// <summary>
        /// Поставить взгляд. Нужно после высадки из машины: пока игрок сидел за рулём, этот скрипт был выключен,
        /// и без вызова первый же кадр вернул бы взгляд туда, куда игрок смотрел до посадки.
        /// </summary>
        public void SetLook(float yaw, float pitch)
        {
            _yaw = yaw;
            _pitch = Mathf.Clamp(pitch, -80f, 80f);
            transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
            if (view != null) view.transform.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
        }

        /// <summary>Сбросить скорость падения и состояние лестницы (при посадке в машину и после высадки).</summary>
        public void ResetMotion()
        {
            _velocity = Vector3.zero;
            _ladder = null;
            _approachZone = null;
            _approachFromTop = false;
            CurrentPrompt = null;
        }

        private void Awake()
        {
            ParkInput.ValidateOnce();
            _cc = GetComponent<CharacterController>();
            if (view == null)
            {
                // сначала ищем камеру внутри себя: Camera.main может вернуть
                // чужую камеру сцены, и тогда обзор не привязан к игроку
                view = GetComponentInChildren<Camera>(true);
                if (view == null) view = Camera.main;
            }
            _yaw = transform.eulerAngles.y;
            _pitch = view != null ? view.transform.localEulerAngles.x : 0f;
            if (_pitch > 180f) _pitch -= 360f;

            // Диагностика: без неё непонятно, почему персонаж стоит.
            if (_cc == null)
            {
                Debug.LogError("[ВЭУ] на игроке нет CharacterController — двигаться нечем. " +
                               "Меню: Tools → ВЭУ → 4 (переставит игрока).");
                enabled = false;
                return;
            }
            if (_cc.height <= _cc.radius * 2f)
                Debug.LogWarning($"[ВЭУ] CharacterController слишком низкий " +
                                 $"({_cc.height:0.00} при радиусе {_cc.radius:0.00}) — " +
                                 $"подниму до {_cc.radius * 2f + 0.1f:0.00}");
            if (_cc.height <= _cc.radius * 2f) _cc.height = _cc.radius * 2f + 0.1f;

            Debug.Log($"[ВЭУ] игрок: камера={(view != null ? view.name : "НЕТ")}, " +
                      $"CharacterController=[{_cc.height:0.00} x {_cc.radius:0.00}], " +
                      $"позиция={transform.position}, ввод={ParkInput.ModeName}, " +
                      $"скорость={walkSpeed:0.0}/{runSpeed:0.0} м/с");
        }

        private void Update()
        {
            _exitCooldown -= Time.deltaTime;
            Look();

            if (_ladder != null) { ClimbUpdate(); return; }
            if (_approachZone != null) { ApproachUpdate(); return; }

            MoveUpdate();
            UpdatePrompt();

            // E через общий шлюз ввода (Input Manager и новый Input System)
            if (ParkInput.Down(interractKey) && _exitCooldown <= 0f)
            {
                var zone = FindLadder(transform.position);
                if (zone != null) StartApproach(zone);
            }
        }

        /// <summary>
        /// Индикатор «E — взобраться». Показываем его и у земли, и НАВЕРХУ
        /// у площадки: тогда с верхней площадки тоже можно спуститься.
        /// </summary>
        private void UpdatePrompt()
        {
            var zone = FindLadder(transform.position);
            if (zone == null) { CurrentPrompt = null; return; }
            bool atTop = transform.position.y > zone.Top.y - 2.0f;
            CurrentPrompt = atTop ? "E — спуститься по лестнице" : "E — взобраться";
        }

        /// <summary>
        /// Анимация «подойти к лестнице и взяться». ~0.55 с игрок скользит
        /// к нижней ступени и поворачивается к тетиве, затем хват включается.
        /// Без неё игрок «телепортировался» на лестницу из любого места.
        /// </summary>
        private void StartApproach(LadderClimbZone zone)
        {
            bool fromTop = transform.position.y > zone.Top.y - 2.0f;
            _approachZone = zone;
            _approachFrom = transform.position;
            _approachT = 0f;
            _approachFromTop = fromTop;
            _velocity = Vector3.zero;
            CurrentPrompt = fromTop ? "берусь за лестницу…" : "подхожу к лестнице…";
        }

        private bool _approachFromTop;

        private void ApproachUpdate()
        {
            _approachT += Time.deltaTime / Mathf.Max(0.12f, approachTime);
            float t = Mathf.Clamp01(_approachT);
            // плавное «вход-выход»: трогаемся мягко и так же мягко хватаемся
            float s = t * t * (3f - 2f * t);

            var z = _approachZone;
            Vector3 goal = _approachFromTop
                ? z.SamplePoint(z.climbHeight) + z.Face * 0.35f
                : z.SamplePoint(0f);
            Vector3 pos = Vector3.Lerp(_approachFrom, goal, s);
            // Перемещение transform не пересоздаёт CharacterController каждый кадр.
            transform.position = pos;

            Quaternion face = Quaternion.LookRotation(-z.Face, Vector3.up);
            transform.rotation = Quaternion.Slerp(transform.rotation, face, 8f * Time.deltaTime);
            _yaw = transform.eulerAngles.y;

            if (t >= 1f)
            {
                _ladder = z;
                _climbH = _approachFromTop ? z.climbHeight : 0f;
                _approachZone = null;
                _approachFromTop = false;
                CurrentPrompt = "W/S — вверх/вниз, E — отпустить";
            }
        }

        private LadderClimbZone FindLadder(Vector3 p)
        {
            // ParkFind.All выделял новый массив каждый кадр. Кэш обновляется
            // два раза в секунду — новые ВЭУ появляются без заметной паузы.
            _ladderRetry -= Time.deltaTime;
            if (_ladderRetry <= 0f)
            {
                _ladderZones = ParkFind.All<LadderClimbZone>();
                _ladderRetry = 0.5f;
            }
            for (int i = 0; i < _ladderZones.Length; i++)
            {
                var zone = _ladderZones[i];
                if (zone != null && zone.enabled && zone.gameObject.activeInHierarchy && zone.Contains(p))
                    return zone;
            }
            return null;
        }

        private void Look()
        {
            if (view == null) return;
            if (ParkInput.MouseDown(0))
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
            if (ParkInput.Down(KeyCode.Escape))
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            if (Cursor.lockState == CursorLockMode.Locked)
            {
                // На лестнице тело направлено к ней: мышь управляет только высотой взгляда.
                if (!IsClimbing) _yaw += ParkInput.MouseX * mouseSensitivity;
                _pitch = Mathf.Clamp(_pitch - ParkInput.MouseY * mouseSensitivity, -80f, 80f);
            }
            if (!IsClimbing) transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
            view.transform.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
        }

        private void MoveUpdate()
        {
            float h = ParkInput.Axis("Horizontal");
            float v = ParkInput.Axis("Vertical");
            Vector3 dir = transform.right * h + transform.forward * v;
            if (dir.sqrMagnitude > 1f) dir.Normalize();
            float speed = ParkInput.Held(KeyCode.LeftShift) ? runSpeed : walkSpeed;

            if (_cc.isGrounded)
            {
                if (_velocity.y < 0) _velocity.y = -2f;
                if (ParkInput.JumpDown())
                    _velocity.y = Mathf.Sqrt(jumpHeight * -2f * gravity);
            }
            _velocity.y += gravity * Time.deltaTime;
            Vector3 motion = (dir * speed + Vector3.forward * 0f) * Time.deltaTime;
            motion.y = _velocity.y * Time.deltaTime;
            _cc.Move(motion);

        }

        private void ClimbUpdate()
        {
            float v = ParkInput.Axis("Vertical");
            _climbH += v * climbSpeed * Time.deltaTime;
            _climbH = Mathf.Clamp(_climbH, 0f, _ladder.climbHeight);

            Vector3 target = _ladder.SamplePoint(_climbH);
            transform.position = Vector3.Lerp(transform.position, target, 12f * Time.deltaTime);

            // лицом к лестнице
            Quaternion face = Quaternion.LookRotation(-_ladder.Face, Vector3.up);
            transform.rotation = Quaternion.Slerp(transform.rotation, face, 10f * Time.deltaTime);
            _yaw = transform.eulerAngles.y;

            CurrentPrompt = "W/S — вверх/вниз, E — отпустить";
            if (ParkInput.Down(interractKey) || ParkInput.JumpDown())
            {
                _ladder = null;
                _exitCooldown = 0.25f;
                _velocity = Vector3.zero;
                return;
            }

            // --- ВЕРХ: дошли до конца — САМИ сходим на площадку у гондолы.
            // Шагаем наружу от башни (на настил) и чуть вперёд по площадке.
            if (_climbH >= _ladder.climbHeight - 0.02f && v > 0.05f)
            {
                Vector3 n = _ladder.Face;
                Vector3 step = _ladder.Top
                             + Vector3.up * (0.05f)
                             + n * 0.95f;
                _ladder = null;
                _exitCooldown = 0.5f;
                _cc.enabled = false;
                transform.position = step;
                _cc.enabled = true;
                _velocity = Vector3.zero;
                CurrentPrompt = "E — спуститься по лестнице";
                return;
            }

            // --- НИЗ: спустились до упора — сами отпускаем лестницу и
            // отходим от неё на шаг, чтобы не «прилипнуть» снова.
            if (_climbH <= 0.02f && v < -0.05f)
            {
                Vector3 n = _ladder.Face;
                Vector3 step = _ladder.SamplePoint(0f) + n * 0.85f;
                _ladder = null;
                _exitCooldown = 0.6f;
                _cc.enabled = false;
                transform.position = step;
                _cc.enabled = true;
                _velocity = Vector3.zero;
                CurrentPrompt = "E — взобраться";
            }
        }
    }
}
