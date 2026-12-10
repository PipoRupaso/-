using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Все числа, на которых держится машина: масса, подвеска, шины, двигатель, коробка, тормоза, руль.
    /// Значения по умолчанию — УАЗ-452 «буханка» (1,85 т с водителем, ЗМЗ-4021 2,45 л, 4-ступенчатая коробка,
    /// постоянный привод на все колёса). Менять можно прямо в Инспекторе компонента UazVehicle (поле Tuning) —
    /// в Play-режиме числа подхватываются на лету (UazVehicle.ApplyTuning). Исключение — радиус колеса: он и размеры
    /// модели читаются при запуске.
    ///
    /// Единицы: метры, килограммы, ньютоны, секунды, градусы (для углов руля), обороты в минуту.
    /// Система координат машины: +Z — нос, +Y — вверх, +X — вправо (как в Unity).
    /// </summary>
    [System.Serializable]
    public class UazTuning
    {
        // ------------------------------------------------------------------ масса
        [Header("Масса и геометрия")]
        [Tooltip("Полная масса с водителем, кг (УАЗ-452: снаряжённая 1675 + водитель и груз)")]
        public float mass = 1850f;
        [Tooltip("Центр масс в системе машины. Y — над землёй при статической посадке; чем ниже, тем меньше крены")]
        public Vector3 centerOfMass = new Vector3(0f, 0.66f, -0.05f);
        [Tooltip("Моменты инерции: X — тангаж, Y — рыскание (поворот), Z — крен, кг·м²")]
        public Vector3 inertia = new Vector3(2700f, 3000f, 820f);
        [Tooltip("Радиус колеса с шиной, м (в модели 0,46)")]
        public float wheelRadius = 0.46f;
        [Tooltip("Момент инерции колеса со ступицей и тормозом, кг·м²")]
        public float wheelInertia = 2.4f;

        // ------------------------------------------------------------------ подвеска
        [Header("Подвеска (4 независимых стойки: пружина + амортизатор + отбойник)")]
        [Tooltip("Полный ход колеса от «вывешенного» до «пробоя», м")]
        public float travel = 0.30f;
        [Tooltip("Статический прогиб спереди (сколько хода ниже положения покоя), м. Определяет частоту: f = √(g/x)/2π")]
        public float droopFront = 0.165f;
        [Tooltip("Статический прогиб сзади, м (меньше — задняя подвеска жёстче, как у УАЗ на рессорах)")]
        public float droopRear = 0.145f;
        [Tooltip("Множитель жёсткости пружин. 1 — машина садится ровно на модельный клиренс; больше — жёстче и выше")]
        public float springScale = 1f;
        [Tooltip("Демпфирование на сжатии, доля критического (0,25…0,4 — мягко, как у вездехода)")]
        public float dampingBump = 0.30f;
        [Tooltip("Демпфирование на отбое, доля критического (обычно в 1,5–2 раза выше, чем на сжатии)")]
        public float dampingRebound = 0.55f;
        [Tooltip("Длина резинового отбойника в конце хода сжатия, м")]
        public float bumpStopLength = 0.035f;
        [Tooltip("Жёсткость отбойника, Н/м")]
        public float bumpStopStiffness = 240000f;
        [Tooltip("Стабилизатор поперечной устойчивости спереди, Н/м разности ходов колёс оси")]
        public float antiRollFront = 6500f;
        [Tooltip("Стабилизатор сзади, Н/м")]
        public float antiRollRear = 4000f;
        [Tooltip("Запас длины луча подвески ниже хода, м (подхватывает землю при спуске)")]
        public float rayExtra = 0.04f;
        [Tooltip("Радиус «пятна» при поиске земли, м: сфера вместо луча огибает ступеньки и бордюры плавнее, как настоящая шина. 0 — обычный луч")]
        public float groundCastRadius = 0.40f;

        // ------------------------------------------------------------------ шины
        [Header("Шины и сцепление")]
        [Tooltip("Коэффициент сцепления на эталонной поверхности (асфальт/бетон), μ")]
        public float tireGrip = 1.05f;
        [Tooltip("Скольжение вдоль, при котором сила максимальна (доля, 0,10–0,15)")]
        public float peakSlipRatio = 0.12f;
        [Tooltip("Тангенс угла увода, при котором боковая сила максимальна (0,17 ≈ 9,6°)")]
        public float peakSlipTan = 0.17f;
        [Tooltip("Доля силы при полном срыве в юз (трение скольжения / пик), 0,7–0,9")]
        public float slideRatio = 0.80f;
        [Tooltip("Падение сцепления с нагрузкой: больше — сильнее недостаточная поворачиваемость")]
        public float loadSensitivity = 0.14f;
        [Tooltip("Высота приложения боковых и продольных сил над пятном контакта, м (ниже — больше крены и переносы)")]
        public float forceLift = 0.20f;
        [Tooltip("Устойчивость на малых скоростях: доля массы, которую шина может «погасить» за шаг (0,3–0,7)")]
        public float stickGain = 0.5f;
        [Tooltip("Минимальная скорость в знаменателе скольжения, м/с")]
        public float slipSpeedFloor = 1.0f;

        // ------------------------------------------------------------------ двигатель
        [Header("Двигатель ЗМЗ-4021 (2,45 л, 75 л.с.)")]
        [Tooltip("Обороты холостого хода")]
        public float idleRpm = 800f;
        [Tooltip("Обороты, на которых срабатывает ограничитель")]
        public float limiterRpm = 4600f;
        [Tooltip("Обороты проскальзывания сцепления при полном газе с места")]
        public float launchRpm = 2300f;
        [Tooltip("Множитель крутящего момента (1 — паспорт 75 л.с.; 1,2 — «заряженный» мотор, например ЗМЗ-409)")]
        public float torqueScale = 1.06f;
        [Tooltip("Точки кривой момента: обороты")]
        public float[] torqueRpm = { 0f, 800f, 1200f, 1600f, 2000f, 2400f, 2800f, 3200f, 3600f, 4000f, 4400f, 4700f, 5200f };
        [Tooltip("Точки кривой момента: Н·м (макс. 171 при 2200–2600 об/мин, 55 кВт при 4000)")]
        public float[] torqueNm = { 0f, 110f, 140f, 158f, 168f, 171f, 168f, 160f, 148f, 131f, 100f, 60f, 0f };
        [Tooltip("Постоянная часть момента сопротивления двигателя (торможение двигателем при отпущенном газе), Н·м")]
        public float engineFriction = 20f;
        [Tooltip("Рост сопротивления двигателя с оборотами, Н·м на 1000 об/мин")]
        public float engineFrictionPerKrpm = 17f;
        [Tooltip("Запас момента сцепления, Н·м (больше — рывки при включении)")]
        public float clutchCapacity = 420f;
        [Tooltip("КПД трансмиссии")]
        public float driveEfficiency = 0.90f;

        // ------------------------------------------------------------------ трансмиссия
        [Header("Коробка, раздатка, мосты")]
        [Tooltip("Передаточные числа 1…N (УАЗ-452: 4,124 / 2,641 / 1,580 / 1,000)")]
        public float[] gearRatios = { 4.124f, 2.641f, 1.580f, 1.000f };
        [Tooltip("Задний ход")]
        public float reverseRatio = 5.22f;
        [Tooltip("Главная пара. У настоящего УАЗ 5,125 при шине R≈0,375 м; здесь умножено на 0,46/0,375 из-за крупных колёс")]
        public float finalDrive = 6.29f;
        [Tooltip("Понижающая передача раздатки (клавиша X)")]
        public float lowRange = 1.94f;
        [Tooltip("Доля момента на передний мост (0 — задний привод, 0,5 — полный постоянный)")]
        public float frontTorqueShare = 0.5f;
        [Tooltip("Перераспределение момента по нагрузке на колесо: 0 — поровну (простой дифференциал), 1 — пропорционально нагрузке (самоблок)")]
        public float torqueLoadBias = 0.5f;
        [Tooltip("Время переключения передачи, с (момент прерывается)")]
        public float shiftTime = 0.32f;
        [Tooltip("Обороты повышения передачи при отпущенном газе")]
        public float upshiftRpmLow = 2700f;
        [Tooltip("Обороты повышения передачи при полном газе")]
        public float upshiftRpmHigh = 4000f;
        [Tooltip("Обороты понижения при отпущенном газе")]
        public float downshiftRpmLow = 1250f;
        [Tooltip("Обороты понижения при полном газе")]
        public float downshiftRpmHigh = 2100f;

        // ------------------------------------------------------------------ тормоза
        [Header("Тормоза")]
        [Tooltip("Суммарный тормозной момент на колёсах, Н·м (≈0,5 g только тормозами; с торможением двигателем и сопротивлением ≈0,7 g)")]
        public float brakeTorque = 4300f;
        [Tooltip("Доля тормозного момента на передних колёсах")]
        public float brakeFrontBias = 0.62f;
        [Tooltip("Момент ручника на каждое заднее колесо, Н·м")]
        public float handbrakeTorque = 3600f;
        [Tooltip("Антиблокировка (АБС) тормозов")]
        public bool abs = true;
        [Tooltip("Скольжение колеса при торможении, при котором АБС отпускает, доля")]
        public float absSlip = 0.17f;
        [Tooltip("Постоянное торможение остановившейся машины без газа (чтобы не катилась на склоне)")]
        public bool autoHold = true;

        // ------------------------------------------------------------------ руль
        [Header("Рулевое управление")]
        [Tooltip("Максимальный угол «среднего» колеса при остановке, градусы (внутреннее колесо до ≈40°)")]
        public float maxSteerAngle = 33f;
        [Tooltip("Угол руля не меньше этого на любой скорости, градусы")]
        public float minSteerAngle = 1.6f;
        [Tooltip("Боковое ускорение, под которое ограничивается руль на скорости, м/с². Меньше — руль «тугой» на скорости")]
        public float steerLateralLimit = 11.5f;
        [Tooltip("Скорость нарастания руля с клавиатуры, 1/с (на малой скорости)")]
        public float steerRate = 3.6f;
        [Tooltip("Скорость нарастания руля на 30 м/с, 1/с")]
        public float steerRateFast = 1.6f;
        [Tooltip("Возврат руля в центр, во сколько раз быстрее нарастания")]
        public float steerReturn = 1.5f;
        [Tooltip("Рулевая трапеция Аккермана: 0 — колёса параллельны, 1 — по геометрии")]
        public float ackermann = 1f;
        [Tooltip("Помощь рулём при заносе (контрруление), 0…1. 0 — выключено")]
        public float steerAssist = 0.55f;

        // ------------------------------------------------------------------ управление педалями
        [Header("Педали и клавиатура")]
        [Tooltip("Нарастание газа с клавиши, 1/с")]
        public float throttleRise = 3.2f;
        [Tooltip("Сброс газа, 1/с")]
        public float throttleFall = 6.0f;
        [Tooltip("Нарастание тормоза, 1/с")]
        public float brakeRise = 5.0f;
        [Tooltip("Скорость, ниже которой «назад» включает задний ход, м/с")]
        public float reverseSpeed = 1.2f;

        // ------------------------------------------------------------------ аэродинамика и кузов
        [Header("Сопротивление воздуха и стабилизация")]
        [Tooltip("Cx (у «буханки» ≈ 0,6). 0,52 — «чуть быстрее» без потери характера")]
        public float dragCoefficient = 0.60f;
        [Tooltip("Площадь лобового сечения, м²")]
        public float frontalArea = 3.5f;
        [Tooltip("Плотность воздуха, кг/м³")]
        public float airDensity = 1.2f;
        [Tooltip("Демпфирование вращения в воздухе (прыжок), 1/с")]
        public float airAngularDamping = 0.9f;
        [Tooltip("Стояночное удержание: жёсткость «якоря», 1/с²")]
        public float parkStiffness = 36f;
        [Tooltip("Скорость, ниже которой включается стояночное удержание, м/с")]
        public float parkSpeed = 0.35f;
        [Tooltip("Предельный уклон для стояночного удержания, градусы (дальше машина поедет)")]
        public float parkMaxSlope = 28f;

        /// <summary>Привести значения к допустимым (вызывается при старте и OnValidate).</summary>
        public void Sanitize()
        {
            mass = Mathf.Clamp(mass, 200f, 20000f);
            wheelRadius = Mathf.Clamp(wheelRadius, 0.15f, 1.2f);
            wheelInertia = Mathf.Clamp(wheelInertia, 0.2f, 60f);
            travel = Mathf.Clamp(travel, 0.08f, 0.9f);
            groundCastRadius = Mathf.Clamp(groundCastRadius, 0f, 0.45f);
            droopFront = Mathf.Clamp(droopFront, 0.02f, travel - 0.02f);
            droopRear = Mathf.Clamp(droopRear, 0.02f, travel - 0.02f);
            springScale = Mathf.Clamp(springScale, 0.2f, 5f);
            dampingBump = Mathf.Clamp(dampingBump, 0.02f, 1.5f);
            dampingRebound = Mathf.Clamp(dampingRebound, 0.02f, 2.0f);
            bumpStopLength = Mathf.Clamp(bumpStopLength, 0.005f, travel * 0.5f);
            peakSlipRatio = Mathf.Clamp(peakSlipRatio, 0.03f, 0.5f);
            peakSlipTan = Mathf.Clamp(peakSlipTan, 0.04f, 0.8f);
            slideRatio = Mathf.Clamp(slideRatio, 0.3f, 1f);
            stickGain = Mathf.Clamp(stickGain, 0.05f, 0.95f);
            slipSpeedFloor = Mathf.Clamp(slipSpeedFloor, 0.2f, 5f);
            idleRpm = Mathf.Clamp(idleRpm, 400f, 2000f);
            limiterRpm = Mathf.Clamp(limiterRpm, idleRpm + 500f, 12000f);
            launchRpm = Mathf.Clamp(launchRpm, idleRpm, limiterRpm);
            driveEfficiency = Mathf.Clamp(driveEfficiency, 0.3f, 1f);
            frontTorqueShare = Mathf.Clamp01(frontTorqueShare);
            torqueLoadBias = Mathf.Clamp01(torqueLoadBias);
            brakeFrontBias = Mathf.Clamp(brakeFrontBias, 0.2f, 0.9f);
            steerAssist = Mathf.Clamp01(steerAssist);
            ackermann = Mathf.Clamp01(ackermann);
            if (torqueRpm == null || torqueNm == null || torqueRpm.Length < 2 || torqueRpm.Length != torqueNm.Length)
            {
                var d = new UazTuning();
                torqueRpm = d.torqueRpm;
                torqueNm = d.torqueNm;
            }
            if (gearRatios == null || gearRatios.Length < 1) gearRatios = new UazTuning().gearRatios;
            for (int i = 0; i < gearRatios.Length; i++) gearRatios[i] = Mathf.Max(0.3f, gearRatios[i]);
        }
    }
}
