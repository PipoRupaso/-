// Заглушки UnityEditor — только то, что использует Editor-часть буханки (Editor/UazBuilder.cs). Компилируются
// в наборах editor-*  (check.mjs подключает этот файл только для них). См. шапку UnityEngine.Core.cs.
#if UNITY_EDITOR
using System;
using UnityEngine;

namespace UnityEditor
{
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class MenuItem : Attribute
    {
        public string menuItem; public bool validate; public int priority;
        public MenuItem(string itemName) { menuItem = itemName; }
        public MenuItem(string itemName, bool isValidateFunction) { menuItem = itemName; validate = isValidateFunction; }
        public MenuItem(string itemName, bool isValidateFunction, int priority) { menuItem = itemName; validate = isValidateFunction; this.priority = priority; }
    }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class InitializeOnLoadMethodAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class InitializeOnLoadAttribute : Attribute { }

    public enum TextureImporterCompression { Uncompressed = 0, Compressed = 1, CompressedHQ = 2, CompressedLQ = 3 }
    public enum TextureImporterAlphaSource { None = 0, FromInput = 1, FromGrayScale = 2 }
    public enum TextureImporterType { Default = 0, NormalMap = 1, Sprite = 8 }
    public enum TextureImporterNPOTScale { None = 0, ToNearest = 1, ToLarger = 2, ToSmaller = 3 }

    public class AssetImporter : Object
    {
        public static AssetImporter GetAtPath(string path) => null;
        public string assetPath { get; }
        public void SaveAndReimport() { }
    }
    public class TextureImporter : AssetImporter
    {
        public TextureImporterType textureType;
        public FilterMode filterMode;
        public bool mipmapEnabled;
        public int anisoLevel;
        public int maxTextureSize;
        public TextureWrapMode wrapMode;
        public TextureImporterCompression textureCompression;
        public bool sRGBTexture;
        public TextureImporterAlphaSource alphaSource;
        public bool alphaIsTransparency;
        public TextureImporterNPOTScale npotScale;
    }
    public class ModelImporter : AssetImporter { public bool isReadable; }

    public class AssetPostprocessor
    {
        public string assetPath { get; }
        public AssetImporter assetImporter { get; }
    }

    public static class AssetDatabase
    {
        public static T LoadAssetAtPath<T>(string assetPath) where T : Object => null;
        public static string[] FindAssets(string filter, string[] searchInFolders) => new string[0];
        public static string GUIDToAssetPath(string guid) => "";
        public static void CreateAsset(Object asset, string path) { }
        public static void SaveAssets() { }
        public static void Refresh() { }
    }

    public static class PrefabUtility
    {
        public static Object InstantiatePrefab(Object assetComponentOrGameObject) => null;
        public static GameObject SaveAsPrefabAsset(GameObject instanceRoot, string assetPath) => null;
    }

    public static class EditorUtility
    {
        public static void SetDirty(Object target) { }
        public static bool DisplayDialog(string title, string message, string ok) => true;
        public static bool DisplayDialog(string title, string message, string ok, string cancel) => true;
    }
    public static class Undo
    {
        public static void RegisterCreatedObjectUndo(Object objectToUndo, string name) { }
        public static void DestroyObjectImmediate(Object objectToUndo) { }
    }
    public static class EditorPrefs
    {
        public static int GetInt(string key, int defaultValue) => defaultValue;
        public static void SetInt(string key, int value) { }
    }
    public static class Selection { public static GameObject activeGameObject; }
    public static class EditorApplication
    {
        public delegate void CallbackFunction();
        public static CallbackFunction delayCall;
        public static bool isCompiling;
        public static bool isUpdating;
        public static bool isPlayingOrWillChangePlaymode;
        public static double timeSinceStartup;
    }
}

namespace UnityEditor.SceneManagement
{
    public static class EditorSceneManager
    {
        public static bool MarkSceneDirty(UnityEngine.SceneManagement.Scene scene) => true;
    }
}
#endif
