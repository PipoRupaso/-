using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Звук машины без единого аудиофайла: всё синтезируется на лету в OnAudioFilterRead.
    ///  • двигатель — 4 цилиндра, 4 такта: основная частота = обороты / 30 Гц, гармоники и «неровность» вспышек,
    ///    с нагрузкой звук становится ярче и громче;
    ///  • стартёр при заводке, ограничитель оборотов (хлопки отсечки);
    ///  • визг шин от юза и пробуксовки, шум ветра и дороги от скорости;
    ///  • сигнал (H) — два тона; удар кузова — низкий «бум».
    /// Источник звука трёхмерный: слышно, как машина проезжает мимо. Клип — один отсчёт-пустышка, чтобы конвейер
    /// звука Unity работал на этом AudioSource; сам клип затирается синтезатором.
    ///
    /// Данные на звуковой поток передаются обычными числами (запись из Update, чтение из потока): для звука это
    /// безопасно. В потоке звука нельзя вызывать API Unity — только арифметика.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(UazVehicle))]
    [RequireComponent(typeof(AudioSource))]
    public class UazVehicleAudio : MonoBehaviour
    {
        [Range(0f, 1f)]
        public float volume = 0.85f;
        public bool enableAudio = true;
        [Tooltip("Дальность слышимости, м")]
        public float maxDistance = 150f;

        UazVehicle _car;
        AudioSource _src;
        int _sampleRate = 48000;
        float _listenerTimer;
        bool _listenerOk;

        // поток Update → поток звука
        float _rpm, _load, _speed, _skid, _horn, _impact, _starter, _engine;

        // состояние синтезатора (только поток звука)
        float _ph, _phHalf, _phSquealA, _phHornA, _phHornB, _phStart;
        float _lpEngine, _lpWind, _lpThump, _lpSqueal;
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
            _src.minDistance = 5f;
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
            if (!enableAudio) return;
            EnsureListener();
            _rpm = _car.Rpm;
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

        // поток звука: только арифметика
        void OnAudioFilterRead(float[] data, int channels)
        {
            if (channels < 1) return;
            int frames = data.Length / channels;
            float rpm = _rpm, load = _load, speed = _speed, skid = _skid, horn = _horn, starter = _starter, engine = _engine;
            float sr = _sampleRate;
            float f0 = Mathf.Max(8f, rpm / 30f);
            float dPh = f0 / sr;
            float lim = rpm > 4400f ? 1f : 0f;
            float wind = Mathf.Clamp01(speed / 38f);
            wind = wind * wind;
            float squeal = Mathf.Clamp01(skid) * Mathf.Clamp01(speed / 6f);
            float twoPi = 6.2831853f;

            for (int i = 0; i < frames; i++)
            {
                float outV = 0f;

                if (engine > 0.01f || starter > 0.01f)
                {
                    _ph += dPh; if (_ph >= 1f) _ph -= 1f;
                    _phHalf += dPh * 0.5f; if (_phHalf >= 1f) _phHalf -= 1f;
                    float x = _ph * twoPi;
                    float bright = 0.35f + 0.65f * load;
                    float s = Mathf.Sin(x)
                            + 0.62f * Mathf.Sin(2f * x + 0.7f)
                            + 0.40f * bright * Mathf.Sin(3f * x + 1.3f)
                            + 0.28f * bright * Mathf.Sin(4f * x + 2.1f)
                            + 0.18f * bright * Mathf.Sin(5f * x + 0.2f)
                            + 0.12f * bright * Mathf.Sin(7f * x + 1.0f);
                    // неровность вспышек: четыре цилиндра по очереди
                    s *= 1f + 0.22f * Mathf.Sin(_phHalf * twoPi) + 0.06f * Noise();
                    // шум впуска и выхлопа
                    s += Noise() * (0.06f + 0.22f * load);
                    // низкочастотный фильтр: на холостых глуше, под нагрузкой ярче
                    float a = Mathf.Clamp(0.07f + 0.30f * load + rpm / 14000f, 0.05f, 0.7f);
                    _lpEngine += (s - _lpEngine) * a;
                    float amp = (0.16f + 0.26f * load) * (0.55f + Mathf.Clamp01(rpm / 4500f) * 0.6f);
                    float e = _lpEngine * amp * engine;
                    // отсечка на ограничителе — резкие хлопки
                    if (lim > 0.5f) e *= 0.55f + 0.45f * Mathf.Sign(Mathf.Sin(_ph * twoPi * 6f));
                    outV += e;

                    if (starter > 0.01f)
                    {
                        _phStart += 14f / sr; if (_phStart >= 1f) _phStart -= 1f;
                        float pulse = 0.5f + 0.5f * Mathf.Sin(_phStart * twoPi);
                        outV += (Noise() * 0.5f + Mathf.Sin(_ph * twoPi * 2f) * 0.5f) * pulse * 0.16f * starter;
                    }
                }

                // шины
                if (squeal > 0.01f)
                {
                    _phSquealA += (760f + 520f * skid) / sr; if (_phSquealA >= 1f) _phSquealA -= 1f;
                    float n = Noise();
                    _lpSqueal += (n - _lpSqueal) * 0.35f;
                    outV += (Mathf.Sin(_phSquealA * twoPi) * 0.45f + (n - _lpSqueal) * 0.55f) * squeal * squeal * 0.26f;
                }

                // ветер и шум дороги
                if (wind > 0.001f)
                {
                    _lpWind += (Noise() - _lpWind) * 0.09f;
                    outV += _lpWind * wind * 0.55f;
                }

                // сигнал
                if (horn > 0.5f)
                {
                    _phHornA += 392f / sr; if (_phHornA >= 1f) _phHornA -= 1f;
                    _phHornB += 494f / sr; if (_phHornB >= 1f) _phHornB -= 1f;
                    float h = Mathf.Sin(_phHornA * twoPi) + Mathf.Sin(_phHornB * twoPi) + 0.35f * Mathf.Sin(_phHornA * twoPi * 3f);
                    outV += Mathf.Clamp(h * 1.6f, -1f, 1f) * 0.12f;
                }

                // удар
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
