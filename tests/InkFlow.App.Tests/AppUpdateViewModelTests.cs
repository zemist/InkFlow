using System.Windows;
using System.Windows.Controls;
using InkFlow.App.Tests.TestHelpers;
using InkFlow.App.ViewModels;
using InkFlow.App.Views;
using InkFlow.Core.Updates;
using InkFlow.Platform.Updates;
using InkFlow.Platform.Windowing;
using static InkFlow.App.Tests.TestHelpers.PresentationFixture;

namespace InkFlow.App.Tests;

public sealed class AppUpdateViewModelTests
{
    [Fact]
    public async Task CheckAndInstallInPlace_UpdatesStateAndRequestsRestart()
    {
        var release = new ReleaseUpdateInfo(
            new Version(1, 2, 0, 0),
            "v1.2.0",
            "InkFlow v1.2.0",
            "新增功能说明",
            new Uri("https://github.com/zemist/InkFlow/releases/tag/v1.2.0"),
            new Uri("https://github.com/zemist/InkFlow/releases/download/v1.2.0/InkFlow-win-x64.exe"),
            "InkFlow-win-x64.exe",
            73_400_320,
            DateTimeOffset.UtcNow);

        var fakeUpdater = new FakeAppUpdater(new Version(1, 1, 0, 0), supportsInPlace: true)
        {
            NextResult = new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, new Version(1, 1, 0, 0), release, "发现新版本 v1.2.0"),
            StagedPath = @"C:\temp\InkFlow-1.2.0.exe"
        };

        var vm = new AppUpdateViewModel(fakeUpdater);
        bool restartRequested = false;
        vm.RestartForUpdateRequested += (_, _) => restartRequested = true;

        Assert.Equal("v1.1.0", vm.CurrentVersionLabel);
        Assert.False(vm.HasUpdateAvailable);

        await vm.CheckForUpdatesAsync();
        Assert.True(vm.HasUpdateAvailable);
        Assert.True(vm.CanInstallInPlace);
        Assert.False(vm.ShowDevBuildHint);
        Assert.Equal("发现新版本 v1.2.0", vm.ReleaseVersionLabel);

        await vm.DownloadAndInstallAsync();
        Assert.Equal(@"C:\temp\InkFlow-1.2.0.exe", fakeUpdater.LaunchedStagedPath);
        Assert.True(restartRequested);
        Assert.Equal(100.0, vm.DownloadProgressPercent);
        Assert.False(vm.IsDownloading);

        // Late or out-of-order progress callbacks after completion must never regress progress or status.
        fakeUpdater.LastProgress?.Report(40.0);
        Assert.Equal(100.0, vm.DownloadProgressPercent);
        Assert.Contains("下载完成", vm.StatusText);
    }

    [Fact]
    public async Task DevBuild_ShowsBrowserFallbackInsteadOfInPlaceInstall()
    {
        var release = new ReleaseUpdateInfo(
            new Version(1, 2, 0, 0),
            "v1.2.0",
            "InkFlow v1.2.0",
            "测试说明",
            new Uri("https://github.com/zemist/InkFlow/releases/tag/v1.2.0"),
            new Uri("https://github.com/zemist/InkFlow/releases/download/v1.2.0/InkFlow-win-x64.exe"),
            "InkFlow-win-x64.exe",
            70_000_000,
            DateTimeOffset.UtcNow);

        var fakeUpdater = new FakeAppUpdater(new Version(1, 1, 0, 0), supportsInPlace: false)
        {
            NextResult = new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, new Version(1, 1, 0, 0), release, "发现新版本 v1.2.0")
        };

        var vm = new AppUpdateViewModel(fakeUpdater);
        await vm.CheckForUpdatesAsync();

        Assert.True(vm.HasUpdateAvailable);
        Assert.False(vm.CanInstallInPlace);
        Assert.True(vm.ShowDevBuildHint);

        vm.OpenReleasePage();
        Assert.Equal(release.ReleasePageUrl, fakeUpdater.OpenedPageUrl);
    }

    [Fact]
    public void MoreMenu_NavigatesToUpdateSubmenuAndShowsVersionLabel()
    {
        StaThreadRunner.Run(() =>
        {
            var fakeUpdater = new FakeAppUpdater(new Version(1, 1, 0, 0), supportsInPlace: true);
            var updateVm = new AppUpdateViewModel(fakeUpdater);
            var toolbar = new FloatingToolbarWindow(CreateViewModel(), new Win32OverlayWindowService(), updateVm);
            try
            {
                var openUpdateBtn = Assert.IsType<Button>(toolbar.FindName("MoreOpenUpdateButton"));
                var updatePanel = Assert.IsType<StackPanel>(toolbar.FindName("MoreUpdatePanel"));
                var rootPanel = Assert.IsType<StackPanel>(toolbar.FindName("MoreRootPanel"));
                var versionSummary = Assert.IsType<TextBlock>(toolbar.FindName("MoreUpdateVersionSummary"));

                Assert.Equal("v1.1.0", versionSummary.Text);
                Assert.Equal(Visibility.Collapsed, updatePanel.Visibility);

                openUpdateBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Collapsed, rootPanel.Visibility);
                Assert.Equal(Visibility.Visible, updatePanel.Visibility);
            }
            finally
            {
                toolbar.Close();
            }
        });
    }

    private sealed class FakeAppUpdater(Version currentVersion, bool supportsInPlace) : IAppUpdater
    {
        public Version CurrentVersion { get; } = currentVersion;
        public bool SupportsInPlaceUpdate { get; } = supportsInPlace;
        public UpdateCheckResult? NextResult { get; set; }
        public string StagedPath { get; set; } = string.Empty;
        public string? LaunchedStagedPath { get; private set; }
        public Uri? OpenedPageUrl { get; private set; }
        public IProgress<double>? LastProgress { get; private set; }

        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(NextResult ?? new UpdateCheckResult(UpdateCheckStatus.UpToDate, CurrentVersion, null, "已是最新"));

        public Task<string> DownloadUpdateAsync(ReleaseUpdateInfo release, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            LastProgress = progress;
            progress?.Report(50.0);
            progress?.Report(30.0); // Out-of-order regression attempt should be ignored
            progress?.Report(100.0);
            return Task.FromResult(StagedPath);
        }

        public void LaunchInPlaceUpdateScript(string stagedExecutablePath) => LaunchedStagedPath = stagedExecutablePath;
        public void OpenReleasePage(Uri releasePageUrl) => OpenedPageUrl = releasePageUrl;
        public void Dispose() { }
    }
}
