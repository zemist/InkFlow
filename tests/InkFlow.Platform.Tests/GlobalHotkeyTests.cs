using InkFlow.Platform.Windowing;

namespace InkFlow.Platform.Tests;

public sealed class GlobalHotkeyTests
{
    [Fact]
    public void TryMatchHotkey_MatchesOnlyWmHotkeyWithExpectedId()
    {
        var service = new Win32GlobalHotkeyService();

        Assert.True(service.TryMatchHotkey(
            GlobalHotkeyConstants.WmHotkey,
            (nint)GlobalHotkeyConstants.TogglePointerPenId,
            GlobalHotkeyConstants.TogglePointerPenId));

        Assert.False(service.TryMatchHotkey(
            GlobalHotkeyConstants.WmHotkey,
            (nint)(GlobalHotkeyConstants.TogglePointerPenId + 1),
            GlobalHotkeyConstants.TogglePointerPenId));

        Assert.False(service.TryMatchHotkey(
            0x0100, // WM_KEYDOWN
            (nint)GlobalHotkeyConstants.TogglePointerPenId,
            GlobalHotkeyConstants.TogglePointerPenId));
    }

    [Fact]
    public void RegisterAndUnregister_ReturnFalseForZeroHandle()
    {
        var service = new Win32GlobalHotkeyService();
        Assert.False(service.Register(nint.Zero, GlobalHotkeyConstants.TogglePointerPenId, GlobalHotkeyModifiers.Control | GlobalHotkeyModifiers.Alt, GlobalHotkeyConstants.VkP));
        Assert.False(service.Unregister(nint.Zero, GlobalHotkeyConstants.TogglePointerPenId));
    }
}
