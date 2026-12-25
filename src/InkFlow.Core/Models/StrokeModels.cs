using System.Globalization;

namespace InkFlow.Core.Models;

public readonly record struct ColorRgba(byte R, byte G, byte B, byte A = 255)
{
    public static ColorRgba Black => new(20, 20, 20);
    public static ColorRgba White => new(250, 250, 250);
    public static ColorRgba Red => new(220, 38, 38);
    public static ColorRgba Blue => new(37, 99, 235);
    public static ColorRgba Green => new(22, 163, 74);
    public static ColorRgba Yellow => new(250, 204, 21);
    public static ColorRgba Orange => new(234, 88, 12);

    public string ToHex() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";

    public static ColorRgba FromHex(string hex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hex);
        var span = hex.AsSpan().Trim();
        if (span.StartsWith("#"))
        {
            span = span[1..];
        }

        if (span.Length == 6)
        {
            return new ColorRgba(
                byte.Parse(span[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                255);
        }

        if (span.Length == 8)
        {
            return new ColorRgba(
                byte.Parse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(span[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(span[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }

        throw new FormatException($"Invalid hex color '{hex}'. Expected #RRGGBB or #AARRGGBB.");
    }
}

public readonly record struct StrokePoint(double X, double Y, float Pressure = 0.5f);

public sealed record DrawingStyle(ColorRgba Color, double Thickness, bool IsHighlighter = false)
{
    public static DrawingStyle DefaultPen => new(ColorRgba.Red, 3.5, false);
    public static DrawingStyle DefaultHighlighter => new(new ColorRgba(250, 204, 21, 128), 22.0, true);
}

public sealed record StrokeData(
    Guid Id,
    IReadOnlyList<StrokePoint> Points,
    DrawingStyle Style,
    ShapeKind? SourceShape = null);
