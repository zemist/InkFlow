using System.Windows.Threading;
using InkFlow.App.Tests.TestHelpers;
using InkFlow.App.ViewModels;
using InkFlow.Core.Models;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;

namespace InkFlow.App.Tests;

public sealed class StampGalleryViewModelTests
{
    [Fact]
    public Task DisconnectedLocalOnlyMode_FormatsStatusAndRendersLocalStampsWithoutPendingBadges()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var emptySnapshot = new GallerySyncSnapshot(
                Items: [],
                IsConnected: false,
                IsHttpsConnected: false,
                RemoteCount: 0,
                PendingCount: 0,
                StatusText: "未连接 Seafile（仅本机）",
                HasError: false);

            var syncService = new FakeGallerySyncService(emptySnapshot);
            var sessionService = new FakeSeafileSessionService();

            using var vm = new StampGalleryViewModel(syncService, sessionService);

            Assert.False(vm.IsConnected);
            Assert.False(vm.IsHttpsConnected);
            Assert.False(vm.HasError);
            Assert.Equal("未连接 Seafile（仅本机）", vm.StatusText);
            Assert.Empty(vm.Items);

            var stamp1 = CreateStamp("本机滑块");
            var stamp2 = CreateStamp("本机斜坡");
            var localSnapshot = new GallerySyncSnapshot(
                Items:
                [
                    CreateGalleryItem(stamp1, StampSyncState.LocalOnly),
                    CreateGalleryItem(stamp2, StampSyncState.LocalOnly)
                ],
                IsConnected: false,
                IsHttpsConnected: false,
                RemoteCount: 0,
                PendingCount: 0,
                StatusText: "未连接 Seafile（仅本机）",
                HasError: false);

            syncService.EmitSnapshot(localSnapshot);
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.False(vm.IsConnected);
            Assert.False(vm.IsHttpsConnected);
            Assert.Equal("未连接 Seafile（仅本机 · 2 个）", vm.StatusText);
            Assert.Equal(2, vm.Items.Count);
            Assert.All(vm.Items, itemVm =>
            {
                Assert.False(itemVm.ShowPendingBadge);
                Assert.False(itemVm.IsConflict);
                Assert.False(itemVm.CanRetrySync);
                Assert.Equal(string.Empty, itemVm.BadgeText);
                Assert.Equal(itemVm.Title, itemVm.ToolTipText);
            });
        });
    }

    [Fact]
    public Task NonHttpsHttpSessionMode_ShowsHttpsRequiredNoticeAndDisablesRetrySync()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var localStamp = CreateStamp("内网图案");
            var httpSnapshot = new GallerySyncSnapshot(
                Items: [CreateGalleryItem(localStamp, StampSyncState.PendingSync, errorDetail: "需要 HTTPS")],
                IsConnected: true,
                IsHttpsConnected: false,
                RemoteCount: 0,
                PendingCount: 0,
                StatusText: "需要 HTTPS 连接才可同步图案库（当前仅本机）",
                HasError: false);

            var syncService = new FakeGallerySyncService(httpSnapshot);
            var sessionService = new FakeSeafileSessionService
            {
                CurrentProfile = SeafileConnectionProfile.Create("http://intranet.example.local/", "http-token", allowHttp: true)
            };

            using var vm = new StampGalleryViewModel(syncService, sessionService);

            Assert.True(vm.IsConnected);
            Assert.False(vm.IsHttpsConnected);
            Assert.Equal("需要 HTTPS 连接才可同步图案库（当前仅本机）", vm.StatusText);

            var item = Assert.Single(vm.Items);
            Assert.True(item.ShowPendingBadge);
            Assert.False(item.CanRetrySync);
        });
    }

    [Fact]
    public Task ConnectedHttpsMode_RefreshOnPanelOpenedAutoRestoresOnce_AndExposesBadgesAndStatus()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var refreshGate = new TaskCompletionSource<GallerySyncSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            var initialSnapshot = new GallerySyncSnapshot(
                Items: [],
                IsConnected: false,
                IsHttpsConnected: false,
                RemoteCount: 0,
                PendingCount: 0,
                StatusText: string.Empty,
                HasError: false);

            var syncService = new FakeGallerySyncService(initialSnapshot)
            {
                OnRefreshAsync = _ => refreshGate.Task
            };
            var sessionService = new FakeSeafileSessionService();

            var httpsProfile = SeafileConnectionProfile.Create("https://cloud.example.edu/", "https-token");
            sessionService.OnTryRestoreFromStoreAsync = _ =>
            {
                sessionService.CurrentProfile = httpsProfile;
                return Task.FromResult(true);
            };

            using var vm = new StampGalleryViewModel(syncService, sessionService);

            var openTask = vm.RefreshOnPanelOpenedAsync();
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.True(vm.IsBusy);
            Assert.Equal(1, sessionService.TryRestoreCallCount);
            Assert.Equal(1, syncService.RefreshCallCount);

            var syncedStamp = CreateStamp("云端已同步");
            var pendingStamp = CreateStamp("待上传图案");
            var failedStamp = CreateStamp("失败图案");
            var conflictStamp = CreateStamp("冲突图案");

            refreshGate.SetResult(new GallerySyncSnapshot(
                Items:
                [
                    CreateGalleryItem(syncedStamp, StampSyncState.Synced, remoteFileName: $"{syncedStamp.Id:N}~云端已同步.stamp.json"),
                    CreateGalleryItem(pendingStamp, StampSyncState.PendingSync, pendingFileName: $"{pendingStamp.Id:N}~待上传图案.stamp.json"),
                    CreateGalleryItem(failedStamp, StampSyncState.SyncFailed, pendingFileName: $"{failedStamp.Id:N}~失败图案.stamp.json", errorDetail: "请求超时"),
                    CreateGalleryItem(conflictStamp, StampSyncState.Conflict, pendingFileName: $"{conflictStamp.Id:N}~冲突图案.stamp.json", errorDetail: "远端内容已变更")
                ],
                IsConnected: true,
                IsHttpsConnected: true,
                RemoteCount: 1,
                PendingCount: 3,
                StatusText: string.Empty,
                HasError: false));

            await openTask;

            Assert.False(vm.IsBusy);
            Assert.True(vm.IsConnected);
            Assert.True(vm.IsHttpsConnected);
            Assert.False(vm.HasError);
            Assert.Equal("云端 1 个 · 待同步 3 个", vm.StatusText);
            Assert.Equal(4, vm.Items.Count);

            var syncedVm = Assert.Single(vm.Items, i => i.Stamp.Id == syncedStamp.Id);
            Assert.False(syncedVm.ShowPendingBadge);
            Assert.False(syncedVm.IsConflict);
            Assert.False(syncedVm.CanRetrySync);
            Assert.Equal(string.Empty, syncedVm.BadgeText);

            var pendingVm = Assert.Single(vm.Items, i => i.Stamp.Id == pendingStamp.Id);
            Assert.True(pendingVm.ShowPendingBadge);
            Assert.False(pendingVm.IsConflict);
            Assert.True(pendingVm.CanRetrySync);
            Assert.Equal("待同步", pendingVm.BadgeText);

            var failedVm = Assert.Single(vm.Items, i => i.Stamp.Id == failedStamp.Id);
            Assert.True(failedVm.ShowPendingBadge);
            Assert.False(failedVm.IsConflict);
            Assert.True(failedVm.CanRetrySync);
            Assert.Equal("待同步", failedVm.BadgeText);
            Assert.Contains("请求超时", failedVm.ToolTipText, StringComparison.Ordinal);

            var conflictVm = Assert.Single(vm.Items, i => i.Stamp.Id == conflictStamp.Id);
            Assert.True(conflictVm.ShowPendingBadge);
            Assert.True(conflictVm.IsConflict);
            Assert.True(conflictVm.CanRetrySync);
            Assert.Equal("冲突", conflictVm.BadgeText);
            Assert.Contains("远端内容已变更", conflictVm.ToolTipText, StringComparison.Ordinal);

            // Second panel open must NOT re-attempt auto-restore.
            syncService.OnRefreshAsync = _ => Task.FromResult(new GallerySyncSnapshot(
                Items: [CreateGalleryItem(syncedStamp, StampSyncState.Synced, remoteFileName: $"{syncedStamp.Id:N}~云端已同步.stamp.json")],
                IsConnected: true,
                IsHttpsConnected: true,
                RemoteCount: 1,
                PendingCount: 0,
                StatusText: string.Empty,
                HasError: false));

            await vm.RefreshOnPanelOpenedAsync();
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.Equal(1, sessionService.TryRestoreCallCount);
            Assert.Equal(2, syncService.RefreshCallCount);
            Assert.Equal("云端 1 个", vm.StatusText);
        });
    }

    [Fact]
    public Task RefreshOnPanelOpenedAsync_WhenAutoRestoreFailsOnce_DoesNotRetryRestoreOnSubsequentOpens()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var initialSnapshot = new GallerySyncSnapshot(
                Items: [],
                IsConnected: false,
                IsHttpsConnected: false,
                RemoteCount: 0,
                PendingCount: 0,
                StatusText: "未连接 Seafile（仅本机）",
                HasError: false);

            var syncService = new FakeGallerySyncService(initialSnapshot);
            var sessionService = new FakeSeafileSessionService
            {
                OnTryRestoreFromStoreAsync = _ => Task.FromResult(false)
            };

            using var vm = new StampGalleryViewModel(syncService, sessionService);

            await vm.RefreshOnPanelOpenedAsync();
            await vm.RefreshOnPanelOpenedAsync();

            Assert.True(sessionService.HasAttemptedAutoRestore);
            Assert.Equal(1, sessionService.TryRestoreCallCount);
            Assert.Equal(2, syncService.RefreshCallCount);
        });
    }

    [Fact]
    public Task OperationsAndCommands_PropagateResultsAndMarshalBackgroundStateChanges()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var initialStamp = CreateStamp("初始电路");
            var initialItem = CreateGalleryItem(initialStamp, StampSyncState.SyncFailed, pendingFileName: $"{initialStamp.Id:N}~初始电路.stamp.json");
            var initialSnapshot = new GallerySyncSnapshot(
                Items: [initialItem],
                IsConnected: true,
                IsHttpsConnected: true,
                RemoteCount: 0,
                PendingCount: 1,
                StatusText: string.Empty,
                HasError: false);

            var syncService = new FakeGallerySyncService(initialSnapshot);
            var sessionService = new FakeSeafileSessionService
            {
                CurrentProfile = SeafileConnectionProfile.Create("https://cloud.example.edu/", "https-token")
            };

            using var vm = new StampGalleryViewModel(syncService, sessionService);

            // 1) SaveStampAsync propagates SyncOperationResult and updates snapshot.
            var savedStamp = CreateStamp("新建线圈");
            var savedItem = CreateGalleryItem(savedStamp, StampSyncState.Synced, remoteFileName: $"{savedStamp.Id:N}~新建线圈.stamp.json");
            syncService.OnSaveStampAsync = (title, _, _) =>
            {
                var updated = new GallerySyncSnapshot(
                    Items: [initialItem, savedItem],
                    IsConnected: true,
                    IsHttpsConnected: true,
                    RemoteCount: 1,
                    PendingCount: 1,
                    StatusText: string.Empty,
                    HasError: false);
                syncService.EmitSnapshot(updated);
                return Task.FromResult(new SyncOperationResult(SyncOperationStatus.Succeeded, "已保存并同步", savedItem));
            };

            var saveResult = await vm.SaveStampAsync("新建线圈", CreateSampleStrokes());
            await Dispatcher.Yield(DispatcherPriority.Background);
            Assert.Equal(SyncOperationStatus.Succeeded, saveResult.Status);
            Assert.Equal("已保存并同步", saveResult.Message);
            Assert.Equal(2, vm.Items.Count);
            Assert.Equal("云端 1 个 · 待同步 1 个", vm.StatusText);

            // 2) RenameStampAsync propagates Conflict cleanly without losing item state.
            syncService.OnRenameStampAsync = (_, _, _) =>
                Task.FromResult(new SyncOperationResult(SyncOperationStatus.Conflict, "图案已被其他设备修改，已刷新列表"));

            var savedVm = Assert.Single(vm.Items, i => i.Stamp.Id == savedStamp.Id);
            var renameConflict = await vm.RenameStampAsync(savedVm, "改名失败");
            Assert.Equal(SyncOperationStatus.Conflict, renameConflict.Status);
            Assert.Contains("已被其他设备修改", renameConflict.Message, StringComparison.Ordinal);

            // 3) RetrySyncCommand delegates to RetryPendingAsync and updates snapshot (null is safely ignored).
            await vm.RetrySyncCommand.ExecuteAsync(null);
            Assert.Equal(0, syncService.RetryCallCount);

            syncService.OnRetryPendingAsync = (item, _) =>
            {
                var reconciled = item with
                {
                    RemoteFileName = $"{item.StampId:N}~{item.Title}.stamp.json",
                    RemotePath = $"/InkFlow/Gallery/v1/{item.StampId:N}~{item.Title}.stamp.json",
                    PendingFileName = null,
                    SyncState = StampSyncState.Synced
                };
                var updated = new GallerySyncSnapshot(
                    Items: [reconciled, savedItem],
                    IsConnected: true,
                    IsHttpsConnected: true,
                    RemoteCount: 2,
                    PendingCount: 0,
                    StatusText: string.Empty,
                    HasError: false);
                syncService.EmitSnapshot(updated);
                return Task.FromResult(new SyncOperationResult(SyncOperationStatus.Succeeded, "已同步", reconciled));
            };

            var pendingVm = Assert.Single(vm.Items, i => i.Stamp.Id == initialStamp.Id);
            await vm.RetrySyncCommand.ExecuteAsync(pendingVm);
            await Dispatcher.Yield(DispatcherPriority.Background);
            Assert.Equal(1, syncService.RetryCallCount);
            Assert.Equal("云端 2 个", vm.StatusText);
            Assert.All(vm.Items, i => Assert.False(i.ShowPendingBadge));

            // 4) DeleteStampAsync removes item and propagates result.
            syncService.OnDeleteStampAsync = (item, _) =>
            {
                var updated = new GallerySyncSnapshot(
                    Items: [savedItem],
                    IsConnected: true,
                    IsHttpsConnected: true,
                    RemoteCount: 1,
                    PendingCount: 0,
                    StatusText: string.Empty,
                    HasError: false);
                syncService.EmitSnapshot(updated);
                return Task.FromResult(new SyncOperationResult(SyncOperationStatus.Succeeded, "已删除图案"));
            };

            var itemToDelete = Assert.Single(vm.Items, i => i.Stamp.Id == initialStamp.Id);
            var deleteResult = await vm.DeleteStampAsync(itemToDelete);
            await Dispatcher.Yield(DispatcherPriority.Background);
            Assert.Equal(SyncOperationStatus.Succeeded, deleteResult.Status);
            Assert.Single(vm.Items);
            Assert.Equal("云端 1 个", vm.StatusText);

            // 5) Background StateChanged marshals safely to UI thread.
            var workerStamp = CreateStamp("后台刷新项");
            await Task.Run(() =>
            {
                syncService.EmitSnapshot(new GallerySyncSnapshot(
                    Items: [savedItem, CreateGalleryItem(workerStamp, StampSyncState.Synced)],
                    IsConnected: true,
                    IsHttpsConnected: true,
                    RemoteCount: 2,
                    PendingCount: 0,
                    StatusText: string.Empty,
                    HasError: false));
            });

            await Dispatcher.Yield(DispatcherPriority.Background);
            Assert.Equal(2, vm.Items.Count);
            Assert.Equal("云端 2 个", vm.StatusText);

            // 6) RefreshCommand handles OperationCanceledException cleanly without leaving IsBusy true.
            syncService.OnRefreshAsync = _ => Task.FromException<GallerySyncSnapshot>(new OperationCanceledException());
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.False(vm.IsBusy);
        });
    }

    [Fact]
    public Task NetworkErrorRetention_SetsHasErrorRetainsItemsAndFormatsErrorStatus()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var stamp = CreateStamp("断网保留图案");
            var item = CreateGalleryItem(stamp, StampSyncState.Synced, remoteFileName: $"{stamp.Id:N}~断网保留图案.stamp.json");

            var initialSnapshot = new GallerySyncSnapshot(
                Items: [item],
                IsConnected: true,
                IsHttpsConnected: true,
                RemoteCount: 1,
                PendingCount: 0,
                StatusText: "云端 1 个",
                HasError: false);

            var syncService = new FakeGallerySyncService(initialSnapshot);
            var sessionService = new FakeSeafileSessionService
            {
                CurrentProfile = SeafileConnectionProfile.Create("https://cloud.example.edu/", "https-token")
            };

            using var vm = new StampGalleryViewModel(syncService, sessionService);
            Assert.False(vm.HasError);
            Assert.Single(vm.Items);

            // Case A: standalone error message in snapshot.StatusText gets prefixed with remote summary.
            syncService.OnRefreshAsync = _ => Task.FromResult(new GallerySyncSnapshot(
                Items: [item],
                IsConnected: true,
                IsHttpsConnected: true,
                RemoteCount: 1,
                PendingCount: 0,
                StatusText: "网络连接失败或超时（保留上次列表）",
                HasError: true));

            await vm.RefreshCommand.ExecuteAsync(null);
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.True(vm.HasError);
            var retained = Assert.Single(vm.Items);
            Assert.Equal(stamp.Id, retained.Stamp.Id);
            Assert.Contains("云端 1 个", vm.StatusText, StringComparison.Ordinal);
            Assert.Contains("网络连接失败或超时（保留上次列表）", vm.StatusText, StringComparison.Ordinal);

            // Case B: empty StatusText on error falls back cleanly.
            syncService.EmitSnapshot(new GallerySyncSnapshot(
                Items: [item],
                IsConnected: true,
                IsHttpsConnected: true,
                RemoteCount: 1,
                PendingCount: 0,
                StatusText: string.Empty,
                HasError: true));
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.True(vm.HasError);
            Assert.Equal("云端 1 个 · 同步失败（保留上次列表）", vm.StatusText);
            Assert.Single(vm.Items);
        });
    }

    private static CustomStamp CreateStamp(string name)
    {
        return new CustomStamp(
            Guid.NewGuid(),
            name,
            40,
            20,
            CreateSampleStrokes(),
            DateTimeOffset.UtcNow);
    }

    private static IReadOnlyList<StrokeData> CreateSampleStrokes()
    {
        return
        [
            new StrokeData(
                Guid.NewGuid(),
                [
                    new StrokePoint(0, 0, 0.5f),
                    new StrokePoint(40, 20, 0.5f)
                ],
                new DrawingStyle(new ColorRgba(20, 90, 220), 3.0))
        ];
    }

    private static GalleryStampItem CreateGalleryItem(
        CustomStamp stamp,
        StampSyncState syncState,
        string? remoteFileName = null,
        string? pendingFileName = null,
        string? errorDetail = null)
    {
        return new GalleryStampItem(
            StampId: stamp.Id,
            Title: stamp.Name,
            Stamp: stamp,
            RemoteFileName: remoteFileName,
            RemotePath: remoteFileName is null ? null : $"/InkFlow/Gallery/v1/{remoteFileName}",
            RemoteVersion: remoteFileName is null ? null : "v1",
            PendingFileName: pendingFileName,
            LastDisplayedBytes: CustomStampJsonCodec.SerializeToUtf8Bytes(stamp),
            SyncState: syncState,
            ErrorDetail: errorDetail);
    }

    private sealed class FakeGallerySyncService : IGallerySyncService
    {
        public FakeGallerySyncService(GallerySyncSnapshot initialSnapshot)
        {
            CurrentSnapshot = initialSnapshot;
        }

        public event EventHandler<GallerySyncSnapshot>? StateChanged;

        public GallerySyncSnapshot CurrentSnapshot { get; private set; }
        public int RefreshCallCount { get; private set; }
        public int RetryCallCount { get; private set; }

        public Func<CancellationToken, Task<GallerySyncSnapshot>>? OnRefreshAsync { get; set; }
        public Func<string, IReadOnlyList<StrokeData>, CancellationToken, Task<SyncOperationResult>>? OnSaveStampAsync { get; set; }
        public Func<GalleryStampItem, string, CancellationToken, Task<SyncOperationResult>>? OnRenameStampAsync { get; set; }
        public Func<GalleryStampItem, CancellationToken, Task<SyncOperationResult>>? OnDeleteStampAsync { get; set; }
        public Func<GalleryStampItem, CancellationToken, Task<SyncOperationResult>>? OnRetryPendingAsync { get; set; }

        public void EmitSnapshot(GallerySyncSnapshot snapshot)
        {
            CurrentSnapshot = snapshot;
            StateChanged?.Invoke(this, snapshot);
        }

        public async Task<GallerySyncSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
        {
            RefreshCallCount++;
            var snapshot = OnRefreshAsync is not null
                ? await OnRefreshAsync(cancellationToken)
                : CurrentSnapshot;
            CurrentSnapshot = snapshot;
            return snapshot;
        }

        public Task<SyncOperationResult> SaveStampAsync(
            string title,
            IReadOnlyList<StrokeData> strokes,
            CancellationToken cancellationToken = default)
        {
            return OnSaveStampAsync is not null
                ? OnSaveStampAsync(title, strokes, cancellationToken)
                : Task.FromResult(new SyncOperationResult(SyncOperationStatus.Succeeded, "ok"));
        }

        public Task<SyncOperationResult> RenameStampAsync(
            GalleryStampItem item,
            string newTitle,
            CancellationToken cancellationToken = default)
        {
            return OnRenameStampAsync is not null
                ? OnRenameStampAsync(item, newTitle, cancellationToken)
                : Task.FromResult(new SyncOperationResult(SyncOperationStatus.Succeeded, "ok", item));
        }

        public Task<SyncOperationResult> DeleteStampAsync(
            GalleryStampItem item,
            CancellationToken cancellationToken = default)
        {
            return OnDeleteStampAsync is not null
                ? OnDeleteStampAsync(item, cancellationToken)
                : Task.FromResult(new SyncOperationResult(SyncOperationStatus.Succeeded, "ok"));
        }

        public Task<SyncOperationResult> RetryPendingAsync(
            GalleryStampItem item,
            CancellationToken cancellationToken = default)
        {
            RetryCallCount++;
            return OnRetryPendingAsync is not null
                ? OnRetryPendingAsync(item, cancellationToken)
                : Task.FromResult(new SyncOperationResult(SyncOperationStatus.Succeeded, "ok", item));
        }

        public Task SyncLocalStampsOnConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Dispose()
        {
        }
    }

    private sealed class FakeSeafileSessionService : ISeafileSessionService
    {
        private CancellationTokenSource _cts = new();

        public SeafileConnectionProfile? CurrentProfile { get; set; }
        public bool IsConnected => CurrentProfile is not null;
        public bool IsHttpsConnected =>
            CurrentProfile is not null &&
            string.Equals(CurrentProfile.ServerUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

        public bool HasAttemptedAutoRestore { get; set; }
        public int TryRestoreCallCount { get; private set; }
        public CancellationToken SessionToken => _cts.Token;

        public Func<CancellationToken, Task<bool>>? OnTryRestoreFromStoreAsync { get; set; }

        public event EventHandler<SeafileSessionChangedEventArgs>? SessionChanged;

        public void ActivateSeafileSession(SeafileConnectionProfile profile)
        {
            _cts.Cancel();
            _cts.Dispose();
            _cts = new CancellationTokenSource();
            CurrentProfile = profile;
            SessionChanged?.Invoke(this, new SeafileSessionChangedEventArgs(SeafileSessionChangeKind.Connected, profile));
        }

        public void ClearSeafileSession()
        {
            _cts.Cancel();
            _cts.Dispose();
            _cts = new CancellationTokenSource();
            CurrentProfile = null;
            SessionChanged?.Invoke(this, new SeafileSessionChangedEventArgs(SeafileSessionChangeKind.Disconnected, null));
        }

        public ISeafileGalleryClient? GetCurrentGalleryClient() => null;

        public ICloudResourceSource CreateAlbumSource(SeafileConnectionProfile profile) =>
            throw new NotSupportedException();

        public async Task<bool> TryRestoreFromStoreAsync(CancellationToken cancellationToken = default)
        {
            TryRestoreCallCount++;
            HasAttemptedAutoRestore = true;
            if (OnTryRestoreFromStoreAsync is not null)
            {
                return await OnTryRestoreFromStoreAsync(cancellationToken);
            }

            return IsConnected;
        }
    }
}
