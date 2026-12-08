using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Параметры травы, от которых зависит СОДЕРЖИМОЕ ячеек (копия полей GrassInstancer).
    /// Изменились — кэш сбрасывается и набирается заново.
    /// </summary>
    public struct GrassParams
    {
        public float closeDensity;
        public float density;
        public float midDensity;
        public float farDensity;
        /// <summary>Самая дальняя ступень: совсем редкие кустики, но поле не кончается.</summary>
        public float edgeDensity;
        public float closeDistance;
        public float nearDistance;
        public float midDistance;
        /// <summary>Радиус дальнего кольца; дальше — только редкий край до viewDistance.</summary>
        public float farDistance;
        public float viewDistance;
        public float cellSize;
        public int maxInstances;
        public Vector3 bladeSize;
        public float heightVariation;
        public float widthVariation;
        public bool hasFlowers;
        public float flowerShare;
        public float flowerHeight;
        public bool cutRoads;

        public bool Same(GrassParams o)
        {
            return closeDensity == o.closeDensity && density == o.density && midDensity == o.midDensity
                && farDensity == o.farDensity && edgeDensity == o.edgeDensity
                && closeDistance == o.closeDistance && nearDistance == o.nearDistance
                && midDistance == o.midDistance && farDistance == o.farDistance
                && viewDistance == o.viewDistance && cellSize == o.cellSize
                && maxInstances == o.maxInstances && bladeSize == o.bladeSize
                && heightVariation == o.heightVariation && widthVariation == o.widthVariation
                && hasFlowers == o.hasFlowers && flowerShare == o.flowerShare && flowerHeight == o.flowerHeight
                && cutRoads == o.cutRoads;
        }
    }

    /// <summary>
    /// Кэш травы по ячейкам поля: ничего не пересоздаётся целиком, дорогое — только по мере надобности и с бюджетом.
    ///
    /// Раньше при переходе игрока в соседнюю ячейку 12 м трава пересчитывалась ВСЯ за один кадр (около 130 тысяч кустиков:
    /// девять синусов на кустик и перебор всех ~1000 отрезков дорог) — отсюда лаг на границе ячейки.
    ///
    /// Теперь:
    ///  • у каждой ячейки поля есть свой готовый набор кустиков (массив float4 × 2 на кустик). Содержимое ячейки зависит
    ///    только от её координат и от кольца плотности (расстояние до игрока: 60 / 16 / 5 / 1 шт/м²), поэтому при шаге
    ///    игрока в соседнюю ячейку неизменными остаются большинство ячеек — их никто не трогает;
    ///  • недостающие ячейки (новая лента у дальнего края круга) и ячейки, у которых сменилось кольцо, ставятся в очередь
    ///    заданий — ближайшие первыми — и считаются кусками по ~200 кустиков, пока не выйдет бюджет времени кадра;
    ///  • ячейка со сменой кольца показывает старый набор, пока не готов новый (подмена одним присваиванием, без мигания);
    ///    совсем новая — «проявляется» по мере генерации, ближние ячейки раньше дальних;
    ///  • дороги индексируются по крупным ячейкам, а ближайшие маски сохраняются с ячейкой травы;
    ///  • дрожание у границы ячейки ничего не пересчитывает (гистерезис 10% размера ячейки).
    ///
    /// Класс не знает про GPU: он только считает данные. Рисует их GrassInstancer, копируя видимые ячейки в буфер.
    /// </summary>
    public sealed class GrassCells
    {
        public sealed class Cell
        {
            public int cx, cz;              // индексы ячейки в мире
            public float x, z;              // центр, м
            public float groundY;           // высота земли в центре (нужна куллингу)
            public float dist;              // расстояние до игрока на момент последнего плана, м
            public Vector4[] data;          // 2 float4 на кустик: (x, y, z, высота·8+вариант), (поворот, фаза, ярус, ширина)
            public int count;               // сколько кустиков уже можно показывать
            public float shown;             // сколько из них уже «проявилось» (плавное появление)
            public int code = -1;           // код кольца, под который заполнены данные (-1 — пусто)
            public bool complete;           // набор доделан
            internal Job job;               // активное задание (или null)
            internal int stamp;
            internal bool maskReady;
            internal float[] roadSegments, nearbyPads;
        }

        internal sealed class Job
        {
            public Cell cell;
            public int code;
            public Vector4[] buf;
            public int total;               // сколько кустиков «по плотности» надо проверить
            public int next;                // следующий номер кустика
            public int n;                   // записано в buf
            public bool direct;             // buf уже виден (ячейка была пустой), счётчик показа растёт по ходу
            public bool prepared;
            public float[] segs;            // отрезки дорог рядом с ячейкой: x0 z0 x1 z1 …
            public int segCount;
            public float[] pads;            // площадки рядом с ячейкой: x z …
            public int padCount;
            public float prio;              // чем меньше, тем раньше считается
        }

        /// <summary>Сколько кустиков считается за один заход (потом проверяем часы).</summary>
        public const int Slice = 192;

        GrassParams _p;
        bool _hasParams;
        Func<float, float, float> _height;
        List<Vector2[]> _roads;
        Vector3[] _pads;

        readonly Dictionary<long, Cell> _cells = new Dictionary<long, Cell>();
        readonly List<Cell> _order = new List<Cell>();
        readonly List<Job> _queue = new List<Job>();       // по убыванию prio: ближайшее задание — последнее
        readonly List<long> _drop = new List<long>();
        readonly List<float> _tmp = new List<float>();
        // Пространственный индекс дорожных сегментов: отбор соседей не перебирает всю карту при каждом чанке.
        const float RoadBucketSize = 64f;
        readonly Dictionary<long, List<int>> _roadBuckets = new Dictionary<long, List<int>>();
        readonly List<Vector4> _roadSegments = new List<Vector4>();
        readonly List<int> _wideRoads = new List<int>();
        int[] _roadSeen = new int[0];
        int _roadStamp;
        /// <summary>Пул массивов по ступеням: 0…4 (см. CodeOf). Размер ступени — её ёмкость ячейки.</summary>
        readonly Stack<Vector4[]>[] _pool = { new Stack<Vector4[]>(), new Stack<Vector4[]>(), new Stack<Vector4[]>(),
                                              new Stack<Vector4[]>(), new Stack<Vector4[]>() };
        static readonly Comparison<Job> ByPrioDesc = (a, b) => b.prio.CompareTo(a.prio);

        Vector2Int _cell = new Vector2Int(int.MinValue, int.MinValue);
        /// <summary>Куда едем/идём (единичный вектор в XZ) — чтобы досчитывать траву ВПЕРЕДИ.</summary>
        Vector2 _heading;
        Vector3 _prevFocus;
        bool _hasPrevFocus;
        Vector3 _focus;
        bool _planned;
        int _stamp;

        /// <summary>Ячейки в порядке обхода от игрока наружу (так их и копирует рисующий код: дальние отрезаются бюджетом первыми).</summary>
        public List<Cell> Order { get { return _order; } }
        /// <summary>Сколько заданий ещё в очереди.</summary>
        public int Pending { get { return _queue.Count; } }
        /// <summary>Сколько раз план ячеек пересобирался (шаг игрока в другую ячейку).</summary>
        public int Replans { get; private set; }
        /// <summary>Сколько кустиков посчитано за последний вызов Tick.</summary>
        public int Produced { get; private set; }
        /// <summary>Сколько ячеек лежит в кэше.</summary>
        public int CachedCells { get { return _cells.Count; } }
        /// <summary>true — самое срочное задание: у ног игрока ещё пусто (ближняя ячейка без кустиков). Тогда бюджет можно расширить.</summary>
        public bool UrgentPending
        {
            get
            {
                if (_queue.Count == 0) return false;
                Job j = _queue[_queue.Count - 1];
                return j.direct && j.cell.dist < _p.nearDistance + _p.cellSize;
            }
        }
        /// <summary>Ячейка игрока, по которой построен текущий план.</summary>
        public Vector2Int PlanCell { get { return _cell; } }

        // ------------------------------------------------------------------ настройка
        public void Configure(GrassParams p, Func<float, float, float> heightAt, List<Vector2[]> roads, Vector3[] pads)
        {
            bool roadsChanged = !_hasParams || !ReferenceEquals(roads, _roads);
            bool changed = !_hasParams || !_p.Same(p) || roadsChanged || !ReferenceEquals(pads, _pads);
            if (roadsChanged) IndexRoads(roads);
            _p = p;
            _hasParams = true;
            _height = heightAt;
            _roads = roads;
            _pads = pads;
            if (changed) Clear();
        }

        void IndexRoads(List<Vector2[]> roads)
        {
            _roadBuckets.Clear(); _roadSegments.Clear(); _wideRoads.Clear();
            if (roads != null)
            {
                foreach (Vector2[] line in roads)
                {
                    if (line == null) continue;
                    for (int i = 0; i + 1 < line.Length; i++)
                    {
                        Vector2 a = line[i], b = line[i + 1];
                        int id = _roadSegments.Count;
                        _roadSegments.Add(new Vector4(a.x, a.y, b.x, b.y));
                        int x0 = Mathf.FloorToInt(Mathf.Min(a.x, b.x) / RoadBucketSize);
                        int x1 = Mathf.FloorToInt(Mathf.Max(a.x, b.x) / RoadBucketSize);
                        int z0 = Mathf.FloorToInt(Mathf.Min(a.y, b.y) / RoadBucketSize);
                        int z1 = Mathf.FloorToInt(Mathf.Max(a.y, b.y) / RoadBucketSize);
                        if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > 256) { _wideRoads.Add(id); continue; }
                        for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++)
                        {
                            long key = KeyOf(x, z);
                            List<int> bucket;
                            if (!_roadBuckets.TryGetValue(key, out bucket))
                            { bucket = new List<int>(); _roadBuckets.Add(key, bucket); }
                            bucket.Add(id);
                        }
                    }
                }
            }
            _roadSeen = new int[_roadSegments.Count];
            _roadStamp = 0;
        }

        void AddRoadCandidate(int id, float x0, float z0, float x1, float z1)
        {
            if (_roadSeen[id] == _roadStamp) return;
            _roadSeen[id] = _roadStamp;
            Vector4 s = _roadSegments[id];
            if (Mathf.Max(s.x, s.z) < x0 || Mathf.Min(s.x, s.z) > x1 ||
                Mathf.Max(s.y, s.w) < z0 || Mathf.Min(s.y, s.w) > z1) return;
            _tmp.Add(s.x); _tmp.Add(s.y); _tmp.Add(s.z); _tmp.Add(s.w);
        }

        /// <summary>Выбросить кэш: трава наберётся заново в пределах бюджета каждого кадра.</summary>
        public void Clear()
        {
            foreach (KeyValuePair<long, Cell> kv in _cells)
            {
                Cell c = kv.Value;
                if (c.job != null && c.job.buf != c.data) Put(c.job.buf);
                Put(c.data);
                c.job = null;
                c.data = null;
            }
            _cells.Clear();
            _order.Clear();
            _queue.Clear();
            _planned = false;
            _cell = new Vector2Int(int.MinValue, int.MinValue);
        }

        // ------------------------------------------------------------------ каждый кадр
        /// <param name="focus">где игрок</param>
        /// <param name="budgetMs">сколько миллисекунд можно потратить на генерацию (меньше нуля — без ограничения)</param>
        /// <param name="maxItems">и сколько кустиков не больше (для тестов; int.MaxValue — без ограничения)</param>
        public void Tick(Vector3 focus, float budgetMs, int maxItems)
        {
            Produced = 0;
            if (!_hasParams || _p.cellSize < 0.5f) return;
            // Направление движения: сглаживаем, чтобы поворот руля не дёргал очередь.
            if (_hasPrevFocus)
            {
                Vector2 d = new Vector2(focus.x - _prevFocus.x, focus.z - _prevFocus.z);
                float len = d.magnitude;
                if (len > 0.01f)                      // мельче 1 см за кадр — это дрожь, не движение
                {
                    d /= len;
                    _heading = Vector2.Lerp(_heading, d, 0.25f);
                    if (_heading.sqrMagnitude > 1e-4f) _heading = _heading.normalized;
                }
            }
            _prevFocus = focus;
            _hasPrevFocus = true;

            Vector2Int c = CellOf(focus);
            if (!_planned) Replan(c, focus);
            else if (c != _cell && ShouldMove(c, focus)) Replan(c, focus);

            // Даже первый кадр и повторная сборка соблюдают бюджет: иначе до 130 тысяч
            // кустиков и дорогие маски создают заметную остановку сразу после Play.
            Produced = Generate(budgetMs, maxItems);
        }

        Vector2Int CellOf(Vector3 p)
        {
            return new Vector2Int(Mathf.FloorToInt(p.x / _p.cellSize), Mathf.FloorToInt(p.z / _p.cellSize));
        }

        /// <summary>
        /// Переезжаем в соседнюю ячейку, когда зашли в неё на 25% размера (или телепортировались).
        ///
        /// БЫЛО 10%: гистерезис считался как |focus − центр НОВОЙ ячейки| ≤ 0,4·size.
        /// Но focus и так лежит в новой ячейке, то есть отклонение от её центра
        /// никогда не больше 0,5·size — условие выполнялось сразу же. Гистерезиса
        /// не было вовсе: при езде 24 м/с план пересобирался каждые 0,5 с, каждый
        /// раз заново резервируя все ячейки впереди, в том числе уже посчитанные
        /// (при смене кольца у них менялся code и сбрасывались задания).
        /// Это и была вторая половина причины «трава не успевает».
        /// </summary>
        bool ShouldMove(Vector2Int c, Vector3 focus)
        {
            if (Mathf.Abs(c.x - _cell.x) > 1 || Mathf.Abs(c.y - _cell.y) > 1) return true;
            float size = _p.cellSize;
            // Зашли на 38% (было 10% — гистерезиса не было вовсе, см. выше).
            // Порог подобран по замеру: на 88 км/ч видимая часть поля должна
            // заполняться быстрее 1,5 с, иначе на экране тёмные пятна.
            float lim = size * 0.38f;
            bool okX = c.x == _cell.x || Mathf.Abs(focus.x - (c.x + 0.5f) * size) <= lim;
            bool okZ = c.y == _cell.y || Mathf.Abs(focus.z - (c.y + 0.5f) * size) <= lim;
            return okX && okZ;
        }

        // ------------------------------------------------------------------ план ячеек
        float Density(int code)
        {
            switch (code & 7)
            {
                case 0: return _p.closeDensity;
                case 1: return _p.density;
                case 2: return _p.midDensity;
                case 3: return _p.farDensity;
                default: return _p.edgeDensity;
            }
        }

        int Capacity(int code)
        {
            return Mathf.RoundToInt(_p.cellSize * _p.cellSize * Density(code));
        }

        /// <summary>
        /// Код ступени ячейки: младшие три бита — кольцо плотности
        /// 0 (60 шт/м² у ног) … 4 (edgeDensity, самый край поля).
        /// Ступень старше 3 НЕ добавляет памяти: за ярус отрисовки отвечает
        /// доля i/(ширина ячейки) в m1.z, а она считается всегда.
        /// </summary>
        int CodeOf(float dist)
        {
            float d = dist;
            if (d < _p.closeDistance) return 0;
            if (d < _p.nearDistance) return 1;
            if (d < _p.midDistance) return 2;
            if (d < _p.farDistance) return 3;
            return 4;
        }

        void Replan(Vector2Int c, Vector3 focus)
        {
            _cell = c;
            _focus = focus;
            _planned = true;
            Replans++;
            _stamp++;
            _order.Clear();

            float size = _p.cellSize;
            int cells = Mathf.CeilToInt(_p.viewDistance / size) + 1;
            int rings = cells + 1;
            int planned = 0;
            // ячейки собираем КВАДРАТНЫМИ кольцами от игрока (как и раньше): дальние отсекаются бюджетом отрисовки первыми
            for (int ring = 0; ring <= rings; ring++)
            {
                for (int dz = -ring; dz <= ring; dz++)
                {
                    for (int dx = -ring; dx <= ring; dx++)
                    {
                        if (ring > 0 && Mathf.Abs(dx) != ring && Mathf.Abs(dz) != ring) continue;
                        int cx = c.x + dx, cz = c.y + dz;
                        float centerX = (cx + 0.5f) * size;
                        float centerZ = (cz + 0.5f) * size;
                        float ddx = centerX - focus.x, ddz = centerZ - focus.z;
                        float dist = Mathf.Sqrt(ddx * ddx + ddz * ddz);
                        if (dist > _p.viewDistance + size * 0.5f) continue;

                        int code = CodeOf(dist);
                        int cap = Capacity(code);
                        if (cap <= 0) continue;
                        if (planned + cap > _p.maxInstances) continue;
                        planned += cap;

                        Cell cell = GetOrAdd(cx, cz, centerX, centerZ);
                        cell.stamp = _stamp;
                        cell.dist = dist;
                        _order.Add(cell);
                        Want(cell, code);
                    }
                }
            }

            // ячейки, которые вышли из круга, — в пул
            _drop.Clear();
            foreach (KeyValuePair<long, Cell> kv in _cells)
                if (kv.Value.stamp != _stamp) _drop.Add(kv.Key);
            for (int i = 0; i < _drop.Count; i++)
            {
                Cell gone = _cells[_drop[i]];
                CancelJob(gone);
                Put(gone.data);
                gone.data = null;
                gone.count = 0;
                _cells.Remove(_drop[i]);
            }

            // Очередь: сначала то, что вот-вот попадёт в кадр, потом остальное.
            //
            // Раньше приоритет был просто «расстояние»: на 88 км/ч машина за
            // секунду проходит 24 м, и пустые ячейки ВПЕРЕДИ (их ещё нет в
            // кадре, но они появятся через полсекунды) стояли в очереди позади
            // дальних. Трава догоняла только через несколько секунд, а на экране
            // это тёмные пятна по границам ячеек.
            //
            // Теперь к расстоянию добавляется штраф за «не в ту сторону»: ячейка
            // под колёсами и прямо по ходу — раньше дальней той же дистанции.
            Vector2 heading = _heading;
            bool moving = heading.sqrMagnitude > 1e-4f;
            _queue.Clear();
            for (int i = 0; i < _order.Count; i++)
            {
                Job j = _order[i].job;
                if (j == null) continue;
                Cell cell = _order[i];
                float prio = cell.dist + (j.direct ? 0f : 60f);
                if (moving)
                {
                    float dx = cell.x - _focus.x, dz = cell.z - _focus.z;
                    float len = Mathf.Sqrt(dx * dx + dz * dz);
                    if (len > 0.01f)
                    {
                        // +1 впереди, −1 позади; штраф до 45 м, чтобы порядок
                        // всё равно задавало расстояние, а не направление
                        float ahead = (dx * heading.x + dz * heading.y) / len;
                        prio -= ahead * 45f;
                    }
                }
                j.prio = prio;
                _queue.Add(j);
            }
            _queue.Sort(ByPrioDesc);
        }

        static long KeyOf(int cx, int cz)
        {
            return ((long)cx << 32) ^ (long)(uint)cz;
        }

        Cell GetOrAdd(int cx, int cz, float centerX, float centerZ)
        {
            long key = KeyOf(cx, cz);
            Cell cell;
            if (_cells.TryGetValue(key, out cell)) return cell;
            cell = new Cell();
            cell.cx = cx;
            cell.cz = cz;
            cell.x = centerX;
            cell.z = centerZ;
            cell.groundY = _height != null ? _height(centerX, centerZ) : 0f;
            _cells.Add(key, cell);
            return cell;
        }

        /// <summary>Ячейка должна быть заполнена под кольцо code: ничего не делать, продолжить, либо поставить новое задание.</summary>
        void Want(Cell cell, int code)
        {
            if (cell.job != null)
            {
                if (cell.job.code == code) return;
                CancelJob(cell);
            }
            if (cell.code == code && cell.complete) return;

            // ПЕРЕХОД В БОЛЕЕ РЕДКОЕ КОЛЬЦО НЕ ПЕРЕСОБИРАЕМ.
            //
            // Машина едет, и кольца вокруг неё съезжают: ячейка, что была в
            // «среднем», оказывается в «дальнем» и ей нужно МЕНЬШЕ травы.
            // Раньше на каждую такую ячейку ставилось задание и заново
            // считалось всё содержимое — на 88 км/ч это тысячи кустиков
            // за кадр впустую. А трава всё равно не станет лишней: шейдер
            // прячет кустики по рангу (lodFade), сравнивая ранг с плотностью,
            // разрешённой на этой дистанции, — лишние просто не рисуются.
            //
            // Поэтому пересобираем только когда нужно БОЛЬШЕ, чем есть.
            if (cell.complete && cell.data != null && Capacity(code) <= cell.count)
            {
                cell.code = code;          // книжный учёт: кольцо новое, данные те же
                return;
            }

            var j = new Job();
            j.cell = cell;
            j.code = code;
            j.total = Capacity(code);
            // Выделение больших массивов откладываем до бюджетируемого Generate,
            // а не делаем десятки аллокаций при пересечении границы.
            j.direct = cell.data == null;
            cell.job = j;
        }

        void CancelJob(Cell cell)
        {
            Job j = cell.job;
            if (j == null) return;
            cell.job = null;
            if (j.direct)
            {
                // частично заполненный набор показывать нельзя: он не тот, что нужен
                cell.data = null;
                cell.count = 0;
                cell.code = -1;
                cell.complete = false;
            }
            Put(j.buf);
        }

        // ------------------------------------------------------------------ генерация
        /// <summary>Посчитать кусок очереди: до budgetMs миллисекунд и не больше maxItems кустиков. Возвращает, сколько кустиков проверено.</summary>
        public int Generate(float budgetMs, int maxItems)
        {
            int produced = 0;
            long t0 = Stopwatch.GetTimestamp();
            long limit = budgetMs < 0f ? long.MaxValue : (long)(budgetMs * 0.001 * Stopwatch.Frequency);
            while (_queue.Count > 0 && produced < maxItems)
            {
                Job j = _queue[_queue.Count - 1];
                int slice = Mathf.Min(Slice, maxItems - produced);
                produced += Step(j, slice);
                if (j.next >= j.total)
                {
                    Commit(j);
                    _queue.RemoveAt(_queue.Count - 1);
                }
                if (limit != long.MaxValue && Stopwatch.GetTimestamp() - t0 > limit) break;
            }
            return produced;
        }

        /// <summary>Досчитать всё сразу (прогрев и тесты).</summary>
        public void Complete()
        {
            Generate(-1f, int.MaxValue);
        }

        void Commit(Job j)
        {
            Cell cell = j.cell;
            if (!j.direct)
            {
                Put(cell.data);
                cell.data = j.buf;
                // смена плотности: набор уже был виден, второй раз проявлять
                // его не надо — иначе при каждом шаге трава «мигает»
                cell.shown = j.n;
            }
            cell.code = j.code;
            cell.count = j.n;
            cell.complete = true;
            cell.job = null;
            if (cell.shown > cell.count) cell.shown = cell.count;
        }

        void Prepare(Job j)
        {
            j.prepared = true;
            Cell cell = j.cell;
            j.buf = Get(j.code);
            if (j.direct)
            {
                cell.data = j.buf; cell.count = 0; cell.code = j.code; cell.complete = false;
                // Первый кустик появляется сразу, остальные догоняют: с 0.0
                // ячейка один кадр не рисовалась вовсе (и раньше именно это
                // останавливало перебор остальных ячеек).
                cell.shown = cell.shown > 0f ? cell.shown : 1f;
            }
            if (!_p.cutRoads) return;
            if (cell.maskReady)
            {
                j.segs = cell.roadSegments; j.segCount = j.segs != null ? j.segs.Length / 4 : 0;
                j.pads = cell.nearbyPads; j.padCount = j.pads != null ? j.pads.Length / 2 : 0;
                return;
            }
            float half = _p.cellSize * 0.5f;

            // отрезки дорог, которые вообще могут задеть ячейку: рамка отрезка пересекает рамку ячейки, расширенную на «дальность маски»
            if (_roads != null)
            {
                float x0 = cell.x - half - ParkGround.RoadReach, x1 = cell.x + half + ParkGround.RoadReach;
                float z0 = cell.z - half - ParkGround.RoadReach, z1 = cell.z + half + ParkGround.RoadReach;
                _tmp.Clear();
                _roadStamp++;
                if (_roadStamp == int.MaxValue) { Array.Clear(_roadSeen, 0, _roadSeen.Length); _roadStamp = 1; }
                int bx0 = Mathf.FloorToInt(x0 / RoadBucketSize), bx1 = Mathf.FloorToInt(x1 / RoadBucketSize);
                int bz0 = Mathf.FloorToInt(z0 / RoadBucketSize), bz1 = Mathf.FloorToInt(z1 / RoadBucketSize);
                for (int bz = bz0; bz <= bz1; bz++) for (int bx = bx0; bx <= bx1; bx++)
                {
                    List<int> bucket;
                    if (!_roadBuckets.TryGetValue(KeyOf(bx, bz), out bucket)) continue;
                    for (int i = 0; i < bucket.Count; i++) AddRoadCandidate(bucket[i], x0, z0, x1, z1);
                }
                for (int i = 0; i < _wideRoads.Count; i++) AddRoadCandidate(_wideRoads[i], x0, z0, x1, z1);
                j.segCount = _tmp.Count / 4;
                if (j.segCount > 0) j.segs = _tmp.ToArray();
            }

            if (_pads != null)
            {
                float reach = half * 1.4143f + ParkGround.PadReach;
                _tmp.Clear();
                for (int i = 0; i < _pads.Length; i++)
                {
                    float dx = _pads[i].x - cell.x, dz = _pads[i].z - cell.z;
                    if (dx * dx + dz * dz > reach * reach) continue;
                    _tmp.Add(_pads[i].x); _tmp.Add(_pads[i].z);
                }
                j.padCount = _tmp.Count / 2;
                if (j.padCount > 0) j.pads = _tmp.ToArray();
            }
            cell.roadSegments = j.segs;
            cell.nearbyPads = j.pads;
            cell.maskReady = true;
        }

        /// <summary>true — в этой точке дорога или площадка (трава не растёт). Тот же порог 0.55, что и у ParkGround.RoadMask.</summary>
        static bool Blocked(Job j, float x, float z)
        {
            float[] s = j.segs;
            for (int k = 0; k < j.segCount; k++)
            {
                int o = k * 4;
                if (ParkGround.SegmentMask(x, z, s[o], s[o + 1], s[o + 2], s[o + 3]) > 0.55f) return true;
            }
            float[] pd = j.pads;
            for (int k = 0; k < j.padCount; k++)
            {
                int o = k * 2;
                if (ParkGround.PadMask(x, z, pd[o], pd[o + 1]) > 0.55f) return true;
            }
            return false;
        }

        int Step(Job j, int maxItems)
        {
            if (!j.prepared) Prepare(j);
            Cell cell = j.cell;
            float cx = cell.x, cz = cell.z;
            float half = _p.cellSize * 0.5f;
            bool check = j.segCount > 0 || j.padCount > 0;
            Vector4[] buf = j.buf;
            int n = j.n;
            int i = j.next;
            int end = Mathf.Min(j.total, i + Mathf.Max(1, maxItems));
            int start = i;
            for (; i < end; i++)
            {
                float x = cx + (Hash(cx, cz, i, 1) * 2f - 1f) * half;
                float z = cz + (Hash(cx, cz, i, 2) * 2f - 1f) * half;

                // дороги и площадки: на полотне трава не растёт (проверяем до остального — отсеянные ничего не стоят)
                if (check && Blocked(j, x, z)) continue;

                // цветок или трава: по доле flowerShare от общего числа — «ромашковый луг» пятнами
                bool flower = _p.hasFlowers && Hash(cx, cz, i, 8) < _p.flowerShare * FlowerPatch(x, z);

                // разброс размера симметричен относительно 1; 8% травинок-малышей заметно ниже
                float h3 = Hash(cx, cz, i, 3);
                float hVar = 1f + _p.heightVariation * (h3 * 2f - 1f);
                float wVar = 1f + _p.widthVariation * (Hash(cx, cz, i, 6) * 2f - 1f);
                float height = flower ? _p.flowerHeight * (0.85f + 0.3f * h3) : _p.bladeSize.y * hVar;
                if (!flower && Hash(cx, cz, i, 9) > 0.92f) height *= 0.55f;

                // Одна и та же травинка сохраняет размер и позицию на всех LOD.
                float width = flower ? _p.bladeSize.x * 1.25f : _p.bladeSize.x * wVar;

                // вариант текстуры — ЦЕЛОЕ 0…7: 0…3 травинки, 4…7 цветы
                int variant = flower
                    ? 4 + Mathf.FloorToInt(Hash(cx, cz, i, 7) * 4f)
                    : Mathf.FloorToInt(Hash(cx, cz, i, 7) * 4f);

                // раскладка (2 float4 на кустик): m0 = (позиция, сантиметры·8 + вариант), m1 = (поворот, фаза ветра, ярус, ширина)
                int hCm = Mathf.RoundToInt(height * 100f);
                float heightPacked = hCm * 8 + variant;
                float y = (_height != null ? _height(x, z) : 0f) - 0.03f;
                buf[n * 2] = new Vector4(x, y, z, heightPacked);
                buf[n * 2 + 1] = new Vector4(
                    Hash(cx, cz, i, 4) * Mathf.PI * 2f,
                    Hash(cx, cz, i, 5) * 6.283f,
                    i / (_p.cellSize * _p.cellSize),
                    width);
                n++;
            }
            j.next = i;
            j.n = n;
            if (j.direct) cell.count = n;
            return i - start;
        }

        /// <summary>Плавные поляны ~50 м: ноль цветов в части луга, полная плотность в других местах.</summary>
        public static float FlowerPatch(float x, float z)
        {
            const float scale = 50f;
            float gx = x / scale, gz = z / scale;
            float ix = Mathf.Floor(gx), iz = Mathf.Floor(gz);
            float tx = gx - ix, tz = gz - iz;
            tx = tx * tx * (3f - 2f * tx);
            tz = tz * tz * (3f - 2f * tz);
            float a = Mathf.Lerp(Hash(ix, iz, 0, 31), Hash(ix + 1f, iz, 0, 31), tx);
            float b = Mathf.Lerp(Hash(ix, iz + 1f, 0, 31), Hash(ix + 1f, iz + 1f, 0, 31), tx);
            return Mathf.Clamp01((Mathf.Lerp(a, b, tz) - 0.38f) / 0.22f);
        }

        /// <summary>Детерминированный «случайный» 0..1 без Random (одинаковый на всех кадрах).</summary>
        public static float Hash(float cx, float cz, int i, int salt)
        {
            float v = Mathf.Sin(cx * 127.1f + cz * 311.7f + i * 74.7f + salt * 19.3f) * 43758.5453f;
            return v - Mathf.Floor(v);
        }

        // ------------------------------------------------------------------ пул массивов
        Vector4[] Get(int code)
        {
            int need = Capacity(code) * 2;
            Stack<Vector4[]> st = _pool[code & 7];
            while (st.Count > 0)
            {
                Vector4[] a = st.Pop();
                if (a.Length >= need) return a;      // от прежних настроек мог остаться короткий — выбрасываем
            }
            return new Vector4[Mathf.Max(2, need)];
        }

        void Put(Vector4[] a)
        {
            if (a == null) return;
            // по размеру: массив кладём в тот пул, чья плотность даёт такую же ёмкость
            for (int k = 0; k < _pool.Length; k++)
            {
                if (a.Length == Mathf.Max(2, Capacity(k) * 2))
                {
                    if (_pool[k].Count < 96) _pool[k].Push(a);
                    return;
                }
            }
        }
    }
}
