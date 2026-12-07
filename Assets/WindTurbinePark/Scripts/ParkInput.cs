using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace WindTurbinePark
{
    /// <summary>
    /// Шлюз ввода: единая точка, чтобы контроллер игрока не падал на настройках
    /// проекта и работал В ЛЮБОМ режиме ввода.
    ///
    /// Почему так: в Unity 6 новый проект по умолчанию создаётся в режиме
    /// «Input System Package (New)». В этом режиме любой вызов
    /// <c>Input.GetAxis</c> / <c>Input.GetKey</c> бросает
    /// InvalidOperationException — и персонаж просто не двигается, а в консоли
    /// летит исключение каждую секунду. Раньше мы просили переключить проект в
    /// «Both», но это требует перезапуска редактора, и настройка легко теряется.
    ///
    /// Теперь класс сам читает ввод тем API, который включён в проекте:
    ///   • старый Input Manager — Input.GetKey / GetAxis;
    ///   • новый Input System — Keyboard.current / Mouse.current.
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

        /// <summary>
        /// Раньше здесь было предупреждение «переключите проект на Both».
        /// Теперь оно не нужно: новый ввод читается напрямую.
        /// Оставлено для совместимости — вызывается из PlayerClimber.Awake.
        /// </summary>
        public static void ValidateOnce()
        {
            if (_warned) return;
            _warned = true;
            if (NewOnly)
                Debug.Log("[ВЭУ] ввод: режим Input System (New) — читаю его напрямую, " +
                          "переключать проект на «Both» не нужно.");
        }

        // ------------------------------------------------------------------
        //  Клавиатура
        // ------------------------------------------------------------------
        public static bool Down(KeyCode key)
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            if (!NewOnly) return Read(() => Input.GetKeyDown(key));
#endif
            return NewKeyDown(key);
        }

        public static bool Held(KeyCode key)
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            if (!NewOnly) return Read(() => Input.GetKey(key));
#endif
            return NewKeyHeld(key);
        }

        // ------------------------------------------------------------------
        //  Оси и мышь
        // ------------------------------------------------------------------
        public static float Axis(string name)
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            if (!NewOnly) return Read(() => Input.GetAxis(name));
#endif
            // Новый ввод: оси считаем из клавиш (конфиг Input Actions не нужен)
            if (name == "Horizontal")
                return One(NewKeyHeld(KeyCode.D)) - One(NewKeyHeld(KeyCode.A))
                     + One(NewKeyHeld(KeyCode.RightArrow)) - One(NewKeyHeld(KeyCode.LeftArrow));
            if (name == "Vertical")
                return One(NewKeyHeld(KeyCode.W)) - One(NewKeyHeld(KeyCode.S))
                     + One(NewKeyHeld(KeyCode.UpArrow)) - One(NewKeyHeld(KeyCode.DownArrow));
            return 0f;
        }

        public static bool JumpDown()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            if (!NewOnly) return Read(() => Input.GetButtonDown("Jump"));
#endif
            return NewKeyDown(KeyCode.Space);
        }

        public static float MouseX
        {
            get
            {
#if ENABLE_LEGACY_INPUT_MANAGER
                if (!NewOnly) return Read(() => Input.GetAxis("Mouse X"));
#endif
#if ENABLE_INPUT_SYSTEM
                if (Mouse.current != null)
                    return Mouse.current.delta.ReadValue().x * 0.08f;
#endif
                return 0f;
            }
        }

        public static float MouseY
        {
            get
            {
#if ENABLE_LEGACY_INPUT_MANAGER
                if (!NewOnly) return Read(() => Input.GetAxis("Mouse Y"));
#endif
#if ENABLE_INPUT_SYSTEM
                if (Mouse.current != null)
                    return Mouse.current.delta.ReadValue().y * 0.08f;
#endif
                return 0f;
            }
        }

        /// <summary>Колесо мыши за кадр: -1, 0 или +1 (в обоих режимах ввода).</summary>
        public static float Scroll
        {
            get
            {
#if ENABLE_LEGACY_INPUT_MANAGER
                if (!NewOnly) return Mathf.Clamp(Read(() => Input.mouseScrollDelta.y), -1f, 1f);
#endif
#if ENABLE_INPUT_SYSTEM
                if (Mouse.current != null)
                {
                    float y = Mouse.current.scroll.ReadValue().y;
                    return Mathf.Abs(y) < 0.01f ? 0f : Mathf.Sign(y);
                }
#endif
                return 0f;
            }
        }

        public static bool MouseDown(int button)
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            if (!NewOnly) return Read(() => Input.GetMouseButtonDown(button));
#endif
#if ENABLE_INPUT_SYSTEM
            if (Mouse.current == null) return false;
            return button == 0
                ? Mouse.current.leftButton.wasPressedThisFrame
                : Mouse.current.rightButton.wasPressedThisFrame;
#else
            return false;
#endif
        }

        /// <summary>
        /// Безопасный вызов старого ввода: если режим «только новый», возвращаем
        /// значение по умолчанию вместо исключения.
        /// </summary>
        static T Read<T>(System.Func<T> f)
        {
            try
            {
                return f();
            }
            catch (System.Exception e)
            {
                if (!_readFailed)
                {
                    _readFailed = true;
                    Debug.LogWarning("[ВЭУ] старый ввод недоступен (" + e.GetType().Name +
                        "): " + e.Message);
                }
                return default;
            }
        }

        static bool _readFailed;

        static float One(bool b) => b ? 1f : 0f;

        // ------------------------------------------------------------------
        //  Новый Input System: чтение клавиш без Input Actions
        // ------------------------------------------------------------------
        static bool NewKeyHeld(KeyCode key)
        {
#if ENABLE_INPUT_SYSTEM
            var k = Keyboard.current;
            if (k == null) return false;
            switch (key)
            {
                case KeyCode.W: return k.wKey.isPressed;
                case KeyCode.A: return k.aKey.isPressed;
                case KeyCode.S: return k.sKey.isPressed;
                case KeyCode.D: return k.dKey.isPressed;
                case KeyCode.E: return k.eKey.isPressed;
                case KeyCode.Q: return k.qKey.isPressed;
                case KeyCode.F: return k.fKey.isPressed;
                case KeyCode.C: return k.cKey.isPressed;
                case KeyCode.V: return k.vKey.isPressed;
                case KeyCode.R: return k.rKey.isPressed;
                case KeyCode.H: return k.hKey.isPressed;
                case KeyCode.L: return k.lKey.isPressed;
                case KeyCode.X: return k.xKey.isPressed;
                case KeyCode.Space: return k.spaceKey.isPressed;
                case KeyCode.LeftControl: return k.leftCtrlKey.isPressed;
                case KeyCode.RightControl: return k.rightCtrlKey.isPressed;
                case KeyCode.LeftShift: return k.leftShiftKey.isPressed;
                case KeyCode.RightShift: return k.rightShiftKey.isPressed;
                case KeyCode.Escape: return k.escapeKey.isPressed;
                case KeyCode.UpArrow: return k.upArrowKey.isPressed;
                case KeyCode.DownArrow: return k.downArrowKey.isPressed;
                case KeyCode.LeftArrow: return k.leftArrowKey.isPressed;
                case KeyCode.RightArrow: return k.rightArrowKey.isPressed;
                case KeyCode.F1: return k.f1Key.isPressed;
                case KeyCode.F2: return k.f2Key.isPressed;
                case KeyCode.F3: return k.f3Key.isPressed;
                case KeyCode.F4: return k.f4Key.isPressed;
                case KeyCode.Tab: return k.tabKey.isPressed;
                default: return false;
            }
#else
            return false;
#endif
        }

        static bool NewKeyDown(KeyCode key)
        {
#if ENABLE_INPUT_SYSTEM
            var k = Keyboard.current;
            if (k == null) return false;
            switch (key)
            {
                case KeyCode.Alpha1: return k.digit1Key.wasPressedThisFrame;
                case KeyCode.Alpha2: return k.digit2Key.wasPressedThisFrame;
                case KeyCode.Alpha3: return k.digit3Key.wasPressedThisFrame;
                case KeyCode.Alpha4: return k.digit4Key.wasPressedThisFrame;
                case KeyCode.Alpha5: return k.digit5Key.wasPressedThisFrame;
                case KeyCode.W: return k.wKey.wasPressedThisFrame;
                case KeyCode.A: return k.aKey.wasPressedThisFrame;
                case KeyCode.S: return k.sKey.wasPressedThisFrame;
                case KeyCode.D: return k.dKey.wasPressedThisFrame;
                case KeyCode.E: return k.eKey.wasPressedThisFrame;
                case KeyCode.Q: return k.qKey.wasPressedThisFrame;
                case KeyCode.F: return k.fKey.wasPressedThisFrame;
                case KeyCode.C: return k.cKey.wasPressedThisFrame;
                case KeyCode.V: return k.vKey.wasPressedThisFrame;
                case KeyCode.R: return k.rKey.wasPressedThisFrame;
                case KeyCode.H: return k.hKey.wasPressedThisFrame;
                case KeyCode.L: return k.lKey.wasPressedThisFrame;
                case KeyCode.X: return k.xKey.wasPressedThisFrame;
                case KeyCode.Space: return k.spaceKey.wasPressedThisFrame;
                case KeyCode.Escape: return k.escapeKey.wasPressedThisFrame;
                case KeyCode.UpArrow: return k.upArrowKey.wasPressedThisFrame;
                case KeyCode.DownArrow: return k.downArrowKey.wasPressedThisFrame;
                case KeyCode.LeftArrow: return k.leftArrowKey.wasPressedThisFrame;
                case KeyCode.RightArrow: return k.rightArrowKey.wasPressedThisFrame;
                case KeyCode.F1: return k.f1Key.wasPressedThisFrame;
                case KeyCode.F2: return k.f2Key.wasPressedThisFrame;
                case KeyCode.F3: return k.f3Key.wasPressedThisFrame;
                case KeyCode.F4: return k.f4Key.wasPressedThisFrame;
                case KeyCode.Tab: return k.tabKey.wasPressedThisFrame;
                default: return false;
            }
#else
            return false;
#endif
        }

        /// <summary>Диагностика для HUD/меню: «ввод: старый / только новый».</summary>
        public static string ModeName =>
            NewOnly ? "Input System (New)" : (LegacyEnabled ? "Input Manager (Both)" : "нет ввода");
    }
}
