using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Шлюз ввода: единая точка, чтобы контроллер игрока не падал на настройках
    /// проекта.
    ///
    /// Почему так: в Unity 6 новый проект по умолчанию создаётся в режиме
    /// «Input System Package (New)». В этом режиме любой вызов
    /// <c>Input.GetAxis</c> / <c>Input.GetKey</c> бросает
    /// InvalidOperationException — и персонаж просто не двигается, а в консоли
    /// летит исключение каждую секунду.
    ///
    /// Решение: меню «Tools → ВЭУ → 0. Подготовить проект» переключает проект
    /// в режим «Both» (работают и старый, и новый ввод). А этот класс ещё и
    /// сам предупреждает один раз, если режим всё-таки остался «только новый»,
    /// чтобы причина была понятна с первого взгляда.
    /// </summary>
    public static class ParkInput
    {
        /// <summary>Старый Input Manager доступен компилятору?</summary>
        public static bool LegacyEnabled
        {
            get
            {
#if ENABLE_LEGACY_INPUT_MANAGER
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>Новый Input System включён, а старый отключён.</summary>
        public static bool NewOnly
        {
            get
            {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
                return true;
#else
                return false;
#endif
            }
        }

        static bool _warned;

        /// <summary>Проверка на старте: один раз объясняем, что не так.</summary>
        public static void ValidateOnce()
        {
            if (!NewOnly || _warned) return;
            _warned = true;
            Debug.LogWarning(
                "[ВЭУ] Проект работает в режиме «Input System Package (New)», " +
                "поэтому старый ввод недоступен.\n" +
                "Откройте меню «Tools → ВЭУ → 0. Подготовить проект» — оно переключит " +
                "режим ввода на «Both» (Edit → Project Settings → Player → " +
                "Active Input Handling).");
        }

        // ------------------------------------------------------------------
        //  Клавиатура
        // ------------------------------------------------------------------
        public static bool Down(KeyCode key) => Read(() => Input.GetKeyDown(key));
        public static bool Held(KeyCode key) => Read(() => Input.GetKey(key));

        // ------------------------------------------------------------------
        //  Оси и мышь
        // ------------------------------------------------------------------
        public static float Axis(string name) => Read(() => Input.GetAxis(name));
        public static bool JumpDown() => Read(() => Input.GetButtonDown("Jump"));
        public static float MouseX => Read(() => Input.GetAxis("Mouse X"));
        public static float MouseY => Read(() => Input.GetAxis("Mouse Y"));
        public static bool MouseDown(int button) => Read(() => Input.GetMouseButtonDown(button));

        /// <summary>
        /// Безопасный вызов старого ввода: если режим «только новый», возвращаем
        /// значение по умолчанию вместо исключения и ругаемся один раз.
        /// </summary>
        static T Read<T>(System.Func<T> f)
        {
            if (NewOnly)
            {
                ValidateOnce();
                return default;
            }
            try
            {
                return f();
            }
            catch (System.Exception e)
            {
                // Никогда не валим игрока из-за одной клавиши: если старый ввод
                // почему-то недоступен, возвращаем «ничего не нажато».
                if (!_readFailed)
                {
                    _readFailed = true;
                    Debug.LogWarning("[ВЭУ] старый ввод недоступен (" + e.GetType().Name +
                        "): " + e.Message + "\nПереключите Edit → Project Settings → " +
                        "Player → Active Input Handling на «Both» и перезапустите Unity.");
                }
                return default;
            }
        }

        static bool _readFailed;

        /// <summary>Диагностика для HUD/меню: «ввод: старый / только новый».</summary>
        public static string ModeName => NewOnly ? "только новый (Input System)" : "старый (Input Manager)";
    }
}
