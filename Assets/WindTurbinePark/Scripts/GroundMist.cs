using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>Ограниченный бюджет частиц низкого тумана; не физический объёмный рендерер.</summary>
    public class GroundMist : MonoBehaviour
    {
        public float strength;
        ParticleSystem _particles;
        readonly ParticleSystem.Particle[] _buffer = new ParticleSystem.Particle[72];
        Material _material;
        Texture2D _texture;
        GrassInstancer _grass;
        UazVehicle _car;
        Camera _camera;
        float _carry, _carRetry, _pushTimer;

        void Start()
        {
            Shader sh = Resources.Load<Shader>("GrassEffects/GrassDebris");
            if (sh == null) sh = Shader.Find("WindTurbinePark/GrassDebris");
            if (sh == null) { enabled = false; return; }
            var go = new GameObject("MorningMistParticles");
            go.transform.SetParent(transform, false);
            _particles = go.AddComponent<ParticleSystem>();
            var main = _particles.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.gravityModifier = 0f;
            main.maxParticles = _buffer.Length;
            var emission = _particles.emission; emission.enabled = false;
            _texture = MakeTexture();
            _material = new Material(sh) { name = "Morning mist", mainTexture = _texture };
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _grass = ParkFind.First<GrassInstancer>();
            _particles.Play();
        }

        static Texture2D MakeTexture()
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, false);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                float nx = (x + 0.5f) / size * 2f - 1f, ny = (y + 0.5f) / size * 2f - 1f;
                float r = Mathf.Sqrt(nx * nx + ny * ny);
                float cloud = Mathf.Clamp01(1f - r);
                cloud = cloud * cloud * (0.76f + 0.24f * Mathf.Sin(x * .23f + Mathf.Sin(y * .14f)));
                px[y * size + x] = new Color32(230, 234, 235, (byte)(Mathf.Clamp01(cloud) * 255f));
            }
            tex.SetPixels32(px); tex.Apply();
            return tex;
        }

        // ОПТИМИЗАЦИЯ: туман живёт секундами, а не кадрами. Считаем его 10 раз
        // в секунду — HeightAt (выборка рельефа + площадки) и GetParticles
        // заметно дороже, чем кажется, а визуально разницы нет.
        const float TickInterval = 0.1f;
        float _nextTick;

        void Update()
        {
            if (_particles == null) return;
            if (strength <= 0.001f)
            {
                _particles.Clear();
                _carry = 0f;
                return;
            }
            float now = Time.time;
            if (now < _nextTick) return;
            float dt = _nextTick <= 0f ? Time.deltaTime : Mathf.Clamp(now - (_nextTick - TickInterval), 0.001f, 0.5f);
            _nextTick = now + TickInterval;
            if (_camera == null) _camera = Camera.main;
            if (_camera == null) return;
            Vector3 pos = _camera.transform.position;
            float ground = _grass != null ? _grass.HeightAt(pos.x, pos.z) : pos.y - 1.5f;
            if (pos.y - ground > 15f) return; // без облаков у камеры на вершине башни
            _carRetry -= dt;
            if (_carRetry <= 0f) { _car = ParkFind.First<UazVehicle>(); _carRetry = 2f; }
            _carry += Mathf.Clamp01(strength) * dt * 3.0f;
            int count = Mathf.Min(3, Mathf.FloorToInt(_carry)); _carry -= count;
            for (int i = 0; i < count; i++)
            {
                float angle = Random.Range(0f, Mathf.PI * 2f), radius = Random.Range(8f, 34f);
                float x = pos.x + Mathf.Cos(angle) * radius, z = pos.z + Mathf.Sin(angle) * radius;
                float y = _grass != null ? _grass.HeightAt(x, z) : ground;
                var e = new ParticleSystem.EmitParams();
                e.position = new Vector3(x, y + Random.Range(0.5f, 2.2f), z);
                e.velocity = new Vector3(0.32f, 0f, 0.16f);
                e.startLifetime = Random.Range(10f, 17f);
                e.startSize = Random.Range(7f, 13f);
                e.startColor = new Color32(210, 218, 222, (byte)(Mathf.Clamp01(strength) * 38f));
                _particles.Emit(e, 1);
            }
            _pushTimer -= dt;
            if (_car == null || _car.Speed < 1f || _pushTimer > 0f) return;
            _pushTimer = 0.16f;
            int n = _particles.GetParticles(_buffer);
            Vector3 cp = _car.transform.position;
            for (int i = 0; i < n; i++)
            {
                Vector3 d = _buffer[i].position - cp; d.y = 0f;
                float dist = d.magnitude;
                if (dist < 6f && dist > 0.05f)
                {
                    float force = (1f - dist / 6f) * Mathf.Min(_car.Speed * 0.18f, 3f);
                    var particle = _buffer[i];
                    particle.velocity += d / dist * force;
                    _buffer[i] = particle;
                }
            }
            _particles.SetParticles(_buffer, n);
        }

        void OnDestroy()
        {
            if (_texture != null) Destroy(_texture);
            if (_material != null) Destroy(_material);
        }
    }
}
