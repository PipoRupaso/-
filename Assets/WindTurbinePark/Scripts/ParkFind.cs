using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Поиск объектов в сцене без устаревших API.
    ///
    /// Почему отдельный класс: Unity меняет сигнатуры поиска от версии к версии,
    /// и код начал выдавать предупреждения CS0618:
    ///   • 2022.2+  — FindObjectsByType(FindObjectsSortMode.None);
    ///   • Unity 6  — этот параметр объявлен устаревшим, нужен
    ///                FindObjectsByType(FindObjectsInactive.Exclude);
    ///   • старее    — FindObjectsOfType().
    /// Держим версии в одном месте: в игровом коде просто зовём ParkFind.All&lt;T&gt;().
    /// </summary>
    public static class ParkFind
    {
        public static T[] All<T>() where T : Object
        {
#if UNITY_6000_0_OR_NEWER
            return Object.FindObjectsByType<T>(FindObjectsInactive.Exclude);
#elif UNITY_2022_2_OR_NEWER
#pragma warning disable CS0618   // в 2022.2 у версии с sortMode ещё не было замены
            return Object.FindObjectsByType<T>(FindObjectsSortMode.None);
#pragma warning restore CS0618
#else
            return Object.FindObjectsOfType<T>();
#endif
        }

        public static T First<T>() where T : Object
        {
#if UNITY_6000_0_OR_NEWER
            return Object.FindFirstObjectByType<T>(FindObjectsInactive.Exclude);
#elif UNITY_2022_2_OR_NEWER
            return Object.FindAnyObjectByType<T>();
#else
            return Object.FindObjectOfType<T>();
#endif
        }
    }
}
