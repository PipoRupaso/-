using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using WindTurbinePark;

namespace WindTurbinePark.EditorTools
{
    /// <summary>
    /// Настройка импортированных ассетов ВЭУ:
    ///  • текстуры — Point-фильтрация, без мип-сглаживания (ретро, но без «мыла»),
    ///    максимальный размер 256, компрессия без потерь;
    ///  • модели — генерация коллайдеров, именованные узлы сохраняются;
    ///  • сборка префабов с контроллерами (ротор, лестницы, двери).
    /// </summary>
    public static class WtgAssetPostprocessor
    {
        public const string Root = "Assets/WindTurbinePark";

        /// <summary>
        /// Принудительная пересборка меню. Unity кэширует пункты меню, и после
        /// замены папки ассетов старое состояние может остаться. Вызов из
        /// пункта «Обновить меню» заставляет перечитать скрипты.
        /// </summary>
        [MenuItem("Tools/ВЭУ/Обновить меню (если не видно пунктов)", priority = 100)]
        public static void RefreshMenus()
        {
            AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            Debug.Log("[ВЭУ] ассеты обновлены, меню перерисовано");
        }

        [MenuItem("WtgTools/Refresh menu")]
        public static void RefreshMenus_EN() => RefreshMenus();

        public const string TexDir = Root + "/Textures";
        public const string ModelDir = Root + "/Models";
        public const string PrefabDir = Root + "/Prefabs";
        public const string MaterialDir = Root + "/Materials";

        /// <summary>Правила для текстур (постобработчик может быть выключен — держим API).</summary>
        public static void ApplyTextureSettings()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", new[] { TexDir }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var ti = AssetImporter.GetAtPath(path) as TextureImporter;
                if (ti == null) continue;
                ConfigureTexture(ti, Path.GetFileNameWithoutExtension(path));
                ti.SaveAndReimport();
            }
        }

        public static void ConfigureTexture(TextureImporter ti, string name)
        {
            // тайлы поля — крупные поверхности, им нужен 256 px
            bool large = name.StartsWith("blade_") || name.StartsWith("concrete_base")
                         || name.StartsWith("field_");
            ti.textureType = TextureImporterType.Default;
            // фильтрация: ретро-«точка» только для мелких деталей. Тайлы поля и
            // травы — сглаженные, иначе на дальних плитках появляется муар и
            // «наложение» одного слоя текстуры на другой.
            bool smooth = name.StartsWith("field_") || name.StartsWith("grass") ||
                          name.StartsWith("apron") || name.StartsWith("number");
            ti.filterMode = smooth ? FilterMode.Trilinear : FilterMode.Point;
            ti.mipmapEnabled = true;
            ti.anisoLevel = 2;
            ti.maxTextureSize = large ? 256 : 128;
            ti.wrapMode = TextureWrapMode.Repeat;
            ti.textureCompression = TextureImporterCompression.Uncompressed;
            ti.sRGBTexture = true;
            ti.alphaSource = TextureImporterAlphaSource.None;
            // карточки травы — с прозрачностью и без сжатия альфы
            if (name.StartsWith("tuft_"))
            {
                ti.alphaSource = TextureImporterAlphaSource.FromInput;
                ti.alphaIsTransparency = true;
                ti.maxTextureSize = 256; // атласы цветов 256×128, не сжимать до половины
                ti.wrapMode = TextureWrapMode.Clamp;
            }
        }

        /// <summary>
        /// Подготовка проекта под ассеты: режим ввода «Both» (иначе в Unity 6
        /// контроллер игрока падает на Input.GetAxis) и цветовое пространство
        /// Linear — так текстуры выглядят как в превью.
        /// </summary>
        [MenuItem("Tools/ВЭУ/0. Подготовить проект")]
        public static void PrepareProject()
        {
            bool changed = false;

            // 1) Ввод: разрешаем и старый, и новый бэкенд.
            //    Настройка живёт в ProjectSettings.asset, меняем через SerializedObject.
            var playerSettings = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
            if (playerSettings != null && playerSettings.Length > 0)
            {
                var so = new SerializedObject(playerSettings[0]);
                var handler = so.FindProperty("activeInputHandler");
                if (handler != null && handler.intValue != 2)
                {
                    handler.intValue = 2;      // 0 — старый, 1 — новый, 2 — оба
                    so.ApplyModifiedProperties();
                    changed = true;
                    Debug.Log("[ВЭУ] режим ввода переключён на «Both» (старый + новый)");
                }
            }

            // 2) Цветовое пространство Linear — иначе ретро-текстуры «серят».
            if (PlayerSettings.colorSpace != ColorSpace.Linear)
            {
                PlayerSettings.colorSpace = ColorSpace.Linear;
                changed = true;
                Debug.Log("[ВЭУ] цветовое пространство: Linear");
            }

            // 3) Папки, куда меню складывают результат.
            Directory.CreateDirectory(PrefabDir);
            Directory.CreateDirectory(MaterialDir);
            Directory.CreateDirectory(Root + "/Meshes");
            Directory.CreateDirectory(Root + "/Scenes");
            AssetDatabase.SaveAssets();

            Debug.Log(changed
                ? "[ВЭУ] проект подготовлен. Если Unity предложит перезапуск — согласитесь."
                : "[ВЭУ] проект уже настроен: ввод Both, цветовое пространство Linear.");
            EditorUtility.DisplayDialog("Парк ВЭУ",
                changed
                    ? "Проект подготовлен.\n\nЕсли Unity предложит перезапуститься " +
                      "(смена режима ввода) — согласитесь, затем продолжайте с пункта 1."
                    : "Всё уже настроено: ввод Both, цветовое пространство Linear.",
                "Ок");
        }

        [MenuItem("WtgTools/0. Prepare project")]
        public static void PrepareProject_EN() => PrepareProject();

        /// <summary>Создать материалы по каталогу манифеста со ссылками на текстуры.</summary>
        [MenuItem("Tools/ВЭУ/1. Настроить текстуры и материалы")]
        public static void BuildMaterials()
        {
            ApplyTextureSettings();
            var manifest = WtgManifest.Load();
            if (manifest == null) { Debug.LogError("Не найден wtg_manifest.json"); return; }
            Directory.CreateDirectory(MaterialDir);
            var shader = Shader.Find("WindTurbinePark/RetroPS1");
            if (shader == null) shader = Shader.Find("Standard");

            // объединённый каталог материалов по всем машинам
            var all = new Dictionary<string, WtgManifest.MaterialInfo>();
            foreach (var t in manifest.turbines)
                foreach (var mi in t.materials)
                    if (!all.ContainsKey(mi.name)) all[mi.name] = mi;
            int made = 0;
            foreach (var kv in all)
            {
                string matPath = $"{MaterialDir}/M_{kv.Key}.mat";
                var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
                if (mat == null)
                {
                    mat = new Material(shader) { name = "M_" + kv.Key };
                    AssetDatabase.CreateAsset(mat, matPath);
                }
                else mat.shader = shader;

                string texPath = Root + "/Textures/" + Path.GetFileName(kv.Value.texture);
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
                if (tex != null && mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
                if (mat.HasProperty("_Snap")) mat.SetFloat("_Snap", 180f);
                if (mat.HasProperty("_Ambient")) mat.SetFloat("_Ambient", 0.20f);
                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", kv.Value.metallic);
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", kv.Value.smoothness);
                // Солнечный блик металла: вдвое слабее (было 1.0 — «выжигало»
                // оцинковку). Значение берётся из одного места в ParkFind.
                if (mat.HasProperty("_MetalBloom")) mat.SetFloat("_MetalBloom", ParkFind.MetalGlintStrength);
                EditorUtility.SetDirty(mat);
                made++;
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[ВЭУ] материалов готово: {made}");
        }

        [MenuItem("WtgTools/1. Textures and materials")]
        public static void BuildMaterials_EN() => BuildMaterials();

        [MenuItem("Tools/ВЭУ/2. Собрать префабы с контроллерами")]
        public static void BuildPrefabs()
        {
            var manifest = WtgManifest.Load();
            if (manifest == null) { Debug.LogError("Не найден wtg_manifest.json"); return; }
            Directory.CreateDirectory(PrefabDir);

            int made = 0;
            foreach (var t in manifest.turbines)
            {
                string modelPath = Root + "/" + t.model;
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                if (asset == null)
                {
                    Debug.LogWarning($"[ВЭУ] нет модели {modelPath} — откройте Unity, чтобы импортировать .dae");
                    continue;
                }
                var go = (GameObject)PrefabUtility.InstantiatePrefab(asset);
                go.name = $"WTG_{t.id:00}_{Slug(t.name)}";

                // материалы по именам
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                {
                    var mats = new Material[r.sharedMaterials.Length];
                    for (int i = 0; i < mats.Length; i++)
                    {
                        var src = r.sharedMaterials[i];
                        if (src == null) continue;
                        // У каждого экземпляра свой номер: импортёр иногда переименовывает материал.
                        string importedName = src.name;
                        // Извлечённые в проект материалы имеют префикс M_, а Unity
                        // может дописать Instance; оба варианта сопоставляем с каталогом.
                        if (importedName.StartsWith("M_", System.StringComparison.OrdinalIgnoreCase))
                            importedName = importedName.Substring(2);
                        if (importedName.EndsWith(" (Instance)", System.StringComparison.Ordinal))
                            importedName = importedName.Substring(0, importedName.Length - " (Instance)".Length);
                        string materialName = importedName.StartsWith("number", System.StringComparison.OrdinalIgnoreCase)
                            ? $"number_{t.id}" : importedName;
                        var m = AssetDatabase.LoadAssetAtPath<Material>($"{MaterialDir}/M_{materialName}.mat");
                        // если материал почему-то не собрался — делаем его на месте,
                        // иначе модель останется серой/розовой
                        if (m == null) m = FallbackMaterial(materialName);
                        mats[i] = m != null ? m : src;
                    }
                    r.sharedMaterials = mats;
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                }

                // коллайдеры
                foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                {
                    var mr = mf.GetComponent<MeshRenderer>();
                    if (mr == null) continue;
                    if (mr.bounds.size.magnitude < 0.25f) continue;
                    // Модель импортируется Unity с isReadable = false:
                    // MeshCollider.sharedMesh на таком меше молча не работает
                    // (в Console «Not allowed to access vertices on mesh»),
                    // и всё, что не попало в крупный коллайдер, «висело в
                    // воздухе» — лестница, площадки, перила.
                    EnsureReadable(mf.sharedMesh);
                    var mc = mf.gameObject.GetComponent<MeshCollider>();
                    if (mc == null) mc = mf.gameObject.AddComponent<MeshCollider>();
                    mc.sharedMesh = mf.sharedMesh;
                    mc.convex = false;
                }

                // ротор/гондола
                var ctl = go.GetComponent<WindTurbineController>();
                if (ctl == null) ctl = go.AddComponent<WindTurbineController>();
                ctl.nominalRpm = t.runtime.nominalRpm;
                // ось ротора в моделях — Z, лопасть крутится вокруг Y.
                // Раньше контроллер крутил вокруг Z все три и ломал позу.
                ctl.rotorAxis = t.runtime.rotorAxis == "x" ? Vector3.right
                              : t.runtime.rotorAxis == "y" ? Vector3.up
                              : Vector3.forward;
                ctl.bladeAxis = t.runtime.bladeAxis == "x" ? Vector3.right
                              : t.runtime.bladeAxis == "z" ? Vector3.forward
                              : Vector3.up;

                // Импортёр COLLADA в Unity 6 неправильно разбирает <matrix>:
                // гондола с ротором «падает» к основанию башни. Ставим позы
                // узлов сами — из матриц, которые записал генератор.
                FixNodeTransforms(go, t);

                // двери и люки
                foreach (var tr in go.GetComponentsInChildren<Transform>(true))
                {
                    string n = tr.name;
                    if ((n == "tower_door" || n == "nacelle_hatch" ||
                         n.StartsWith("gate_")) && tr.GetComponent<DoorController>() == null)
                    {
                        var d = tr.gameObject.AddComponent<DoorController>();
                        var node = t.nodes.Find(x => x.name == n);
                        float hingeSign = 1f;
                        if (node != null && node.meta != null && node.meta.sign != 0f)
                            hingeSign = node.meta.sign;
                        d.axis = Vector3.up;
                        d.openAngle = 95f;
                        d.sign = hingeSign;
                        // дверь НИКОГДА не открывается сама: только по E
                        d.openOnInteract = true;
                        d.startOpen = false;
                        if (n == "nacelle_hatch")
                        {
                            d.openAngle = 75f;
                            d.axis = Vector3.right;
                        }
                    }
                }

                // Уровень земли модели — её локальный y = 0: фундамент
                // намеренно заглублён до -1.4 м. Поэтому сдвигать модель по Y
                // НЕЛЬЗЯ (иначе газон и плита повиснут в воздухе).
                // Заглубление бетона лечится выравниванием рельефа под
                // площадкой — см. FlattenAroundSites() в WtgTerrainBuilder.
                // зоны лазания по лестницам
                var ladderRoot = new GameObject("ClimbZones");
                ladderRoot.transform.SetParent(go.transform, false);
                int li = 0;
                foreach (var l in t.runtime.ladders)
                {
                    var zoneGo = new GameObject($"LadderZone_{li++}");
                    zoneGo.transform.SetParent(ladderRoot.transform, false);
                    var zone = zoneGo.AddComponent<LadderClimbZone>();
                    // basePoint уже в координатах модели, где y=0 — земля
                    zone.basePoint = new Vector3(l.basePoint[0],
                                                 l.basePoint[1],
                                                 l.basePoint[2]);
                    zone.faceDir = new Vector3(l.face[0], l.face[1], l.face[2]);
                    // верх тетивы: лестница идёт по конусу башни, поэтому
                    // лазание должно быть вдоль наклонной, а не по вертикали
                    zone.topPoint = l.top != null && l.top.Count >= 3
                        ? new Vector3(l.top[0], l.top[1], l.top[2])
                        : zone.basePoint + Vector3.up * l.height;
                    zone.climbHeight = l.height;
                    zone.width = l.width + 0.15f;
                    zone.climbSpeed = 1.9f;
                    zone.BuildCollider();
                }

                // точка появления игрока/камеры у подножия
                var spawn = new GameObject("PlayerSpawn");
                spawn.transform.SetParent(go.transform, false);
                var c = t.runtime.chassisCenter;
                spawn.transform.localPosition = new Vector3(c[0], 0.05f, c[2]);
                spawn.transform.localRotation = Quaternion.LookRotation(
                    new Vector3(-c[0], 0f, -c[2]).normalized, Vector3.up);

                // имя забираем ДО удаления объекта: после DestroyImmediate
                // обращение к go.name бросает MissingReferenceException
                string finalName = go.name;
                try
                {
                    PrefabUtility.SaveAsPrefabAsset(go, $"{PrefabDir}/{finalName}.prefab");
                }
                catch (System.Exception e)
                {
                    Debug.LogError($"[ВЭУ] не удалось сохранить префаб {finalName}: {e.Message}");
                }
                finally
                {
                    Object.DestroyImmediate(go);
                }
                made++;
                Debug.Log($"[ВЭУ] префаб собран: {finalName}");
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[ВЭУ] готово префабов: {made} из {manifest.turbines.Count}");
        }

        [MenuItem("WtgTools/2. Build prefabs")]
        public static void BuildPrefabs_EN() => BuildPrefabs();

        /// <summary>
        /// Выставить локальные позы узлов из манифеста (матрицы 4x4 построчно).
        /// Решает главную беду импорта .dae: узлы yaw/rotor/blade теряют свои
        /// матрицы, и вся «голова» ВЭУ оказывается у подножия башни.
        /// </summary>
        /// <summary>
        /// Разрешить чтение меша. Unity импортирует .dae с выключенным
        /// Read/Write, а MeshCollider.sharedMesh и любой доступ к вершинам
        /// на таком меше дают ошибку. Включаем флаг у импортёра и печём
        /// копию меша, чтобы это работало и в сборке.
        /// </summary>
        static void EnsureReadable(Mesh mesh)
        {
            if (mesh == null || mesh.isReadable) return;
            string path = AssetDatabase.GetAssetPath(mesh);
            if (!string.IsNullOrEmpty(path))
            {
                var mi = AssetImporter.GetAtPath(path) as ModelImporter;
                if (mi != null && !mi.isReadable)
                {
                    mi.isReadable = true;
                    mi.SaveAndReimport();
                }
            }
            if (mesh.isReadable) return;
            // запасной путь: копия меша в памяти уже читаемая
            var copy = Object.Instantiate(mesh);
            copy.name = mesh.name + "_rw";
        }

        static void FixNodeTransforms(GameObject root, WtgManifest.Turbine t)
        {
            if (t.nodes == null || t.nodes.Count == 0) return;
            int applied = 0;
            foreach (var n in t.nodes)
            {
                if (n.transform == null || n.transform.Length != 16) continue;
                string leaf = n.path;
                int slash = leaf.LastIndexOf('/');
                if (slash >= 0) leaf = leaf.Substring(slash + 1);
                var tr = FindDeep(root.transform, leaf);
                if (tr == null) continue;

                var mat = Matrix4x4.identity;
                for (int row = 0; row < 4; row++)
                    for (int col = 0; col < 4; col++)
                        mat[row, col] = n.transform[row * 4 + col];

                tr.localPosition = new Vector3(mat.m03, mat.m13, mat.m23);
                var scale = new Vector3(
                    new Vector3(mat.m00, mat.m10, mat.m20).magnitude,
                    new Vector3(mat.m01, mat.m11, mat.m21).magnitude,
                    new Vector3(mat.m02, mat.m12, mat.m22).magnitude);
                tr.localRotation = mat.rotation;
                if (scale.x > 0.0001f && scale.y > 0.0001f && scale.z > 0.0001f)
                    tr.localScale = scale;
                applied++;
            }
            Debug.Log($"[ВЭУ] {t.name}: поз узлов выставлено {applied} из {t.nodes.Count}");
        }

        /// <summary>Найти трансформ по имени на любой глубине.</summary>
        static Transform FindDeep(Transform root, string name)
        {
            if (root.name == name) return root;
            foreach (var tr in root.GetComponentsInChildren<Transform>(true))
                if (tr.name == name) return tr;
            return null;
        }

        /// <summary>Материал по имени из модели — с текстурой из каталога манифеста.</summary>
        /// <summary>Простой материал на шейдере проекта — если M_* ещё не собраны.</summary>
        static Material FallbackMaterial(string matName)
        {
            var manifest = WtgManifest.Load();
            string texName = null;
            if (manifest != null)
                foreach (var t in manifest.turbines)
                    foreach (var mi in t.materials)
                        if (mi.name == matName) texName = Path.GetFileName(mi.texture);
            if (string.IsNullOrEmpty(texName))
                texName = GuessTextureName(matName);
            if (string.IsNullOrEmpty(texName)) return null;
            Directory.CreateDirectory(MaterialDir);
            string path = $"{MaterialDir}/M_{matName}.mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null)
            {
                SetTextureIfAny(existing, texName);
                return existing;
            }

            var shader = Shader.Find("WindTurbinePark/RetroPS1") ?? Shader.Find("Standard");
            var mat = new Material(shader) { name = "M_" + matName };
            SetTextureIfAny(mat, texName);
            if (mat.HasProperty("_Snap")) mat.SetFloat("_Snap", 200f);
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        /// <summary>Повесить текстуру на материал, если такая нашлась в Textures.</summary>
        static void SetTextureIfAny(Material mat, string texName)
        {
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{Root}/Textures/{texName}");
            if (tex != null && mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            EditorUtility.SetDirty(mat);
        }

        /// <summary>Грубый фолбэк: tower -> paint_offwhite_0, blade -> blade_0 …</summary>
        static string GuessTextureName(string matName)
        {
            var dir = new DirectoryInfo(Root + "/Textures");
            if (!dir.Exists) return null;
            foreach (var f in dir.GetFiles(matName + "_*.png"))
                return f.Name;
            if (matName.StartsWith("paint")) return "paint_offwhite_0.png";
            return null;
        }

        public static Material MaterialForTexture(string texName)
        {
            var shader = Shader.Find("WindTurbinePark/RetroPS1") ?? Shader.Find("Standard");
            var mat = new Material(shader) { name = "M_" + texName };
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{Root}/Textures/{texName}.png");
            if (tex != null && mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
            if (mat.HasProperty("_Snap")) mat.SetFloat("_Snap", 220f);
            return mat;
        }

        static string Slug(string s)
        {
            var map = new Dictionary<char, string>();
            string tr = "abvgdeezijklmnoprstufhc'y";
            string ru = "абвгдеёзийклмнопрстуфхцчъы";
            for (int i = 0; i < ru.Length && i < tr.Length; i++) map[ru[i]] = tr[i].ToString();
            var sb = new System.Text.StringBuilder();
            foreach (var ch in s.ToLower())
                sb.Append(map.TryGetValue(ch, out var r) ? r : (char.IsLetterOrDigit(ch) ? ch.ToString() : "_"));
            return sb.ToString();
        }

        /// <summary>
        /// Поставить в сцену игрока от первого лица у первой машины.
        /// Без этого Play показывает пустое поле: камера сцены смотрит в никуда.
        /// </summary>
        [MenuItem("Tools/ВЭУ/4. Поставить игрока в сцену")]
        public static void CreatePlayer()
        {
            var field = WtgField.Load();
            Vector3 spawn = new Vector3(12f, 0f, 12f);
            float yaw = 200f;

            var park = ParkFind.First<TurbineParkSpawner>();
            if (park != null && park.transform.childCount > 0)
            {
                var first = park.transform.GetChild(0);
                // дверь смотрит по +Z машины: встаём перед ней в 6 м,
                // смещение чуть вбок — чтобы не упереться в ступень
                Vector3 fwd = first.rotation * Vector3.forward;
                spawn = first.position + fwd * 6.5f + first.rotation * new Vector3(2.2f, 0f, 0f);
                yaw = first.eulerAngles.y + 180f;
            }
            else if (field != null && field.sites.Count > 0)
            {
                var s0 = field.sites[0];
                spawn = new Vector3(s0.x + 6f, s0.y, s0.z + 8f);
                yaw = s0.yaw + 180f;
            }

            if (field != null)
                spawn.y = WtgTerrainBuilder.HeightAt(field, spawn.x, spawn.z,
                                                     WtgTerrainBuilder.UnitsPublic(field)) + 0.6f;

            // если игрок уже есть в сцене — переиспользуем его, а не плодим
            // вторую камеру и второй CharacterController (иначе не двигается)
            PlayerClimber existing = null;
            existing = ParkFind.First<PlayerClimber>();
            if (existing != null)
            {
                existing.transform.position = spawn;
                existing.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                if (existing.view == null) existing.view = existing.GetComponentInChildren<Camera>();
                RepairPlayer(existing.gameObject);   // мог остаться без контроллера
                Debug.Log("[ВЭУ] игрок уже был в сцене — переставлен и проверен, второй не создан");
                Selection.activeGameObject = existing.gameObject;
                return;
            }

            var go = new GameObject("Player");
            go.transform.position = spawn;
            go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);

            var cc = go.AddComponent<CharacterController>();
            cc.height = 1.68f;
            cc.radius = 0.32f;
            cc.center = new Vector3(0f, 0.84f, 0f);

            var climber = go.AddComponent<PlayerClimber>();
            var rig = go.AddComponent<FirstPersonRig>();
            rig.eyeHeight = 1.68f;
            ParkHud.Ensure();      // подсказки «E — взобраться», управление, FPS

            // камера сцены больше не нужна — иначе их будет две
            var cam = Camera.main;
            if (cam != null && cam.transform.root != go.transform)
            {
                cam.gameObject.SetActive(false);
                Debug.Log("[ВЭУ] старая камера сцены выключена — вид теперь от игрока");
            }

            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            Debug.Log($"[ВЭУ] игрок поставлен в {spawn} · Play → WASD, Shift, E на лестнице, ЛКМ — обзор");
            Selection.activeGameObject = go;
        }

        /// <summary>
        /// Игрок стоит, но не двигается — проверяем детали, без которых
        /// CharacterController просто не сдвинется с места.
        ///
        /// Частые причины (все ловятся здесь):
        ///   • нет CharacterController или он слишком низкий (height ≤ 2·radius) —
        ///     контроллер «зарывается» в землю и не двигается;
        ///   • на объекте несколько CharacterController — Unity ругается и молчит;
        ///   • компонент PlayerClimber выключен;
        ///   • игрок внутри коллайдера башни — выталкивание съедает движение.
        /// </summary>
        public static void RepairPlayer(GameObject go)
        {
            if (go == null) return;

            // ровно один CharacterController, и он не сплющен
            var ccs = go.GetComponents<CharacterController>();
            for (int i = 1; i < ccs.Length; i++)
            {
                Debug.LogWarning("[ВЭУ] лишний CharacterController удалён");
                Object.DestroyImmediate(ccs[i]);
            }
            var cc = go.GetComponent<CharacterController>();
            if (cc == null)
            {
                cc = go.AddComponent<CharacterController>();
                Debug.Log("[ВЭУ] добавлен CharacterController (его не было)");
            }
            if (cc.height < 1.6f) cc.height = 1.68f;
            if (cc.radius < 0.2f) cc.radius = 0.32f;
            if (cc.height <= cc.radius * 2f) cc.height = cc.radius * 2f + 0.1f;
            cc.center = new Vector3(0f, cc.height * 0.5f, 0f);

            // игрок не должен торчать из башни: отодвигаем от оси ближайшей
            var park = ParkFind.First<TurbineParkSpawner>();
            if (park != null && park.sites != null)
            {
                foreach (var site in park.sites)
                {
                    Vector3 d = go.transform.position - site.position;
                    d.y = 0f;
                    if (d.magnitude < 8f)
                    {
                        Vector3 push = (d.sqrMagnitude < 0.01f ? Vector3.forward : d.normalized);
                        go.transform.position = site.position + push * 9f
                                              + Vector3.up * (cc.height + 0.2f);
                        Debug.Log("[ВЭУ] игрок стоял вплотную к башне — отодвинут на 9 м");
                        break;
                    }
                }
            }

            var climber = go.GetComponent<PlayerClimber>();
            if (climber == null)
            {
                go.AddComponent<PlayerClimber>();
                Debug.Log("[ВЭУ] добавлен PlayerClimber");
            }
            else if (!climber.enabled)
            {
                climber.enabled = true;
                Debug.Log("[ВЭУ] PlayerClimber был выключен — включён");
            }
            if (go.GetComponent<FirstPersonRig>() == null)
                go.AddComponent<FirstPersonRig>();

            ParkHud.Ensure();

            // ретро-фильтр всегда включён — вешаем его на камеру уже в редакторе,
            // чтобы эффект был виден сразу и в Game, и в Play
            var cam = go.GetComponentInChildren<Camera>(true);
            if (cam != null) RetroPost.Ensure(cam);
            RetroPost.AttachToAllCameras();

            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        }

        [MenuItem("Tools/ВЭУ/4б. Починить игрока (не двигается)")]
        public static void RepairPlayerMenu()
        {
            var go = ParkFind.First<PlayerClimber>()?.gameObject
                     ?? GameObject.Find("Player");
            if (go == null)
            {
                Debug.LogWarning("[ВЭУ] игрока в сцене нет — прогоните пункт 4");
                return;
            }
            RepairPlayer(go);
            Debug.Log("[ВЭУ] игрок проверен: CharacterController, PlayerClimber, камера, HUD");
            Selection.activeGameObject = go;
        }

        [MenuItem("WtgTools/4. Place player")]
        public static void CreatePlayer_EN() => CreatePlayer();

        /// <summary>
        /// Проверка ретро-фильтра: он должен быть на каждой активной камере,
        /// включён и без аварийного обхода. Пункт полезен, когда «фильтра нет»:
        /// сразу видно, чего не хватает — компонента, шейдера или камеры.
        /// </summary>
        [MenuItem("Tools/ВЭУ/4в. Включить ретро-фильтр (проверка)")]
        public static void CheckRetro()
        {
            var cams = ParkFind.All<Camera>();
            if (cams.Length == 0)
            {
                Debug.LogWarning("[ВЭУ] в сцене нет ни одной камеры");
                return;
            }

            var sh = Shader.Find("WindTurbinePark/RetroPost");
            if (sh == null || !sh.isSupported)
            {
                Debug.LogError("[ВЭУ] шейдер WindTurbinePark/RetroPost не найден " +
                               "или не скомпилировался — ищите в Console «Shader error»");
                return;
            }

            foreach (var cam in cams)
            {
                if (cam == null || !cam.isActiveAndEnabled) continue;
                var rp = cam.GetComponent<RetroPost>();
                if (rp == null) rp = cam.gameObject.AddComponent<RetroPost>();
                rp.bypass = false;
                rp.startEnabled = true;
                rp.allowToggle = false;
                rp.enabled = true;          // после пункта 4д фильтр был выключен
                // Пикселизация: в старых сценах хранятся свои pixelSize и
                // renderScale, поэтому проставляем значения усилителем, а не
                // надеемся на значения по умолчанию из кода.
                var boost = cam.GetComponent<RetroPixelBoost>();
                if (boost == null) boost = cam.gameObject.AddComponent<RetroPixelBoost>();
                boost.Apply();
                Debug.Log($"[ВЭУ] ретро-фильтр на камере «{cam.name}»: включён, " +
                          $"виньетка {rp.vignette:0.00}, зерно {rp.grain:0.00}, " +
                          $"мыло по краям {rp.edgeBlur:0.00}, " +
                          $"пиксель {rp.pixelSize:0.0} при масштабе кадра {rp.renderScale:0.00} " +
                          $"(квадрат ≈{rp.pixelSize / Mathf.Max(0.01f, rp.renderScale):0} экранных пикселей), " +
                          $"уровней цвета {rp.colorSteps:0}");
            }
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        }

        [MenuItem("WtgTools/4c. Check retro filter")]
        public static void CheckRetro_EN() => CheckRetro();

        /// <summary>
        /// Проверка цвета земли: у материала травы (_ColorLow/_ColorHigh),
        /// у тайла земли и у тона дороги должны совпадать «зелёные».
        ///
        /// Повод: земля и трава рисовались в разной палитре и на стыке ковёр
        /// выглядел как зелёные пучки на выгоревшей почве. Пункт печатает
        /// средний цвет трёх текстур — если земля заметно желтее/светлее
        /// травы, значит тайл не пересобран (python3 tools/wtg/build.py).
        /// </summary>
        [MenuItem("Tools/ВЭУ/4г. Проверить цвет земли и травы")]
        public static void CheckGroundTint()
        {
            var grassMat = AssetDatabase.LoadAssetAtPath<Material>(
                WtgAssetPostprocessor.MaterialDir + "/M_field_grass.mat");
            var grassTex = AssetDatabase.LoadAssetAtPath<Texture2D>(
                Root + "/Textures/field_grass.png");
            if (grassTex == null)
            {
                Debug.LogWarning("[ВЭУ] нет Textures/field_grass.png — прогоните build.py");
                return;
            }
            Color ground = AverageColor(grassTex);
            Color track = AverageColor(AssetDatabase.LoadAssetAtPath<Texture2D>(
                Root + "/Textures/field_track.png"));
            Color grass = ParkGround.GrassMid;

            Debug.Log($"[ВЭУ] тон земли {Col(ground)} · травы {Col(grass)} · " +
                      $"дороги {Col(track)}\n" +
                      $"      разница по зелёному: {(ground.g - grass.g) * 255f:+0;-0} " +
                      $"из 255 (в норме ±18)");
            if (Mathf.Abs(ground.g - grass.g) > 0.12f || ground.b > grass.b + 0.10f)
                Debug.LogWarning("[ВЭУ] земля заметно отличается от травы по цвету: " +
                                 "пересоберите текстуры (python3 tools/wtg/build.py) " +
                                 "и распакуйте архив заново");
            if (grassMat != null) Selection.activeObject = grassMat;
        }

        [MenuItem("WtgTools/4d. Check ground tint")]
        public static void CheckGroundTint_EN() => CheckGroundTint();

        /// <summary>
        /// Ретро-фильтр и плашка «Display 1 · No cameras rendering».
        ///
        /// Плашка появляется потому, что камера игрока рендерит в
        /// RenderTexture, а кадр на экран выводит OnGUI — для Unity такая
        /// камера «ничего не выводит». Фильтр сам заводит камеру-заглушку,
        /// которая плашку снимает. Если по какой-то причине это не сработало,
        /// этот пункт просто выключает фильтр: камера снова рисует напрямую,
        /// плашка гарантированно исчезает, картинка становится обычной.
        /// </summary>
        [MenuItem("Tools/ВЭУ/4д. Убрать плашку «No cameras rendering»")]
        public static void FixNoCamerasBanner()
        {
            var all = ParkFind.All<RetroPost>();
            if (all.Length == 0)
            {
                Debug.LogWarning("[ВЭУ] ретро-фильтра в сцене нет — плашке неоткуда " +
                                 "взяться. Проверьте камеры: у них оба глаза (enable) " +
                                 "включены, а Game-окно показывает нужный Display");
                return;
            }
            foreach (var rp in all)
            {
                if (rp == null) continue;
                rp.bypass = true;              // камера снова рисует напрямую
                rp.enabled = false;
                rp.RestoreCamera();
                Debug.Log("[ВЭУ] ретро-фильтр выключен: камера рисует напрямую, " +
                          "плашка «No cameras rendering» исчезнет. " +
                          "Вернуть эффект: пункт 4в.");
            }
        }

        [MenuItem("WtgTools/4e. Fix No cameras rendering banner")]
        public static void FixNoCamerasBanner_EN() => FixNoCamerasBanner();

        static string Col(Color c) =>
            $"({Mathf.RoundToInt(c.r * 255f)}, {Mathf.RoundToInt(c.g * 255f)}, " +
            $"{Mathf.RoundToInt(c.b * 255f)})";

        /// <summary>Средний цвет непрозрачных пикселей текстуры (в sRGB).</summary>
        static Color AverageColor(Texture2D tex)
        {
            if (tex == null) return Color.clear;
            float r = 0f, g = 0f, b = 0f;
            int n = 0;
            // читаем не все 256×256, а каждый 4-й пиксель — для среднего хватает
            int step = Mathf.Max(1, tex.width / 64);
            for (int y = 0; y < tex.height; y += step)
            {
                for (int x = 0; x < tex.width; x += step)
                {
                    Color c = tex.GetPixel(x, y);
                    if (c.a < 0.5f) continue;
                    r += c.r; g += c.g; b += c.b; n++;
                }
            }
            if (n == 0) return Color.clear;
            return new Color(r / n, g / n, b / n);
        }

        [MenuItem("WtgTools/4b. Repair player")]
        public static void RepairPlayerMenu_EN() => RepairPlayerMenu();

        /// <summary>
        /// Поправить уже собранную сцену: если машины стоят на нуле, а рельеф
        /// появился позже — поднять их на высоту карты. Полезно, когда меню 3
        /// прогоняли до пересборки field.json.
        /// </summary>
        [MenuItem("Tools/ВЭУ/5. Поправить сцену (посадить машины на рельеф)")]
        public static void FixScenePlacement()
        {
            var field = WtgField.Load();
            if (field == null) return;
            float unit = WtgTerrainBuilder.UnitsPublic(field);
            var parks = ParkFind.All<TurbineParkSpawner>();
            if (parks == null || parks.Length == 0)
            {
                Debug.LogWarning("[ВЭУ] в сцене нет WindTurbinePark — сначала прогоните пункт 3");
                return;
            }
            int fixedCount = 0;
            foreach (var park in parks)
            {
                foreach (Transform child in park.transform)
                {
                    Vector3 p = child.position;
                    float y = WtgTerrainBuilder.HeightAt(field, p.x, p.z, unit);
                    if (Mathf.Abs(child.position.y - y) > 0.05f)
                    {
                        child.position = new Vector3(p.x, y, p.z);
                        fixedCount++;
                    }
                }
            }
            Debug.Log($"[ВЭУ] машин посажено на рельеф: {fixedCount}");
        }

        [MenuItem("WtgTools/5. Fix placement")]
        public static void FixScenePlacement_EN() => FixScenePlacement();

        /// <summary>
        /// Пересобрать траву вокруг игрока. Нужно, если трава «не там»:
        /// сетку чанков строили до того, как в сцену поставили игрока, и
        /// трава выросла в центре карты, а вы стоите у площадки 01.
        /// </summary>
        [MenuItem("Tools/ВЭУ/5б. Пересобрать траву вокруг игрока")]
        public static void RebuildGrass()
        {
            var grassObj = ParkFind.First<GrassInstancer>();
            if (grassObj == null)
            {
                Debug.LogWarning("[ВЭУ] в сцене нет объекта Grass — прогоните пункт 3 или 6");
                return;
            }
            var field = WtgField.Load();
            if (field != null) FillGrass(grassObj, field);
            grassObj.Build();
            grassObj.RebuildAroundPlayer();
            var player = ParkFind.First<PlayerClimber>();
            Debug.Log(player != null
                ? $"[ВЭУ] трава пересобрана вокруг игрока {player.transform.position} "
                : "[ВЭУ] трава пересобрана вокруг центра карты: игрока в сцене нет " +
                  "(пункт 4 поставит его у площадки 01)");
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        }

        [MenuItem("WtgTools/5b. Rebuild grass around player")]
        public static void RebuildGrass_EN() => RebuildGrass();

        /// <summary>
        /// Поставить в сцену колышущуюся траву. Собирается в меши-чанки,
        /// поэтому тысяч кустиков не превращаются в тысячи объектов.
        /// </summary>
        /// <summary>Передать траве рельеф и выровненные площадки под ВЭУ.</summary>
        static void FillGrass(GrassInstancer grass, WtgField field)
        {
            if (grass == null || field == null) return;
            // рантайм-структура: редакторный WtgField недоступен Assembly-CSharp
            grass.terrain = new TerrainField
            {
                size = field.size,
                grid = field.grid,
                spacing = field.spacing,
                heightScale = field.heightUnit == "decimetres" ? 0.1f : 1f,
                heights = field.heights,
            };
            // выровненные площадки: трава садится на них, а не под бетон
            if (field.sites != null && field.sites.Count > 0)
            {
                var pads = new Vector3[field.sites.Count];
                for (int i = 0; i < field.sites.Count; i++)
                    pads[i] = new Vector3(field.sites[i].x, field.sites[i].y,
                                          field.sites[i].z);
                grass.pads = pads;
            }
            // дороги: на полотне грунтовки трава не растёт (иначе она торчит
            // сквозь дорогу и полотно «лохматится»)
            if (field.roads != null && field.roads.Count > 0)
            {
                var lines = new List<Vector2[]>();
                foreach (var line in field.roads)
                {
                    if (line == null || line.Count < 2) continue;
                    var pts = new Vector2[line.Count];
                    for (int i = 0; i < line.Count; i++)
                        pts[i] = new Vector2(line[i][0], line[i][1]);
                    lines.Add(pts);
                }
                grass.roads = lines;
            }
        }

        static void AddGrass(WtgField field)
        {
            var grassGo = new GameObject("Grass");
            var grass = grassGo.AddComponent<GrassInstancer>();
            FillGrass(grass, field);

            // GPU-инстансинг: один вызов отрисовки на всё поле, кустики живут
            // в буфере видеокарты. Плотность — только вокруг игрока,
            // за кадром ничего не считается (фрустум-куллинг в C#).
            // Три кольца плотности. Раньше было 12 и 3 травинки/м² и радиус
            // 75 м — при взгляде вдаль за границей круга лежала голая земля,
            // а вблизи ковёр был редковат. Теперь гуще и дальше, но с
            // ограничением по числу инстансов, чтобы не просели кадры.
            // Четыре кольца. У самых ног трава крупная и частая — именно её
            // видно отдельными травинками; дальше только «силуэт», который
            // даёт перерисованная земля. Так кадры не проседают от 300 тысяч
            // невидимых кустиков вдали.
            grass.closeDensity = 60f;   // травинок/м² до 10 м
            grass.density = 16f;        // до 30 м
            grass.midDensity = 5f;      // до 60 м
            grass.farDensity = 1.0f;    // до 110 м
            grass.edgeDensity = 0.45f;  // край поля: редкие кустики до viewDistance
            grass.closeDistance = 10f;
            grass.nearDistance = 30f;
            grass.midDistance = 60f;
            grass.farDistance = 100f;   // граница дальнего кольца
            // 160, а не 190: ячеек растёт как квадрат радиуса, и при 190 м трава
            // на 88 км/ч догоняла машину четыре секунды (тёмные пятна на экране)
            grass.viewDistance = 160f;
            grass.cellSize = 12f;
            grass.maxInstances = 130000;
            // бюджет отрисовки. От него FitDensities считает плотность каждой
            // ступени, поэтому при нехватке редеют дальние кольца ПО ВСЕЙ
            // площади, а не обрываются на отсечке
            grass.maxDraw = 85000;
            // досчёт травы за кадр: 1.5 мс не хватало, чтобы поспевать за машиной
            grass.generationBudgetMs = 2.5f;
            grass.bladeSize = new Vector3(0.34f, 1.05f, 0.34f);  // по колено
            grass.heightVariation = 0.42f;   // травинки разной высоты
            grass.widthVariation = 0.40f;
            grass.sway = 0.18f;
            grass.flowerShare = 0.075f;      // ~7% цветов на лугу
            grass.flowerHeight = 1.35f;
            grass.grassShader = Shader.Find("WindTurbinePark/Grass");
            grass.bladeTextures = LoadTufts(0, 4);
            grass.flowerTextures = LoadTufts(4, 4);
            if (grass.bladeTextures.Length == 0)
            {
                Debug.LogWarning("[ВЭУ] текстуры травы не найдены — трава не собрана");
                Object.DestroyImmediate(grassGo);
                return;
            }
            grass.player = ParkFind.First<PlayerClimber>()?.transform;
            // в редакторе строим сразу, чтобы трава была видна без Play
            grass.Build();

            AddCarpet(grassGo, grass);
        }

        /// <summary>
        /// Дальний луг: «ковёр» на 8192 квада до горизонта (см. GrassCarpet).
        ///
        /// Ставится на тот же объект, что и трава, и берёт у неё рельеф и
        /// игрока — так не бывает рассинхрона «ковёр на одном рельефе, кустики
        /// на другом». Если в сцене объект Grass уже есть (повторный пункт 6),
        /// второй ковёр не добавляем.
        /// </summary>
        static void AddCarpet(GameObject grassGo, GrassInstancer grass)
        {
            if (grassGo.GetComponent<GrassCarpet>() != null) return;
            var carpet = grassGo.AddComponent<GrassCarpet>();
            carpet.terrain = grass.terrain;
            carpet.player = grass.player;
            // 40…70 м — зона, где кустики уже мельче пикселя на глаз, но ещё
            // читаются отдельными силуэтами: там ковёр и подхватывает поле.
            // Дальше 1450 м он тает в тумане (fogEnd 2600/7000 — ковёр уходит
            // раньше, поэтому границы не видно).
            carpet.appearFrom = 40f;
            carpet.appearTo = 70f;
            // дальняя полоса гаснет у собственного края (1536 м = farSide/2),
            // уже в тумане: резкой черты на горизонте не видно
            carpet.fadeFrom = 1300f;
            carpet.fadeTo = 1530f;
            carpet.carpetShader = Shader.Find("WindTurbinePark/GrassCarpet");
            carpet.meadowTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(
                $"{Root}/Textures/field_meadow_far.png");
        }

        /// <summary>Карточки tuft_<first>…tuft_<first+count-1> (0…3 трава, 4…7 цветы).</summary>
        static Texture2D[] LoadTufts(int first, int count)
        {
            var list = new List<Texture2D>();
            for (int i = first; i < first + count; i++)
            {
                var t = AssetDatabase.LoadAssetAtPath<Texture2D>($"{Root}/Textures/tuft_{i}.png");
                if (t == null) break;
                list.Add(t);
            }
            return list.ToArray();
        }

        /// <summary>
        /// Собрать всё заново одной кнопкой: материалы, префабы, сцена.
        /// Удобно после обновления папки ассетов.
        /// </summary>
        [MenuItem("Tools/ВЭУ/6. Собрать всё заново", priority = 6)]
        public static void RebuildAll()
        {
            Debug.Log("[ВЭУ] полная пересборка: материалы → префабы → сцена");
            // важные спецслучаи. Unity временно НЕ импортирует модели/текстуры,
            // пока вы попадаете в редактор во время import — тогда префабы и
            // материалы окажутся пустыми. Скажем об этом прямо.
            if (AssetDatabase.LoadAssetAtPath<GameObject>(
                    Root + "/Models/WTG_01.dae") == null)
            {
                Debug.LogError("[ВЭУ] Модели ещё не импортированы Unity. " +
                    "Подождите, пока в правом нижнем углу не исчезнет полоска " +
                    "импорта (обычно 1–3 минуты), затем снова пункт 6.");
                EditorUtility.DisplayDialog("Парк ВЭУ",
                    "Unity ещё импортирует модели.\n\n" +
                    "Подождите 1–3 минуты (внизу справа полоска импорта), " +
                    "затем снова выберите пункт 6.", "Понятно");
                return;
            }
            BuildMaterials();
            BuildPrefabs();
            BuildParkScene();
            Debug.Log("[ВЭУ] полная пересборка завершена — жмите Play");
        }

        [MenuItem("WtgTools/6. Rebuild all")]
        public static void RebuildAll_EN() => RebuildAll();

        /// <summary>
        /// Диагностика одной кнопкой: печатает в Console всё, что нужно,
        /// чтобы понять, почему что-то не собралось. Полезно новичку:
        /// достаточно нажать пункт 7 и скопировать текст из Console.
        /// </summary>
        [MenuItem("Tools/ВЭУ/7. Диагностика (что не так)", priority = 7)]
        public static void Diagnose()
        {
            var sb = new StringBuilder();
            sb.AppendLine("[ВЭУ] ===== диагностика =====");
            sb.AppendLine($"[ВЭУ] Unity {Application.unityVersion}, " +
                          $"{(Application.isBatchMode ? "batch" : "редактор")}");
            sb.AppendLine($"[ВЭУ] путь проекта: {Directory.GetParent(Application.dataPath)?.FullName}");

            string[] must = {
                "Scripts/GrassInstancer.cs", "Scripts/WindSystem.cs",
                "Scripts/WindTurbineController.cs", "Scripts/DoorController.cs",
                "Scripts/PlayerClimber.cs", "Scripts/ParkInput.cs",
                "Scripts/TurbineParkSpawner.cs", "Scripts/ParkSky.cs",
                "Scripts/DaylightCycle.cs", "Scripts/GrassCarpet.cs",
                "Shaders/GrassTuft.shader", "Shaders/GrassCarpet.shader",
                "Textures/field_meadow_far.png",
                "Shaders/ParkSky.shader",
                "field.json", "wtg_manifest.json",
            };
            foreach (var rel in must)
                sb.AppendLine($"[ВЭУ] файл {rel}: " +
                              (File.Exists(Path.Combine(Root, rel)) ? "есть" : "НЕТ!"));

            var manifest = WtgManifest.Load();
            sb.AppendLine(manifest == null
                ? "[ВЭУ] wtg_manifest.json НЕ прочитан — пункты 1–3 не сработают"
                : $"[ВЭУ] манифест: машин {manifest.turbines.Count}");
            var field = WtgField.Load();
            sb.AppendLine(field == null
                ? "[ВЭУ] field.json НЕ прочитан — сцена соберётся без рельефа"
                : $"[ВЭУ] поле: {field.size:0} м, площадок {field.sites?.Count ?? 0}");

            int mats = 0, prefs = 0;
            foreach (var f in AssetDatabase.FindAssets("t:Material", new[] { MaterialDir })) mats++;
            foreach (var f in AssetDatabase.FindAssets("t:GameObject", new[] { PrefabDir })) prefs++;
            sb.AppendLine($"[ВЭУ] материалов {mats}, префабов {prefs}");

            var scene = UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene();
            sb.AppendLine($"[ВЭУ] открытая сцена: «{scene.name}» " +
                          $"({(string.IsNullOrEmpty(scene.path) ? "не сохранена" : scene.path)})");

            int machines = ParkFind.All<WindTurbineController>().Length;
            int winds = ParkFind.All<WindSystem>().Length;
            int grass = ParkFind.All<GrassInstancer>().Length;
            int players = ParkFind.All<PlayerClimber>().Length;
            int skys = ParkFind.All<ParkSky>().Length;
            int days = ParkFind.All<DaylightCycle>().Length;
            // старая трава (TrailGrass удалён из проекта) — объект-пустышка
            int legacyGrass = 0;
            foreach (var root in UnityEngine.SceneManagement.SceneManager
                         .GetActiveScene().GetRootGameObjects())
                foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                    if (mb != null && mb.GetType().Name == "TrailGrass") legacyGrass++;
            if (legacyGrass > 0)
                sb.AppendLine($"[ВЭУ] ВНИМАНИЕ: {legacyGrass} объект(ов) со старой травой — " +
                              "прогоните пункт 6 или 5б, трава пересоберётся на GPU");

            sb.AppendLine($"[ВЭУ] в сцене: машин {machines}, WindSystem {winds}, " +
                          $"трава {grass}, игрок {players}");
            sb.AppendLine($"[ВЭУ] небо (ParkSky) {skys}, время суток (DaylightCycle) {days}");
            if (days == 0)
                sb.AppendLine("[ВЭУ] ПОДСКАЗКА: нет объекта «Daylight» — небо и время " +
                              "суток не управляются. Выполните пункт 3 (или 6).");

            sb.AppendLine($"[ВЭУ] буханка: в сцене {ParkFind.All<UazVehicle>().Length}, " +
                          $"модель {(File.Exists(UazBuilder.ModelPath) ? "есть" : "НЕТ")}, " +
                          $"префаб {(File.Exists(UazBuilder.PrefabPath) ? "есть" : "НЕТ — Tools → ВЭУ → 8")}");

            var srp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            sb.AppendLine($"[ВЭУ] пайплайн: {(srp == null ? "Built-in" : srp.GetType().Name)}");
            sb.AppendLine($"[ВЭУ] цветовое пространство: {PlayerSettings.colorSpace}");
            sb.AppendLine($"[ВЭУ] разработка под: {EditorUserBuildSettings.activeBuildTarget}");

            if (mats == 0)
                sb.AppendLine("[ВЭУ] ПОДСКАЗКА: материалов нет — выполните пункт 1 " +
                              "(или 6, он делает всё сам).");
            if (prefs == 0)
                sb.AppendLine("[ВЭУ] ПОДСКАЗКА: префабов нет — выполните пункт 2 (или 6).");
            if (machines == 0)
                sb.AppendLine("[ВЭУ] ПОДСКАЗКА: в сцене нет машин — откройте " +
                              "Assets/WindTurbinePark/Scenes/WindTurbinePark.unity " +
                              "или выполните пункт 3 (или 6).");
            sb.AppendLine("[ВЭУ] ===== конец диагностики =====");
            Debug.Log(sb.ToString());
        }

        [MenuItem("WtgTools/7. Diagnostics")]
        public static void Diagnose_EN() => Diagnose();

        /// <summary>
        /// Меню не видно — значит Unity ещё не собрал скрипты редактора.
        /// Срабатываем сами: как только импорт закончится и сцены ещё нет,
        /// собираем парк и пишем в Console, что готово.
        /// </summary>
        [InitializeOnLoadMethod]
        static void AutoBuildOnce()
        {
            if (SessionState.GetBool("WtgAutoBuildDone", false)) return;
            EditorApplication.delayCall += TryAutoBuild;
        }

        static void TryAutoBuild()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += TryAutoBuild;   // Unity занят импортом
                return;
            }
            if (SessionState.GetBool("WtgAutoBuildDone", false)) return;
            SessionState.SetBool("WtgAutoBuildDone", true);

            var path = Root + "/Scenes/WindTurbinePark.unity";
            if (System.IO.File.Exists(path))
            {
                Debug.Log("[ВЭУ] готово. Откройте " + path +
                          " (двойной щелчок в окне Project) и нажмите ▶.");
                return;
            }
            Debug.Log("[ВЭУ] первый запуск: собираю парк автоматически…");
            try
            {
                RebuildAll();
                Debug.Log("[ВЭУ] сцена собрана автоматически, нажмите ▶.");
            }
            catch (System.Exception e)
            {
                Debug.LogError("[ВЭУ] автосборка не удалась: " + e.Message +
                               "\nОткройте Tools → ВЭУ → 6 и посмотрите Console.");
            }
        }

        [MenuItem("Tools/ВЭУ/3. Выставить сцену с парком")]
        public static void BuildParkScene()
        {
            var manifest = WtgManifest.Load();
            if (manifest == null) return;
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                UnityEditor.SceneManagement.NewSceneSetup.DefaultGameObjects,
                UnityEditor.SceneManagement.NewSceneMode.Single);

            var prefabs = new List<GameObject>();
            foreach (var t in manifest.turbines)
            {
                string p = $"{PrefabDir}/WTG_{t.id:00}_{Slug(t.name)}.prefab";
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                if (go != null) prefabs.Add(go);
            }

            // Рельеф и расстановка берутся из field.json (его генерирует
            // tools/wtg/field.py) — то же поле, что в браузерном превью.
            var field = WtgField.Load();
            if (field != null)
                WtgTerrainBuilder.Build(field);

            var parkGo = new GameObject("WindTurbinePark");
            var park = parkGo.AddComponent<TurbineParkSpawner>();
            park.turbinePrefabs = prefabs.ToArray();
            if (field != null && field.sites.Count > 0)
            {
                park.useSites = true;
                var sites = new List<TurbineParkSpawner.Site>();
                foreach (var s in field.sites)
                {
                    int idx = Mathf.Clamp(s.id - 1, 0, Mathf.Max(0, prefabs.Count - 1));
                    sites.Add(new TurbineParkSpawner.Site
                    {
                        prefabIndex = idx,
                        // машина ставится туда, где реально стоит плита:
                        // рельеф вокруг площадки немного ниже метки сайта
                        position = new Vector3(s.x, s.y, s.z),
                        yaw = s.yaw,
                        groundY = s.y,
                    });
                }
                park.sites = sites.ToArray();
            }
            else
            {
                park.count = Mathf.Max(1, prefabs.Count);
            }
            park.Spawn();

            // единый ветер для всех ВЭУ и травы
            if (ParkFind.First<WindSystem>() == null)
            {
                var windGo = new GameObject("WindSystem");
                var wind = windGo.AddComponent<WindSystem>();
                wind.directionDeg = 210f;
                wind.baseSpeed = 9.5f;
            }

            // машины: смотреть по ветру, трава гнётся туда же
            foreach (var ctl in park.GetComponentsInChildren<WindTurbineController>(true))
            {
                ctl.followWind = true;
                // 0 — все машины смотрят СТРОГО в одну сторону (общий ветер)
                ctl.yawJitter = 0f;
                ctl.yawSpeed = 2.5f;
                ctl.nominalRpm = 11.5f;
                ctl.maxDegPerSecond = 90f;
            }

            // Игрока ставим ДО травы: сетка чанков строится вокруг игрока,
            // иначе трава вырастает в центре карты, а вы стоите у площадки 01
            CreatePlayer();

            // Буханка рядом с игроком: ездит на WASD, садиться по F (если модель уже импортирована)
            UazBuilder.PlaceInSceneIfPossible();

            // Колышущаяся трава: один меш на чанк, детальный LOD — по подходу
            AddGrass(field);

            var sunLight = ParkFind.First<Light>();
            if (sunLight != null && sunLight.type == LightType.Directional)
            {
                sunLight.transform.rotation = Quaternion.Euler(38f, -35f, 0f);
                sunLight.color = new Color(1f, 0.96f, 0.88f);
                sunLight.intensity = 1.15f;
                sunLight.shadows = LightShadows.Soft;
            }
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = new Color(0.66f, 0.70f, 0.70f);
            // карта 6.4 км: туман должен начинаться далеко, иначе парк
            // выглядит как комната 600 м
            RenderSettings.fogStartDistance = 600f;
            RenderSettings.fogEndDistance = 2600f;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.52f, 0.58f, 0.66f);
            // нейтральный «экватор»: без зелёного сдвига (было 0.44, 0.45, 0.42)
            RenderSettings.ambientEquatorColor = new Color(0.46f, 0.46f, 0.45f);
            RenderSettings.ambientGroundColor = new Color(0.20f, 0.19f, 0.15f);

            Directory.CreateDirectory(Root + "/Scenes");
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene, Root + "/Scenes/WindTurbinePark.unity");
            // Небо с движущимися облаками + солнце по реальным часам.
            // Ставим ПОСЛЕ настройки солнца: DaylightCycle сам им управляет.
            ParkSky.Ensure();          // купол неба с облаками
            // Ретро-фильтр ставим на камеру ПРИ СБОРКЕ СЦЕНЫ: раньше пункт 3
            // не трогал фильтр вообще, и если игрока ставили раньше правки
            // скриптов, на камере его просто не было. Фильтр должен быть
            // включён всегда, без клавиш.
            RetroPost.AttachToAllCameras();
            var day = DaylightCycle.Ensure();
            if (day != null && day.sun == null) day.sun = FindSun();
            Debug.Log("[ВЭУ] сцена парка создана · небо с облаками и время суток " +
                      "по вашим часам — крутите в инспекторе объекта «Daylight» " +
                      "ползунок Manual Hour\n" +
                      "Play → WASD, Shift, ЛКМ — обзор, E — лестница, F — сесть в буханку");
        }

        /// <summary>Первое направленное солнце в сцене (его крутит DaylightCycle).</summary>
        internal static Light FindSun()
        {
            var lights = ParkFind.All<Light>();
            foreach (var l in lights)
                if (l != null && l.type == LightType.Directional) return l;
            return null;
        }

        [MenuItem("WtgTools/3. Build park scene")]
        public static void BuildParkScene_EN() => BuildParkScene();
    }

    /// <summary>Меш рельефа и полотна дорог из field.json.</summary>
    public static class WtgTerrainBuilder
    {
        /// <summary>Собрать GameObject «Field» с мешем рельефа и дорог.</summary>
        public static GameObject Build(WtgField f)
        {
            int n = f.grid;
            if (f.heights == null || f.heights.Length != n * n)
            {
                Debug.LogError($"[ВЭУ] field.json: ожидалось {n * n} высот, пришло {f.heights?.Length ?? 0}");
                return null;
            }
            // единицы: дециметры -> метры
            float unit = Units(f);
            float half = f.size * 0.5f;
            float step = f.spacing > 0 ? f.spacing : f.size / (n - 1);

            // Высоты с поправкой на площадки: вокруг каждой машины рельеф
            // выравнивается в круг радиусом PAD_FLAT, иначе фундамент одной
            // стороной торчит из травы, а другой — проваливается.
            float[] hgt = FlattenAroundSites(f, unit, step, half, n);

            var verts = new Vector3[n * n];
            var uvs = new Vector2[n * n];
            for (int iz = 0; iz < n; iz++)
            {
                for (int ix = 0; ix < n; ix++)
                {
                    int i = iz * n + ix;
                    float x = -half + ix * step;
                    float z = -half + iz * step;
                    verts[i] = new Vector3(x, hgt[i], z);
                    uvs[i] = new Vector2(x / 8f, z / 8f);   // тайл травы 8 м
                }
            }
            var tris = new int[(n - 1) * (n - 1) * 6];
            int t = 0;
            for (int iz = 0; iz < n - 1; iz++)
            {
                for (int ix = 0; ix < n - 1; ix++)
                {
                    int a = iz * n + ix, b = a + 1, c = a + n + 1, d = a + n;
                    tris[t++] = a; tris[t++] = c; tris[t++] = b;
                    tris[t++] = a; tris[t++] = d; tris[t++] = c;
                }
            }
            var mesh = new Mesh { name = "FieldMesh" };
            if (n * n > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            Directory.CreateDirectory(WtgAssetPostprocessor.Root + "/Meshes");
            mesh.name = "FieldMesh";
            AssetDatabase.CreateAsset(mesh, WtgAssetPostprocessor.Root + "/Meshes/FieldMesh.asset");

            var go = new GameObject("Field");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            var mat = AssetDatabase.LoadAssetAtPath<Material>(
                          WtgAssetPostprocessor.MaterialDir + "/M_field_grass.mat")
                     ?? WtgAssetPostprocessor.MaterialForTexture("field_grass");
            if (mat != null) mr.sharedMaterial = mat;
            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;

            // дороги — отдельным мешем, чтобы им можно было дать свою текстуру
            var roadGo = BuildRoads(f);
            if (roadGo != null) roadGo.transform.SetParent(go.transform, false);
            return go;
        }

        /// <summary>Множитель высот: в field.json они в дециметрах.</summary>
        static float Units(WtgField f) => UnitsPublic(f);

        /// <summary>То же для других инструментов (пункт меню 4).</summary>
        public static float UnitsPublic(WtgField f) =>
            (f.heightUnit == "decimetres") ? 0.1f : 1f;

        static GameObject BuildRoads(WtgField f)
        {
            if (f.roads == null || f.roads.Count == 0) return null;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            float half = f.roadHalfWidth > 0 ? f.roadHalfWidth : 2.6f;
            foreach (var line in f.roads)
            {
                for (int k = 0; k < line.Count - 1; k++)
                {
                    Vector2 a = new Vector2(line[k][0], line[k][1]);
                    Vector2 b = new Vector2(line[k + 1][0], line[k + 1][1]);
                    Vector2 d = b - a;
                    float L = d.magnitude;
                    if (L < 1e-4f) continue;
                    Vector2 nrm = new Vector2(-d.y, d.x) / L * half;
                    int baseIdx = verts.Count;
                    Add(verts, uvs, f, new Vector2(a.x + nrm.x, a.y + nrm.y), 0f, k * 0.5f);
                    Add(verts, uvs, f, new Vector2(a.x - nrm.x, a.y - nrm.y), 1f, k * 0.5f);
                    Add(verts, uvs, f, new Vector2(b.x - nrm.x, b.y - nrm.y), 1f, (k + 1) * 0.5f);
                    Add(verts, uvs, f, new Vector2(b.x + nrm.x, b.y + nrm.y), 0f, (k + 1) * 0.5f);
                    tris.Add(baseIdx); tris.Add(baseIdx + 2); tris.Add(baseIdx + 1);
                    tris.Add(baseIdx); tris.Add(baseIdx + 3); tris.Add(baseIdx + 2);
                }
            }
            if (verts.Count == 0) return null;
            var mesh = new Mesh { name = "RoadMesh" };
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();

            Directory.CreateDirectory(WtgAssetPostprocessor.Root + "/Meshes");
            mesh.name = "RoadMesh";
            AssetDatabase.CreateAsset(mesh, WtgAssetPostprocessor.Root + "/Meshes/RoadMesh.asset");

            var go = new GameObject("Roads");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            var mat = AssetDatabase.LoadAssetAtPath<Material>(
                          WtgAssetPostprocessor.MaterialDir + "/M_field_track.mat")
                     ?? WtgAssetPostprocessor.MaterialForTexture("field_track");
            if (mat != null) mr.sharedMaterial = mat;
            return go;
        }

        /// <summary>Вершина полотна: высота берётся из рельефа (билинейно) + 8 см.</summary>
        static void Add(List<Vector3> verts, List<Vector2> uvs, WtgField f,
                        Vector2 xz, float u, float v)
        {
            verts.Add(new Vector3(xz.x, HeightAt(f, xz.x, xz.y, Units(f)) + 0.08f, xz.y));
            uvs.Add(new Vector2(u, v));
        }

        /// <summary>Билинейная высота рельефа в метрах.</summary>
        /// <summary>Радиус ровной площадки вокруг машины, м (плита + откос).</summary>
        public const float PAD_FLAT = 14.5f;
        /// <summary>Ширина плавного перехода от площадки к рельефу, м.</summary>
        public const float PAD_BLEND = 10f;

        /// <summary>
        /// Высоты поля с выровненными площадками под ВЭУ.
        /// Площадка = ровный круг, уровень берётся из field.json (метка сайта),
        /// затем плавный «откос» к природному рельефу. Плита модели ляжет
        /// вплотную к земле, а не утонет и не повиснет.
        /// </summary>
        public static float[] FlattenAroundSites(WtgField f, float unit,
                                                 float step, float half, int n)
        {
            var h = new float[f.heights.Length];
            for (int i = 0; i < h.Length; i++) h[i] = f.heights[i] * unit;
            if (f.sites == null || f.sites.Count == 0) return h;

            float outer = PAD_FLAT + PAD_BLEND;
            for (int iz = 0; iz < n; iz++)
            {
                float z = -half + iz * step;
                for (int ix = 0; ix < n; ix++)
                {
                    float x = -half + ix * step;
                    int vidx = iz * n + ix;
                    foreach (var site in f.sites)
                    {
                        float d = Mathf.Sqrt((x - site.x) * (x - site.x) +
                                             (z - site.z) * (z - site.z));
                        if (d > outer) continue;
                        // 1 внутри площадки, 0 на внешней границе откоса
                        float w = d <= PAD_FLAT ? 1f
                                : 1f - Mathf.SmoothStep(0f, 1f, (d - PAD_FLAT) / PAD_BLEND);
                        h[vidx] = Mathf.Lerp(h[vidx], site.y, w);
                    }
                }
            }
            return h;
        }

        /// <summary>
        /// Высота рельефа в точке — с учётом выровненных площадок под ВЭУ
        /// (та же формула, что в FlattenAroundSites). Используется для
        /// постановки игрока и «посадки» машин.
        /// </summary>
        public static float HeightAt(WtgField f, float x, float z, float unit)
        {
            float baseH = RawHeightAt(f, x, z, unit);
            if (f.sites == null) return baseH;
            float outer = PAD_FLAT + PAD_BLEND;
            foreach (var site in f.sites)
            {
                float d = Mathf.Sqrt((x - site.x) * (x - site.x) +
                                     (z - site.z) * (z - site.z));
                if (d > outer) continue;
                float w = d <= PAD_FLAT ? 1f
                        : 1f - Mathf.SmoothStep(0f, 1f, (d - PAD_FLAT) / PAD_BLEND);
                baseH = Mathf.Lerp(baseH, site.y, w);
            }
            return baseH;
        }

        static float RawHeightAt(WtgField f, float x, float z, float unit)
        {
            int n = f.grid;
            float half = f.size * 0.5f;
            float step = f.spacing > 0 ? f.spacing : f.size / (n - 1);
            float fx = Mathf.Clamp((x + half) / step, 0f, n - 1.001f);
            float fz = Mathf.Clamp((z + half) / step, 0f, n - 1.001f);
            int ix = (int)fx, iz = (int)fz;
            float tx = fx - ix, tz = fz - iz;
            float h00 = f.heights[iz * n + ix];
            float h10 = f.heights[iz * n + ix + 1];
            float h01 = f.heights[(iz + 1) * n + ix];
            float h11 = f.heights[(iz + 1) * n + ix + 1];
            float a = Mathf.Lerp(h00, h10, tx);
            float b = Mathf.Lerp(h01, h11, tx);
            return Mathf.Lerp(a, b, tz) * unit;
        }
    }

    /// <summary>Обёртка над field.json: рельеф поля и точки ВЭУ.</summary>
    public class WtgField
    {
        public float size;
        public int grid;
        public float spacing;
        public string heightUnit;
        public int[] heights;
        public List<Site> sites = new List<Site>();
        public List<List<float[]>> roads = new List<List<float[]>>();
        public float roadHalfWidth;
        public string[] textures;

        [System.Serializable]
        public class Site
        {
            public int id;
            public string name;
            public float x;
            public float y;
            public float z;
            public float yaw;
            public int wear;
        }

        public static WtgField Load()
        {
            string path = WtgAssetPostprocessor.Root + "/field.json";
            if (!System.IO.File.Exists(path))
            {
                Debug.LogWarning("[ВЭУ] не найден field.json — запустите python3 tools/wtg/field.py");
                return null;
            }
            return JsonUtility.FromJson<WtgField>(System.IO.File.ReadAllText(path, System.Text.Encoding.UTF8));
        }
    }

    /// <summary>Обёртка над wtg_manifest.json.</summary>
    public class WtgManifest
    {
        public string generated;
        public string units;
        public string upAxis;
        public List<Turbine> turbines = new List<Turbine>();

        [System.Serializable]
        public class MaterialInfo
        {
            public string name;
            public string texture;
            public float metresPerTile;
            public float metallic;
            public float smoothness;
        }

        [System.Serializable]
        public class Ladder
        {
            // В JSON поле называется "base", но base — ключевое слово C#,
            // поэтому в C# оно зовётся basePoint; JSON переименовывается
            // перед разбором (см. ReadManifest).
            public float[] basePoint;
            public float height;
            public float width;
            public float[] face;
            public bool cage;
            public string name;
            // верх тетивы (лестница наклонена по конусу башни)
            public List<float> top = new List<float>();
            public List<float> axis = new List<float>();
        }

        [System.Serializable]
        public class Runtime
        {
            public float[] chassisCenter;
            public float chassisRadius;
            public List<Ladder> ladders = new List<Ladder>();
            public float climbTopY;
            public float nacelleY;
            public float rotorRadius;
            public float nominalRpm;
            public string yawAxis;
            // новинка: низ модели по Y (обычно -1.4) и оси анимации
            public float baseOffsetY;      // низ модели по Y (из bbox)
            public string rotorAxis = "z";
            public string bladeAxis = "y";
        }

        [System.Serializable]
        public class NodeInfo
        {
            public string path;
            public string name;
            public string role;
            public int triangles;
            // локальная матрица 4x4 построчно (строка за строкой)
            public float[] transform;
            public NodeMeta meta;
        }

        [System.Serializable]
        public class NodeMeta
        {
            public string role;
            public float rpm;
            public string axis;
            public float pitch;
            public float sign;          // направление открытия створки
            public float open_angle;    // угол из модели
        }

        [System.Serializable]
        public class Bbox
        {
            public float[] min;
            public float[] max;
            public float[] size;
        }

        [System.Serializable]
        public class Turbine
        {
            public int id;
            public string name;
            public string model;
            public string notes;
            public int wear;
            public string paint;
            public string paint2;
            public string number;
            public float towerHeight;
            public float rotorDiameter;
            public float hubHeight;
            public int blades;
            public int triangles;
            public Runtime runtime;
            public List<NodeInfo> nodes = new List<NodeInfo>();
            public Bbox bbox;
            public List<MaterialInfo> materials = new List<MaterialInfo>();
        }

        public static WtgManifest Load()
        {
            string path = WtgAssetPostprocessor.Root + "/wtg_manifest.json";
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path);
            // "base" — ключевое слово C#, в модели оно называется basePoint
            if (json.Contains("\"base\""))
                json = System.Text.RegularExpressions.Regex.Replace(
                    json, "\"base\"\\s*:", "\"basePoint\":");
            var m = JsonUtility.FromJson<WtgManifest>(json);
            return m;
        }
    }
}
