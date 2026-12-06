using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Ретро-фильтр поверх кадра: виньетка, «мыло» по краям, зерно, полосы
    /// развёртки и лёгкий сдвиг каналов.
    ///
    /// Зачем свой компонент, а не Volume/Post Processing Stack: у новичка в
    /// проекте этих пакетов нет, и любая попытка их использовать заканчивалась
    /// «розовым экраном» и ошибками. Здесь всё на встроенном механизме
    /// OnRenderImage: он работает и в Built-in, и в URP (в URP — если включён
    /// пост-процессинг камеры; если нет — просто не будет эффекта).
    ///
    /// Управление: инспектор (ползунки силы эффекта) или клавиша F4 в игре —
    /// включить/выключить фильтр.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    [DisallowMultipleComponent]
    public class RetroPost : MonoBehaviour
    {
        /// <summary>
        /// Отключить пост-обработку одним щелчком: OnRenderImage станет
        /// прозрачным проходом. Удобно, если на слабой видеокарте в URP
        /// рамка оказывается пустой — тогда игра просто идёт без фильтра.
        /// </summary>
        [Tooltip("Выключить: камера рисует как есть, без виньетки и зерна")]
        public bool bypass = false;

        [Header("Сила эффекта")]
        [Range(0f, 1f)] public float vignette = 0.55f;
        [Range(0f, 1f)] public float edgeBlur = 0.55f;
        [Range(0f, 1f)] public float grain = 0.09f;
        [Range(0f, 0.01f)] public float aberration = 0.0022f;
        [Range(0f, 1f)] public float scanlines = 0.10f;
        [Range(0f, 1f)] public float desaturate = 0.14f;

        [Header("Поведение")]
        [Tooltip("Клавиша включения/выключения фильтра")]
        public KeyCode toggleKey = KeyCode.F4;
        [Tooltip("Фильтр включён на старте")]
        public bool startEnabled = true;

        Material _mat;
        bool _on;

        void Awake()
        {
            _on = startEnabled;
            var sh = Shader.Find("WindTurbinePark/RetroPost");
            if (sh == null || !sh.isSupported)
            {
                Debug.LogWarning("[ВЭУ] шейдер ретро-фильтра не найден — " +
                                 "эффект отключён, картинка обычная.");
                enabled = false;
                return;
            }
            _mat = new Material(sh) { name = "M_retro_post", hideFlags = HideFlags.DontSave };
        }

        void Update()
        {
            if (ParkInput.Down(toggleKey))
            {
                _on = !_on;
                Debug.Log($"[ВЭУ] ретро-фильтр: {(_on ? "включён" : "выключен")}");
            }
        }

        void OnDisable()
        {
            if (_mat != null) DestroyImmediate(_mat);
        }

        void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (_mat == null || !_on || bypass)
            {
                Graphics.Blit(src, dst);
                return;
            }
            _mat.SetFloat("_Vignette", vignette);
            _mat.SetFloat("_Blur", edgeBlur);
            _mat.SetFloat("_Grain", grain);
            _mat.SetFloat("_Aberration", aberration);
            _mat.SetFloat("_Scanline", scanlines);
            _mat.SetFloat("_Desat", desaturate);
            Graphics.Blit(src, dst, _mat);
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
