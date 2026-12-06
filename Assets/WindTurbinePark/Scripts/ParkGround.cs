using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Палитра парка: цвет земли должен совпадать с цветом травы.
    ///
    /// Зачем отдельный файл: тайл земли («field_grass») и кустики травы
    /// задумывались порознь, и в кадре поле выглядело выгоревшим рядом с сочной
    /// травой — два разных тона в одном месте. Теперь числа живут в одном
    /// месте, их же использует шейдер травы (_ColorLow / _ColorHigh).
    ///
    /// Сам тайл земли перерисован в tools/wtg/field.py (grass_field_tex) в эту
    /// палитру, а здесь лежат значения для материалов и для проверок.
    /// </summary>
    public static class ParkGround
    {
        /// <summary>Тёмный низ травинки — тот же, что _ColorLow в шейдере травы.</summary>
        public static readonly Color GrassLow = new Color(0.16f, 0.28f, 0.09f, 1f);

        /// <summary>Светлый кончик — тот же, что _ColorHigh в шейдере травы.</summary>
        public static readonly Color GrassHigh = new Color(0.55f, 0.78f, 0.28f, 1f);

        /// <summary>Средний тон травы (то, что видно в кадре на ковре).</summary>
        public static Color GrassMid => Color.Lerp(GrassLow, GrassHigh, 0.5f);

        /// <summary>Тон земли: чуть темнее травы, чтобы кустики читались на ней.</summary>
        public static Color GroundColor => Color.Lerp(GrassLow, GrassHigh, 0.42f) * 0.92f;

        /// <summary>Тон грунтовки (дороги): земля, выгоревшая на солнце.</summary>
        public static Color TrackColor => Color.Lerp(GroundColor, new Color(0.62f, 0.54f, 0.38f), 0.55f);
    }
}
