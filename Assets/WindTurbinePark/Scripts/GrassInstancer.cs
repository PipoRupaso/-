using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WindTurbinePark
{
    /// <summary>
    /// Трава на GPU-инстансинге — один вызов отрисовки на всё поле.
    ///
    /// Технология (как в гайде «Как быстро расставить траву на ландшафте»):
    ///   1. Кустик — маленький меш (2 скрещённых квада), в мире его не существует:
    ///      позиции/поворот/масштаб лежат в буфере инстансов (StructuredBuffer).
    ///   2. DrawMeshInstancedIndirect рисует ВСЕ кустики одной командой. CPU не
    ///      трогает ни одну вершину — нет ни мешей-чанков, ни пересчёта каждый
    ///      кадр (именно это «лагало» в прошлой версии).
    ///   3. ФРУСТУМ-КУЛЛИНГ: C# проверяет плоскости камеры и кладёт в буфер
    ///      только те кустики, что реально в кадре. За камерой и по бокам
    ///      ничего не считается вообще.
    ///   4. Ветер и приминание игроком считает вершинный шейдер
    ///      (умножается на высоту точки → корень не уезжает с земли).
    ///
    /// Плотность адаптивная: ближнее кольцо гуще, дальнее реже, ячейки
    /// пересобираются только при переходе игрока в следующую ячейку.
    /// </summary>
    [DisallowMultipleComponent]
    public class GrassInstancer : MonoBehaviour
    {
        [Header("Плотность")]
        [Tooltip("Травинок на 1 м² прямо у ног (до closeDistance) — тут трава крупная")]
        public float closeDensity = 60f;
        [Tooltip("Травинок на 1 м² в ближнем кольце (до nearDistance)")]
        public float density = 16f;
        [Tooltip("Травинок на 1 м² в среднем кольце")]
        public float midDensity = 5f;
        [Tooltip("Травинок на 1 м² в дальнем кольце")]
        public float farDensity = 1.0f;
        [Tooltip("Радиус кольца, где трава крупная и плотная, м")]
        public float closeDistance = 10f;
        [Tooltip("Радиус ближнего кольца, м")]
        public float nearDistance = 30f;
        [Tooltip("Радиус среднего кольца, м")]
        public float midDistance = 60f;
        [Tooltip("Радиус травы вообще, м")]
        public float viewDistance = 110f;
        [Tooltip("Размер ячейки поля, м")]
        public float cellSize = 12f;
        [Tooltip("Предел кустиков в буфере (дальше — режем по дистанции)")]
        public int maxInstances = 165000;
        [Tooltip("Предел кустиков, которые рисуются в одном кадре. Дальние " +
                 "отбрасываются первыми: ближний план важнее.")]
        public int maxDraw = 70000;

        [Header("Силуэт вдали")]
        [Tooltip("Кустиков на 1 м² за пределами травяного поля (дальний ярус-силуэт). " +
                 "0 — выключить")]
        public float farOutline = 0.35f;
        [Tooltip("До какого расстояния тянется силуэт, м (0 — не рисовать)")]
        public float farOutlineDistance = 240f;

        [Header("Вид")]
        [Tooltip("Размер травинки: x — ширина, y — высота, z — доп. ширина")]
        public Vector3 bladeSize = new Vector3(0.34f, 1.05f, 0.34f);
        [Tooltip("Разброс высоты: 0.42 = травинки от 0.58x до 1.42x средней высоты")]
        [Range(0f, 0.9f)] public float heightVariation = 0.42f;
        [Tooltip("Разброс ширины (то же самое, но для толщины)")]
        [Range(0f, 0.9f)] public float widthVariation = 0.40f;
        public Color tint = Color.white;
        [Range(0f, 1f)] public float cutoff = 0.42f;
        [Range(0f, 1f)] public float sway = 0.18f;
        [Tooltip("Насколько трава приминается под игроком")]
        public float playerRadius = 1.4f;

        [Header("Цветы")]
        [Tooltip("Доля цветов от всей травы. 0 — только трава")]
        [Range(0f, 0.5f)] public float flowerShare = 0.075f;
        [Tooltip("Карточки цветов: tuft_4…tuft_7 (ромашка, василёк, лютик, клевер)")]
        public Texture2D[] flowerTextures = new Texture2D[0];
        [Tooltip("Цветы выше травы — их должно быть видно из-за кустиков")]
        public float flowerHeight = 1.35f;

        [Header("Ссылки")]
        public Shader grassShader;
        public Texture2D[] bladeTextures = new Texture2D[0];
        [Tooltip("Дороги из field.json: трава не растёт на полотне")]
        public List<Vector2[]> roads = new List<Vector2[]>();
        public TerrainField terrain;
        public Transform player;
        [Tooltip("Выровненные площадки под ВЭУ: x, z, y")]
        public Vector3[] pads = new Vector3[0];

        [Header("Секторы (без пересозданий)")]
        [Tooltip("Сколько секторов в поле зрения. Каждый обновляется отдельно: " +
                 "у границы пересобирается 1 сектор из N, а не вся трава")]
        [Range(1, 12)] public int sectors = 6;
        [Tooltip("Сколько секторов разрешено пересобирать за кадр (1 — самый плавный)")]
        [Range(1, 4)] public int sectorsPerFrame = 1;
        [Tooltip("Как часто проверять смену сектора, секунды")]
        public float sectorCheckInterval = 0.10f;

        [Header("Диагностика")]
        public bool showStats = true;
        [Tooltip("Печатать в Console время каждой пересборки участка, мс")]
        public bool logRebuilds = false;

        // --- GPU-буферы ---------------------------------------------------
        // У КАЖДОГО участка свой буфер инстансов (2 float4 на кустик) и свой
        // буфер аргументов. Смещений внутри буферов нет вообще — и это
        // главное: DrawMeshInstancedIndirect со смещением требует, чтобы
        // номер инстанса в шейдере отсчитывался от начала буфера, а поведение
        // SV_InstanceID в этом месте зависит от платформы. На практике трава
        // из-за этого исчезала целиком. Свой буфер на участок снимает вопрос:
        // индекс = номер инстанса, и никакой арифметики.
        // По одному маленькому буферу аргументов (5 uint = 20 байт) на участок.
        // Так у каждого вызова смещение 0 и не нужно угадывать, в чём измеряется
        // смещение внутри общего буфера (в байтах или в элементах).
        readonly List<GraphicsBuffer> _argsBuffers = new List<GraphicsBuffer>();
        Material _material;
        Mesh _bladeMesh;

        // --- участки (секторы) --------------------------------------------
        // Сектор — это независимый кусок травы со своим диапазоном в общем
        // буфере. Пересборка сектора не трогает остальные: у границы зон
        // работает только один сектор из N.
        class Sector
        {
            public Vector2 Center;                  // центр сектора, метры
            public readonly List<Vector4> A = new List<Vector4>();   // позиция + упакованная высота
            public readonly List<Vector4> B = new List<Vector4>();   // поворот, фаза, ярус, ширина
            public readonly List<Vector4> Bounds = new List<Vector4>();  // x, z, размер, высота земли
            public readonly List<int> Start = new List<int>();       // начало ячейки в A/B
            public readonly List<int> Count = new List<int>();       // травинок в ячейке
            public GraphicsBuffer Data;            // СВОЙ буфер инстансов участка
            public int Capacity;                   // сколько кустиков в нём помещается
            public int BuiltCap;                   // под сколько кустиков создан буфер
            public int NeedHint;                   // сколько реально понадобилось
            public int MainCount;                  // кустиков основного поля (остальное — силуэт)
            public GraphicsBuffer Args;            // свой блок аргументов (5 uint)
            public Material Mat;                   // копия материала со своим буфером
            public int ArgsN = -1;                 // сколько инстансов в нём записано
            public bool Dirty;
            public bool PendingUpload;   // данные собраны, но ещё не в буфере
            public int Revision;
        }

        Sector[] _sectors = new Sector[0];
        int _sectorW, _sectorH;          // сетка секторов
        float _sectorSize;
        Vector2 _sectorOrigin;           // левый нижний угол сетки
        Vector2 _sectorPivot;            // центр сетки = позиция игрока
        float _checkTimer;
        Vector2 _lastCheckPos;
        ParkGround.RoadGrid _roadGrid;
        bool _roadGridBuilt;
        readonly Plane[] _planes = new Plane[6];
        int _planeCount;
        bool _built;

        static readonly int MatrixId = Shader.PropertyToID("_GrassMatrix");
        static readonly int PlayerPosId = Shader.PropertyToID("_PlayerPos");

        const float PAD_FLAT = 14.5f;
        const float PAD_BLEND = 10f;

        Camera _cam;

        /// <summary>Сколько кустиков реально ушло в GPU в прошлом кадре.</summary>
        public int Stats { get; private set; }
        int _lastVisible;

        void OnEnable()
        {
            Build();
        }

        /// <summary>Время последней пересборки, мс (для диагностики и HUD).</summary>
        public float LastRebuildMs { get; private set; }

        void OnDisable()
        {
            ReleaseBuffers();
        }

        // ---------------------------------------------------------------
        //  Построение
        // ---------------------------------------------------------------
        public void Build()
        {
            ResolveRefs();
            if (grassShader == null || !grassShader.isSupported)
            {
                Debug.LogWarning("[ВЭУ] шейдер травы WindTurbinePark/Grass не скомпилировался — " +
                                 "трава не рисуется. Ищите в Console строку «Shader error».");
                return;
            }
            if (bladeTextures == null || bladeTextures.Length == 0)
            {
                Debug.LogWarning("[ВЭУ] нет текстур травинок (Textures/tuft_*.png)");
                return;
            }

            if (_material == null)
            {
                _material = new Material(grassShader) { name = "M_grass_instanced" };
                // слоты 1–4: травинки, 5–8: цветы. Шейдер выбирает слот по
                // варианту из буфера инстансов (m1.w), поэтому всё в одном
                // вызове отрисовки.
                for (int i = 0; i < 4; i++)
                {
                    string slot = SlotName(i);
                    _material.SetTexture(slot, bladeTextures[Mathf.Min(i, bladeTextures.Length - 1)]);
                }
                for (int i = 0; i < 4; i++)
                {
                    if (flowerTextures == null || flowerTextures.Length == 0) break;
                    _material.SetTexture(SlotName(4 + i),
                        flowerTextures[Mathf.Min(i, flowerTextures.Length - 1)]);
                }
                _material.SetColor("_Color", tint);
                _material.SetFloat("_Cutoff", cutoff);
                _material.SetFloat("_Sway", sway);
            }

            if (_bladeMesh == null) _bladeMesh = MakeBladeMesh();

            _built = true;
            // секторы построятся при первом же кадре (RefreshSectorLayout)
            _sectors = new Sector[0];
            _sectorSize = 0f;
            _roadGridBuilt = false;
        }

        static string SlotName(int index)
        {
            return index == 0 ? "_MainTex" : "_MainTex" + (index + 1);
        }

        /// <summary>Есть ли цветы: без карточек вариант-цветок не подставляется.</summary>
        bool HasFlowers => flowerTextures != null && flowerTextures.Length > 0
                           && flowerShare > 0.0001f;

        void ResolveRefs()
        {
            if (grassShader == null) grassShader = Shader.Find("WindTurbinePark/Grass");
            if (bladeTextures == null || bladeTextures.Length == 0)
            {
                var found = Resources.LoadAll<Texture2D>("Grass");
                if (found != null && found.Length > 0)
                {
                    // в Resources лежат и травинки, и цветы: делим по имени
                    var blades = new List<Texture2D>();
                    var flowers = new List<Texture2D>();
                    for (int i = 0; i < found.Length; i++)
                    {
                        int id;
                        bool isFlower = found[i].name.StartsWith("tuft_")
                            && int.TryParse(found[i].name.Substring(5), out id) && id >= 4;
                        (isFlower ? flowers : blades).Add(found[i]);
                    }
                    if (blades.Count > 0) bladeTextures = blades.ToArray();
                    if (flowers.Count > 0) flowerTextures = flowers.ToArray();
                }
            }
            if (flowerTextures == null || flowerTextures.Length == 0)
            {
                var found = Resources.LoadAll<Texture2D>("Grass/Flowers");
                if (found != null && found.Length > 0) flowerTextures = found;
            }
            if (player == null)
            {
                var pc = ParkFind.First<PlayerClimber>();
                if (pc != null) player = pc.transform;
            }
        }

        /// <summary>Кустик: два скрещённых квада, корень в нуле, высота 1 (масштаб — в буфере).</summary>
        Mesh MakeBladeMesh()
        {
            var m = new Mesh { name = "GrassBlade" };
            // Меш единичный: ширина 1 (от -0.5 до +0.5), высота 1.
            // Метры приходят из буфера инстансов (m0.w — высота, m1.z — ширина),
            // поэтому один и тот же меш годится для любой травинки.
            float w = 0.5f;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var uv1 = new List<Vector2>();
            var tris = new List<int>();

            for (int q = 0; q < 2; q++)
            {
                float ang = q * Mathf.PI * 0.5f;
                Vector3 dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                int b = verts.Count;
                verts.Add(-dir * w);
                verts.Add(dir * w);
                verts.Add(new Vector3(dir.x * w, 1f, dir.z * w));
                verts.Add(new Vector3(-dir.x * w, 1f, -dir.z * w));
                uvs.Add(new Vector2(0, 0));
                uvs.Add(new Vector2(1, 0));
                uvs.Add(new Vector2(1, 1));
                uvs.Add(new Vector2(0, 1));
                uv1.Add(new Vector2(q * 0.5f, 0));
                uv1.Add(new Vector2(q * 0.5f, 0));
                uv1.Add(new Vector2(q * 0.5f, 0));
                uv1.Add(new Vector2(q * 0.5f, 0));
                tris.Add(b + 0); tris.Add(b + 2); tris.Add(b + 1);
                tris.Add(b + 0); tris.Add(b + 3); tris.Add(b + 2);
            }

            m.SetVertices(verts);
            m.SetUVs(0, uvs);
            m.SetUVs(1, uv1);
            m.SetTriangles(tris, 0);
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 1000f);
            return m;
        }

        // ---------------------------------------------------------------
        //  Каждый кадр: куллинг + отправка буфера
        // ---------------------------------------------------------------
        void LateUpdate()
        {
            if (!_built) { Build(); if (!_built) return; }

            // Камера игрока важнее Camera.main: у сцены может остаться своя,
            // и тогда плоскости фрустума считались бы не от того вида.
            if (player != null)
            {
                var vc = player.GetComponentInChildren<Camera>(true);
                if (vc != null) _cam = vc;
            }
            if (_cam == null) _cam = Camera.main;
            if (player == null) ResolveRefs();

            Vector3 focus = player != null ? player.position : transform.position;
            UpdatePlanes();

            // Проверяем смену сектора НЕ КАЖДЫЙ КАДР, а 10 раз в секунду:
            // сама проверка копеечная, но тактов меньше — и никакого дрожания
            // на границе зон.
            _checkTimer -= Time.deltaTime;
            if (_checkTimer <= 0f)
            {
                _checkTimer = Mathf.Max(0.02f, sectorCheckInterval);
                Vector2 now = new Vector2(focus.x, focus.z);
                float moved = (now - _lastCheckPos).sqrMagnitude;
                // пересматриваем зоны, только если игрок реально ушёл на 2 м
                if (moved > 4f || _sectors.Length == 0)
                {
                    _lastCheckPos = now;
                    RefreshSectorLayout(now);
                }
            }

            // Пересобираем не больше N секторов за кадр. Даже если игрок
            // телепортировался, глаз не заметит: каждый сектор обновится
            // в свой кадр, а не все сразу.
            int budget = Mathf.Clamp(sectorsPerFrame, 1, 4);
            for (int i = 0; i < _sectors.Length && budget > 0; i++)
            {
                if (!_sectors[i].Dirty) continue;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                FillSector(_sectors[i]);
                sw.Stop();
                LastRebuildMs = (float)sw.Elapsed.TotalMilliseconds;
                if (logRebuilds)
                    Debug.Log($"[ВЭУ] участок {i}: {_sectors[i].A.Count} травинок, " +
                              $"{LastRebuildMs:0.0} мс");
                budget--;
            }

            Upload(focus);
            Stats = _lastVisible;
        }

        void UpdatePlanes()
        {
            _planeCount = 0;
            if (_cam == null) return;
            var m = _cam.projectionMatrix * _cam.worldToCameraMatrix;
            // Unity 6 принимает Span<Plane>, поэтому работаем с массивом
            // (было List<Plane> → ошибка CS1503 «cannot convert List to Span»).
            GeometryUtility.CalculateFrustumPlanes(m, _planes);
            _planeCount = 6;
        }

        /// <summary>
        /// Видна ли ячейка. Обёртка со «страховкой»: если камеру не нашли или
        /// плоскости не посчитались, считаем ВСЁ видимым — лучше нарисовать
        /// лишнее, чем оставить пустое поле.
        /// </summary>
        bool CellVisible(Vector3 p, float r)
        {
            if (_planeCount == 0) return true;
            return InView(p, r);
        }

        bool InView(Vector3 p, float r)
        {
            if (_planeCount == 0) return true;
            for (int i = 0; i < _planeCount; i++)
                if (_planes[i].GetDistanceToPoint(p) < -r) return false;
            return true;
        }

        // ---------------------------------------------------------------
        //  Секторы: раскладка и пересборка
        // ---------------------------------------------------------------
        /// <summary>
        /// Разложить траву на N секторов вокруг игрока и пометить «грязными»
        /// только те, что реально вышли за пределы радиуса (и новые, вошедшие).
        ///
        /// Главное отличие от прошлой версии: раньше при пересечении границы
        /// ячейки 12×12 м ВСЯ трава пересобиралась заново — 120 тысяч травинок
        /// за один кадр, и это был видимый фриз. Теперь участков несколько, и
        /// у границы пересобирается один из них (десятки тысяч травинок,
        /// размазано по кадрам настройкой sectorsPerFrame).
        /// </summary>
        void RefreshSectorLayout(Vector2 pos)
        {
            // Сетка секторов вокруг игрока: (2N+1)×(2N+1) клеток
            int n = Mathf.Clamp(sectors, 1, 12);
            // Сетка должна накрывать и поле травы, и дальний ярус-силуэт:
            // силуэту нужно куда-то лечь, а участки кончаются ровно на
            // viewDistance. Размер участка при этом держим мелким — от него
            // зависит, сколько травинок собирается за один кадр: крупный
            // участок = снова фриз на границе.
            float radius = Mathf.Max(viewDistance,
                farOutline > 0f ? Mathf.Max(viewDistance, farOutlineDistance) : viewDistance);
            float size = (radius * 2f) / (n * 2f + 1f);
            size = Mathf.Max(size, 12f);

            if (_sectors.Length == 0 || Mathf.Abs(size - _sectorSize) > 0.5f ||
                _sectorW != n * 2 + 1)
            {
                // первая сборка (или поменяли число секторов в инспекторе)
                _sectorSize = size;
                _sectorW = _sectorH = n * 2 + 1;
                _sectorOrigin = new Vector2(pos.x - size * (n + 0.5f),
                                            pos.y - size * (n + 0.5f));
                _sectorPivot = pos;
                _sectors = new Sector[_sectorW * _sectorH];
                for (int i = 0; i < _sectors.Length; i++)
                {
                    _sectors[i] = new Sector { Dirty = true };
                    _sectors[i].Center = _sectorOrigin + new Vector2(
                        ((i % _sectorW) + 0.5f) * size,
                        ((i / _sectorW) + 0.5f) * size);
                }
                AllocateSectorOffsets();
                return;
            }

            // Сдвиг сетки: если игрок вышел за её середину — сдвигаем на клетку.
            // Секторы, которые остались в поле зрения, ПЕРЕСОБИРАТЬ НЕ НУЖНО,
            // они просто меняют индекс в массиве.
            float cellSize = _sectorSize;
            Vector2 rel = pos - _sectorOrigin;
            int shiftX = Mathf.FloorToInt(rel.x / cellSize) - n;
            int shiftZ = Mathf.FloorToInt(rel.y / cellSize) - n;
            if (shiftX == 0 && shiftZ == 0) return;

            var next = new Sector[_sectors.Length];
            int w = _sectorW;
            for (int cz = 0; cz < w; cz++)
            {
                for (int cx = 0; cx < w; cx++)
                {
                    int dstX = cx + shiftX, dstZ = cz + shiftZ;
                    if (dstX < 0 || dstZ < 0 || dstX >= w || dstZ >= w) continue;
                    next[dstZ * w + dstX] = _sectors[cz * w + cx];
                }
            }
            // Освободившиеся места — новые участки. Берём САМ ОБЪЕКТ ушедшего
            // участка: у него уже есть свои буферы (данных и аргументов),
            // поэтому создавать ничего не нужно — меняется только центр и
            // содержимое. За кадр так перезаписывается ровно один-два буфера,
            // а не всё поле.
            var spare = new List<Sector>();
            for (int i = 0; i < _sectors.Length; i++)
            {
                bool kept = false;
                for (int j = 0; j < next.Length; j++)
                    if (ReferenceEquals(next[j], _sectors[i])) { kept = true; break; }
                if (!kept && _sectors[i] != null) spare.Add(_sectors[i]);
            }

            int free = 0;
            for (int i = 0; i < next.Length; i++)
            {
                if (next[i] != null) continue;
                Sector sec;
                if (free < spare.Count)
                {
                    sec = spare[free++];
                    sec.ArgsN = -1;          // у него теперь другой участок
                    sec.PendingUpload = false;
                }
                else
                {
                    sec = new Sector();
                }
                sec.Dirty = true;
                sec.Center = _sectorOrigin + new Vector2(
                    ((i % w) + 0.5f + shiftX) * cellSize,
                    ((i / w) + 0.5f + shiftZ) * cellSize);
                next[i] = sec;
            }
            _sectors = next;
            _sectorOrigin += new Vector2(shiftX * cellSize, shiftZ * cellSize);
            _sectorPivot = pos;
            SortByDistance(pos);

            // ВАЖНО: при сдвиге сетки диапазоны НЕ пересчитываем.
            // Пересчёт сдвинул бы смещения в буфере, и каждому участку
            // пришлось бы заново грузить свои данные — то есть полная
            // пересборка травы, ровно тот фриз, от которого уходим.
            // Запас 30 % из AllocateSectorOffsets с лихвой покрывает то, что
            // при сдвиге участок съезжает относительно игрока на полклетки.
        }

        /// <summary>
        /// Первым в массиве — то, что ближе к игроку: при бюджете сборки
        /// (sectorsPerFrame) сначала появится трава под ногами, а не на
        /// противоположном краю круга. Массив маленький (169), сортировка
        /// вставками стоит дороже, чем простой перестановкой бюджет не съест.
        /// </summary>
        void SortByDistance(Vector2 pos)
        {
            for (int i = 1; i < _sectors.Length; i++)
            {
                var key = _sectors[i];
                float kd = (key.Center - pos).sqrMagnitude;
                int j = i - 1;
                while (j >= 0 && (_sectors[j].Center - pos).sqrMagnitude > kd)
                {
                    _sectors[j + 1] = _sectors[j];
                    j--;
                }
                _sectors[j + 1] = key;
            }
        }

        /// <summary>
        /// Сколько травинок примерно попадёт в участок — по тем же кольцам
        /// плотности, что и в AddCell. Нужно, чтобы выделить место с запасом:
        /// у ног трава в 60 раз гуще, чем вдали, и один общий «средний»
        /// размер на все участки обрезал бы именно ближний план.
        /// </summary>
        int EstimateSectorCount(Vector2 center, float size)
        {
            const int K = 8;                    // 8×8 проб на участок
            float cell = size / K;
            float area = cell * cell;
            // Игрок гуляет по центральной клетке сетки, поэтому участок
            // может оказаться ближе к нему, чем сейчас, почти на клетку.
            // Берём ХУДШИЙ случай: плотность считается по уменьшенному
            // расстоянию. Иначе дальний участок, к которому подошли, упёрся
            // бы в свою маленькую ёмкость и облысел у ног.
            float margin = size * 0.78f;
            float sum = 0f;
            for (int iz = 0; iz < K; iz++)
            {
                for (int ix = 0; ix < K; ix++)
                {
                    float x = center.x - size * 0.5f + (ix + 0.5f) * cell;
                    float z = center.y - size * 0.5f + (iz + 0.5f) * cell;
                    // расстояние от центра сетки участков, а не от «сейчас»
                    float d0 = Vector2.Distance(new Vector2(x, z), _sectorPivot);
                    float d = Mathf.Max(0f, d0 - margin);
                    sum += DensityAt(d) * area;
                    // плюс ярус-силуэт: он живёт там, где основного поля нет
                    if (farOutline > 0f && d0 > nearDistance + 6f &&
                        d0 < Mathf.Min(farOutlineDistance, _sectorSize * _sectorW * 0.5f) &&
                        d0 > viewDistance * 0.6f)
                        sum += farOutline * area;
                }
            }
            return Mathf.CeilToInt(sum);
        }

        /// <summary>Плотность травы (шт/м²) на расстоянии d от игрока.</summary>
        float DensityAt(float d)
        {
            if (d > viewDistance) return 0f;
            if (d < closeDistance) return closeDensity;
            if (d < nearDistance) return density;
            if (d < midDistance) return midDensity;
            return farDensity;
        }

        /// <summary>
        /// Выделить каждому сектору постоянный диапазон в общем буфере.
        ///
        /// Диапазоны нужны, чтобы объединение секторов рисовалось несколькими
        /// вызовами — БЕЗ копирования и без пересоздания буфера. Буфер один
        /// на всех и растёт только если данных стало заметно больше.
        /// </summary>
        void AllocateSectorOffsets()
        {
            // Сначала оценка потребности каждого участка.
            var need = new int[_sectors.Length];
            for (int i = 0; i < _sectors.Length; i++)
            {
                // оценка + подсказка с прошлой сборки: если участок упёрся
                // в ёмкость, в следующий раз места дадим по факту
                need[i] = Mathf.Max(EstimateSectorCount(_sectors[i].Center, _sectorSize),
                                    Mathf.CeilToInt(_sectors[i].NeedHint * 1.15f));
            }

            // Запас 25 % на каждый участок — КАЖДОМУ, без общего «дележа».
            // Оценка уже посчитана по худшему положению игрока, поэтому доли
            // тут не нужны; зато урезание через общий предел бьёт по ближним
            // участкам, где травы больше всего, — и трава пропадает из-под
            // ног. Если суммарная ёмкость выходит за maxInstances, буфер
            // просто становится больше: это память видеокарты, а не кадры
            // (лишнее не рисуется — отрисовку режет maxDraw).
            const float Slack = 1.25f;
            for (int i = 0; i < _sectors.Length; i++)
            {
                var sec = _sectors[i];
                sec.ArgsN = -1;                   // блок аргументов перезапишем
                // минимум 256 — участок не должен обнуляться совсем
                sec.Capacity = Mathf.Max(256, Mathf.CeilToInt(need[i] * Slack));
            }
            if (_orderSec.Length < _sectors.Length)
            {
                _orderSec = new Sector[_sectors.Length];
                _orderDist = new float[_sectors.Length];
            }
            EnsureBuffers();
        }

        /// <summary>Собрать один сектор: ячейки 12 м внутри него.</summary>
        void FillSector(Sector sec)
        {
            sec.Dirty = false;
            sec.PendingUpload = true;
            sec.Revision++;
            sec.NeedHint = 0;
            sec.MainCount = 0;
            sec.A.Clear();
            sec.B.Clear();
            sec.Bounds.Clear();
            sec.Start.Clear();
            sec.Count.Clear();
            // если ёмкость выросла, буфер участка расширим ДО сборки данных
            if (sec.Data == null || sec.BuiltCap < sec.Capacity) EnsureBuffers();

            // дороги — один раз на всю игру, в сетке по клеткам 32 м
            if (!_roadGridBuilt)
            {
                _roadGrid = ParkGround.RoadGrid.Build(roads);
                _roadGridBuilt = true;
            }

            // Участок мог «переехать» на новое место (объект переиспользуется
            // при сдвиге сетки), и его ёмкость считалась под старое место.
            // Теперь у каждого участка СВОЙ буфер, поэтому расширить один
            // участок ничего не сдвигает и никого не заставляет перезагружать
            // данные — это однократное расширение, а не пересборка поля.
            int want = Mathf.CeilToInt(EstimateSectorCount(sec.Center, _sectorSize) * 1.25f);
            if (want > sec.Capacity) sec.Capacity = want;

            float half = _sectorSize * 0.5f;
            int nx = Mathf.Max(1, Mathf.CeilToInt(_sectorSize / cellSize));
            float step = _sectorSize / nx;

            for (int cz = 0; cz < nx; cz++)
            {
                for (int cx = 0; cx < nx; cx++)
                {
                    float cellX = sec.Center.x - half + (cx + 0.5f) * step;
                    float cellZ = sec.Center.y - half + (cz + 0.5f) * step;
                    float dx = cellX - sec.Center.x, dz = cellZ - sec.Center.y;
                    // дистанция от ИГРОКА, а не от центра сектора: плотность
                    // должна зависеть от того, где мы стоим
                    float toPlayer = player != null
                        ? Vector2.Distance(new Vector2(cellX, cellZ),
                                           new Vector2(player.position.x, player.position.z))
                        : Mathf.Sqrt(dx * dx + dz * dz);
                    if (toPlayer > viewDistance + step) continue;

                    float dens = DensityAt(toPlayer);
                    AddCell(sec, cellX, cellZ, step * step * dens, toPlayer < nearDistance, step);
                }
            }

            // всё, что добавлено дальше, — ярус-силуэт (у него нет цвета
            // и он не входит в бюджет maxDraw)
            sec.MainCount = sec.A.Count;

            // ---- второй ярус: силуэты травы за пределами травяного поля ----
            // Отдельный, редкий: 0.35 кустика на м² с шагом 8 м. Тянется до
            // farOutlineDistance (150 м), поэтому на холмах вдали земля
            // перестаёт быть голой. Кустик вдвое крупнее обычного, иначе
            // на 150 м он меньше пикселя.
            // дальше сетки участков силуэт физически положить некуда — режем
            float reach = Mathf.Min(farOutlineDistance, _sectorSize * _sectorW * 0.5f);
            if (farOutline > 0f && reach > viewDistance)
            {
                float o = 8f;
                int on = Mathf.Max(1, Mathf.CeilToInt(_sectorSize / o));
                float ostep = _sectorSize / on;
                for (int cz = 0; cz < on; cz++)
                {
                    for (int cx = 0; cx < on; cx++)
                    {
                        float ox = sec.Center.x - half + (cx + 0.5f) * ostep;
                        float oz = sec.Center.y - half + (cz + 0.5f) * ostep;
                        float d = Vector2.Distance(new Vector2(ox, oz), _sectorPivot);
                        // ближнюю зону не трогаем — там настоящая трава
                        if (d < nearDistance + 6f || d > reach) continue;
                        AddCell(sec, ox, oz, ostep * ostep * farOutline, false, ostep, true);
                    }
                }
            }
        }

        /// <param name="area">площадь ячейки, м²</param>
        /// <param name="closeRing">true — крупный ближний ярус</param>
        /// <param name="step">размер ячейки (шаг сетки), м</param>
        /// <param name="silhouette">true — дальний ярус-силуэт (крупнее, без цветов)</param>
        void AddCell(Sector sec, float cx, float cz, float areaDensity, bool closeRing, float step,
                     bool silhouette = false)
        {
            int start = sec.A.Count;
            int count = Mathf.RoundToInt(areaDensity);
            if (count <= 0) return;

            float half = step * 0.5f;
            Vector2 playerXz = player != null
                ? new Vector2(player.position.x, player.position.z)
                : new Vector2(cx, cz);

            for (int i = 0; i < count; i++)
            {
                if (sec.A.Count >= sec.Capacity) break;

                float x = cx + (Hash(cx, cz, i, 1) * 2f - 1f) * half;
                float z = cz + (Hash(cx, cz, i, 2) * 2f - 1f) * half;

                // --- дороги: сетка по клеткам вместо перебора 1038 сегментов
                if (_roadGrid.Ready && _roadGrid.OnRoad(x, z, roads)) continue;

                float distToPlayer = Vector2.Distance(new Vector2(x, z), playerXz);
                if (silhouette)
                {
                    // ярус-силуэт живёт ТОЛЬКО за пределами травяного поля:
                    // ближе настоящая трава, дублировать её незачем
                    if (distToPlayer < viewDistance * 0.6f) continue;
                }
                else if (distToPlayer > viewDistance) continue;
                if (distToPlayer < playerRadius * 0.6f) continue;   // под ногами не надо

                bool flower = !silhouette && HasFlowers && Hash(cx, cz, i, 8) < flowerShare;

                float hVar = 1f + heightVariation * (Hash(cx, cz, i, 3) * 2f - 1f);
                float wVar = 1f + widthVariation * (Hash(cx, cz, i, 6) * 2f - 1f);
                float height = flower ? flowerHeight * (0.85f + 0.3f * Hash(cx, cz, i, 3))
                                      : bladeSize.y * hVar;
                if (!flower && Hash(cx, cz, i, 9) > 0.92f) height *= 0.55f;

                // дальний ярус крупнее: вдали кустик уменьшается до пары пикселей
                float ringScale = closeRing ? 1f : (silhouette ? 2.1f : 1.45f);
                height *= ringScale;
                float width = (flower ? bladeSize.x * 1.25f : bladeSize.x * wVar)
                            * (closeRing ? 1f : (silhouette ? 1.7f : 1.25f));

                // вариант — ЦЕЛОЕ 0…7 (0-3 трава, 4-7 цветок), кодируется
                // вместе с высотой в сантиметрах: hCm * 8 + variant
                int variant = flower
                    ? 4 + Mathf.FloorToInt(Hash(cx, cz, i, 7) * 4f)
                    : Mathf.FloorToInt(Hash(cx, cz, i, 7) * 4f);
                float heightPacked = Mathf.RoundToInt(height * 100f) * 8 + variant;

                sec.A.Add(new Vector4(x, HeightAt(x, z) - 0.03f, z, heightPacked));
                sec.B.Add(new Vector4(
                    Hash(cx, cz, i, 4) * Mathf.PI * 2f,    // поворот
                    Hash(cx, cz, i, 5) * 6.283f,          // фаза ветра
                    silhouette ? 2f : (closeRing ? 0f : 1f),   // ярус
                    width));
            }

            int added = sec.A.Count - start;
            if (added <= 0) return;
            sec.Bounds.Add(new Vector4(cx, cz, step, HeightAt(cx, cz)));
            sec.Start.Add(start);
            sec.Count.Add(added);
            if (sec.A.Count > sec.Capacity)
                Debug.LogWarning($"[ВЭУ] участок переполнен: {sec.A.Count} > {sec.Capacity}");
        }

        static float Hash(float cx, float cz, int i, int salt)
        {
            // детерминированный «случайный» 0..1 без Random (одинаковый на всех кадрах)
            float v = Mathf.Sin(cx * 127.1f + cz * 311.7f + i * 74.7f + salt * 19.3f) * 43758.5453f;
            return v - Mathf.Floor(v);
        }

        // ---------------------------------------------------------------
        //  Загрузка в GPU
        // ---------------------------------------------------------------
        readonly uint[] _argsCache = new uint[5];
        Sector[] _orderSec = new Sector[0];
        float[] _orderDist = new float[0];

        void Upload(Vector3 focus)
        {
            if (_material == null || _bladeMesh == null || _sectors.Length == 0) return;

            // У каждого участка свой буфер. Грузим только те, что
            // пересобрались с прошлого кадра, — остальные уже в видеопамяти.
            // Буфер участка создаётся один раз и потом только перезаписывается
            // по месту: ни пересозданий, ни копирований между участками.
            for (int s = 0; s < _sectors.Length; s++)
            {
                var sec = _sectors[s];
                if (sec.Revision == 0 || !sec.PendingUpload) continue;
                PushSectorData(sec);
                sec.PendingUpload = false;
            }

            // Параметры шейдера — раз в кадр, а не на каждый сектор.
            Vector3 pp = player != null ? player.position : focus;
            _material.SetVector(PlayerPosId, new Vector4(pp.x, pp.y, pp.z, playerRadius));
            _material.SetVector("_GrassView",
                new Vector4(nearDistance, viewDistance, viewDistance, 12f));

            // ---- отрисовка: бюджет maxDraw раздаётся БЛИЖНИМ секторам ----
            // Секторы рисуются по порядку расстояния до игрока: если травинок
            // больше бюджета, отрезается самый дальний план, а не случайный
            // угол экрана (при обходе массива по индексам резалось как раз то,
            // что перед носом).
            _lastVisible = 0;
            _lastDrawn = 0;
            _lastSectors = 0;
            int orderCount = 0;
            for (int s = 0; s < _sectors.Length; s++)
            {
                var sec = _sectors[s];
                if (sec.Revision == 0 || sec.A.Count == 0) continue;

                bool visible = false;
                for (int c = 0; c < sec.Bounds.Count; c++)
                {
                    var b = sec.Bounds[c];
                    if (!CellVisible(new Vector3(b.x, b.w, b.y), b.z * 0.75f + 2f)) continue;
                    visible = true;
                    break;
                }
                if (!visible) continue;

                _orderSec[orderCount] = sec;
                _orderDist[orderCount] = (sec.Center - new Vector2(focus.x, focus.z)).sqrMagnitude;
                orderCount++;
            }

            int drawn = 0;
            for (int i = 0; i < orderCount; i++)
            {
                int best = i;
                for (int j = i + 1; j < orderCount; j++)
                    if (_orderDist[j] < _orderDist[best]) best = j;
                if (best != i)
                {
                    var ts = _orderSec[i]; _orderSec[i] = _orderSec[best]; _orderSec[best] = ts;
                    float td = _orderDist[i]; _orderDist[i] = _orderDist[best]; _orderDist[best] = td;
                }

                var sec = _orderSec[i];
                // Бюджет maxDraw — на ОСНОВНОЕ поле. Дальний ярус-силуэт в
                // этот счётчик не входит: у него своя, вдесятеро меньшая
                // плотность, и именно он убирает «лысину» вдали.
                int n = Mathf.Min(sec.A.Count, sec.Capacity);
                int main = Mathf.Clamp(sec.MainCount, 0, n);
                if (drawn > 0 && _lastVisible + main > maxDraw) continue;
                DrawSector(sec, n);
                _lastVisible += main;
                _lastDrawn += n;
                _lastSectors++;
                drawn++;
            }

            // Раз в 5 секунд — короткая сводка в Console. Если трава «пропала»,
            // по ней сразу видно, на каком этапе: собрано 0, не видно из-за
            // куллинга или ушло в GPU, но не рисуется.
            if (showStats)
            {
                _statsTimer += Time.unscaledDeltaTime;
                if (_statsTimer > 5f)
                {
                    _statsTimer = 0f;
                    int total = 0, mains = 0;
                    for (int i = 0; i < _sectors.Length; i++)
                    {
                        total += _sectors[i].A.Count;
                        mains += _sectors[i].MainCount;
                    }
                    Debug.Log($"[ВЭУ] трава: участков {_sectors.Length}, собрано {total} " +
                              $"(поле {mains}), в кадре {_lastSectors} участков / " +
                              $"{_lastDrawn} кустиков, камера {( _cam != null ? _cam.name : "нет")}");
                }
            }
        }

        float _statsTimer;
        int _lastDrawn, _lastSectors;

        void DrawSector(Sector sec, int n)
        {
            if (n <= 0) return;
            // У каждого сектора свой блок аргументов (5 uint). Смещение
            // инстансов — его постоянный диапазон в общем буфере, поэтому
            // данные не копируются вообще.
            if (sec.Data == null)
            {
                // Буфер ровно под ёмкость участка: адресация в шейдере
                // начинается с нуля, за границы ничего не выходит.
                sec.Data = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                                              Mathf.Max(1, sec.Capacity) * 2, sizeof(float) * 4);
                sec.PendingUpload = sec.A.Count > 0;
            }

            if (sec.Args == null)
            {
                sec.Args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments,
                                              1, 5 * sizeof(uint));
                _argsBuffers.Add(sec.Args);
                sec.ArgsN = -1;
            }
            // Блок аргументов переписываем только когда он реально изменился:
            // в обычном кадре ничего не меняется, и в GPU не уходит ни одного
            // SetData. Раньше писался каждый кадр на каждый участок — это и
            // была «мелочь», которая подъедала кадр.
            if (sec.ArgsN != n)
            {
                _argsCache[0] = _bladeMesh != null ? (uint)_bladeMesh.GetIndexCount(0) : 12u;
                _argsCache[1] = (uint)n;
                _argsCache[2] = _bladeMesh != null ? (uint)_bladeMesh.GetIndexStart(0) : 0u;
                _argsCache[3] = 0u;                // смещения нет: свой буфер
                _argsCache[4] = 0u;
                // Буфер участка целиком = один блок аргументов, поэтому
                // смещение всегда 0 и никакой арифметики со страйдом.
                sec.Args.SetData(_argsCache);
                sec.ArgsN = n;
            }

            var bounds = new Bounds(new Vector3(sec.Center.x, HeightAt(sec.Center.x, sec.Center.y),
                                                sec.Center.y),
                                    Vector3.one * (_sectorSize * 3f + 40f));

            // У каждого участка СВОЯ копия материала: материал хранит ссылку на
            // буфер инстансов, и с общим материалом все участки рисовались бы
            // из одного буфера (то есть первые N кустиков повторялись бы по
            // всему полю). Копия весит копейки, шейдер общий.
            if (sec.Mat == null)
            {
                sec.Mat = new Material(_material) { name = "M_grass_sector" };
                sec.Mat.hideFlags = HideFlags.DontSave;
            }
            sec.Mat.SetBuffer(MatrixId, sec.Data);

#pragma warning disable CS0618
            Graphics.DrawMeshInstancedIndirect(
                _bladeMesh, 0, sec.Mat, bounds,
                sec.Args, 0,
                null, ShadowCastingMode.Off, false, 0,
                _cam != null ? _cam : null);
#pragma warning restore CS0618
        }

        /// <summary>
        /// Буферы данных участков.
        ///
        /// У каждого участка свой буфер инстансов и свой блок аргументов:
        /// общий буфер с диапазонами требует ручной арифметики смещений, а
        /// ошибка в ней оставляет блок с нулём инстансов или уводит чтение
        /// за конец буфера — трава исчезает без единой строчки в Console.
        /// С отдельным буфером смещение всегда 0.
        /// </summary>
        void EnsureBuffers()
        {
            // Буферов инстансов теперь столько же, сколько участков, и они
            // создаются на месте (см. DrawSector). Здесь только следим, чтобы
            // у каждого участка хватало ёмкости.
            for (int i = 0; i < _sectors.Length; i++)
            {
                var sec = _sectors[i];
                if (sec.Data != null && sec.Capacity > 0 && sec.BuiltCap >= sec.Capacity) continue;
                if (sec.Data != null) { sec.Data.Release(); sec.Data = null; }
                sec.Data = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                                              Mathf.Max(1, sec.Capacity) * 2, sizeof(float) * 4);
                sec.BuiltCap = sec.Capacity;
                sec.PendingUpload = sec.A.Count > 0;
            }
        }

        void ReleaseBuffers()
        {
            for (int i = 0; i < _sectors.Length; i++)
            {
                var sec = _sectors[i];
                if (sec == null) continue;
                if (sec.Data != null) { sec.Data.Release(); sec.Data = null; }
                sec.BuiltCap = 0;
            }
            if (_argsBuffers != null)
            {
                for (int i = 0; i < _argsBuffers.Count; i++)
                    if (_argsBuffers[i] != null) _argsBuffers[i].Release();
                _argsBuffers.Clear();
            }
            // ссылки в участках больше не действительны
            for (int i = 0; i < _sectors.Length; i++)
            {
                var sec = _sectors[i];
                if (sec == null) continue;
                sec.Args = null;
                sec.ArgsN = -1;
                if (sec.Mat != null)
                {
                    if (Application.isPlaying) Destroy(sec.Mat); else DestroyImmediate(sec.Mat);
                    sec.Mat = null;
                }
            }
        }

        /// <summary>Загрузить собранные данные сектора в его диапазон буфера.</summary>
        void PushSectorData(Sector sec)
        {
            if (sec.Data == null || sec.A.Count == 0) return;
            int n = Mathf.Min(Mathf.Min(sec.A.Count, sec.B.Count), sec.Capacity);
            if (n <= 0) return;
            if (_uploadPair.Length < n * 2) _uploadPair = new Vector4[n * 2];
            // 2 float4 на кустик, подряд: A[i], B[i]
            int idx = 0;
            for (int i = 0; i < n; i++)
            {
                _uploadPair[idx++] = sec.A[i];
                _uploadPair[idx++] = sec.B[i];
            }
            // свой буфер → смещение 0, данные начинаются с нуля
            sec.Data.SetData(_uploadPair, 0, 0, idx);
        }

        Vector4[] _uploadPair = new Vector4[0];


        public float HeightAt(float x, float z)
        {
            float h = terrain != null ? terrain.HeightAt(x, z) : 0f;
            if (pads == null) return h;
            for (int i = 0; i < pads.Length; i++)
            {
                var p = pads[i];
                float dx = x - p.x, dz = z - p.z;
                float d = Mathf.Sqrt(dx * dx + dz * dz);
                if (d > PAD_FLAT + PAD_BLEND) continue;
                float w = d <= PAD_FLAT ? 1f
                        : 1f - Mathf.SmoothStep(0f, 1f, (d - PAD_FLAT) / PAD_BLEND);
                h = Mathf.Lerp(h, p.y, w);
            }
            return h;
        }

        /// <summary>Пересобрать траву вокруг игрока (меню 5б).</summary>
        public void RebuildAroundPlayer()
        {
            // Пометки хватает: секторы пересоберутся не все сразу, а по
            // sectorsPerFrame за кадр — без фриза даже после телепорта.
            for (int i = 0; i < _sectors.Length; i++)
                if (_sectors[i] != null) _sectors[i].Dirty = true;
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.4f, 0.9f, 0.4f, 0.5f);
            Gizmos.DrawWireSphere(transform.position, viewDistance);
        }
    }
}
