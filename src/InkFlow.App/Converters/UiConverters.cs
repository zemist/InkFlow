using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using InkFlow.App.Adapters;
using InkFlow.Core.Models;
using InkFlow.Core.Stamps;

namespace InkFlow.App.Converters;

public sealed class ColorRgbaToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is ColorRgba rgba)
        {
            return new SolidColorBrush(WpfStrokeMapper.ToWpfColor(rgba));
        }

        return Brushes.Red;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class BoolToVisConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (Invert)
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>
/// Renders a crisp miniature vector preview of a CustomStamp's strokes for icon-grid cards.
/// </summary>
public sealed class StampToDrawingImageConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not CustomStamp stamp || stamp.NormalizedStrokes.Count == 0)
        {
            return null;
        }

        const double boxW = 46.0;
        const double boxH = 34.0;
        double scale = Math.Min(boxW / Math.Max(1.0, stamp.Width), boxH / Math.Max(1.0, stamp.Height));

        var group = new DrawingGroup();
        var lightInkBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        lightInkBrush.Freeze();

        foreach (var stroke in stamp.NormalizedStrokes)
        {
            if (stroke.Points.Count == 0)
            {
                continue;
            }

            var c = stroke.Style.Color;
            double luminance = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
            Brush strokeBrush = luminance < 75
                ? lightInkBrush
                : new SolidColorBrush(Color.FromArgb(235, c.R, c.G, c.B));

            var pen = new Pen(strokeBrush, Math.Clamp(stroke.Style.Thickness * scale * 1.1, 1.3, 3.0))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            pen.Freeze();

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                var first = stroke.Points[0];
                ctx.BeginFigure(
                    new Point(first.X * scale + boxW * 0.5, first.Y * scale + boxH * 0.5),
                    isFilled: false,
                    isClosed: false);

                for (int i = 1; i < stroke.Points.Count; i++)
                {
                    var p = stroke.Points[i];
                    ctx.LineTo(
                        new Point(p.X * scale + boxW * 0.5, p.Y * scale + boxH * 0.5),
                        isStroked: true,
                        isSmoothJoin: true);
                }
            }

            geo.Freeze();
            group.Children.Add(new GeometryDrawing(null, pen, geo));
        }

        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, boxW, boxH))));
        group.Freeze();

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}
