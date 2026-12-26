using System.Text.Json;
using System.Text.Json.Serialization;
using InkFlow.Core.Models;

namespace InkFlow.Core.Stamps;

public static class CustomStampJsonCodec
{
    public static byte[] SerializeToUtf8Bytes(CustomStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        return JsonSerializer.SerializeToUtf8Bytes(ToDto(stamp), CustomStampJsonContext.Default.CustomStampDto);
    }

    public static string Serialize(CustomStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        return JsonSerializer.Serialize(ToDto(stamp), CustomStampJsonContext.Default.CustomStampDto);
    }

    public static bool TryDeserialize(
        ReadOnlySpan<byte> utf8Json,
        out CustomStamp? stamp,
        string? authoritativeTitle = null)
    {
        stamp = null;
        if (utf8Json.IsEmpty)
        {
            return false;
        }

        if (utf8Json.Length >= 3 &&
            utf8Json[0] == 0xEF &&
            utf8Json[1] == 0xBB &&
            utf8Json[2] == 0xBF)
        {
            utf8Json = utf8Json[3..];
        }

        CustomStampDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(utf8Json, CustomStampJsonContext.Default.CustomStampDto);
        }
        catch (JsonException)
        {
            return false;
        }

        return dto is not null && TryFromDto(dto, authoritativeTitle, out stamp);
    }

    private static CustomStampDto ToDto(CustomStamp stamp)
    {
        if (!double.IsFinite(stamp.Width) || !double.IsFinite(stamp.Height))
        {
            throw new ArgumentException("Stamp dimensions must be finite.", nameof(stamp));
        }

        var strokes = new List<StampStrokeDto>(stamp.NormalizedStrokes.Count);
        foreach (var s in stamp.NormalizedStrokes)
        {
            var pts = new List<StampPointDto>(s.Points.Count);
            foreach (var p in s.Points)
            {
                pts.Add(new StampPointDto { X = p.X, Y = p.Y, Pressure = p.Pressure });
            }

            strokes.Add(new StampStrokeDto
            {
                Color = s.Style.Color.ToHex(),
                Thickness = s.Style.Thickness,
                IsHighlighter = s.Style.IsHighlighter,
                SourceShape = s.SourceShape,
                Points = pts
            });
        }

        return new CustomStampDto
        {
            SchemaVersion = CustomStamp.CurrentSchemaVersion,
            Id = stamp.Id,
            Name = stamp.Name,
            Width = Math.Max(1.0, stamp.Width),
            Height = Math.Max(1.0, stamp.Height),
            CreatedAtUtc = stamp.CreatedAtUtc,
            Strokes = strokes
        };
    }

    private static bool TryFromDto(
        CustomStampDto dto,
        string? authoritativeTitle,
        out CustomStamp? stamp)
    {
        stamp = null;

        if (dto.SchemaVersion != CustomStamp.CurrentSchemaVersion ||
            dto.Strokes is null ||
            dto.Strokes.Count == 0 ||
            !double.IsFinite(dto.Width) ||
            !double.IsFinite(dto.Height))
        {
            return false;
        }

        var resolvedName = !string.IsNullOrWhiteSpace(authoritativeTitle)
            ? authoritativeTitle.Trim()
            : dto.Name?.Trim();

        if (string.IsNullOrWhiteSpace(resolvedName))
        {
            return false;
        }

        var strokes = new List<StrokeData>(dto.Strokes.Count);
        foreach (var s in dto.Strokes)
        {
            if (s is null ||
                string.IsNullOrWhiteSpace(s.Color) ||
                !double.IsFinite(s.Thickness) ||
                s.Points is null ||
                s.Points.Count == 0)
            {
                return false;
            }

            ColorRgba color;
            try
            {
                color = ColorRgba.FromHex(s.Color);
            }
            catch (FormatException)
            {
                return false;
            }

            var style = new DrawingStyle(color, Math.Max(0.5, s.Thickness), s.IsHighlighter);
            var pts = new List<StrokePoint>(s.Points.Count);
            foreach (var p in s.Points)
            {
                if (p is null ||
                    !double.IsFinite(p.X) ||
                    !double.IsFinite(p.Y) ||
                    !float.IsFinite(p.Pressure))
                {
                    return false;
                }

                pts.Add(new StrokePoint(p.X, p.Y, p.Pressure));
            }

            strokes.Add(new StrokeData(Guid.NewGuid(), pts, style, s.SourceShape));
        }

        stamp = new CustomStamp(
            dto.Id == Guid.Empty ? Guid.NewGuid() : dto.Id,
            resolvedName,
            Math.Max(1.0, dto.Width),
            Math.Max(1.0, dto.Height),
            strokes,
            dto.CreatedAtUtc == default ? DateTimeOffset.UtcNow : dto.CreatedAtUtc)
        {
            SchemaVersion = dto.SchemaVersion
        };
        return true;
    }
}

internal sealed class CustomStampDto
{
    public int SchemaVersion { get; set; } = CustomStamp.CurrentSchemaVersion;
    public Guid Id { get; set; }
    public string? Name { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public List<StampStrokeDto>? Strokes { get; set; }
}

internal sealed class StampStrokeDto
{
    public string? Color { get; set; }
    public double Thickness { get; set; }
    public bool IsHighlighter { get; set; }
    public ShapeKind? SourceShape { get; set; }
    public List<StampPointDto>? Points { get; set; }
}

internal sealed class StampPointDto
{
    public double X { get; set; }
    public double Y { get; set; }
    public float Pressure { get; set; } = 0.5f;
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    Converters = [typeof(JsonStringEnumConverter<ShapeKind>)])]
[JsonSerializable(typeof(CustomStampDto))]
internal sealed partial class CustomStampJsonContext : JsonSerializerContext
{
}
