using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Двигатель + сцепление + 4-ступенчатая коробка-автомат + раздатка. Никаких объектов Unity — только числа,
    /// поэтому класс одинаково работает в игре и в тестовом прогоне.
    ///
    /// Как считается:
    ///  1. Обороты двигателя привязаны к колёсам через передаточное число (жёсткая связь, «сцепление замкнуто»),
    ///     пока колёса крутятся быстрее «пола проскальзывания». Ниже пола (трогание с места) сцепление
    ///     проскальзывает: обороты держатся у пола, а момент ограничен ёмкостью сцепления.
    ///  2. Момент двигателя берётся с кривой по оборотам и газу; при отпущенном газе остаётся торможение двигателем
    ///     (только при замкнутом сцеплении).
    ///  3. Момент на колёсах = момент двигателя × передаточное × КПД. Знак у заднего хода отрицательный.
    ///  4. Автомат переключает по оборотам, зависящим от газа (в горку и при «полу» — позже, при отпускании —
    ///     раньше), с задержкой на переключение, при которой момент пропадает.
    /// </summary>
    public class UazDrivetrain
    {
        readonly UazTuning _t;

        /// <summary>Обороты двигателя, об/мин.</summary>
        public float Rpm;
        /// <summary>-1 — задний, 0 — нейтраль, 1…N — передачи вперёд.</summary>
        public int Gear;
        public bool EngineRunning;
        /// <summary>Включена понижающая передача раздатки.</summary>
        public bool LowRange;
        /// <summary>Момент двигателя на коленвале (с учётом отсечки), Н·м. Для телеметрии.</summary>
        public float EngineTorque;
        /// <summary>Суммарный момент на ведущих колёсах со знаком (вперёд +), Н·м.</summary>
        public float WheelTorque;
        /// <summary>Приведённый к колёсам момент инерции двигателя, кг·м² (в замкнутом состоянии).</summary>
        public float ReflectedInertia;
        /// <summary>Сработала отсечка ограничителя оборотов.</summary>
        public bool LimiterActive;
        /// <summary>Сцепление проскальзывает (0 — замкнуто, 1 — полностью выжато).</summary>
        public float ClutchSlip;
        public bool Shifting { get { return _shiftTimer > 0f; } }
        public bool Starting { get { return _startTimer > 0f; } }

        /// <summary>Момент инерции маховика и вращающихся деталей двигателя, кг·м².</summary>
        public float EngineInertia = 0.30f;

        float _shiftTimer;
        float _startTimer;
        float _holdTimer;
        bool _limiterCut;
        const float StartDuration = 0.85f;

        public UazDrivetrain(UazTuning tuning)
        {
            _t = tuning;
        }

        public int GearCount { get { return _t.gearRatios.Length; } }

        /// <summary>Полное передаточное число от двигателя до колёс (со знаком).</summary>
        public float TotalRatio(int gear)
        {
            if (gear == 0) return 0f;
            float gr = gear > 0 ? _t.gearRatios[Mathf.Clamp(gear, 1, _t.gearRatios.Length) - 1] : -_t.reverseRatio;
            return gr * _t.finalDrive * (LowRange ? _t.lowRange : 1f);
        }

        public void StartEngine()
        {
            if (EngineRunning) return;
            EngineRunning = true;
            _startTimer = StartDuration;
            Rpm = 0f;
            if (Gear == 0) Gear = 1;
        }

        public void StopEngine()
        {
            EngineRunning = false;
            _startTimer = 0f;
            WheelTorque = 0f;
            EngineTorque = 0f;
            ReflectedInertia = 0f;
            Gear = 0;
        }

        /// <summary>Момент по кривой, Н·м (линейная интерполяция по точкам).</summary>
        public float CurveTorque(float rpm)
        {
            float[] x = _t.torqueRpm;
            float[] y = _t.torqueNm;
            if (rpm <= x[0]) return y[0];
            for (int i = 1; i < x.Length; i++)
            {
                if (rpm <= x[i])
                {
                    float k = (rpm - x[i - 1]) / Mathf.Max(1f, x[i] - x[i - 1]);
                    return Mathf.Lerp(y[i - 1], y[i], k);
                }
            }
            return y[y.Length - 1];
        }

        /// <summary>
        /// Один шаг. throttle 0…1; drivenOmega — средняя угловая скорость ведущих колёс (вперёд +), рад/с;
        /// forwardSpeed — скорость вдоль машины, м/с; direction +1 — вперёд, -1 — назад (что хочет водитель).
        /// Возвращает суммарный момент на ведущих колёсах, Н·м.
        /// </summary>
        public float Step(float dt, float throttle, float drivenOmega, float forwardSpeed, int direction)
        {
            throttle = Mathf.Clamp01(throttle);
            if (!EngineRunning)
            {
                Rpm = Mathf.MoveTowards(Rpm, 0f, 4000f * dt);
                WheelTorque = 0f; EngineTorque = 0f; ReflectedInertia = 0f; ClutchSlip = 1f;
                return 0f;
            }

            if (_startTimer > 0f)
            {
                // стартёр: обороты плавно доходят до холостых, момента на колёсах нет
                _startTimer -= dt;
                float k = 1f - Mathf.Clamp01(_startTimer / StartDuration);
                Rpm = Mathf.Lerp(150f, _t.idleRpm, k * k);
                WheelTorque = 0f; EngineTorque = 0f; ReflectedInertia = 0f; ClutchSlip = 1f;
                return 0f;
            }

            if (_shiftTimer > 0f) _shiftTimer -= dt;
            if (_holdTimer > 0f) _holdTimer -= dt;

            SelectGear(throttle, drivenOmega, forwardSpeed, direction);

            float ratio = TotalRatio(Gear);
            float omegaIn = drivenOmega * ratio;                       // куда «тянут» колёса вал двигателя
            float rpmWheel = Mathf.Max(0f, omegaIn) * (60f / (2f * Mathf.PI));
            float rpmFloor = _t.idleRpm + throttle * (_t.launchRpm - _t.idleRpm);

            bool open = Gear == 0 || _shiftTimer > 0f;
            bool locked = !open && rpmWheel >= rpmFloor;

            float rpmTarget;
            if (open) rpmTarget = Mathf.Max(_t.idleRpm, rpmWheel);
            else if (locked) rpmTarget = rpmWheel;
            else rpmTarget = rpmFloor;

            if (locked) Rpm = rpmTarget;
            else Rpm = Mathf.MoveTowards(Rpm, rpmTarget, (rpmTarget > Rpm ? 14000f : 9000f) * dt);
            Rpm = Mathf.Clamp(Rpm, 0f, _t.limiterRpm * 1.06f);

            // ограничитель: отсечка топлива с гистерезисом
            if (Rpm >= _t.limiterRpm) _limiterCut = true;
            else if (Rpm < _t.limiterRpm - 180f) _limiterCut = false;
            LimiterActive = _limiterCut;

            float drive = _limiterCut ? 0f : throttle * CurveTorque(Rpm) * _t.torqueScale;
            float drag = (1f - throttle) * (_t.engineFriction + _t.engineFrictionPerKrpm * Rpm / 1000f);
            EngineTorque = drive - (locked ? drag : 0f);

            float transmitted;
            if (open || Gear == 0) transmitted = 0f;
            else if (locked) transmitted = Mathf.Clamp(drive - drag, -_t.clutchCapacity, _t.clutchCapacity);
            else transmitted = Mathf.Clamp(drive, 0f, _t.clutchCapacity);

            ClutchSlip = open ? 1f : (locked ? 0f : Mathf.Clamp01(1f - rpmWheel / Mathf.Max(1f, rpmFloor)));
            ReflectedInertia = locked ? EngineInertia * ratio * ratio : 0f;
            WheelTorque = transmitted * ratio * _t.driveEfficiency;
            return WheelTorque;
        }

        void SelectGear(float throttle, float drivenOmega, float forwardSpeed, int direction)
        {
            // направление: R включается только почти на стоянке
            if (direction < 0 && Gear >= 0 && forwardSpeed < _t.reverseSpeed)
            {
                Gear = -1; _shiftTimer = 0.25f; _holdTimer = 0.6f; return;
            }
            if (direction > 0 && Gear <= 0 && forwardSpeed > -_t.reverseSpeed)
            {
                Gear = 1; _shiftTimer = 0.25f; _holdTimer = 0.6f; return;
            }
            if (Gear <= 0 || _shiftTimer > 0f || _holdTimer > 0f) return;

            float rpmNow = Mathf.Max(0f, drivenOmega * TotalRatio(Gear)) * (60f / (2f * Mathf.PI));
            float up = Mathf.Lerp(_t.upshiftRpmLow, _t.upshiftRpmHigh, throttle);
            float down = Mathf.Lerp(_t.downshiftRpmLow, _t.downshiftRpmHigh, throttle);

            if (Gear < _t.gearRatios.Length && rpmNow > up)
            {
                Gear++; _shiftTimer = _t.shiftTime; _holdTimer = 0.9f;
                return;
            }
            if (Gear > 1)
            {
                // после понижения обороты вырастут в отношении передаточных чисел
                float rpmAfter = rpmNow * TotalRatio(Gear - 1) / TotalRatio(Gear);
                bool kickdown = throttle > 0.85f && rpmNow < _t.downshiftRpmHigh + 200f && rpmAfter < _t.limiterRpm - 400f;
                if ((rpmNow < down || kickdown) && rpmAfter < _t.limiterRpm - 300f)
                {
                    Gear--; _shiftTimer = _t.shiftTime * 0.8f; _holdTimer = 0.7f;
                }
            }
        }

        /// <summary>Подпись передачи для приборной панели: R, N, 1…N.</summary>
        public string GearLabel()
        {
            if (!EngineRunning || Gear == 0) return "N";
            return Gear < 0 ? "R" : Gear.ToString();
        }
    }
}
