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

        [Header("Диагностика")]
        public bool showStats = true;

        // --- GPU-буферы ---------------------------------------------------
        GraphicsBuffer _instanceBuffer;      // 2 float4 на кустик
        GraphicsBuffer _argsBuffer;          // аргументы для старого API
        Material _material;
        Mesh _bladeMesh;
        readonly uint[] _args = new uint[5];
        int _builtCap = -1;

        // --- данные поля --------------------------------------------------
        readonly List<Vector4> _data = new List<Vector4>();   // xyz + масштаб по высоте
        readonly List<Vector4> _data2 = new List<Vector4>();  // поворот, фаза, ширина, вариант
        // куллинг работает по ячейкам, а не по кустикам: проверяем 1 ячейку
        // вместо 300 кустиков — это и есть «дешёвый фрустум-куллинг»
        readonly List<Vector4> _cellBounds = new List<Vector4>();  // x, z, радиус, —
        readonly List<Vector2Int> _cellRange = new List<Vector2Int>(); // начало, количество
        readonly List<Vector4> _upload = new List<Vector4>();
        readonly Plane[] _planes = new Plane[6];
        int _planeCount;
        Vector2Int _cell = new Vector2Int(int.MinValue, int.MinValue);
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
            _cell = new Vector2Int(int.MinValue, int.MinValue);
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

            Vector3 focus = player != null ? player.position : (transform.position);
            var cell = new Vector2Int(Mathf.FloorToInt(focus.x / cellSize),
                                      Mathf.FloorToInt(focus.z / cellSize));
            bool cellChanged = cell != _cell;
            // Гистерезис: пересборка только когда игрок ушёл от центра ячейки
            // дальше 30% её размера. Иначе на границе трава мигает при дрожании.
            if (cellChanged)
            {
                float cx = (cell.x + 0.5f) * cellSize;
                float cz = (cell.y + 0.5f) * cellSize;
                // Центр ячейки далеко от игрока (он у края) — пересобираем сразу,
                // иначе весь круг травы смещён вбок на пол-ячейки.
                if (Mathf.Abs(focus.x - cx) < cellSize * 0.30f &&
                    Mathf.Abs(focus.z - cz) < cellSize * 0.30f && _data.Count > 0)
                    cellChanged = false;
                else
                {
                    _cell = cell;
                    FillCells(focus);
                }
            }

            // Поворот головы меняет фрустум, поэтому плоскости обновляем всегда
            // (это 6 плоскостей, копейки). Сборку травы — только по смене ячейки,
            // чтобы бег не пересобирал список каждый кадр.
            UpdatePlanes();
            Upload(focus, cellChanged);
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
        //  Заполнение ячеек вокруг игрока
        // ---------------------------------------------------------------
        void FillCells(Vector3 focus)
        {
            _data.Clear();
            _data2.Clear();
            _cellBounds.Clear();
            _cellRange.Clear();

            // Ячейки собираем КОЛЬЦАМИ от игрока (по возрастанию дистанции):
            // тогда в списке сначала ближние, а обрезка по maxDraw отбрасывает
            // дальние — ближний план никогда не пропадает.
            int cells = Mathf.CeilToInt(viewDistance / cellSize) + 1;
            int rings = cells + 1;
            for (int ring = 0; ring <= rings; ring++)
            {
            for (int cz = -ring; cz <= ring; cz++)
            {
                for (int cx = -ring; cx <= ring; cx++)
                {
                    // на каждом шаге — только внешнее кольцо квадрата
                    if (ring > 0 && Mathf.Abs(cx) != ring && Mathf.Abs(cz) != ring) continue;
                    float centerX = (_cell.x + cx + 0.5f) * cellSize;
                    float centerZ = (_cell.y + cz + 0.5f) * cellSize;
                    float dx = centerX - focus.x, dz = centerZ - focus.z;
                    float dist = Mathf.Sqrt(dx * dx + dz * dz);
                    if (dist > viewDistance + cellSize * 0.5f) continue;

                    // Четыре кольца: у самых ног трава крупная и плотная,
                    // дальше реже. Иначе на открытом поле видна граница
                    // «травяного круга».
                    float dens = dist < closeDistance ? closeDensity
                               : dist < nearDistance ? density
                               : dist < midDistance ? midDensity
                               : farDensity;
                    AddCell(centerX, centerZ, dens, dist < nearDistance);
                }
            }
            }
        }

        /// <param name="dens">травинок на м²</param>
        /// <param name="closeRing">true — крупный ближний ярус (рисуется
        ///        только вблизи), false — мелкий ярус дальних колец</param>
        void AddCell(float cx, float cz, float dens, bool closeRing)
        {
            int start = _data.Count;
            float area = cellSize * cellSize;
            int count = Mathf.RoundToInt(area * dens);
            if (count <= 0) return;

            float half = cellSize * 0.5f;
            // Фиксированная сетка по ячейке: шаг в долях метра, чтобы зависеть
            // не от камеры, а от координат — тогда трава не «мерцает» при беге.
            for (int i = 0; i < count; i++)
            {
                if (_data.Count >= maxInstances) return;

                var hash = new Vector2(
                    Hash(cx, cz, i, 1), Hash(cx, cz, i, 2));
                float x = cx + (hash.x * 2f - 1f) * half;
                float z = cz + (hash.y * 2f - 1f) * half;

                // --- дороги и площадки: на полотне трава не растёт
                // (проверяем до всего остального: отсеянные не тратят буфер)
                if ((roads != null && roads.Count > 0) || (pads != null && pads.Length > 0))
                {
                    if (ParkGround.RoadMask(x, z, roads, pads) > 0.55f) continue;
                }

                float distToPlayer = player != null
                    ? new Vector2(x - player.position.x, z - player.position.z).magnitude
                    : 0f;
                if (distToPlayer > viewDistance) continue;
                if (distToPlayer < playerRadius * 0.6f) continue;  // под ногами не надо

                // --- цветок или трава --------------------------------------
                // Цветы берём по доле flowerShare от общего числа травинок:
                // получается «ромашковый луг» пятнами, а не ровный газон.
                bool flower = HasFlowers && Hash(cx, cz, i, 8) < flowerShare;

                // --- разброс размера ---------------------------------------
                // Множитель симметричный относительно 1: часть травинок ниже,
                // часть выше средней. Раньше разброс был только «вверх» и все
                // кустики выглядели на одно лицо.
                float hVar = 1f + heightVariation * (Hash(cx, cz, i, 3) * 2f - 1f);
                float wVar = 1f + widthVariation * (Hash(cx, cz, i, 6) * 2f - 1f);
                float height = flower ? flowerHeight * (0.85f + 0.3f * Hash(cx, cz, i, 3))
                                      : bladeSize.y * hVar;
                // травинки-малыши: 8% заметно ниже, чтобы ковёр не был стриженым
                if (!flower && Hash(cx, cz, i, 9) > 0.92f) height *= 0.55f;

                // Дальний ярус — крупнее и шире: вдали кустик уменьшается до
                // пары пикселей, и без этого трава «растворяется». Крупный
                // ярус, наоборот, остаётся в реальном масштабе.
                float ringScale = closeRing ? 1f : 1.45f;
                height *= ringScale;
                float width = (flower ? bladeSize.x * 1.25f : bladeSize.x * wVar)
                            * (closeRing ? 1f : 1.25f);

                // Вариант текстуры — ЦЕЛОЕ число 0…7:
                //   0…3 — четыре травинки (tuft_0…3),
                //   4…7 — четыре цветка (tuft_4…7, слоты _MainTex5…8).
                // Раньше здесь была дробь (0.75 шагами), и вариант цветка 1.0
                // при распаковке через frac() давал 0 — цветок рисовался как
                // трава. Теперь пакуем целым числом, потерь нет.
                int variant = flower
                    ? 4 + Mathf.FloorToInt(Hash(cx, cz, i, 7) * 4f)
                    : Mathf.FloorToInt(Hash(cx, cz, i, 7) * 4f);

                // Раскладка буфера (2 float4 на кустик):
                //   m0 = (позиция.xyz, упакованная высота)
                //   m1 = (поворот, фаза ветра, ЯРУС, ширина)
                // Высота кодируется целым числом сантиметров × 8 + вариант:
                // точное целое (не более ~24 000) в float хранится без потерь,
                // а шейдер разбирает его обратно делением на 8.
                int hCm = Mathf.RoundToInt(height * 100f);
                float heightPacked = hCm * 8 + variant;
                Vector3 p = new Vector3(x, HeightAt(x, z) - 0.03f, z);
                _data.Add(new Vector4(p.x, p.y, p.z, heightPacked));
                _data2.Add(new Vector4(
                    Hash(cx, cz, i, 4) * Mathf.PI * 2f,      // поворот
                    Hash(cx, cz, i, 5) * 6.283f,             // фаза ветра
                    closeRing ? 0f : 1f,                     // ярус
                    width));                                 // ширина, м
            }

            int added = _data.Count - start;
            if (added <= 0) return;
            // w — высота земли в центре ячейки (нужна куллингу)
            _cellBounds.Add(new Vector4(cx, cz, cellSize, HeightAt(cx, cz)));
            _cellRange.Add(new Vector2Int(start, added));
        }

        static float Hash(float cx, float cz, int i, int salt)
        {
            // детерминированный «случайный» 0..1 без Random (одинаковый на всех кадрах)
            float v = Mathf.Sin(cx * 127.1f + cz * 311.7f + i * 74.7f + salt * 19.3f) * 43758.5453f;
            return v - Mathf.Floor(v);
        }

        // ---------------------------------------------------------------
        //  Загрузка в GPU (только видимое)
        // ---------------------------------------------------------------
        void Upload(Vector3 focus, bool rebuild)
        {
            if (_material == null || _bladeMesh == null) return;

            EnsureBuffers(Mathf.Max(1, _data.Count));

            // ---- фрустум-куллинг по ЯЧЕЙКАМ -------------------------------
            // Проверяем не 300 кустиков по отдельности, а одну ячейку 12×12 м.
            // Видимые ячейки копируются в буфер подряд — DrawMeshInstancedIndirect
            // рисует ровно столько инстансов, сколько реально в кадре.
            // БЮДЖЕТ ОТРИСОВКИ. Плотность важна только там, где видно отдельные
            // травинки; вдали хватает «силуэта» (его даёт текстура земли).
            // Поэтому ближний план не обрезаем никогда, а дальний — по
            // оставшемуся бюджету. Ячейки идут в порядке возрастания
            // дистанции (см. FillCells), так что просто «перестаём набирать»
            // — это и есть отсечение самых дальних.
            int budget = Mathf.Max(1000, maxDraw);
            _upload.Clear();
            bool budgetFull = false;
            for (int c = 0; c < _cellBounds.Count; c++)
            {
                var b = _cellBounds[c];
                // ВАЖНО: y — реальная высота земли в этой ячейке, а не 0!
                // Игрок стоит на 100+ м, и проверка точки на y=0 отсекала все
                // ячейки нижней плоскостью камеры: трава появлялась только
                // когда смотришь вниз.
                if (!CellVisible(new Vector3(b.x, b.w, b.y), b.z * 0.75f + 2f)) continue;
                if (budgetFull) continue;
                var rng = _cellRange[c];
                for (int i = rng.x; i < rng.x + rng.y; i++)
                {
                    if (_upload.Count / 2 >= budget)
                    {
                        budgetFull = true;
                        break;
                    }
                    _upload.Add(_data[i]);
                    _upload.Add(_data2[i]);
                }
                if (budgetFull) break;
            }

            int n = _upload.Count / 2;
            _lastVisible = n;
            if (n > 0) _instanceBuffer.SetData(_upload);

            _args[1] = (uint)n;
            _argsBuffer.SetData(_args);

            Vector3 pp = player != null ? player.position : focus;
            _material.SetVector(PlayerPosId, new Vector4(pp.x, pp.y, pp.z, playerRadius));
            // мягкий край поля: последние 12 м кустики уходят в землю
            _material.SetVector("_GrassView",
                new Vector4(nearDistance, viewDistance, viewDistance, 12f));

            var bounds = new Bounds(focus, Vector3.one * viewDistance * 2f);

            // ПОЧЕМУ НЕ RenderMeshIndirect: в Unity 6 он помечен как замена, но
            // требует отдельного #include "UnityIndirect.cginc" в шейдере и,
            // главное, СМЕЩАЕТ отрисовку на bounds.center — трава уехала бы от
            // игрока ровно на его позицию. DrawMeshInstancedIndirect работает
            // с мировыми координатами напрямую, поэтому используем его,
            // а предупреждение об устаревании гасим здесь (оно не про ошибку).
#pragma warning disable CS0618
            Graphics.DrawMeshInstancedIndirect(
                _bladeMesh, 0, _material, bounds,
                _argsBuffer, 0, null, ShadowCastingMode.Off, false, 0,
                _cam != null ? _cam : null);
#pragma warning restore CS0618
        }

        void EnsureBuffers(int capacity)
        {
            // небольшой запас по ёмкости — чтобы не пересоздавать буфер каждый кадр
            int cap = Mathf.NextPowerOfTwo(Mathf.Max(64, capacity));
            if (_instanceBuffer != null && _builtCap >= cap) return;

            ReleaseBuffers();
            _builtCap = cap;
            // 2 float4 на кустик: позиция+высота, и поворот+фаза+ширина+вариант
            _instanceBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cap * 2,
                                                sizeof(float) * 4);
            _argsBuffer = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, 1, 5 * sizeof(uint));

            // аргументы: вершин на кустик, кустиков, первый вершин, первый кустик
            _args[0] = _bladeMesh != null ? (uint)_bladeMesh.GetIndexCount(0) : 12u;   // 12 индексов
            _args[1] = 0;
            _args[2] = _bladeMesh != null ? (uint)_bladeMesh.GetIndexStart(0) : 0u;
            _args[3] = 0;
            _args[4] = 0;
            _argsBuffer.SetData(_args);

            _material.SetBuffer(MatrixId, _instanceBuffer);
        }

        void ReleaseBuffers()
        {
            if (_instanceBuffer != null) { _instanceBuffer.Release(); _instanceBuffer = null; }
            if (_argsBuffer != null) { _argsBuffer.Release(); _argsBuffer = null; }
            _builtCap = -1;
        }

        /// <summary>Высота земли: рельеф + выровненные площадки ВЭУ.</summary>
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
            _cell = new Vector2Int(int.MinValue, int.MinValue);
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.4f, 0.9f, 0.4f, 0.5f);
            Gizmos.DrawWireSphere(transform.position, viewDistance);
        }
    }
}
