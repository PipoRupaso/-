using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WindTurbinePark
{
    /// <summary>
    /// Дальний луг: «ковёр» на GPU вместо кустиков за радиусом инстанс-травы.
    ///
    /// ПОЧЕМУ ОТДЕЛЬНЫЙ КЛАСС. GrassInstancer отвечает за кустики: ячейки,
    /// плотности, куллинг, бюджет. Ковёр — это ровно ДВЕ плитки (ближняя 256 м
    /// и дальняя 3072 м), у которых нет ничего общего с ячейками: ни плотности,
    /// ни генерации, ни CPU-куллинга. Держать это в одном классе значило бы
    /// снова трогать горячий путь травы (820 строк) ради 60 строк нового кода.
    ///
    /// ЧТО РИСУЕТСЯ. Один DrawMeshInstancedIndirect на 8192 квада. Позиции
    /// инстансов не передаются вообще: вершинный шейдер раскладывает их по
    /// сетке сам из номера инстанса, а высоту земли берёт из R8-текстуры
    /// рельефа. То есть на кадр уходит 4 uniform-вектора и ~100 КБ текстуры,
    /// которые и так лежат в видеопамяти.
    ///
    /// ЧТО ДВИЖЕТСЯ. Центр плиток — позиция игрока. Сами плитки при этом
    /// «стоят» в целых клетках: сдвиг берётся кратно клетке (4 м / 48 м), а
    /// текстура мира привязана к абсолютным координатам, поэтому ковёр не
    /// плывёт и не «щёлкает» — двигаются только клетки по краю.
    /// </summary>
    [DisallowMultipleComponent]
    public class GrassCarpet : MonoBehaviour
    {
        [Header("Полосы")]
        [Tooltip("Сторона ближней плитки, м (клетка 4 м). Должна быть кратна клетке")]
        public float nearSide = 256f;
        [Tooltip("Сторона дальней плитки, м (клетка 48 м) — до горизонта")]
        public float farSide = 3072f;
        [Tooltip("Клетка ближней полосы, м. 4 м = 64×64 клетки")]
        public float nearCell = 4f;
        [Tooltip("Клетка дальней полосы, м. 48 м = 64×64 клетки")]
        public float farCell = 48f;
        [Tooltip("Высота «кочек», м: клетка приподнимается на ±половину этого значения")]
        public float bump = 0.22f;

        [Header("Переход")]
        [Tooltip("Ближе этого ковёр не рисуется вовсе, м: там настоящие кустики")]
        public float appearFrom = 40f;
        [Tooltip("Дальше этого ковёр в полную силу, м")]
        public float appearTo = 70f;
        [Tooltip("С этого расстояния дальняя полоса начинает таять, м (её край — 1536 м)")]
        public float fadeFrom = 1300f;
        [Tooltip("Здесь дальняя полоса исчезает совсем, м")]
        public float fadeTo = 1530f;

        [Header("Ссылки")]
        public Shader carpetShader;
        public Texture2D meadowTexture;
        /// <summary>Источник высот. Не UnityEngine.Object — это plain-класс из поля.</summary>
        public TerrainField terrain;
        public Transform player;

        /// <summary>Плитка луга на 8 м — из неё рисуется вся даль.</summary>
        public const string MeadowTexturePath = "field_meadow_far";

        GraphicsBuffer _args;
        Material _material;
        Mesh _quad;
        Texture2D _heightTexture;
        int _heightStamp = int.MinValue;
        bool _ready;
        bool _reported;

        static readonly int NearId = Shader.PropertyToID("_CarpetNear");
        static readonly int FarId = Shader.PropertyToID("_CarpetFar");
        static readonly int ViewId = Shader.PropertyToID("_CarpetView");
        static readonly int PlayerId = Shader.PropertyToID("_PlayerPos");
        static readonly int TerrainId = Shader.PropertyToID("_CarpetTerrain");


        /// <summary>Полное число инстансов: две полосы по 64×64 клетки.</summary>
        public const int NearCells = 64;
        public const int FarCells = 64;

        void OnEnable() { Build(); }

        void OnDisable()
        {
            if (_args != null) { _args.Release(); _args = null; }
            if (_material != null) { Destroy(_material); _material = null; }
            if (_quad != null) { Destroy(_quad); _quad = null; }
            if (_heightTexture != null) { Destroy(_heightTexture); _heightTexture = null; }
            _ready = false;
        }

        void Build()
        {
            if (carpetShader == null) carpetShader = Shader.Find("WindTurbinePark/GrassCarpet");
            if (carpetShader == null || !carpetShader.isSupported)
            {
                // Та же диагностика, что у травы: без внятной строки «трава
                // пропала» выглядит необъяснимо.
                if (!_reported)
                {
                    _reported = true;
                    Debug.LogError("[ВЭУ] шейдер ковра WindTurbinePark/GrassCarpet не найден или не " +
                                   "скомпилировался — дальний луг не рисуется. В Console ищите строку " +
                                   "«Shader error in 'WindTurbinePark/GrassCarpet'» и пришлите её.");
                }
                return;
            }
            if (meadowTexture == null)
            {
                // Плитка лежит в Resources/Grass (unitypack.py копирует её туда
                // из Textures): Resources — единственный путь, который работает
                // и в сцене, и в собранной игре, и в редакторе. По старому пути
                // "Textures/field_meadow_far" загрузка всегда давала null, и
                // дальний луг просто не появлялся.
                meadowTexture = Resources.Load<Texture2D>("Grass/field_meadow_far");
                if (meadowTexture == null)
                    meadowTexture = Resources.Load<Texture2D>("Textures/" + MeadowTexturePath);
            }
            if (meadowTexture == null)
            {
                if (!_reported)
                {
                    _reported = true;
                    Debug.LogWarning("[ВЭУ] нет Resources/Grass/field_meadow_far.png — дальний луг " +
                                     "не рисуется. Прогоните python3 tools/wtg/field.py и " +
                                     "tools/wtg/unitypack.py.");
                }
                return;     // без текстуры ковёр не имеет смысла
            }
            if (terrain == null)
            {
                // TerrainField — не компонент (это класс с массивом высот из
                // field.json), поэтому ParkFind.First<TerrainField>() не годится
                // (CS0311: нет приведения к UnityEngine.Object). Источник —
                // GrassInstancer: у него рельеф уже настроен.
                var grass = ParkFind.First<GrassInstancer>();
                if (grass != null) { terrain = grass.terrain; }
            }
            if (player == null)
            {
                var pc = ParkFind.First<PlayerClimber>();
                if (pc != null) player = pc.transform;
            }

            if (_material == null)
            {
                _material = new Material(carpetShader) { name = "M_grass_carpet" };
                _material.SetTexture("_MainTex", meadowTexture);
                _material.SetFloat("_Bump", bump);
            }
            if (_quad == null) _quad = MakeQuad();

            int total = NearCells * NearCells + FarCells * FarCells;
            if (_args == null)
            {
                _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, 1, 5 * sizeof(uint));
                _args.SetData(new uint[]
                {
                    _quad.GetIndexCount(0), (uint)total, _quad.GetIndexStart(0), 0u, 0u
                });
            }
            _ready = terrain != null && terrain.Ready;
        }

        /// <summary>Один квад в плоскости XZ: 4 вершины, 6 индексов. Больше ничего не нужно.</summary>
        static Mesh MakeQuad()
        {
            var m = new Mesh { name = "GrassCarpetQuad" };
            m.SetVertices(new System.Collections.Generic.List<Vector3>
            {
                new Vector3(-0.5f, 0f, -0.5f),
                new Vector3( 0.5f, 0f, -0.5f),
                new Vector3( 0.5f, 0f,  0.5f),
                new Vector3(-0.5f, 0f,  0.5f),
            });
            m.SetUVs(0, new System.Collections.Generic.List<Vector2>
            {
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f),
            });
            m.SetTriangles(new System.Collections.Generic.List<int> { 0, 2, 1, 0, 3, 2 }, 0);
            // Огромные границы: куллинг делает шейдер по альфе, а не CPU.
            // Если бы границы были честными, Unity отсекала бы ковёр, когда
            // его центр за кадром, — а центр здесь это игрок.
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 8000f);
            return m;
        }

        void LateUpdate()
        {
            if (!_ready)
            {
                Build();
                if (!_ready) return;
            }
            if (player == null) { Build(); if (!_ready) return; }

            Vector3 focus = player.position;
            // Текстура высот пересоздаётся крайне редко (только если поле
            // подменили), но проверять «а не сменился ли terrain» дёшево.
            UploadTerrain();

            // Плитки ездят за игроком, но «шагают» целыми клетками: так не
            // видно, что клетки переставляются (мир в текстуре абсолютный).
            float nx = Mathf.Floor(focus.x / nearCell + 0.5f) * nearCell;
            float nz = Mathf.Floor(focus.z / nearCell + 0.5f) * nearCell;
            float fx = Mathf.Floor(focus.x / farCell + 0.5f) * farCell;
            float fz = Mathf.Floor(focus.z / farCell + 0.5f) * farCell;
            _material.SetVector(NearId, new Vector4(nx, nz, nearSide, nearCell));
            _material.SetVector(FarId, new Vector4(fx, fz, farSide, farCell));
            _material.SetVector(ViewId, new Vector4(appearFrom, appearTo, fadeFrom, fadeTo));
            // Ковёр читает позицию игрока и ветер как ГЛОБАЛЬНЫЕ значения
            // (их публикует WindSystem / GrassInstancer). Объявить их в шейдере
            // ковра нельзя — GrassTuft объявляет те же имена в материале трава,
            // и линтер справедливо ругается на «используется, но не объявлена».
            // Поэтому публикуем сами, каждый кадр: это 2 вызова, а без них
            // ковёр не знает, где игрок, и залил бы травой всё поле.
            Vector3 pp = player.position;
            Shader.SetGlobalVector(PlayerId, new Vector4(pp.x, pp.y, pp.z, 1.4f));

            var bounds = new Bounds(new Vector3(focus.x, focus.y, focus.z), Vector3.one * (farSide + 64f));
#pragma warning disable CS0618
            Graphics.DrawMeshInstancedIndirect(
                _quad, 0, _material, bounds, _args, 0, null,
                ShadowCastingMode.Off, false, 0, null);
#pragma warning restore CS0618
        }

        void UploadTerrain()
        {
            if (terrain == null || !terrain.Ready) return;
            // Отпечаток рельефа: у TerrainField нет Object.GetInstanceID (это не
            // UnityEngine.Object), а GetHashCode() вернул бы int — хватает
            // ссылки и количества узлов: подменили поле — пересоберём текстуру.
            int stamp = terrain.grid * 7919 + terrain.heights.Length;
            if (_heightTexture != null && _heightStamp == stamp) return;
            // Object.Destroy явным именем: рядом объявлена переменная stamp/int,
            // и в редакторских наборах без UnityEngine.Object в области видимости
            // компилятор выбирал перегрузку Destroy(int) (CS1503).
            if (_heightTexture != null) Object.Destroy(_heightTexture);
            _heightTexture = terrain.HeightTexture(0f);
            _heightStamp = stamp;
            // строка, а не int: у Material.SetTexture есть перегрузка (int, Texture)
            // только в Unity, в заглушке редакторских наборов её нет — и тогда
            // вызов молча уходил в перегрузку (string, Texture)
            if (_heightTexture != null) _material.SetTexture("_GrassHeight", _heightTexture);
            _material.SetVector(TerrainId, new Vector4(
                terrain.size,
                terrain.spacing > 0f ? terrain.spacing : terrain.size / Mathf.Max(1, terrain.grid - 1),
                1f, 0f));
        }

        /// <summary>Найти траву и взять у неё рельеф и игрока — чтобы не заполнять поля руками.</summary>
        public void AdoptFrom(GrassInstancer grass)
        {
            if (grass == null) return;
            if (terrain == null) terrain = grass.terrain;
            if (player == null) player = grass.player;
        }
    }
}
