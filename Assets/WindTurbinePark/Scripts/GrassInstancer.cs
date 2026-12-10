using System;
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
    /// Плотность адаптивная: ближнее кольцо гуще, дальнее реже. Набор кустиков
    /// считает GrassCells и хранит ПО ЯЧЕЙКАМ 12 м: при шаге игрока в соседнюю
    /// ячейку ничего не пересоздаётся целиком — готовые ячейки остаются, а новые
    /// и сменившие кольцо досчитываются понемногу каждый кадр (бюджет в миллисекундах).
    /// Раньше здесь была полная пересборка ~130 тысяч кустиков за один кадр —
    /// это и был лаг на границе ячейки.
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
        [Tooltip("Травинок на 1 м² в самом дальнем кольце — совсем редкие кустики, " +
                 "но они есть: «поле» не обрывается на горизонте в плоскую заливку")]
        public float edgeDensity = 0.45f;

        [Header("Дальность")]
        [Tooltip("Радиус травы вообще, м. За ним поле дорисовывается на текстуре земли " +
                 "силуэтом травы и мягкой дымкой, поэтому край круга в кадре не читается. " +
                 "Помните: ячеек и работы растёт как квадрат радиуса — при 190 м трава " +
                 "догоняла машину на 88 км/ч четыре секунды.")]
        public float viewDistance = 160f;
        [Tooltip("Радиус кольца, где трава крупная и плотная, м")]
        public float closeDistance = 10f;
        [Tooltip("Радиус ближнего кольца, м")]
        public float nearDistance = 30f;
        [Tooltip("Радиус среднего кольца, м")]
        public float midDistance = 60f;
        [Tooltip("Радиус дальнего кольца, м (дальше — самые редкие кустики до viewDistance)")]
        public float farDistance = 110f;
        [Tooltip("Размер ячейки поля, м")]
        public float cellSize = 12f;
        [Tooltip("Предел кустиков в буфере (дальше — режем по дистанции)")]
        public int maxInstances = 165000;
        [Tooltip("Предел кустиков, которые рисуются в одном кадре. От него считается и " +
                 "плотность каждой ступени (FitDensities): при нехватке бюджета редеют " +
                 "дальние кольца по всей площади, а не обрываются на отсечке. Держим его " +
                 "в прежних пределах: больше инстансов — медленнее кадр без выигрыша в картинке.")]
        public int maxDraw = 85000;

        [Header("Пересборка")]
        [Tooltip("Сколько миллисекунд за кадр можно тратить на досчёт новых ячеек травы. Больше — трава у края круга " +
                 "появляется быстрее при быстрой езде, но кадр чуть дольше.")]
        [Range(0.2f, 8f)] public float generationBudgetMs = 2.5f;
        [Tooltip("Не растить траву на дорогах и площадках под ВЭУ. Раньше маска не срабатывала (ошибка в Mathf.SmoothStep), " +
                 "и трава торчала сквозь полотно.")]
        public bool cutRoads = true;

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
        int _argsInstanceCount = -1;
        int _builtCap = -1;

        // --- данные поля --------------------------------------------------
        // Кустики считает и хранит GrassCells (по ячейкам 12 м). Куллинг тоже по ячейкам:
        // проверяем 1 ячейку вместо 300 кустиков — это и есть «дешёвый фрустум-куллинг».
        readonly GrassCells _cells = new GrassCells();
        Func<float, float, float> _heightFn;
        Vector4[] _upload = new Vector4[0];           // видимые кустики текущего кадра (2 float4 на кустик)
        readonly Plane[] _planes = new Plane[6];
        int _planeCount;
        bool _built;

        static readonly int MatrixId = Shader.PropertyToID("_GrassMatrix");
        static readonly int PlayerPosId = Shader.PropertyToID("_PlayerPos");
        static readonly int CarAId = Shader.PropertyToID("_GrassCarA");
        static readonly int CarBId = Shader.PropertyToID("_GrassCarB");

        // «Лысый» прямоугольник под машиной: без него кустики торчат сквозь пол салона и днище.
        // Машина сама сообщает свой габарит каждый кадр (UazVehicleVisuals); нет машины — прямоугольник нулевой.
        static Vector4 s_carA;
        static Vector4 s_carB;
        static Vector4 s_lamp0, s_lamp1, s_lampDir;

        /// <summary>Пара фар для травы: свет у инстансированного меша не всегда попадает в список источников URP.</summary>
        public static void SetGrassHeadlights(Vector3 left, Vector3 right, Vector3 forward, float range, float intensity)
        {
            s_lamp0 = new Vector4(left.x, left.y, left.z, intensity);
            s_lamp1 = new Vector4(right.x, right.y, right.z, intensity);
            s_lampDir = new Vector4(forward.x, forward.y, forward.z, range);
        }
        public static void ClearGrassHeadlights()
        {
            s_lamp0 = Vector4.zero; s_lamp1 = Vector4.zero; s_lampDir = Vector4.zero;
        }
        static GrassInstancer s_active;
        GrassTracks _tracks;
        GrassCarpet _carpet;
        Texture2D _trackTexture;
        float _nextTrackUpload;

        /// <summary>Запись контакта колеса в кэш травы, без пересоздания инстансов.</summary>
        public static void MarkWheel(Vector3 from, Vector3 to, Vector3 direction)
        {
            if (s_active == null) return;
            if (s_active._tracks == null) s_active._tracks = new GrassTracks();
            s_active._tracks.Mark(from, to, direction, Time.time);
        }

        // --- кэш uniform-значений материала ---------------------------------
        static readonly int Lamp0Id = Shader.PropertyToID("_GrassLamp0");
        static readonly int Lamp1Id = Shader.PropertyToID("_GrassLamp1");
        static readonly int LampDirId = Shader.PropertyToID("_GrassLampDir");
        static readonly int LodDistancesId = Shader.PropertyToID("_GrassLodDistances");
        static readonly int LodDensitiesId = Shader.PropertyToID("_GrassLodDensities");
        static readonly int GrassViewId = Shader.PropertyToID("_GrassView");
        static readonly int GrassEdgeId = Shader.PropertyToID("_GrassEdge");
        readonly System.Collections.Generic.Dictionary<int, Vector4> _lastVec =
            new System.Collections.Generic.Dictionary<int, Vector4>(8);

        void SetV(int id, Vector4 v)
        {
            Vector4 prev;
            if (_lastVec.TryGetValue(id, out prev) && (prev - v).sqrMagnitude < 1e-8f) return;
            _lastVec[id] = v;
            _material.SetVector(id, v);
        }

        void UploadTracks()
        {
            if (_tracks == null || !_tracks.HasMarks)
            {
                _material.SetVector("_GrassTrackArea", Vector4.zero);
                return;
            }
            if (_trackTexture == null)
            {
                _trackTexture = new Texture2D(GrassTracks.Size, GrassTracks.Size, TextureFormat.RGBA32, false, true);
                _trackTexture.filterMode = FilterMode.Bilinear;
                _trackTexture.wrapMode = TextureWrapMode.Repeat;
                _nextTrackUpload = 0f;
            }
            if (Time.time >= _nextTrackUpload)
            {
                _tracks.Refresh(Time.time);
                _trackTexture.SetPixels32(_tracks.Pixels);
                _trackTexture.Apply(false, false);
                _nextTrackUpload = Time.time + 0.2f;
            }
            if (!_tracks.HasMarks)
            {
                _material.SetVector("_GrassTrackArea", Vector4.zero);
                return;
            }
            _material.SetTexture("_GrassTracks", _trackTexture);
            Vector3 center = _tracks.Center;
            _material.SetVector("_GrassTrackArea", new Vector4(center.x, center.z, GrassTracks.Extent, 1f));
        }

        /// <summary>Не рисовать траву внутри прямоугольника: центр, куда смотрит нос, полуширина и полудлина, м (плоскость XZ).</summary>
        public static void SetClearBox(Vector3 center, Vector3 forward, float halfWidth, float halfLength)
        {
            Vector3 f = new Vector3(forward.x, 0f, forward.z);
            if (f.sqrMagnitude < 1e-6f) f = Vector3.forward;
            f.Normalize();
            s_carA = new Vector4(center.x, center.z, f.x, f.z);
            s_carB = new Vector4(halfWidth, halfLength, 0f, 0f);
        }

        /// <summary>Убрать «лысый» прямоугольник (машины нет).</summary>
        public static void ClearClearBox()
        {
            s_carA = Vector4.zero;
            s_carB = Vector4.zero;
        }

        const float PAD_FLAT = 14.5f;
        const float PAD_BLEND = 10f;

        Camera _cam;

        /// <summary>Сколько кустиков реально ушло в GPU в прошлом кадре.</summary>
        public int Stats { get; private set; }
        int _lastVisible;

        void OnEnable()
        {
            ClearClearBox();
            s_active = this;
            ConfigureDistantMeadow();
            Build();
        }

        void ConfigureDistantMeadow()
        {
            var field = GameObject.Find("Field");
            if (field == null) return;
            var renderer = field.GetComponent<MeshRenderer>();
            if (renderer == null || renderer.sharedMaterial == null ||
                !renderer.sharedMaterial.HasProperty("_DistantMeadow")) return;
            var block = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(block);
            block.SetFloat("_DistantMeadow", 1f);
            renderer.SetPropertyBlock(block);
        }

        void OnDisable()
        {
            ReleaseBuffers();
            if (s_active == this) s_active = null;
            if (_trackTexture != null) Destroy(_trackTexture);
            _trackTexture = null;
            _tracks = null;
            if (_material != null) _material.SetVector("_GrassTrackArea", Vector4.zero);
        }

        // ---------------------------------------------------------------
        //  Построение
        // ---------------------------------------------------------------
        public void Build()
        {
            ResolveRefs();
            // ДИАГНОСТИКА. Раньше эти два случая писали LogWarning, который в
            // бурном потоке Console легко пропустить, — и «трава пропала» выглядело
            // необъяснимо. Теперь это LogError с точным адресом причины.
            if (grassShader == null)
            {
                Debug.LogError("[ВЭУ] шейдер травы WindTurbinePark/Grass НЕ НАЙДЕН — трава не рисуется. " +
                               "Проверьте, что Assets/WindTurbinePark/Shaders/GrassTuft.shader импортирован.");
                return;
            }
            if (!grassShader.isSupported)
            {
                // именно отсюда берётся «розовое пятно вместо травы»: Unity рисует
                // материал внутренним ErrorShader'ом. Нужен текст из Console.
                Debug.LogError("[ВЭУ] шейдер травы WindTurbinePark/Grass НЕ СКОМПИЛИРОВАЛСЯ — травы не будет. " +
                               "В Console найдите строку «Shader error in 'WindTurbinePark/Grass'»: " +
                               "в ней указан номер строки — пришлите её, и причина уйдёт за минуту.");
                _built = true;
                return;
            }
            if (bladeTextures == null || bladeTextures.Length == 0)
            {
                Debug.LogError("[ВЭУ] нет текстур травинок (Resources/Grass/tuft_*.png) — трава не рисуется.");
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

            if (_heightFn == null) _heightFn = HeightAt;
            _cells.Clear();
            _built = true;
            EnsureCarpet();
        }

        /// <summary>
        /// Дальний луг (GrassCarpet) на этом же объекте.
        ///
        /// Ставится сам, а не только пунктом меню 6: сцены, собранные прошлыми
        /// версиями, уже лежат на диске, и без этого ковёр появился бы лишь
        /// после повторной сборки сцены — а «трава снова обрывается» выглядело
        /// бы как регресс.
        /// </summary>
        void EnsureCarpet()
        {
            if (_carpet == null) _carpet = GetComponent<GrassCarpet>();
            if (_carpet == null) _carpet = gameObject.AddComponent<GrassCarpet>();
            _carpet.AdoptFrom(this);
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
        //  Каждый кадр: досчёт ячеек в бюджет времени + куллинг + отправка буфера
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

            // Содержимое ячеек зависит от настроек: поменяли в Инспекторе — кэш сбросится и наберётся заново.
            _cells.Configure(MakeParams(), _heightFn, roads, pads);

            // Шаг в соседнюю ячейку НЕ пересоздаёт траву: GrassCells досчитывает только новые ячейки и те, у которых
            // сменилось кольцо плотности, — ближние первыми, в пределах бюджета. Пока у самых ног пусто — бюджет шире.
            float budget = _cells.UrgentPending ? Mathf.Max(3f, generationBudgetMs * 2.5f) : generationBudgetMs;
            _cells.Tick(focus, budget, int.MaxValue);

            // Поворот головы меняет фрустум, поэтому плоскости обновляем всегда (это 6 плоскостей, копейки).
            UpdatePlanes();
            Upload(focus);
            Stats = _lastVisible;
        }

        /// <summary>
        /// Плотности ступеней, подогнанные под бюджет отрисовки.
        ///
        /// ЗАЧЕМ. Раньше плотность каждого кольца задавалась в Инспекторе без
        /// оглядки на бюджет: площадь кольца растёт как квадрат радиуса, поэтому
        /// дальние кольца требовали десятки тысяч кустиков. Бюджет maxDraw
        /// раздавался от близких ячеек к дальним, и там, где он кончался, трава
        /// ОБРЫВАЛАСЬ ровной дугой — дальше была плоская заливка земли
        /// (именно это и было видно «недоработкой» на горизонте).
        ///
        /// ЧТО ДЕЛАЕМ. Разливаем бюджет по кольцам «водой»: ближние кольца
        /// получают свою плотность целиком (в них видно отдельные травинки),
        /// остаток бюджета делится между дальними кольцами — так, чтобы каждое
        /// кольцо было заполнено ПО ВСЕЙ ПЛОЩАДИ. Плотность падает с расстоянием
        /// (это и просили: «чем дальше, тем хуже»), но поле доходит до
        /// viewDistance, и границы в кадре нет.
        /// </summary>
        void FitDensities(out float[] dens)
        {
            // радиусы колец: 0 — до closeDistance, дальше по возрастанию
            float[] r = { closeDistance, nearDistance, midDistance, farDistance, viewDistance };
            float[] configured = { closeDensity, density, midDensity, farDensity, edgeDensity };
            int budget = Mathf.Max(STAGE_MIN, maxDraw);
            dens = new float[StageCount];

            float[] area = new float[StageCount];
            float areaIn = 0f;
            for (int i = 0; i < StageCount; i++)
            {
                float areaOut = Mathf.PI * r[i] * r[i];
                area[i] = Mathf.Max(1f, areaOut - areaIn);
                areaIn = areaOut;
            }

            // 1. Каждое кольцо сначала берёт свою долю бюджета, но не больше,
            //    чем ему нужно при заданной плотности.
            float[] want = new float[StageCount];
            float[] give = new float[StageCount];
            float left = budget;
            for (int i = 0; i < StageCount; i++)
            {
                want[i] = Mathf.Max(0f, configured[i]) * area[i];
                give[i] = Mathf.Min(want[i], budget * StageShare[i]);
                left -= give[i];
            }
            // 2. Остаток делим так, чтобы НИ ОДНО кольцо не осталось пустым.
            //
            //    Раньше остаток отдавался «первому, кому не хватило» — то есть
            //    ближним, у которых `want − give` большое. Дальнее кольцо после
            //    этого оставалось на голодном пайке (0.04 кустика на м² — это
            //    одна травинка на 25 м²), и даль снова выглядела лысой.
            //
            //    Теперь остаток получают те, у кого плотность ниже своей
            //    ПРОСЬБЫ, — от ближних к дальним. Порядок всё равно в пользу
            //    ближнего плана, но пустых колец не остаётся.
            for (int i = 0; i < StageCount && left > 1f; i++)
            {
                float extra = Mathf.Min(left, want[i] - give[i]);
                if (extra <= 0f) continue;
                give[i] += extra;
                left -= extra;
            }
            // 2а. Если после этого дальние всё ещё сильно ниже своей просьбы —
            //     добираем из излишка среднего кольца (у него плотность выше
            //     собственной просьбы за счёт доли бюджета).
            for (int i = StageCount - 1; i >= 3; i--)
            {
                float need = Mathf.Min(want[i], budget * StageShare[i] * 1.6f) - give[i];
                if (need <= 1f) continue;
                for (int k = 2; k >= 0 && need > 1f; k--)
                {
                    float spare = give[k] - want[k] * 0.85f;
                    if (spare <= 1f) continue;
                    float move = Mathf.Min(spare, need);
                    give[k] -= move;
                    give[i] += move;
                    need -= move;
                }
            }

            for (int i = 0; i < StageCount; i++)
            {
                dens[i] = give[i] / area[i];
                // страховка от нуля: на краю поля пусть будет хотя бы что-то,
                // иначе получится ровно та «пустая заливка», которую убираем
                if (configured[i] > 0f && dens[i] < MinDensity[i]) dens[i] = MinDensity[i];
            }
        }

        /// <summary>
        /// Доля бюджета отрисовки, которую ступень забирает в первую очередь.
        ///
        /// Середина (30…60 м) получает почти столько же, сколько ближний план:
        /// именно это кольцо закрывает половину кадра при обзоре с земли.
        /// Дальние кольца берут мало — вдали трава читается как силуэт.
        /// </summary>
        static readonly float[] StageShare = { 0.26f, 0.30f, 0.26f, 0.12f, 0.06f };

        /// <summary>Во сколько раз режем плотность колец за farDistance.</summary>
        const float FarRingScale = 0.65f;

        /// <summary>Ниже этой плотности ступень не опускаем (кустиков на м²).</summary>
        static readonly float[] MinDensity = { 12f, 4f, 1.2f, 0.25f, 0.06f };

        GrassParams MakeParams()
        {
            GrassParams p = new GrassParams();
            // плотности подгоняются под бюджет отрисовки, чтобы поле доходило
            // до горизонта целиком, а не обрывалось на «отсечке» бюджета
            float[] fitted;
            FitDensities(out fitted);
            _fittedDensities = fitted;      // пригодятся при отправке uniform'ов
            p.closeDensity = fitted[0];
            p.density = fitted[1];
            p.midDensity = fitted[2];
            // ДАЛЬНИЙ ПЛАН БЕРЁТ ВДВОЕ МЕНЬШЕ. Трава за ~100 м — это уже
            // отдельные точки: там дорога не плотность, а сам факт «поле не
            // кончилось». Бюджет, освободившийся у дальних колец, уходит в
            // среднее (30…60 м), которое закрывает половину кадра.
            p.farDensity = fitted[3] * FarRingScale;
            p.edgeDensity = fitted[4] * FarRingScale;
            p.closeDistance = closeDistance;
            p.nearDistance = nearDistance;
            p.midDistance = midDistance;
            p.farDistance = farDistance;
            p.viewDistance = viewDistance;
            p.cellSize = cellSize;
            p.maxInstances = maxInstances;
            p.bladeSize = bladeSize;
            p.heightVariation = heightVariation;
            p.widthVariation = widthVariation;
            p.hasFlowers = HasFlowers;
            p.flowerShare = flowerShare;
            p.flowerHeight = flowerHeight;
            p.cutRoads = cutRoads;
            return p;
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
        //  Загрузка в GPU (только видимое)
        // ---------------------------------------------------------------
        /// <summary>
        /// Сколько кустиков ячейка отдаёт в кадр и насколько выросла её проявленная доля.
        /// Вынесено из Upload отдельным методом, чтобы это правило можно было проверить
        /// в стенде без Unity (tools/csharp/sim, сценарий grassvisible).
        /// ПОЧЕМУ НЕНУЛЕВОЙ МИНИМУМ: Mathf.FloorToInt(0.98) == 0, и раньше ячейка с
        /// такой долей возвращала 0, а вызывающий код на «take <= 0» прерывал перебор
        /// ВСЕХ остальных ячеек — трава не рисовалась вообще.
        /// </summary>
        /// <param name="cell">ячейка травы</param>
        /// <param name="grow">доля сглаживания за кадр (0…1)</param>
        /// <param name="budgetLeft">сколько кустиков ещё влезает в бюджет отрисовки</param>
        public static int RevealStep(GrassCells.Cell cell, float grow, int budgetLeft)
        {
            if (cell == null || cell.count <= 0 || cell.data == null) return 0;
            if (cell.shown < cell.count - 0.5f)
                cell.shown = Mathf.Lerp(cell.shown, cell.count, grow);
            if (cell.shown < 1f) cell.shown = 1f;
            int take = Mathf.Min(Mathf.FloorToInt(cell.shown), budgetLeft);
            return take > 0 ? take : 0;
        }

        // ---------------------------------------------------------------
        //  Ступени детализации (LOD). Каждая ступень — своё кольцо дальности,
        //  своя плотность (задаётся в GrassCells.CodeOf) и своя доля бюджета.
        // ---------------------------------------------------------------
        /// <summary>Сколько ступеней деградации травы (0 — у ног, 4 — край поля).</summary>
        public const int StageCount = 5;

        /// <summary>Меньше этого бюджета не имеет смысла рисовать вообще.</summary>
        const int STAGE_MIN = 2000;

        /// <summary>Ширина мягкого края травы, м: у самого viewDistance кустики редеют, а не обрываются.</summary>
        const float EdgeFade = 12f;

        readonly int[] _stageUsed = new int[StageCount];
        /// <summary>Сколько ячеек каждой ступени попало в кадр в прошлом кадре (для HUD и проверок).</summary>
        public readonly int[] AheadCells = new int[StageCount];
        float[] _fittedDensities;

        /// <summary>Ступень ячейки по расстоянию до игрока на момент плана.</summary>
        int StageOf(GrassCells.Cell cell)
        {
            float d = cell.dist;
            if (d < closeDistance) return 0;
            if (d < nearDistance) return 1;
            if (d < midDistance) return 2;
            if (d < farDistance) return 3;
            return 4;
        }

        void Upload(Vector3 focus)
        {
            if (_material == null || _bladeMesh == null) return;

            // БЮДЖЕТ ОТРИСОВКИ + СТУПЕНИ ДЕГРАДАЦИИ.
            //
            // Было: единый бюджет maxDraw, ячейки набирались от близких к дальним,
            // и на «отсечке» трава ОБРЫВАЛАСЬ ровной линией: ближние 35 м —
            // подробный луг, дальше — плоская зелёная земля (это и было видно
            // «недоработкой» на горизонте). При этом дальние ячейки строились
            // с той же плотностью, что и ближние, то есть бюджет тратился на
            // кустики, до которых дело не доходило.
            //
            // Стало: у каждого кольца СВОЯ плотность, подобранная так, чтобы
            // суммы по всей площади хватало на весь бюджет (FitDensities).
            //   0 — крупные кустики у ног   (до closeDistance),
            //   1 — ближнее кольцо          (до nearDistance),
            //   2 — среднее кольцо          (до midDistance),
            //   3 — дальнее кольцо          (до farDistance),
            //   4 — край поля               (до viewDistance).
            // Дальние ступени заметно реже и мельче (это делает шейдер), но
            // занимают ВСЮ площадь кольца, поэтому поле доходит до viewDistance
            // и в кадре нет линии обрыва.
            int budget = Mathf.Max(STAGE_MIN, maxDraw);
            EnsureBuffers(budget);
            for (int i = 0; i < _stageUsed.Length; i++) _stageUsed[i] = 0;
            // ячеек впереди по ходу движения — для отчёта и проверок
            for (int i = 0; i < AheadCells.Length; i++) AheadCells[i] = 0;
            if (_upload.Length < budget * 2) _upload = new Vector4[budget * 2];

            // ---- фрустум-куллинг по ЯЧЕЙКАМ -------------------------------
            // Проверяем не 300 кустиков по отдельности, а одну ячейку 12×12 м.
            // Видимые ячейки копируются в массив подряд (Array.Copy — это memcpy), а DrawMeshInstancedIndirect
            // рисует ровно столько инстансов, сколько реально в кадре.
            // ПЛАВНОЕ ПОЯВЛЕНИЕ. Раньше ячейка появлялась сразу целиком: пока
            // её считали, травы не было, потом раз — 300 кустиков. На шаге
            // игрока это читалось как дёргание. Теперь у каждой ячейки есть
            // «проявленная» доля, которая догоняет настоящую за ~0.35 с.
            // сглаживание по времени, а не «+N за кадр»: при просадке FPS доля
            // всё равно догоняет цель плавно, без рывка
            float grow = Mathf.Clamp01(Time.deltaTime * 6f);
            int n = 0;
            List<GrassCells.Cell> order = _cells.Order;
            for (int c = 0; c < order.Count; c++)
            {
                GrassCells.Cell cell = order[c];
                if (cell.count <= 0 || cell.data == null) continue;
                // ВАЖНО: y — реальная высота земли в этой ячейке, а не 0!
                // Игрок стоит на 100+ м, и проверка точки на y=0 отсекала все
                // ячейки нижней плоскостью камеры: трава появлялась только
                // когда смотришь вниз.
                if (!CellVisible(new Vector3(cell.x, cell.groundY, cell.z), cellSize * 0.75f + 2f)) continue;
                int stage = StageOf(cell);
                // Мягкий край поля: последние метры перед viewDistance ячейка
                // отдаёт не всё, что насчитано, а долю — трава редеет, а не
                // обрывается ножом по кругу.
                int take = RevealStep(cell, grow, budget - n);
                if (take <= 0) continue;
                if (stage == StageCount - 1)
                {
                    // край: доля от дальности, чтобы не было круглой границы
                    float d = Mathf.Sqrt((cell.x - focus.x) * (cell.x - focus.x) +
                                         (cell.z - focus.z) * (cell.z - focus.z));
                    float edge = Mathf.Clamp01((viewDistance - d) / EdgeFade);
                    take = Mathf.Min(take, Mathf.Max(0, Mathf.FloorToInt(take * edge)));
                    if (edge <= 0f) continue;
                }
                Array.Copy(cell.data, 0, _upload, n * 2, take * 2);
                n += take;
                _stageUsed[stage] += take;
                AheadCells[stage]++;
                if (n >= budget) break;
            }

            _lastVisible = n;
            if (n > 0) _instanceBuffer.SetData(_upload, 0, 0, n * 2);

            // ОПТИМИЗАЦИЯ: буфер аргументов пересылаем только при смене
            // количества кустиков — при спокойной камере число не меняется
            // кадр к кадру, а SetData каждый кадр стоит времени в горячем пути.
            if (n != _argsInstanceCount)
            {
                _argsInstanceCount = n;
                _args[1] = (uint)n;
                _argsBuffer.SetData(_args);
            }

            Vector3 pp = player != null ? player.position : focus;
            // ОПТИМИЗАЦИЯ: параметры материала обновляем только при изменении.
            // Такие вещи, как плотности, дистанции и цвет фар, меняются редко,
            // а SetVector каждый кадр — это лишняя работа в горячем пути.
            SetV(PlayerPosId, new Vector4(pp.x, pp.y, pp.z, playerRadius));
            SetV(CarAId, s_carA);
            SetV(CarBId, s_carB);
            SetV(Lamp0Id, s_lamp0);
            SetV(Lamp1Id, s_lamp1);
            SetV(LampDirId, s_lampDir);
            UploadTracks();
            // мягкий край поля: последние 12 м кустики уходят в землю
            SetV(LodDistancesId, new Vector4(closeDistance, nearDistance, midDistance, farDistance));
            // ВАЖНО: шейдер прячет кустик по lodFade = (плотность - ранг) — ранг
            // считается от ПОДОГНАННОЙ плотности (см. FitDensities), поэтому и
            // сюда надо отдавать подогнанные значения, а не настройки Инспектора.
            // Иначе шейдер и CPU по-разному считают, что видно.
            float[] fd = _fittedDensities;
            if (fd == null) { FitDensities(out fd); _fittedDensities = fd; }
            SetV(LodDensitiesId, new Vector4(fd[0], fd[1], fd[2], fd[3]));
            // пятая ступень: плотность края + радиус травы + ширина мягкого края
            SetV(GrassEdgeId, new Vector4(fd[4], viewDistance, EdgeFade, 0f));
            SetV(GrassViewId, new Vector4(nearDistance, viewDistance, viewDistance, EdgeFade));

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
            _argsInstanceCount = 0;   // после пересоздания буфера значение всё равно уйдёт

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
            _cells.Clear();
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.4f, 0.9f, 0.4f, 0.5f);
            Gizmos.DrawWireSphere(transform.position, viewDistance);
        }
    }
    /// <summary>Ограниченная карта недавних следов: 64 м, 25 см/пиксель, без аллокаций на отметку.</summary>
    public sealed class GrassTracks
    {
        public const int Size = 256;
        public const float Extent = 30f;
        const float Cell = 0.25f;
        public const float Lifetime = 25f;
        readonly float[] _time = new float[Size * Size];
        readonly int[] _x = new int[Size * Size];
        readonly int[] _z = new int[Size * Size];
        readonly byte[] _dx = new byte[Size * Size];
        readonly byte[] _dz = new byte[Size * Size];
        public readonly Color32[] Pixels = new Color32[Size * Size];
        public Vector3 Center { get; private set; }
        public bool HasMarks { get; private set; }

        public void Mark(Vector3 from, Vector3 to, Vector3 dir, float now)
        {
            Center = to;
            HasMarks = true;
            float vx = to.x - from.x, vz = to.z - from.z;
            float distance = Mathf.Sqrt(vx * vx + vz * vz);
            // Телепорт или потеря контакта не создаёт полосу через всю карту.
            if (distance > 5f) { from = to; distance = 0f; }
            float length = Mathf.Sqrt(dir.x * dir.x + dir.z * dir.z);
            float dx = length > 0.001f ? dir.x / length : 0f;
            float dz = length > 0.001f ? dir.z / length : 1f;
            byte bx = (byte)Mathf.Clamp(Mathf.RoundToInt((dx * 0.5f + 0.5f) * 255f), 0, 255);
            byte bz = (byte)Mathf.Clamp(Mathf.RoundToInt((dz * 0.5f + 0.5f) * 255f), 0, 255);
            int steps = Mathf.Max(1, Mathf.CeilToInt(distance / 0.12f));
            for (int i = 0; i <= steps; i++)
            {
                float t = (float)i / steps;
                float x = Mathf.Lerp(from.x, to.x, t), z = Mathf.Lerp(from.z, to.z, t);
                int gx = Mathf.FloorToInt(x / Cell), gz = Mathf.FloorToInt(z / Cell);
                for (int zz = gz - 2; zz <= gz + 2; zz++)
                    for (int xx = gx - 2; xx <= gx + 2; xx++)
                    {
                        float ox = (xx + 0.5f) * Cell - x, oz = (zz + 0.5f) * Cell - z;
                        if (ox * ox + oz * oz > 0.33f * 0.33f) continue;
                        int index = (xx & (Size - 1)) + (zz & (Size - 1)) * Size;
                        _x[index] = xx; _z[index] = zz; _time[index] = now + 0.001f;
                        _dx[index] = bx; _dz[index] = bz;
                    }
            }
        }

        public void Refresh(float now)
        {
            HasMarks = false;
            for (int i = 0; i < Pixels.Length; i++)
            {
                if (_time[i] == 0f) { Pixels[i] = new Color32(0, 0, 0, 0); continue; }
                float age = Mathf.Max(0f, now - _time[i]);
                float x = (_x[i] + 0.5f) * Cell - Center.x;
                float z = (_z[i] + 0.5f) * Cell - Center.z;
                // Удаление выходящих точек предотвращает ложные следы при повторе текстуры.
                if (age >= Lifetime || Mathf.Abs(x) > Extent || Mathf.Abs(z) > Extent)
                {
                    _time[i] = 0f; Pixels[i] = new Color32(0, 0, 0, 0); continue;
                }
                HasMarks = true;
                float strength = 1f - Mathf.SmoothStep(0f, 1f, age / Lifetime);
                Pixels[i] = new Color32(_dx[i], _dz[i], (byte)Mathf.Clamp(Mathf.RoundToInt(strength * 255f), 0, 255), 255);
            }
        }
    }

}
