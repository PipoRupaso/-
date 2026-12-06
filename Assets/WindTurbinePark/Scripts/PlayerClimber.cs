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

        private CharacterController _cc;
        private Vector3 _velocity;
        private float _yaw, _pitch;
        private LadderClimbZone _ladder;
        private float _climbH;
        private float _exitCooldown;

        public bool IsClimbing => _ladder != null;
        public string CurrentPrompt { get; private set; }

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
            Debug.Log($"[ВЭУ] игрок: камера={(view != null ? view.name : "НЕТ")}, " +
                      $"CharacterController=[{_cc.height:0.00} x {_cc.radius:0.00}], " +
                      $"позиция={transform.position}, ввод={ParkInput.ModeName}");
        }

        private void Update()
        {
            _exitCooldown -= Time.deltaTime;
            Look();

            if (_ladder != null) { ClimbUpdate(); return; }

            MoveUpdate();

            // E через общий шлюз ввода (Input Manager и новый Input System)
            if (ParkInput.Down(interractKey) && _exitCooldown <= 0f)
            {
                var zone = FindLadder(transform.position);
                if (zone != null)
                {
                    _ladder = zone;
                    _climbH = Mathf.Clamp(transform.position.y - zone.basePoint.y, 0f, zone.climbHeight);
                    _velocity = Vector3.zero;
                }
            }
        }

        private LadderClimbZone FindLadder(Vector3 p)
        {
            foreach (var zone in Object.FindObjectsOfType<LadderClimbZone>())
                if (zone.Contains(p)) return zone;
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
                _yaw += ParkInput.MouseX * mouseSensitivity;
                _pitch = Mathf.Clamp(_pitch - ParkInput.MouseY * mouseSensitivity, -80f, 80f);
            }
            transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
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

            CurrentPrompt = FindLadder(transform.position) != null ? "E — взобраться" : null;
        }

        private void ClimbUpdate()
        {
            float v = ParkInput.Axis("Vertical");
            _climbH += v * climbSpeed * Time.deltaTime;
            _climbH = Mathf.Clamp(_climbH, 0f, _ladder.climbHeight);

            Vector3 target = _ladder.SamplePoint(_climbH);
            _cc.enabled = false;
            transform.position = Vector3.Lerp(transform.position, target, 12f * Time.deltaTime);
            _cc.enabled = true;

            // лицом к лестнице
            Quaternion face = Quaternion.LookRotation(-_ladder.faceDir.normalized, Vector3.up);
            transform.rotation = Quaternion.Slerp(transform.rotation, face, 10f * Time.deltaTime);

            CurrentPrompt = "W/S — вверх/вниз, E — отпустить";
            if (ParkInput.Down(interractKey) || ParkInput.JumpDown())
            {
                _ladder = null;
                _exitCooldown = 0.25f;
                _velocity = Vector3.zero;
            }
            // на самом верху — шаг НА площадку (наружу от башни, а не внутрь)
            if (_climbH >= _ladder.climbHeight - 0.02f && v > 0.1f)
            {
                Vector3 top = _ladder.Top;
                Vector3 step = top + Vector3.up * 0.15f
                               + _ladder.faceDir.normalized * 0.9f;
                _ladder = null;
                _exitCooldown = 0.4f;
                _cc.enabled = false;
                transform.position = step;
                _cc.enabled = true;
            }
        }
    }
}
