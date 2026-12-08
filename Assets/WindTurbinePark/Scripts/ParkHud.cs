using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Индикаторы на экране: «E — взобраться», «W/S — вверх/вниз» и подсказки
    /// управления. Раньше PlayerClimber писал текст в CurrentPrompt, но его
    /// никто не рисовал — игрок не видел, что можно нажать E.
    ///
    /// Рисуется через OnGUI (встроенный GUI Unity, без Canvas и без пакетов):
    /// так работает «из коробки» в любом пайплайне и не мешает сборке сцены.
    /// </summary>
    [DisallowMultipleComponent]
    public class ParkHud : MonoBehaviour
    {
        [Tooltip("Показывать подсказку управления в левом нижнем углу")]
        public bool showControls = true;
        [Tooltip("Размер шрифта подсказки")]
        public int fontSize = 18;
        [Tooltip("Показывать счётчик FPS")]
        public bool showFps = true;

        /// <summary>
        /// Подсказка от другой системы (например «F — сесть в машину»). Выставляется каждый кадр тем, кто её
        /// показывает, и сбрасывается в null; лестничная подсказка PlayerClimber важнее.
        /// </summary>
        public static string ExtraPrompt;

        PlayerClimber _player;
        GrassInstancer _grass;
        GUIStyle _prompt, _small;
        float _fpsAcc;
        int _fpsN;
        float _fps;

        void Update()
        {
            if (_player == null)
            {
                _player = ParkFind.First<PlayerClimber>();
            }
            _fpsAcc += Time.unscaledDeltaTime;
            _fpsN++;
            if (_fpsAcc >= 0.5f)
            {
                _fps = _fpsN / _fpsAcc;
                _fpsAcc = 0f;
                _fpsN = 0;
            }
        }

        void EnsureStyles()
        {
            if (_prompt != null) return;
            var tex = new Texture2D(1, 1);
            tex.SetPixel(0, 0, new Color(0.04f, 0.05f, 0.06f, 0.72f));
            tex.Apply();
            _prompt = new GUIStyle(GUI.skin.label)
            {
                fontSize = fontSize + 4,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
            };
            _prompt.normal.textColor = new Color(1f, 0.96f, 0.88f);
            _prompt.normal.background = tex;
            _prompt.padding = new RectOffset(14, 14, 8, 8);

            _small = new GUIStyle(GUI.skin.label) { fontSize = fontSize - 4 };
            _small.normal.textColor = new Color(1f, 1f, 1f, 0.65f);
        }

        // ОПТИМИЗАЦИЯ: OnGUI вызывается несколько раз за кадр (Layout/Repaint).
        // Раньше здесь каждый вызов шёл поиск травы по сцене (FindObjectOfType!)
        // и собирались новые строки. Теперь поиск — раз в 2 секунды, а строка
        // FPS пересобирается только когда счётчик реально обновился.
        const string HelpText = "WASD — идти · Shift — бежать · ПКМ/ЛКМ — мышь · " +
                                "E — лестница · F — машина · Esc — курсор";
        string _fpsText;
        float _fpsTextValue = float.NaN;
        float _grassRetry;

        string FpsText()
        {
            if (_grass == null && Time.unscaledTime >= _grassRetry)
            {
                _grass = ParkFind.First<GrassInstancer>();
                _grassRetry = Time.unscaledTime + 2f;
            }
            if (_fpsText != null && Mathf.Abs(_fpsTextValue - _fps) < 0.5f) return _fpsText;
            _fpsTextValue = _fps;
            string extra = _grass != null ? " · трава " + _grass.Stats : "";
            _fpsText = _fps.ToString("0") + " fps" + extra;
            return _fpsText;
        }

        void OnGUI()
        {
            if (!Application.isPlaying) return;
            EnsureStyles();

            // Если курсор захвачен, кнопка для возврата к окну Unity (Escape).
            // Иначе игра «съедает» мышь и кажется, что ничего не отвечает.
            if (Cursor.lockState == CursorLockMode.Locked &&
                GUI.Button(new Rect(Screen.width - 150f, Screen.height - 44f, 136f, 30f),
                           "Esc — курсор"))
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }

            // центральная подсказка «E — взобраться»
            string p = _player != null ? _player.CurrentPrompt : null;
            if (string.IsNullOrEmpty(p)) p = ExtraPrompt;
            if (!string.IsNullOrEmpty(p))
            {
                var size = _prompt.CalcSize(new GUIContent(p));
                float w = Mathf.Max(220f, size.x);
                var r = new Rect((Screen.width - w) * 0.5f,
                                 Screen.height * 0.62f, w, size.y + 6f);
                GUI.Label(r, p, _prompt);
            }

            // управление и FPS
            if (showControls)
                GUI.Label(new Rect(14f, Screen.height - 30f, 900f, 24f), HelpText, _small);
            if (showFps)
            {
                GUI.Label(new Rect(Screen.width - 230f, 10f, 220f, 24f), FpsText(), _small);
            }
        }

        /// <summary>Поставить HUD в сцену, если его ещё нет.</summary>
        public static ParkHud Ensure()
        {
            var existing = ParkFind.First<ParkHud>();
            if (existing != null) return existing;
            var go = new GameObject("HUD");
            return go.AddComponent<ParkHud>();
        }
    }
}
