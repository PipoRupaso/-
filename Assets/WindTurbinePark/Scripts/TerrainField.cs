using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Рельеф поля в рантайме: высоты из field.json и билинейная выборка.
    ///
    /// Раньше этот класс жил в TrailGrass.cs. Когда трава переехала на
    /// GPU-инстансинг, файл удалили — и вместе с ним пропал TerrainField,
    /// из-за чего Unity писала CS0246 («TerrainField could not be found»).
    /// Теперь он отдельный: его используют и трава, и расстановка машин.
    /// </summary>
    [System.Serializable]
    public class TerrainField
    {
        [Tooltip("Размер карты, м (квадрат)")]
        public float size = 6400f;
        [Tooltip("Узлов по стороне: 321 для шага 20 м")]
        public int grid = 321;
        public float spacing = 20f;
        [Tooltip("Множитель высот: в field.json они в дециметрах")]
        public float heightScale = 0.1f;
        public int[] heights;

        /// <summary>Высота земли в точке (x, z), метры.</summary>
        public float HeightAt(float x, float z)
        {
            if (heights == null || heights.Length < grid * grid) return 0f;
            int n = grid;
            float half = size * 0.5f;
            float step = spacing > 0f ? spacing : size / (n - 1);
            float fx = (x + half) / step;
            float fz = (z + half) / step;
            int ix = Mathf.Clamp(Mathf.FloorToInt(fx), 0, n - 2);
            int iz = Mathf.Clamp(Mathf.FloorToInt(fz), 0, n - 2);
            float tx = Mathf.Clamp01(fx - ix);
            float tz = Mathf.Clamp01(fz - iz);
            float h00 = heights[iz * n + ix] * heightScale;
            float h10 = heights[iz * n + ix + 1] * heightScale;
            float h01 = heights[(iz + 1) * n + ix] * heightScale;
            float h11 = heights[(iz + 1) * n + ix + 1] * heightScale;
            return Mathf.Lerp(Mathf.Lerp(h00, h10, tx), Mathf.Lerp(h01, h11, tx), tz);
        }
    }
}
