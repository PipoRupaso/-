// Минимальные подписи Unity ParticleSystem для сборки и симулятора.
namespace UnityEngine
{
    public enum ParticleSystemSimulationSpace { Local = 0, World = 1, Custom = 2 }
    public class ParticleSystemRenderer : Renderer { }
    [RequireComponent(typeof(ParticleSystemRenderer))] // Unity создаёт renderer вместе с системой; симулятор повторяет это.
    public sealed class ParticleSystem : Component
    {
        public struct MinMaxCurve { public static implicit operator MinMaxCurve(float value) { return new MinMaxCurve(); } }
        public struct MainModule
        {
            public bool playOnAwake { get; set; }
            public ParticleSystemSimulationSpace simulationSpace { get; set; }
            public MinMaxCurve gravityModifier { get; set; }
            public int maxParticles { get; set; }
        }
        public struct EmissionModule { public bool enabled { get; set; } }
        public struct EmitParams
        {
            public Vector3 position { get; set; }
            public Vector3 velocity { get; set; }
            public float startLifetime { get; set; }
            public float startSize { get; set; }
            public Color32 startColor { get; set; }
        }
        public struct Particle { public Vector3 position; public Vector3 velocity; }
        public int GetParticles(Particle[] particles) { return 0; }
        public void SetParticles(Particle[] particles, int size) { }
        public MainModule main { get { return new MainModule(); } }
        public EmissionModule emission { get { return new EmissionModule(); } }
        public void Play() { }
        public void Clear() { }
        public void Emit(EmitParams emitParams, int count) { }
    }
}
