using InkFlow.Core.Sync;

namespace InkFlow.Core.Stamps;

public readonly record struct ParsedStampFileName(
    Guid Id,
    string Title,
    string FileName,
    bool IsDoubleTilde);

public static class StampFilenameCodec
{
    public const string GalleryDirectoryPath = "/InkFlow/Gallery/v1/";
    public const string StampFileExtension = ".stamp.json";
    public const int MaxTitleLength = 40;

    private static readonly char[] ExplicitInvalidChars =
    [
        '~', '<', '>', ':', '"', '/', '\\', '|', '?', '*', '\0'
    ];

    private static readonly char[] PlatformInvalidFileNameChars = Path.GetInvalidFileNameChars();

    private static readonly HashSet<string> WindowsReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static bool ValidateTitle(
        string? rawTitle,
        out string normalizedTitle,
        out string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            normalizedTitle = string.Empty;
            errorMessage = "图案名称不能为空。";
            return false;
        }

        var trimmed = rawTitle.Trim();
        if (trimmed.Length == 0)
        {
            normalizedTitle = string.Empty;
            errorMessage = "图案名称不能为空。";
            return false;
        }

        if (trimmed.Length > MaxTitleLength)
        {
            normalizedTitle = string.Empty;
            errorMessage = $"图案名称长度不能超过 {MaxTitleLength} 个字符。";
            return false;
        }

        if (trimmed is "." or "..")
        {
            normalizedTitle = string.Empty;
            errorMessage = "图案名称不能为 \".\" 或 \"..\"。";
            return false;
        }

        if (trimmed.IndexOfAny(ExplicitInvalidChars) >= 0 ||
            trimmed.IndexOfAny(PlatformInvalidFileNameChars) >= 0)
        {
            normalizedTitle = string.Empty;
            errorMessage = "图案名称包含不允许的字符（如 ~ / \\ < > : \" | ? *）。";
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (ch < 0x20)
            {
                normalizedTitle = string.Empty;
                errorMessage = "图案名称不能包含控制字符。";
                return false;
            }
        }

        var dotIndex = trimmed.IndexOf('.');
        var baseName = dotIndex >= 0 ? trimmed[..dotIndex] : trimmed;
        if (WindowsReservedDeviceNames.Contains(baseName))
        {
            normalizedTitle = string.Empty;
            errorMessage = "图案名称不能使用 Windows 保留设备名（如 CON、PRN、AUX、NUL、COM1..9、LPT1..9）。";
            return false;
        }

        normalizedTitle = trimmed;
        errorMessage = string.Empty;
        return true;
    }

    public static bool IsStampFileName(string? fileName)
    {
        if (!CloudSyncRules.IsSafeSegment(fileName))
        {
            return false;
        }

        return fileName!.Length > StampFileExtension.Length &&
               fileName.EndsWith(StampFileExtension, StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatRemoteFileName(Guid id, string title)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Stamp ID must not be empty.", nameof(id));
        }

        if (!ValidateTitle(title, out var normalizedTitle, out var errorMessage))
        {
            throw new ArgumentException(errorMessage, nameof(title));
        }

        return $"{id:N}~{normalizedTitle}{StampFileExtension}";
    }

    public static bool TryParseRemoteFileName(string? fileName, out ParsedStampFileName parsed)
    {
        parsed = default;

        if (!IsStampFileName(fileName))
        {
            return false;
        }

        var stem = fileName![..^StampFileExtension.Length];
        var parts = stem.Split('~');

        if (parts.Length == 2)
        {
            if (parts[0].Length != 32 ||
                !Guid.TryParseExact(parts[0], "N", out var id) ||
                id == Guid.Empty)
            {
                return false;
            }

            if (!ValidateTitle(parts[1], out var title, out _))
            {
                return false;
            }

            parsed = new ParsedStampFileName(id, title, fileName, IsDoubleTilde: false);
            return true;
        }

        if (parts.Length == 3)
        {
            if (parts[0].Length != 32 ||
                !Guid.TryParseExact(parts[0], "N", out var id) ||
                id == Guid.Empty ||
                parts[1].Length != 0)
            {
                return false;
            }

            if (!ValidateTitle(parts[2], out var title, out _))
            {
                return false;
            }

            parsed = new ParsedStampFileName(id, title, fileName, IsDoubleTilde: true);
            return true;
        }

        return false;
    }

    public static string ValidateRemoteFileName(string? fileName)
    {
        if (!TryParseRemoteFileName(fileName, out var parsed))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "Remote stamp filename is invalid.");
        }

        return parsed.FileName;
    }
}
