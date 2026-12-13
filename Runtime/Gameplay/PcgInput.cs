using UnityEngine;
#if PCG_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Keyboard and gamepad reading for the sample gameplay scripts that works with either input
/// backend: the Input System package when the project uses it, otherwise the old Input Manager.
/// </summary>
public static class PcgInput
{
    /// <summary>Movement from WASD, the arrow keys or the left stick, at most 1 long.</summary>
    public static Vector2 Move()
    {
        Vector2 move = Vector2.zero;

#if PCG_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
        var keyboard = Keyboard.current;
        if (keyboard != null)
        {
            if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) move.y += 1f;
            if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) move.y -= 1f;
            if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) move.x -= 1f;
            if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) move.x += 1f;
        }

        var gamepad = Gamepad.current;
        if (gamepad != null && move == Vector2.zero)
            move = gamepad.leftStick.ReadValue();
#elif ENABLE_LEGACY_INPUT_MANAGER
        move.x = Input.GetAxisRaw("Horizontal");
        move.y = Input.GetAxisRaw("Vertical");
#endif

        return Vector2.ClampMagnitude(move, 1f);
    }

    /// <summary>True in the frame the key was pressed. <see cref="KeyCode.None"/> is never pressed.</summary>
    public static bool KeyDown(KeyCode keyCode)
    {
        if (keyCode == KeyCode.None) return false;

#if PCG_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
        var keyboard = Keyboard.current;
        if (keyboard == null) return false;
        Key key = ToKey(keyCode);
        return key != Key.None && keyboard[key].wasPressedThisFrame;
#elif ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(keyCode);
#else
        return false;
#endif
    }

#if PCG_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
    /// <summary>The Input System key for the keys the sample scripts offer: letters, digits, F-keys and a few others.</summary>
    private static Key ToKey(KeyCode keyCode)
    {
        if (keyCode >= KeyCode.A && keyCode <= KeyCode.Z) return Key.A + (keyCode - KeyCode.A);
        if (keyCode == KeyCode.Alpha0) return Key.Digit0;
        if (keyCode >= KeyCode.Alpha1 && keyCode <= KeyCode.Alpha9) return Key.Digit1 + (keyCode - KeyCode.Alpha1);
        if (keyCode >= KeyCode.F1 && keyCode <= KeyCode.F12) return Key.F1 + (keyCode - KeyCode.F1);

        switch (keyCode)
        {
            case KeyCode.Space: return Key.Space;
            case KeyCode.Return: return Key.Enter;
            case KeyCode.KeypadEnter: return Key.NumpadEnter;
            case KeyCode.Escape: return Key.Escape;
            case KeyCode.Tab: return Key.Tab;
            case KeyCode.Backspace: return Key.Backspace;
            default:
                Debug.LogWarning($"[PCG {PcgLog.Level}] Key {keyCode} is not supported with the Input System - use a letter, digit, F-key, Space, Enter, Escape, Tab or Backspace.");
                return Key.None;
        }
    }
#endif
}
