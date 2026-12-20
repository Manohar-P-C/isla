using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace ISLA.Windows;

public enum RemotePointerButton
{
    Left,
    Right,
    Middle,
}

/// <summary>
/// Authorized local pointer and keyboard injection surface gated cleanly by device scopes and allowlists.
/// Never attempts UAC/UIPI circumvention or dangerous system keystrokes.
/// </summary>
public interface IRemoteInputService
{
    bool MovePointerRelative(int dx, int dy);

    bool ClickPointer(RemotePointerButton button);

    bool ScrollWheel(int deltaY);

    bool SendAllowlistedKey(string keyName);

    bool SendUnicodeText(string text);
}

/// <summary>
/// User-mode Win32 <c>SendInput</c> implementation honoring strict bounds, allowlisted keys, and standard UIPI isolation.
/// </summary>
public sealed unsafe class Win32RemoteInputService : IRemoteInputService
{
    public const int MaxPointerDelta = 250;
    public const int MaxScrollDelta = 600;
    public const int MaxUnicodeTextLength = 64;

    private static readonly Dictionary<string, VIRTUAL_KEY> AllowlistedKeys =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["enter"] = VIRTUAL_KEY.VK_RETURN,
            ["backspace"] = VIRTUAL_KEY.VK_BACK,
            ["tab"] = VIRTUAL_KEY.VK_TAB,
            ["space"] = VIRTUAL_KEY.VK_SPACE,
            ["escape"] = VIRTUAL_KEY.VK_ESCAPE,
            ["left"] = VIRTUAL_KEY.VK_LEFT,
            ["right"] = VIRTUAL_KEY.VK_RIGHT,
            ["up"] = VIRTUAL_KEY.VK_UP,
            ["down"] = VIRTUAL_KEY.VK_DOWN,
            ["home"] = VIRTUAL_KEY.VK_HOME,
            ["end"] = VIRTUAL_KEY.VK_END,
            ["pageup"] = VIRTUAL_KEY.VK_PRIOR,
            ["pagedown"] = VIRTUAL_KEY.VK_NEXT,
            ["media_play_pause"] = VIRTUAL_KEY.VK_MEDIA_PLAY_PAUSE,
            ["media_next"] = VIRTUAL_KEY.VK_MEDIA_NEXT_TRACK,
            ["media_prev"] = VIRTUAL_KEY.VK_MEDIA_PREV_TRACK,
            ["volume_up"] = VIRTUAL_KEY.VK_VOLUME_UP,
            ["volume_down"] = VIRTUAL_KEY.VK_VOLUME_DOWN,
            ["volume_mute"] = VIRTUAL_KEY.VK_VOLUME_MUTE,
        };

    public static bool IsKeyAllowlisted(string? keyName) =>
        !string.IsNullOrWhiteSpace(keyName) && AllowlistedKeys.ContainsKey(keyName.Trim());

    public static (int ClampedDx, int ClampedDy) ClampPointerDelta(int dx, int dy) =>
        (Math.Clamp(dx, -MaxPointerDelta, MaxPointerDelta), Math.Clamp(dy, -MaxPointerDelta, MaxPointerDelta));

    public bool MovePointerRelative(int dx, int dy)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        (int clampedX, int clampedY) = ClampPointerDelta(dx, dy);
        if (clampedX == 0 && clampedY == 0)
        {
            return false;
        }

        INPUT input = new()
        {
            type = INPUT_TYPE.INPUT_MOUSE,
        };
        input.mi = new MOUSEINPUT
        {
            dx = clampedX,
            dy = clampedY,
            dwFlags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE,
        };

        return PInvoke.SendInput([input], Marshal.SizeOf<INPUT>()) == 1;
    }

    public bool ClickPointer(RemotePointerButton button)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        (MOUSE_EVENT_FLAGS downFlag, MOUSE_EVENT_FLAGS upFlag) = button switch
        {
            RemotePointerButton.Left => (MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN, MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP),
            RemotePointerButton.Right => (MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN, MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP),
            RemotePointerButton.Middle => (MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEDOWN, MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEUP),
            _ => (MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN, MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP),
        };

        INPUT down = new() { type = INPUT_TYPE.INPUT_MOUSE };
        down.mi = new MOUSEINPUT { dwFlags = downFlag };

        INPUT up = new() { type = INPUT_TYPE.INPUT_MOUSE };
        up.mi = new MOUSEINPUT { dwFlags = upFlag };

        return PInvoke.SendInput([down, up], Marshal.SizeOf<INPUT>()) == 2;
    }

    public bool ScrollWheel(int deltaY)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        int clamped = Math.Clamp(deltaY, -MaxScrollDelta, MaxScrollDelta);
        if (clamped == 0)
        {
            return false;
        }

        INPUT input = new() { type = INPUT_TYPE.INPUT_MOUSE };
        input.mi = new MOUSEINPUT
        {
            mouseData = unchecked((uint)clamped),
            dwFlags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL,
        };

        return PInvoke.SendInput([input], Marshal.SizeOf<INPUT>()) == 1;
    }

    public bool SendAllowlistedKey(string keyName)
    {
        if (!OperatingSystem.IsWindows() ||
            string.IsNullOrWhiteSpace(keyName) ||
            !AllowlistedKeys.TryGetValue(keyName.Trim(), out VIRTUAL_KEY vk))
        {
            return false;
        }

        INPUT down = new() { type = INPUT_TYPE.INPUT_KEYBOARD };
        down.ki = new KEYBDINPUT { wVk = vk };

        INPUT up = new() { type = INPUT_TYPE.INPUT_KEYBOARD };
        up.ki = new KEYBDINPUT
        {
            wVk = vk,
            dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP,
        };

        return PInvoke.SendInput([down, up], Marshal.SizeOf<INPUT>()) == 2;
    }

    public bool SendUnicodeText(string text)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(text))
        {
            return false;
        }

        List<char> safeChars = [];
        foreach (char ch in text)
        {
            if (safeChars.Count >= MaxUnicodeTextLength)
            {
                break;
            }

            if (char.IsControl(ch))
            {
                continue;
            }

            safeChars.Add(ch);
        }

        if (safeChars.Count == 0)
        {
            return false;
        }

        INPUT[] inputs = new INPUT[safeChars.Count * 2];
        for (int i = 0; i < safeChars.Count; i++)
        {
            ushort codeUnit = safeChars[i];
            inputs[i * 2] = new INPUT { type = INPUT_TYPE.INPUT_KEYBOARD };
            inputs[i * 2].ki = new KEYBDINPUT
            {
                wScan = codeUnit,
                dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE,
            };

            inputs[(i * 2) + 1] = new INPUT { type = INPUT_TYPE.INPUT_KEYBOARD };
            inputs[(i * 2) + 1].ki = new KEYBDINPUT
            {
                wScan = codeUnit,
                dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE | KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP,
            };
        }

        return PInvoke.SendInput(inputs, Marshal.SizeOf<INPUT>()) == (uint)inputs.Length;
    }
}
