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
            Debug.Log("[ВЭУ] проверка: скрипты редактора загружены, меню должно быть " +
                      "в верхней строке (ВЭУ справа от Help) или в Tools → ВЭУ");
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

        [MenuItem("Tools/WTG — проверка меню", priority = -100)]
        public static void Ping()
        {
            EditorUtility.DisplayDialog("ВЭУ",
                "Меню работает.\n\nТеперь ищите пункты «ВЭУ/0…5» в верхней строке " +
                "или в меню Tools.", "Ок");
        }
    }
}
