using System.Globalization;

namespace InkFlow.Core.Sync;

public sealed class LocalFolderResourceSource : ICloudResourceSource
{
    private readonly string _rootFullPath;
    private readonly string _rootPrefixWithSeparator;
    private bool _disposed;

    public string SourceDisplayName { get; }

    public LocalFolderResourceSource(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidConfiguration,
                "Local folder path must not be empty.");
        }

        try
        {
            _rootFullPath = Path.GetFullPath(rootDirectory.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidConfiguration,
                "Local folder path is invalid.",
                innerException: ex);
        }

        var trimmedRoot = _rootFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        _rootPrefixWithSeparator = trimmedRoot + Path.DirectorySeparatorChar;
        var leafName = Path.GetFileName(trimmedRoot);
        SourceDisplayName = string.IsNullOrWhiteSpace(leafName) ? _rootFullPath : leafName;
    }

    public Task<IReadOnlyList<CloudResourceEntry>> ListAsync(
        string directoryPath,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedDirPath = CloudSyncRules.NormalizeRepoDirectoryPath(directoryPath);
        var fullDirPath = ResolveSafeSubPath(directoryPath, isDirectory: true);

        var dirInfo = new DirectoryInfo(fullDirPath);
        if (!dirInfo.Exists)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.NotFound,
                "Target directory does not exist.");
        }

        if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "Reparse-point directories are not permitted.");
        }

        var entries = new List<CloudResourceEntry>();

        try
        {
            foreach (var item in dirInfo.EnumerateFileSystemInfos())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) != 0)
                {
                    continue;
                }

                if (!CloudSyncRules.IsSafeSegment(item.Name))
                {
                    continue;
                }

                var modifiedUtc = new DateTimeOffset(DateTime.SpecifyKind(item.LastWriteTimeUtc, DateTimeKind.Utc));
                var version = CloudSyncRules.FormatUtcTicksVersion(item.LastWriteTimeUtc);
                var entryPath = CloudSyncRules.BuildChildEntryPath(normalizedDirPath, item.Name);

                if (item is DirectoryInfo)
                {
                    entries.Add(new CloudResourceEntry(
                        item.Name,
                        entryPath,
                        CloudResourceKind.Directory,
                        modifiedUtc,
                        version,
                        SizeBytes: null));
                }
                else if (item is FileInfo fileInfo && CloudSyncRules.IsSupportedImageName(fileInfo.Name))
                {
                    entries.Add(new CloudResourceEntry(
                        fileInfo.Name,
                        entryPath,
                        CloudResourceKind.File,
                        modifiedUtc,
                        version,
                        fileInfo.Length));
                }
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.Forbidden,
                "Access to local directory was denied.",
                innerException: ex);
        }
        catch (DirectoryNotFoundException ex)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.NotFound,
                "Target directory was not found.",
                innerException: ex);
        }

        IReadOnlyList<CloudResourceEntry> sorted = CloudSyncRules.SortEntries(entries);
        return Task.FromResult(sorted);
    }

    public async Task<CloudReadResult> ReadBytesAsync(
        CloudResourceEntry entry,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();

        if (entry.Kind != CloudResourceKind.File)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "Only file entries can be read as bytes.");
        }

        CloudSyncRules.ValidateSafeName(entry.Name);
        var fullFilePath = ResolveSafeSubPath(entry.Path, isDirectory: false);

        var fileInfo = new FileInfo(fullFilePath);
        if (!fileInfo.Exists)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.NotFound,
                "Target file does not exist.");
        }

        if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "Reparse-point files are not permitted.");
        }

        if (fileInfo.Length > CloudSyncRules.MaxFileBytes)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.PayloadTooLarge,
                $"File exceeds the {CloudSyncRules.MaxFileBytes} byte limit.");
        }

        byte[] bytes;
        try
        {
            await using var stream = new FileStream(
                fullFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                useAsync: true);

            bytes = await ReadBoundedStreamAsync(stream, CloudSyncRules.MaxFileBytes, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.Forbidden,
                "Access to local file was denied.",
                innerException: ex);
        }
        catch (FileNotFoundException ex)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.NotFound,
                "Target file was not found.",
                innerException: ex);
        }
        catch (DirectoryNotFoundException ex)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.NotFound,
                "Target file directory was not found.",
                innerException: ex);
        }

        var modifiedUtc = new DateTimeOffset(DateTime.SpecifyKind(fileInfo.LastWriteTimeUtc, DateTimeKind.Utc));
        var version = !string.IsNullOrWhiteSpace(entry.Version)
            ? entry.Version
            : CloudSyncRules.FormatUtcTicksVersion(fileInfo.LastWriteTimeUtc);

        return new CloudReadResult(
            bytes,
            ETag: version,
            Version: version,
            SizeBytes: bytes.LongLength,
            ModifiedUtc: modifiedUtc);
    }

    public void Dispose()
    {
        _disposed = true;
    }

    private string ResolveSafeSubPath(string repoPath, bool isDirectory)
    {
        var segments = CloudSyncRules.SplitAndValidateRepoPathSegments(repoPath);
        if (!isDirectory && segments.Length == 0)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "File path must reference a file, not the root directory.");
        }

        foreach (var segment in segments)
        {
            if (segment.Contains(':'))
            {
                throw new CloudResourceException(
                    CloudResourceErrorKind.InvalidName,
                    "Resource path segment contains an invalid ':' character.");
            }
        }

        if (segments.Length == 0)
        {
            return _rootFullPath;
        }

        string candidate;
        try
        {
            var combined = Path.Combine([_rootFullPath, .. segments]);
            candidate = Path.GetFullPath(combined);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "Resource path could not be resolved.",
                innerException: ex);
        }

        if (!candidate.StartsWith(_rootPrefixWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "Resolved path escapes the configured root directory.");
        }

        var probe = _rootFullPath;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            probe = Path.Combine(probe, segments[i]);
            var parentDir = new DirectoryInfo(probe);
            if (parentDir.Exists && (parentDir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new CloudResourceException(
                    CloudResourceErrorKind.InvalidName,
                    "Reparse-point directories are not permitted in resource paths.");
            }
        }

        return candidate;
    }

    private static async Task<byte[]> ReadBoundedStreamAsync(
        Stream stream,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[Math.Min(64 * 1024, maxBytes)];
        long totalRead = 0;

        while (true)
        {
            var bytesRead = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                break;
            }

            totalRead += bytesRead;
            if (totalRead > maxBytes)
            {
                throw new CloudResourceException(
                    CloudResourceErrorKind.PayloadTooLarge,
                    $"File exceeds the {maxBytes} byte limit.");
            }

            buffer.Write(chunk, 0, bytesRead);
        }

        return buffer.ToArray();
    }
}
