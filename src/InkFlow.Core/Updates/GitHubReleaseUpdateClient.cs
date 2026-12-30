using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InkFlow.Core.Updates;

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Failed
}

public sealed record ReleaseUpdateInfo(
    Version LatestVersion,
    string TagName,
    string ReleaseName,
    string ReleaseNotes,
    Uri ReleasePageUrl,
    Uri DownloadUrl,
    string AssetName,
    long AssetSizeBytes,
    DateTimeOffset? PublishedAt);

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    Version CurrentVersion,
    ReleaseUpdateInfo? Release,
    string Message);

public interface IAppUpdateClient : IDisposable
{
    Task<UpdateCheckResult> CheckLatestReleaseAsync(Version currentVersion, CancellationToken cancellationToken = default);
    Task DownloadAssetAsync(
        Uri downloadUrl,
        string destinationFilePath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Checks and downloads official InkFlow releases from a public GitHub repository
/// using strict HTTPS, GitHub host allowlisting across redirects, bounded sizes, and PE header validation.
/// </summary>
public sealed class GitHubReleaseUpdateClient : IAppUpdateClient
{
    public const string DefaultOwner = "zemist";
    public const string DefaultRepo = "InkFlow";
    public const long MaxDownloadBytes = 250L * 1024L * 1024L;
    public const long MinExecutableBytes = 100L * 1024L;
    private const int MaxRedirects = 5;

    private static readonly string[] AllowedHosts =
    [
        "api.github.com",
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com"
    ];

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly Uri _latestReleaseApiUri;
    private readonly long _minExecutableBytes;

    public GitHubReleaseUpdateClient(
        string owner = DefaultOwner,
        string repo = DefaultRepo,
        HttpMessageHandler? handler = null,
        bool disposeHandler = false,
        long minExecutableBytes = MinExecutableBytes)
    {
        if (string.IsNullOrWhiteSpace(owner))
        {
            throw new ArgumentException("Repository owner is required.", nameof(owner));
        }

        if (string.IsNullOrWhiteSpace(repo))
        {
            throw new ArgumentException("Repository name is required.", nameof(repo));
        }

        _latestReleaseApiUri = new Uri($"https://api.github.com/repos/{owner.Trim()}/{repo.Trim()}/releases/latest");
        _minExecutableBytes = Math.Max(2L, minExecutableBytes);

        if (handler is not null)
        {
            _httpClient = new HttpClient(handler, disposeHandler);
        }
        else
        {
            var sockets = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(10)
            };
            _httpClient = new HttpClient(sockets, disposeHandler: true);
        }

        _ownsHttpClient = true;
        _httpClient.Timeout = TimeSpan.FromSeconds(15);
    }

    public async Task<UpdateCheckResult> CheckLatestReleaseAsync(
        Version currentVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);
        var normalizedCurrent = NormalizeVersion(currentVersion);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _latestReleaseApiUri);
            request.Headers.UserAgent.ParseAdd($"InkFlow/{FormatVersion(normalizedCurrent)}");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.UpToDate,
                    normalizedCurrent,
                    null,
                    $"当前已是最新版本 (v{FormatVersion(normalizedCurrent)})");
            }

            if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == (HttpStatusCode)429)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Failed,
                    normalizedCurrent,
                    null,
                    "GitHub 请求过于频繁，请稍后再试");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Failed,
                    normalizedCurrent,
                    null,
                    $"检查更新失败（HTTP {(int)response.StatusCode}）");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var payload = JsonSerializer.Deserialize(json, GitHubReleaseJsonContext.Default.GitHubReleaseDto);
            if (payload is null || payload.Draft || payload.Prerelease)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.UpToDate,
                    normalizedCurrent,
                    null,
                    $"当前已是最新版本 (v{FormatVersion(normalizedCurrent)})");
            }

            if (!TryParseTagVersion(payload.TagName, out var latestVersion))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Failed,
                    normalizedCurrent,
                    null,
                    "无法识别远端版本号格式");
            }

            if (latestVersion <= normalizedCurrent)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.UpToDate,
                    normalizedCurrent,
                    null,
                    $"当前已是最新版本 (v{FormatVersion(normalizedCurrent)})");
            }

            var asset = SelectPortableExecutableAsset(payload.Assets);
            if (asset is null ||
                !TryValidateGitHubHttpsUri(asset.BrowserDownloadUrl, out var downloadUri) ||
                !TryValidateGitHubHttpsUri(payload.HtmlUrl, out var releasePageUri))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Failed,
                    normalizedCurrent,
                    null,
                    "发现新版本，但未找到合法的 Windows 单文件安装包");
            }

            var info = new ReleaseUpdateInfo(
                LatestVersion: latestVersion,
                TagName: payload.TagName!.Trim(),
                ReleaseName: string.IsNullOrWhiteSpace(payload.Name) ? payload.TagName!.Trim() : payload.Name.Trim(),
                ReleaseNotes: (payload.Body ?? string.Empty).Trim(),
                ReleasePageUrl: releasePageUri,
                DownloadUrl: downloadUri,
                AssetName: asset.Name!.Trim(),
                AssetSizeBytes: Math.Max(0, asset.Size),
                PublishedAt: payload.PublishedAt);

            return new UpdateCheckResult(
                UpdateCheckStatus.UpdateAvailable,
                normalizedCurrent,
                info,
                $"发现新版本 {info.TagName}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                normalizedCurrent,
                null,
                "连接 GitHub 超时，请检查网络后重试");
        }
        catch (HttpRequestException)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                normalizedCurrent,
                null,
                "无法连接 GitHub，请检查网络连接");
        }
        catch (JsonException)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                normalizedCurrent,
                null,
                "GitHub 返回的数据格式异常");
        }
    }

    public async Task DownloadAssetAsync(
        Uri downloadUrl,
        string destinationFilePath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(downloadUrl);
        if (string.IsNullOrWhiteSpace(destinationFilePath))
        {
            throw new ArgumentException("Destination file path is required.", nameof(destinationFilePath));
        }

        if (!IsAllowedGitHubHttpsUri(downloadUrl))
        {
            throw new InvalidOperationException("更新下载地址未通过 HTTPS 或 GitHub 域名白名单校验。");
        }

        var directory = Path.GetDirectoryName(destinationFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = destinationFilePath + ".part";
        try
        {
            using var response = await SendWithValidatedRedirectsAsync(downloadUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"下载更新失败（HTTP {(int)response.StatusCode}）。");
            }

            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > MaxDownloadBytes)
            {
                throw new InvalidOperationException("更新文件体积超出安全上限。");
            }

            await using var networkStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                bool checkedHeader = false;

                while (true)
                {
                    int read = await networkStream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    if (!checkedHeader)
                    {
                        if (read < 2 || buffer[0] != (byte)'M' || buffer[1] != (byte)'Z')
                        {
                            throw new InvalidOperationException("下载的文件不是有效的 Windows 可执行程序。");
                        }

                        checkedHeader = true;
                    }

                    totalRead += read;
                    if (totalRead > MaxDownloadBytes)
                    {
                        throw new InvalidOperationException("更新文件体积超出安全上限。");
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

                    if (contentLength is > 0)
                    {
                        progress?.Report(Math.Clamp(totalRead * 100.0 / contentLength.Value, 0.0, 100.0));
                    }
                }

                if (totalRead < _minExecutableBytes)
                {
                    throw new InvalidOperationException("下载的更新文件不完整，已取消替换。");
                }
            }

            File.Move(tempPath, destinationFilePath, overwrite: true);
            progress?.Report(100.0);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private async Task<HttpResponseMessage> SendWithValidatedRedirectsAsync(Uri initialUri, CancellationToken cancellationToken)
    {
        Uri currentUri = initialUri;

        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!IsAllowedGitHubHttpsUri(currentUri))
            {
                throw new InvalidOperationException("更新下载跳转地址未通过安全校验。");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.UserAgent.ParseAdd("InkFlow-Updater");

            var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            if (IsRedirectStatusCode(response.StatusCode))
            {
                var location = response.Headers.Location;
                response.Dispose();

                if (location is null)
                {
                    throw new InvalidOperationException("更新下载重定向缺少目标地址。");
                }

                currentUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                continue;
            }

            return response;
        }

        throw new InvalidOperationException("更新下载跳转次数过多。");
    }

    public static bool TryParseTagVersion(string? tagName, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return false;
        }

        var trimmed = tagName.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        // Reject pre-release suffixes such as 1.2.0-beta.1
        if (trimmed.Contains('-') || trimmed.Contains('+'))
        {
            return false;
        }

        if (!Version.TryParse(trimmed, out var parsed))
        {
            return false;
        }

        version = NormalizeVersion(parsed);
        return true;
    }

    public static Version NormalizeVersion(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new Version(
            Math.Max(0, version.Major),
            Math.Max(0, version.Minor),
            version.Build >= 0 ? version.Build : 0,
            version.Revision >= 0 ? version.Revision : 0);
    }

    public static string FormatVersion(Version version)
    {
        var normalized = NormalizeVersion(version);
        return normalized.Revision > 0
            ? $"{normalized.Major}.{normalized.Minor}.{normalized.Build}.{normalized.Revision}"
            : $"{normalized.Major}.{normalized.Minor}.{normalized.Build}";
    }

    public static bool TryValidateGitHubHttpsUri(string? rawUrl, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(rawUrl) || !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!IsAllowedGitHubHttpsUri(parsed))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool IsAllowedGitHubHttpsUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        string host = uri.Host;
        foreach (var allowed in AllowedHosts)
        {
            if (string.Equals(host, allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static GitHubAssetDto? SelectPortableExecutableAsset(IReadOnlyList<GitHubAssetDto>? assets)
    {
        if (assets is null || assets.Count == 0)
        {
            return null;
        }

        foreach (var asset in assets)
        {
            if (string.Equals(asset.Name, "InkFlow-win-x64.exe", StringComparison.OrdinalIgnoreCase))
            {
                return asset;
            }
        }

        foreach (var asset in assets)
        {
            if (!string.IsNullOrWhiteSpace(asset.Name) &&
                asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                asset.Name.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
            {
                return asset;
            }
        }

        return null;
    }

    private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}

internal sealed class GitHubReleaseDto
{
    [JsonPropertyName("tag_name")]
    public string? TagName { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; set; }

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [JsonPropertyName("assets")]
    public List<GitHubAssetDto>? Assets { get; set; }
}

internal sealed class GitHubAssetDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("browser_download_url")]
    public string? BrowserDownloadUrl { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(GitHubReleaseDto))]
internal sealed partial class GitHubReleaseJsonContext : JsonSerializerContext;
