using InkFlow.Core.Models;

namespace InkFlow.Core.Shapes;

internal static class ShapeGeneratorValidation
{
    public const double DegenerateThreshold = 1e-6;
    public const double DegenerateQuarterThreshold = DegenerateThreshold * 0.25;

    public static (double DxQuarter, double DyQuarter, double QuarterDistance) ValidateAndGetQuarterDelta(
        StrokePoint start,
        StrokePoint end,
        DrawingStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);

        if (!double.IsFinite(start.X) || !double.IsFinite(start.Y))
        {
            throw new ArgumentException("Start point coordinates must be finite.", nameof(start));
        }

        if (!double.IsFinite(end.X) || !double.IsFinite(end.Y))
        {
            throw new ArgumentException("End point coordinates must be finite.", nameof(end));
        }

        if (!double.IsFinite(style.Thickness) || style.Thickness <= 0)
        {
            throw new ArgumentException("Drawing style thickness must be finite and greater than zero.", nameof(style));
        }

        // Quarter-deltas never overflow double.MaxValue for any finite coordinates.
        var dxQuarter = end.X * 0.25 - start.X * 0.25;
        var dyQuarter = end.Y * 0.25 - start.Y * 0.25;
        var quarterDistance = double.Hypot(dxQuarter, dyQuarter);
        return (dxQuarter, dyQuarter, quarterDistance);
    }

    public static IReadOnlyList<StrokeData> CreateDegenerateStroke(
        StrokePoint start,
        StrokePoint end,
        DrawingStyle style,
        ShapeKind kind)
    {
        return [new StrokeData(Guid.NewGuid(), [start, end], style, kind)];
    }

    public static double ClampFinite(double value) => Math.Clamp(value, -double.MaxValue, double.MaxValue);
}

public sealed class LineShapeGenerator : IShapeGenerator
{
    public ShapeKind Kind => ShapeKind.Line;

    public IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style)
    {
        _ = ShapeGeneratorValidation.ValidateAndGetQuarterDelta(start, end, style);
        return [new StrokeData(Guid.NewGuid(), [start, end], style, Kind)];
    }
}

public sealed class DashedLineShapeGenerator : IShapeGenerator
{
    private const int MaxDashSegments = 10_000;

    public ShapeKind Kind => ShapeKind.DashedLine;

    public IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style)
    {
        var (_, _, quarterDistance) = ShapeGeneratorValidation.ValidateAndGetQuarterDelta(start, end, style);
        if (quarterDistance < ShapeGeneratorValidation.DegenerateQuarterThreshold)
        {
            return ShapeGeneratorValidation.CreateDegenerateStroke(start, end, style, Kind);
        }

        var rawDash = style.Thickness * 2.5;
        var rawGap = style.Thickness * 1.5;
        var dashLength = double.IsFinite(rawDash) ? Math.Max(10.0, rawDash) : double.MaxValue;
        var gapLength = double.IsFinite(rawGap) ? Math.Max(6.0, rawGap) : double.MaxValue;

        if (quarterDistance <= dashLength * 0.25)
        {
            return [new StrokeData(Guid.NewGuid(), [start, end], style, Kind)];
        }

        var step = dashLength + gapLength;
        if (!double.IsFinite(step) || step <= 0.0)
        {
            return [new StrokeData(Guid.NewGuid(), [start, end], style, Kind)];
        }

        var distance = quarterDistance * 4.0;
        double dashT;
        double stepT;

        if (double.IsFinite(distance) && distance / step <= MaxDashSegments)
        {
            dashT = dashLength / distance;
            stepT = step / distance;
        }
        else
        {
            var duty = dashLength / step;
            stepT = 1.0 / MaxDashSegments;
            dashT = duty * stepT;
        }

        var strokes = new List<StrokeData>();
        for (var i = 0; i < MaxDashSegments; i++)
        {
            var t0 = i * stepT;
            if (t0 >= 1.0)
            {
                break;
            }

            if (double.IsFinite(distance) && distance * (1.0 - t0) < ShapeGeneratorValidation.DegenerateThreshold)
            {
                break;
            }

            var t1 = Math.Min(t0 + dashT, 1.0);
            var p0 = t0 == 0.0 ? start : Interpolate(start, end, t0);
            var p1 = t1 >= 1.0 ? end : Interpolate(start, end, t1);

            strokes.Add(new StrokeData(Guid.NewGuid(), [p0, p1], style, Kind));
        }

        return strokes.Count > 0
            ? strokes
            : ShapeGeneratorValidation.CreateDegenerateStroke(start, end, style, Kind);
    }

    private static StrokePoint Interpolate(StrokePoint start, StrokePoint end, double t)
    {
        var invT = 1.0 - t;
        var x = ShapeGeneratorValidation.ClampFinite(start.X * invT + end.X * t);
        var y = ShapeGeneratorValidation.ClampFinite(start.Y * invT + end.Y * t);
        return new StrokePoint(x, y);
    }
}

public sealed class ArrowShapeGenerator : IShapeGenerator
{
    private static readonly double Cos30 = Math.Cos(Math.PI / 6.0);
    private static readonly double Sin30 = Math.Sin(Math.PI / 6.0);

    public ShapeKind Kind => ShapeKind.Arrow;

    public IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style)
    {
        var (dxQuarter, dyQuarter, quarterDistance) =
            ShapeGeneratorValidation.ValidateAndGetQuarterDelta(start, end, style);

        if (quarterDistance < ShapeGeneratorValidation.DegenerateQuarterThreshold)
        {
            return ShapeGeneratorValidation.CreateDegenerateStroke(start, end, style, Kind);
        }

        var ux = dxQuarter / quarterDistance;
        var uy = dyQuarter / quarterDistance;

        var rawMaxWing = style.Thickness * 4.0;
        var maxWing = Math.Max(28.0, double.IsFinite(rawMaxWing) ? rawMaxWing : double.MaxValue);
        var distance = quarterDistance * 4.0;
        var minWing = double.IsFinite(distance) ? Math.Min(distance, 10.0) : 10.0;

        // quarterDistance == distance * 0.25, avoiding overflow on huge coordinates.
        var wingLength = Math.Clamp(quarterDistance, minWing, maxWing);

        // Backwards unit vector (-ux, -uy) rotated by +30 deg and -30 deg
        var leftDirX = -ux * Cos30 + uy * Sin30;
        var leftDirY = -ux * Sin30 - uy * Cos30;
        var rightDirX = -ux * Cos30 - uy * Sin30;
        var rightDirY = ux * Sin30 - uy * Cos30;

        var wingLeft = new StrokePoint(
            ShapeGeneratorValidation.ClampFinite(end.X + leftDirX * wingLength),
            ShapeGeneratorValidation.ClampFinite(end.Y + leftDirY * wingLength));
        var wingRight = new StrokePoint(
            ShapeGeneratorValidation.ClampFinite(end.X + rightDirX * wingLength),
            ShapeGeneratorValidation.ClampFinite(end.Y + rightDirY * wingLength));

        return
        [
            new StrokeData(Guid.NewGuid(), [start, end, wingLeft, end, wingRight], style, Kind)
        ];
    }
}

public sealed class RectangleShapeGenerator : IShapeGenerator
{
    public ShapeKind Kind => ShapeKind.Rectangle;

    public IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style)
    {
        var (_, _, quarterDistance) = ShapeGeneratorValidation.ValidateAndGetQuarterDelta(start, end, style);
        if (quarterDistance < ShapeGeneratorValidation.DegenerateQuarterThreshold)
        {
            return ShapeGeneratorValidation.CreateDegenerateStroke(start, end, style, Kind);
        }

        var minX = Math.Min(start.X, end.X);
        var maxX = Math.Max(start.X, end.X);
        var minY = Math.Min(start.Y, end.Y);
        var maxY = Math.Max(start.Y, end.Y);

        var topLeft = new StrokePoint(minX, minY);
        var topRight = new StrokePoint(maxX, minY);
        var bottomRight = new StrokePoint(maxX, maxY);
        var bottomLeft = new StrokePoint(minX, maxY);

        return
        [
            new StrokeData(Guid.NewGuid(), [topLeft, topRight, bottomRight, bottomLeft, topLeft], style, Kind)
        ];
    }
}

public sealed class EllipseShapeGenerator : IShapeGenerator
{
    private const int SegmentCount = 72;

    public ShapeKind Kind => ShapeKind.Ellipse;

    public IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style)
    {
        var (_, _, quarterDistance) = ShapeGeneratorValidation.ValidateAndGetQuarterDelta(start, end, style);
        if (quarterDistance < ShapeGeneratorValidation.DegenerateQuarterThreshold)
        {
            return ShapeGeneratorValidation.CreateDegenerateStroke(start, end, style, Kind);
        }

        var cx = ShapeGeneratorValidation.ClampFinite(start.X * 0.5 + end.X * 0.5);
        var cy = ShapeGeneratorValidation.ClampFinite(start.Y * 0.5 + end.Y * 0.5);
        var rx = ShapeGeneratorValidation.ClampFinite(Math.Abs(end.X * 0.5 - start.X * 0.5));
        var ry = ShapeGeneratorValidation.ClampFinite(Math.Abs(end.Y * 0.5 - start.Y * 0.5));

        var points = new StrokePoint[SegmentCount + 1];
        for (var i = 0; i < SegmentCount; i++)
        {
            var angle = (2.0 * Math.PI * i) / SegmentCount;
            var x = ShapeGeneratorValidation.ClampFinite(cx + rx * Math.Cos(angle));
            var y = ShapeGeneratorValidation.ClampFinite(cy + ry * Math.Sin(angle));
            points[i] = new StrokePoint(x, y);
        }

        points[SegmentCount] = points[0];

        return [new StrokeData(Guid.NewGuid(), points, style, Kind)];
    }
}
