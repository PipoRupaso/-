using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Единый ветер для всего парка. Один источник правды: и гондолы ВЭУ,
    /// и трава смотрят туда, куда дует ветер. Раньше каждый контроллер
    /// крутил свою случайную фазу — машины смотрели в разные стороны.
    ///
    /// Модель ветра:
    ///   • базовое направление (градусы, как компас) — общее для парка;
    ///   • медленные «порывы»: две синусоиды с разными периодами дают
    ///     естественное нарастание/спад, без резких скачков;
    ///   • направление чуть «гуляет» (±yawSpread) — так гондолы живут;
    ///   • всё считается БЕЗ Random: значения детерминированы, поэтому
    ///     трава и ВЭУ всегда согласованы в одном кадре.
    ///
    /// Значения публикуются в шейдеры через Shader.SetGlobal*, поэтому
    /// трава не знает про этот класс и не тратит CPU на каждый кустик.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class WindSystem : MonoBehaviour
    {
        /// <summary>Ссылка на единственный экземпляр; обнуляется до загрузки сцены.</summary>
        static WindSystem _instance;

        [Header("Направление")]
        [Tooltip("Куда дует ветер, градусы по компасу (0 — на север, +Z)")]
        [Range(0f, 360f)] public float directionDeg = 210f;
        [Tooltip("Насколько направление гуляет в стороны, градусы")]
        public float yawSpread = 6f;
        [Tooltip("Период колебания направления, с")]
        public float directionPeriod = 37f;

        [Header("Сила")]
        [Tooltip("Средняя скорость ветра, м/с")]
        public float baseSpeed = 9f;
        [Tooltip("Амплитуда порывов, м/с")]
        public float gustAmplitude = 4f;
        [Tooltip("Период медленного порыва, с")]
        public float gustPeriodA = 23f;
        [Tooltip("Период быстрого порыва, с")]
        public float gustPeriodB = 7.3f;

        [Header("Отдача в шейдеры травы")]
        public bool pushToShaders = true;

        static readonly int WindId = Shader.PropertyToID("_GrassWind");
        static readonly int WindTimeId = Shader.PropertyToID("_GrassWindTime");

        /// <summary>Текущее направление ветра в мировых координатах (XZ).</summary>
        public Vector3 Direction
        {
            get
            {
                float a = (DirectionNow) * Mathf.Deg2Rad;
                return new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
            }
        }

        /// <summary>Текущая скорость, м/с.</summary>
        public float Speed { get; private set; }

        /// <summary>Нормированная сила 0..1.5 — её получают роторы и трава.</summary>
        public float Strength { get; private set; }

        /// <summary>Куда смотрит гондола: нос по ветру, градусы.</summary>
        public float DirectionNow { get; private set; }

        /// <summary>Единственный экземпляр: создаётся сам, если в сцене нет.</summary>
        /// <summary>Единственный экземпляр в сцене (может быть null до Awake).</summary>
        public static WindSystem Instance => _instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Bootstrap()
        {
            _instance = null;
        }

        public static WindSystem GetOrCreate()
        {
            if (_instance != null) return _instance;
            _instance = ParkFind.First<WindSystem>();
            if (_instance == null)
            {
                var go = new GameObject("WindSystem");
                _instance = go.AddComponent<WindSystem>();
            }
            return _instance;
        }

        void Awake()
        {
            _instance = this;
            DirectionNow = directionDeg;
            Speed = baseSpeed;
            Strength = 1f;
        }

        // ОПТИМИЗАЦИЯ: порывы меняются медленно (периоды — десятки секунд),
        // поэтому пересчитываем их 30 раз в секунду, а не каждый кадр.
        // Роторы и трава читают Strength из свойства — значение просто чуть
        // «задерживается» на кадр-два, глазом это не видно.
        const float TickInterval = 1f / 30f;
        float _nextTick;
        Vector4 _lastWind;
        float _lastWindTime = float.NaN;

        void Update()
        {
            float t = Time.time;
            if (t < _nextTick) return;
            _nextTick = t + TickInterval;

            // медленный порыв + быстрый: сумма не выходит за 0..1
            float gust = Mathf.Sin(t * Mathf.PI * 2f / Mathf.Max(1f, gustPeriodA)) * 0.62f
                       + Mathf.Sin(t * Mathf.PI * 2f / Mathf.Max(1f, gustPeriodB) + 1.7f) * 0.38f;

            Speed = Mathf.Max(0.2f, baseSpeed + gust * gustAmplitude);
            // 0 при штиле, 1 при средней скорости, до 1.5 при сильном порыве
            Strength = Mathf.Clamp(Speed / Mathf.Max(0.5f, baseSpeed), 0f, 1.5f);

            // направление «гуляет» — гондолы слегка доворачиваются
            float wobble = Mathf.Sin(t * Mathf.PI * 2f / Mathf.Max(1f, directionPeriod));
            DirectionNow = directionDeg + wobble * yawSpread;

            if (pushToShaders)
            {
                Vector4 dir = Direction;
                // xy — направление, z — сила, w — коэффициент порыва
                var wind = new Vector4(dir.x, dir.z, Strength, 0.75f + 0.25f * gust);
                if ((wind - _lastWind).sqrMagnitude > 1e-6f)
                {
                    _lastWind = wind;
                    Shader.SetGlobalVector(WindId, wind);
                }
                if (float.IsNaN(_lastWindTime) || Mathf.Abs(_lastWindTime - t) > 1e-4f)
                {
                    _lastWindTime = t;
                    Shader.SetGlobalFloat(WindTimeId, t);
                }
            }
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.4f, 0.7f, 1f, 0.9f);
            Vector3 p = transform.position;
            Gizmos.DrawLine(p, p + Direction * (6f + Speed));
            for (int i = -1; i <= 1; i++)
            {
                Vector3 side = Quaternion.Euler(0f, 90f, 0f) * Direction * (0.8f + i * 0.5f);
                Gizmos.DrawLine(p + side, p + Direction * (4f + Speed) + side);
            }
        }
    }
}
