using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Створка двери башни. Дверь ВСЕГДА закрыта, пока её не откроют явно:
    /// раньше стояло autoOpenOnApproach = true, из-за чего на подходе игрока
    /// створка сама начинала ездить и «отвисала» на петлях.
    ///
    /// Направление открытия берётся из модели (meta.sign в узле tower_door),
    /// а не задаётся угадыванием: в COLLADA у створки уже есть шарнир
    /// на краю рамы, и вращать её нужно в правильную сторону.
    /// </summary>
    public class DoorController : MonoBehaviour
    {
        [Tooltip("Ось вращения створки")]
        public Vector3 axis = Vector3.up;
        [Tooltip("Угол полного открытия, градусы")]
        public float openAngle = 95f;
        [Tooltip("Скорость хода створки: доля пути в секунду")]
        public float speed = 2.2f;
        [Tooltip("Стартовое состояние: по умолчанию закрыта")]
        public bool startOpen = false;
        [Tooltip("Направление открытия: 1 или -1 (из данных модели)")]
        public float sign = 1f;

        [Header("Игрок")]
        [Tooltip("Открывать по нажатию E рядом с дверью (не автоматически!)")]
        public bool openOnInteract = true;
        [Tooltip("Дистанция, с которой дверь слышит игрока, м")]
        public float interactRadius = 2.6f;

        private Quaternion _closed;
        private float _t;
        private float _target;
        private Transform _player;
        private float _playerRetry;

        public bool IsOpen => _t > 0.5f;
        public float OpenAmount => _t;

        void Awake()
        {
            _closed = transform.localRotation;
            _t = startOpen ? 1f : 0f;
            _target = _t;
            Apply();
        }

        void Start()
        {
            // Игрок создаётся визардом ПОСЛЕ префабов ВЭУ. Одиночного поиска
            // в Start недостаточно: дверь навсегда оставалась без игрока.
            _playerRetry = 0f;
        }

        public void Toggle() => _target = _target > 0.5f ? 0f : 1f;
        public void SetOpen(bool open) => _target = open ? 1f : 0f;

        void Update()
        {
            if (openOnInteract && _player == null)
            {
                _playerRetry -= Time.deltaTime;
                if (_playerRetry <= 0f)
                {
                    _playerRetry = 0.5f;
                    var pc = ParkFind.First<PlayerClimber>();
                    if (pc != null) _player = pc.transform;
                }
            }
            if (openOnInteract && _player != null)
            {
                float d = Vector3.Distance(_player.position, transform.position);
                if (d < interactRadius && ParkInput.Down(KeyCode.E))
                    Toggle();
            }
            // плавный ход створки к целевому положению (0 или 1)
            _t = Mathf.MoveTowards(_t, _target, speed * Time.deltaTime);
            Apply();
        }

        void Apply()
        {
            // нормализуем угол, чтобы Mathf.MoveTowards не «дрожал» на границе
            transform.localRotation = _closed *
                Quaternion.AngleAxis(openAngle * sign * _t, axis.normalized);
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1f, 0.7f, 0.2f, 0.5f);
            Gizmos.DrawWireSphere(transform.position, interactRadius);
        }
    }
}
