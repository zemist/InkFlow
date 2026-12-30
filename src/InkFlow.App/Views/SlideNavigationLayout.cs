using InkFlow.Platform.Displays;

namespace InkFlow.App.Views;

/// <summary>Offsets are fractions of the available travel, independent of the monitor's DPI and origin.</summary>
public readonly record struct SlideNavigationPosition(double X, double Y);

public sealed class SlideNavigationLayout
{
    public const int WidthDip = 64;
    public const int HeightDip = 176;

    private readonly RectPx _travel;
    private readonly int _width;
    private readonly int _height;

    public SlideNavigationLayout(DisplayInfo display)
    {
        var area = display.WorkAreaPx is { Width: > 0, Height: > 0 } work ? work : display.BoundsPx;
        var size = DisplayCoordinateMath.DipBoundsToPhysicalPixels(0, 0, WidthDip, HeightDip, display.SafeScaleFactor);
        _width = size.Width;
        _height = size.Height;
        int availableX = Math.Max(0, area.Width - _width);
        int availableY = Math.Max(0, area.Height - _height);
        int margin = (int)Math.Round(12 * display.SafeScaleFactor);
        int marginX = Math.Min(margin, availableX / 2);
        int marginY = Math.Min(margin, availableY / 2);
        _travel = new RectPx(area.Left + marginX, area.Top + marginY,
            availableX - 2 * marginX, availableY - 2 * marginY);
    }

    public RectPx Bounds(SlideNavigationPosition? position)
    {
        int left = _travel.Right;
        int top = _travel.Top + _travel.Height / 2;
        if (position is { X: >= 0 and <= 1, Y: >= 0 and <= 1 } p)
        {
            left = _travel.Left + (int)Math.Round(p.X * _travel.Width);
            top = _travel.Top + (int)Math.Round(p.Y * _travel.Height);
        }

        return new RectPx(left, top, _width, _height);
    }

    public SlideNavigationPosition Position(double leftPx, double topPx)
        => new(
            Math.Clamp((leftPx - _travel.Left) / Math.Max(1, _travel.Width), 0, 1),
            Math.Clamp((topPx - _travel.Top) / Math.Max(1, _travel.Height), 0, 1));
}
