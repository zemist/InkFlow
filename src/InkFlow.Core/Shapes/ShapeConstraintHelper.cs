using InkFlow.Core.Models;

namespace InkFlow.Core.Shapes;

/// <summary>
/// Pure-math alignment helper so touchscreen users can snap lines to 0/45/90 deg
/// and rectangles/triangles/ellipses to equal aspect ratio without holding Shift.
/// </summary>
public static class ShapeConstraintHelper
{
    public static StrokePoint ApplyAlignment(
        StrokePoint start,
        StrokePoint end,
        ShapeKind kind,
        bool alignmentEnabled)
    {
        if (!alignmentEnabled)
        {
            return end;
        }

        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            return end;
        }

        if (kind is ShapeKind.Line or ShapeKind.DashedLine or ShapeKind.Arrow
            or ShapeKind.DashedArrow or ShapeKind.DoubleArrow)
        {
            double length = double.Hypot(dx, dy);
            if (length < 1e-6)
            {
                return end;
            }

            double angle = Math.Atan2(dy, dx);
            double snapped = Math.Round(angle / (Math.PI / 4.0)) * (Math.PI / 4.0);
            return new StrokePoint(
                start.X + Math.Cos(snapped) * length,
                start.Y + Math.Sin(snapped) * length,
                end.Pressure);
        }

        if (kind is ShapeKind.Rectangle or ShapeKind.Ellipse or ShapeKind.RightTriangle
            or ShapeKind.CoordinatePlane or ShapeKind.FirstQuadrantAxes)
        {
            double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
            double sx = dx < 0 ? -1.0 : 1.0;
            double sy = dy < 0 ? -1.0 : 1.0;
            return new StrokePoint(start.X + sx * side, start.Y + sy * side, end.Pressure);
        }

        return end;
    }
}
