using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Гарантия сильной пикселизации: этот компонент сам доводит настройки
    /// <see cref="RetroPost"/> на камере игрока до «крупных квадратов».
    ///
    /// Зачем отдельный скрипт, а не значения по умолчанию в RetroPost:
    /// настройки компонента хранятся в СЦЕНЕ. Если сцена собрана на v13 или
    /// на первом варианте v14, в ней лежат старые значения (4/1 или 5/0.6), и
    /// новые значения по
    /// умолчанию из кода не применяются — Unity берёт сохранённые. В итоге
    /// «пикселизации не видно», хотя код правильный. Здесь всё выставляется
    /// в рантайме и в редакторе при сборке сцены, и результат не зависит от
    /// того, какой архив ставили раньше.
    ///
    /// Ничего не ломает: если RetroPost на камере нет — он создаётся; если
    /// пользователь покрутит ползунки вручную, значения применятся один раз
    /// при старте, а не каждый кадр.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    [DisallowMultipleComponent]
    public class RetroPixelBoost : MonoBehaviour
    {
        [Tooltip("Размер пикселя в текселях кадра (больше — крупнее квадраты)")]
        public float pixelSize = 3f;
        [Tooltip("Доля разрешения экрана, в котором рисуется кадр")]
        public float renderScale = 0.6f;
        [Tooltip("Уровней на цветовой канал: 28 — палитра с дизерингом без грубых ступеней")]
        public float colorSteps = 28f;
        [Tooltip("Сдвиг красного/синего по целым пикселям — лёгкая цветная кайма")]
        public float pixelChroma = 0.4f;

        RetroPost _post;

        void Awake() { Apply(); }

#if UNITY_EDITOR
        void OnValidate()
        {
            // В редакторе тоже полезно: собрали сцену — сразу видно нужные числа.
            if (!Application.isPlaying) return;
            Apply();
        }
#endif

        /// <summary>Проставить настройки фильтру (создать его, если нужно).</summary>
        public void Apply()
        {
            if (_post == null)
            {
                var cam = GetComponent<Camera>();
                if (cam == null) return;
                _post = RetroPost.Ensure(cam);
            }
            if (_post == null) return;

            _post.pixelSize = Mathf.Max(1f, pixelSize);
            _post.renderScale = Mathf.Clamp(renderScale, 0.1f, 1f);
            _post.colorSteps = Mathf.Clamp(colorSteps, 2f, 64f);
            _post.pixelChroma = Mathf.Clamp01(pixelChroma);
            // Фильтр всегда включён (bypass — только аварийный обход).
            _post.bypass = false;
        }

        /// <summary>
        /// Повесить усилитель на все камеры сцены. Зовётся из FirstPersonRig и
        /// меню редактора: так пикселизация появляется и на камере машины,
        /// которая достаётся игроку при посадке.
        /// </summary>
        public static void AttachToAllCameras()
        {
            foreach (var cam in ParkFind.All<Camera>())
            {
                if (cam == null || !cam.isActiveAndEnabled) continue;
                if (cam.name == RetroPost.DummyName) continue;   // служебная камера фильтра
                if (cam.GetComponent<RetroPixelBoost>() != null) continue;
                cam.gameObject.AddComponent<RetroPixelBoost>();
            }
        }
    }
}
