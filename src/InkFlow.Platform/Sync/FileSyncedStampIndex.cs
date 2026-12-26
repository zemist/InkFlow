using System.Text.Json;
using System.Text.Json.Serialization;
using InkFlow.Core.Stamps;

namespace InkFlow.Platform.Sync;

public sealed class FileSyncedStampIndex
{
    private const int CurrentSchemaVersion = 1;

    private readonly object _gate = new();
    private readonly string _filePath;
    private Dictionary<Guid, string>? _entries;

    public string ServerScopeId { get; }
    public string FilePath => _filePath;

    public FileSyncedStampIndex(Uri serverUri, string? rootDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        if (!serverUri.IsAbsoluteUri)
        {
            throw new ArgumentException("Server URI must be an absolute URI.", nameof(serverUri));
        }

        ServerScopeId = FilePendingStampQueue.ComputeServerScopeId(serverUri);

        string baseRoot;
        if (rootDirectory is null)
        {
            baseRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "InkFlow",
                "SyncState");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
            {
                throw new ArgumentException("Root directory must not be empty.", nameof(rootDirectory));
            }

            baseRoot = Path.GetFullPath(rootDirectory);
        }

        _filePath = Path.Combine(baseRoot, $"{ServerScopeId}.json");
    }

    public bool Contains(Guid stampId)
    {
        if (stampId == Guid.Empty)
        {
            return false;
        }

        lock (_gate)
        {
            return EnsureLoaded().ContainsKey(stampId);
        }
    }

    public bool TryGetRemoteFileName(Guid stampId, out string? remoteFileName)
    {
        if (stampId == Guid.Empty)
        {
            remoteFileName = null;
            return false;
        }

        lock (_gate)
        {
            return EnsureLoaded().TryGetValue(stampId, out remoteFileName);
        }
    }

    public IReadOnlyDictionary<Guid, string> GetAll()
    {
        lock (_gate)
        {
            return new Dictionary<Guid, string>(EnsureLoaded());
        }
    }

    public void RecordSynced(Guid stampId, string remoteFileName)
    {
        if (stampId == Guid.Empty)
        {
            throw new ArgumentException("Stamp ID must not be empty.", nameof(stampId));
        }

        var validatedFileName = StampFilenameCodec.ValidateRemoteFileName(remoteFileName);

        lock (_gate)
        {
            var map = EnsureLoaded();
            if (map.TryGetValue(stampId, out var existing) &&
                string.Equals(existing, validatedFileName, StringComparison.Ordinal))
            {
                return;
            }

            map[stampId] = validatedFileName;
            PersistLocked(map);
        }
    }

    public bool Remove(Guid stampId)
    {
        if (stampId == Guid.Empty)
        {
            return false;
        }

        lock (_gate)
        {
            var map = EnsureLoaded();
            if (!map.Remove(stampId))
            {
                return false;
            }

            PersistLocked(map);
            return true;
        }
    }

    private Dictionary<Guid, string> EnsureLoaded()
    {
        if (_entries is not null)
        {
            return _entries;
        }

        var map = new Dictionary<Guid, string>();
        if (File.Exists(_filePath))
        {
            try
            {
                var bytes = File.ReadAllBytes(_filePath);
                if (bytes.Length > 0)
                {
                    var dto = JsonSerializer.Deserialize(bytes, SyncedStampIndexJsonContext.Default.SyncedStampIndexDto);
                    if (dto is { SchemaVersion: CurrentSchemaVersion, Entries: not null })
                    {
                        foreach (var (key, value) in dto.Entries)
                        {
                            if (Guid.TryParseExact(key, "N", out var id) &&
                                id != Guid.Empty &&
                                StampFilenameCodec.TryParseRemoteFileName(value, out var parsed))
                            {
                                map[id] = parsed.FileName;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                map.Clear();
            }
        }

        _entries = map;
        return _entries;
    }

    private void PersistLocked(Dictionary<Guid, string> map)
    {
        var dto = new SyncedStampIndexDto
        {
            SchemaVersion = CurrentSchemaVersion,
            Entries = new Dictionary<string, string>(map.Count, StringComparer.Ordinal)
        };

        foreach (var (id, fileName) in map)
        {
            dto.Entries[id.ToString("N")] = fileName;
        }

        var utf8Bytes = JsonSerializer.SerializeToUtf8Bytes(dto, SyncedStampIndexJsonContext.Default.SyncedStampIndexDto);

        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempFileName = $".{Path.GetFileName(_filePath)}.{Guid.NewGuid():N}.tmp";
        var tempPath = string.IsNullOrWhiteSpace(directory)
            ? tempFileName
            : Path.Combine(directory, tempFileName);

        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(utf8Bytes, 0, utf8Bytes.Length);
                fs.Flush(flushToDisk: true);
            }

            if (File.Exists(_filePath))
            {
                File.Replace(tempPath, _filePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, _filePath);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup of orphaned temp file.
                }
            }
        }
    }
}

internal sealed class SyncedStampIndexDto
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("entries")]
    public Dictionary<string, string>? Entries { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SyncedStampIndexDto))]
internal sealed partial class SyncedStampIndexJsonContext : JsonSerializerContext
{
}
