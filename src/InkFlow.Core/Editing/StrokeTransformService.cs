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

        var selected = new List<StrokeData>();
        foreach (var stroke in strokes)
        {
            foreach (var pt in stroke.Points)
            {
                if (IsPointInPolygon(pt, polygon))
                {
                    selected.Add(stroke);
                    break;
                }
            }
        }

        return selected;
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
