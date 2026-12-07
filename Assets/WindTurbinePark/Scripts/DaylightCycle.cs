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
        public bool alwaysSunset = false;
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
        public float sunIntensity = 0.90f;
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
            ConfigureShadows();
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

        void Update()
        {
            if (ParkInput.Down(KeyCode.Alpha1)) SetTimePreset(7.5f);
            else if (ParkInput.Down(KeyCode.Alpha2)) SetTimePreset(12f);
            else if (ParkInput.Down(KeyCode.Alpha3)) SetTimePreset(18.6f);
            else if (ParkInput.Down(KeyCode.Alpha4)) SetTimePreset(0f);
            if (ParkInput.Down(KeyCode.Alpha5)) ToggleMorningFog();
            // «Вечный закат»: солнце стоит низко над горизонтом, картинка
            // тёплая и контрастная. Никакой ночи — так просили.
            if (alwaysSunset && Mathf.Abs(_hour - sunsetHour) > 0.01f)
                _hour = sunsetHour;
            Apply(force: false);
        }

        /// <summary>Клавиша 5 включает/выключает утренний туман в любое время.</summary>
        public void ToggleMorningFog()
        {
            if (_fogOverride < 0)
            {
                float automatic = alwaysSunset ? 0f
                    : Mathf.Clamp01(1f - Mathf.Abs(_hour - 7.5f) / 2f);
                _fogOverride = automatic > 0.5f ? 0 : 1;
            }
            else _fogOverride = _fogOverride == 1 ? 0 : 1;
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
                _hour += Time.deltaTime * manualTimeScale * (24f / 86400f); // 1:1 с жизнью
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
                sun.color = force ? c : Color.Lerp(sun.color, c, 0.08f);
                float target = alwaysSunset
                    ? Mathf.Max(sunIntensity * 0.80f, 0.72f)     // мягкий закат без выжога
                    : Mathf.Lerp(0.06f, sunIntensity, t);
                sun.intensity = force ? target : Mathf.Lerp(sun.intensity, target, 0.08f);

                // тени тоже делаем мягкими и длинными, как на закате
                sun.shadows = LightShadows.Soft;
                sun.shadowNormalBias = 0.02f;
                sun.shadowBias = 0.00004f;
                sun.shadowStrength = 0.78f;
            }

            // ---- туман и фон ------------------------------------------------
            float dn = alwaysSunset ? 0.75f
                : Mathf.Clamp01(Mathf.Sin(Mathf.Clamp01(Mathf.InverseLerp(5f, 19.5f, h)) * Mathf.PI) * 1.3f);
            Color fogDay = new Color(0.66f, 0.71f, 0.72f);
            Color fogNight = new Color(0.002f, 0.003f, 0.006f);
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
                    : Color.Lerp(RenderSettings.fogColor, fogCol, 0.08f);
                // на большой карте дальность тумана тоже большая
                float morningFog = _fogOverride >= 0 ? _fogOverride :
                    (alwaysSunset ? 0f : Mathf.Clamp01(1f - Mathf.Abs(h - 7.5f) / 2f));
                if (_mist != null) _mist.strength = morningFog;
                RenderSettings.fogStartDistance = Mathf.Lerp(Mathf.Lerp(600f, 1800f, dn), 35f, morningFog);
                RenderSettings.fogEndDistance = Mathf.Lerp(Mathf.Lerp(2600f, 7000f, dn), 250f, morningFog);
            }

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            Color ambSky = Color.Lerp(new Color(0.06f, 0.09f, 0.16f),
                                      new Color(0.38f, 0.44f, 0.54f), dn);
            RenderSettings.ambientSkyColor = ambSky;
            RenderSettings.ambientEquatorColor = Color.Lerp(new Color(0.04f, 0.06f, 0.10f),
                                      new Color(0.32f, 0.34f, 0.33f), dn);
            RenderSettings.ambientGroundColor = Color.Lerp(new Color(0.02f, 0.03f, 0.05f),
                                      new Color(0.30f, 0.29f, 0.26f), dn);

            // ---- небо и облака ---------------------------------------------
            if (_sky != null)
            {
                _sky.night = 1f - dn;
                if (sun != null) _sky.sunDirection = -sun.transform.forward;
                Color zen = Color.Lerp(new Color(0.001f, 0.002f, 0.004f),
                                       new Color(0.14f, 0.31f, 0.62f), dn);
                Color hor = Color.Lerp(new Color(0.004f, 0.006f, 0.012f),
                                       new Color(0.48f, 0.61f, 0.76f), dn);
                hor = Color.Lerp(hor, new Color(0.95f, 0.62f, 0.42f), dusk * 0.5f);
                _sky.zenith = force ? zen : Color.Lerp(_sky.zenith, zen, 0.08f);
                _sky.horizon = force ? hor : Color.Lerp(_sky.horizon, hor, 0.08f);
                if (alwaysSunset)
                {
                    // закат: тёмно-синий верх, золотая полоса у горизонта,
                    // облака подсвечены снизу оранжевым
                    zen = new Color(0.16f, 0.26f, 0.52f);
                    hor = new Color(0.99f, 0.62f, 0.34f);
                    _sky.cloudLit = new Color(1f, 0.78f, 0.58f);
                    _sky.cloudShade = new Color(0.42f, 0.36f, 0.48f);
                }
                else
                {
                    _sky.cloudLit = Color.Lerp(new Color(0.008f, 0.01f, 0.018f),
                                               new Color(0.97f, 0.97f, 0.99f), dn);
                    _sky.cloudShade = Color.Lerp(new Color(0.003f, 0.004f, 0.008f),
                                                 new Color(0.62f, 0.66f, 0.74f), dn);
                }
            }
        }

        /// <summary>
        /// Настройки теней без зависимости от версии URP. Свойства публичные
        /// в Supported URP; отсутствующие в старой/кастомной версии пропускаем.
        /// </summary>
        static void ConfigureShadows()
        {
            var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            if (rp == null) return;
            var type = rp.GetType();
            SetMember(type, rp, "shadowNormalBias", 0.025f);
            SetMember(type, rp, "shadowBias", 0.00006f);
            // В URP Asset shadowDistance и cascadeCount — int, не float.
            SetMember(type, rp, "shadowDistance", 220);
            SetMember(type, rp, "shadowCascadeCount", 4);
            SetMember(type, rp, "mainLightShadowmapResolution", 2048);
            var soft = type.GetProperty("softShadowQuality");
            if (soft != null && soft.CanWrite && soft.PropertyType.IsEnum)
            {
                try { soft.SetValue(rp, Enum.ToObject(soft.PropertyType, 2)); } // High
                catch (System.Exception) { /* old URP */ }
            }
        }

        static void SetMember(System.Type type, object target, string name, float value)
        {
            var p = type.GetProperty(name);
            if (p == null || !p.CanWrite || p.PropertyType != typeof(float)) return;
            try { p.SetValue(target, value); } catch (System.Exception) { /* old URP */ }
        }

        static void SetMember(System.Type type, object target, string name, int value)
        {
            var p = type.GetProperty(name);
            if (p == null || !p.CanWrite || p.PropertyType != typeof(int)) return;
            try { p.SetValue(target, value); } catch (System.Exception) { /* old URP */ }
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
