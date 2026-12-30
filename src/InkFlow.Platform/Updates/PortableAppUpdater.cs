using System.Diagnostics;
using System.Text;
using InkFlow.Core.Updates;

namespace InkFlow.Platform.Updates;

public interface IAppUpdater : IDisposable
{
    Version CurrentVersion { get; }
    bool SupportsInPlaceUpdate { get; }

    Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default);
    Task<string> DownloadUpdateAsync(
        ReleaseUpdateInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
    void LaunchInPlaceUpdateScript(string stagedExecutablePath);
    void OpenReleasePage(Uri releasePageUrl);
}

/// <summary>
/// Manages manual update checking, staged executable downloading, and safe in-place replacement
/// for portable single-file InkFlow.exe builds on Windows.
/// </summary>
public sealed class PortableAppUpdater : IAppUpdater
{
    private readonly IAppUpdateClient _client;
    private readonly string _updatesDirectory;
    private readonly string? _currentExecutablePath;
    private readonly int _currentProcessId;

    public PortableAppUpdater(
        Version currentVersion,
        IAppUpdateClient? client = null,
        string? updatesDirectory = null,
        string? currentExecutablePath = null,
        int? currentProcessId = null)
    {
        CurrentVersion = GitHubReleaseUpdateClient.NormalizeVersion(currentVersion ?? throw new ArgumentNullException(nameof(currentVersion)));
        _client = client ?? new GitHubReleaseUpdateClient();
        _updatesDirectory = string.IsNullOrWhiteSpace(updatesDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "InkFlow",
                "Updates")
            : updatesDirectory;
        _currentExecutablePath = currentExecutablePath ?? Environment.ProcessPath;
        _currentProcessId = currentProcessId ?? Environment.ProcessId;
    }

    public Version CurrentVersion { get; }

    public bool SupportsInPlaceUpdate => IsSingleFilePortableExecutable(_currentExecutablePath);

    public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default) =>
        _client.CheckLatestReleaseAsync(CurrentVersion, cancellationToken);

    public async Task<string> DownloadUpdateAsync(
        ReleaseUpdateInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        Directory.CreateDirectory(_updatesDirectory);
        string safeVersion = GitHubReleaseUpdateClient.FormatVersion(release.LatestVersion);
        string stagedPath = Path.Combine(_updatesDirectory, $"InkFlow-{safeVersion}.exe");

        await _client.DownloadAssetAsync(release.DownloadUrl, stagedPath, progress, cancellationToken).ConfigureAwait(false);
        return stagedPath;
    }

    public void LaunchInPlaceUpdateScript(string stagedExecutablePath)
    {
        if (!SupportsInPlaceUpdate || string.IsNullOrWhiteSpace(_currentExecutablePath))
        {
            throw new InvalidOperationException("当前不是便携单文件版，无法自动原地替换，请前往浏览器下载页面更新。");
        }

        if (string.IsNullOrWhiteSpace(stagedExecutablePath) || !File.Exists(stagedExecutablePath))
        {
            throw new FileNotFoundException("找不到已下载的更新文件。", stagedExecutablePath);
        }

        string scriptPath = WriteInPlaceUpdateScript(stagedExecutablePath, _currentExecutablePath, _currentProcessId);

        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };

        _ = Process.Start(startInfo);
    }

    public void OpenReleasePage(Uri releasePageUrl)
    {
        ArgumentNullException.ThrowIfNull(releasePageUrl);
        if (!GitHubReleaseUpdateClient.IsAllowedGitHubHttpsUri(releasePageUrl))
        {
            throw new InvalidOperationException("发布页链接未通过 GitHub HTTPS 安全校验。");
        }

        _ = Process.Start(new ProcessStartInfo
        {
            FileName = releasePageUrl.AbsoluteUri,
            UseShellExecute = true
        });
    }

    public string WriteInPlaceUpdateScript(string stagedExecutablePath, string targetExecutablePath, int processId)
    {
        Directory.CreateDirectory(_updatesDirectory);
        string scriptPath = Path.Combine(_updatesDirectory, "apply-update.ps1");
        string backupPath = targetExecutablePath + ".bak";

        static string EscapePsSingleQuoted(string value) => value.Replace("'", "''", StringComparison.Ordinal);

        var script = new StringBuilder();
        script.AppendLine("$ErrorActionPreference = 'Stop'");
        script.AppendLine($"$targetPid = {processId}");
        script.AppendLine($"$staged = '{EscapePsSingleQuoted(stagedExecutablePath)}'");
        script.AppendLine($"$target = '{EscapePsSingleQuoted(targetExecutablePath)}'");
        script.AppendLine($"$backup = '{EscapePsSingleQuoted(backupPath)}'");
        script.AppendLine("for ($i = 0; $i -lt 120; $i++) {");
        script.AppendLine("  if (-not (Get-Process -Id $targetPid -ErrorAction SilentlyContinue)) { break }");
        script.AppendLine("  Start-Sleep -Milliseconds 250");
        script.AppendLine("}");
        script.AppendLine("Start-Sleep -Milliseconds 300");
        script.AppendLine("if (-not (Test-Path -LiteralPath $staged)) { exit 1 }");
        script.AppendLine("try {");
        script.AppendLine("  if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Force -ErrorAction SilentlyContinue }");
        script.AppendLine("  if (Test-Path -LiteralPath $target) { Move-Item -LiteralPath $target -Destination $backup -Force }");
        script.AppendLine("  Move-Item -LiteralPath $staged -Destination $target -Force");
        script.AppendLine("  Start-Process -FilePath $target");
        script.AppendLine("  Start-Sleep -Milliseconds 800");
        script.AppendLine("  if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Force -ErrorAction SilentlyContinue }");
        script.AppendLine("} catch {");
        script.AppendLine("  if ((-not (Test-Path -LiteralPath $target)) -and (Test-Path -LiteralPath $backup)) {");
        script.AppendLine("    Move-Item -LiteralPath $backup -Destination $target -Force -ErrorAction SilentlyContinue");
        script.AppendLine("  }");
        script.AppendLine("  exit 1");
        script.AppendLine("}");

        File.WriteAllText(scriptPath, script.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return scriptPath;
    }

    public static bool IsSingleFilePortableExecutable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) ||
            !executablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(executablePath))
        {
            return false;
        }

        string fileName = Path.GetFileName(executablePath);
        if (string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? directory = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        // In multi-file development builds (bin\Release), InkFlow.dll sits alongside the apphost exe.
        string companionDll = Path.Combine(directory, Path.GetFileNameWithoutExtension(executablePath) + ".dll");
        return !File.Exists(companionDll);
    }

    public void Dispose()
    {
        _client.Dispose();
    }
}
