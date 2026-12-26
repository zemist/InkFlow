using System.Globalization;

namespace InkFlow.Core.Sync;

public enum CloudResourceKind
{
    Directory,
    File
}

public sealed record CloudResourceEntry(
    string Name,
    string Path,
    CloudResourceKind Kind,
    DateTimeOffset ModifiedUtc,
    string? Version = null,
    long? SizeBytes = null)
{
    public string CacheKey => string.IsNullOrWhiteSpace(Version)
        ? string.Empty
        : $"{Path}|{Version}";
}

public sealed record CloudReadResult(
    byte[] Bytes,
    string? ETag,
    string? Version,
    long SizeBytes,
    DateTimeOffset? ModifiedUtc);

public enum CloudResourceErrorKind
{
    Unknown,
    Unauthorized,
    Forbidden,
    NotFound,
    InvalidConfiguration,
    InvalidName,
    InvalidLink,
    CrossOriginRejected,
    RedirectRejected,
    UnexpectedHtmlResponse,
    PayloadTooLarge,
    InvalidResponse,
    NetworkOrTimeout
}

public sealed class CloudResourceException : Exception
{
    public CloudResourceErrorKind ErrorKind { get; }
    public int? StatusCode { get; }

    public CloudResourceException(
        CloudResourceErrorKind errorKind,
        string message,
        int? statusCode = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorKind = errorKind;
        StatusCode = statusCode;
    }
}

internal static class CloudSyncRules
{
    public const int MaxFileBytes = 24 * 1024 * 1024;

    private static readonly string[] SupportedImageExtensions =
    [
        ".jpg",
        ".jpeg",
        ".png",
        ".bmp"
    ];

    public static bool IsSupportedImageName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        foreach (var ext in SupportedImageExtensions)
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsSafeSegment(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (name is "." or "..")
        {
            return false;
        }

        return name.IndexOfAny(['/', '\\', '\0']) < 0;
    }

    public static string ValidateSafeName(string? name)
    {
        if (!IsSafeSegment(name))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "Resource name is invalid or contains unsafe path characters.");
        }

        return name!;
    }

    public static string[] SplitAndValidateRepoPathSegments(string? repoPath)
    {
        if (string.IsNullOrWhiteSpace(repoPath))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "Resource path must not be empty.");
        }

        if (!repoPath.StartsWith('/'))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "Resource path must start with '/'.");
        }

        if (repoPath.IndexOfAny(['\\', '\0']) >= 0)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "Resource path contains invalid characters.");
        }

        var rawSegments = repoPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in rawSegments)
        {
            if (!IsSafeSegment(segment))
            {
                throw new CloudResourceException(
                    CloudResourceErrorKind.InvalidName,
                    "Resource path contains unsafe segments.");
            }
        }

        return rawSegments;
    }

    public static string NormalizeRepoDirectoryPath(string? directoryPath)
    {
        var segments = SplitAndValidateRepoPathSegments(directoryPath);
        return segments.Length == 0 ? "/" : $"/{string.Join('/', segments)}/";
    }

    public static string NormalizeRepoFilePath(string? filePath)
    {
        var segments = SplitAndValidateRepoPathSegments(filePath);
        if (segments.Length == 0)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "File path must reference a file, not the root directory.");
        }

        return $"/{string.Join('/', segments)}";
    }

    public static string BuildChildEntryPath(string normalizedDirectoryPath, string childName)
    {
        var trimmedDir = normalizedDirectoryPath == "/"
            ? string.Empty
            : normalizedDirectoryPath.TrimEnd('/');
        return $"{trimmedDir}/{childName}";
    }

    public static List<CloudResourceEntry> SortEntries(List<CloudResourceEntry> entries)
    {
        entries.Sort(static (left, right) =>
        {
            if (left.Kind != right.Kind)
            {
                return left.Kind == CloudResourceKind.Directory ? -1 : 1;
            }

            var modifiedComparison = right.ModifiedUtc.CompareTo(left.ModifiedUtc);
            if (modifiedComparison != 0)
            {
                return modifiedComparison;
            }

            return string.Compare(left.Name, right.Name, StringComparison.Ordinal);
        });

        return entries;
    }

    public static string FormatUtcTicksVersion(DateTime utcTime)
    {
        return utcTime.Ticks.ToString(CultureInfo.InvariantCulture);
    }
}
