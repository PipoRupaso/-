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

        /// <summary>Верх тетивы; если не задан — строго над низом.</summary>
        public Vector3 Top => topPoint.sqrMagnitude > 0.0001f
            ? topPoint : basePoint + Vector3.up * climbHeight;

        public bool Contains(Vector3 p)
        {
            Vector3 right = Vector3.Cross(Vector3.up, faceDir.normalized);
            // ищем ближайшую точку тетивы и смотрим расстояние от неё
            Vector3 a = basePoint, b = Top;
            Vector3 ab = b - a;
            float len2 = Mathf.Max(0.0001f, ab.sqrMagnitude);
            float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / len2);
            Vector3 axis = a + ab * t;
            Vector3 d = p - axis;
            float x = Vector3.Dot(d, right);
            float z = Vector3.Dot(d, faceDir.normalized);
            // вдоль тетивы — от низа до верха с небольшим запасом
            float along = Vector3.Dot(p - a, ab.normalized);
            return along >= -0.4f && along <= ab.magnitude + 0.4f &&
                   Mathf.Abs(x) <= width * 0.5f + 0.35f &&
                   z >= -0.30f && z <= depth;
        }

        /// <summary>Положение игрока на лестнице по высоте h.</summary>
        public Vector3 SamplePoint(float h)
        {
            Vector3 a = basePoint, b = Top;
            float t = Mathf.Clamp01(h / Mathf.Max(0.01f, climbHeight));
            return Vector3.Lerp(a, b, t) + faceDir.normalized * 0.28f;
        }

        private void OnDrawGizmosSelected()
        {
            if (Application.isPlaying) return;
            Gizmos.color = new Color(0.2f, 0.9f, 0.4f, 0.8f);
            Vector3 up = Vector3.up;
            Vector3 right = Vector3.Cross(up, faceDir.normalized) * width * 0.5f;
            Vector3 b0 = basePoint - right;
            Vector3 b1 = basePoint + right;
            Vector3 t0 = Top - right;
            Vector3 t1 = Top + right;
            Gizmos.DrawLine(b0, t0);
            Gizmos.DrawLine(b1, t1);
            Gizmos.DrawLine(b0, b1);
            Gizmos.DrawLine(t0, t1);
            Gizmos.DrawLine(basePoint, basePoint + faceDir.normalized * depth);
        }

        /// <summary>Генерирует коллайдер (не триггер) для физического «рельса».</summary>
        public BoxCollider BuildCollider()
        {
            var go = gameObject;
            var bc = go.GetComponent<BoxCollider>();
            if (bc == null) bc = go.AddComponent<BoxCollider>();
            bc.isTrigger = true;
            Vector3 up = Vector3.up;
            Vector3 ab = Top - basePoint;
            float len = Mathf.Max(0.1f, ab.magnitude);
            Vector3 axis = ab.normalized;
            Vector3 center = basePoint + ab * 0.5f + faceDir.normalized * (depth * 0.5f);
            go.transform.position = center;
            go.transform.rotation = Quaternion.LookRotation(faceDir.normalized, axis);
            bc.center = Vector3.zero;
            bc.size = new Vector3(width + 0.7f, len, depth);
            return bc;
        }
    }
}
