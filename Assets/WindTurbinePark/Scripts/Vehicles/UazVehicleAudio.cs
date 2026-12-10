using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Звук машины без единого аудиофайла: всё синтезируется на лету в OnAudioFilterRead.
    ///
    /// Голоса синтезатора:
    ///  • двигатель — 4 цилиндра, 4 такта. Частота вспышек = обороты / 30 Гц (две вспышки за оборот).
    ///    Слышно не «пилу», а мотор: половинный порядок даёт низкий гул рамы, две форманты (резонаторы
    ///    выхлопа и впуска) — характерный «бубнёж» буханки, неровность вспышек — четыре цилиндра
    ///    по очереди, а не идеальный тон.
    ///  • выхлоп на сбросе газа: на высоких оборотах без нагрузки в глушителе хлопает (overrun) —
    ///    именно это отличает живой мотор от синтезатора-сирены.
    ///  • стартёр, ограничитель оборотов;
    ///  • качение шин (низкий гул + шум дороги, растёт со скоростью) и ветер (верхний шум);
    ///  • визг шин от юза и пробуксовки;
    ///  • сигнал (H), удар кузова;
    ///  • ДВЕРЬ: щелчок замка, скрип петель при открытии, при закрытии — скрип, металлический
    ///    лязг и мягкий «бум» кузова. Всё так же синтезом, без файлов.
    ///
    /// Источник звука трёхмерный: слышно, как машина проезжает мимо. Клип — один отсчёт-пустышка,
    /// чтобы конвейер звука Unity работал на этом AudioSource; сам клип затирается синтезатором.
    ///
    /// Данные на звуковой поток передаются обычными числами (запись из Update, чтение из потока):
    /// для звука это безопасно. В потоке звука нельзя вызывать API Unity — только арифметика.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(UazVehicle))]
    [RequireComponent(typeof(AudioSource))]
    public class UazVehicleAudio : MonoBehaviour
    {
        [Header("Общее")]
        [Range(0f, 1f)]
        public float volume = 0.85f;
        public bool enableAudio = true;
        [Tooltip("Дальность слышимости, м")]
        public float maxDistance = 150f;

        [Header("Отдельные голоса")]
        [Tooltip("Громкость двигателя")]
        [Range(0f, 2f)] public float engineVolume = 1f;
        [Tooltip("Громкость качения шин и ветра")]
        [Range(0f, 2f)] public float roadVolume = 1f;
        [Tooltip("Громкость двери")]
        [Range(0f, 2f)] public float doorVolume = 1f;
        [Tooltip("Громкость сигнала")]
        [Range(0f, 2f)] public float hornVolume = 1f;
        [Tooltip("Хлопки в глушителе при сбросе газа")]
        public bool overrunPops = true;

        UazVehicle _car;
        AudioSource _src;
        int _sampleRate = 48000;
        float _listenerTimer;
        bool _listenerOk;

        // поток Update → поток звука
        float _rpm, _load, _speed, _skid, _horn, _impact, _starter, _engine;
        float _throttle;              // для определения сброса газа
        int _doorEvent;               // 1 — открытие, 2 — закрытие (одноразово)

        // ---------------------------------------------------- состояние синтезатора
        // (только звуковой поток)
        float _ph, _phHalf, _phSquealA, _phHornA, _phHornB, _phStart;
        float _lpEngine, _lpWind, _lpThump, _lpSqueal, _lpRoad;
        // резонаторы выхлопа и впуска (2-полюсные, состояние — по два отсчёта)
        float _r1a, _r1b, _r1c, _r2a, _r2b, _r2c;
        // «неровность» вспышек
        float _misfire;
        // хлопки глушителя
        float _popEnv, _popPhase;
        // дверь
        float _doorT;
        int _doorKind;
        // шум
        uint _rng = 2463534242u;

        void Awake()
        {
            _car = GetComponent<UazVehicle>();
            _src = GetComponent<AudioSource>();
            _sampleRate = AudioSettings.outputSampleRate;
            if (_sampleRate < 8000) _sampleRate = 48000;
            _src.loop = true;
            _src.playOnAwake = false;
            _src.spatialBlend = 1f;
            _src.dopplerLevel = 0.35f;
            _src.minDistance = 4f;
            _src.maxDistance = maxDistance;
            _src.rolloffMode = AudioRolloffMode.Linear;
            _src.volume = volume;
            var clip = AudioClip.Create("uaz_synth", 1, 1, _sampleRate, false);
            clip.SetData(new float[] { 0f }, 0);              // тишина: если фильтр вдруг не вызовется, шума не будет
            _src.clip = clip;
        }

        void Start()
        {
            if (enableAudio) _src.Play();
        }

        // ------------------------------------------------------------------ события двери
        /// <summary>Дверь начала открываться: щелчок замка и скрип петель.</summary>
        public void DoorOpening() { _doorEvent = 1; }

        /// <summary>Дверь закрывается: скрип, лязг и мягкий бум кузова.</summary>
        public void DoorClosing() { _doorEvent = 2; }

        void EnsureListener()
        {
            if (_listenerOk) return;
            _listenerTimer -= Time.unscaledDeltaTime;
            if (_listenerTimer > 0f) return;
            _listenerTimer = 1f;
            if (ParkFind.First<AudioListener>() != null) { _listenerOk = true; return; }
            // камера игрока создаётся без AudioListener, а старую камеру сцены выключает меню 4 — слушателя нет вовсе
            Camera cam = Camera.main;
            if (cam != null)
            {
                cam.gameObject.AddComponent<AudioListener>();
                _listenerOk = true;
            }
        }

        void Update()
        {
            if (_car == null || !_car.IsReady) return;
            _src.volume = enableAudio ? volume : 0f;
            if (!enableAudio)
            {
                // Синтезатор должен молчать, а не «замереть» с последними числами:
                // источник с нулевой громкостью звука не даёт, но зачем считать.
                _rpm = 0f; _load = 0f; _speed = 0f; _skid = 0f;
                _horn = 0f; _starter = 0f; _engine = 0f; _doorEvent = 0;
                return;
            }
            EnsureListener();
            _rpm = _car.Rpm;
            _throttle = _car.Throttle;
            _load = _car.Throttle;
            _speed = _car.Speed;
            _skid = _car.MaxSkid;
            _horn = _car.HornOn ? 1f : 0f;
            _starter = (_car.Drive != null && _car.Drive.Starting) ? 1f : 0f;
            _engine = _car.EngineRunning ? 1f : 0f;
            if (_car.ImpactEnergy > 2.5f) _impact = Mathf.Max(_impact, Mathf.Clamp01(_car.ImpactEnergy / 14f));
        }

        float Noise()
        {
            _rng ^= _rng << 13;
            _rng ^= _rng >> 17;
            _rng ^= _rng << 5;
            return (_rng & 0xFFFFFFu) * (2f / 16777215f) - 1f;
        }

        // 2-полюсный резонатор: узкая полоса вокруг freq (для формант выхлопа).
        // ВАЖНО про усиление: полюсы почти на единичной окружности дают усиление
        // на резонансе порядка 1/(1−r), т.е. сотни — без нормировки звук уходил в
        // ограничитель и превращался в сплошной «белый» шум (RMS 0,97). Поэтому
        // вход домножается на (1−r)·2: у полосы единичное усиление.
        void Resonator(ref float a, ref float b, ref float c, float x, float freq, float q)
        {
            float w = 6.2831853f * freq / _sampleRate;
            float r = 1f - w / Mathf.Max(1f, q * 8f);
            if (r < 0.5f) r = 0.5f;
            if (r > 0.9995f) r = 0.9995f;
            float cosw = Mathf.Cos(w);
            float gain = (1f - r) * 2f;
            float y = gain * x + 2f * r * cosw * b - r * r * c;
            c = b;
            b = y;
            a = y;
        }

        // поток звука: только арифметика
        void OnAudioFilterRead(float[] data, int channels)
        {
            if (channels < 1) return;
            int frames = data.Length / channels;
            float rpm = _rpm, load = _load, speed = _speed, skid = _skid, horn = _horn;
            float starter = _starter, engine = _engine;
            float sr = _sampleRate;
            float twoPi = 6.2831853f;

            // частота вспышек: 4 цилиндра, 4 такта — 2 вспышки на оборот
            float f0 = Mathf.Max(8f, rpm / 30f);
            float dPh = f0 / sr;
            // половинный порядок — низкий гул рамы и глушителя
            float fLow = Mathf.Max(4f, rpm / 60f);
            float dPhLow = fLow / sr;
            float lim = rpm > 4400f ? 1f : 0f;

            // качение шин: гул растёт до ~60 км/ч, дальше его перекрывает ветер
            float roll = Mathf.Clamp01(speed / 22f);
            float wind = Mathf.Clamp01(speed / 38f);
            wind = wind * wind;
            float squeal = Mathf.Clamp01(skid) * Mathf.Clamp01(speed / 6f);

            // сброс газа на оборотах — предпосылка для хлопков в глушителе
            bool overrun = overrunPops && engine > 0.5f && load < 0.08f && rpm > 2400f;

            // события двери: забираем ровно один раз
            int ev = _doorEvent;
            if (ev != 0)
            {
                _doorEvent = 0;
                _doorKind = ev;
                _doorT = 0f;
            }

            for (int i = 0; i < frames; i++)
            {
                float outV = 0f;

                // ---------------------------------------------------- двигатель
                if (engine > 0.01f || starter > 0.01f)
                {
                    _ph += dPh; if (_ph >= 1f) _ph -= 1f;
                    _phHalf += dPh * 0.5f; if (_phHalf >= 1f) _phHalf -= 1f;
                    float x = _ph * twoPi;
                    float bright = 0.30f + 0.70f * load;

                    // низкий гул: половинный порядок + основной тон
                    float low = Mathf.Sin(_phHalf * twoPi) * 0.55f + Mathf.Sin(x) * 0.45f;
                    // гармоники: 2-я и 3-я — «тело» мотора, 5-я/7-я — металлический призвук
                    float harm = 0.55f * Mathf.Sin(2f * x + 0.7f)
                               + 0.34f * bright * Mathf.Sin(3f * x + 1.3f)
                               + 0.16f * bright * Mathf.Sin(5f * x + 0.2f)
                               + 0.08f * bright * Mathf.Sin(7f * x + 1.0f);

                    // неровность вспышек: цилиндры работают не идеально ровно
                    if (_misfire <= 0f) _misfire = 0.35f + 0.65f * Mathf.Abs(Noise());
                    _misfire -= sr > 0f ? (0.0025f + 0.004f * Mathf.Abs(Noise())) : 0f;
                    float rough = 1f + 0.20f * Mathf.Sin(_phHalf * twoPi) + 0.07f * Noise() * _misfire;

                    float body = (low * 0.75f + harm) * rough;
                    // форманты: выхлоп ~150 Гц и «жестяной» призвук ~620 Гц, обе едут с оборотами
                    Resonator(ref _r1a, ref _r1b, ref _r1c, body, 130f + rpm * 0.045f, 3.2f);
                    Resonator(ref _r2a, ref _r2b, ref _r2c, body, 520f + rpm * 0.075f, 2.0f);
                    float exh = _r1a * 1.5f + _r2a * 0.45f;

                    // впуск: шипение под нагрузкой
                    float intake = Noise() * (0.05f + 0.20f * load);
                    float mix = exh * 0.55f + body * 0.40f + intake;

                    // фильтр: на холостых глуше, под нагрузкой ярче
                    float a = Mathf.Clamp(0.10f + 0.34f * load + rpm / 16000f, 0.06f, 0.75f);
                    _lpEngine += (mix - _lpEngine) * a;

                    // на холостых тихо, под нагрузкой громко: 0,10 против 0,52
                    float amp = (0.10f + 0.42f * load) * (0.58f + Mathf.Clamp01(rpm / 4500f) * 0.55f);
                    float e = _lpEngine * amp * engine * engineVolume;
                    // отсечка на ограничителе — резкие хлопки
                    if (lim > 0.5f) e *= 0.55f + 0.45f * Mathf.Sign(Mathf.Sin(_ph * twoPi * 6f));
                    outV += e;

                    // хлопок в глушителе на сбросе газа (не каждый оборот — редко и коротко)
                    if (_popEnv > 0.001f)
                    {
                        _popEnv *= 0.9986f;
                        _popPhase += 90f / sr; if (_popPhase >= 1f) _popPhase -= 1f;
                        outV += (Noise() * 0.55f + Mathf.Sin(_popPhase * twoPi) * 0.45f) * _popEnv * 0.30f * engineVolume;
                    }
                    else if (overrun && Mathf.Abs(Noise()) > 0.99990f)
                    {
                        _popEnv = 0.55f + 0.45f * load;
                    }

                    if (starter > 0.01f)
                    {
                        _phStart += 14f / sr; if (_phStart >= 1f) _phStart -= 1f;
                        float pulse = 0.5f + 0.5f * Mathf.Sin(_phStart * twoPi);
                        outV += (Noise() * 0.5f + Mathf.Sin(_ph * twoPi * 2f) * 0.5f) * pulse * 0.16f * starter;
                    }
                }

                // ------------------------------------------- качение шин и ветер
                if (roll > 0.001f || wind > 0.001f)
                {
                    float n = Noise();
                    _lpRoad += (n - _lpRoad) * 0.055f;
                    _lpWind += (n - _lpWind) * 0.16f;
                    // гул дороги — низкий шум, ветер — верхний: два разных фильтра
                    outV += _lpRoad * roll * 0.42f * roadVolume;
                    outV += _lpWind * wind * 0.50f * roadVolume;
                }

                // ------------------------------------------------------- визг шин
                if (squeal > 0.01f)
                {
                    _phSquealA += (760f + 520f * skid) / sr; if (_phSquealA >= 1f) _phSquealA -= 1f;
                    float n = Noise();
                    _lpSqueal += (n - _lpSqueal) * 0.35f;
                    outV += (Mathf.Sin(_phSquealA * twoPi) * 0.45f + (n - _lpSqueal) * 0.55f) * squeal * squeal * 0.26f;
                }

                // --------------------------------------------------------- сигнал
                if (horn > 0.5f)
                {
                    _phHornA += 392f / sr; if (_phHornA >= 1f) _phHornA -= 1f;
                    _phHornB += 494f / sr; if (_phHornB >= 1f) _phHornB -= 1f;
                    float h = Mathf.Sin(_phHornA * twoPi) + Mathf.Sin(_phHornB * twoPi) + 0.35f * Mathf.Sin(_phHornA * twoPi * 3f);
                    outV += Mathf.Clamp(h * 1.6f, -1f, 1f) * 0.12f * hornVolume;
                }

                // ----------------------------------------------- дверь (одноразово)
                if (_doorKind != 0)
                {
                    float t = _doorT;
                    float dt = 1f / sr;
                    if (_doorKind == 1)
                    {
                        // ОТКРЫТИЕ: щелчок замка 0…60 мс, скрип петель 30…430 мс, упор 430…560 мс
                        if (t < 0.06f)
                        {
                            float k = t / 0.06f;
                            outV += Noise() * (1f - k) * 1.10f * doorVolume;
                            outV += Mathf.Sin(t * twoPi * 2650f) * (1f - k) * 0.55f * doorVolume;
                        }
                        if (t > 0.03f && t < 0.45f)
                        {
                            float k = (t - 0.03f) / 0.42f;
                            // скрип: узкая полоса шума, «залипание» петли даёт пульсацию
                            float gate = 0.5f + 0.5f * Mathf.Sin(t * twoPi * 26f);
                            float squeak = Mathf.Sin(t * twoPi * (420f + 300f * k)) * 0.30f
                                         + Mathf.Sin(t * twoPi * (860f + 220f * k)) * 0.14f;
                            outV += squeak * gate * Mathf.Sin(k * 3.14159f) * 0.80f * doorVolume;
                        }
                        if (t > 0.42f && t < 0.58f)
                        {
                            float k = (t - 0.42f) / 0.16f;
                            outV += Mathf.Sin(t * twoPi * 120f) * (1f - k) * 0.55f * doorVolume;
                        }
                        if (t > 0.58f) _doorKind = 0;
                    }
                    else
                    {
                        // ЗАКРЫТИЕ: скрип 0…260 мс, лязг замка 260…340 мс, бум кузова 260…560 мс
                        if (t < 0.26f)
                        {
                            float k = t / 0.26f;
                            float gate = 0.5f + 0.5f * Mathf.Sin(t * twoPi * 30f);
                            float squeak = Mathf.Sin(t * twoPi * (720f - 280f * k)) * 0.26f
                                         + Mathf.Sin(t * twoPi * (410f - 120f * k)) * 0.16f;
                            outV += squeak * gate * 0.75f * doorVolume;
                        }
                        if (t > 0.26f && t < 0.40f)
                        {
                            float k = (t - 0.26f) / 0.14f;
                            outV += Noise() * (1f - k) * 1.20f * doorVolume;
                            outV += Mathf.Sin(t * twoPi * 1850f) * (1f - k) * 0.50f * doorVolume;
                        }
                        if (t > 0.26f && t < 0.62f)
                        {
                            float k = (t - 0.26f);
                            outV += Mathf.Sin(t * twoPi * 68f) * Mathf.Exp(-k * 11f) * 1.30f * doorVolume;
                        }
                        if (t > 0.62f) _doorKind = 0;
                    }
                    _doorT += dt;
                }

                // ----------------------------------------------------------- удар
                if (_impact > 0.001f)
                {
                    _lpThump += (Noise() - _lpThump) * 0.03f;
                    outV += _lpThump * _impact * 1.4f;
                    _impact *= 0.99986f;
                }

                outV = outV / (1f + Mathf.Abs(outV));     // мягкое ограничение
                int baseIdx = i * channels;
                for (int c = 0; c < channels; c++) data[baseIdx + c] = outV;
            }
        }
    }
}
