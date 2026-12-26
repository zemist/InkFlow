using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using InkFlow.Core.Sync;

namespace InkFlow.Platform.Security;

public sealed class DpapiConnectionStore : IConnectionStore
{
    private readonly string _filePath;

    public DpapiConnectionStore(string? filePath = null)
    {
        if (filePath is null)
        {
            _filePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "InkFlow",
                "seafile-connection.bin");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("Connection store file path must not be empty.", nameof(filePath));
            }

            _filePath = Path.GetFullPath(filePath);
        }
    }

    public void Save(SeafileConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var dto = new StoredSeafileConnectionDto
        {
            Server = profile.ServerUri.AbsoluteUri,
            Token = profile.Token
        };

        var json = JsonSerializer.Serialize(dto, DpapiConnectionJsonContext.Default.StoredSeafileConnectionDto);
        var plainBytes = Encoding.UTF8.GetBytes(json);
        byte[] protectedBytes;

        try
        {
            protectedBytes = ProtectedData.Protect(plainBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }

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
                fs.Write(protectedBytes, 0, protectedBytes.Length);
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

    public SeafileConnectionProfile? Load()
    {
        if (!File.Exists(_filePath))
        {
            return null;
        }

        byte[]? plainBytes = null;
        try
        {
            var protectedBytes = File.ReadAllBytes(_filePath);
            if (protectedBytes.Length == 0)
            {
                return null;
            }

            plainBytes = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
            var dto = JsonSerializer.Deserialize(plainBytes, DpapiConnectionJsonContext.Default.StoredSeafileConnectionDto);

            if (dto is null ||
                string.IsNullOrWhiteSpace(dto.Server) ||
                string.IsNullOrWhiteSpace(dto.Token))
            {
                return null;
            }

            return SeafileConnectionProfile.Create(dto.Server, dto.Token, allowHttp: true);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (plainBytes is not null)
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }
    }

    public void Forget()
    {
        if (File.Exists(_filePath))
        {
            File.Delete(_filePath);
        }
    }
}

internal sealed class StoredSeafileConnectionDto
{
    [JsonPropertyName("server")]
    public string? Server { get; set; }

    [JsonPropertyName("token")]
    public string? Token { get; set; }
}

[JsonSerializable(typeof(StoredSeafileConnectionDto))]
internal sealed partial class DpapiConnectionJsonContext : JsonSerializerContext
{
}
