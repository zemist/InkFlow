using InkFlow.Core.Editing;
using InkFlow.Core.Models;

namespace InkFlow.Core.Stamps;

public sealed record CustomStamp(
    Guid Id,
    string Name,
    double Width,
    double Height,
    IReadOnlyList<StrokeData> NormalizedStrokes,
    DateTimeOffset CreatedAtUtc)
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
}

public interface ICustomStampRepository
{
    IReadOnlyList<CustomStamp> ListAll();
    CustomStamp CreateFromStrokes(string name, IReadOnlyList<StrokeData> sourceStrokes);
    void Save(CustomStamp stamp);
    bool Rename(Guid stampId, string newName);
    bool TryGetById(Guid stampId, out CustomStamp? stamp);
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
                var bytes = File.ReadAllBytes(file);
                if (CustomStampJsonCodec.TryDeserialize(bytes, out var stamp) && stamp is not null)
                {
                    stamps.Add(stamp);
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

        Save(stamp);
        return stamp;
    }

    public void Save(CustomStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(stamp);

        if (stamp.Id == Guid.Empty)
        {
            throw new ArgumentException("Stamp ID must not be empty.", nameof(stamp));
        }

        if (string.IsNullOrWhiteSpace(stamp.Name))
        {
            throw new ArgumentException("Stamp name must not be empty.", nameof(stamp));
        }

        var normalizedStamp = stamp.Name == stamp.Name.Trim()
            ? stamp
            : stamp with { Name = stamp.Name.Trim() };

        Directory.CreateDirectory(_directoryPath);
        var path = GetStampFilePath(normalizedStamp.Id);
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var utf8Bytes = CustomStampJsonCodec.SerializeToUtf8Bytes(normalizedStamp);

        try
        {
            File.WriteAllBytes(tempPath, utf8Bytes);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    public bool TryGetById(Guid stampId, out CustomStamp? stamp)
    {
        stamp = null;
        if (stampId == Guid.Empty || !Directory.Exists(_directoryPath))
        {
            return false;
        }

        return TryFindStampFile(stampId, out _, out stamp);
    }

    public bool Rename(Guid stampId, string newName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);

        if (stampId == Guid.Empty || !Directory.Exists(_directoryPath))
        {
            return false;
        }

        if (!TryFindStampFile(stampId, out var existingPath, out var existing) || existing is null)
        {
            return false;
        }

        var updated = existing with { Name = newName.Trim() };
        Save(updated);

        var canonicalPath = GetStampFilePath(stampId);
        if (!string.IsNullOrEmpty(existingPath) &&
            !string.Equals(existingPath, canonicalPath, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(existingPath))
        {
            try
            {
                File.Delete(existingPath);
            }
            catch
            {
                // Best-effort cleanup of legacy filename after canonical save.
            }
        }

        return true;
    }

    public bool Delete(Guid stampId)
    {
        if (stampId == Guid.Empty || !Directory.Exists(_directoryPath))
        {
            return false;
        }

        var path = GetStampFilePath(stampId);
        if (File.Exists(path))
        {
            File.Delete(path);
            return true;
        }

        if (TryFindStampFile(stampId, out var legacyPath, out _) &&
            !string.IsNullOrEmpty(legacyPath) &&
            File.Exists(legacyPath))
        {
            File.Delete(legacyPath);
            return true;
        }

        return false;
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

    private bool TryFindStampFile(Guid stampId, out string? filePath, out CustomStamp? stamp)
    {
        filePath = null;
        stamp = null;

        var canonicalPath = GetStampFilePath(stampId);
        if (File.Exists(canonicalPath))
        {
            try
            {
                var bytes = File.ReadAllBytes(canonicalPath);
                if (CustomStampJsonCodec.TryDeserialize(bytes, out var parsed) && parsed is not null)
                {
                    filePath = canonicalPath;
                    stamp = parsed;
                    return true;
                }
            }
            catch
            {
                // Fall through to scan other stamp files.
            }
        }

        foreach (var file in Directory.EnumerateFiles(_directoryPath, "*.stamp.json"))
        {
            if (string.Equals(file, canonicalPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                var bytes = File.ReadAllBytes(file);
                if (CustomStampJsonCodec.TryDeserialize(bytes, out var parsed) &&
                    parsed is not null &&
                    parsed.Id == stampId)
                {
                    filePath = file;
                    stamp = parsed;
                    return true;
                }
            }
            catch
            {
                // Skip unreadable or corrupted stamp files gracefully.
            }
        }

        return false;
    }
}
