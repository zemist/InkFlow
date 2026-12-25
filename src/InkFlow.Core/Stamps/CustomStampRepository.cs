using System.Text.Json;
using System.Text.Json.Serialization;
using InkFlow.Core.Editing;
using InkFlow.Core.Models;

namespace InkFlow.Core.Stamps;

public sealed record CustomStamp(
    Guid Id,
    string Name,
    double Width,
    double Height,
    IReadOnlyList<StrokeData> NormalizedStrokes,
    DateTimeOffset CreatedAtUtc);

public interface ICustomStampRepository
{
    IReadOnlyList<CustomStamp> ListAll();
    CustomStamp CreateFromStrokes(string name, IReadOnlyList<StrokeData> sourceStrokes);
    bool Delete(Guid stampId);
    IReadOnlyList<StrokeData> InstantiateAt(CustomStamp stamp, StrokePoint targetCenter, double scale = 1.0);
}

public sealed class FileCustomStampRepository : ICustomStampRepository
{
    private readonly string _directoryPath;

    public FileCustomStampRepository(string? directoryPath = null)
    {
        _directoryPath = string.IsNullOrWhiteSpace(directoryPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "InkFlow",
                "Stamps")
            : directoryPath;
    }

    public string DirectoryPath => _directoryPath;

    public IReadOnlyList<CustomStamp> ListAll()
    {
        if (!Directory.Exists(_directoryPath))
        {
            return [];
        }

        var stamps = new List<CustomStamp>();
        foreach (var file in Directory.EnumerateFiles(_directoryPath, "*.stamp.json"))
        {
            try
            {
                var json = File.ReadAllText(file);
                var dto = JsonSerializer.Deserialize(json, CustomStampJsonContext.Default.CustomStampDto);
                if (dto is not null && TryFromDto(dto, out var stamp))
                {
                    stamps.Add(stamp!);
                }
            }
            catch
            {
                // Skip unreadable or corrupted stamp files gracefully.
            }
        }

        stamps.Sort((a, b) => b.CreatedAtUtc.CompareTo(a.CreatedAtUtc));
        return stamps;
    }

    public CustomStamp CreateFromStrokes(string name, IReadOnlyList<StrokeData> sourceStrokes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(sourceStrokes);

        if (sourceStrokes.Count == 0)
        {
            throw new ArgumentException("Cannot create a custom stamp with zero strokes.", nameof(sourceStrokes));
        }

        var bounds = StrokeTransformService.ComputeBounds(sourceStrokes);
        var normalized = StrokeTransformService.Translate(
            sourceStrokes,
            -bounds.CenterX,
            -bounds.CenterY,
            preserveIds: false);

        var stamp = new CustomStamp(
            Id: Guid.NewGuid(),
            Name: name.Trim(),
            Width: Math.Max(1.0, bounds.Width),
            Height: Math.Max(1.0, bounds.Height),
            NormalizedStrokes: normalized,
            CreatedAtUtc: DateTimeOffset.UtcNow);

        Directory.CreateDirectory(_directoryPath);
        var path = GetStampFilePath(stamp.Id);
        var tempPath = path + ".tmp";
        var json = JsonSerializer.Serialize(ToDto(stamp), CustomStampJsonContext.Default.CustomStampDto);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);

        return stamp;
    }

    public bool Delete(Guid stampId)
    {
        var path = GetStampFilePath(stampId);
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    public IReadOnlyList<StrokeData> InstantiateAt(CustomStamp stamp, StrokePoint targetCenter, double scale = 1.0)
    {
        ArgumentNullException.ThrowIfNull(stamp);

        var scaled = Math.Abs(scale - 1.0) > 1e-6
            ? StrokeTransformService.Scale(stamp.NormalizedStrokes, new StrokePoint(0, 0), scale, scale, preserveIds: false)
            : stamp.NormalizedStrokes;

        return StrokeTransformService.Translate(scaled, targetCenter.X, targetCenter.Y, preserveIds: false);
    }

    private string GetStampFilePath(Guid id) => Path.Combine(_directoryPath, $"{id:N}.stamp.json");

    private static CustomStampDto ToDto(CustomStamp stamp)
    {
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
            SchemaVersion = 1,
            Id = stamp.Id,
            Name = stamp.Name,
            Width = stamp.Width,
            Height = stamp.Height,
            CreatedAtUtc = stamp.CreatedAtUtc,
            Strokes = strokes
        };
    }

    private static bool TryFromDto(CustomStampDto dto, out CustomStamp? stamp)
    {
        stamp = null;
        if (dto.SchemaVersion != 1 || string.IsNullOrWhiteSpace(dto.Name) || dto.Strokes is null || dto.Strokes.Count == 0)
        {
            return false;
        }

        var strokes = new List<StrokeData>(dto.Strokes.Count);
        foreach (var s in dto.Strokes)
        {
            if (s is null || string.IsNullOrWhiteSpace(s.Color) || s.Points is null || s.Points.Count == 0)
            {
                return false;
            }

            var color = ColorRgba.FromHex(s.Color);
            var style = new DrawingStyle(color, Math.Max(0.5, s.Thickness), s.IsHighlighter);
            var pts = new List<StrokePoint>(s.Points.Count);
            foreach (var p in s.Points)
            {
                if (p is null || !double.IsFinite(p.X) || !double.IsFinite(p.Y))
                {
                    return false;
                }

                pts.Add(new StrokePoint(p.X, p.Y, p.Pressure));
            }

            strokes.Add(new StrokeData(Guid.NewGuid(), pts, style, s.SourceShape));
        }

        stamp = new CustomStamp(
            dto.Id == Guid.Empty ? Guid.NewGuid() : dto.Id,
            dto.Name.Trim(),
            Math.Max(1.0, dto.Width),
            Math.Max(1.0, dto.Height),
            strokes,
            dto.CreatedAtUtc == default ? DateTimeOffset.UtcNow : dto.CreatedAtUtc);
        return true;
    }
}

internal sealed class CustomStampDto
{
    public int SchemaVersion { get; set; } = 1;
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
