using System.Collections.Generic;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Палитра парка: цвет земли должен совпадать с цветом травы.
    ///
    /// Зачем отдельный файл: тайл земли («field_grass») и кустики травы
    /// задумывались порознь, и в кадре поле выглядело выгоревшим рядом с сочной
    /// травой — два разных тона в одном месте. Теперь числа живут в одном
    /// месте, их же использует шейдер травы (_ColorLow / _ColorHigh).
    ///
    /// Сам тайл земли перерисован в tools/wtg/field.py (grass_field_tex) в эту
    /// палитру, а здесь лежат значения для материалов и для проверок.
    /// </summary>
    public static class ParkGround
    {
        /// <summary>Тёмный низ травинки — тот же, что _ColorLow в шейдере травы.</summary>
        public static readonly Color GrassLow = new Color(0.16f, 0.28f, 0.09f, 1f);

        /// <summary>Светлый кончик — тот же, что _ColorHigh в шейдере травы.</summary>
        public static readonly Color GrassHigh = new Color(0.55f, 0.78f, 0.28f, 1f);

        /// <summary>Средний тон травы (то, что видно в кадре на ковре).</summary>
        public static Color GrassMid => Color.Lerp(GrassLow, GrassHigh, 0.5f);

        /// <summary>Тон земли: чуть темнее травы, чтобы кустики читались на ней.</summary>
        public static Color GroundColor => Color.Lerp(GrassLow, GrassHigh, 0.42f) * 0.92f;

        /// <summary>Тон грунтовки (дороги): земля, выгоревшая на солнце.</summary>
        public static Color TrackColor => Color.Lerp(GroundColor, new Color(0.62f, 0.54f, 0.38f), 0.55f);

        /// <summary>Полуширина полотна дороги, м (как в field.json: 2.6).</summary>
        public const float RoadHalfWidth = 2.6f;

        /// <summary>Радиус ровной площадки под ВЭУ, м (плита + откос).</summary>
        public const float PadRadius = 15.0f;

        /// <summary>
        /// Насколько точка занята дорогой или площадкой: 0 — чистая трава,
        /// 1 — полотно/бетон. Используется GrassInstancer, чтобы трава не
        /// прорастала сквозь дорогу и плиту под турбиной.
        /// </summary>
        /// <param name="roads">Полилинии дорог из field.json (x, z в метрах).</param>
        /// <param name="pads">Площадки ВЭУ: x, z, y.</param>
        public static float RoadMask(float x, float z, List<Vector2[]> roads, Vector3[] pads)
        {
            float mask = 0f;

            if (roads != null)
            {
                for (int i = 0; i < roads.Count; i++)
                {
                    var line = roads[i];
                    if (line == null || line.Length < 2) continue;
                    for (int k = 0; k < line.Length - 1; k++)
                    {
                        float d = DistToSegment(x, z, line[k], line[k + 1]);
                        // 70 см мягкой кромки: у края полотна трава редеет плавно
                        float m = 1f - Mathf.SmoothStep(RoadHalfWidth - 0.2f,
                                                       RoadHalfWidth + 0.7f, d);
                        if (m > mask) mask = m;
                        if (mask >= 1f) return 1f;
                    }
                }
            }

            if (pads != null)
            {
                for (int i = 0; i < pads.Length; i++)
                {
                    float dx = x - pads[i].x, dz = z - pads[i].z;
                    float d = Mathf.Sqrt(dx * dx + dz * dz);
                    float m = 1f - Mathf.SmoothStep(PadRadius, PadRadius + 1.6f, d);
                    if (m > mask) mask = m;
                }
            }

            return mask;
        }

        /// <summary>Расстояние от точки до отрезка в плоскости XZ.</summary>
        static float DistToSegment(float px, float pz, Vector2 a, Vector2 b)
        {
            float vx = b.x - a.x, vz = b.y - a.y;
            float wx = px - a.x, wz = pz - a.y;
            float len2 = vx * vx + vz * vz;
            float t = len2 > 1e-6f ? Mathf.Clamp01((wx * vx + wz * vz) / len2) : 0f;
            float dx = wx - vx * t, dz = wz - vz * t;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
