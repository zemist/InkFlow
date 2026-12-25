using InkFlow.Core.Models;

namespace InkFlow.Core.Shapes;

internal static class ArrowGeometryHelper
{
    private static readonly double Cos30 = Math.Cos(Math.PI / 6.0);
    private static readonly double Sin30 = Math.Sin(Math.PI / 6.0);

    public static StrokeData BuildArrowheadAt(
        StrokePoint tip,
        double unitDirX,
        double unitDirY,
        double wingLength,
        DrawingStyle style,
        ShapeKind kind)
    {
        double leftDirX = -unitDirX * Cos30 + unitDirY * Sin30;
        double leftDirY = -unitDirX * Sin30 - unitDirY * Cos30;
        double rightDirX = -unitDirX * Cos30 - unitDirY * Sin30;
        double rightDirY = unitDirX * Sin30 - unitDirY * Cos30;

        var left = new StrokePoint(
            ShapeGeneratorValidation.ClampFinite(tip.X + leftDirX * wingLength),
            ShapeGeneratorValidation.ClampFinite(tip.Y + leftDirY * wingLength));
        var right = new StrokePoint(
            ShapeGeneratorValidation.ClampFinite(tip.X + rightDirX * wingLength),
            ShapeGeneratorValidation.ClampFinite(tip.Y + rightDirY * wingLength));

        return new StrokeData(Guid.NewGuid(), [left, tip, right], style, kind);
    }

    public static double ComputeWingLength(double quarterDistance, double thickness)
    {
        double rawMax = thickness * 4.0;
        double maxWing = Math.Max(24.0, double.IsFinite(rawMax) ? rawMax : double.MaxValue);
        double distance = quarterDistance * 4.0;
        double minWing = double.IsFinite(distance) ? Math.Min(distance * 0.45, 10.0) : 10.0;
        return Math.Clamp(quarterDistance, minWing, maxWing);
    }
}

public sealed class DashedArrowShapeGenerator : IShapeGenerator
{
    private readonly DashedLineShapeGenerator _dashed = new();

    public ShapeKind Kind => ShapeKind.DashedArrow;

    public IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style)
    {
        var (dxQuarter, dyQuarter, quarterDistance) =
            ShapeGeneratorValidation.ValidateAndGetQuarterDelta(start, end, style);

        if (quarterDistance < ShapeGeneratorValidation.DegenerateQuarterThreshold)
        {
            return ShapeGeneratorValidation.CreateDegenerateStroke(start, end, style, Kind);
        }

        var segments = _dashed.Generate(start, end, style);
        var strokes = new List<StrokeData>(segments.Count + 1);
        foreach (var seg in segments)
        {
            strokes.Add(seg with { SourceShape = Kind });
        }

        double ux = dxQuarter / quarterDistance;
        double uy = dyQuarter / quarterDistance;
        double wing = ArrowGeometryHelper.ComputeWingLength(quarterDistance, style.Thickness);
        strokes.Add(ArrowGeometryHelper.BuildArrowheadAt(end, ux, uy, wing, style, Kind));
        return strokes;
    }
}

public sealed class DoubleArrowShapeGenerator : IShapeGenerator
{
    public ShapeKind Kind => ShapeKind.DoubleArrow;

    public IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style)
    {
        var (dxQuarter, dyQuarter, quarterDistance) =
            ShapeGeneratorValidation.ValidateAndGetQuarterDelta(start, end, style);

        if (quarterDistance < ShapeGeneratorValidation.DegenerateQuarterThreshold)
        {
            return ShapeGeneratorValidation.CreateDegenerateStroke(start, end, style, Kind);
        }

        double ux = dxQuarter / quarterDistance;
        double uy = dyQuarter / quarterDistance;
        double wing = ArrowGeometryHelper.ComputeWingLength(quarterDistance, style.Thickness);

        return
        [
            new StrokeData(Guid.NewGuid(), [start, end], style, Kind),
            ArrowGeometryHelper.BuildArrowheadAt(end, ux, uy, wing, style, Kind),
            ArrowGeometryHelper.BuildArrowheadAt(start, -ux, -uy, wing, style, Kind)
        ];
    }
}

/// <summary>
/// Right triangle tailored for physics inclined-plane (斜面) diagrams:
/// vertical leg at start.X, horizontal base at end.Y, hypotenuse from start to end.
/// </summary>
public sealed class RightTriangleShapeGenerator : IShapeGenerator
{
    public ShapeKind Kind => ShapeKind.RightTriangle;

    public IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style)
    {
        var (_, _, quarterDistance) = ShapeGeneratorValidation.ValidateAndGetQuarterDelta(start, end, style);
        if (quarterDistance < ShapeGeneratorValidation.DegenerateQuarterThreshold)
        {
            return ShapeGeneratorValidation.CreateDegenerateStroke(start, end, style, Kind);
        }

        var rightAngleCorner = new StrokePoint(start.X, end.Y);
        return
        [
            new StrokeData(Guid.NewGuid(), [start, rightAngleCorner, end, start], style, Kind)
        ];
    }
}

/// <summary>
/// Circle defined by center point (start) and a point on the circumference (end).
/// </summary>
public sealed class CircleFromCenterShapeGenerator : IShapeGenerator
{
    private const int SegmentCount = 72;

    public ShapeKind Kind => ShapeKind.CircleFromCenter;

    public IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style)
    {
        var (_, _, quarterDistance) = ShapeGeneratorValidation.ValidateAndGetQuarterDelta(start, end, style);
        if (quarterDistance < ShapeGeneratorValidation.DegenerateQuarterThreshold)
        {
            return ShapeGeneratorValidation.CreateDegenerateStroke(start, end, style, Kind);
        }

        double radius = ShapeGeneratorValidation.ClampFinite(quarterDistance * 4.0);
        var points = new StrokePoint[SegmentCount + 1];
        for (int i = 0; i < SegmentCount; i++)
        {
            double angle = (2.0 * Math.PI * i) / SegmentCount;
            double x = ShapeGeneratorValidation.ClampFinite(start.X + radius * Math.Cos(angle));
            double y = ShapeGeneratorValidation.ClampFinite(start.Y + radius * Math.Sin(angle));
            points[i] = new StrokePoint(x, y);
        }

        points[SegmentCount] = points[0];
        return [new StrokeData(Guid.NewGuid(), points, style, Kind)];
    }
}

public sealed class CoordinatePlaneShapeGenerator : IShapeGenerator
{
    public ShapeKind Kind => ShapeKind.CoordinatePlane;

    public IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style)
    {
        var (_, _, quarterDistance) = ShapeGeneratorValidation.ValidateAndGetQuarterDelta(start, end, style);
        if (quarterDistance < ShapeGeneratorValidation.DegenerateQuarterThreshold)
        {
            return ShapeGeneratorValidation.CreateDegenerateStroke(start, end, style, Kind);
        }

        double minX = Math.Min(start.X, end.X);
        double maxX = Math.Max(start.X, end.X);
        double minY = Math.Min(start.Y, end.Y);
        double maxY = Math.Max(start.Y, end.Y);

        double cx = ShapeGeneratorValidation.ClampFinite(minX * 0.5 + maxX * 0.5);
        double cy = ShapeGeneratorValidation.ClampFinite(minY * 0.5 + maxY * 0.5);
        double halfSpan = Math.Max(maxX - minX, maxY - minY) * 0.25;
        double wing = ArrowGeometryHelper.ComputeWingLength(halfSpan, style.Thickness);

        var xStart = new StrokePoint(minX, cy);
        var xEnd = new StrokePoint(maxX, cy);
        var yStart = new StrokePoint(cx, maxY);
        var yEnd = new StrokePoint(cx, minY);

        return
        [
            new StrokeData(Guid.NewGuid(), [xStart, xEnd], style, Kind),
            ArrowGeometryHelper.BuildArrowheadAt(xEnd, 1.0, 0.0, wing, style, Kind),
            new StrokeData(Guid.NewGuid(), [yStart, yEnd], style, Kind),
            ArrowGeometryHelper.BuildArrowheadAt(yEnd, 0.0, -1.0, wing, style, Kind)
        ];
    }
}

/// <summary>
/// First-quadrant coordinate axes (origin at bottom-left) for physics v-t, s-t, I-U, and heating graphs.
/// </summary>
public sealed class FirstQuadrantAxesShapeGenerator : IShapeGenerator
{
    public ShapeKind Kind => ShapeKind.FirstQuadrantAxes;

    public IReadOnlyList<StrokeData> Generate(StrokePoint start, StrokePoint end, DrawingStyle style)
    {
        var (_, _, quarterDistance) = ShapeGeneratorValidation.ValidateAndGetQuarterDelta(start, end, style);
        if (quarterDistance < ShapeGeneratorValidation.DegenerateQuarterThreshold)
        {
            return ShapeGeneratorValidation.CreateDegenerateStroke(start, end, style, Kind);
        }

        double minX = Math.Min(start.X, end.X);
        double maxX = Math.Max(start.X, end.X);
        double minY = Math.Min(start.Y, end.Y);
        double maxY = Math.Max(start.Y, end.Y);

        double axisQuarter = Math.Max(maxX - minX, maxY - minY) * 0.25;
        double wing = ArrowGeometryHelper.ComputeWingLength(axisQuarter, style.Thickness);

        var origin = new StrokePoint(minX, maxY);
        var xEnd = new StrokePoint(maxX, maxY);
        var yEnd = new StrokePoint(minX, minY);

        return
        [
            new StrokeData(Guid.NewGuid(), [origin, xEnd], style, Kind),
            ArrowGeometryHelper.BuildArrowheadAt(xEnd, 1.0, 0.0, wing, style, Kind),
            new StrokeData(Guid.NewGuid(), [origin, yEnd], style, Kind),
            ArrowGeometryHelper.BuildArrowheadAt(yEnd, 0.0, -1.0, wing, style, Kind)
        ];
    }
}
