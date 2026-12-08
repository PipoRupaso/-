using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>Небольшой выброс из задних колёс при пробуксовке на рыхлом покрытии.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(UazVehicle))]
    public class UazVehicleDebris : MonoBehaviour
    {
        [Tooltip("Порог скольжения заднего колеса")]
        [Range(0f, 1f)] public float slipThreshold = 0.25f;
        [Tooltip("Максимум частиц на заднее колесо в секунду")]
        public float particlesPerSecond = 34f;
        UazVehicle _car;
        readonly ParticleSystem[] _systems = new ParticleSystem[3];
        readonly Material[] _materials = new Material[3];
        readonly float[] _carry = new float[2];

        void Start()
        {
            _car = GetComponent<UazVehicle>();
            if (_car == null || !_car.IsReady) { enabled = false; return; }
            Shader shader = Resources.Load<Shader>("GrassEffects/GrassDebris");
            if (shader == null) shader = Shader.Find("WindTurbinePark/GrassDebris");
            if (shader == null) { enabled = false; return; }
            string[] textures = { "tuft_fx_dirt", "tuft_fx_blade", "tuft_fx_flower" };
            for (int i = 0; i < _systems.Length; i++)
            {
                GameObject go = new GameObject("WheelDebris_" + textures[i]);
                go.transform.SetParent(transform, false);
                ParticleSystem ps = go.AddComponent<ParticleSystem>();
                var main = ps.main;
                main.playOnAwake = false;
                main.simulationSpace = ParticleSystemSimulationSpace.World;
                main.gravityModifier = 1f;
                main.maxParticles = 160;
                var emission = ps.emission;
                emission.enabled = false;
                var material = new Material(shader);
                Texture2D texture = Resources.Load<Texture2D>("GrassEffects/" + textures[i]);
                if (texture != null) material.mainTexture = texture;
                var renderer = go.GetComponent<ParticleSystemRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _systems[i] = ps;
                _materials[i] = material;
                ps.Play();
            }
        }

        void OnDestroy()
        {
            for (int i = 0; i < _materials.Length; i++)
                if (_materials[i] != null) Destroy(_materials[i]);
        }

        /// <summary>Интенсивность: только заднее колесо на земле, трава/грунт, заметный юз.</summary>
        public static float SlipStrength(UazWheel w, float threshold)
        {
            if (w == null || w.front || !w.grounded ||
                (w.surfaceType != UazSurfaceType.Grass && w.surfaceType != UazSurfaceType.Track)) return 0f;
            return Mathf.Clamp01((w.skid - threshold) / Mathf.Max(0.01f, 1f - threshold));
        }

        void LateUpdate()
        {
            if (_car == null || !_car.IsReady || _systems[0] == null) return;
            for (int i = 2; i < 4; i++)
            {
                UazWheel w = _car.Wheels[i];
                float amount = SlipStrength(w, slipThreshold);
                if (amount <= 0f) { _carry[i - 2] = 0f; continue; }
                _carry[i - 2] += Mathf.Max(0f, particlesPerSecond) * amount * Mathf.Min(Time.deltaTime, 0.1f);
                int count = Mathf.Min(8, Mathf.FloorToInt(_carry[i - 2]));
                _carry[i - 2] -= count;
                for (int j = 0; j < count; j++) Emit(w, amount);
            }
        }

        void Emit(UazWheel w, float intensity)
        {
            bool grass = w.surfaceType == UazSurfaceType.Grass;
            float pick = Random.value;
            int kind = !grass || pick < 0.55f ? 0 : 1;
            // Цветы появляются лишь там, где в кэше травы есть цветочные поляны.
            if (grass && pick > 0.94f && Random.value < GrassCells.FlowerPatch(w.contactPoint.x, w.contactPoint.z)) kind = 2;
            var e = new ParticleSystem.EmitParams();
            e.position = w.contactPoint + Vector3.up * 0.08f + w.rightDir * Random.Range(-0.12f, 0.12f);
            float back = Random.Range(1.2f, 3.6f) * (0.6f + intensity * 0.4f);
            e.velocity = _car.Velocity * 0.3f - w.forwardDir * back
                         + w.rightDir * Random.Range(-1.4f, 1.4f) + Vector3.up * Random.Range(1.4f, 3.5f);
            e.startLifetime = Random.Range(0.45f, 1.1f);
            e.startSize = kind == 0 ? Random.Range(0.06f, 0.16f) : Random.Range(0.18f, 0.35f);
            e.startColor = new Color32(255, 255, 255, 255);
            _systems[kind].Emit(e, 1);
        }
    }
}
