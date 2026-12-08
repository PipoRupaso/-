// Минимальные подписи Unity ParticleSystem для сборки и симулятора.
// Набор полей ровно такой, какой нужен настоящим скриптам проекта: если
// добавить сюда лишнее, тесты начнут «проходить» на том, чего в Unity нет.
namespace UnityEngine
{
    public enum ParticleSystemSimulationSpace { Local = 0, World = 1, Custom = 2 }
    public enum ParticleSystemRenderMode { Billboard = 0, Stretch = 1, HorizontalBillboard = 2, VerticalBillboard = 3, Mesh = 4, None = 5 }
    public enum ParticleSystemSortMode { None = 0, Distance = 1, OldestInFront = 2, YoungestInFront = 3 }
    public enum ParticleSystemCurveMode { Constant = 0, Curve = 1, TwoCurves = 2, TwoConstants = 3 }

    public class AnimationCurve
    {
        public Keyframe[] keys = new Keyframe[0];
        public static AnimationCurve EaseInOut(float timeStart, float valueStart, float timeEnd, float valueEnd)
        { return new AnimationCurve(); }
        public static AnimationCurve Linear(float timeStart, float valueStart, float timeEnd, float valueEnd)
        { return new AnimationCurve(); }
        public float Evaluate(float time) { return 0f; }
    }

    public struct Keyframe
    {
        public float time, value;
        public Keyframe(float t, float v) { time = t; value = v; }
    }

    public struct GradientColorKey
    {
        public Color color;
        public float time;
        public GradientColorKey(Color col, float t) { color = col; time = t; }
    }

    public struct GradientAlphaKey
    {
        public float alpha;
        public float time;
        public GradientAlphaKey(float a, float t) { alpha = a; time = t; }
    }

    public class Gradient
    {
        public GradientColorKey[] colorKeys = new GradientColorKey[0];
        public GradientAlphaKey[] alphaKeys = new GradientAlphaKey[0];
        public void SetKeys(GradientColorKey[] colors, GradientAlphaKey[] alphas)
        {
            colorKeys = colors; alphaKeys = alphas;
        }
    }

    public class ParticleSystemRenderer : Renderer
    {
        public ParticleSystemRenderMode renderMode { get; set; }
        public ParticleSystemSortMode sortMode { get; set; }
    }

    [RequireComponent(typeof(ParticleSystemRenderer))] // Unity создаёт renderer вместе с системой; симулятор повторяет это.
    public sealed class ParticleSystem : Component
    {
        public struct MinMaxCurve
        {
            public MinMaxCurve(float constant) { }
            public MinMaxCurve(float multiplier, AnimationCurve curve) { }
            public static implicit operator MinMaxCurve(float value) { return new MinMaxCurve(); }
            public static implicit operator MinMaxCurve(AnimationCurve value) { return new MinMaxCurve(); }
        }
        public struct MinMaxGradient
        {
            public MinMaxGradient(Color color) { }
            public MinMaxGradient(Gradient gradient) { }
            public static implicit operator MinMaxGradient(Color value) { return new MinMaxGradient(); }
            public static implicit operator MinMaxGradient(Gradient value) { return new MinMaxGradient(); }
        }
        public struct MainModule
        {
            public bool playOnAwake { get; set; }
            public ParticleSystemSimulationSpace simulationSpace { get; set; }
            public MinMaxCurve gravityModifier { get; set; }
            public MinMaxCurve startSpeed { get; set; }
            public MinMaxCurve startLifetime { get; set; }
            public MinMaxGradient startColor { get; set; }
            public int maxParticles { get; set; }
        }
        public struct EmissionModule { public bool enabled { get; set; } }
        public struct ShapeModule { public bool enabled { get; set; } }
        public struct SizeOverLifetimeModule
        {
            public bool enabled { get; set; }
            public MinMaxCurve size { get; set; }
        }
        public struct ColorOverLifetimeModule
        {
            public bool enabled { get; set; }
            public MinMaxGradient color { get; set; }
        }
        public struct EmitParams
        {
            public Vector3 position { get; set; }
            public Vector3 velocity { get; set; }
            public float startLifetime { get; set; }
            public float startSize { get; set; }
            public Color32 startColor { get; set; }
            public float rotation { get; set; }
            public float angularVelocity { get; set; }
        }
        // ВАЖНО: в Unity Particle.position и Particle.velocity — СВОЙСТВА, а не
        // поля. Здесь они специально объявлены свойствами: если сделать их
        // полями, код вида `p.velocity += v` или `p.velocity.y += f` соберётся
        // в стенде и УПАДЁТ в Unity с CS1612 («cannot modify the return value»).
        // Именно так и случилось в v15: туман не компилировался в Unity, хотя
        // все 7 конфигураций check.mjs были зелёными.
        public struct Particle
        {
            Vector3 _position;
            Vector3 _velocity;
            float _remainingLifetime;
            float _startLifetime;
            public Vector3 position { get { return _position; } set { _position = value; } }
            public Vector3 velocity { get { return _velocity; } set { _velocity = value; } }
            public float remainingLifetime { get { return _remainingLifetime; } set { _remainingLifetime = value; } }
            public float startLifetime { get { return _startLifetime; } set { _startLifetime = value; } }
        }
        public int GetParticles(Particle[] particles) { return 0; }
        public void SetParticles(Particle[] particles, int size) { }
        public int particleCount { get { return 0; } }
        public MainModule main { get { return new MainModule(); } }
        public EmissionModule emission { get { return new EmissionModule(); } }
        public ShapeModule shape { get { return new ShapeModule(); } }
        public SizeOverLifetimeModule sizeOverLifetime { get { return new SizeOverLifetimeModule(); } }
        public ColorOverLifetimeModule colorOverLifetime { get { return new ColorOverLifetimeModule(); } }
        public void Play() { }
        public void Clear() { }
        public void Emit(EmitParams emitParams, int count) { }
    }
}
