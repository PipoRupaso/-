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
    /// </summary>
    public class LadderClimbZone : MonoBehaviour
    {
        [Header("Геометрия лестницы")]
        public Vector3 basePoint;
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

        public bool Contains(Vector3 p)
        {
            Vector3 up = Vector3.up;
            Vector3 right = Vector3.Cross(up, faceDir.normalized);
            Vector3 d = p - basePoint;
            float y = Vector3.Dot(d, up);
            float x = Vector3.Dot(d, right);
            float z = Vector3.Dot(d, faceDir.normalized);
            return y >= -0.3f && y <= climbHeight + 0.3f &&
                   Mathf.Abs(x) <= width * 0.5f + 0.35f &&
                   z >= -0.15f && z <= depth;
        }

        /// <summary>Положение игрока на лестнице по высоте h.</summary>
        public Vector3 SamplePoint(float h)
        {
            Vector3 up = Vector3.up;
            Vector3 outv = faceDir.normalized;
            return basePoint + up * Mathf.Clamp(h, 0f, climbHeight) + outv * 0.28f;
        }

        private void OnDrawGizmosSelected()
        {
            if (Application.isPlaying) return;
            Gizmos.color = new Color(0.2f, 0.9f, 0.4f, 0.8f);
            Vector3 up = Vector3.up;
            Vector3 right = Vector3.Cross(up, faceDir.normalized) * width * 0.5f;
            Vector3 b0 = basePoint - right;
            Vector3 b1 = basePoint + right;
            Vector3 t0 = b0 + up * climbHeight;
            Vector3 t1 = b1 + up * climbHeight;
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
            Vector3 right = Vector3.Cross(up, faceDir.normalized);
            Vector3 center = basePoint + up * (climbHeight * 0.5f) + faceDir.normalized * (depth * 0.5f);
            go.transform.position = center;
            go.transform.rotation = Quaternion.LookRotation(faceDir.normalized, up);
            bc.center = Vector3.zero;
            bc.size = new Vector3(width + 0.7f, climbHeight, depth);
            return bc;
        }
    }
}
