using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Поиск объектов в сцене без устаревших API.
    ///
    /// Почему отдельный класс: Unity меняет сигнатуры поиска от версии к версии,
    /// и код начал выдавать предупреждения CS0618:
    ///   • 2022.2+  — FindObjectsByType(FindObjectsSortMode.None);
    ///   • Unity 6.4+ — этот параметр объявлен устаревшим, нужен
    ///                FindObjectsByType(FindObjectsInactive.Exclude);
    ///   • Unity 6.6+ — устарел и FindFirstObjectByType, вместо него FindAnyObjectByType;
    ///   • старее    — FindObjectsOfType().
    /// Держим версии в одном месте: в игровом коде просто зовём ParkFind.All&lt;T&gt;().
    /// </summary>
    public static class ParkFind
    {
        public static T[] All<T>() where T : Object
        {
#if UNITY_6000_4_OR_NEWER
            return Object.FindObjectsByType<T>(FindObjectsInactive.Exclude);
#elif UNITY_2022_2_OR_NEWER      // и 6000.0–6000.3: перегрузки с одним FindObjectsInactive там ещё нет
#pragma warning disable CS0618   // в 2022.2 у версии с sortMode ещё не было замены
            return Object.FindObjectsByType<T>(FindObjectsSortMode.None);
#pragma warning restore CS0618
#else
            return Object.FindObjectsOfType<T>();
#endif
        }

        public static void ConfigureMetalGlints(Renderer[] renderers)
        {
            var block = new MaterialPropertyBlock();
            foreach (var renderer in renderers)
            {
                if (renderer == null) continue;
                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    var mat = materials[i];
                    if (mat == null || !mat.HasProperty("_MetalBloom")) continue;
                    string name = mat.name.ToLowerInvariant();
                    bool metal = name.Contains("steel") || name.Contains("metal") || name.Contains("chrome")
                        || name.Contains("paint_") || name.Contains("galvan") || name.Contains("alumin");
                    if (!metal) continue;
                    block.Clear();
                    renderer.GetPropertyBlock(block, i);
                    // Половина прежней силы блика и Specular, включая уже
                    // сохранённые сцены (материалы при запуске не пересоздаём).
                    block.SetFloat("_MetalBloom", 0.5f);
                    block.SetFloat("_SpecIntensity", 0.075f);
                    renderer.SetPropertyBlock(block, i);
                }
            }
        }

        public static T First<T>() where T : Object
        {
#if UNITY_6000_6_OR_NEWER
            // в 6.6 FindFirstObjectByType объявлен устаревшим (CS0618: порядок по InstanceID уходит из движка)
            return Object.FindAnyObjectByType<T>(FindObjectsInactive.Exclude);
#elif UNITY_6000_0_OR_NEWER
            return Object.FindFirstObjectByType<T>(FindObjectsInactive.Exclude);
#elif UNITY_2022_2_OR_NEWER
            return Object.FindAnyObjectByType<T>();
#else
            return Object.FindObjectOfType<T>();
#endif
        }
    }
}
