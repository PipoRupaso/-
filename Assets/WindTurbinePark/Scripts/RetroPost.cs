using UnityEngine;
using UnityEngine.UI;

namespace WindTurbinePark
{
    /// <summary>
    /// Ретро-фильтр поверх кадра: виньетка, «мыло» по краям, зерно, полосы
    /// развёртки и лёгкий сдвиг каналов.
    ///
    /// ПОЧЕМУ ТАК. В URP (а твой проект — URP Empty) метод OnRenderImage НЕ
    /// ВЫЗЫВАЕТСЯ вообще: в Scriptable Render Pipeline его нет. Именно поэтому
    /// прошлая версия «просто не давала эффекта». Сейчас работают два пути, и
    /// компонент сам выбирает нужный:
    ///
    ///   • URP — создаётся Canvas (Screen Space Overlay) и RawImage на весь
    ///     экран; камера рендерит в RenderTexture, а RawImage показывает её
    ///     через наш шейдер. Это штатный способ, без пакетов постобработки и
    ///     без правки URP Asset.
    ///   • Built-in — классический OnRenderImage + Graphics.Blit.
    ///
    /// Управление: инспектор (ползунки силы эффекта) или клавиша F4 в игре.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    [DisallowMultipleComponent]
    public class RetroPost : MonoBehaviour
    {
        /// <summary>
        /// Аварийный обход. По умолчанию FALSE и трогать не нужно:
        /// фильтр должен быть включён всегда. Оставлено на случай, если на
        /// конкретной машине пост-обработка рисует пустой кадр.
        /// </summary>
        [Tooltip("Аварийно выключить фильтр (по умолчанию выключено = фильтр работает)")]
        public bool bypass = false;

        [Header("Сила эффекта")]
        [Range(0f, 1f)] public float vignette = 0.55f;
        [Range(0f, 1f)] public float edgeBlur = 0.55f;
        [Range(0f, 1f)] public float grain = 0.09f;
        [Range(0f, 0.01f)] public float aberration = 0.0022f;
        [Range(0f, 1f)] public float scanlines = 0.10f;
        [Range(0f, 1f)] public float desaturate = 0.14f;

        [Header("Поведение")]
        [Tooltip("Разрешить выключение фильтра клавишей F4. По умолчанию НЕТ: " +
                 "фильтр включён всегда")]
        public bool allowToggle = false;
        [Tooltip("Клавиша переключения (работает только если allowToggle включён)")]
        public KeyCode toggleKey = KeyCode.F4;
        [Tooltip("Фильтр включён на старте")]
        public bool startEnabled = true;

        const string ShaderName = "WindTurbinePark/RetroPost";

        Material _mat;
        bool _on;

        // путь для URP
        Camera _cam;
        RenderTexture _rt;
        Canvas _canvas;
        RawImage _image;
        bool _urp;
        int _lastW, _lastH;

        void Awake()
        {
            _cam = GetComponent<Camera>();
            _on = startEnabled;
            var sh = Shader.Find(ShaderName);
            if (sh == null || !sh.isSupported)
            {
                Debug.LogWarning("[ВЭУ] шейдер ретро-фильтра не найден — " +
                                 "эффект отключён, картинка обычная.");
                enabled = false;
                return;
            }
            _mat = new Material(sh) { name = "M_retro_post", hideFlags = HideFlags.DontSave };
            _mat.SetFloat("_Tiling", 1f);

            _urp = IsScriptablePipeline();
            if (_urp) BuildOverlay();
        }

        /// <summary>
        /// Работаем ли под Scriptable Render Pipeline (URP/HDRP).
        ///
        /// Определяем по АКТИВНОМУ пайплайну из настроек графики, а не перебором
        /// сборок: перебор через AppDomain.GetAssemblies() Unity помечает
        /// предупреждением UAC0005 (возвращает уже выгруженные сборки), да и
        /// медленнее. В Built-in currentRenderPipeline == null.
        /// </summary>
        static bool IsScriptablePipeline()
        {
            var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            return rp != null;
        }

        void BuildOverlay()
        {
            var go = new GameObject("RetroOverlay",
                                    typeof(Canvas), typeof(UnityEngine.UI.RawImage));
            go.transform.SetParent(transform, false);
            go.layer = 5;                       // UI

            _canvas = go.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 32000;       // выше любого нашего HUD
            _canvas.vertexColorAlwaysGammaSpace = false;

            _image = go.GetComponent<RawImage>();
            _image.material = _mat;
            _image.raycastTarget = false;

            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        void OnEnable()
        {
            // восстановление после перезагрузки сцены: фильтр снова включён
            if (!allowToggle) _on = true;
        }

        void Update()
        {
            if (allowToggle && ParkInput.Down(toggleKey))
            {
                _on = !_on;
                Debug.Log($"[ВЭУ] ретро-фильтр: {(_on ? "включён" : "выключен")}");
            }
            if (_urp) UpdateTarget();
            PushParams();
        }

        void PushParams()
        {
            if (_mat == null) return;
            _mat.SetFloat("_Vignette", vignette);
            _mat.SetFloat("_Blur", edgeBlur);
            _mat.SetFloat("_Grain", grain);
            _mat.SetFloat("_Aberration", aberration);
            _mat.SetFloat("_Scanline", scanlines);
            _mat.SetFloat("_Desat", desaturate);
        }

        /// <summary>URP: камера рисует в RenderTexture, RawImage показывает её.</summary>
        void UpdateTarget()
        {
            if (_cam == null || _image == null) return;

            bool active = _on && !bypass;
            _image.enabled = active;
            _cam.targetTexture = active ? EnsureRT() : null;

            if (active && _rt != null) _image.texture = _rt;
        }

        RenderTexture EnsureRT()
        {
            int w = Mathf.Max(1, Screen.width), h = Mathf.Max(1, Screen.height);
            if (_rt != null && _lastW == w && _lastH == h) return _rt;

            ReleaseRT();
            var fmt = _cam.allowHDR ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default;
            _rt = new RenderTexture(w, h, 24, fmt) { name = "RetroFrame" };
            _rt.Create();
            _lastW = w; _lastH = h;
            return _rt;
        }

        void ReleaseRT()
        {
            if (_rt == null) return;
            _rt.Release();
            if (Application.isPlaying) Destroy(_rt); else DestroyImmediate(_rt);
            _rt = null;
        }

        // --- путь Built-in -------------------------------------------------
        void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (_urp || _mat == null || !_on || bypass)
            {
                Graphics.Blit(src, dst);
                return;
            }
            PushParams();
            Graphics.Blit(src, dst, _mat);
        }

        void OnDisable()
        {
            if (_cam != null) _cam.targetTexture = null;
            if (_canvas != null) _canvas.enabled = false;
        }

        void OnDestroy()
        {
            if (_cam != null) _cam.targetTexture = null;
            ReleaseRT();
            if (_mat != null)
            {
                if (Application.isPlaying) Destroy(_mat); else DestroyImmediate(_mat);
            }
            if (_canvas != null)
            {
                if (Application.isPlaying) Destroy(_canvas.gameObject);
                else DestroyImmediate(_canvas.gameObject);
            }
        }

        /// <summary>
        /// Повесить фильтр на все активные камеры сцены.
        /// Нужно потому, что камера игрока может быть создана раньше нас, и
        /// тогда Ensure(cam) из FirstPersonRig до неё не доходит.
        /// </summary>
        public static void AttachToAllCameras()
        {
            foreach (var cam in ParkFind.All<Camera>())
            {
                if (cam == null || !cam.isActiveAndEnabled) continue;
                Ensure(cam);
            }
        }

        /// <summary>Повесить фильтр на камеру, если его там ещё нет.</summary>
        public static RetroPost Ensure(Camera cam)
        {
            if (cam == null) return null;
            var rp = cam.GetComponent<RetroPost>();
            if (rp != null) return rp;
            return cam.gameObject.AddComponent<RetroPost>();
        }
    }
}
