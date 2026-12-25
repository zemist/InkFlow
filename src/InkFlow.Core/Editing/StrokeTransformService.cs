using InkFlow.Core.Models;

namespace InkFlow.Core.Editing;

public readonly record struct StrokeBounds(double MinX, double MinY, double MaxX, double MaxY)
{
    public static StrokeBounds Empty => new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

    public bool IsEmpty => !double.IsFinite(MinX) || !double.IsFinite(MaxX) || MaxX < MinX || MaxY < MinY;
    public double Width => IsEmpty ? 0.0 : MaxX - MinX;
    public double Height => IsEmpty ? 0.0 : MaxY - MinY;
    public double CenterX => IsEmpty ? 0.0 : (MinX + MaxX) * 0.5;
    public double CenterY => IsEmpty ? 0.0 : (MinY + MaxY) * 0.5;

    public bool Contains(double x, double y)
        => !IsEmpty && x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;
}

public static class StrokeTransformService
{
    public static StrokeBounds ComputeBounds(IEnumerable<StrokeData> strokes)
    {
        ArgumentNullException.ThrowIfNull(strokes);

        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;

        foreach (var stroke in strokes)
        {
            foreach (var pt in stroke.Points)
            {
                if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
                {
                    continue;
                }

                if (pt.X < minX) minX = pt.X;
                if (pt.Y < minY) minY = pt.Y;
                if (pt.X > maxX) maxX = pt.X;
                if (pt.Y > maxY) maxY = pt.Y;
            }
        }

        return double.IsFinite(minX) ? new StrokeBounds(minX, minY, maxX, maxY) : StrokeBounds.Empty;
    }

    public static IReadOnlyList<StrokeData> SelectByRectangle(
        IReadOnlyList<StrokeData> strokes,
        StrokeBounds rect)
    {
        ArgumentNullException.ThrowIfNull(strokes);
        if (rect.IsEmpty)
        {
            return [];
        }

        var selected = new List<StrokeData>();
        foreach (var stroke in strokes)
        {
            if (StrokeIntersectsRect(stroke, rect))
            {
                selected.Add(stroke);
            }
        }

        return selected;
    }

    public static IReadOnlyList<StrokeData> SelectByLasso(
        IReadOnlyList<StrokeData> strokes,
        IReadOnlyList<StrokePoint> polygon)
    {
        ArgumentNullException.ThrowIfNull(strokes);
        ArgumentNullException.ThrowIfNull(polygon);

        if (polygon.Count < 3)
        {
            return [];
        }

        double polyMinX = double.PositiveInfinity;
        double polyMinY = double.PositiveInfinity;
        double polyMaxX = double.NegativeInfinity;
        double polyMaxY = double.NegativeInfinity;
        foreach (var p in polygon)
        {
            if (p.X < polyMinX) polyMinX = p.X;
            if (p.Y < polyMinY) polyMinY = p.Y;
            if (p.X > polyMaxX) polyMaxX = p.X;
            if (p.Y > polyMaxY) polyMaxY = p.Y;
        }

        var polyBounds = new StrokeBounds(polyMinX, polyMinY, polyMaxX, polyMaxY);
        var selected = new List<StrokeData>();
        foreach (var stroke in strokes)
        {
            if (StrokeIntersectsLasso(stroke, polygon, polyBounds))
            {
                selected.Add(stroke);
            }
        }

        return selected;
    }

    private static readonly double[] CommonSnapAngles =
        [-180, -150, -135, -120, -90, -60, -45, -30, 0, 30, 45, 60, 90, 120, 135, 150, 180];

    public static (double AngleDegrees, bool IsSnapped) SnapRotationAngle(
        double rawDegrees,
        double thresholdDegrees = 2.5)
    {
        // Normalize to (-180, 180]
        double normalized = rawDegrees % 360.0;
        if (normalized > 180.0) normalized -= 360.0;
        if (normalized <= -180.0) normalized += 360.0;

        foreach (double target in CommonSnapAngles)
        {
            if (Math.Abs(normalized - target) <= thresholdDegrees)
            {
                double snapped = target == -180 ? 180 : target;
                return (snapped, true);
            }
        }

        return (normalized, false);
    }

    public static IReadOnlyList<StrokeData> Translate(
        IReadOnlyList<StrokeData> strokes,
        double dx,
        double dy,
        bool preserveIds = true)
    {
        return TransformPoints(strokes, pt => new StrokePoint(pt.X + dx, pt.Y + dy, pt.Pressure), preserveIds);
    }

    public static IReadOnlyList<StrokeData> Scale(
        IReadOnlyList<StrokeData> strokes,
        StrokePoint anchor,
        double scaleX,
        double scaleY,
        bool preserveIds = true)
    {
        double safeSx = Math.Abs(scaleX) < 0.05 ? (scaleX < 0 ? -0.05 : 0.05) : Math.Clamp(scaleX, -20.0, 20.0);
        double safeSy = Math.Abs(scaleY) < 0.05 ? (scaleY < 0 ? -0.05 : 0.05) : Math.Clamp(scaleY, -20.0, 20.0);

        return TransformPoints(
            strokes,
            pt => new StrokePoint(
                anchor.X + (pt.X - anchor.X) * safeSx,
                anchor.Y + (pt.Y - anchor.Y) * safeSy,
                pt.Pressure),
            preserveIds);
    }

    public static IReadOnlyList<StrokeData> Rotate(
        IReadOnlyList<StrokeData> strokes,
        StrokePoint center,
        double angleDegrees,
        bool preserveIds = true)
    {
        double rad = angleDegrees * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);

        return TransformPoints(
            strokes,
            pt =>
            {
                double dx = pt.X - center.X;
                double dy = pt.Y - center.Y;
                return new StrokePoint(
                    center.X + dx * cos - dy * sin,
                    center.Y + dx * sin + dy * cos,
                    pt.Pressure);
            },
            preserveIds);
    }

    public static IReadOnlyList<StrokeData> FlipHorizontal(
        IReadOnlyList<StrokeData> strokes,
        double centerX,
        bool preserveIds = true)
    {
        return TransformPoints(
            strokes,
            pt => new StrokePoint(centerX * 2.0 - pt.X, pt.Y, pt.Pressure),
            preserveIds);
    }

    public static IReadOnlyList<StrokeData> FlipVertical(
        IReadOnlyList<StrokeData> strokes,
        double centerY,
        bool preserveIds = true)
    {
        return TransformPoints(
            strokes,
            pt => new StrokePoint(pt.X, centerY * 2.0 - pt.Y, pt.Pressure),
            preserveIds);
    }

    public static IReadOnlyList<StrokeData> CloneWithOffset(
        IReadOnlyList<StrokeData> strokes,
        double offsetX = 28.0,
        double offsetY = 28.0)
    {
        return Translate(strokes, offsetX, offsetY, preserveIds: false);
    }

    private static IReadOnlyList<StrokeData> TransformPoints(
        IReadOnlyList<StrokeData> strokes,
        Func<StrokePoint, StrokePoint> mapPoint,
        bool preserveIds)
    {
        ArgumentNullException.ThrowIfNull(strokes);

        var result = new List<StrokeData>(strokes.Count);
        foreach (var stroke in strokes)
        {
            var mapped = new List<StrokePoint>(stroke.Points.Count);
            foreach (var pt in stroke.Points)
            {
                mapped.Add(mapPoint(pt));
            }

            result.Add(new StrokeData(
                preserveIds ? stroke.Id : Guid.NewGuid(),
                mapped,
                stroke.Style,
                stroke.SourceShape));
        }

        return result;
    }

    private static bool StrokeIntersectsRect(StrokeData stroke, StrokeBounds rect)
    {
        if (stroke.Points.Count == 0)
        {
            return false;
        }

        foreach (var pt in stroke.Points)
        {
            if (rect.Contains(pt.X, pt.Y))
            {
                return true;
            }
        }

        for (int i = 0; i < stroke.Points.Count - 1; i++)
        {
            if (SegmentIntersectsRect(stroke.Points[i], stroke.Points[i + 1], rect))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SegmentIntersectsRect(StrokePoint a, StrokePoint b, StrokeBounds rect)
    {
        double tMin = 0.0;
        double tMax = 1.0;
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;

        if (!ClipAxis(a.X, dx, rect.MinX, rect.MaxX, ref tMin, ref tMax))
        {
            return false;
        }

        return ClipAxis(a.Y, dy, rect.MinY, rect.MaxY, ref tMin, ref tMax);
    }

    private static bool ClipAxis(double origin, double delta, double min, double max, ref double tMin, ref double tMax)
    {
        if (Math.Abs(delta) < 1e-12)
        {
            return origin >= min && origin <= max;
        }

        double t1 = (min - origin) / delta;
        double t2 = (max - origin) / delta;
        if (t1 > t2) (t1, t2) = (t2, t1);

        tMin = Math.Max(tMin, t1);
        tMax = Math.Min(tMax, t2);
        return tMin <= tMax;
    }

    private static bool StrokeIntersectsLasso(
        StrokeData stroke,
        IReadOnlyList<StrokePoint> polygon,
        StrokeBounds polyBounds)
    {
        if (stroke.Points.Count == 0)
        {
            return false;
        }

        // Fast AABB rejection: skip strokes completely outside the lasso bounding box
        if (!StrokeIntersectsRect(stroke, polyBounds))
        {
            return false;
        }

        foreach (var pt in stroke.Points)
        {
            if (IsPointInPolygon(pt, polygon))
            {
                return true;
            }
        }

        // Also catch straight segments (e.g., long arrows, axes, triangles) that cross the lasso boundary
        for (int s = 0; s < stroke.Points.Count - 1; s++)
        {
            var a = stroke.Points[s];
            var b = stroke.Points[s + 1];
            int prev = polygon.Count - 1;
            for (int i = 0; i < polygon.Count; i++)
            {
                if (SegmentsIntersect(a, b, polygon[prev], polygon[i]))
                {
                    return true;
                }

                prev = i;
            }
        }

        return false;
    }

    private static bool SegmentsIntersect(StrokePoint a, StrokePoint b, StrokePoint c, StrokePoint d)
    {
        double o1 = Cross(a, b, c);
        double o2 = Cross(a, b, d);
        double o3 = Cross(c, d, a);
        double o4 = Cross(c, d, b);

        if (((o1 > 0 && o2 < 0) || (o1 < 0 && o2 > 0)) &&
            ((o3 > 0 && o4 < 0) || (o3 < 0 && o4 > 0)))
        {
            return true;
        }

        const double eps = 1e-9;
        if (Math.Abs(o1) <= eps && IsOnSegment(a, b, c)) return true;
        if (Math.Abs(o2) <= eps && IsOnSegment(a, b, d)) return true;
        if (Math.Abs(o3) <= eps && IsOnSegment(c, d, a)) return true;
        if (Math.Abs(o4) <= eps && IsOnSegment(c, d, b)) return true;
        return false;
    }

    private static double Cross(StrokePoint o, StrokePoint a, StrokePoint b)
        => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    private static bool IsOnSegment(StrokePoint a, StrokePoint b, StrokePoint p)
        => p.X >= Math.Min(a.X, b.X) - 1e-9 && p.X <= Math.Max(a.X, b.X) + 1e-9 &&
           p.Y >= Math.Min(a.Y, b.Y) - 1e-9 && p.Y <= Math.Max(a.Y, b.Y) + 1e-9;

    private static bool IsPointInPolygon(StrokePoint pt, IReadOnlyList<StrokePoint> polygon)
    {
        bool inside = false;
        int j = polygon.Count - 1;
        for (int i = 0; i < polygon.Count; i++)
        {
            var pi = polygon[i];
            var pj = polygon[j];

            bool intersects = ((pi.Y > pt.Y) != (pj.Y > pt.Y)) &&
                              (pt.X < (pj.X - pi.X) * (pt.Y - pi.Y) / (pj.Y - pi.Y) + pi.X);
            if (intersects)
            {
                inside = !inside;
            }

            j = i;
        }

        return inside;
    }
}
