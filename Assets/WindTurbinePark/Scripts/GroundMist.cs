using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Утренний туман: мягкие облачка, которые стелются по земле и текут ветром.
    ///
    /// ЧЕМ ЭТО НЕ ЯВЛЯЕТСЯ. Не объёмным рендерером и не «белой пеленой»: пелену
    /// даёт обычный RenderSettings.fog (он в DaylightCycle), а этот компонент
    /// добавляет то, чего у плоского тумана нет — ОБЪЁМ. Клубы висят на разной
    /// высоте, у них своя форма, они ползут по ветру, обтекают машину и
    /// расступаются перед ней.
    ///
    /// Почему облака «натуральные», а не как дым:
    ///   • у каждого клуба СВОЯ неровная форма (шейдер MistCloud строит её из
    ///     шума, который медленно «кипит»), а не один и тот же круглый спрайт;
    ///   • несколько слоёв: низкие плотные клочья у самой земли, средние клубы
    ///     по колено и высокие полупрозрачные «языки» — так туман читается
    ///     объёмным, а не плоским;
    ///   • клубы не мигают: старый клуб гаснет по мере испарения, новый
    ///     появляется сразу с маленьким размером и растёт;
    ///   • ветер берётся из WindSystem, поэтому облака текут вместе с травой.
    /// </summary>
    public class GroundMist : MonoBehaviour
    {
        [Header("Плотность")]
        [Tooltip("0 — тумана нет, 1 — плотный утренний. Ставит DaylightCycle по времени суток; " +
                 "клавиша 5 переключает вручную.")]
        [Range(0f, 1f)] public float strength;

        [Tooltip("Сколько клубов всего. Больше — плотнее и дороже. 180 — потолок для 60 fps.")]
        [Range(0, 320)] public int maxPuffs = 180;

        [Tooltip("Радиус поля тумана вокруг камеры, м. Клубы за ним не появляются и испаряются.")]
        public float radius = 46f;

        [Tooltip("Скорость течения облаков помимо ветра, м/с")]
        public float drift = 0.55f;

        [Header("Вид")]
        [Tooltip("Цвет тумана: чуть холодный белый, как настоящий утренний воздух")]
        public Color tint = new Color(0.90f, 0.93f, 0.97f, 1f);

        [Tooltip("Непрозрачность отдельного клуба")]
        [Range(0f, 1f)] public float opacity = 0.55f;

        [Tooltip("Насколько туман у самой земли плотнее, чем на высоте")]
        [Range(0f, 1f)] public float heightFalloff = 0.65f;

        // ---- частицы -------------------------------------------------------
        ParticleSystem _particles;
        ParticleSystem.Particle[] _buffer;
        Material _material;
        GrimesNoiseTexture _noise;      // своя маленькая текстура-шум
        GrassInstancer _grass;
        UazVehicle _car;
        Camera _camera;
        float _carRetry;
        float _windPhase;
        WindSystem _wind;

        /// <summary>Обновлять частицы не каждый кадр: визуально незаметно, а экономит.</summary>
        const float TickInterval = 0.08f;
        float _nextTick;

        void Start()
        {
            Shader sh = Resources.Load<Shader>("GrassEffects/MistCloud");
            if (sh == null) sh = Shader.Find("WindTurbinePark/MistCloud");
            if (sh == null)
            {
                // Старый облачный шейдер тоже годится — только он плоский.
                sh = Resources.Load<Shader>("GrassEffects/GrassDebris");
                if (sh == null) sh = Shader.Find("WindTurbinePark/GrassDebris");
            }
            if (sh == null) { enabled = false; return; }

            var go = new GameObject("MorningMistPuffs");
            go.transform.SetParent(transform, false);
            _particles = go.AddComponent<ParticleSystem>();

            var main = _particles.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.gravityModifier = 0f;
            main.startSpeed = 0f;
            main.startLifetime = 1f;          // задаётся на каждый клуб
            main.maxParticles = Mathf.Max(8, maxPuffs);
            // клубы живут долго, поэтому «умирание» должно быть плавным,
            // иначе на экране видно, как облако резко исчезает
            main.startColor = Color.white;

            var emission = _particles.emission; emission.enabled = false;
            var shape = _particles.shape; shape.enabled = false;
            var sizeOverLife = _particles.sizeOverLifetime;
            sizeOverLife.enabled = true;
            sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.25f, 1f, 1f));
            var colorOverLife = _particles.colorOverLifetime;
            colorOverLife.enabled = true;
            // гаснет к концу жизни: облако «испаряется», а не пропадает
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 0.75f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.22f), new GradientAlphaKey(1f, 0.72f), new GradientAlphaKey(0f, 1f) });
            colorOverLife.color = new ParticleSystem.MinMaxGradient(grad);

            _noise = new GrimesNoiseTexture();
            _material = new Material(sh) { name = "Morning mist cloud" };
            _material.SetTexture("_MainTex", _noise.Texture);
            _material.SetColor("_Color", tint);
            _material.SetFloat("_Opacity", opacity);
            _material.SetFloat("_Softness", 0.55f);
            _material.SetFloat("_Drift", 0.25f);

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = _material;
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            // облачные спрайты друг друга не перекрывают цветом — они светятся
            renderer.sortMode = ParticleSystemSortMode.Distance;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            _buffer = new ParticleSystem.Particle[Mathf.Max(8, maxPuffs)];
            _grass = ParkFind.First<GrassInstancer>();
            _particles.Play();
        }

        void Update()
        {
            if (_particles == null) return;
            AnimateMaterial();

            if (strength <= 0.001f)
            {
                if (_particles.particleCount > 0) _particles.Clear();
                return;
            }
            float now = Time.time;
            if (now < _nextTick) return;
            _nextTick = now + TickInterval;
            if (_camera == null) _camera = Camera.main;
            if (_camera == null) return;

            Vector3 pos = _camera.transform.position;
            if (_grass == null) _grass = ParkFind.First<GrassInstancer>();
            float ground = _grass != null ? _grass.HeightAt(pos.x, pos.z) : pos.y - 1.5f;
            // высоко над землёй (на вершине башни, в полёте) облака у земли не нужны
            if (pos.y - ground > 22f) { _particles.Clear(); return; }

            _carRetry -= TickInterval;
            if (_car == null && _carRetry <= 0f) { _car = ParkFind.First<UazVehicle>(); _carRetry = 2f; }

            Spawn(pos, ground);
            WindParticles(pos);
            PushByCar();
            KeepNearCamera(pos, ground);
        }

        /// <summary>Материал обновляем каждый кадр: время шума и солнце.</summary>
        void AnimateMaterial()
        {
            if (_material == null) return;
            // _MistClock, а НЕ _Time: _Time в Unity — встроенная глобальная
            // переменная, своё объявление в шейдере ломало компиляцию.
            _material.SetFloat("_MistClock", Time.time);
            _material.SetFloat("_Opacity", opacity * Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(strength)));
            _material.SetColor("_Color", tint);
            // солнце для подсветки края облака
            Light sun = RenderSettings.sun;
            if (sun != null)
            {
                Vector3 d = -sun.transform.forward;
                _material.SetVector("_SunDir", new Vector4(d.x, d.y, d.z, 0f));
                Color c = sun.color;
                _material.SetColor("_SunColor", Color.Lerp(Color.white, c, 0.7f));
            }
        }

        /// <summary>Сколько клубов должно быть в поле при текущей силе тумана.</summary>
        int TargetCount()
        {
            return Mathf.RoundToInt(Mathf.Clamp01(strength) * maxPuffs);
        }

        void Spawn(Vector3 cam, float ground)
        {
            int have = _particles.particleCount;
            int want = TargetCount();
            if (have >= want) return;
            // не больше нескольких за тик: облако «набегает» плавно
            int n = Mathf.Min(3, want - have);
            for (int i = 0; i < n; i++) EmitPuff(cam, ground, true);
        }

        void EmitPuff(Vector3 cam, float ground, bool randomLifetime)
        {
            // Радиус по площади, а не по краю: иначе у камеры облаков почти нет.
            float r = Mathf.Sqrt(Random.value) * radius;
            float a = Random.value * Mathf.PI * 2f;
            float x = cam.x + Mathf.Cos(a) * r;
            float z = cam.z + Mathf.Sin(a) * r;
            float y = _grass != null ? _grass.HeightAt(x, z) : ground;

            // ТРИ СЛОЯ: низкие плотные клочья, средние клубы, высокие «языки».
            // Именно разнообразие высот делает туман объёмным.
            float layer = Random.value;
            float lift, size, alpha;
            if (layer < 0.52f)      { lift = Random.Range(0.3f, 1.6f);  size = Random.Range(5.0f, 9.5f);   alpha = 0.85f; }
            else if (layer < 0.86f) { lift = Random.Range(1.4f, 3.4f);  size = Random.Range(8.0f, 15.0f);  alpha = 0.55f; }
            else                    { lift = Random.Range(3.0f, 6.5f);  size = Random.Range(13.0f, 24.0f); alpha = 0.28f; }

            // дальние клубы бледнее — воздушная перспектива внутри самого тумана
            float dist = Mathf.Sqrt((x - cam.x) * (x - cam.x) + (z - cam.z) * (z - cam.z));
            alpha *= Mathf.Lerp(1f, 0.45f, Mathf.Clamp01(dist / radius));

            var e = new ParticleSystem.EmitParams();
            e.position = new Vector3(x, y + lift, z);
            // ветер задаём стартовой скоростью: дальше частицу ведёт система
            Vector2 w = WindVector();
            e.velocity = new Vector3(w.x, Random.Range(0.01f, 0.06f), w.y) * Random.Range(0.6f, 1.25f);
            e.startLifetime = randomLifetime ? Random.Range(9f, 20f) : 0.01f;
            e.startSize = size;
            // hue слегка разный: туман не должен быть одинаково-серым
            float v = Random.Range(0.94f, 1f);
            e.startColor = new Color32((byte)(v * 255f), (byte)(v * 255f),
                                       (byte)(Mathf.Min(1f, v * 1.02f) * 255f), (byte)(Mathf.Clamp01(alpha) * 255f));
            e.rotation = Random.Range(0f, 360f);
            e.angularVelocity = Random.Range(-4f, 4f);   // медленно поворачивается
            _particles.Emit(e, 1);
        }

        /// <summary>Ветер из WindSystem, в м/с.</summary>
        Vector2 WindVector()
        {
            WindSystem ws = _wind;
            if (ws == null) { _wind = WindSystem.GetOrCreate(); ws = _wind; }
            Vector3 d = ws != null ? ws.Direction : Vector3.forward;
            float s = ws != null ? ws.Strength : 1f;
            Vector2 baseWind = new Vector2(d.x, d.z) * (0.35f + 2.2f * s);
            _windPhase += TickInterval * 0.11f;
            // медленные порывы: облака идут не идеально ровно
            float gust = 1f + 0.35f * Mathf.Sin(_windPhase) + 0.18f * Mathf.Sin(_windPhase * 2.7f);
            return (baseWind + new Vector2(drift, drift * 0.35f)) * gust;
        }

        /// <summary>Действующий ветер на все клубы — раз в тик, а не на каждый.</summary>
        void WindParticles(Vector3 cam)
        {
            int n = _particles.GetParticles(_buffer);
            if (n <= 0) return;
            Vector2 w = WindVector();
            for (int i = 0; i < n; i++)
            {
                var p = _buffer[i];
                // velocity — свойство: читаем в локальную, правим, пишем обратно
                Vector3 v = p.velocity;
                // плавно подтягиваем к ветру: свежий клуб не «рвёт» с места
                v.x = Mathf.Lerp(v.x, w.x, 0.12f);
                v.z = Mathf.Lerp(v.z, w.y, 0.12f);
                p.velocity = v;
                _buffer[i] = p;
            }
            _particles.SetParticles(_buffer, n);
        }

        /// <summary>Машина раздвигает туман — он обтекает кузов, а не проходит насквозь.</summary>
        void PushByCar()
        {
            if (_car == null || _car.Speed < 1.5f) return;
            int n = _particles.GetParticles(_buffer);
            if (n <= 0) return;
            Vector3 cp = _car.transform.position;
            Vector3 cf = _car.transform.forward;
            bool touched = false;
            for (int i = 0; i < n; i++)
            {
                Vector3 d = _buffer[i].position - cp;
                d.y = 0f;
                float dist = d.magnitude;
                const float reach = 7.5f;
                if (dist >= reach || dist < 0.05f) continue;
                float force = (1f - dist / reach) * Mathf.Min(_car.Speed * 0.22f, 4f);
                var p = _buffer[i];
                // раздвигаем в стороны от оси движения + подбрасываем над капотом
                Vector3 side = Vector3.Cross(cf, Vector3.up);
                float lateral = Vector3.Dot(d / dist, side);
                // ВАЖНО: Particle.velocity в Unity — СВОЙСТВО, а не поле.
                // Поэтому `p.velocity += ...` и `p.velocity.y += ...` не
                // компилируются (CS1612: cannot modify the return value).
                // Собираем новый вектор и присваиваем его целиком.
                Vector3 vel = p.velocity;
                vel += (d / dist) * force * 0.6f + side * lateral * force;
                vel.y += force * 0.35f;
                p.velocity = vel;
                _buffer[i] = p;
                touched = true;
            }
            if (touched) _particles.SetParticles(_buffer, n);
        }

        /// <summary>
        /// Клубы, которые остались далеко позади или по бокам, пересаживаем
        /// вперёд по ходу движения. Иначе туман «отстаёт» от машины и вокруг
        /// неё образуется пустое место.
        /// </summary>
        void KeepNearCamera(Vector3 cam, float ground)
        {
            int n = _particles.GetParticles(_buffer);
            if (n <= 0) return;
            bool changed = false;
            for (int i = 0; i < n; i++)
            {
                Vector3 d = _buffer[i].position - cam;
                float flat = new Vector2(d.x, d.z).magnitude;
                // ушёл далеко за радиус (или вверх) — испаряем и заменяем новым
                if (flat < radius * 1.15f && d.y < 30f) continue;
                var p = _buffer[i];
                p.remainingLifetime = 0f;
                _buffer[i] = p;
                changed = true;
            }
            if (changed) _particles.SetParticles(_buffer, n);
        }

        void OnDestroy()
        {
            if (_noise != null) _noise.Dispose();
            if (_material != null) Destroy(_material);
        }
    }

    /// <summary>
    /// Маленькая процедурная текстура-шум для облаков. Одна на весь туман.
    /// Держим её отдельным классом: та же картинка нужна и шейдеру, и тестам.
    /// </summary>
    public class GrimesNoiseTexture
    {
        public Texture2D Texture { get; private set; }

        public GrimesNoiseTexture()
        {
            const int size = 128;
            Texture = new Texture2D(size, size, TextureFormat.RGBA32, true, true);
            Texture.wrapMode = TextureWrapMode.Repeat;
            Texture.filterMode = FilterMode.Bilinear;
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    // тайлящийся шум: координаты по кругу, чтобы не было шва
                    float u = (float)x / size, v = (float)y / size;
                    float n = 0.5f + 0.5f * Mathf.Sin((u * 5.3f + Mathf.Sin(v * 4.1f * Mathf.PI)) * Mathf.PI * 2f)
                                        * Mathf.Cos((v * 4.7f + Mathf.Sin(u * 3.3f * Mathf.PI)) * Mathf.PI * 2f);
                    byte a = (byte)(Mathf.Clamp01(n) * 255f);
                    px[y * size + x] = new Color32(255, 255, 255, a);
                }
            Texture.SetPixels32(px);
            Texture.Apply();
        }

        public void Dispose()
        {
            if (Texture != null) Object.Destroy(Texture);
            Texture = null;
        }
    }
}
