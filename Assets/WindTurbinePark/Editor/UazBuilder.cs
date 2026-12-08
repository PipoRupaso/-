#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

namespace WindTurbinePark.EditorTools
{
    /// <summary>
    /// Сборка «буханки» в редакторе: настройка текстур (Point, без сжатия), материалы на ретро-шейдере, префаб с
    /// физикой, камерой, HUD, звуком и посадкой по F. Префаб кладётся в Resources/Vehicles — оттуда машину берёт
    /// автопоявление при нажатии Play (UazVehicleSpawner), так что работает и в уже собранной сцене.
    ///
    /// Запускается тремя способами:
    ///  • сам, один раз после импорта (если префаба нет или он от старой версии скриптов);
    ///  • меню Tools → ВЭУ → 8. Буханка: собрать и поставить в сцену;
    ///  • как часть пункта 6 «Собрать всё заново» (машина ставится рядом с игроком).
    /// </summary>
    public static class UazBuilder
    {
        public const string VehicleDir = WtgAssetPostprocessor.Root + "/Vehicles/UAZ_Bukhanka";
        public const string ModelPath = VehicleDir + "/Models/UAZ_Bukhanka.dae";
        public const string TexDir = VehicleDir + "/Textures";
        public const string MatDir = VehicleDir + "/Materials";
        public const string ResourcesDir = WtgAssetPostprocessor.Root + "/Resources/Vehicles";
        public const string PrefabPath = ResourcesDir + "/UAZ_Bukhanka.prefab";

        /// <summary>Поднимите число, когда меняется состав компонентов префаба: старый префаб соберётся заново.</summary>
        const int PrefabVersion = 2;
        /// <summary>EditorPrefs общие для всех проектов на машине — ключ привязываем к пути проекта.</summary>
        static string VersionKey { get { return "WtgUazPrefabVersion:" + Application.dataPath; } }
        /// <summary>
        /// «Ретро-дрожание» вершин у машины ВЫКЛЮЧЕНО (640 — правый край ползунка _Snap, шейдер RetroPS1 тогда снап пропускает).
        /// С ним вершины стёкол и краски по-разному «прилипали» к экранной сетке и стёкла рябили при вращении камеры.
        /// </summary>
        const float CarSnap = 640f;
        /// <summary>Непрозрачность стёкол (шейдер RetroGlass): салон виден сквозь них, но стекло читается тёмным.</summary>
        const float GlassAlpha = 0.42f;

        // ================================================================== меню
        [MenuItem("Tools/ВЭУ/8. Буханка: собрать и поставить в сцену", priority = 8)]
        public static void BuildAndPlace()
        {
            GameObject prefab = BuildPrefab();
            if (prefab == null) return;
            PlaceInScene(prefab);
        }

        [MenuItem("WtgTools/8. Build UAZ and place in scene")]
        public static void BuildAndPlace_EN() { BuildAndPlace(); }

        /// <summary>Для пункта 6: если модель есть — собрать префаб (при необходимости) и поставить машину в сцену.</summary>
        public static void PlaceInSceneIfPossible()
        {
            if (!File.Exists(ModelPath)) return;
            GameObject prefab = EnsurePrefab(false);
            if (prefab != null) PlaceInScene(prefab);
        }

        // ================================================================== префаб
        public static GameObject EnsurePrefab(bool force)
        {
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (existing != null && !force && EditorPrefs.GetInt(VersionKey, 0) == PrefabVersion) return existing;
            return BuildPrefab();
        }

        public static GameObject BuildPrefab()
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (model == null)
            {
                Debug.LogWarning("[Буханка] модель " + ModelPath + " ещё не импортирована Unity — подождите конца импорта и повторите");
                return null;
            }
            ConfigureTextures();

            var root = new GameObject("UAZ_Bukhanka");
            var rb = root.AddComponent<Rigidbody>();
            rb.mass = 1850f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;

            var inst = (GameObject)PrefabUtility.InstantiatePrefab(model);
            inst.name = "Model";
            inst.transform.SetParent(root.transform, false);
            inst.transform.localPosition = Vector3.zero;
            inst.transform.localRotation = Quaternion.identity;

            // Unity 6 неверно читает <matrix> узлов из DAE (то же было с гондолой ВЭУ): колёса могут оказаться в одной точке.
            // Расставляем их по размерам модели здесь, чтобы префаб был верен и в редакторе; на исправную модель не влияет.
            if (UazVehicle.RepairWheelPoses(inst.transform))
                Debug.Log("[Буханка] позы колёс из DAE не совпали с расчётными — выставлены по размерам модели");

            int remapped = 0, missed = 0;
            foreach (var r in inst.GetComponentsInChildren<Renderer>(true))
            {
                Material[] src = r.sharedMaterials;
                var dst = new Material[src.Length];
                for (int i = 0; i < src.Length; i++)
                {
                    string n = src[i] != null ? CleanMaterialName(src[i].name) : "";
                    Material m = n.Length > 0 ? GetMaterial(n) : null;
                    // имя материала импортёр мог взять из id (mat_…) или переименовать — тогда ищем по имени его текстуры
                    if (m == null && src[i] != null && src[i].mainTexture != null)
                    {
                        n = CleanMaterialName(src[i].mainTexture.name);
                        m = n.Length > 0 ? GetMaterial(n) : null;
                    }
                    dst[i] = m != null ? m : src[i];
                    if (m != null) remapped++; else missed++;
                }
                r.sharedMaterials = dst;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            }

            var car = root.AddComponent<UazVehicle>();
            car.model = inst.transform;
            root.AddComponent<UazVehicleVisuals>();
            root.AddComponent<UazVehicleCockpit>();
            root.AddComponent<UazVehicleEntry>();
            root.AddComponent<UazVehicleCamera>();
            root.AddComponent<UazVehicleHud>();
            root.AddComponent<UazVehicleAudio>();

            Directory.CreateDirectory(ResourcesDir);
            GameObject prefab = null;
            try
            {
                prefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            }
            catch (System.Exception e)
            {
                Debug.LogError("[Буханка] не удалось сохранить префаб: " + e.Message);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            if (prefab != null)
            {
                EditorPrefs.SetInt(VersionKey, PrefabVersion);
                Debug.Log("[Буханка] префаб собран: " + PrefabPath + " (материалов назначено " + remapped + "). " +
                          "Нажмите Play — машина появится рядом с игроком; F — сесть.");
                if (missed > 0)
                    Debug.LogWarning("[Буханка] " + missed + " материал(ов) модели не найдено среди текстур " + TexDir +
                                     " — они остались как их создал импортёр (серые/розовые). Дождитесь конца импорта и соберите заново (меню 8).");
            }
            return prefab;
        }

        // ================================================================== материалы и текстуры
        /// <summary>Имя материала из модели → короткое имя: убираем возможные суффиксы импортёра.</summary>
        static string CleanMaterialName(string n)
        {
            if (string.IsNullOrEmpty(n)) return "";
            if (n.EndsWith(" (Instance)")) n = n.Substring(0, n.Length - " (Instance)".Length);
            if (n.StartsWith("m_")) n = n.Substring(2);
            if (n.StartsWith("mat_")) n = n.Substring(4);
            if (n.StartsWith("uaz_")) n = n.Substring(4);
            if (n.EndsWith("-material")) n = n.Substring(0, n.Length - "-material".Length);
            if (n.EndsWith("_material")) n = n.Substring(0, n.Length - "_material".Length);
            return n;
        }

        static Shader FindShader(string shortName)
        {
            // стекло — отдельный полупрозрачный шейдер (салон виден сквозь него); нет его — обычный ретро-шейдер
            if (shortName == "glass")
            {
                Shader g = Shader.Find("WindTurbinePark/RetroGlass");
                if (g != null) return g;
            }
            Shader s = Shader.Find("WindTurbinePark/RetroPS1");
            if (s == null) s = Shader.Find("Universal Render Pipeline/Unlit");
            if (s == null) s = Shader.Find("Unlit/Texture");
            if (s == null) s = Shader.Find("Standard");
            return s;
        }

        static Material GetMaterial(string shortName)
        {
            string texPath = TexDir + "/uaz_" + shortName + ".png";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            if (tex == null) return null;                       // нет такой текстуры — оставляем материал импортёра

            Shader shader = FindShader(shortName);
            string path = MatDir + "/UAZ_" + shortName + ".mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                Directory.CreateDirectory(MatDir);
                mat = new Material(shader);
                mat.name = "UAZ_" + shortName;
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != shader) mat.shader = shader;

            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            if (mat.HasProperty("_Snap")) mat.SetFloat("_Snap", CarSnap);
            if (shortName == "glass" && mat.HasProperty("_Alpha")) mat.SetFloat("_Alpha", GlassAlpha);
            if (mat.HasProperty("_SpecIntensity"))
            {
                bool shiny = shortName == "glass" || shortName == "chrome" || shortName == "headlight" || shortName == "mirror";
                mat.SetFloat("_SpecIntensity", shiny ? 0.42f : 0.14f);
            }
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>Текстуры буханки: Point-фильтр, без сжатия и мип-уровней (PS1). Применяется и к уже импортированным.</summary>
        public static void ConfigureTextures()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", new[] { TexDir }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var ti = AssetImporter.GetAtPath(path) as TextureImporter;
                if (ti == null) continue;
                if (ApplyTextureRules(ti)) ti.SaveAndReimport();
            }
        }

        /// <summary>Возвращает true, если что-то изменилось.</summary>
        internal static bool ApplyTextureRules(TextureImporter ti)
        {
            bool changed = false;
            if (ti.filterMode != FilterMode.Point) { ti.filterMode = FilterMode.Point; changed = true; }
            if (ti.mipmapEnabled) { ti.mipmapEnabled = false; changed = true; }
            if (ti.textureCompression != TextureImporterCompression.Uncompressed) { ti.textureCompression = TextureImporterCompression.Uncompressed; changed = true; }
            if (ti.maxTextureSize != 512) { ti.maxTextureSize = 512; changed = true; }
            if (ti.wrapMode != TextureWrapMode.Repeat) { ti.wrapMode = TextureWrapMode.Repeat; changed = true; }
            if (ti.anisoLevel != 0) { ti.anisoLevel = 0; changed = true; }
            // 512×224 и т.п.: без этого Unity растянула бы текстуру до степени двойки и размазала бы пиксели
            if (ti.npotScale != TextureImporterNPOTScale.None) { ti.npotScale = TextureImporterNPOTScale.None; changed = true; }
            if (!ti.sRGBTexture) { ti.sRGBTexture = true; changed = true; }
            if (ti.alphaSource != TextureImporterAlphaSource.None) { ti.alphaSource = TextureImporterAlphaSource.None; changed = true; }
            return changed;
        }

        // ================================================================== сцена
        /// <summary>Поставить машину в открытую сцену рядом с игроком (если её там ещё нет).</summary>
        public static GameObject PlaceInScene(GameObject prefab)
        {
            var existing = ParkFind.First<UazVehicle>();
            if (existing != null)
            {
                Selection.activeGameObject = existing.gameObject;
                Debug.Log("[Буханка] машина уже в сцене — оставляю как есть");
                return existing.gameObject;
            }

            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            go.name = "UAZ_Bukhanka";

            Vector3 pos = new Vector3(8f, 0.4f, 8f);
            Quaternion rot = Quaternion.identity;
            var player = ParkFind.First<PlayerClimber>();
            if (player != null)
            {
                Physics.SyncTransforms();       // коллайдеры рельефа, созданные только что, должны быть видны запросам
                Vector3 toAnchor;
                UazVehicleSpawner.FindSpot(player.transform, out pos, out toAnchor);
                // водительская дверь — к игроку
                rot = UazVehicleSpawner.YawForDriverDoor(toAnchor, DriverSideOf(go));
            }
            var field = WtgField.Load();
            if (field != null)
                pos.y = WtgTerrainBuilder.HeightAt(field, pos.x, pos.z, WtgTerrainBuilder.UnitsPublic(field));
            pos.y += 0.3f;

            go.transform.position = pos;
            go.transform.rotation = rot;
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            Selection.activeGameObject = go;
            Debug.Log("[Буханка] машина поставлена в сцену: " + pos + ". Play → F у машины — сесть, WASD — ехать.");
            return go;
        }

        /// <summary>
        /// С какой стороны (+1 — слева по X машины, −1 — справа) водительская дверь у только что поставленной машины.
        /// Во время игры это считает сам UazVehicle; здесь — то же по мешу левой передней двери.
        /// </summary>
        static float DriverSideOf(GameObject car)
        {
            Transform door = UazVehicle.FindDeep(car.transform, "door_front_L");
            if (door == null) return 1f;
            var mf = door.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return 1f;
            Vector3 c = car.transform.InverseTransformPoint(door.TransformPoint(mf.sharedMesh.bounds.center));
            return c.x >= 0f ? 1f : -1f;
        }

        // ================================================================== автосборка после импорта
        static double _autoStart;

        [InitializeOnLoadMethod]
        static void AutoBuildHook()
        {
            _autoStart = EditorApplication.timeSinceStartup;
            EditorApplication.delayCall += AutoBuildTick;
        }

        static void AutoBuildTick()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += AutoBuildTick;      // Unity занят импортом — ждём
                return;
            }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (prefab != null && EditorPrefs.GetInt(VersionKey, 0) == PrefabVersion) return;
            if (!File.Exists(ModelPath)) return;                    // модели в проекте нет — собирать нечего
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (model == null)
            {
                // файл есть, а Unity его ещё не импортировала: ждём до двух минут
                if (EditorApplication.timeSinceStartup - _autoStart < 120.0) EditorApplication.delayCall += AutoBuildTick;
                return;
            }
            try
            {
                BuildPrefab();
            }
            catch (System.Exception e)
            {
                Debug.LogError("[Буханка] автосборка префаба не удалась: " + e.Message + "\nTools → ВЭУ → 8 повторит попытку.");
            }
        }
    }

    /// <summary>
    /// Правила импорта текстур буханки применяются уже при первом импорте — не нужно ничего перенастраивать руками.
    /// (Правила WtgTools действуют только на WindTurbinePark/Textures.)
    /// </summary>
    public class UazAssetPostprocessor : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            var ti = assetImporter as TextureImporter;
            if (ti == null) return;
            if (assetPath.Contains("/Vehicles/UAZ_Bukhanka/Textures/"))
                UazBuilder.ApplyTextureRules(ti);
            else if ((assetPath.Contains("/WindTurbinePark/Textures/") ||
                      assetPath.Contains("/WindTurbinePark/Resources/Grass/") ||
                      assetPath.Contains("/WindTurbinePark/Resources/GrassEffects/")) &&
                     Path.GetFileName(assetPath).StartsWith("tuft_"))
                WtgAssetPostprocessor.ConfigureTexture(ti, Path.GetFileNameWithoutExtension(assetPath));
        }
    }
}
#endif
