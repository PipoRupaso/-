// Заглушки UnityEngine — камера, свет, материалы, звук, GUI, ввод, служебное. См. шапку UnityEngine.Core.cs.
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public enum CameraClearFlags { Skybox = 1, SolidColor = 2, Depth = 3, Nothing = 4 }
    public class Canvas : Behaviour { }
    public class Camera : Behaviour
    {
        public CameraClearFlags clearFlags;
        public Color backgroundColor = new Color(0.19f, 0.30f, 0.47f, 1f);
        public bool useOcclusionCulling;
        public float fieldOfView = 60f;
        public float nearClipPlane = 0.3f;
        public float farClipPlane = 1000f;
        public float depth;
        public int cullingMask = -1;
        public bool allowHDR = true;
        public bool allowMSAA = true;
        public float aspect = 1.7777f;
        public RenderTexture targetTexture;
        public static Camera main
        {
            get
            {
                foreach (var c in World.FindAll<Camera>()) if (c.gameObject.tag == "MainCamera") return c;
                return null;
            }
        }
        public Matrix4x4 projectionMatrix = Matrix4x4.identity;
        public Matrix4x4 worldToCameraMatrix = Matrix4x4.identity;
        public Vector3 WorldToScreenPoint(Vector3 position) => new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 1f);
    }

    public enum FogMode { Linear = 1 }
    public static class RenderSettings
    {
        public static bool fog;
        public static FogMode fogMode;
        public static float fogStartDistance, fogEndDistance;
        public static Color fogColor, ambientSkyColor, ambientEquatorColor, ambientGroundColor;
        public static UnityEngine.Rendering.AmbientMode ambientMode;
        public static Light sun;
    }

    public enum RenderTextureFormat { Default = 7 }
    public class RenderTexture : Texture
    {
        public int width, height, antiAliasing;
        public bool useMipMap;
        public RenderTexture(int width, int height, int depth, RenderTextureFormat format) { this.width = width; this.height = height; }
        public bool IsCreated() => true;
        public bool Create() => true;
        public void Release() { }
    }

    /// <summary>Как источник света обсчитывается: пиксельный, вершинный или авто.</summary>
    public enum LightRenderMode { Auto = 0, ForcePixel = 1, ForceVertex = 2 }

    public class Light : Behaviour
    {
        public LightType type;
        public Color color = Color.white;
        public float intensity = 1f;
        public float range = 10f;
        public float spotAngle = 30f;
        public float innerSpotAngle = 21.8f;
        public LightShadows shadows;
        public LightRenderMode renderMode;
    }

    public class Shader : Object
    {
        public bool isSupported => true;
        public static Shader Find(string name) => new Shader { name = name };
        public static int PropertyToID(string name) => Math.Abs(name.GetHashCode()) + 1;
        public static void SetGlobalVector(string name, Vector4 v) { }
        public static void SetGlobalVector(int id, Vector4 v) { }
        public static void SetGlobalFloat(string name, float v) { }
        public static void SetGlobalFloat(int id, float v) { }
    }

    public class Texture : Object
    {
        public FilterMode filterMode;
        public TextureWrapMode wrapMode;
    }
    public enum FilterMode { Point = 0, Bilinear = 1, Trilinear = 2 }
    public enum TextureWrapMode { Repeat = 0, Clamp = 1 }
    public enum TextureFormat { RGBA32 = 4, RFloat = 14, RHalf = 15 }
    public class Texture2D : Texture
    {
        public Texture2D(int width, int height) { }
        public Texture2D(int width, int height, TextureFormat textureFormat, bool mipChain, bool linear) { }
        public void SetPixels32(Color32[] colors) { }
        public void SetPixels(Color[] colors) { }
        public void Apply(bool updateMipmaps, bool makeNoLongerReadable) { }
        public static Texture2D whiteTexture { get; } = new Texture2D(1, 1);
        public void SetPixel(int x, int y, Color color) { }
        public void Apply() { }
    }

    public class Material : Object
    {
        public Shader shader;
        public Color color = Color.white;
        public Texture mainTexture;
        public int renderQueue;
        public Material(Shader shader) { this.shader = shader; }
        public bool HasProperty(string name) => true;
        public bool HasProperty(int nameID) => true;
        public void SetColor(string name, Color value) { color = value; }
        public void SetColor(int nameID, Color value) { color = value; }
        public Color GetColor(string name) => color;
        public void SetFloat(string name, float value) { }
        public void SetFloat(int nameID, float value) { }
        public float GetFloat(string name) => 0f;
        public void SetTexture(string name, Texture value) { }
        public void SetVector(string name, Vector4 value) { }
        public void SetVector(int nameID, Vector4 value) { }
        public void SetBuffer(string name, GraphicsBuffer value) { }
        public void SetBuffer(int nameID, GraphicsBuffer value) { }
    }

    public class MaterialPropertyBlock
    {
        public bool isEmpty => false;
        public void Clear() { }
        public void SetColor(int nameID, Color value) { }
        public void SetColor(string name, Color value) { }
        public void SetFloat(int nameID, float value) { }
        public void SetFloat(string name, float value) { }
    }

    public class Mesh : Object
    {
        public bool isReadable => true;
        public Bounds bounds;
        public void SetVertices(List<Vector3> inVertices) { }
        public void RecalculateNormals() { }
        public void SetUVs(int channel, List<Vector2> uvs) { }
        public void SetTriangles(List<int> triangles, int submesh) { }
        public uint GetIndexCount(int submesh) => 12u;
        public uint GetIndexStart(int submesh) => 0u;
    }

    public class Renderer : Component
    {
        public bool enabled = true;
        public Material sharedMaterial;
        public Material[] sharedMaterials = new Material[0];
        public UnityEngine.Rendering.ShadowCastingMode shadowCastingMode;
        public bool receiveShadows;
        public Bounds bounds => new Bounds(transform.position, Vector3.one);
        public void GetPropertyBlock(MaterialPropertyBlock properties) { }
        public void GetPropertyBlock(MaterialPropertyBlock properties, int materialIndex) { }
        public void SetPropertyBlock(MaterialPropertyBlock properties) { }
        public void SetPropertyBlock(MaterialPropertyBlock properties, int materialIndex) { }
    }
    public class MeshRenderer : Renderer { }
    public class MeshFilter : Component { public Mesh sharedMesh; public Mesh mesh; }
    public class TrailRenderer : Renderer
    {
        public float time = 5f;
        public float startWidth = 1f;
        public float endWidth = 1f;
        public float minVertexDistance = 0.1f;
        public bool emitting = true;
        public bool autodestruct;
        public LineAlignment alignment;
        public void Clear() { }
    }

    // ------------------------------------------------------------------ звук
    public enum AudioRolloffMode { Logarithmic = 0, Linear = 1, Custom = 2 }
    public class AudioClip : Object
    {
        public static AudioClip Create(string name, int lengthSamples, int channels, int frequency, bool stream)
            => new AudioClip { name = name };
        public bool SetData(float[] data, int offsetSamples) => true;
    }
    public class AudioSource : Behaviour
    {
        public AudioClip clip;
        public bool loop;
        public float volume = 1f;
        public float pitch = 1f;
        public float spatialBlend;
        public float dopplerLevel = 1f;
        public float minDistance = 1f;
        public float maxDistance = 500f;
        public AudioRolloffMode rolloffMode;
        public bool playOnAwake = true;
        public bool mute;
        public bool isPlaying { get; private set; }
        public void Play() { isPlaying = true; }
        public void Stop() { isPlaying = false; }
        public void PlayOneShot(AudioClip clip, float volumeScale) { }
        public void PlayOneShot(AudioClip clip) { }
    }
    public class AudioListener : Behaviour { }
    public static class AudioSettings { public static int outputSampleRate = 48000; }

    // ------------------------------------------------------------------ GUI
    public enum ScaleMode { StretchToFill = 0, ScaleAndCrop = 1, ScaleToFit = 2 }
    public class GUIStyleState { public Color textColor = Color.white; public Texture2D background; }
    public class GUIContent
    {
        public string text;
        public GUIContent(string text) { this.text = text; }
    }
    public class GUIStyle
    {
        public int fontSize;
        public TextAnchor alignment;
        public bool richText;
        public bool wordWrap;
        public FontStyle fontStyle;
        public GUIStyleState normal = new GUIStyleState();
        public RectOffset padding = new RectOffset();
        public GUIStyle() { }
        public GUIStyle(GUIStyle other) { }
        public Vector2 CalcSize(GUIContent content) => new Vector2((content.text ?? "").Length * Math.Max(6, fontSize * 0.5f), fontSize + 4);
    }
    public class GUISkin { public GUIStyle label = new GUIStyle(); public GUIStyle box = new GUIStyle(); public GUIStyle button = new GUIStyle(); }
    public static class GUI
    {
        public static GUISkin skin = new GUISkin();
        public static Color color = Color.white;
        public static Color contentColor = Color.white;
        public static Color backgroundColor = Color.white;
        public static int depth;
        public static void Label(Rect position, string text) { }
        public static void Label(Rect position, string text, GUIStyle style) { }
        public static void Label(Rect position, GUIContent content, GUIStyle style) { }
        public static void Box(Rect position, string text) { }
        public static void Box(Rect position, string text, GUIStyle style) { }
        public static bool Button(Rect position, string text) => false;
        public static void DrawTexture(Rect position, Texture image) { }
        public static void DrawTexture(Rect position, Texture image, ScaleMode scaleMode) { }
    }
    public enum EventType { Repaint = 7, Layout = 8, MouseDown = 0, KeyDown = 4 }
    public class Event { public static Event current => null; public EventType type; }

    public static class Gizmos
    {
        public static Color color;
        public static void DrawLine(Vector3 from, Vector3 to) { }
        public static void DrawRay(Vector3 from, Vector3 direction) { }
        public static void DrawWireSphere(Vector3 center, float radius) { }
        public static void DrawSphere(Vector3 center, float radius) { }
        public static void DrawWireCube(Vector3 center, Vector3 size) { }
    }

    // ------------------------------------------------------------------ служебное
    public static class Screen { public static int width = 1920; public static int height = 1080; }
    public static class Cursor { public static CursorLockMode lockState; public static bool visible = true; }
    public static class Application
    {
        public static bool isPlaying = true;
        public static bool isEditor = true;
        public static bool isBatchMode = true;
        public static string unityVersion = "6000.0.0f1";
        public static string dataPath = "/project/Assets";
    }
    public static class Debug
    {
        public static Action<string> Sink = s => Console.WriteLine(s);
        public static void Log(object message) { Sink("[log] " + message); }
        public static void LogWarning(object message) { Sink("[warn] " + message); }
        public static void LogError(object message) { Sink("[ERROR] " + message); }
        public static void DrawLine(Vector3 start, Vector3 end, Color color) { }
        public static void DrawRay(Vector3 start, Vector3 dir, Color color) { }
    }
    public static class Resources
    {
        public static T Load<T>(string path) where T : Object => null;
        public static T[] LoadAll<T>(string path) where T : Object => new T[0];
    }
    public static class Random
    {
        static System.Random _r = new System.Random(12345);
        public static void InitState(int seed) { _r = new System.Random(seed); }
        public static float value => (float)_r.NextDouble();
        public static float Range(float minInclusive, float maxInclusive) => minInclusive + (maxInclusive - minInclusive) * (float)_r.NextDouble();
        public static int Range(int minInclusive, int maxExclusive) => _r.Next(minInclusive, maxExclusive);
    }

    // Старый Input Manager (в режиме «только новый» он бросает исключения — код проекта оборачивает его в #if)
    public static class Input
    {
        /// <summary>Клавиши, которые «держит» тест (в настоящем Unity этого нет).</summary>
        public static readonly HashSet<KeyCode> SimHeld = new HashSet<KeyCode>();
        /// <summary>Клавиши, нажатые в этом кадре (тест очищает после кадра).</summary>
        public static readonly HashSet<KeyCode> SimDown = new HashSet<KeyCode>();
        public static bool GetKey(KeyCode key) => SimHeld.Contains(key);
        public static bool GetKeyDown(KeyCode key) => SimDown.Contains(key);
        /// <summary>Оси, которые «двигает» тест (в настоящем Unity этого нет): имя оси → значение за кадр.</summary>
        public static readonly Dictionary<string, float> SimAxes = new Dictionary<string, float>();
        public static float GetAxis(string axisName) { float v; return SimAxes.TryGetValue(axisName, out v) ? v : 0f; }
        public static float GetAxisRaw(string axisName) => GetAxis(axisName);
        public static bool GetButtonDown(string buttonName) => false;
        public static bool GetMouseButtonDown(int button) => false;
        public static Vector2 mouseScrollDelta => Vector2.zero;
        public static Vector3 mousePosition => Vector3.zero;
    }
}

namespace UnityEngine.SceneManagement
{
    public struct Scene
    {
        public string name;
        public string path;
        public bool IsValid() => true;
        public GameObject[] GetRootGameObjects() => new GameObject[0];
    }
    public static class SceneManager
    {
        public static Scene GetActiveScene() => default(Scene);
        public static void MoveGameObjectToScene(GameObject go, Scene scene) { }
    }
}

namespace UnityEngine.Rendering
{
    public enum ShadowCastingMode { Off = 0, On = 1, TwoSided = 2, ShadowsOnly = 3 }
    public enum IndexFormat { UInt16 = 0, UInt32 = 1 }
}

namespace UnityEngine.Rendering { public enum AmbientMode { Skybox = 0, Trilight = 1, Flat = 3, Custom = 4 } }

namespace UnityEngine.Rendering { public class RenderPipelineAsset : UnityEngine.Object { } public static class GraphicsSettings { public static RenderPipelineAsset currentRenderPipeline; } }
