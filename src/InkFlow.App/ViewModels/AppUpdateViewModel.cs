using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkFlow.Core.Updates;
using InkFlow.Platform.Updates;

namespace InkFlow.App.ViewModels;

public sealed partial class AppUpdateViewModel : ObservableObject
{
    private readonly IAppUpdater _updater;
    private readonly SynchronizationContext? _syncContext;

    public AppUpdateViewModel(IAppUpdater updater)
    {
        _updater = updater ?? throw new ArgumentNullException(nameof(updater));
        _syncContext = SynchronizationContext.Current;
        CurrentVersionLabel = $"v{GitHubReleaseUpdateClient.FormatVersion(_updater.CurrentVersion)}";
        StatusText = "点击下方按钮手动检查 GitHub 最新版本";
    }

    public event EventHandler? RestartForUpdateRequested;

    public string CurrentVersionLabel { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallCommand))]
    private bool _isChecking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallCommand))]
    private bool _isDownloading;

    [ObservableProperty]
    private double _downloadProgressPercent;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdateAvailable))]
    [NotifyPropertyChangedFor(nameof(CanInstallInPlace))]
    [NotifyPropertyChangedFor(nameof(ReleaseVersionLabel))]
    [NotifyPropertyChangedFor(nameof(ReleaseSizeLabel))]
    [NotifyPropertyChangedFor(nameof(ReleaseNotesPreview))]
    [NotifyPropertyChangedFor(nameof(ShowDevBuildHint))]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenReleasePageCommand))]
    private ReleaseUpdateInfo? _availableRelease;

    public bool IsBusy => IsChecking || IsDownloading;
    public bool HasUpdateAvailable => AvailableRelease is not null;
    public bool CanInstallInPlace => AvailableRelease is not null && _updater.SupportsInPlaceUpdate;
    public bool ShowDevBuildHint => AvailableRelease is not null && !_updater.SupportsInPlaceUpdate;

    public string ReleaseVersionLabel => AvailableRelease is { } r ? $"发现新版本 {r.TagName}" : string.Empty;

    public string ReleaseSizeLabel => AvailableRelease is { AssetSizeBytes: > 0 } r
        ? $"单文件体积：{r.AssetSizeBytes / (1024.0 * 1024.0):F1} MB"
        : string.Empty;

    public string ReleaseNotesPreview
    {
        get
        {
            if (AvailableRelease is null || string.IsNullOrWhiteSpace(AvailableRelease.ReleaseNotes))
            {
                return "包含最新功能优化与问题修复。";
            }

            var text = AvailableRelease.ReleaseNotes.Trim();
            return text.Length <= 360 ? text : text[..360] + "…";
        }
    }

    private bool CanCheckForUpdates() => !IsBusy;
    private bool CanDownloadAndInstall() => !IsBusy && CanInstallInPlace;
    private bool CanOpenReleasePage() => AvailableRelease is not null;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    public async Task CheckForUpdatesAsync()
    {
        IsChecking = true;
        DownloadProgressPercent = 0;
        StatusText = "正在连接 GitHub 检查最新版本…";

        try
        {
            var result = await _updater.CheckForUpdatesAsync().ConfigureAwait(false);
            PostToUi(() =>
            {
                AvailableRelease = result.Status == UpdateCheckStatus.UpdateAvailable ? result.Release : null;
                StatusText = result.Message;
            });
        }
        catch (Exception ex)
        {
            PostToUi(() =>
            {
                AvailableRelease = null;
                StatusText = $"检查更新失败：{ex.Message}";
            });
        }
        finally
        {
            PostToUi(() => IsChecking = false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanDownloadAndInstall))]
    public async Task DownloadAndInstallAsync()
    {
        var release = AvailableRelease;
        if (release is null || !_updater.SupportsInPlaceUpdate)
        {
            return;
        }

        IsDownloading = true;
        DownloadProgressPercent = 0;
        StatusText = $"正在下载 {release.TagName}…";

        var progress = new DirectProgress(percent =>
        {
            PostToUi(() =>
            {
                if (!IsDownloading)
                {
                    return;
                }

                double monotonic = Math.Clamp(percent, DownloadProgressPercent, 100.0);
                DownloadProgressPercent = monotonic;
                StatusText = $"正在下载 {release.TagName}（{monotonic:F0}%）…";
            });
        });

        try
        {
            string stagedPath = await _updater.DownloadUpdateAsync(release, progress).ConfigureAwait(false);
            PostToUi(() =>
            {
                DownloadProgressPercent = 100;
                IsDownloading = false;
                StatusText = "下载完成，正在准备替换并重启 InkFlow…";
                _updater.LaunchInPlaceUpdateScript(stagedPath);
                RestartForUpdateRequested?.Invoke(this, EventArgs.Empty);
            });
        }
        catch (Exception ex)
        {
            PostToUi(() =>
            {
                StatusText = $"下载更新失败：{ex.Message}";
            });
        }
        finally
        {
            PostToUi(() => IsDownloading = false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenReleasePage))]
    public void OpenReleasePage()
    {
        if (AvailableRelease is not { } release)
        {
            return;
        }

        try
        {
            _updater.OpenReleasePage(release.ReleasePageUrl);
            StatusText = "已在浏览器中打开 GitHub 发布页";
        }
        catch (Exception ex)
        {
            StatusText = $"无法打开发布页：{ex.Message}";
        }
    }

    private void PostToUi(Action action)
    {
        if (_syncContext is null || SynchronizationContext.Current == _syncContext)
        {
            action();
            return;
        }

        _syncContext.Post(_ => action(), null);
    }

    private sealed class DirectProgress(Action<double> onReport) : IProgress<double>
    {
        public void Report(double value) => onReport(value);
    }
}
