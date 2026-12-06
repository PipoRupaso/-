using UnityEditor;
using UnityEngine;

namespace WindTurbinePark.EditorTools
{
    /// <summary>
    /// Самопроверка сборки редактора. Срабатывает при каждой загрузке Unity и
    /// пишет в Console одну строку. Это нужно, чтобы отличить две разные
    /// проблемы:
    ///   • строки нет      → скрипты из папки Editor вообще не компилируются;
    ///   • строка есть     → код жив, значит дело в меню/кэше.
    ///
    /// Ничего не меняет в проекте, можно спокойно держать в репозитории.
    /// </summary>
    [InitializeOnLoad]
    public static class WtgSelfTest
    {
        static WtgSelfTest()
        {
            // Раз в сессию — чтобы не засорять Console при каждой перекомпиляции
            if (SessionState.GetBool("WtgSelfTestLogged", false))
            {
                EditorApplication.delayCall += CheckFiles;
                return;
            }
            SessionState.SetBool("WtgSelfTestLogged", true);
            Debug.Log("[ВЭУ] скрипты загружены. Меню: «Tools → ВЭУ» " +
                      "или латиницей «WtgTools» — на случай, если кириллица " +
                      "в меню не отображается.");
            EditorApplication.delayCall += CheckFiles;
        }

        static void CheckFiles()
        {
            string root = WtgAssetPostprocessor.Root;
            bool field = System.IO.File.Exists(root + "/field.json");
            bool manifest = System.IO.File.Exists(root + "/wtg_manifest.json");
            bool models = System.IO.Directory.Exists(root + "/Models");
            bool tex = System.IO.Directory.Exists(root + "/Textures");
            Debug.Log($"[ВЭУ] файлы: field.json={field}, wtg_manifest.json={manifest}, " +
                      $"Models={models}, Textures={tex}");
            if (!field || !manifest)
                Debug.LogWarning("[ВЭУ] нет field.json или wtg_manifest.json — " +
                                 "архив распакован не туда или распакован не полностью");
        }

        // два отдельных метода вместо двух атрибутов на одном: так работает
        // в любой версии Unity, без зависимости от AllowMultiple
        [MenuItem("Tools/ВЭУ/Проверка меню (ping)", priority = -100)]
        public static void Ping() => PingCore();

        [MenuItem("WtgTools/Ping", priority = -100)]
        public static void Ping_EN() => PingCore();

        static void PingCore()
        {
            EditorUtility.DisplayDialog("ВЭУ",
                "Меню работает.\n\nДальше: пункт 6 «Собрать всё заново».",
                "Ок");
        }
    }
}
