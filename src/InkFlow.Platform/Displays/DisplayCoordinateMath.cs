namespace InkFlow.Platform.Displays;

public static class DisplayCoordinateMath
{
    private const double StandardDpi = 96.0;
    private const uint MinimumValidDpi = 24;
    private const uint DefaultDpi = 96;

    public static double ComputeScaleFactor(uint dpiX, uint dpiY)
    {
        uint effectiveDpi = dpiX >= MinimumValidDpi
            ? dpiX
            : (dpiY >= MinimumValidDpi ? dpiY : DefaultDpi);

        return effectiveDpi / StandardDpi;
    }

    public static (double LeftDip, double TopDip, double WidthDip, double HeightDip) PhysicalPixelsToDipBounds(
        RectPx boundsPx,
        double scaleFactor)
    {
        double safeScale = scaleFactor > 0.1 && double.IsFinite(scaleFactor) ? scaleFactor : 1.0;

        return (
            boundsPx.Left / safeScale,
            boundsPx.Top / safeScale,
            boundsPx.Width / safeScale,
            boundsPx.Height / safeScale);
    }

    public static RectPx DipBoundsToPhysicalPixels(
        double leftDip,
        double topDip,
        double widthDip,
        double heightDip,
        double scaleFactor)
    {
        double safeScale = scaleFactor > 0.1 && double.IsFinite(scaleFactor) ? scaleFactor : 1.0;

        int leftPx = double.IsFinite(leftDip) ? (int)Math.Round(leftDip * safeScale) : 0;
        int topPx = double.IsFinite(topDip) ? (int)Math.Round(topDip * safeScale) : 0;
        int widthPx = double.IsFinite(widthDip) ? Math.Max(0, (int)Math.Round(widthDip * safeScale)) : 0;
        int heightPx = double.IsFinite(heightDip) ? Math.Max(0, (int)Math.Round(heightDip * safeScale)) : 0;

        return new RectPx(leftPx, topPx, widthPx, heightPx);
    }

    public static DisplayInfo? FindDisplayAtPhysicalPoint(
        IReadOnlyList<DisplayInfo> displays,
        int physicalX,
        int physicalY)
    {
        ArgumentNullException.ThrowIfNull(displays);

        for (int i = 0; i < displays.Count; i++)
        {
            if (displays[i].BoundsPx.Contains(physicalX, physicalY))
            {
                return displays[i];
            }
        }

        return null;
    }
}
