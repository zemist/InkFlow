using InkFlow.Platform.Displays;

namespace InkFlow.Platform.Windowing;

public static class OverlayWindowMath
{
    public const nint WsExTransparent = 0x00000020;
    public const nint WsExToolWindow = 0x00000080;
    public const nint WsExAppWindow = 0x00040000;
    public const nint WsExLayered = 0x00080000;

    public static nint ComputeClickThroughExStyle(nint currentExStyle, bool enabled)
    {
        if (enabled)
        {
            return currentExStyle | WsExTransparent | WsExLayered;
        }

        // Preserve WS_EX_LAYERED so transparent/layered WPF overlay windows do not become opaque/black.
        return currentExStyle & ~WsExTransparent;
    }

    public static nint ComputeAltTabExStyle(nint currentExStyle, bool hide)
    {
        if (hide)
        {
            return (currentExStyle | WsExToolWindow) & ~WsExAppWindow;
        }

        return currentExStyle & ~WsExToolWindow;
    }

    public static (double LeftDip, double TopDip) ClampFloatingBounds(
        double leftDip,
        double topDip,
        double widthDip,
        double heightDip,
        DisplayInfo display,
        double marginDip = 8.0)
    {
        ArgumentNullException.ThrowIfNull(display);

        double scale = display.SafeScaleFactor > 0.1 && double.IsFinite(display.SafeScaleFactor)
            ? display.SafeScaleFactor
            : 1.0;
        RectPx area = (display.WorkAreaPx.Width > 0 && display.WorkAreaPx.Height > 0)
            ? display.WorkAreaPx
            : display.BoundsPx;

        double areaLeft = area.Left / scale;
        double areaTop = area.Top / scale;
        double areaRight = area.Right / scale;
        double areaBottom = area.Bottom / scale;

        double safeWidth = double.IsFinite(widthDip) && widthDip > 0 ? widthDip : 0.0;
        double safeHeight = double.IsFinite(heightDip) && heightDip > 0 ? heightDip : 0.0;
        double safeMargin = double.IsFinite(marginDip) && marginDip >= 0 ? marginDip : 0.0;

        double areaW = areaRight - areaLeft;
        double areaH = areaBottom - areaTop;

        double effMarginX = safeWidth + 2 * safeMargin <= areaW
            ? safeMargin
            : Math.Max(0.0, (areaW - safeWidth) / 2.0);

        double effMarginY = safeHeight + 2 * safeMargin <= areaH
            ? safeMargin
            : Math.Max(0.0, (areaH - safeHeight) / 2.0);

        double minX = areaLeft + effMarginX;
        double maxX = Math.Max(minX, areaRight - effMarginX - safeWidth);
        double minY = areaTop + effMarginY;
        double maxY = Math.Max(minY, areaBottom - effMarginY - safeHeight);

        double safeLeft = double.IsFinite(leftDip) ? leftDip : minX;
        double safeTop = double.IsFinite(topDip) ? topDip : minY;

        return (Math.Clamp(safeLeft, minX, maxX), Math.Clamp(safeTop, minY, maxY));
    }
}
