using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using InkFlow.Core.Stamps;

namespace InkFlow.Core.Sync;

public sealed class SeafileApiResourceSource : ICloudResourceSource, ISeafileGalleryClient
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(25);
    private static readonly string[] GalleryPathSegments = ["InkFlow", "Gallery", "v1"];

    private readonly SeafileConnectionProfile _profile;
    private readonly HttpClient _apiClient;
    private readonly HttpClient _transferClient;
    private bool _disposed;

    public string SourceDisplayName => _profile.ServerUri.Host;
    public Uri ServerUri => _profile.ServerUri;

    public SeafileApiResourceSource(
        SeafileConnectionProfile profile,
        HttpMessageHandler? apiHandler = null,
        HttpMessageHandler? transferHandler = null,
        bool disposeHandlers = true)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ValidateProfile(profile);

        if (!profile.ServerUri.AbsolutePath.EndsWith('/'))
        {
            var builder = new UriBuilder(profile.ServerUri);
            builder.Path += "/";
            profile = profile with { ServerUri = builder.Uri };
        }

        _profile = profile;

        if (apiHandler is null)
        {
            _apiClient = new HttpClient(CreateDefaultHandler(), disposeHandler: true)
            {
                Timeout = RequestTimeout
            };
        }
        else
        {
            _apiClient = new HttpClient(apiHandler, disposeHandler: disposeHandlers)
            {
                Timeout = RequestTimeout
            };
        }

        if (transferHandler is not null)
        {
            _transferClient = new HttpClient(transferHandler, disposeHandler: disposeHandlers)
            {
                Timeout = RequestTimeout
            };
        }
        else if (apiHandler is not null)
        {
            _transferClient = new HttpClient(apiHandler, disposeHandler: false)
            {
                Timeout = RequestTimeout
            };
        }
        else
        {
            _transferClient = new HttpClient(CreateDefaultHandler(), disposeHandler: true)
            {
                Timeout = RequestTimeout
            };
        }
    }

    public async Task<IReadOnlyList<CloudResourceEntry>> ListAsync(
        string directoryPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);

        var normalizedDirPath = CloudSyncRules.NormalizeRepoDirectoryPath(directoryPath);
        var jsonBytes = await SendApiAsync(
            HttpMethod.Get,
            "dir/",
            normalizedDirPath,
            content: null,
            cancellationToken).ConfigureAwait(false);

        return ParseDirectoryListing(
            jsonBytes,
            normalizedDirPath,
            includeDirectories: true,
            CloudSyncRules.IsSupportedImageName);
    }

    public async Task<IReadOnlyList<CloudResourceEntry>> ListGalleryFilesAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);

        var jsonBytes = await SendApiAsync(
            HttpMethod.Get,
            "dir/",
            StampFilenameCodec.GalleryDirectoryPath,
            content: null,
            cancellationToken).ConfigureAwait(false);

        return ParseDirectoryListing(
            jsonBytes,
            StampFilenameCodec.GalleryDirectoryPath,
            includeDirectories: false,
            StampFilenameCodec.IsStampFileName);
    }

    public Task<CloudReadResult> ReadFileBytesAsync(
        CloudResourceEntry entry,
        CancellationToken cancellationToken = default)
    {
        return ReadBytesAsync(entry, cancellationToken);
    }

    public async Task<IReadOnlyList<CloudResourceEntry>> EnsureDirectoryAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureHttpsForWrite();

        try
        {
            return await ListGalleryFilesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (CloudResourceException ex) when (ex.ErrorKind == CloudResourceErrorKind.NotFound)
        {
            // Only create /InkFlow/Gallery/v1 step-by-step from root when explicitly 404 NotFound.
        }

        var currentParent = "/";
        foreach (var segment in GalleryPathSegments)
        {
            var parentBytes = await SendApiAsync(
                HttpMethod.Get,
                "dir/",
                currentParent,
                content: null,
                cancellationToken).ConfigureAwait(false);

            var children = ParseDirectoryListing(
                parentBytes,
                currentParent,
                includeDirectories: true,
                static _ => false);

            var targetPathNoTrailingSlash = currentParent == "/"
                ? $"/{segment}"
                : $"{currentParent.TrimEnd('/')}/{segment}";

            var exists = false;
            foreach (var child in children)
            {
                if (child.Kind == CloudResourceKind.Directory &&
                    string.Equals(child.Name, segment, StringComparison.Ordinal))
                {
                    exists = true;
                    break;
                }
            }

            if (!exists)
            {
                using var mkdirContent = new FormUrlEncodedContent(
                    [new KeyValuePair<string, string>("operation", "mkdir")]);

                _ = await SendApiAsync(
                    HttpMethod.Post,
                    "dir/",
                    targetPathNoTrailingSlash,
                    mkdirContent,
                    cancellationToken).ConfigureAwait(false);
            }

            currentParent = $"{targetPathNoTrailingSlash}/";
        }

        return await ListGalleryFilesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UploadFileAsync(
        string fileName,
        byte[] content,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(content);
        EnsureHttpsForWrite();

        var validatedFileName = StampFilenameCodec.ValidateRemoteFileName(fileName);

        if (content.Length == 0)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidConfiguration,
                "Upload payload must not be empty.");
        }

        if (content.Length > CloudSyncRules.MaxFileBytes)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.PayloadTooLarge,
                $"Upload payload exceeds the {CloudSyncRules.MaxFileBytes} byte limit.");
        }

        var linkBytes = await SendApiAsync(
            HttpMethod.Get,
            "upload-link/",
            StampFilenameCodec.GalleryDirectoryPath,
            content: null,
            cancellationToken).ConfigureAwait(false);

        var linkJson = Encoding.UTF8.GetString(linkBytes);
        var transferUri = ResolveAndValidateTransferUri(linkJson, "Upload");

        using var form = new MultipartFormDataContent();
        using var parentDirContent = new StringContent(StampFilenameCodec.GalleryDirectoryPath, Encoding.UTF8);
        using var replaceContent = new StringContent("0", Encoding.UTF8);
        using var fileContent = new ByteArrayContent(content);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        form.Add(parentDirContent, "parent_dir");
        form.Add(replaceContent, "replace");
        form.Add(fileContent, "file", validatedFileName);

        using var transferRequest = new HttpRequestMessage(HttpMethod.Post, transferUri)
        {
            Content = form
        };

        using var transferResponse = await SendWithNetworkMappingAsync(
            _transferClient,
            transferRequest,
            cancellationToken).ConfigureAwait(false);

        _ = await ReadValidatedResponseBytesAsync(transferResponse, cancellationToken).ConfigureAwait(false);
    }

    public async Task RenameFileAsync(
        string currentFilePath,
        string newFileName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureHttpsForWrite();

        var normalizedFilePath = ValidateGalleryChildFilePath(currentFilePath);
        var validatedNewName = StampFilenameCodec.ValidateRemoteFileName(newFileName);

        using var renameContent = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("operation", "rename"),
            new KeyValuePair<string, string>("newname", validatedNewName)
        ]);

        _ = await SendApiAsync(
            HttpMethod.Post,
            "file/",
            normalizedFilePath,
            renameContent,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureHttpsForWrite();

        var normalizedFilePath = ValidateGalleryChildFilePath(filePath);

        _ = await SendApiAsync(
            HttpMethod.Delete,
            "file/",
            normalizedFilePath,
            content: null,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<CloudReadResult> ReadBytesAsync(
        CloudResourceEntry entry,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.Kind != CloudResourceKind.File)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "Only file entries can be read as bytes.");
        }

        CloudSyncRules.ValidateSafeName(entry.Name);
        var normalizedFilePath = CloudSyncRules.NormalizeRepoFilePath(entry.Path);

        var linkBytes = await SendApiAsync(
            HttpMethod.Get,
            "download-link/",
            normalizedFilePath,
            content: null,
            cancellationToken).ConfigureAwait(false);

        var linkJson = Encoding.UTF8.GetString(linkBytes);
        var transferUri = ResolveAndValidateTransferUri(linkJson);

        using var transferRequest = new HttpRequestMessage(HttpMethod.Get, transferUri);
        using var transferResponse = await SendWithNetworkMappingAsync(
            _transferClient,
            transferRequest,
            cancellationToken).ConfigureAwait(false);

        var fileBytes = await ReadValidatedResponseBytesAsync(transferResponse, cancellationToken)
            .ConfigureAwait(false);

        var etag = transferResponse.Headers.ETag?.Tag;
        var modifiedUtc = transferResponse.Content.Headers.LastModified ?? entry.ModifiedUtc;
        var version = !string.IsNullOrWhiteSpace(entry.Version) ? entry.Version : etag;

        return new CloudReadResult(
            fileBytes,
            ETag: etag,
            Version: version,
            SizeBytes: fileBytes.LongLength,
            ModifiedUtc: modifiedUtc);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _apiClient.Dispose();
        _transferClient.Dispose();
    }

    internal async Task<byte[]> SendApiAsync(
        HttpMethod method,
        string operation,
        string repoPath,
        HttpContent? content,
        CancellationToken cancellationToken)
    {
        var normalizedOp = operation.EndsWith('/') ? operation : $"{operation}/";
        var requestUri = new Uri(
            _profile.ServerUri,
            $"api/v2.1/via-repo-token/{normalizedOp}?path={Uri.EscapeDataString(repoPath)}");

        using var request = new HttpRequestMessage(method, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _profile.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        if (content is not null)
        {
            request.Content = content;
        }

        using var response = await SendWithNetworkMappingAsync(_apiClient, request, cancellationToken)
            .ConfigureAwait(false);

        return await ReadValidatedResponseBytesAsync(response, cancellationToken).ConfigureAwait(false);
    }

    internal Uri ResolveAndValidateTransferUri(string rawJsonLink, string operationName = "Download")
    {
        string? rawLink;
        try
        {
            rawLink = JsonSerializer.Deserialize(rawJsonLink, SeafileApiJsonContext.Default.String);
        }
        catch (JsonException ex)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidLink,
                $"{operationName} link response was not a valid JSON string.",
                innerException: ex);
        }

        if (string.IsNullOrWhiteSpace(rawLink))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidLink,
                $"{operationName} link response was empty.");
        }

        if (!Uri.TryCreate(_profile.ServerUri, rawLink.Trim(), out var resolvedUri) || !resolvedUri.IsAbsoluteUri)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidLink,
                $"{operationName} link could not be resolved to an absolute URI.");
        }

        if (!string.IsNullOrEmpty(resolvedUri.UserInfo) ||
            !string.Equals(resolvedUri.Scheme, _profile.ServerUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(resolvedUri.Host, _profile.ServerUri.Host, StringComparison.OrdinalIgnoreCase) ||
            resolvedUri.Port != _profile.ServerUri.Port)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.CrossOriginRejected,
                $"{operationName} link failed same-origin validation.");
        }

        return resolvedUri;
    }

    private void EnsureHttpsForWrite()
    {
        if (!string.Equals(_profile.ServerUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidConfiguration,
                "Gallery write operations require HTTPS.");
        }
    }

    private static string ValidateGalleryChildFilePath(string? filePath)
    {
        var normalized = CloudSyncRules.NormalizeRepoFilePath(filePath);
        if (!normalized.StartsWith(StampFilenameCodec.GalleryDirectoryPath, StringComparison.Ordinal))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "File path must be inside /InkFlow/Gallery/v1/.");
        }

        var childName = normalized[StampFilenameCodec.GalleryDirectoryPath.Length..];
        if (childName.Length == 0 ||
            childName.Contains('/', StringComparison.Ordinal) ||
            !StampFilenameCodec.IsStampFileName(childName))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidName,
                "File path must reference a direct .stamp.json child of /InkFlow/Gallery/v1/.");
        }

        return normalized;
    }

    private static HttpClientHandler CreateDefaultHandler()
    {
        return new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        };
    }

    private static void ValidateProfile(SeafileConnectionProfile profile)
    {
        if (profile.ServerUri is null || !profile.ServerUri.IsAbsoluteUri)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidConfiguration,
                "Server URI must be an absolute URI.");
        }

        var isHttps = string.Equals(profile.ServerUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var isHttp = string.Equals(profile.ServerUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        if (!isHttps && !isHttp)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidConfiguration,
                "Server URI must use HTTP or HTTPS.");
        }

        if (string.IsNullOrWhiteSpace(profile.ServerUri.Host) ||
            !string.IsNullOrEmpty(profile.ServerUri.UserInfo) ||
            !string.IsNullOrEmpty(profile.ServerUri.Query) ||
            !string.IsNullOrEmpty(profile.ServerUri.Fragment))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidConfiguration,
                "Server URI contains disallowed components.");
        }

        if (string.IsNullOrWhiteSpace(profile.Token) ||
            profile.Token.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidConfiguration,
                "Authentication token is missing or invalid.");
        }
    }

    private static async Task<HttpResponseMessage> SendWithNetworkMappingAsync(
        HttpClient client,
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.NetworkOrTimeout,
                "Request timed out while communicating with Seafile server.",
                innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.NetworkOrTimeout,
                "Network error occurred while communicating with Seafile server.",
                statusCode: ex.StatusCode is { } status ? (int)status : null,
                innerException: ex);
        }
    }

    private static async Task<byte[]> ReadValidatedResponseBytesAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var statusCode = (int)response.StatusCode;

        if (statusCode is >= 300 and <= 399)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.RedirectRejected,
                $"HTTP redirect status {statusCode} was rejected.",
                statusCode);
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.Unauthorized,
                "Server rejected credentials (HTTP 401).",
                statusCode);
        }

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.Forbidden,
                "Server denied access to the requested resource (HTTP 403).",
                statusCode);
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.NotFound,
                "Requested resource was not found on server (HTTP 404).",
                statusCode);
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.UnexpectedHtmlResponse,
                "Server returned an unexpected HTML response.",
                statusCode);
        }

        if (response.Content.Headers.ContentLength is { } contentLength &&
            contentLength > CloudSyncRules.MaxFileBytes)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.PayloadTooLarge,
                $"Response payload exceeds the {CloudSyncRules.MaxFileBytes} byte limit.",
                statusCode);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidResponse,
                $"Server returned unexpected HTTP status {statusCode}.",
                statusCode);
        }

        byte[] bytes;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            bytes = await ReadBoundedStreamAsync(stream, CloudSyncRules.MaxFileBytes, statusCode, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (CloudResourceException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.NetworkOrTimeout,
                "Response stream timed out.",
                statusCode,
                ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.NetworkOrTimeout,
                "Failed while reading response stream from server.",
                statusCode,
                ex);
        }

        if (LooksLikeHtmlPayload(bytes))
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.UnexpectedHtmlResponse,
                "Server returned an unexpected HTML payload.",
                statusCode);
        }

        return bytes;
    }

    private static async Task<byte[]> ReadBoundedStreamAsync(
        Stream stream,
        int maxBytes,
        int statusCode,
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
                    $"Response payload exceeds the {maxBytes} byte limit.",
                    statusCode);
            }

            buffer.Write(chunk, 0, bytesRead);
        }

        return buffer.ToArray();
    }

    private static bool LooksLikeHtmlPayload(ReadOnlySpan<byte> payload)
    {
        if (payload.Length >= 3 &&
            payload[0] == 0xEF &&
            payload[1] == 0xBB &&
            payload[2] == 0xBF)
        {
            payload = payload[3..];
        }

        var index = 0;
        while (index < payload.Length &&
               payload[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            index++;
        }

        var trimmed = payload[index..];
        if (trimmed.IsEmpty)
        {
            return false;
        }

        return StartsWithAsciiIgnoreCase(trimmed, "<!DOCTYPE"u8) ||
               StartsWithAsciiIgnoreCase(trimmed, "<html"u8);
    }

    private static bool StartsWithAsciiIgnoreCase(ReadOnlySpan<byte> span, ReadOnlySpan<byte> asciiPrefix)
    {
        if (span.Length < asciiPrefix.Length)
        {
            return false;
        }

        for (var i = 0; i < asciiPrefix.Length; i++)
        {
            var left = span[i];
            var right = asciiPrefix[i];

            if (left is >= (byte)'A' and <= (byte)'Z')
            {
                left = (byte)(left + 32);
            }

            if (right is >= (byte)'A' and <= (byte)'Z')
            {
                right = (byte)(right + 32);
            }

            if (left != right)
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<CloudResourceEntry> ParseDirectoryListing(
        byte[] jsonBytes,
        string normalizedDirectoryPath,
        bool includeDirectories,
        Func<string, bool> fileNamePredicate)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(jsonBytes);
        }
        catch (JsonException ex)
        {
            throw new CloudResourceException(
                CloudResourceErrorKind.InvalidResponse,
                "Directory listing response was not valid JSON.",
                innerException: ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("dirent_list", out var direntList) ||
                direntList.ValueKind != JsonValueKind.Array)
            {
                throw new CloudResourceException(
                    CloudResourceErrorKind.InvalidResponse,
                    "Directory listing JSON is missing a valid 'dirent_list' array.");
            }

            var entries = new List<CloudResourceEntry>();

            foreach (var item in direntList.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (!item.TryGetProperty("name", out var nameElement) ||
                    nameElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var name = nameElement.GetString();
                if (!CloudSyncRules.IsSafeSegment(name))
                {
                    continue;
                }

                if (!item.TryGetProperty("type", out var typeElement) ||
                    typeElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var typeStr = typeElement.GetString();
                CloudResourceKind kind;
                if (string.Equals(typeStr, "dir", StringComparison.OrdinalIgnoreCase))
                {
                    if (!includeDirectories)
                    {
                        continue;
                    }

                    kind = CloudResourceKind.Directory;
                }
                else if (string.Equals(typeStr, "file", StringComparison.OrdinalIgnoreCase))
                {
                    if (!fileNamePredicate(name!))
                    {
                        continue;
                    }

                    kind = CloudResourceKind.File;
                }
                else
                {
                    continue;
                }

                var (modifiedUtc, mtimeVersion) = ParseModifiedTime(item);

                string? idVersion = null;
                if (item.TryGetProperty("id", out var idElement) &&
                    idElement.ValueKind == JsonValueKind.String)
                {
                    var idCandidate = idElement.GetString();
                    if (!string.IsNullOrWhiteSpace(idCandidate))
                    {
                        idVersion = idCandidate;
                    }
                }

                var version = idVersion ?? mtimeVersion;

                long? sizeBytes = null;
                if (kind == CloudResourceKind.File &&
                    item.TryGetProperty("size", out var sizeElement) &&
                    sizeElement.ValueKind == JsonValueKind.Number &&
                    sizeElement.TryGetInt64(out var parsedSize))
                {
                    sizeBytes = parsedSize;
                }

                var entryPath = CloudSyncRules.BuildChildEntryPath(normalizedDirectoryPath, name!);
                entries.Add(new CloudResourceEntry(
                    name!,
                    entryPath,
                    kind,
                    modifiedUtc,
                    version,
                    sizeBytes));
            }

            return CloudSyncRules.SortEntries(entries);
        }
    }

    private static (DateTimeOffset ModifiedUtc, string? FallbackVersion) ParseModifiedTime(JsonElement item)
    {
        if (!item.TryGetProperty("mtime", out var mtimeElement))
        {
            return (DateTimeOffset.UnixEpoch, null);
        }

        if (mtimeElement.ValueKind == JsonValueKind.Number)
        {
            if (mtimeElement.TryGetInt64(out var unixSeconds))
            {
                try
                {
                    return (
                        DateTimeOffset.FromUnixTimeSeconds(unixSeconds),
                        unixSeconds.ToString(CultureInfo.InvariantCulture));
                }
                catch (ArgumentOutOfRangeException)
                {
                    return (DateTimeOffset.UnixEpoch, mtimeElement.GetRawText());
                }
            }

            if (mtimeElement.TryGetDouble(out var unixSecondsDouble) && double.IsFinite(unixSecondsDouble))
            {
                try
                {
                    var millis = (long)Math.Round(unixSecondsDouble * 1000.0);
                    return (DateTimeOffset.FromUnixTimeMilliseconds(millis), mtimeElement.GetRawText());
                }
                catch (ArgumentOutOfRangeException)
                {
                    return (DateTimeOffset.UnixEpoch, mtimeElement.GetRawText());
                }
            }

            return (DateTimeOffset.UnixEpoch, mtimeElement.GetRawText());
        }

        if (mtimeElement.ValueKind == JsonValueKind.String)
        {
            var mtimeText = mtimeElement.GetString();
            if (DateTimeOffset.TryParse(
                    mtimeText,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsed))
            {
                return (parsed, string.IsNullOrWhiteSpace(mtimeText) ? null : mtimeText);
            }

            return (DateTimeOffset.UnixEpoch, string.IsNullOrWhiteSpace(mtimeText) ? null : mtimeText);
        }

        return (DateTimeOffset.UnixEpoch, null);
    }
}

[JsonSerializable(typeof(string))]
internal sealed partial class SeafileApiJsonContext : JsonSerializerContext
{
}
