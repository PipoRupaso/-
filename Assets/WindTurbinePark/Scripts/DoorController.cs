using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Створка двери / люка / ворот. Поворачивает узел вокруг локальной оси
    /// на заданный угол. Вешается на узел tower_door, nacelle_hatch, gate_*.
    /// </summary>
    public class DoorController : MonoBehaviour
    {
        public Vector3 axis = Vector3.up;
        public float openAngle = 95f;
        public float speed = 2.4f;
        [Tooltip("Стартовое состояние")] public bool startOpen = false;
        [Tooltip("Открывать при подходе игрока")] public bool autoOpenOnApproach = true;
        public float approachRadius = 3.5f;

        private Quaternion _closed;
        private float _t;
        private Transform _player;

        private void Awake()
        {
            _closed = transform.localRotation;
            _t = startOpen ? 1f : 0f;
            Apply();
        }

        private void Start()
        {
#if UNITY_2023_1_OR_NEWER
            var pc = Object.FindFirstObjectByType<PlayerClimber>();
#else
            var pc = Object.FindObjectOfType<PlayerClimber>();
#endif
            if (pc != null) _player = pc.transform;
        }

        public void Toggle() => _t = _t > 0.5f ? 0f : 1f;
        public void SetOpen(bool open) => _t = open ? 1f : 0f;

        private void Update()
        {
            if (autoOpenOnApproach && _player != null)
            {
                float d = Vector3.Distance(_player.position, transform.position);
                _t = Mathf.MoveTowards(_t, d < approachRadius ? 1f : 0f, speed * Time.deltaTime);
            }
            Apply();
        }

        private void Apply()
        {
            transform.localRotation = _closed * Quaternion.AngleAxis(openAngle * _t, axis);
        }
    }
}
