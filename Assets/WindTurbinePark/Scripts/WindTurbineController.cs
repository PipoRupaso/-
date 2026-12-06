using System.Collections.Generic;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Ротор, рыскание и лопасти. Все машины парка смотрят ТУДА ЖЕ, куда дует
    /// ветер (WindSystem), потому что ветер один на всех.
    ///
    /// Вращение накладывается ПОВЕРХ позы из модели: в COLLADA ротор уже стоит
    /// под углом конуса, лопасти — под своими азимутами. Если перезаписывать
    /// localRotation целиком, модель «складывается».
    /// </summary>
    [DisallowMultipleComponent]
    public class WindTurbineController : MonoBehaviour
    {
        [Header("Ротор")]
        [Tooltip("Номинальные обороты ротора, об/мин")]
        public float nominalRpm = 12f;

        [Tooltip("Ограничение сверху, чтобы лопасти не «стробировали» на низком FPS")]
        public float maxDegPerSecond = 95f;

        [Tooltip("Плавность разгона/останова, ед/с")]
        public float spinResponse = 0.55f;

        [Tooltip("Шаг лопастей вокруг своей оси, градусы")]
        public float pitchDeg = 0f;

        [Header("Рыскание (гондола по ветру)")]
        public bool followWind = true;
        [Tooltip("Скорость доворота гондолы, град/с")]
        public float yawSpeed = 4f;
        [Tooltip("Разброс индивидуальной позы, градусы (0 — все идеально в ветер)")]
        public float yawJitter = 0f;

        [Header("Оси (заполняет меню 2 из манифеста)")]
        public Vector3 rotorAxis = Vector3.forward;
        public Vector3 bladeAxis = Vector3.up;

        private Transform _rotor;
        private Transform _yaw;
        private readonly List<Transform> _blades = new List<Transform>();
        private readonly Dictionary<Transform, Quaternion> _holderRest =
            new Dictionary<Transform, Quaternion>();

        private Quaternion _rotorRest;
        private Quaternion _yawRest;
        // поза узла рыскания в мире на старте: от неё считаем доворот по ветру
        private Quaternion _yawRestWorld;
        private Vector3 _noseRestWorld = Vector3.forward;
        private float _angle;
        private float _speed;
        private float _yawJitterSeed;

        public Transform Rotor => _rotor;
        public Transform Yaw => _yaw;

        /// <summary>Текущая скорость ротора в об/мин — для HUD и геймплея.</summary>
        public float CurrentRpm => nominalRpm * _speed;

        void Awake()
        {
            _rotor = FindChild(transform, "rotor");
            _yaw = FindChild(transform, "yaw");

            foreach (var t in GetComponentsInChildren<Transform>(true))
            {
                if (t.name.StartsWith("blade_") && t.name.Length == 7 &&
                    t.name[6] >= '0' && t.name[6] <= '9')
                    _blades.Add(t);
            }

            if (_rotor != null) _rotorRest = _rotor.localRotation;
            if (_yaw != null)
            {
                _yawRest = _yaw.localRotation;
                _yawRestWorld = _yaw.rotation;
                // «нос» гондолы в мире на старте, спроецированный на землю
                _noseRestWorld = _yawRestWorld * Vector3.forward;
                _noseRestWorld.y = 0f;
                if (_noseRestWorld.sqrMagnitude < 1e-4f) _noseRestWorld = Vector3.forward;
                _noseRestWorld.Normalize();
            }

            // индивидуальный сдвиг фазы: одинаковые модели не «маршируют» в такт
            _yawJitterSeed = (transform.position.x * 0.017f + transform.position.z * 0.031f);
            _speed = 0.2f;
        }

        static Transform FindChild(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }

        void Update()
        {
            var wind = WindSystem.Instance != null ? WindSystem.Instance : WindSystem.GetOrCreate();
            float dt = Time.deltaTime;
            if (wind == null) return;

            // ---- ротор: угол растёт по ветру, с ограничением скорости ----
            float target = Mathf.Clamp(wind.Strength, 0f, 1f);
            _speed = Mathf.MoveTowards(_speed, target, spinResponse * dt);
            if (_rotor != null && _speed > 0.001f)
            {
                float degPerSec = RotorDegPerSecond();
                _angle = Mathf.Repeat(_angle + degPerSec * dt, 360f);
                _rotor.localRotation = _rotorRest *
                    Quaternion.AngleAxis(_angle, rotorAxis.normalized);
            }

            // ---- лопасти: только pitch, азимут задан ротором ----
            if (Mathf.Abs(pitchDeg) > 0.01f)
            {
                for (int i = 0; i < _blades.Count; i++)
                {
                    var b = _blades[i];
                    if (b == null) continue;
                    var holder = b.childCount > 0 ? b.GetChild(0) : null;
                    if (holder == null) continue;
                    if (!_holderRest.TryGetValue(holder, out var rest))
                    {
                        rest = holder.localRotation;
                        _holderRest[holder] = rest;
                    }
                    holder.localRotation = rest *
                        Quaternion.AngleAxis(pitchDeg, bladeAxis.normalized);
                }
            }

            // ---- гондола: нос по ветру, плавно ----
            if (followWind && _yaw != null)
            {
                // Раньше доворот считался через transform.rotation корня,
                // а у каждой ВЭУ свой поворот на площадке — поэтому машины
                // смотрели в РАЗНЫЕ стороны. Теперь цель — мировая ориентация:
                // поворачиваем стартовый «нос» гондолы строго в ветер.
                float jitter = Mathf.Sin(_yawJitterSeed) * yawJitter;
                float a = (wind.DirectionNow + jitter) * Mathf.Deg2Rad;
                Vector3 wantNose = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
                Quaternion align = Quaternion.FromToRotation(_noseRestWorld, wantNose);
                Quaternion wantWorld = align * _yawRestWorld;
                _yaw.rotation = Quaternion.RotateTowards(
                    _yaw.rotation, wantWorld, yawSpeed * dt);
            }
        }

        /// <summary>Угловая скорость ротора в град/с с ограничением на «строб».</summary>
        float RotorDegPerSecond()
        {
            float rpm = nominalRpm * _speed;
            float deg = rpm * 6f;                    // 1 об/мин = 6 град/с
            return Mathf.Min(deg, maxDegPerSecond);
        }

        /// <summary>Совместимость с прежним кодом: задать ветер напрямую.</summary>
        public void SetWind(float value)
        {
            nominalRpm = Mathf.Max(0f, nominalRpm);
            _speed = Mathf.Clamp01(value);
        }
    }
}
