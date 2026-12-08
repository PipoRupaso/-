using System.Collections.Generic;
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

        /// <summary>
        /// Сила солнечного блика на металлических поверхностях (0…1).
        ///
        /// Было 1.0 — блики «выжигали» оцинковку и краску. По просьбе сила
        /// вдвое меньше; сам блик теперь ещё и белый (шейдер RetroPS1 больше
        /// не умножает его на цвет солнца).
        /// </summary>
        public const float MetalGlintStrength = 0.5f;

        public static void ConfigureMetalGlints(Renderer[] renderers) =>
            ConfigureMetalGlints(renderers, MetalGlintStrength);

        public static void ConfigureMetalGlints(Renderer[] renderers, float strength)
        {
            // ОПТИМИЗАЦИЯ: раньше блок свойств создавался и на каждый материал
            // вызывались Get/SetPropertyBlock даже там, где металла нет.
            // Теперь блок один, а одинаковые материалы обрабатываются один раз.
            var block = new MaterialPropertyBlock();
            // Ключ — сам материал: GetInstanceID в Unity 6.6 стал ошибкой компиляции (CS0619).
            var seen = new HashSet<Material>();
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
                    if (!seen.Add(mat)) continue;   // этот материал уже настроен
                    block.Clear();
                    renderer.GetPropertyBlock(block, i);
                    block.SetFloat("_MetalBloom", strength);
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
