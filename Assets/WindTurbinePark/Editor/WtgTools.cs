using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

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
            bool large = name.StartsWith("blade_") || name.StartsWith("concrete_base");
            ti.textureType = TextureImporterType.Default;
            ti.filterMode = FilterMode.Point;      // ретро, но без муара: мипы остаются
            ti.mipmapEnabled = true;
            ti.anisoLevel = 2;
            ti.maxTextureSize = large ? 256 : 128;
            ti.wrapMode = TextureWrapMode.Repeat;
            ti.textureCompression = TextureImporterCompression.Uncompressed;
            ti.sRGBTexture = true;
            ti.alphaSource = TextureImporterAlphaSource.None;
        }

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
                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", kv.Value.metallic);
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", kv.Value.smoothness);
                EditorUtility.SetDirty(mat);
                made++;
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[ВЭУ] материалов готово: {made}");
        }

        [MenuItem("Tools/ВЭУ/2. Собрать префабы с контроллерами")]
        public static void BuildPrefabs()
        {
            var manifest = WtgManifest.Load();
            if (manifest == null) { Debug.LogError("Не найден wtg_manifest.json"); return; }
            Directory.CreateDirectory(PrefabDir);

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
                        var m = AssetDatabase.LoadAssetAtPath<Material>($"{MaterialDir}/M_{src.name}.mat");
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
                    var mc = mf.gameObject.GetComponent<MeshCollider>();
                    if (mc == null) mc = mf.gameObject.AddComponent<MeshCollider>();
                    mc.sharedMesh = mf.sharedMesh;
                    mc.convex = false;
                }

                // ротор/гондола
                var ctl = go.GetComponent<WindTurbineController>();
                if (ctl == null) ctl = go.AddComponent<WindTurbineController>();
                ctl.nominalRpm = t.runtime.nominalRpm;

                // двери и люки
                foreach (var tr in go.GetComponentsInChildren<Transform>(true))
                {
                    string n = tr.name;
                    if ((n == "tower_door" || n == "nacelle_hatch" ||
                         n.StartsWith("gate_")) && tr.GetComponent<DoorController>() == null)
                    {
                        var d = tr.gameObject.AddComponent<DoorController>();
                        d.axis = Vector3.up;
                        d.openAngle = 95f;
                        d.autoOpenOnApproach = n == "tower_door";
                        if (n == "nacelle_hatch") d.openAngle = 75f;
                    }
                }

                // зоны лазания по лестницам
                var ladderRoot = new GameObject("ClimbZones");
                ladderRoot.transform.SetParent(go.transform, false);
                int li = 0;
                foreach (var l in t.runtime.ladders)
                {
                    var zoneGo = new GameObject($"LadderZone_{li++}");
                    zoneGo.transform.SetParent(ladderRoot.transform, false);
                    var zone = zoneGo.AddComponent<LadderClimbZone>();
                    zone.basePoint = new Vector3(l.basePoint[0], l.basePoint[1], l.basePoint[2]);
                    zone.faceDir = new Vector3(l.face[0], l.face[1], l.face[2]);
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

                PrefabUtility.SaveAsPrefabAsset(go, $"{PrefabDir}/{go.name}.prefab");
                Object.DestroyImmediate(go);
                Debug.Log($"[ВЭУ] префаб собран: {go.name}");
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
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

        [MenuItem("Tools/ВЭУ/3. Выставить сцену с парком")]
        public static void BuildParkScene()
        {
            var manifest = WtgManifest.Load();
            if (manifest == null) return;
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                UnityEditor.SceneManagement.NewSceneSetup.DefaultGameObjects,
                UnityEditor.SceneManagement.NewSceneMode.Single);

            var park = new GameObject("WindTurbinePark").AddComponent<TurbineParkSpawner>();
            var prefabs = new List<GameObject>();
            foreach (var t in manifest.turbines)
            {
                string p = $"{PrefabDir}/WTG_{t.id:00}_{Slug(t.name)}.prefab";
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                if (go != null) prefabs.Add(go);
            }
            park.turbinePrefabs = prefabs.ToArray();
            park.count = Mathf.Max(1, prefabs.Count);
            park.Spawn();

            var sun = Object.FindObjectOfType<Light>();
            if (sun != null && sun.type == LightType.Directional)
            {
                sun.transform.rotation = Quaternion.Euler(38f, -35f, 0f);
                sun.color = new Color(1f, 0.96f, 0.88f);
                sun.intensity = 1.15f;
                sun.shadows = LightShadows.Soft;
            }
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = new Color(0.66f, 0.70f, 0.70f);
            RenderSettings.fogStartDistance = 90f;
            RenderSettings.fogEndDistance = 620f;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.52f, 0.58f, 0.66f);
            RenderSettings.ambientEquatorColor = new Color(0.44f, 0.45f, 0.42f);
            RenderSettings.ambientGroundColor = new Color(0.20f, 0.19f, 0.15f);

            Directory.CreateDirectory(Root + "/Scenes");
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene, Root + "/Scenes/WindTurbinePark.unity");
            Debug.Log("[ВЭУ] сцена парка создана");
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
            public float[] base;
            public float height;
            public float width;
            public float[] face;
            public bool cage;
            public string name;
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
            public List<MaterialInfo> materials = new List<MaterialInfo>();
        }

        public static WtgManifest Load()
        {
            string path = WtgAssetPostprocessor.Root + "/wtg_manifest.json";
            if (!File.Exists(path)) return null;
            var m = JsonUtility.FromJson<WtgManifest>(File.ReadAllText(path));
            return m;
        }
    }
}
