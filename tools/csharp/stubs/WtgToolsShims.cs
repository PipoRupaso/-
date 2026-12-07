// Ширмы для трёх классов из Editor/WtgTools.cs, которыми пользуется UazBuilder (сам WtgTools.cs — 1600 строк с
// десятками API Unity — в проверку не входит). Подписи должны совпадать с настоящими.
#if UNITY_EDITOR
using UnityEngine;

namespace WindTurbinePark.EditorTools
{
    public static class WtgAssetPostprocessor
    {
        public const string Root = "Assets/WindTurbinePark";
        public static void ConfigureTexture(UnityEditor.TextureImporter ti, string name) { }
    }

    public class WtgField
    {
        public static WtgField Load() { return null; }
    }

    public static class WtgTerrainBuilder
    {
        public static float HeightAt(WtgField f, float x, float z, float unit) { return 0f; }
        public static float UnitsPublic(WtgField f) { return 1f; }
    }
}
#endif
