// Заглушки пакета Unity.InputSystem — только то, что читает ParkInput. Компилируются при ENABLE_INPUT_SYSTEM.
#if ENABLE_INPUT_SYSTEM
namespace UnityEngine.InputSystem
{
    public class ButtonControl
    {
        public bool isPressed => false;
        public bool wasPressedThisFrame => false;
    }
    public class KeyControl : ButtonControl { }
    public class Vector2Control { public UnityEngine.Vector2 ReadValue() => UnityEngine.Vector2.zero; }

    public class Keyboard
    {
        public static Keyboard current => null;
        public KeyControl aKey, bKey, cKey, dKey, eKey, fKey, gKey, hKey, lKey, qKey, rKey, sKey, tKey, vKey, wKey, xKey, zKey;
        public KeyControl spaceKey, tabKey, enterKey, escapeKey, backspaceKey;
        public KeyControl leftShiftKey, rightShiftKey, leftCtrlKey, rightCtrlKey, leftAltKey, rightAltKey;
        public KeyControl upArrowKey, downArrowKey, leftArrowKey, rightArrowKey;
        public KeyControl f1Key, f2Key, f3Key, f4Key;
        public KeyControl digit1Key, digit2Key, digit3Key, digit4Key, digit5Key;
    }

    public class Mouse
    {
        public static Mouse current => null;
        public Vector2Control delta, scroll;
        public ButtonControl leftButton, rightButton;
    }
}
#endif
