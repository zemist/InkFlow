using System.Security.Cryptography;
using System.Text;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;

namespace InkFlow.Platform.Sync;

public sealed class FilePendingStampQueue : IPendingStampQueue
{
    private readonly object _gate = new();
    private readonly string _directoryPath;

    public string ServerScopeId { get; }
    public string DirectoryPath => _directoryPath;

    public FilePendingStampQueue(Uri serverUri, string? rootDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        if (!serverUri.IsAbsoluteUri)
        {
            throw new ArgumentException("Server URI must be an absolute URI.", nameof(serverUri));
        }

        ServerScopeId = ComputeServerScopeId(serverUri);

        string baseRoot;
        if (rootDirectory is null)
        {
            baseRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "InkFlow",
                "SyncPending");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
            {
                throw new ArgumentException("Root directory must not be empty.", nameof(rootDirectory));
            }

            baseRoot = Path.GetFullPath(rootDirectory);
        }

        _directoryPath = Path.Combine(baseRoot, ServerScopeId);
    }

    public static string ComputeServerScopeId(Uri serverUri)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        if (!serverUri.IsAbsoluteUri)
        {
            throw new ArgumentException("Server URI must be an absolute URI.", nameof(serverUri));
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(serverUri.AbsoluteUri));
        return Convert.ToHexStringLower(hash);
    }

    public void Enqueue(string fileName, byte[] jsonBytes)
    {
        ArgumentNullException.ThrowIfNull(jsonBytes);
        var validatedFileName = StampFilenameCodec.ValidateRemoteFileName(fileName);

        lock (_gate)
        {
            Directory.CreateDirectory(_directoryPath);

            var targetPath = Path.Combine(_directoryPath, validatedFileName);
            var tempPath = Path.Combine(_directoryPath, $".{validatedFileName}.{Guid.NewGuid():N}.tmp");

            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(jsonBytes, 0, jsonBytes.Length);
                    fs.Flush(flushToDisk: true);
                }

                if (File.Exists(targetPath))
                {
                    File.Replace(tempPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, targetPath);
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

    public IReadOnlyList<PendingStampEntry> ListAll()
    {
        lock (_gate)
        {
            if (!Directory.Exists(_directoryPath))
            {
                return [];
            }

            var directory = new DirectoryInfo(_directoryPath);
            var entries = new List<PendingStampEntry>();

            foreach (var file in directory.EnumerateFiles("*.stamp.json", SearchOption.TopDirectoryOnly))
            {
                if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                {
                    continue;
                }

                if (file.Name.StartsWith('.'))
                {
                    continue;
                }

                if (!StampFilenameCodec.TryParseRemoteFileName(file.Name, out var parsed))
                {
                    continue;
                }

                byte[] bytes;
                try
                {
                    bytes = File.ReadAllBytes(file.FullName);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if (!CustomStampJsonCodec.TryDeserialize(bytes, out var stamp, authoritativeTitle: parsed.Title) ||
                    stamp is null)
                {
                    continue;
                }

                entries.Add(new PendingStampEntry(
                    parsed.FileName,
                    parsed.Id,
                    parsed.Title,
                    bytes,
                    new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)));
            }

            entries.Sort(static (left, right) =>
            {
                var timeComparison = right.LastWriteUtc.CompareTo(left.LastWriteUtc);
                return timeComparison != 0
                    ? timeComparison
                    : string.Compare(left.FileName, right.FileName, StringComparison.Ordinal);
            });

            return entries;
        }
    }

    public bool TryRemoveIfBytesMatch(string fileName, ReadOnlySpan<byte> remoteBytes)
    {
        if (!StampFilenameCodec.TryParseRemoteFileName(fileName, out var parsed))
        {
            return false;
        }

        lock (_gate)
        {
            var targetPath = Path.Combine(_directoryPath, parsed.FileName);
            if (!File.Exists(targetPath))
            {
                return false;
            }

            byte[] existingBytes;
            try
            {
                existingBytes = File.ReadAllBytes(targetPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            if (!existingBytes.AsSpan().SequenceEqual(remoteBytes))
            {
                return false;
            }

            File.Delete(targetPath);
            return true;
        }
    }

    public bool Remove(string fileName)
    {
        if (!StampFilenameCodec.TryParseRemoteFileName(fileName, out var parsed))
        {
            return false;
        }

        lock (_gate)
        {
            var targetPath = Path.Combine(_directoryPath, parsed.FileName);
            if (!File.Exists(targetPath))
            {
                return false;
            }

            File.Delete(targetPath);
            return true;
        }
    }
}
