using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Живой салон: руль поворачивается вслед за управляемыми колёсами, педали газа, тормоза и сцепления нажимаются,
    /// стрелка спидометра показывает скорость, рычаг ручного тормоза поднимается.
    ///
    /// Узлы салона (steering_wheel, pedal_gas, pedal_brake, pedal_clutch, speedo_needle, handbrake_lever) лежат в модели с
    /// единичной матрицей: вершины сразу в координатах кузова, поэтому ничего не теряется при импорте DAE. Вращаем мы их
    /// ВОКРУГ ТОЧКИ в системе машины: точка и ось — константы из tools/uaz/dims.py (ниже; build.py сверяет их при каждой
    /// сборке модели), переведённые в систему машины через UazVehicle.FromModel — это учитывает зеркало оси X при импорте,
    /// разворот и сдвиг модели. Знак поворота каждого узла подбирается по геометрии (куда на самом деле уезжает меш при
    /// пробном повороте), поэтому от конвенций осей и от зеркала результат не зависит.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(UazVehicle))]
    public class UazVehicleCockpit : MonoBehaviour
    {
        // ---- константы салона (tools/uaz/dims.py: +X — левый борт, +Z — нос). Правишь здесь — правь и там.
        /// <summary>Глаза водителя (камера «из кабины»).</summary>
        public static readonly Vector3 Eye = new Vector3(0.32f, 1.68f, 1.12f);
        public static readonly Vector3 WheelHub = new Vector3(0.32f, 1.27f, 1.50f);
        public const float WheelPhiDeg = 32f;
        public static readonly Vector3 GasPivot = new Vector3(0.20f, 0.64f, 1.62f);
        public static readonly Vector3 BrakePivot = new Vector3(0.32f, 1.02f, 1.775f);
        public static readonly Vector3 ClutchPivot = new Vector3(0.44f, 1.02f, 1.775f);
        public const float GasTravelDeg = 18f;
        public const float BrakeTravelDeg = 16f;
        public const float ClutchTravelDeg = 20f;
        public const float ClusterX0 = 0.10f;
        public const float ClusterX1 = 0.56f;
        public const float ClusterY0 = 1.14f;
        public const float ClusterY1 = 1.38f;
        public const float ClusterZ0 = 1.665f;
        public const float ClusterZ1 = 1.745f;
        public const float SpeedoU = 0.50f;
        public const float SpeedoV = 0.56f;
        public const float SpeedoMaxKmh = 120f;
        public const float SpeedoSweepDeg = 270f;
        public static readonly Vector3 HandbrakePivot = new Vector3(0.085f, 1.00f, 1.08f);
        public const float HandbrakeTravelDeg = 24f;

        [Header("Руль")]
        [Tooltip("Полный ход руля в одну сторону, оборотов (у УАЗа около полутора)")]
        public float wheelTurns = 1.5f;
        [Header("Педали")]
        [Tooltip("Как быстро педаль догоняет нажатие, 1/с")]
        public float pedalSpeed = 16f;
        [Header("Приборы")]
        [Tooltip("Как быстро стрелка спидометра догоняет скорость, 1/с")]
        public float needleSpeed = 6f;

        sealed class Part
        {
            public Transform node;
            public Vector3 pivot;           // точка вращения в системе машины
            public Vector3 axis;            // ось вращения в системе машины (единичная)
            public Vector3 basePos;         // исходное положение узла в системе машины
            public Quaternion baseRot;      // исходный поворот узла относительно машины
            public float sign = 1f;         // знак угла: куда на самом деле «нажимается»
            public float angle;             // текущий угол, градусы
        }

        UazVehicle _car;
        Part _wheel, _gas, _brake, _clutch, _needle, _handbrake;
        Vector3 _clusterUp, _clusterRight;  // «вверх по щитку» и «вправо по шкале» в системе машины (как нарисовано в модели)
        float _clutchLevel;
        float _needleT;
        bool _ready;

        /// <summary>Крутится ли руль и двигаются ли педали (узлы найдены). Нужно тестам.</summary>
        public bool IsReady { get { return _ready; } }

        void Start()
        {
            _car = GetComponent<UazVehicle>();
            if (_car == null || !_car.IsReady) { enabled = false; return; }
            Build();
        }

        // ================================================================== сборка
        Part MakePart(string nodeName, Vector3 pivotModel, Vector3 axisModel)
        {
            Transform node = UazVehicle.FindDeep(_car.model, nodeName);
            if (node == null) return null;
            Transform ct = _car.transform;
            var p = new Part();
            p.node = node;
            p.pivot = _car.FromModel(pivotModel);
            p.axis = _car.FromModelDir(axisModel).normalized;
            p.basePos = ct.InverseTransformPoint(node.position);
            p.baseRot = Quaternion.Inverse(ct.rotation) * node.rotation;
            return p;
        }

        /// <summary>Знак поворота: пробный поворот на 10° должен уводить центр меша узла туда, куда надо (cond получает смещённый вектор и исходный).</summary>
        float PickSign(Part p, System.Func<Vector3, Vector3, bool> cond)
        {
            Vector3 v = _car.LocalCenterOf(p.node) - p.pivot;
            Vector3 w = Quaternion.AngleAxis(10f, p.axis) * v;
            return cond(w, v) ? 1f : -1f;
        }

        void Build()
        {
            // руль: ось — на водителя и вверх; поворот направо — «верх руля уходит вправо от водителя»
            float phi = WheelPhiDeg * Mathf.Deg2Rad;
            Vector3 wheelAxis = new Vector3(0f, Mathf.Sin(phi), -Mathf.Cos(phi));
            Vector3 wheelUp = new Vector3(0f, Mathf.Cos(phi), Mathf.Sin(phi));
            Vector3 rightDriver = new Vector3(-1f, 0f, 0f);            // в модели водитель сидит у +X: его «вправо» — это −X
            _wheel = MakePart("steering_wheel", WheelHub, wheelAxis);
            if (_wheel != null)
            {
                // верх обода должен уходить к ПРАВОМУ борту машины (+X в системе машины, машина едет в +Z): руль крутится
                // туда же, куда поворачивают колёса, при любом зеркале модели
                Vector3 up = _car.FromModelDir(wheelUp);
                Vector3 moved = Quaternion.AngleAxis(10f, _wheel.axis) * up;
                _wheel.sign = Vector3.Dot(moved, Vector3.right) >= 0f ? 1f : -1f;
            }

            // педали: качаются вокруг оси X машины
            Vector3 axisX = new Vector3(1f, 0f, 0f);
            _gas = MakePart("pedal_gas", GasPivot, axisX);
            if (_gas != null) _gas.sign = PickSign(_gas, (w, v) => w.y < v.y);          // нажатая педаль газа — ниже
            _brake = MakePart("pedal_brake", BrakePivot, axisX);
            if (_brake != null) _brake.sign = PickSign(_brake, (w, v) => w.z > v.z);    // подвесная педаль уходит от водителя вперёд
            _clutch = MakePart("pedal_clutch", ClutchPivot, axisX);
            if (_clutch != null) _clutch.sign = PickSign(_clutch, (w, v) => w.z > v.z);

            // ручной тормоз: рычаг поднимается
            _handbrake = MakePart("handbrake_lever", HandbrakePivot, axisX);
            if (_handbrake != null) _handbrake.sign = PickSign(_handbrake, (w, v) => w.y > v.y);

            // стрелка спидометра: вращается вокруг нормали щитка (на водителя)
            Vector3 upC = new Vector3(0f, ClusterY1 - ClusterY0, ClusterZ1 - ClusterZ0).normalized;
            Vector3 nC = Vector3.Cross(upC, rightDriver).normalized;
            if (nC.z > 0f) nC = -nC;
            Vector3 center = new Vector3(ClusterX1 + (ClusterX0 - ClusterX1) * SpeedoU,
                                         ClusterY0 + (ClusterY1 - ClusterY0) * SpeedoV,
                                         ClusterZ0 + (ClusterZ1 - ClusterZ0) * SpeedoV);
            _needle = MakePart("speedo_needle", center + nC * 0.004f, nC);
            _clusterUp = _car.FromModelDir(upC);
            _clusterRight = _car.FromModelDir(rightDriver);
            if (_needle != null)
            {
                // знак поворота — по пробному шагу в 67,5° (меньше 180°): SignedAngle на всей шкале в 270° «заворачивался» бы
                Vector3 a0 = NeedleDir(0f), a1 = NeedleDir(0.25f);
                _needle.sign = Vector3.Dot(_needle.axis, Vector3.Cross(a0, a1)) >= 0f ? 1f : -1f;
            }

            _ready = _wheel != null || _gas != null || _needle != null;
        }

        /// <summary>Куда смотрит стрелка при доле шкалы t (0 — ноль слева-снизу, дальше по часовой), в системе машины.</summary>
        Vector3 NeedleDir(float t)
        {
            float a = (t - 0.5f) * SpeedoSweepDeg * Mathf.Deg2Rad;      // от вертикали вверх по часовой для водителя
            return _clusterUp * Mathf.Cos(a) + _clusterRight * Mathf.Sin(a);
        }

        // ================================================================== каждый кадр
        void Apply(Part p, float angleDeg)
        {
            if (p == null || p.node == null) return;
            Quaternion q = Quaternion.AngleAxis(angleDeg * p.sign, p.axis);
            Transform ct = _car.transform;
            p.node.position = ct.TransformPoint(p.pivot + q * (p.basePos - p.pivot));
            p.node.rotation = ct.rotation * q * p.baseRot;
        }

        void LateUpdate()
        {
            if (!_ready || _car == null || !_car.IsReady) return;
            float dt = Time.deltaTime;
            float kp = 1f - Mathf.Exp(-pedalSpeed * dt);
            bool driven = _car.HasDriver;

            if (_wheel != null)
            {
                float steer = driven ? _car.Steer : 0f;
                _wheel.angle = Mathf.Lerp(_wheel.angle, steer * wheelTurns * 360f, 1f - Mathf.Exp(-14f * dt));
                Apply(_wheel, _wheel.angle);
            }
            if (_gas != null)
            {
                _gas.angle = Mathf.Lerp(_gas.angle, driven ? _car.Throttle * GasTravelDeg : 0f, kp);
                Apply(_gas, _gas.angle);
            }
            if (_brake != null)
            {
                _brake.angle = Mathf.Lerp(_brake.angle, driven ? _car.Brake * BrakeTravelDeg : 0f, kp);
                Apply(_brake, _brake.angle);
            }
            if (_clutch != null)
            {
                // сцепление выжимается на время переключения передачи
                _clutchLevel = Mathf.MoveTowards(_clutchLevel, (driven && _car.Shifting) ? 1f : 0f, dt * 9f);
                _clutch.angle = _clutchLevel * ClutchTravelDeg;
                Apply(_clutch, _clutch.angle);
            }
            if (_handbrake != null)
            {
                _handbrake.angle = Mathf.Lerp(_handbrake.angle, _car.Handbrake * HandbrakeTravelDeg, kp);
                Apply(_handbrake, _handbrake.angle);
            }
            if (_needle != null)
            {
                float target = Mathf.Clamp01(_car.SpeedKmh / SpeedoMaxKmh);
                _needleT = Mathf.Lerp(_needleT, target, 1f - Mathf.Exp(-needleSpeed * dt));
                Apply(_needle, _needleT * SpeedoSweepDeg);
            }
        }
    }
}
