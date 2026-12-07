using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Зона лазания по лестнице. Ставится у основания лестницы (плоскость стены).
    /// Игрок, войдя в триггер и нажав «вперёд», прилипает к лестнице и движется
    /// по её оси; по достижении верха выходит на площадку.
    ///
    /// Геометрия задаётся в мировых координатах: basePoint (низ), faceDir
    /// (направление от стены наружу), climbHeight, width.
    ///
    /// Важно: башня ВЭУ коническая, и лестница идёт по конусу. Поэтому у зоны
    /// есть topPoint — верх тетивы. Раньше лазание считалось строго по
    /// вертикали, и на наклонной лестнице игрок «уезжал» от ступеней.
    /// </summary>
    public class LadderClimbZone : MonoBehaviour
    {
        [Header("Геометрия лестницы")]
        public Vector3 basePoint;
        [Tooltip("Верх тетивы (лестница наклонная — по конусу башни)")]
        public Vector3 topPoint;
        public Vector3 faceDir = Vector3.forward;
        public float climbHeight = 20f;
        public float width = 0.5f;

        [Header("Поведение")]
        [Tooltip("Скорость подъёма, м/с")]
        public float climbSpeed = 1.9f;
        [Tooltip("Допуск по глубине (насколько близко к лестнице)")]
        public float depth = 0.65f;
        [Tooltip("Показывать подсказку HUD")]
        public string prompt = "E — взобраться";

        // Зоны в префабе хранят координаты модели: при перемещении и повороте
        // ВЭУ они должны двигаться вместе с ней. Независимые зоны остаются мировыми.
        Transform ModelRoot => transform.parent != null && transform.parent.name == "ClimbZones"
            ? transform.parent.parent : null;
        public Vector3 Base => ModelRoot != null ? ModelRoot.TransformPoint(basePoint) : basePoint;
        public Vector3 Face => ModelRoot != null ? ModelRoot.TransformDirection(faceDir).normalized : faceDir.normalized;
        public Vector3 Top
        {
            get
            {
                Vector3 localTop = topPoint.sqrMagnitude > 0.0001f ? topPoint : basePoint + Vector3.up * climbHeight;
                return ModelRoot != null ? ModelRoot.TransformPoint(localTop) : localTop;
            }
        }

        public bool Contains(Vector3 p)
        {
            Vector3 right = Vector3.Cross(Vector3.up, Face);
            // ищем ближайшую точку тетивы и смотрим расстояние от неё
            Vector3 a = Base, b = Top;
            Vector3 ab = b - a;
            float len2 = Mathf.Max(0.0001f, ab.sqrMagnitude);
            float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / len2);
            Vector3 axis = a + ab * t;
            Vector3 d = p - axis;
            float x = Vector3.Dot(d, right);
            float z = Vector3.Dot(d, Face);
            // вдоль тетивы — от низа до верха с небольшим запасом
            float along = Vector3.Dot(p - a, ab.normalized);
            bool nearTop = p.y >= b.y - 1.2f && p.y <= b.y + 1.4f;
            if (nearTop && Mathf.Abs(x) <= width * 0.5f + 0.55f && z >= -0.3f && z <= 1.65f)
                return true;
            return along >= -0.7f && along <= ab.magnitude + 0.4f &&
                   Mathf.Abs(x) <= width * 0.5f + 0.35f &&
                   z >= -0.30f && z <= depth + 0.45f;
        }

        /// <summary>Положение игрока на лестнице по высоте h.</summary>
        public Vector3 SamplePoint(float h)
        {
            Vector3 a = Base, b = Top;
            float t = Mathf.Clamp01(h / Mathf.Max(0.01f, climbHeight));
            return Vector3.Lerp(a, b, t) + Face * 0.28f;
        }

        private void OnDrawGizmosSelected()
        {
            if (Application.isPlaying) return;
            Gizmos.color = new Color(0.2f, 0.9f, 0.4f, 0.8f);
            Vector3 up = Vector3.up;
            Vector3 right = Vector3.Cross(up, Face) * width * 0.5f;
            Vector3 b0 = Base - right;
            Vector3 b1 = Base + right;
            Vector3 t0 = Top - right;
            Vector3 t1 = Top + right;
            Gizmos.DrawLine(b0, t0);
            Gizmos.DrawLine(b1, t1);
            Gizmos.DrawLine(b0, b1);
            Gizmos.DrawLine(t0, t1);
            Gizmos.DrawLine(Base, Base + Face * depth);
        }

        /// <summary>Генерирует коллайдер (не триггер) для физического «рельса».</summary>
        public BoxCollider BuildCollider()
        {
            var go = gameObject;
            var bc = go.GetComponent<BoxCollider>();
            if (bc == null) bc = go.AddComponent<BoxCollider>();
            bc.isTrigger = true;
            Vector3 up = Vector3.up;
            Vector3 ab = Top - Base;
            float len = Mathf.Max(0.1f, ab.magnitude);
            Vector3 axis = ab.normalized;
            Vector3 center = Base + ab * 0.5f + Face * (depth * 0.5f);
            go.transform.position = center;
            go.transform.rotation = Quaternion.LookRotation(Face, axis);
            bc.center = Vector3.zero;
            bc.size = new Vector3(width + 0.7f, len, depth);
            return bc;
        }
    }
}
