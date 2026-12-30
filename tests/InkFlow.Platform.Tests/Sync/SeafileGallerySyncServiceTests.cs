using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using InkFlow.Core.Models;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;
using InkFlow.Platform.Sync;

namespace InkFlow.Platform.Tests.Sync;

public sealed class SeafileGallerySyncServiceTests : IDisposable
{
    private const string SecretToken = "stage2-mock-token-99999";
    private static readonly Uri HttpsServerUri = new("https://cloud.example.edu/seafile/");
    private static readonly Uri SecondHttpsServerUri = new("https://backup.example.edu/seafile/");
    private static readonly Uri HttpServerUri = new("http://cloud.example.edu/seafile/");

    private readonly string _tempRoot;
    private readonly string _localStampsDir;
    private readonly string _pendingRoot;
    private readonly string _syncedIndexRoot;

    public SeafileGallerySyncServiceTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "InkFlowTests",
            "GallerySyncService",
            Guid.NewGuid().ToString("N"));
        _localStampsDir = Path.Combine(_tempRoot, "LocalStamps");
        _pendingRoot = Path.Combine(_tempRoot, "SyncPending");
        _syncedIndexRoot = Path.Combine(_tempRoot, "SyncState");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task SaveStampAsync_CreatesGalleryDirOn404_UploadsWithReplaceZero_VerifiesBytes_AndClearsPending()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: false);
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);
        server.ClearLogs();

        var result = await harness.SyncService.SaveStampAsync("正弦波", CreateSampleStrokes());

        Assert.Equal(SyncOperationStatus.Succeeded, result.Status);
        Assert.NotNull(result.Item);
        Assert.Equal("正弦波", result.Item.Title);
        Assert.Equal(StampSyncState.Synced, result.Item.SyncState);
        Assert.StartsWith("/InkFlow/Gallery/v1/", result.Item.RemotePath, StringComparison.Ordinal);

        // Local repo has stamp, pending queue is drained, synced index has entry.
        var localStamps = harness.LocalRepo.ListAll();
        var savedLocal = Assert.Single(localStamps);
        Assert.Equal(result.Item.StampId, savedLocal.Id);
        Assert.Empty(harness.PendingQueue(HttpsServerUri).ListAll());
        Assert.True(harness.SyncedIndex(HttpsServerUri).Contains(savedLocal.Id));

        // Step-by-step mkdir on 404 was executed.
        Assert.Equal(["/InkFlow", "/InkFlow/Gallery", "/InkFlow/Gallery/v1"], server.MkdirPaths);

        // Upload used replace=0, parent_dir=/InkFlow/Gallery/v1/, application/octet-stream, and no Bearer on Hop 2.
        var upload = Assert.Single(server.UploadedRecords);
        Assert.Equal("/InkFlow/Gallery/v1/", upload.ParentDir);
        Assert.Equal("0", upload.Replace);
        Assert.Equal("application/octet-stream", upload.ContentType);
        Assert.Equal(result.Item.RemoteFileName, upload.FileName);
        Assert.Equal(result.Item.LastDisplayedBytes, upload.Bytes);
        Assert.All(server.TransferRequests, r => Assert.Null(r.AuthorizationScheme));

        // Post-upload verification re-listed and downloaded the uploaded file.
        Assert.True(server.GetDownloadCount(result.Item.RemotePath!) >= 1);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task SaveStampAsync_OnServerUploadError_KeepsPendingAsSyncFailed_AndAutoReconcilesWhenRemoteMatches(
        HttpStatusCode failureStatus)
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        server.NextUploadStatus = failureStatus;
        var saveResult = await harness.SyncService.SaveStampAsync("电压表", CreateSampleStrokes());

        Assert.Equal(SyncOperationStatus.PendingSaved, saveResult.Status);
        var pendingQueue = harness.PendingQueue(HttpsServerUri);
        var pendingEntry = Assert.Single(pendingQueue.ListAll());
        Assert.Equal("电压表", pendingEntry.Title);

        var failedItem = Assert.Single(harness.SyncService.CurrentSnapshot.Items);
        Assert.Equal(StampSyncState.SyncFailed, failedItem.SyncState);
        Assert.True(failedItem.IsUnsynced);
        Assert.Null(failedItem.RemotePath);
        Assert.Equal(pendingEntry.FileName, failedItem.PendingFileName);

        // Simulate the previous upload actually landed on Seafile with identical filename & bytes.
        server.SeedRemoteFile(pendingEntry.FileName, pendingEntry.JsonBytes, version: "v-reconcile");
        var refreshed = await harness.SyncService.RefreshAsync();

        Assert.Empty(pendingQueue.ListAll());
        Assert.True(harness.SyncedIndex(HttpsServerUri).Contains(pendingEntry.StampId));
        Assert.Equal(0, refreshed.PendingCount);
        Assert.Equal(1, refreshed.RemoteCount);
        var syncedItem = Assert.Single(refreshed.Items);
        Assert.Equal(StampSyncState.Synced, syncedItem.SyncState);
        Assert.Equal($"/InkFlow/Gallery/v1/{pendingEntry.FileName}", syncedItem.RemotePath);
    }

    [Fact]
    public async Task SaveStampAsync_OnTimeoutOrByteMismatch_KeepsPendingWithSyncFailed()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        // 1) Timeout during upload
        server.NextUploadException = new TaskCanceledException("Simulated timeout");
        var timeoutResult = await harness.SyncService.SaveStampAsync("超时图案", CreateSampleStrokes());
        Assert.Equal(SyncOperationStatus.PendingSaved, timeoutResult.Status);
        var pendingQueue = harness.PendingQueue(HttpsServerUri);
        var firstPending = Assert.Single(pendingQueue.ListAll());
        Assert.Equal(StampSyncState.SyncFailed, harness.SyncService.CurrentSnapshot.Items[0].SyncState);
        pendingQueue.Remove(firstPending.FileName);

        // 2) Post-upload verification byte mismatch
        server.CorruptUploadedBytesOnNextUpload = true;
        var mismatchResult = await harness.SyncService.SaveStampAsync("校验失败图案", CreateSampleStrokes());
        Assert.Equal(SyncOperationStatus.PendingSaved, mismatchResult.Status);
        var mismatchPending = Assert.Single(pendingQueue.ListAll());
        Assert.Equal("校验失败图案", mismatchPending.Title);
        var pendingUiItem = Assert.Single(
            harness.SyncService.CurrentSnapshot.Items,
            i => i.PendingFileName == mismatchPending.FileName);
        Assert.Equal(StampSyncState.SyncFailed, pendingUiItem.SyncState);
    }

    [Fact]
    public async Task RefreshAndUpload_WhenRemoteHasSameFilenameWithDifferentBytes_ReportsConflictAndNeverOverwrites()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        var stampId = Guid.Parse("44444444-5555-6666-7777-888888888888");
        var fileName = StampFilenameCodec.FormatRemoteFileName(stampId, "冲突图案");
        var remoteBytes = CreateStampJsonBytes(stampId, "冲突图案", thickness: 2.0);
        var localPendingBytes = CreateStampJsonBytes(stampId, "冲突图案", thickness: 9.0);

        server.SeedRemoteFile(fileName, remoteBytes, version: "remote-v1");
        harness.PendingQueue(HttpsServerUri).Enqueue(fileName, localPendingBytes);

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        // Remote must NOT have been overwritten.
        Assert.Equal(remoteBytes, server.GetRemoteFileBytes(fileName));
        Assert.Empty(server.UploadedRecords);

        // Pending file remains and snapshot has TWO distinct items: remote Synced + local Conflict (RemotePath == null).
        Assert.Single(harness.PendingQueue(HttpsServerUri).ListAll());
        var snapshot = harness.SyncService.CurrentSnapshot;
        Assert.Equal(1, snapshot.RemoteCount);
        Assert.Equal(1, snapshot.PendingCount);
        Assert.Equal(2, snapshot.Items.Count);

        var conflictItem = Assert.Single(snapshot.Items, i => i.SyncState == StampSyncState.Conflict);
        Assert.Null(conflictItem.RemotePath);
        Assert.Null(conflictItem.RemoteFileName);
        Assert.Equal(fileName, conflictItem.PendingFileName);
        Assert.Equal(localPendingBytes, conflictItem.LastDisplayedBytes);

        var remoteItem = Assert.Single(snapshot.Items, i => i.SyncState == StampSyncState.Synced);
        Assert.Equal($"/InkFlow/Gallery/v1/{fileName}", remoteItem.RemotePath);
        Assert.Equal(remoteBytes, remoteItem.LastDisplayedBytes);

        // RetryPendingAsync also reports Conflict without overwriting.
        var retryResult = await harness.SyncService.RetryPendingAsync(conflictItem);
        Assert.Equal(SyncOperationStatus.Conflict, retryResult.Status);
        Assert.Equal(remoteBytes, server.GetRemoteFileBytes(fileName));
    }

    [Fact]
    public async Task RefreshAsync_AfterInitialListingFailure_ResumesConnectSyncOnceWithoutReconnecting()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var local = harness.LocalRepo.CreateFromStrokes("离线收藏", CreateSampleStrokes());
        await ConnectWithFailedListingAsync(harness, server);
        Assert.Empty(server.UploadedRecords);

        var recovered = await harness.SyncService.RefreshAsync();
        Assert.False(recovered.HasError);
        var item = Assert.Single(recovered.Items);
        Assert.Equal(local.Id, item.StampId);
        Assert.Equal(StampSyncState.Synced, item.SyncState);
        Assert.True(server.RemoteFileExists(StampFilenameCodec.FormatRemoteFileName(local.Id, local.Name)));

        var calls = server.ListGalleryCalls;
        await harness.SyncService.RefreshAsync();
        Assert.Equal(calls + 1, server.ListGalleryCalls);
        Assert.Single(server.UploadedRecords);
    }

    [Fact]
    public async Task RefreshAsync_WhenConnectSyncCancelledBeforeUpload_ResumesFromQueueOnNextRefresh()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var local = harness.LocalRepo.CreateFromStrokes("电流表", CreateSampleStrokes());
        await ConnectWithFailedListingAsync(harness, server);

        using var cancellation = new CancellationTokenSource();
        server.OnApiRequest = path =>
        {
            if (path.EndsWith("/upload-link/", StringComparison.Ordinal))
            {
                server.OnApiRequest = null;
                cancellation.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.SyncService.RefreshAsync(cancellation.Token));
        var queue = harness.PendingQueue(HttpsServerUri);
        var pending = Assert.Single(queue.ListAll());
        Assert.Equal(local.Id, pending.StampId);
        Assert.Empty(server.UploadedRecords);

        var recovered = await harness.SyncService.RefreshAsync();
        Assert.Equal(StampSyncState.Synced, Assert.Single(recovered.Items).SyncState);
        Assert.Equal(pending.JsonBytes, Assert.Single(server.UploadedRecords).Bytes);
        Assert.Empty(queue.ListAll());
    }

    [Fact]
    public async Task ConnectSync_UploadsUnsyncedLocalStamps_SurfacesInvalidTitles_AndDoesNotResurrectRemoteDeleted()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        // 1) Pre-existing valid local stamp (never synced to this server) -> should auto-upload.
        var validLocal = harness.LocalRepo.CreateFromStrokes("本机自建图案", CreateSampleStrokes());

        // 2) Pre-existing local stamp previously synced to this server, now deleted on another device -> must NOT resurrect.
        var previouslySynced = harness.LocalRepo.CreateFromStrokes("其他设备已删", CreateSampleStrokes());
        harness.SyncedIndex(HttpsServerUri).RecordSynced(
            previouslySynced.Id,
            StampFilenameCodec.FormatRemoteFileName(previouslySynced.Id, previouslySynced.Name));

        // 3) Pre-existing invalid-title local stamps (containing ~, >40 chars, and CON) -> must surface as SyncFailed without crashing.
        var invalidTilde = harness.LocalRepo.CreateFromStrokes("坏~标题", CreateSampleStrokes());
        var invalidLong = harness.LocalRepo.CreateFromStrokes(new string('甲', 41), CreateSampleStrokes());
        var invalidReserved = harness.LocalRepo.CreateFromStrokes("CON", CreateSampleStrokes());

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        var validRemoteName = StampFilenameCodec.FormatRemoteFileName(validLocal.Id, validLocal.Name);
        Assert.True(server.RemoteFileExists(validRemoteName));
        Assert.True(harness.SyncedIndex(HttpsServerUri).Contains(validLocal.Id));

        // Previously synced stamp was NOT re-uploaded.
        var deletedRemoteName = StampFilenameCodec.FormatRemoteFileName(previouslySynced.Id, previouslySynced.Name);
        Assert.False(server.RemoteFileExists(deletedRemoteName));

        // Snapshot contains the 1 synced item + 3 invalid-title SyncFailed items, and excludes the remote-deleted item.
        var snapshot = harness.SyncService.CurrentSnapshot;
        Assert.Equal(1, snapshot.RemoteCount);
        Assert.Equal(3, snapshot.PendingCount);
        Assert.DoesNotContain(snapshot.Items, i => i.StampId == previouslySynced.Id);

        foreach (var badId in new[] { invalidTilde.Id, invalidLong.Id, invalidReserved.Id })
        {
            var badItem = Assert.Single(snapshot.Items, i => i.StampId == badId);
            Assert.Equal(StampSyncState.SyncFailed, badItem.SyncState);
            Assert.Null(badItem.RemotePath);
            Assert.False(string.IsNullOrWhiteSpace(badItem.ErrorDetail));
        }

        // Remains visible across RefreshAsync until renamed or deleted.
        var refreshed = await harness.SyncService.RefreshAsync();
        Assert.Equal(3, refreshed.PendingCount);
        Assert.Contains(refreshed.Items, i => i.StampId == invalidTilde.Id && i.SyncState == StampSyncState.SyncFailed);

        // Renaming an invalid-title local stamp repairs and uploads it.
        var tildeItem = Assert.Single(refreshed.Items, i => i.StampId == invalidTilde.Id);
        var renameResult = await harness.SyncService.RenameStampAsync(tildeItem, "修复后标题");
        Assert.Equal(SyncOperationStatus.Succeeded, renameResult.Status);
        Assert.True(server.RemoteFileExists(StampFilenameCodec.FormatRemoteFileName(invalidTilde.Id, "修复后标题")));
    }

    [Fact]
    public async Task RenameStampAsync_BypassesCacheAndAbortsWithConflictWhenRemoteChanged_AndVerifiesPostOpWhenUnchanged()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        var stampId = Guid.Parse("55555555-6666-7777-8888-999999999999");
        var originalFileName = StampFilenameCodec.FormatRemoteFileName(stampId, "初始名称");
        var v1Bytes = CreateStampJsonBytes(stampId, "初始名称", thickness: 2.0);
        server.SeedRemoteFile(originalFileName, v1Bytes, version: "v1");

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        var displayedItem = Assert.Single(harness.SyncService.CurrentSnapshot.Items);
        Assert.Equal("初始名称", displayedItem.Title);

        // 1) No-op rename makes zero HTTP calls.
        server.ClearLogs();
        var noopResult = await harness.SyncService.RenameStampAsync(displayedItem, "  初始名称  ");
        Assert.Equal(SyncOperationStatus.Succeeded, noopResult.Status);
        Assert.Empty(server.ApiRequests);
        Assert.Empty(server.TransferRequests);

        // 2) External modification on another device (EVEN if version string stayed stale/cached!)
        // Rename MUST bypass cache and re-read remote bytes directly, aborting with Conflict.
        var v2Bytes = CreateStampJsonBytes(stampId, "初始名称", thickness: 7.5);
        server.ExternalModifyRemoteFile(originalFileName, v2Bytes, newVersion: "v1");

        var conflictResult = await harness.SyncService.RenameStampAsync(displayedItem, "新名称");
        Assert.Equal(SyncOperationStatus.Conflict, conflictResult.Status);
        Assert.True(server.RemoteFileExists(originalFileName));
        Assert.False(server.RemoteFileExists(StampFilenameCodec.FormatRemoteFileName(stampId, "新名称")));

        // Cache and snapshot must now reflect the newly read v2Bytes so subsequent rename succeeds.
        var updatedItem = Assert.Single(harness.SyncService.CurrentSnapshot.Items);
        Assert.Equal(v2Bytes, updatedItem.LastDisplayedBytes);

        // 3) Valid rename succeeds and verifies via post-op re-list that old filename is gone and new exists.
        server.ClearLogs();
        var okResult = await harness.SyncService.RenameStampAsync(updatedItem, "正式新名称");
        Assert.Equal(SyncOperationStatus.Succeeded, okResult.Status);
        var newFileName = StampFilenameCodec.FormatRemoteFileName(stampId, "正式新名称");
        Assert.False(server.RemoteFileExists(originalFileName));
        Assert.True(server.RemoteFileExists(newFileName));
        Assert.Single(server.RenameRequests);
        Assert.True(server.ListGalleryCalls >= 2);
        Assert.Equal("正式新名称", okResult.Item?.Title);
    }

    [Fact]
    public async Task DeleteStampAsync_BypassesCacheAndAbortsWithConflictWhenRemoteChanged_AndDeletesPendingOrCleanRemote()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        var stampId = Guid.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa");
        var fileName = StampFilenameCodec.FormatRemoteFileName(stampId, "待删图案");
        var v1Bytes = CreateStampJsonBytes(stampId, "待删图案", thickness: 2.0);
        server.SeedRemoteFile(fileName, v1Bytes, version: "v1");

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        var displayedItem = Assert.Single(harness.SyncService.CurrentSnapshot.Items);

        // 1) Simulate remote modification while keeping version unchanged -> Delete must bypass cache, detect change, abort.
        var v2Bytes = CreateStampJsonBytes(stampId, "待删图案", thickness: 6.0);
        server.ExternalModifyRemoteFile(fileName, v2Bytes, newVersion: "v1");

        var conflictResult = await harness.SyncService.DeleteStampAsync(displayedItem);
        Assert.Equal(SyncOperationStatus.Conflict, conflictResult.Status);
        Assert.True(server.RemoteFileExists(fileName));

        // 2) Delete using refreshed item succeeds and verifies file is gone.
        var refreshedItem = Assert.Single(harness.SyncService.CurrentSnapshot.Items);
        var deleteResult = await harness.SyncService.DeleteStampAsync(refreshedItem);
        Assert.Equal(SyncOperationStatus.Succeeded, deleteResult.Status);
        Assert.False(server.RemoteFileExists(fileName));
        Assert.Empty(harness.SyncService.CurrentSnapshot.Items);

        // 3) Deleting a pending/conflict item removes its pending file cleanly without touching remote.
        var conflictId = Guid.Parse("77777777-8888-9999-aaaa-bbbbbbbbbbbb");
        var conflictName = StampFilenameCodec.FormatRemoteFileName(conflictId, "本地冲突项");
        var conflictRemoteBytes = CreateStampJsonBytes(conflictId, "本地冲突项", thickness: 1.0);
        var conflictPendingBytes = CreateStampJsonBytes(conflictId, "本地冲突项", thickness: 4.0);
        server.SeedRemoteFile(conflictName, conflictRemoteBytes, version: "rv1");
        harness.PendingQueue(HttpsServerUri).Enqueue(conflictName, conflictPendingBytes);

        await harness.SyncService.RefreshAsync();
        var pendingConflictItem = Assert.Single(
            harness.SyncService.CurrentSnapshot.Items,
            i => i.SyncState == StampSyncState.Conflict);

        var deletePendingResult = await harness.SyncService.DeleteStampAsync(pendingConflictItem);
        Assert.Equal(SyncOperationStatus.Succeeded, deletePendingResult.Status);
        Assert.Empty(harness.PendingQueue(HttpsServerUri).ListAll());
        Assert.True(server.RemoteFileExists(conflictName));
    }

    [Fact]
    public async Task RenamePendingConflictItem_UpdatesLocalAndPending_AndUploadsNewName()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        var conflictId = Guid.Parse("88888888-9999-aaaa-bbbb-cccccccccccc");
        var conflictName = StampFilenameCodec.FormatRemoteFileName(conflictId, "同名冲突");
        var remoteBytes = CreateStampJsonBytes(conflictId, "同名冲突", thickness: 1.0);
        var localBytes = CreateStampJsonBytes(conflictId, "同名冲突", thickness: 8.0);

        server.SeedRemoteFile(conflictName, remoteBytes, version: "v1");
        harness.PendingQueue(HttpsServerUri).Enqueue(conflictName, localBytes);

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        var conflictItem = Assert.Single(
            harness.SyncService.CurrentSnapshot.Items,
            i => i.SyncState == StampSyncState.Conflict);

        var renameResult = await harness.SyncService.RenameStampAsync(conflictItem, "解决冲突名");
        Assert.Equal(SyncOperationStatus.Succeeded, renameResult.Status);
        Assert.Empty(harness.PendingQueue(HttpsServerUri).ListAll());

        var renamedFileName = StampFilenameCodec.FormatRemoteFileName(conflictId, "解决冲突名");
        Assert.True(server.RemoteFileExists(renamedFileName));
        Assert.Equal(remoteBytes, server.GetRemoteFileBytes(conflictName));
    }

    [Fact]
    public async Task RefreshAsync_EnforcesMax500FilesLimit()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        var validId = Guid.NewGuid();
        var validName = StampFilenameCodec.FormatRemoteFileName(validId, "保留图案");
        server.SeedRemoteFile(validName, CreateStampJsonBytes(validId, "保留图案"), version: "v1");
        var goodSnapshot = await harness.SyncService.RefreshAsync();
        Assert.Single(goodSnapshot.Items);

        // Seed 500 additional files -> 501 total (> 500 limit).
        for (var i = 0; i < 500; i++)
        {
            var id = Guid.NewGuid();
            var name = StampFilenameCodec.FormatRemoteFileName(id, $"限额{i}");
            server.SeedRemoteFile(name, [1, 2, 3], version: $"v-{i}");
        }

        var overLimitSnapshot = await harness.SyncService.RefreshAsync();
        Assert.True(overLimitSnapshot.HasError);
        Assert.Contains("500", overLimitSnapshot.StatusText, StringComparison.Ordinal);
        // Retains previous valid list on error.
        var retained = Assert.Single(overLimitSnapshot.Items);
        Assert.Equal(validId, retained.StampId);
    }

    [Fact]
    public async Task RefreshAsync_Enforces48MiBLimit_WithNullSizeBytesFallback()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true)
        {
            OmitSizeBytesInListing = true
        };
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        // Seed 3 files of 17 MiB each = 51 MiB (> 48 MiB), with SizeBytes == null in directory listing.
        const int seventeenMiB = 17 * 1024 * 1024;
        for (var i = 0; i < 3; i++)
        {
            var id = Guid.NewGuid();
            var name = StampFilenameCodec.FormatRemoteFileName(id, $"大图案{i}");
            var baseBytes = CreateStampJsonBytes(id, $"大图案{i}");
            var padded = new byte[seventeenMiB];
            Buffer.BlockCopy(baseBytes, 0, padded, 0, baseBytes.Length);
            Array.Fill(padded, (byte)' ', baseBytes.Length, padded.Length - baseBytes.Length);
            server.SeedRemoteFile(name, padded, version: $"big-{i}");
        }

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        var snapshot = harness.SyncService.CurrentSnapshot;
        Assert.True(snapshot.HasError);
        Assert.Contains("48 MiB", snapshot.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SessionCache_PreventsRedundantDownloads_AndClearsOnDisconnectSwitchOrHttpDowngrade()
    {
        var server1 = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        var server2 = new MockSeafileServer(SecondHttpsServerUri, galleryDirExists: true);

        var id1 = Guid.Parse("99999999-1111-2222-3333-444444444444");
        var name1 = StampFilenameCodec.FormatRemoteFileName(id1, "缓存图案");
        var bytes1 = CreateStampJsonBytes(id1, "缓存图案");
        server1.SeedRemoteFile(name1, bytes1, version: "cache-v1");
        server2.SeedRemoteFile(name1, bytes1, version: "cache-v1");

        var servers = new Dictionary<string, MockSeafileServer>(StringComparer.OrdinalIgnoreCase)
        {
            [HttpsServerUri.Host] = server1,
            [SecondHttpsServerUri.Host] = server2
        };

        using var harness = CreateHarness(profile =>
        {
            var targetServer = servers[profile.ServerUri.Host];
            return new SeafileApiResourceSource(
                profile,
                targetServer.ApiHandler,
                targetServer.TransferHandler,
                disposeHandlers: false);
        });

        // Connect to server 1 -> downloads once.
        harness.Session.ActivateSeafileSession(SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken));
        await WaitForConnectSyncIdleAsync(harness.SyncService);
        Assert.Equal(1, server1.GetDownloadCount($"/InkFlow/Gallery/v1/{name1}"));

        // Unchanged RefreshAsync -> cache hit, zero extra downloads.
        await harness.SyncService.RefreshAsync();
        Assert.Equal(1, server1.GetDownloadCount($"/InkFlow/Gallery/v1/{name1}"));

        // Disconnect -> cache cleared; reconnecting to server 1 must re-download.
        harness.Session.ClearSeafileSession();
        Assert.False(harness.SyncService.CurrentSnapshot.IsConnected);

        harness.Session.ActivateSeafileSession(SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken));
        await WaitForConnectSyncIdleAsync(harness.SyncService);
        Assert.Equal(2, server1.GetDownloadCount($"/InkFlow/Gallery/v1/{name1}"));

        // Server switch -> cache cleared; switching back to server 1 must re-download.
        harness.Session.ActivateSeafileSession(SeafileConnectionProfile.Create(SecondHttpsServerUri.AbsoluteUri, SecretToken));
        await WaitForConnectSyncIdleAsync(harness.SyncService);
        Assert.Equal(1, server2.GetDownloadCount($"/InkFlow/Gallery/v1/{name1}"));

        // HTTPS -> HTTP downgrade -> cache cleared and falls back to local-only notice.
        harness.Session.ActivateSeafileSession(SeafileConnectionProfile.Create(HttpServerUri.AbsoluteUri, SecretToken, allowHttp: true));
        await Task.Delay(50);
        var httpSnapshot = harness.SyncService.CurrentSnapshot;
        Assert.True(httpSnapshot.IsConnected);
        Assert.False(httpSnapshot.IsHttpsConnected);
        Assert.Contains("HTTPS", httpSnapshot.StatusText, StringComparison.Ordinal);

        harness.Session.ActivateSeafileSession(SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken));
        await WaitForConnectSyncIdleAsync(harness.SyncService);
        Assert.Equal(3, server1.GetDownloadCount($"/InkFlow/Gallery/v1/{name1}"));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task NetworkOrServerErrorOnRefresh_RetainsLastShownItemsAndSetsHasError(HttpStatusCode errorCode)
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        var id1 = Guid.NewGuid();
        var name1 = StampFilenameCodec.FormatRemoteFileName(id1, "保留项");
        server.SeedRemoteFile(name1, CreateStampJsonBytes(id1, "保留项"), version: "v1");

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);
        var initial = harness.SyncService.CurrentSnapshot;
        Assert.False(initial.HasError);
        Assert.Single(initial.Items);

        server.ListOverrideStatus = errorCode;
        var errorSnapshot = await harness.SyncService.RefreshAsync();
        Assert.True(errorSnapshot.HasError);
        var retained = Assert.Single(errorSnapshot.Items);
        Assert.Equal(id1, retained.StampId);

        server.ListOverrideStatus = null;
        server.ListOverrideException = new TaskCanceledException("Simulated timeout");
        var timeoutSnapshot = await harness.SyncService.RefreshAsync();
        Assert.True(timeoutSnapshot.HasError);
        Assert.Single(timeoutSnapshot.Items);
    }

    [Fact]
    public async Task ConcurrentSaveStampAsync_SerializesWritesCleanlyWithoutCorruption()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true)
        {
            UploadDelayMs = 20
        };
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        var tasks = Enumerable.Range(0, 6)
            .Select(i => harness.SyncService.SaveStampAsync($"并发图案{i}", CreateSampleStrokes()))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.Equal(SyncOperationStatus.Succeeded, r.Status));
        Assert.Equal(6, harness.SyncService.CurrentSnapshot.RemoteCount);
        Assert.Equal(0, harness.SyncService.CurrentSnapshot.PendingCount);
        Assert.Empty(harness.PendingQueue(HttpsServerUri).ListAll());
    }

    [Fact]
    public async Task SeafileSessionService_CancelsTokenOnSwitchAndDisconnect_RejectsGalleryClientOnHttp_AndSingleFlightsRestore()
    {
        var store = new InMemoryConnectionStore();
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        var albumListCalls = 0;
        var restoreGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var session = new SeafileSessionService(
            store,
            galleryClientFactory: p => new SeafileApiResourceSource(p, server.ApiHandler, server.TransferHandler, disposeHandlers: false),
            albumSourceFactory: p => new ProbeAlbumSource(async ct =>
            {
                Interlocked.Increment(ref albumListCalls);
                await restoreGate.Task.WaitAsync(ct);
                return [];
            }));

        // 1) TryRestoreFromStoreAsync failure preserves IConnectionStore.
        var savedProfile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);
        store.Save(savedProfile);

        var failingTask1 = session.TryRestoreFromStoreAsync();
        var failingTask2 = session.TryRestoreFromStoreAsync();
        restoreGate.SetException(new CloudResourceException(CloudResourceErrorKind.Unauthorized, "401"));

        var restoreResults = await Task.WhenAll(failingTask1, failingTask2);
        Assert.All(restoreResults, r => Assert.False(r));
        Assert.Equal(1, albumListCalls);
        Assert.True(session.HasAttemptedAutoRestore);
        Assert.NotNull(store.Load());
        Assert.Equal(0, store.ForgetCount);

        // 2) Single-flight success on fresh session service.
        albumListCalls = 0;
        var restoreGate2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session2 = new SeafileSessionService(
            store,
            galleryClientFactory: p => new SeafileApiResourceSource(p, server.ApiHandler, server.TransferHandler, disposeHandlers: false),
            albumSourceFactory: _ => new ProbeAlbumSource(async ct =>
            {
                Interlocked.Increment(ref albumListCalls);
                await restoreGate2.Task.WaitAsync(ct);
                return [];
            }));

        var okTask1 = session2.TryRestoreFromStoreAsync();
        var okTask2 = session2.TryRestoreFromStoreAsync();
        restoreGate2.SetResult();
        var okResults = await Task.WhenAll(okTask1, okTask2);
        Assert.All(okResults, r => Assert.True(r));
        Assert.Equal(1, albumListCalls);
        Assert.True(session2.IsHttpsConnected);

        // 3) ActivateSeafileSession cancels previous SessionToken on switch & disconnect, and does NOT instantiate gallery client on HTTP.
        var token1 = session2.SessionToken;
        Assert.False(token1.IsCancellationRequested);
        Assert.NotNull(session2.GetCurrentGalleryClient());

        var httpProfile = SeafileConnectionProfile.Create(HttpServerUri.AbsoluteUri, SecretToken, allowHttp: true);
        session2.ActivateSeafileSession(httpProfile);
        Assert.True(token1.IsCancellationRequested);
        Assert.True(session2.IsConnected);
        Assert.False(session2.IsHttpsConnected);
        Assert.Null(session2.GetCurrentGalleryClient());

        var token2 = session2.SessionToken;
        Assert.False(token2.IsCancellationRequested);

        session2.ClearSeafileSession();
        Assert.True(token2.IsCancellationRequested);
        Assert.False(session2.IsConnected);
        Assert.Null(session2.GetCurrentGalleryClient());
    }

    [Fact]
    public async Task SaveStampAsync_WhenSessionClearedMidFlight_ReturnsCancelledWithoutObjectDisposedException()
    {
        var server = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        using var harness = CreateHarness(server);
        var profile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);

        // 1) Disconnect mid-flight during EnsureDirectoryAsync (disposes captured SeafileApiResourceSource before UploadFileAsync).
        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        server.OnApiRequest = path =>
        {
            if (path.EndsWith("/dir/", StringComparison.Ordinal))
            {
                server.OnApiRequest = null;
                harness.Session.ClearSeafileSession();
            }
        };

        var dirRaceResult = await harness.SyncService.SaveStampAsync("断连中断1", CreateSampleStrokes());
        Assert.Equal(SyncOperationStatus.Cancelled, dirRaceResult.Status);
        Assert.False(harness.Session.IsConnected);
        Assert.Single(harness.PendingQueue(HttpsServerUri).ListAll());

        // 2) Disconnect mid-flight between upload-link Hop 1 and transfer Hop 2 (disposes _transferClient before POST).
        harness.Session.ActivateSeafileSession(profile);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        server.OnApiRequest = path =>
        {
            if (path.EndsWith("/upload-link/", StringComparison.Ordinal))
            {
                server.OnApiRequest = null;
                harness.Session.ClearSeafileSession();
            }
        };

        var uploadLinkRaceResult = await harness.SyncService.SaveStampAsync("断连中断2", CreateSampleStrokes());
        Assert.Equal(SyncOperationStatus.Cancelled, uploadLinkRaceResult.Status);
        Assert.False(harness.Session.IsConnected);
    }

    [Fact]
    public async Task SaveStampAsync_AndRefreshAsync_WhenSessionSwitchedMidFlight_CompleteCleanlyWithoutObjectDisposedException()
    {
        var server1 = new MockSeafileServer(HttpsServerUri, galleryDirExists: true);
        var server2 = new MockSeafileServer(SecondHttpsServerUri, galleryDirExists: true);

        var server2StampId = Guid.Parse("aaaaaaaa-1234-5678-90ab-cccccccccccc");
        var server2StampName = StampFilenameCodec.FormatRemoteFileName(server2StampId, "二号服务器图案");
        server2.SeedRemoteFile(server2StampName, CreateStampJsonBytes(server2StampId, "二号服务器图案"), version: "s2-v1");

        var servers = new Dictionary<string, MockSeafileServer>(StringComparer.OrdinalIgnoreCase)
        {
            [HttpsServerUri.Host] = server1,
            [SecondHttpsServerUri.Host] = server2
        };

        using var harness = CreateHarness(profile =>
        {
            var targetServer = servers[profile.ServerUri.Host];
            return new SeafileApiResourceSource(
                profile,
                targetServer.ApiHandler,
                targetServer.TransferHandler,
                disposeHandlers: false);
        });

        var profile1 = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);
        var profile2 = SeafileConnectionProfile.Create(SecondHttpsServerUri.AbsoluteUri, SecretToken);

        // 1) SaveStampAsync paused mid-flight while switching servers -> returns Cancelled without ObjectDisposedException.
        harness.Session.ActivateSeafileSession(profile1);
        await WaitForConnectSyncIdleAsync(harness.SyncService);

        server1.OnApiRequest = path =>
        {
            if (path.EndsWith("/dir/", StringComparison.Ordinal))
            {
                server1.OnApiRequest = null;
                harness.Session.ActivateSeafileSession(profile2);
            }
        };

        var saveResult = await harness.SyncService.SaveStampAsync("切换中断保存", CreateSampleStrokes());
        Assert.Equal(SyncOperationStatus.Cancelled, saveResult.Status);
        Assert.Equal(profile2, harness.Session.CurrentProfile);

        await WaitForConnectSyncIdleAsync(harness.SyncService);
        var afterSwitchSnapshot = harness.SyncService.CurrentSnapshot;
        Assert.Contains(afterSwitchSnapshot.Items, i => i.StampId == server2StampId);

        // 2) RefreshAsync paused mid-flight during ReadFileBytesAsync while switching back to server1 -> completes cleanly.
        var server1NewId = Guid.Parse("bbbbbbbb-1234-5678-90ab-dddddddddddd");
        var server1NewName = StampFilenameCodec.FormatRemoteFileName(server1NewId, "一号新图案");
        server1.SeedRemoteFile(server1NewName, CreateStampJsonBytes(server1NewId, "一号新图案"), version: "s1-v1");

        var server2ExtraId = Guid.Parse("cccccccc-1234-5678-90ab-eeeeeeeeeeee");
        var server2ExtraName = StampFilenameCodec.FormatRemoteFileName(server2ExtraId, "触发下载图案");
        server2.SeedRemoteFile(server2ExtraName, CreateStampJsonBytes(server2ExtraId, "触发下载图案"), version: "s2-v2");

        server2.OnApiRequest = path =>
        {
            if (path.EndsWith("/download-link/", StringComparison.Ordinal))
            {
                server2.OnApiRequest = null;
                harness.Session.ActivateSeafileSession(profile1);
            }
        };

        var refreshSnapshot = await harness.SyncService.RefreshAsync();
        Assert.NotNull(refreshSnapshot);
        Assert.Equal(profile1, harness.Session.CurrentProfile);

        await WaitForConnectSyncIdleAsync(harness.SyncService);
        var finalSnapshot = harness.SyncService.CurrentSnapshot;
        Assert.False(finalSnapshot.HasError);
        Assert.Contains(finalSnapshot.Items, i => i.StampId == server1NewId);
        Assert.DoesNotContain(finalSnapshot.Items, i => i.StampId == server2StampId);
    }

    private SyncHarness CreateHarness(MockSeafileServer server)
    {
        return CreateHarness(profile => new SeafileApiResourceSource(
            profile,
            server.ApiHandler,
            server.TransferHandler,
            disposeHandlers: false));
    }

    private SyncHarness CreateHarness(Func<SeafileConnectionProfile, ISeafileGalleryClient> galleryClientFactory)
    {
        var store = new InMemoryConnectionStore();
        var localRepo = new FileCustomStampRepository(_localStampsDir);
        var session = new SeafileSessionService(store, galleryClientFactory);
        var syncService = new SeafileGallerySyncService(
            session,
            localRepo,
            uri => new FilePendingStampQueue(uri, _pendingRoot),
            uri => new FileSyncedStampIndex(uri, _syncedIndexRoot));

        return new SyncHarness(store, localRepo, session, syncService, _pendingRoot, _syncedIndexRoot);
    }

    private static async Task ConnectWithFailedListingAsync(SyncHarness harness, MockSeafileServer server)
    {
        // Wait for the background attempt itself. Calling RefreshAsync here would start a retry.
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnStateChanged(object? sender, GallerySyncSnapshot snapshot)
        {
            if (snapshot.HasError)
            {
                failed.TrySetResult();
            }
        }

        server.ListOverrideStatus = HttpStatusCode.ServiceUnavailable;
        harness.SyncService.StateChanged += OnStateChanged;
        try
        {
            harness.Session.ActivateSeafileSession(SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken));
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            harness.SyncService.StateChanged -= OnStateChanged;
            server.ListOverrideStatus = null;
        }
    }

    private static async Task WaitForConnectSyncIdleAsync(SeafileGallerySyncService syncService)
    {
        // Triggering or awaiting RefreshAsync acquires the same _syncLock used by background connect-sync,
        // guaranteeing deterministic completion without arbitrary sleeps.
        await syncService.RefreshAsync();
    }

    private static IReadOnlyList<StrokeData> CreateSampleStrokes()
    {
        return
        [
            new StrokeData(
                Guid.NewGuid(),
                [
                    new StrokePoint(0, 0, 0.5f),
                    new StrokePoint(20, 30, 0.7f),
                    new StrokePoint(40, 10, 0.5f)
                ],
                new DrawingStyle(new ColorRgba(15, 90, 220), 3.0))
        ];
    }

    private static byte[] CreateStampJsonBytes(Guid id, string title, double thickness = 3.0)
    {
        var stroke = new StrokeData(
            Guid.NewGuid(),
            [
                new StrokePoint(-15, -10, 0.5f),
                new StrokePoint(15, 10, 0.5f)
            ],
            new DrawingStyle(new ColorRgba(15, 90, 220), thickness));

        var stamp = new CustomStamp(
            id,
            title,
            30,
            20,
            [stroke],
            new DateTimeOffset(2026, 12, 26, 1, 30, 0, TimeSpan.Zero));

        return CustomStampJsonCodec.SerializeToUtf8Bytes(stamp);
    }

    private sealed class SyncHarness : IDisposable
    {
        private readonly string _pendingRoot;
        private readonly string _syncedIndexRoot;

        public InMemoryConnectionStore Store { get; }
        public FileCustomStampRepository LocalRepo { get; }
        public SeafileSessionService Session { get; }
        public SeafileGallerySyncService SyncService { get; }

        public SyncHarness(
            InMemoryConnectionStore store,
            FileCustomStampRepository localRepo,
            SeafileSessionService session,
            SeafileGallerySyncService syncService,
            string pendingRoot,
            string syncedIndexRoot)
        {
            Store = store;
            LocalRepo = localRepo;
            Session = session;
            SyncService = syncService;
            _pendingRoot = pendingRoot;
            _syncedIndexRoot = syncedIndexRoot;
        }

        public FilePendingStampQueue PendingQueue(Uri uri) => new(uri, _pendingRoot);
        public FileSyncedStampIndex SyncedIndex(Uri uri) => new(uri, _syncedIndexRoot);

        public void Dispose()
        {
            SyncService.Dispose();
            Session.Dispose();
        }
    }

    private sealed class InMemoryConnectionStore : IConnectionStore
    {
        private SeafileConnectionProfile? _profile;
        public int ForgetCount { get; private set; }

        public SeafileConnectionProfile? Load() => _profile;
        public void Save(SeafileConnectionProfile profile) => _profile = profile;

        public void Forget()
        {
            ForgetCount++;
            _profile = null;
        }
    }

    private sealed class ProbeAlbumSource : ICloudResourceSource
    {
        private readonly Func<CancellationToken, Task<IReadOnlyList<CloudResourceEntry>>> _onList;

        public ProbeAlbumSource(Func<CancellationToken, Task<IReadOnlyList<CloudResourceEntry>>> onList)
        {
            _onList = onList;
        }

        public string SourceDisplayName => "mock";

        public Task<IReadOnlyList<CloudResourceEntry>> ListAsync(
            string directoryPath,
            CancellationToken cancellationToken = default) => _onList(cancellationToken);

        public Task<CloudReadResult> ReadBytesAsync(
            CloudResourceEntry entry,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public void Dispose()
        {
        }
    }

    private sealed class MockSeafileServer
    {
        private readonly object _gate = new();
        private readonly Uri _baseUri;
        private readonly HashSet<string> _directories = new(StringComparer.Ordinal);
        private readonly Dictionary<string, RemoteFileRecord> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, byte[]> _pendingTransfers = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, int> _downloadCounts = new(StringComparer.Ordinal);
        private int _versionCounter;

        public MockSeafileServer(Uri baseUri, bool galleryDirExists)
        {
            _baseUri = baseUri;
            _directories.Add("/");
            if (galleryDirExists)
            {
                _directories.Add("/InkFlow");
                _directories.Add("/InkFlow/Gallery");
                _directories.Add("/InkFlow/Gallery/v1");
            }

            ApiHandler = new DelegateHttpMessageHandler(HandleApiAsync);
            TransferHandler = new DelegateHttpMessageHandler(HandleTransferAsync);
        }

        public HttpMessageHandler ApiHandler { get; }
        public HttpMessageHandler TransferHandler { get; }

        public List<RecordedHttpRequest> ApiRequests { get; } = [];
        public List<RecordedHttpRequest> TransferRequests { get; } = [];
        public List<string> MkdirPaths { get; } = [];
        public List<UploadRecord> UploadedRecords { get; } = [];
        public List<(string Path, string NewName)> RenameRequests { get; } = [];
        public int ListGalleryCalls { get; private set; }

        public HttpStatusCode? NextUploadStatus { get; set; }
        public Exception? NextUploadException { get; set; }
        public bool CorruptUploadedBytesOnNextUpload { get; set; }
        public HttpStatusCode? ListOverrideStatus { get; set; }
        public Exception? ListOverrideException { get; set; }
        public bool OmitSizeBytesInListing { get; set; }
        public int UploadDelayMs { get; set; }
        public Action<string>? OnApiRequest { get; set; }

        public void ClearLogs()
        {
            lock (_gate)
            {
                ApiRequests.Clear();
                TransferRequests.Clear();
                MkdirPaths.Clear();
                UploadedRecords.Clear();
                RenameRequests.Clear();
                ListGalleryCalls = 0;
            }
        }

        public void SeedRemoteFile(string fileName, byte[] bytes, string? version = null)
        {
            lock (_gate)
            {
                _directories.Add("/InkFlow");
                _directories.Add("/InkFlow/Gallery");
                _directories.Add("/InkFlow/Gallery/v1");
                var ver = version ?? $"v{++_versionCounter}";
                _files[fileName] = new RemoteFileRecord(fileName, (byte[])bytes.Clone(), ver, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
        }

        public void ExternalModifyRemoteFile(string fileName, byte[] newBytes, string? newVersion = null)
        {
            lock (_gate)
            {
                if (_files.TryGetValue(fileName, out var existing))
                {
                    _files[fileName] = existing with
                    {
                        Bytes = (byte[])newBytes.Clone(),
                        Version = newVersion ?? existing.Version
                    };
                }
            }
        }

        public bool RemoteFileExists(string fileName)
        {
            lock (_gate)
            {
                return _files.ContainsKey(fileName);
            }
        }

        public byte[] GetRemoteFileBytes(string fileName)
        {
            lock (_gate)
            {
                return (byte[])_files[fileName].Bytes.Clone();
            }
        }

        public int GetDownloadCount(string remotePath)
        {
            return _downloadCounts.GetValueOrDefault(remotePath, 0);
        }

        private async Task<HttpResponseMessage> HandleApiAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string? body = null;
            if (request.Content is not null)
            {
                body = await request.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }

            lock (_gate)
            {
                ApiRequests.Add(new RecordedHttpRequest(
                    request.Method,
                    request.RequestUri!,
                    request.Headers.Authorization?.Scheme,
                    request.Headers.Authorization?.Parameter,
                    body));
            }

            var uri = request.RequestUri!;
            OnApiRequest?.Invoke(uri.AbsolutePath);
            var queryPath = ExtractQueryPath(uri) ?? "/";

            if (uri.AbsolutePath.EndsWith("/dir/", StringComparison.Ordinal))
            {
                if (request.Method == HttpMethod.Get)
                {
                    if (string.Equals(queryPath, "/InkFlow/Gallery/v1/", StringComparison.Ordinal))
                    {
                        lock (_gate)
                        {
                            ListGalleryCalls++;
                        }

                        if (ListOverrideException is { } listEx)
                        {
                            throw listEx;
                        }

                        if (ListOverrideStatus is { } listStatus)
                        {
                            return new HttpResponseMessage(listStatus);
                        }
                    }

                    return HandleGetDir(queryPath);
                }

                if (request.Method == HttpMethod.Post && body == "operation=mkdir")
                {
                    lock (_gate)
                    {
                        _directories.Add(queryPath);
                        MkdirPaths.Add(queryPath);
                    }

                    return JsonResponse(HttpStatusCode.OK, "\"success\"");
                }
            }

            if (uri.AbsolutePath.EndsWith("/download-link/", StringComparison.Ordinal) &&
                request.Method == HttpMethod.Get)
            {
                var fileName = queryPath.StartsWith("/InkFlow/Gallery/v1/", StringComparison.Ordinal)
                    ? queryPath["/InkFlow/Gallery/v1/".Length..]
                    : queryPath;

                byte[]? bytesToServe;
                lock (_gate)
                {
                    bytesToServe = _files.TryGetValue(fileName, out var rec) ? (byte[])rec.Bytes.Clone() : null;
                }

                if (bytesToServe is null)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                var token = Guid.NewGuid().ToString("N");
                _pendingTransfers[token] = bytesToServe;
                _downloadCounts.AddOrUpdate(queryPath, 1, (_, c) => c + 1);
                return JsonResponse(HttpStatusCode.OK, $"\"/seafhttp/files/{token}/{Uri.EscapeDataString(fileName)}\"");
            }

            if (uri.AbsolutePath.EndsWith("/upload-link/", StringComparison.Ordinal) &&
                request.Method == HttpMethod.Get)
            {
                var token = Guid.NewGuid().ToString("N");
                return JsonResponse(HttpStatusCode.OK, $"\"/seafhttp/upload-aj/{token}\"");
            }

            if (uri.AbsolutePath.EndsWith("/file/", StringComparison.Ordinal))
            {
                var fileName = queryPath.StartsWith("/InkFlow/Gallery/v1/", StringComparison.Ordinal)
                    ? queryPath["/InkFlow/Gallery/v1/".Length..]
                    : string.Empty;

                if (request.Method == HttpMethod.Post && body is not null && body.StartsWith("operation=rename&", StringComparison.Ordinal))
                {
                    var newName = ExtractFormValue(body, "newname");
                    lock (_gate)
                    {
                        if (string.IsNullOrEmpty(newName) || !_files.TryGetValue(fileName, out var existing))
                        {
                            return new HttpResponseMessage(HttpStatusCode.NotFound);
                        }

                        _files.Remove(fileName);
                        _files[newName] = existing with
                        {
                            FileName = newName,
                            Version = $"v{++_versionCounter}"
                        };
                        RenameRequests.Add((queryPath, newName));
                    }

                    return JsonResponse(HttpStatusCode.OK, "\"success\"");
                }

                if (request.Method == HttpMethod.Delete)
                {
                    lock (_gate)
                    {
                        if (!_files.Remove(fileName))
                        {
                            return new HttpResponseMessage(HttpStatusCode.NotFound);
                        }
                    }

                    return JsonResponse(HttpStatusCode.OK, "\"success\"");
                }
            }

            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }

        private HttpResponseMessage HandleGetDir(string queryPath)
        {
            var normalizedNoSlash = queryPath == "/" ? "/" : queryPath.TrimEnd('/');
            lock (_gate)
            {
                if (!_directories.Contains(normalizedNoSlash))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                var items = new List<object>();

                if (normalizedNoSlash == "/InkFlow/Gallery/v1")
                {
                    foreach (var rec in _files.Values)
                    {
                        if (OmitSizeBytesInListing)
                        {
                            items.Add(new
                            {
                                type = "file",
                                name = rec.FileName,
                                mtime = rec.Mtime,
                                id = rec.Version
                            });
                        }
                        else
                        {
                            items.Add(new
                            {
                                type = "file",
                                name = rec.FileName,
                                mtime = rec.Mtime,
                                id = rec.Version,
                                size = rec.Bytes.LongLength
                            });
                        }
                    }
                }
                else
                {
                    var prefix = normalizedNoSlash == "/" ? "/" : $"{normalizedNoSlash}/";
                    foreach (var dir in _directories)
                    {
                        if (dir == normalizedNoSlash || !dir.StartsWith(prefix, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        var remainder = dir[prefix.Length..];
                        if (remainder.Length > 0 && !remainder.Contains('/'))
                        {
                            items.Add(new
                            {
                                type = "dir",
                                name = remainder,
                                mtime = 1700000000L
                            });
                        }
                    }
                }

                var payload = JsonSerializer.Serialize(new { dirent_list = items });
                return JsonResponse(HttpStatusCode.OK, payload);
            }
        }

        private async Task<HttpResponseMessage> HandleTransferAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (_gate)
            {
                TransferRequests.Add(new RecordedHttpRequest(
                    request.Method,
                    request.RequestUri!,
                    request.Headers.Authorization?.Scheme,
                    request.Headers.Authorization?.Parameter,
                    null));
            }

            if (request.Method == HttpMethod.Get)
            {
                var segments = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var token = segments.Length >= 3 ? segments[2] : string.Empty;
                if (!_pendingTransfers.TryRemove(token, out var bytes))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes)
                };
            }

            if (request.Method == HttpMethod.Post && request.Content is MultipartFormDataContent multipart)
            {
                if (UploadDelayMs > 0)
                {
                    await Task.Delay(UploadDelayMs, ct).ConfigureAwait(false);
                }

                if (NextUploadException is { } uploadEx)
                {
                    NextUploadException = null;
                    throw uploadEx;
                }

                if (NextUploadStatus is { } uploadStatus)
                {
                    NextUploadStatus = null;
                    return new HttpResponseMessage(uploadStatus);
                }

                string? parentDir = null;
                string? replace = null;
                string? fileName = null;
                string? contentType = null;
                byte[]? fileBytes = null;

                foreach (var part in multipart)
                {
                    var dispName = part.Headers.ContentDisposition?.Name?.Trim('"');
                    if (dispName == "parent_dir")
                    {
                        parentDir = await part.ReadAsStringAsync(ct).ConfigureAwait(false);
                    }
                    else if (dispName == "replace")
                    {
                        replace = await part.ReadAsStringAsync(ct).ConfigureAwait(false);
                    }
                    else if (dispName == "file")
                    {
                        fileName = part.Headers.ContentDisposition?.FileName?.Trim('"')
                                   ?? part.Headers.ContentDisposition?.FileNameStar;
                        contentType = part.Headers.ContentType?.MediaType;
                        fileBytes = await part.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    }
                }

                if (string.IsNullOrWhiteSpace(fileName) || fileBytes is null)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                var storedBytes = (byte[])fileBytes.Clone();
                if (CorruptUploadedBytesOnNextUpload)
                {
                    CorruptUploadedBytesOnNextUpload = false;
                    storedBytes[^1] ^= 0xFF;
                }

                lock (_gate)
                {
                    if (replace == "0" && _files.ContainsKey(fileName))
                    {
                        return new HttpResponseMessage(HttpStatusCode.Conflict);
                    }

                    UploadedRecords.Add(new UploadRecord(
                        parentDir ?? string.Empty,
                        replace ?? string.Empty,
                        fileName,
                        contentType ?? string.Empty,
                        (byte[])fileBytes.Clone()));

                    _files[fileName] = new RemoteFileRecord(
                        fileName,
                        storedBytes,
                        $"v{++_versionCounter}",
                        DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                }

                return JsonResponse(HttpStatusCode.OK, "[{\"name\":\"ok\"}]");
            }

            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }

        private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json)
        {
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }

        private static string? ExtractQueryPath(Uri uri)
        {
            var query = uri.Query.TrimStart('?');
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = pair.IndexOf('=');
                if (idx > 0 && pair[..idx] == "path")
                {
                    return Uri.UnescapeDataString(pair[(idx + 1)..]);
                }
            }

            return null;
        }

        private static string? ExtractFormValue(string formBody, string key)
        {
            foreach (var pair in formBody.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = pair.IndexOf('=');
                if (idx > 0 && pair[..idx] == key)
                {
                    return Uri.UnescapeDataString(pair[(idx + 1)..]);
                }
            }

            return null;
        }

        private sealed record RemoteFileRecord(string FileName, byte[] Bytes, string Version, long Mtime);
    }

    private sealed record RecordedHttpRequest(
        HttpMethod Method,
        Uri Uri,
        string? AuthorizationScheme,
        string? AuthorizationParameter,
        string? BodyText);

    private sealed record UploadRecord(
        string ParentDir,
        string Replace,
        string FileName,
        string ContentType,
        byte[] Bytes);

    private sealed class DelegateHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public DelegateHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return _handler(request, cancellationToken);
        }
    }
}
