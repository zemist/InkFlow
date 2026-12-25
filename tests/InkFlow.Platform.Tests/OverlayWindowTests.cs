using InkFlow.Platform.Displays;
using InkFlow.Platform.Windowing;

namespace InkFlow.Platform.Tests;

public class OverlayWindowTests
{
    private static readonly DisplayInfo Primary1080p = new(
        @"\\.\DISPLAY1",
        "Primary 1080p",
        BoundsPx: new RectPx(0, 0, 1920, 1080),
        WorkAreaPx: new RectPx(0, 0, 1920, 1040),
        ScaleFactor: 1.0,
        IsPrimary: true);

    private static readonly DisplayInfo SecondaryPositive150Dpi = new(
        @"\\.\DISPLAY2",
        "Secondary 4K 150%",
        BoundsPx: new RectPx(1920, 0, 3840, 2160),   // DIP: Left=1280, Width=2560
        WorkAreaPx: new RectPx(1920, 0, 3840, 2100), // DIP: Left=1280, Width=2560, Height=1400
        ScaleFactor: 1.5,
        IsPrimary: false);

    private static readonly DisplayInfo SecondaryNegative100Dpi = new(
        @"\\.\DISPLAY3",
        "Secondary Left",
        BoundsPx: new RectPx(-1920, 0, 1920, 1080),
        WorkAreaPx: new RectPx(-1920, 0, 1920, 1040),
        ScaleFactor: 1.0,
        IsPrimary: false);

    private static readonly DisplayInfo SecondaryNegative125Dpi = new(
        @"\\.\DISPLAY4",
        "Secondary Top-Left 125%",
        BoundsPx: new RectPx(-2400, -300, 2400, 1350),   // DIP: Left=-1920, Top=-240, W=1920, H=1080
        WorkAreaPx: new RectPx(-2400, -300, 2400, 1300), // DIP: Left=-1920, Top=-240, W=1920, H=1040
        ScaleFactor: 1.25,
        IsPrimary: false);

    [Fact]
    public void ClampFloatingBounds_NullDisplay_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            OverlayWindowMath.ClampFloatingBounds(0, 0, 200, 50, null!));
    }

    [Fact]
    public void ClampFloatingBounds_PrimaryDisplay_ClampsToWorkAreaWithMargin()
    {
        // Inside bounds -> unchanged
        Assert.Equal((300.0, 200.0),
            OverlayWindowMath.ClampFloatingBounds(300, 200, 400, 60, Primary1080p, marginDip: 8.0));

        // Too far top-left -> clamped to (8, 8)
        Assert.Equal((8.0, 8.0),
            OverlayWindowMath.ClampFloatingBounds(-50, -20, 400, 60, Primary1080p, marginDip: 8.0));

        // Too far bottom-right -> clamped to (1920 - 8 - 400, 1040 - 8 - 60) = (1512, 972)
        Assert.Equal((1512.0, 972.0),
            OverlayWindowMath.ClampFloatingBounds(3000, 2000, 400, 60, Primary1080p, marginDip: 8.0));
    }

    [Fact]
    public void ClampFloatingBounds_SecondaryPositiveOffset150Dpi_ClampsInVirtualDipSpace()
    {
        // WorkArea DIP: [1280 .. 3840] x [0 .. 1400], margin 10 -> [1290 .. 3830-300] x [10 .. 1390-80]
        var tooLeft = OverlayWindowMath.ClampFloatingBounds(900, -100, 300, 80, SecondaryPositive150Dpi, marginDip: 10.0);
        Assert.Equal(1290.0, tooLeft.LeftDip, precision: 4);
        Assert.Equal(10.0, tooLeft.TopDip, precision: 4);

        var tooRight = OverlayWindowMath.ClampFloatingBounds(5000, 2000, 300, 80, SecondaryPositive150Dpi, marginDip: 10.0);
        Assert.Equal(3530.0, tooRight.LeftDip, precision: 4);
        Assert.Equal(1310.0, tooRight.TopDip, precision: 4);
    }

    [Fact]
    public void ClampFloatingBounds_SecondaryNegativeCoordinates_PreservesNegativeVirtualSpace()
    {
        // 100% DPI negative monitor: [-1920 .. 0] x [0 .. 1040]
        var insideNeg = OverlayWindowMath.ClampFloatingBounds(-1000, 100, 300, 60, SecondaryNegative100Dpi, marginDip: 8.0);
        Assert.Equal((-1000.0, 100.0), insideNeg);

        var offLeft = OverlayWindowMath.ClampFloatingBounds(-3000, -50, 300, 60, SecondaryNegative100Dpi, marginDip: 8.0);
        Assert.Equal((-1912.0, 8.0), offLeft);

        var offRight = OverlayWindowMath.ClampFloatingBounds(200, 2000, 300, 60, SecondaryNegative100Dpi, marginDip: 8.0);
        Assert.Equal((-308.0, 972.0), offRight);

        // 125% DPI negative X and Y monitor: [-1920 .. 0] x [-240 .. 800]
        var topLeft125 = OverlayWindowMath.ClampFloatingBounds(-5000, -1000, 400, 100, SecondaryNegative125Dpi, marginDip: 10.0);
        Assert.Equal(-1910.0, topLeft125.LeftDip, precision: 4);
        Assert.Equal(-230.0, topLeft125.TopDip, precision: 4);

        var bottomRight125 = OverlayWindowMath.ClampFloatingBounds(500, 2000, 400, 100, SecondaryNegative125Dpi, marginDip: 10.0);
        Assert.Equal(-410.0, bottomRight125.LeftDip, precision: 4);
        Assert.Equal(690.0, bottomRight125.TopDip, precision: 4);
    }

    [Fact]
    public void ClampFloatingBounds_OversizedToolbarAndBoundsFallbackAndNonFiniteInputs_AreHandledSafely()
    {
        // Oversized toolbar: width > areaW, height > areaH -> clamps cleanly to area origin without inverting min/max
        var oversized = OverlayWindowMath.ClampFloatingBounds(500, 500, 3000, 2000, Primary1080p, marginDip: 8.0);
        Assert.Equal((0.0, 0.0), oversized);

        // WorkAreaPx empty -> falls back to BoundsPx (height 1080 instead of 1040)
        var noWorkArea = Primary1080p with { WorkAreaPx = new RectPx(0, 0, 0, 0) };
        var clampedBottom = OverlayWindowMath.ClampFloatingBounds(100, 2000, 200, 50, noWorkArea, marginDip: 8.0);
        Assert.Equal((100.0, 1080.0 - 8.0 - 50.0), clampedBottom);

        // NaN / Infinity inputs do not propagate NaN/Infinity
        var sanitized = OverlayWindowMath.ClampFloatingBounds(
            double.NaN, double.PositiveInfinity, double.NaN, double.NegativeInfinity,
            SecondaryNegative100Dpi, marginDip: double.NaN);
        Assert.True(double.IsFinite(sanitized.LeftDip));
        Assert.True(double.IsFinite(sanitized.TopDip));
        Assert.InRange(sanitized.LeftDip, -1920.0, 0.0);
        Assert.InRange(sanitized.TopDip, 0.0, 1040.0);
    }

    [Fact]
    public void ClampFloatingBounds_InfiniteScaleFactor_FallsBackToOneAndClampsSafely()
    {
        var infiniteScaleDisplay = Primary1080p with { ScaleFactor = double.PositiveInfinity };

        var inside = OverlayWindowMath.ClampFloatingBounds(200, 150, 300, 60, infiniteScaleDisplay, marginDip: 8.0);
        Assert.Equal((200.0, 150.0), inside);

        var offTopLeft = OverlayWindowMath.ClampFloatingBounds(-50, -50, 300, 60, infiniteScaleDisplay, marginDip: 8.0);
        Assert.Equal((8.0, 8.0), offTopLeft);

        var offBottomRight = OverlayWindowMath.ClampFloatingBounds(3000, 2000, 300, 60, infiniteScaleDisplay, marginDip: 8.0);
        Assert.Equal((1920.0 - 8.0 - 300.0, 1040.0 - 8.0 - 60.0), offBottomRight);
    }

    [Fact]
    public void ComputeClickThroughExStyle_PreservesWsExLayeredWhenDisabling()
    {
        const nint WsExTopMost = 0x00000008;
        const nint WsExTransparent = 0x00000020;
        const nint WsExToolWindow = 0x00000080;
        const nint WsExLayered = 0x00080000;

        nint initial = WsExTopMost | WsExToolWindow | WsExLayered;

        nint enabled = OverlayWindowMath.ComputeClickThroughExStyle(initial, enabled: true);
        Assert.NotEqual(0, enabled & WsExTransparent);
        Assert.NotEqual(0, enabled & WsExLayered);
        Assert.NotEqual(0, enabled & WsExTopMost);
        Assert.NotEqual(0, enabled & WsExToolWindow);

        nint disabled = OverlayWindowMath.ComputeClickThroughExStyle(enabled, enabled: false);
        Assert.Equal(0, disabled & WsExTransparent);
        Assert.NotEqual(0, disabled & WsExLayered); // Critical: WS_EX_LAYERED must remain set!
        Assert.NotEqual(0, disabled & WsExTopMost);
        Assert.NotEqual(0, disabled & WsExToolWindow);
    }

    [Fact]
    public void ComputeAltTabExStyle_TogglesToolWindowAndClearsAppWindow()
    {
        const nint WsExToolWindow = 0x00000080;
        const nint WsExAppWindow = 0x00040000;
        const nint WsExLayered = 0x00080000;

        nint initial = WsExAppWindow | WsExLayered;

        nint hidden = OverlayWindowMath.ComputeAltTabExStyle(initial, hide: true);
        Assert.NotEqual(0, hidden & WsExToolWindow);
        Assert.Equal(0, hidden & WsExAppWindow);
        Assert.NotEqual(0, hidden & WsExLayered);

        nint shown = OverlayWindowMath.ComputeAltTabExStyle(hidden, hide: false);
        Assert.Equal(0, shown & WsExToolWindow);
        Assert.NotEqual(0, shown & WsExLayered);
    }

    [Fact]
    public void Win32OverlayWindowService_ZeroHandleAndNullDisplay_ThrowArgumentExceptions()
    {
        var service = new Win32OverlayWindowService();

        Assert.Throws<ArgumentException>(() => service.AttachWindowToDisplay(nint.Zero, Primary1080p));
        Assert.Throws<ArgumentNullException>(() => service.AttachWindowToDisplay(new nint(1234), null!));
        Assert.Throws<ArgumentException>(() => service.SetClickThrough(nint.Zero, true));
        Assert.Throws<ArgumentException>(() => service.SetTopMost(nint.Zero, true));
        Assert.Throws<ArgumentException>(() => service.HideFromAltTab(nint.Zero, true));

        var clamped = service.ClampFloatingBounds(-5000, 2000, 300, 80, SecondaryNegative125Dpi, marginDip: 10.0);
        Assert.Equal(
            OverlayWindowMath.ClampFloatingBounds(-5000, 2000, 300, 80, SecondaryNegative125Dpi, marginDip: 10.0),
            clamped);
    }
}
