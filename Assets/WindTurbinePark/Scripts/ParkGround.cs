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
        ///
        /// ВАЖНО: Mathf.SmoothStep(from, to, t) в Unity — это интерполяция между
        /// from и to (а не GLSL-smoothstep(e0, e1, x)). Раньше здесь стояло
        /// Mathf.SmoothStep(край0, край1, d): аргумент d упирался в 1, результат
        /// всегда был «край1», маска выходила отрицательной — и трава росла прямо
        /// на дорогах и площадках. Теперь — собственный Smooth01.
        /// </summary>
        /// <param name="roads">Полилинии дорог из field.json (x, z в метрах).</param>
        /// <param name="pads">Площадки ВЭУ: (x, высота, z) — как в GrassInstancer.pads.</param>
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
                        float m = SegmentMask(x, z, line[k].x, line[k].y, line[k + 1].x, line[k + 1].y);
                        if (m > mask) mask = m;
                        if (mask >= 1f) return 1f;
                    }
                }
            }

            if (pads != null)
            {
                for (int i = 0; i < pads.Length; i++)
                {
                    float m = PadMask(x, z, pads[i].x, pads[i].z);
                    if (m > mask) mask = m;
                }
            }

            return mask;
        }

        /// <summary>Гладкая ступенька 0…1 между краями e0 и e1 (как smoothstep в HLSL).</summary>
        public static float Smooth01(float e0, float e1, float x)
        {
            float t = Mathf.Clamp01((x - e0) / (e1 - e0));
            return t * t * (3f - 2f * t);
        }

        /// <summary>Маска одного отрезка дороги: 1 на полотне, 0 дальше 70 см от кромки (мягкий край).</summary>
        public static float SegmentMask(float x, float z, float ax, float az, float bx, float bz)
        {
            float d = DistToSegment(x, z, ax, az, bx, bz);
            return 1f - Smooth01(RoadHalfWidth - 0.2f, RoadHalfWidth + 0.7f, d);
        }

        /// <summary>Маска круглой площадки с центром (cx, cz).</summary>
        public static float PadMask(float x, float z, float cx, float cz)
        {
            float dx = x - cx, dz = z - cz;
            float d = Mathf.Sqrt(dx * dx + dz * dz);
            return 1f - Smooth01(PadRadius, PadRadius + 1.6f, d);
        }

        /// <summary>Дальше этого расстояния от оси дороги маска гарантированно равна нулю.</summary>
        public const float RoadReach = 3.31f;

        /// <summary>Дальше этого расстояния от центра площадки маска гарантированно равна нулю.</summary>
        public const float PadReach = 16.61f;

        /// <summary>Расстояние от точки до отрезка в плоскости XZ.</summary>
        public static float DistToSegment(float px, float pz, float ax, float az, float bx, float bz)
        {
            float vx = bx - ax, vz = bz - az;
            float wx = px - ax, wz = pz - az;
            float len2 = vx * vx + vz * vz;
            float t = len2 > 1e-6f ? Mathf.Clamp01((wx * vx + wz * vz) / len2) : 0f;
            float dx = wx - vx * t, dz = wz - vz * t;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
