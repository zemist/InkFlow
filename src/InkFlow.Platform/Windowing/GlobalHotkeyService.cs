using System.Runtime.InteropServices;

namespace InkFlow.Platform.Windowing;

[Flags]
public enum GlobalHotkeyModifiers : uint
{
    None = 0x0000,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,
    NoRepeat = 0x4000
}

public static class GlobalHotkeyConstants
{
    public const int WmHotkey = 0x0312;
    public const int TogglePointerPenId = 0x4946;
    public const uint VkP = 0x50;
}

public interface IGlobalHotkeyService
{
    bool Register(nint hwnd, int id, GlobalHotkeyModifiers modifiers, uint virtualKey);
    bool Unregister(nint hwnd, int id);
    bool TryMatchHotkey(int msg, nint wParam, int expectedId);
}

public sealed class Win32GlobalHotkeyService : IGlobalHotkeyService
{
    public bool Register(nint hwnd, int id, GlobalHotkeyModifiers modifiers, uint virtualKey)
    {
        if (hwnd == nint.Zero)
        {
            return false;
        }

        return RegisterHotKey(hwnd, id, (uint)modifiers, virtualKey);
    }

    public bool Unregister(nint hwnd, int id)
    {
        if (hwnd == nint.Zero)
        {
            return false;
        }

        return UnregisterHotKey(hwnd, id);
    }

    public bool TryMatchHotkey(int msg, nint wParam, int expectedId) =>
        msg == GlobalHotkeyConstants.WmHotkey && wParam == (nint)expectedId;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);
}
