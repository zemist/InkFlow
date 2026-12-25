using System.Windows;
using System.Windows.Media;
using InkFlow.Core.Models;

namespace InkFlow.App.Controls;

/// <summary>
/// Renders soft, astigmatism-friendly teaching paper patterns (Grid, Ruled, Coordinate)
/// directly in vector graphics so they stay razor-sharp at any zoom level and DPI.
/// </summary>
public sealed class PaperPatternElement : FrameworkElement
{
    public static readonly DependencyProperty PatternProperty =
        DependencyProperty.Register(
            nameof(Pattern),
            typeof(BoardPaperPattern),
            typeof(PaperPatternElement),
            new FrameworkPropertyMetadata(BoardPaperPattern.None, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsDarkSurfaceProperty =
        DependencyProperty.Register(
            nameof(IsDarkSurface),
            typeof(bool),
            typeof(PaperPatternElement),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public BoardPaperPattern Pattern
    {
        get => (BoardPaperPattern)GetValue(PatternProperty);
        set => SetValue(PatternProperty, value);
    }

    public bool IsDarkSurface
    {
        get => (bool)GetValue(IsDarkSurfaceProperty);
        set => SetValue(IsDarkSurfaceProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (Pattern == BoardPaperPattern.None || ActualWidth <= 1 || ActualHeight <= 1)
        {
            return;
        }

        Color lineColor = IsDarkSurface
            ? Color.FromArgb(46, 255, 255, 255)
            : Color.FromArgb(42, 71, 85, 105);

        Color axisColor = IsDarkSurface
            ? Color.FromArgb(140, 226, 232, 240)
            : Color.FromArgb(140, 51, 65, 85);

        var minorPen = new Pen(new SolidColorBrush(lineColor), 1.0);
        minorPen.Freeze();

        const double step = 40.0;
        double w = ActualWidth;
        double h = ActualHeight;

        if (Pattern == BoardPaperPattern.Ruled)
        {
            for (double y = step; y < h; y += step)
            {
                dc.DrawLine(minorPen, new Point(0, y), new Point(w, y));
            }

            return;
        }

        if (Pattern is BoardPaperPattern.Grid or BoardPaperPattern.Coordinate)
        {
            for (double x = step; x < w; x += step)
            {
                dc.DrawLine(minorPen, new Point(x, 0), new Point(x, h));
            }

            for (double y = step; y < h; y += step)
            {
                dc.DrawLine(minorPen, new Point(0, y), new Point(w, y));
            }
        }

        if (Pattern == BoardPaperPattern.Coordinate)
        {
            var axisPen = new Pen(new SolidColorBrush(axisColor), 2.0);
            axisPen.Freeze();

            double cx = Math.Round((w * 0.5) / step) * step;
            double cy = Math.Round((h * 0.5) / step) * step;

            dc.DrawLine(axisPen, new Point(0, cy), new Point(w, cy));
            dc.DrawLine(axisPen, new Point(cx, 0), new Point(cx, h));

            // Crisp arrowheads on +X and +Y
            dc.DrawLine(axisPen, new Point(w - 14, cy - 7), new Point(w - 2, cy));
            dc.DrawLine(axisPen, new Point(w - 14, cy + 7), new Point(w - 2, cy));
            dc.DrawLine(axisPen, new Point(cx - 7, 14), new Point(cx, 2));
            dc.DrawLine(axisPen, new Point(cx + 7, 14), new Point(cx, 2));
        }
    }
}
