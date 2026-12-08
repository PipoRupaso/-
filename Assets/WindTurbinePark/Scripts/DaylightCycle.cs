using System;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Время суток по РЕАЛЬНЫМ часам компьютера.
    ///
    /// Что делает каждый кадр:
    ///   • берёт локальное время (DateTime.Now) или время, которое вы задали
    ///     ползунком вручную (manualHour);
    ///   • ставит солнце на небе по этому часу: встаёт на востоке, садится
    ///     на западе, ночью светит луна;
    ///   • плавно меняет цвет и интенсивность света, туман, цвета неба и
    ///     облаков (через ParkSky);
    ///   • включает «ночной» режим — свет становится холодным и тусклым.
    ///
    /// Редактирование в реальном времени: в инспекторе компонента
    /// «Daylight» сдвиньте ползунок «Ручной час» или нажмите «Взять реальное
    /// время». Если ползунок сдвинут — часы управляются им, а не системой.
    /// </summary>
    [DisallowMultipleComponent]
    public class DaylightCycle : MonoBehaviour
    {
        [Header("Режим")]
        [Tooltip("ВСЕГДА ЗАКАТ. Выключено — время идёт по реальным часам " +
                 "(тогда ночью будет ночь)")]
        public bool alwaysSunset = true;
        [Tooltip("Час «вечного заката»: 18.6 ≈ солнце низко над горизонтом")]
        [Range(15f, 21f)] public float sunsetHour = 18.6f;

        [Header("Источник времени")]
        [Tooltip("Следовать реальным часам компьютера (работает, только если " +
                 "«Всегда закат» выключено)")]
        public bool followSystemClock = true;
        [Tooltip("Ручной час 0..24 — включается, когда снят флажок выше")]
        [Range(0f, 24f)] public float manualHour = 14f;
        [Tooltip("Скорость течения времени в режиме ручного часа (1 = как в жизни)")]
        public float manualTimeScale = 1f;
        [Tooltip("Медленное смещение часов, минуты (для съёмки/настройки)")]
        public float clockOffsetMinutes = 0f;

        [Header("Солнце")]
        public Light sun;
        [Tooltip("Максимальная яркость днём")]
        public float sunIntensity = 1.25f;
        [Tooltip("Цвет солнца в полдень")]
        public Color sunColorNoon = new Color(1f, 0.97f, 0.90f);
        [Tooltip("Цвет на закате/рассвете")]
        public Color sunColorLow = new Color(1f, 0.55f, 0.28f);
        [Tooltip("Наклон оси солнца: 0 — светит вертикально, 90 — ходит у горизонта")]
        [Range(0f, 90f)] public float sunTilt = 22f;
        [Tooltip("Высота закатного солнца над горизонтом, градусы (8–15 — «золотой час»)")]
        [Range(2f, 30f)] public float sunsetElevation = 9f;

        [Header("Окружение")]
        public bool driveFog = true;
        public bool driveSky = true;

        ParkSky _sky;
        GroundMist _mist;
        Camera _cam;
        Color _camBgDay = new Color(0.66f, 0.71f, 0.72f);
        bool _camBgSaved;
        CameraClearFlags _camClear = CameraClearFlags.Skybox;
        bool _camClearSaved;
        float _hour;
        // -1: автоматическое утро, 0: выключено, 1: включено клавишей 5.
        int _fogOverride = -1;

        /// <summary>Текущий час 0..24 (для HUD и отладки).</summary>
        public float Hour => _hour;

        public string ClockText => string.Format("{0:00}:{1:00}",
            Mathf.FloorToInt(_hour), Mathf.FloorToInt((_hour - Mathf.Floor(_hour)) * 60f));

        void Start()
        {
            // Солнце машин не покидает полдень: если в сцене несколько
            // направленных источников, берём тот, что НЕ принадлежит ВЭУ
            if (sun == null) sun = FindParkSun();
            if (alwaysSunset) _hour = sunsetHour;
            else if (!followSystemClock) _hour = manualHour;
            ParkFind.ConfigureMetalGlints(ParkFind.All<Renderer>());
            _sky = driveSky ? ParkSky.Ensure() : null;
            if (Application.isPlaying && driveFog)
            {
                _mist = GetComponent<GroundMist>();
                if (_mist == null) _mist = gameObject.AddComponent<GroundMist>();
            }
            if (driveSky && _sky != null) _sky.coverage = 0.45f;
            Apply(force: true);
        }

        /// <summary>Вернуть камере прежний режим очистки, если компонент выключили.</summary>
        void OnDisable()
        {
            if (_cam == null || !_camClearSaved) return;
            _cam.clearFlags = _camClear;
            _camClearSaved = false;
        }

        // ОПТИМИЗАЦИЯ: Apply трогает RenderSettings, солнце и небо — это не
        // бесплатно (перестройка ambient-проб, обновление материалов неба).
        // Значения и так плавно догоняют целевые через Lerp, поэтому 20 раз
        // в секунду картинка выглядит так же, а работы втрое меньше.
        const float ApplyInterval = 1f / 20f;
        float _nextApply;
        float _lastApplyTime = -1f;
        float _applyStep = 1f;   // сколько времени прошло с прошлого Apply в секундах

        void Update()
        {
            // Реакция на клавиши не ждёт прореживания: иначе переключение
            // тумана или время суток откликались бы с задержкой до 1/20 с.
            bool input = false;
            if (ParkInput.Down(KeyCode.Alpha1)) { SetTimePreset(7.5f); input = true; }
            else if (ParkInput.Down(KeyCode.Alpha2)) { SetTimePreset(12f); input = true; }
            else if (ParkInput.Down(KeyCode.Alpha3)) { SetTimePreset(18.6f); input = true; }
            else if (ParkInput.Down(KeyCode.Alpha4)) { SetTimePreset(0f); input = true; }
            // Клавиша 5 — густота тумана тремя ступенями:
            //   по времени суток (−1) → ГУСТОЙ (1) → нет тумана (0) → по времени суток.
            // Первым нажатием туман всегда ВКЛЮЧАЕТСЯ (а не выключается): так
            // игрок нажимает 5 именно чтобы посмотреть густой утренний туман.
            if (ParkInput.Down(KeyCode.Alpha5))
            {
                _fogOverride = _fogOverride == -1 ? 1 : _fogOverride == 1 ? 0 : -1;
                input = true;
            }
            // «Вечный закат»: солнце стоит низко над горизонтом, картинка
            // тёплая и контрастная. Никакой ночи — так просили.
            if (alwaysSunset && Mathf.Abs(_hour - sunsetHour) > 0.01f)
            {
                _hour = sunsetHour;
                input = true;
            }
            float now = Time.time;
            if (!input && now < _nextApply) return;
            _applyStep = _lastApplyTime < 0f
                ? Mathf.Max(1e-4f, Time.deltaTime)
                : Mathf.Clamp(now - _lastApplyTime, 0.001f, 0.5f);
            _lastApplyTime = now;
            _nextApply = now + ApplyInterval;
            Apply(force: false);
        }

        /// <summary>Зафиксировать выбранное время, независимо от системных часов.</summary>
        public void SetTimePreset(float hour)
        {
            alwaysSunset = false;
            followSystemClock = false;
            manualTimeScale = 0f;
            manualHour = Mathf.Repeat(hour, 24f);
            _hour = manualHour;
            Apply(force: true);
        }

        /// <summary>Кнопка в инспекторе: взять реальное время прямо сейчас.</summary>
        [ContextMenu("Взять реальное время (Take system time)")]
        public void TakeSystemTime()
        {
            var now = DateTime.Now.AddMinutes(clockOffsetMinutes);
            manualHour = now.Hour + now.Minute / 60f;
            _hour = manualHour;
            followSystemClock = true;
            Apply(force: true);
        }

        /// <summary>
        /// Коэффициент догоняющей интерполяции за один вызов Apply.
        ///
        /// Раньше везде стояло жёсткое 0.08 «на вызов», а Apply вызывается
        /// 20 раз в секунду — значит переход занимал около секунды И шёл
        /// ступеньками по 20 Гц: глаз видел именно рывки света. Теперь шаг
        /// считается от времени между вызовами (постоянная времени 0.45 с),
        /// поэтому картинка меняется линейно во времени и одинаково плавно
        /// при любом FPS. Само прореживание оставлено: RenderSettings дёшево
        /// не обновлять каждый кадр.
        /// </summary>
        float Smooth => 1f - Mathf.Exp(-Mathf.Max(1e-4f, _applyStep) / 0.45f);

        public void Apply(bool force)
        {
            float h;
            if (alwaysSunset) h = sunsetHour;
            else if (followSystemClock)
            {
                var now = DateTime.Now.AddMinutes(clockOffsetMinutes);
                h = now.Hour + now.Minute / 60f + now.Second / 3600f;
            }
            else
            {
                // шаг берём из реального времени между вызовами Apply (а не
                // Time.deltaTime), иначе ручной ход часов замедлился бы вместе
                // с прореживанием Update
                _hour += _applyStep * manualTimeScale * (24f / 86400f); // 1:1 с жизнью
                h = Mathf.Repeat(_hour, 24f);
                manualHour = h;
            }
            _hour = h;

            // ---- положение солнца -------------------------------------------
            // 6:00 — восход (восток), 12:00 — зенит, 18:00 — закат (запад)
            float dayAngle = (h - 6f) / 12f * 180f;          // 0..180 за день
            float elevRad = Mathf.Sin(dayAngle * Mathf.Deg2Rad) * 90f;
            // ночью солнце «уходит» под горизонт: отрицательная высота
            float elev = h >= 6f && h <= 19.5f
                ? Mathf.Max(3.5f, elevRad * (1f - sunTilt / 180f))
                : -Mathf.Abs(Mathf.Sin((h - 18f) / 12f * Mathf.PI * 2f)) * 40f;
            // «вечный закат»: солнце низко над горизонтом — длинные тени и
            // тёплый свет, но НЕ ночь (раньше в 19:00 уже темнело)
            if (alwaysSunset) elev = Mathf.Clamp(sunsetElevation, 2f, 30f);

            float yaw = Mathf.Lerp(-90f, 90f, Mathf.Clamp01((h - 6f) / 12f));
            if (h < 6f || h > 18f) yaw = Mathf.Lerp(90f, 270f, Mathf.Clamp01(
                ((h < 6f ? h + 6f : h - 18f) / 12f)));

            if (sun == null) sun = FindParkSun();
            if (sun != null)
            {
                sun.transform.rotation = Quaternion.Euler(elev, yaw + 90f, 0f);
                // 0..1 «дневность»: плавно 0 ночью и 1 в полдень
                float daylight = Mathf.Clamp01(Mathf.Sin(
                    Mathf.Clamp01(Mathf.InverseLerp(5f, 19f, h)) * Mathf.PI));
                float t = Mathf.Clamp01(daylight);
                Color c = Color.Lerp(sunColorLow, sunColorNoon, t);
                // ночь: холодная луна
                if (h < 5.5f || h > 19.5f)
                    c = Color.Lerp(new Color(0.55f, 0.65f, 0.95f), c,
                        Mathf.Clamp01(Mathf.Min(Mathf.Abs(h - 5.5f), Mathf.Abs(h - 19.5f)) / 2.5f));
                if (alwaysSunset)
                {
                    c = Color.Lerp(sunColorLow, new Color(1f, 0.82f, 0.62f), 0.35f);
                }
                sun.color = force ? c : Color.Lerp(sun.color, c, Smooth);
                // НОЧЬ ЧЁРНАЯ: раньше минимум был 0.06 от дневной яркости —
                // на 1.25 это 0.075, и с мягким ambient поле оставалось
                // серым. Теперь ночью света почти нет: только тусклая луна.
                float target = alwaysSunset
                    ? Mathf.Max(sunIntensity * 0.95f, 1.15f)     // ярко, но по-тёплому
                    : Mathf.Lerp(0.008f, sunIntensity, Mathf.Pow(t, 0.6f));
                sun.intensity = force ? target : Mathf.Lerp(sun.intensity, target, Smooth);

                // тени тоже делаем мягкими и длинными, как на закате
                sun.shadows = LightShadows.Soft;
            }

            // ---- туман и фон ------------------------------------------------
            float dn = alwaysSunset ? 0.75f
                : Mathf.Clamp01(Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(5f, 19.5f, h)) * Mathf.PI) * 1.3f);
            Color fogDay = new Color(0.66f, 0.71f, 0.72f);
            // ночной туман почти чёрный: именно он «подсвечивал» дали и делал
            // ночь серой вместо чёрной
            Color fogNight = new Color(0.004f, 0.005f, 0.008f);
            Color fogDusk = new Color(0.86f, 0.58f, 0.42f);
            Color fogCol = Color.Lerp(fogNight, fogDay, dn);
            float dusk = alwaysSunset ? 0.85f
                : Mathf.Clamp01(1f - Mathf.Min(Mathf.Abs(h - 6.5f), Mathf.Abs(h - 18.5f)) / 2.5f);
            fogCol = Color.Lerp(fogCol, fogDusk, dusk * 0.55f);

            if (driveFog)
            {
                RenderSettings.fog = true;
                RenderSettings.fogMode = FogMode.Linear;
                RenderSettings.fogColor = force ? fogCol
                    : Color.Lerp(RenderSettings.fogColor, fogCol, Smooth);
                // на большой карте дальность тумана тоже большая
                // _fogOverride: -1 — по времени суток, 0 — нет тумана, 1 — густой
                float morningFog;
                if (_fogOverride == 1) morningFog = 1f;
                else if (_fogOverride == 0) morningFog = 0f;
                else morningFog = alwaysSunset ? 0f : Mathf.Clamp01(1f - Mathf.Abs(h - 7.5f) / 2f);
                if (_mist != null) _mist.strength = morningFog;
                RenderSettings.fogStartDistance = Mathf.Lerp(Mathf.Lerp(600f, 1800f, dn), 35f, morningFog);
                RenderSettings.fogEndDistance = Mathf.Lerp(Mathf.Lerp(2600f, 7000f, dn), 250f, morningFog);
            }

            // Фон камеры (clear) тоже чернеет: за куполом неба иначе видна
            // серая заливка по краям кадра.
            //
            // ПОЧЕМУ ЯВНО SolidColor, А НЕ «Skybox»: если купол неба по любой
            // причине не попал в кадр (купол за дальней плоскостью камеры —
            // это и было «ночью небо всё ещё светлое»), с clearFlags=Skybox
            // рисуется СТАНДАРТНЫЙ скайбокс Unity: голубой градиент, который
            // ночью светится как днём. Теперь камера заливает кадр своим
            // цветом, а купол рисуется поверх — «прям чёрная» ночь не зависит
            // от того, дошёл ли купол до экрана.
            if (_cam == null) _cam = Camera.main;
            if (_cam != null)
            {
                if (!_camBgSaved) { _camBgDay = _cam.backgroundColor; _camBgSaved = true; }
                if (!_camClearSaved) { _camClear = _cam.clearFlags; _camClearSaved = true; }
                _cam.clearFlags = CameraClearFlags.SolidColor;
                // днём — цвет у горизонта (запас, если купол не отрисовался),
                // ночью — ровно чёрный
                Color bg = Color.Lerp(Color.black,
                    _sky != null ? _sky.horizon : _camBgDay, dn);
                _cam.backgroundColor = bg;
            }
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            // Ночь: ambient почти нулевой. Раньше «небо» ambient было
            // 0.06/0.09/0.16 — на тёмных материалах это давало серую дымку,
            // и чёрная ночь не получалась.
            Color ambSky = Color.Lerp(new Color(0.006f, 0.008f, 0.014f),
                                      new Color(0.52f, 0.58f, 0.66f), dn);
            RenderSettings.ambientSkyColor = ambSky;
            // НЕЙТРАЛЬНЫЙ подсвет: раньше «экватор» был зеленее красного
            // (0.44, 0.46, 0.44) — металл и трава выглядели болотно-зелёными.
            RenderSettings.ambientEquatorColor = Color.Lerp(new Color(0.004f, 0.005f, 0.009f),
                                      new Color(0.46f, 0.46f, 0.45f), dn);
            RenderSettings.ambientGroundColor = Color.Lerp(new Color(0.002f, 0.002f, 0.003f),
                                      new Color(0.30f, 0.29f, 0.27f), dn);

            // ---- небо и облака ---------------------------------------------
            if (_sky != null)
            {
                _sky.night = 1f - dn;
                if (sun != null) _sky.sunDirection = -sun.transform.forward;
                // НОЧЬ: небо ровно чёрное (0, 0, 0). Раньше в зените было
                // 0.001/0.002/0.004, а у горизонта 0.004/0.006/0.012 — на
                // тёмном экране это и читалось как «серое» небо.
                Color zen = Color.Lerp(Color.black, new Color(0.20f, 0.42f, 0.78f), dn);
                Color hor = Color.Lerp(Color.black, new Color(0.68f, 0.79f, 0.90f), dn);
                hor = Color.Lerp(hor, new Color(0.95f, 0.62f, 0.42f), dusk * 0.5f);
                _sky.zenith = force ? zen : Color.Lerp(_sky.zenith, zen, Smooth);
                _sky.horizon = force ? hor : Color.Lerp(_sky.horizon, hor, Smooth);
                if (alwaysSunset)
                {
                    // закат: тёмно-синий верх, золотая полоса у горизонта,
                    // облака подсвечены снизу оранжевым.
                    //
                    // ИСПРАВЛЕНО: раньше zen и hor пересчитывались здесь, но
                    // в небо уже были отправлены дневные значения (строки
                    // выше) — «вечный закат» в небе не появлялся вообще, а
                    // зенит оставался дневным голубым. Теперь закатные цвета
                    // присваиваются ПОСЛЕ выбора режима.
                    Color zenSunset = new Color(0.13f, 0.17f, 0.38f);
                    Color horSunset = new Color(1.00f, 0.62f, 0.36f);
                    _sky.zenith = Color.Lerp(_sky.zenith, zenSunset, force ? 1f : Smooth);
                    _sky.horizon = Color.Lerp(_sky.horizon, horSunset, force ? 1f : Smooth);
                    _sky.cloudLit = new Color(1f, 0.78f, 0.58f);
                    _sky.cloudShade = new Color(0.42f, 0.36f, 0.48f);
                }
                else
                {
                    // ночью облака тоже в ноль: иначе по чёрному небу плывут
                    // серые клочья и «чёрная ночь» не получается
                    _sky.cloudLit = Color.Lerp(Color.black,
                                               new Color(0.97f, 0.97f, 0.99f), dn);
                    _sky.cloudShade = Color.Lerp(Color.black,
                                                 new Color(0.62f, 0.66f, 0.74f), dn);
                }
            }
        }

        /// <summary>
        /// Направленный источник света самой сцены (не из префаба машины).
        ///
        /// Зачем отдельно: префаб ВЭУ содержит свой направленный свет для
        /// подсветки конструкций. Если в сцену попадает он, «солнце» начинает
        /// ездить внутри машины, а небо и облака темнеют. Плюс при нескольких
        /// directional-источниках Unity ругается и рисует как повезёт.
        /// </summary>
        public static Light FindParkSun()
        {
            Light fallback = null;
            foreach (var l in ParkFind.All<Light>())
            {
                if (l == null || l.type != LightType.Directional) continue;
                bool inTurbine = l.transform.root != l.transform &&
                                 l.transform.root.name.ToUpperInvariant().Contains("WTG");
                if (inTurbine) continue;
                if (l.name.ToLowerInvariant().Contains("sun")) return l;
                if (fallback == null) fallback = l;
            }
            return fallback;
        }

        /// <summary>Создать цикл суток в сцене (вызывает меню).</summary>
        public static DaylightCycle Ensure()
        {
            var existing = ParkFind.First<DaylightCycle>();
            if (existing != null) return existing;
            var go = new GameObject("Daylight");
            return go.AddComponent<DaylightCycle>();
        }
    }
}
