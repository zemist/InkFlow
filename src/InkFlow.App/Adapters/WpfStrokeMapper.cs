using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using InkFlow.Core.Models;

namespace InkFlow.App.Adapters;

/// <summary>
/// Anti-corruption layer: the single class in InkFlow that translates between
/// WPF InkCanvas Stroke objects and platform-independent InkFlow.Core StrokeData.
/// </summary>
public static class WpfStrokeMapper
{
    private static readonly Guid StrokeIdPropertyGuid = new("D3B8B6C4-8B41-4A1E-9C4E-42B6E9F1A001");
    private static readonly Guid SourceShapePropertyGuid = new("D3B8B6C4-8B41-4A1E-9C4E-42B6E9F1A002");

    public static Color ToWpfColor(ColorRgba color)
        => Color.FromArgb(color.A, color.R, color.G, color.B);

    public static ColorRgba FromWpfColor(Color color)
        => new(color.R, color.G, color.B, color.A);

    public static DrawingAttributes ToDrawingAttributes(DrawingStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);

        var thickness = Math.Clamp(style.Thickness, 0.5, 120.0);
        return new DrawingAttributes
        {
            Color = ToWpfColor(style.Color),
            Width = thickness,
            Height = style.IsHighlighter ? thickness * 1.35 : thickness,
            IsHighlighter = style.IsHighlighter,
            StylusTip = style.IsHighlighter ? StylusTip.Rectangle : StylusTip.Ellipse,
            IgnorePressure = true,
            FitToCurve = false
        };
    }

    public static Stroke ToWpfStroke(StrokeData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var points = new StylusPointCollection(Math.Max(1, data.Points.Count));
        foreach (var pt in data.Points)
        {
            var pressure = Math.Clamp(pt.Pressure, 0.0f, 1.0f);
            points.Add(new StylusPoint(pt.X, pt.Y, pressure));
        }

        if (points.Count == 0)
        {
            points.Add(new StylusPoint(0, 0, 0.5f));
        }

        var stroke = new Stroke(points, ToDrawingAttributes(data.Style));
        stroke.AddPropertyData(StrokeIdPropertyGuid, data.Id.ToString("D"));
        if (data.SourceShape is { } shape)
        {
            stroke.AddPropertyData(SourceShapePropertyGuid, (int)shape);
        }

        return stroke;
    }

    public static StrokeData FromWpfStroke(Stroke stroke, Guid? overrideId = null)
    {
        ArgumentNullException.ThrowIfNull(stroke);

        var id = overrideId ?? TryGetStrokeId(stroke) ?? Guid.NewGuid();
        var points = new List<StrokePoint>(stroke.StylusPoints.Count);
        foreach (var sp in stroke.StylusPoints)
        {
            points.Add(new StrokePoint(sp.X, sp.Y, sp.PressureFactor));
        }

        var attrs = stroke.DrawingAttributes;
        var style = new DrawingStyle(
            FromWpfColor(attrs.Color),
            Math.Max(0.5, attrs.Width),
            attrs.IsHighlighter);

        return new StrokeData(id, points, style, TryGetSourceShape(stroke));
    }

    public static void SetStrokeId(Stroke stroke, Guid id)
    {
        ArgumentNullException.ThrowIfNull(stroke);
        stroke.AddPropertyData(StrokeIdPropertyGuid, id.ToString("D"));
    }

    public static Guid? TryGetStrokeId(Stroke stroke)
    {
        if (stroke.ContainsPropertyData(StrokeIdPropertyGuid) &&
            stroke.GetPropertyData(StrokeIdPropertyGuid) is string raw &&
            Guid.TryParse(raw, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    public static ShapeKind? TryGetSourceShape(Stroke stroke)
    {
        if (stroke.ContainsPropertyData(SourceShapePropertyGuid) &&
            stroke.GetPropertyData(SourceShapePropertyGuid) is int raw &&
            Enum.IsDefined(typeof(ShapeKind), raw))
        {
            return (ShapeKind)raw;
        }

        return null;
    }

    public static StrokeCollection ToStrokeCollection(IEnumerable<StrokeData> strokes)
    {
        var collection = new StrokeCollection();
        foreach (var stroke in strokes)
        {
            collection.Add(ToWpfStroke(stroke));
        }

        return collection;
    }

    public static IReadOnlyList<StrokeData> FromStrokeCollection(StrokeCollection strokes)
    {
        var list = new List<StrokeData>(strokes.Count);
        var seenIds = new HashSet<Guid>(strokes.Count);
        foreach (var stroke in strokes)
        {
            var existingId = TryGetStrokeId(stroke);
            Guid uniqueId;
            if (existingId is { } id && seenIds.Add(id))
            {
                uniqueId = id;
            }
            else
            {
                uniqueId = Guid.NewGuid();
                seenIds.Add(uniqueId);
                stroke.AddPropertyData(StrokeIdPropertyGuid, uniqueId.ToString("D"));
            }

            list.Add(FromWpfStroke(stroke, uniqueId));
        }

        return list;
    }
}
