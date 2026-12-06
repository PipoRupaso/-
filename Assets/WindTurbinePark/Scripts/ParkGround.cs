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

        /// <summary>
        /// Быстрая проверка «точка на полотне или на плите» через сетку.
        ///
        /// Зачем отдельный класс: наивная проверка RoadMask перебирает ВСЕ
        /// сегменты дорог. У нас 1038 сегментов, а травинок в поле зрения
        /// около 120 000 — это 126 МИЛЛИОНОВ операций на одну пересборку.
        /// Именно из-за этого игра провисала на границе ячеек. Здесь сегменты
        /// заранее разложены по клеткам 32 м, поэтому на травинку смотрим
        /// 1–2 клетки и несколько сегментов в них.
        ///
        /// Класс плоский (struct) специально: никаких аллокаций в рантайме,
        /// кроме самого массива при построении.
        /// </summary>
        public struct RoadGrid
        {
            const float Cell = 32f;
            const float PadCell = 8f;
            const int LineStride = 100000;

            float _ox, _oz;        // левый нижний угол сетки
            int _w, _h;
            int[] _start;          // смещение клетки в массиве _items (длина +1)
            int[] _items;          // коды сегментов подряд по клеткам
            bool _ready;

            public bool Ready => _ready;

            public static RoadGrid Build(List<Vector2[]> roads)
            {
                var g = new RoadGrid { _ready = false };
                if (roads == null || roads.Count == 0) return g;

                float minX = float.MaxValue, minZ = float.MaxValue;
                float maxX = float.MinValue, maxZ = float.MinValue;
                int total = 0;
                for (int i = 0; i < roads.Count; i++)
                {
                    var line = roads[i];
                    if (line == null) continue;
                    for (int k = 0; k < line.Length; k++)
                    {
                        float x = line[k].x, z = line[k].y;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (z < minZ) minZ = z;
                        if (z > maxZ) maxZ = z;
                    }
                    if (line.Length > 1) total += line.Length - 1;
                }
                if (total == 0) return g;

                const float pad = 24f;
                g._ox = minX - pad;
                g._oz = minZ - pad;
                g._w = Mathf.Max(1, Mathf.CeilToInt((maxX + pad - g._ox) / Cell));
                g._h = Mathf.Max(1, Mathf.CeilToInt((maxZ + pad - g._oz) / Cell));

                // проход 1: сколько сегментов накрывает каждую клетку
                var counts = new int[g._w * g._h];
                for (int i = 0; i < roads.Count; i++)
                {
                    var line = roads[i];
                    if (line == null) continue;
                    for (int k = 0; k < line.Length - 1; k++)
                        g.CellsOf(line[k], line[k + 1], (cell) => counts[cell]++);
                }
                // префиксные суммы
                g._start = new int[counts.Length + 1];
                for (int c = 0; c < counts.Length; c++)
                    g._start[c + 1] = g._start[c] + counts[c];
                g._items = new int[g._start[counts.Length]];

                // проход 2: раскладываем коды сегментов (line * LineStride + k)
                var fill = new int[counts.Length];
                for (int i = 0; i < roads.Count; i++)
                {
                    var line = roads[i];
                    if (line == null) continue;
                    for (int k = 0; k < line.Length - 1; k++)
                    {
                        int code = i * LineStride + k;
                        g.CellsOf(line[k], line[k + 1], (cell) =>
                        {
                            int at = g._start[cell] + fill[cell]++;
                            if (at >= 0 && at < g._items.Length) g._items[at] = code;
                        });
                    }
                }
                g._ready = true;
                return g;
            }

            /// <summary>Точка на полотне (ближе полуширины + запас)?</summary>
            public bool OnRoad(float x, float z, List<Vector2[]> roads)
            {
                if (!_ready || roads == null) return false;
                int cx = Mathf.FloorToInt((x - _ox) / Cell);
                int cz = Mathf.FloorToInt((z - _oz) / Cell);
                if (cx < 0 || cz < 0 || cx >= _w || cz >= _h) return false;
                int cell = cz * _w + cx;
                int from = _start[cell], to = _start[cell + 1];
                float lim = RoadHalfWidth + 0.5f;
                float lim2 = lim * lim;
                for (int i = from; i < to; i++)
                {
                    int code = _items[i];
                    int li = code / LineStride, k = code - li * LineStride;
                    if (li < 0 || li >= roads.Count) continue;
                    var line = roads[li];
                    if (line == null || k < 0 || k + 1 >= line.Length) continue;
                    if (Dist2ToSegment(x, z, line[k], line[k + 1]) <= lim2) return true;
                }
                return false;
            }

            /// <summary>Обход клеток сетки, которые накрывает отрезок (+запас).</summary>
            void CellsOf(Vector2 a, Vector2 b, System.Action<int> action)
            {
                float minX = Mathf.Min(a.x, b.x) - PadCell;
                float maxX = Mathf.Max(a.x, b.x) + PadCell;
                float minZ = Mathf.Min(a.y, b.y) - PadCell;
                float maxZ = Mathf.Max(a.y, b.y) + PadCell;
                int x0 = Mathf.Clamp(Mathf.FloorToInt((minX - _ox) / Cell), 0, _w - 1);
                int x1 = Mathf.Clamp(Mathf.FloorToInt((maxX - _ox) / Cell), 0, _w - 1);
                int z0 = Mathf.Clamp(Mathf.FloorToInt((minZ - _oz) / Cell), 0, _h - 1);
                int z1 = Mathf.Clamp(Mathf.FloorToInt((maxZ - _oz) / Cell), 0, _h - 1);
                for (int cz = z0; cz <= z1; cz++)
                    for (int cx = x0; cx <= x1; cx++)
                        action(cz * _w + cx);
            }
        }

        /// <summary>Квадрат расстояния от точки до отрезка (без корня — быстрее).</summary>
        public static float Dist2ToSegment(float px, float pz, Vector2 a, Vector2 b)
        {
            float vx = b.x - a.x, vz = b.y - a.y;
            float wx = px - a.x, wz = pz - a.y;
            float len2 = vx * vx + vz * vz;
            float t = len2 > 1e-6f ? Mathf.Clamp01((wx * vx + wz * vz) / len2) : 0f;
            float dx = wx - vx * t, dz = wz - vz * t;
            return dx * dx + dz * dz;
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
