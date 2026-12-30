using System.Runtime.InteropServices;
using System.Windows.Interop;
using InkFlow.App.Tests.TestHelpers;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Windowing;

namespace InkFlow.App.Tests;

public sealed class FloatingWindowPlacementTests
{
    [Fact]
    public void MoveUsesTheTargetScaleWithoutResizingOrShowingTheWindow()
    {
        StaThreadRunner.Run(() =>
        {
            var display = new DisplayInfo("right", "Projection",
                new RectPx(1920, 0, 1920, 1080), default, 1.5, false);
            using var source = new HwndSource(new HwndSourceParameters("InkFlow placement test", 180, 60)
            {
                PositionX = 2180,
                PositionY = 740,
                WindowStyle = unchecked((int)0x80000000) // WS_POPUP without WS_VISIBLE
            });
            var service = new Win32OverlayWindowService();
            service.MoveFloatingWindow(source.Handle, 1470, 500, display);

            Assert.True(GetWindowRect(source.Handle, out var actual));
            Assert.Equal(2205, actual.Left);
            Assert.Equal(750, actual.Top);
            Assert.Equal(180, actual.Right - actual.Left);
            Assert.Equal(60, actual.Bottom - actual.Top);
            Assert.False(IsWindowVisible(source.Handle));
        });
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);
}
