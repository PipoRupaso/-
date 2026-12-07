using System.Collections.Generic;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>Тип покрытия под колесом.</summary>
    public enum UazSurfaceType
    {
        Default = 0,
        Concrete = 1,
        Track = 2,
        Grass = 3
    }

    /// <summary>Свойства покрытия: сцепление, сопротивление качению, «рыхлость» и неровность.</summary>
    public struct UazSurfaceParams
    {
        public string name;
        /// <summary>Множитель сцепления (1 — бетон/асфальт).</summary>
        public float grip;
        /// <summary>Коэффициент сопротивления качению.</summary>
        public float rolling;
        /// <summary>Во сколько раз «длиннее» кривая скольжения (на траве шина срывается мягче и позже).</summary>
        public float slipScale;
        /// <summary>Амплитуда мелких неровностей, м.</summary>
        public float roughness;
        /// <summary>Оставляет ли юз тёмный след.</summary>
        public bool marks;
    }

    /// <summary>
    /// Определение покрытия по коллайдеру. Рельеф «Field» — трава, «Roads» — грунтовая колея, бетонные плиты ВЭУ —
    /// бетон. Различаем по имени материала на объекте коллайдера (M_field_grass, M_field_track, M_concrete_*),
    /// результат запоминается по самому коллайдеру (не по GetInstanceID: в Unity 6.6 он устарел как ошибка) —
    /// GetComponent не вызывается каждый кадр.
    /// </summary>
    public static class UazSurfaces
    {
        static readonly Dictionary<Collider, UazSurfaceType> Cache = new Dictionary<Collider, UazSurfaceType>();
        static readonly List<Collider> Dead = new List<Collider>();

        public static UazSurfaceParams Get(UazSurfaceType t)
        {
            switch (t)
            {
                case UazSurfaceType.Concrete:
                    return new UazSurfaceParams { name = "бетон", grip = 1.00f, rolling = 0.013f, slipScale = 1.0f, roughness = 0.000f, marks = true };
                case UazSurfaceType.Track:
                    return new UazSurfaceParams { name = "грунтовка", grip = 0.88f, rolling = 0.030f, slipScale = 1.25f, roughness = 0.012f, marks = true };
                case UazSurfaceType.Grass:
                    return new UazSurfaceParams { name = "трава", grip = 0.80f, rolling = 0.050f, slipScale = 1.5f, roughness = 0.020f, marks = false };
                default:
                    return new UazSurfaceParams { name = "твёрдое", grip = 0.95f, rolling = 0.020f, slipScale = 1.1f, roughness = 0.000f, marks = true };
            }
        }

        public static UazSurfaceType Classify(Collider c)
        {
            if (c == null) return UazSurfaceType.Default;
            UazSurfaceType cached;
            if (Cache.TryGetValue(c, out cached)) return cached;
            if (Cache.Count > 512) Prune();

            UazSurfaceType result = UazSurfaceType.Default;
            string matName = "";
            var r = c.GetComponent<Renderer>();
            if (r != null && r.sharedMaterial != null) matName = r.sharedMaterial.name.ToLowerInvariant();
            string objName = c.gameObject.name.ToLowerInvariant();

            // сначала по материалу (он точнее), потом по имени объекта
            if (matName.Contains("concrete") || matName.Contains("apron")) result = UazSurfaceType.Concrete;
            else if (matName.Contains("track") || matName.Contains("road")) result = UazSurfaceType.Track;
            else if (matName.Contains("grass")) result = UazSurfaceType.Grass;
            else if (objName == "roads" || objName.Contains("road")) result = UazSurfaceType.Track;
            else if (objName == "field") result = UazSurfaceType.Grass;
            else if (objName.Contains("concrete") || objName.Contains("foundation") || objName.Contains("apron")) result = UazSurfaceType.Concrete;
            Cache[c] = result;
            return result;
        }

        /// <summary>Выкидывает из кэша уничтоженные коллайдеры (смена сцены, удалённые объекты).</summary>
        static void Prune()
        {
            Dead.Clear();
            foreach (var kv in Cache)
                if (kv.Key == null) Dead.Add(kv.Key);
            for (int i = 0; i < Dead.Count; i++) Cache.Remove(Dead[i]);
            Dead.Clear();
        }

        public static void ClearCache() { Cache.Clear(); }

        /// <summary>
        /// У меша дорог «Roads» в сцене нет коллайдера: колесо проваливается сквозь полотно на его 8 см и
        /// стоит ниже видимой дороги. Добавляем MeshCollider в рантайме (сцена на диске не меняется).
        /// </summary>
        public static void EnsureRoadColliders()
        {
            var roads = GameObject.Find("Roads");
            if (roads == null) return;
            if (roads.GetComponent<Collider>() != null) return;
            var mf = roads.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return;
            var mc = roads.AddComponent<MeshCollider>();
            mc.sharedMesh = mf.sharedMesh;
        }

        /// <summary>Быстрый детерминированный «шум» для неровностей: гладкая функция координат.</summary>
        public static float Bumps(float x, float z)
        {
            float a = Mathf.Sin(x * 1.7f + 0.9f) * Mathf.Sin(z * 1.3f + 2.1f);
            float b = Mathf.Sin(x * 4.1f + z * 3.3f + 0.4f);
            float c = Mathf.Sin(x * 9.3f - z * 7.7f + 1.7f);
            return a * 0.5f + b * 0.3f + c * 0.2f;
        }
    }
}
