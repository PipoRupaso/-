using System.Collections.Generic;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Вращение ротора и рыскание гондолы. Вешается на корень модели (WTG_xx);
    /// дочерние узлы rotor / yaw / blade_N ищутся автоматически.
    /// </summary>
    [DisallowMultipleComponent]
    public class WindTurbineController : MonoBehaviour
    {
        [Header("Ротор")]
        [Tooltip("Номинальные обороты ротора, об/мин")]
        public float nominalRpm = 15f;

        [Tooltip("Текущий коэффициент (0 — стоянка, 1 — номинал)")]
        [Range(0f, 1.5f)] public float windFactor = 1f;

        [Tooltip("Плавность разгона/останова, ед/с")]
        public float spinResponse = 0.6f;

        [Tooltip("Угол поворота лопасти вокруг своей оси, градусы")]
        public float pitchDeg = 3f;

        [Header("Рыскание (yaw)")]
        public bool autoYaw = true;
        [Tooltip("Период полного обхода флюгера, с")]
        public float yawPeriod = 420f;
        [Range(0f, 90f)] public float yawRange = 25f;

        [Header("Аниматоры")]
        public bool animateCrane = true;
        public float cranePeriod = 55f;

        private Transform _rotor;
        private Transform _yaw;
        private readonly List<Transform> _blades = new List<Transform>();
        private Transform _crane;
        private Transform[] _craneParts;
        private float _angle;
        private float _yawBase;
        private float _speed;
        private float _craneBase;

        public Transform Rotor => _rotor;
        public Transform Yaw => _yaw;
        public IReadOnlyList<Transform> Blades => _blades;

        private void Awake()
        {
            _rotor = FindChild(transform, "rotor");
            _yaw = FindChild(transform, "yaw");
            _crane = FindChild(transform, "crane_boom");
            foreach (var t in GetComponentsInChildren<Transform>(true))
            {
                if (t.name.StartsWith("blade_") && t.parent != null &&
                    !t.name.Contains("cuff") && !t.name.Contains("root") &&
                    t.childCount >= 0 && t.name.Length <= 8)
                {
                    // узлы blade_N — «pitch-узлы», у них в родителях rotor
                    if (t.name.IndexOf('_') == 5)
                        _blades.Add(t);
                }
            }
            if (_yaw != null) _yawBase = _yaw.localEulerAngles.y;
            _speed = windFactor;
        }

        private static Transform FindChild(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }

        public void SetWind(float factor)
        {
            windFactor = Mathf.Clamp(factor, 0f, 1.5f);
        }

        private void Update()
        {
            float dt = Time.deltaTime;

            // разгон/торможение ротора
            _speed = Mathf.MoveTowards(_speed, windFactor, spinResponse * dt);

            if (_rotor != null)
            {
                float rpm = nominalRpm * _speed;
                _angle += rpm * 6f * dt;               // 360 град/мин -> 6 град/с на 1 rpm
                _angle = Mathf.Repeat(_angle, 360f);
                _rotor.localRotation = Quaternion.Euler(0f, 0f, _angle);
            }

            foreach (var b in _blades)
            {
                if (b == null) continue;
                // Pitch-узел поворачивается вокруг оси лопасти, сохраняя азимут
                var holder = b.childCount > 0 ? b.GetChild(0) : null;
                if (holder != null)
                    holder.localRotation = Quaternion.Euler(pitchDeg, 0f, 0f);
            }

            if (autoYaw && _yaw != null)
            {
                float t = Mathf.Sin(Time.time * Mathf.PI * 2f / Mathf.Max(1f, yawPeriod));
                _yaw.localRotation = Quaternion.Euler(0f, _yawBase + t * yawRange, 0f);
            }

            if (animateCrane && _crane != null)
            {
                float t = Mathf.Sin(Time.time * Mathf.PI * 2f / Mathf.Max(1f, cranePeriod));
                _crane.localRotation = Quaternion.Euler(0f, t * 55f, 0f);
            }
        }
    }
}
