using InkFlow.Core.Models;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;

namespace InkFlow.Platform.Sync;

public sealed class SeafileGallerySyncService : IGallerySyncService
{
    private readonly ISeafileSessionService _sessionService;
    private readonly ICustomStampRepository _localStampRepository;
    private readonly Func<Uri, IPendingStampQueue> _pendingQueueFactory;
    private readonly Func<Uri, FileSyncedStampIndex> _syncedIndexFactory;

    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly object _stateGate = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly CancellationToken _disposeToken;
    private readonly ByteLruCache _cache = new(
        GallerySyncLimits.MaxGalleryFiles,
        GallerySyncLimits.MaxGalleryTotalBytes);

    private readonly Dictionary<string, PendingFailureInfo> _pendingFailures =
        new(StringComparer.OrdinalIgnoreCase);

    private List<GalleryStampItem> _lastRemoteItems = [];
    private GallerySyncSnapshot _currentSnapshot;
    private long _sessionGeneration;
    private long _connectSyncHandledGeneration = -1;

    private Uri? _activeScopeUri;
    private IPendingStampQueue? _activePendingQueue;
    private FileSyncedStampIndex? _activeSyncedIndex;
    private bool _disposed;

    public SeafileGallerySyncService(
        ISeafileSessionService sessionService,
        ICustomStampRepository localStampRepository,
        Func<Uri, IPendingStampQueue>? pendingQueueFactory = null,
        Func<Uri, FileSyncedStampIndex>? syncedIndexFactory = null)
    {
        ArgumentNullException.ThrowIfNull(sessionService);
        ArgumentNullException.ThrowIfNull(localStampRepository);

        _sessionService = sessionService;
        _localStampRepository = localStampRepository;
        _pendingQueueFactory = pendingQueueFactory ?? (static uri => new FilePendingStampQueue(uri));
        _syncedIndexFactory = syncedIndexFactory ?? (static uri => new FileSyncedStampIndex(uri));
        _disposeToken = _disposeCts.Token;

        _currentSnapshot = BuildLocalOnlySnapshot(
            _sessionService.IsConnected,
            _sessionService.IsHttpsConnected);

        _sessionService.SessionChanged += OnSessionChanged;

        if (_sessionService.IsHttpsConnected)
        {
            var generation = Volatile.Read(ref _sessionGeneration);
            var sessionToken = _sessionService.SessionToken;
            ScheduleConnectSync(generation, sessionToken);
        }
    }

    public event EventHandler<GallerySyncSnapshot>? StateChanged;

    public GallerySyncSnapshot CurrentSnapshot
    {
        get
        {
            lock (_stateGate)
            {
                return _currentSnapshot;
            }
        }
    }

    public async Task<GallerySyncSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        try
        {
            await _syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed))
        {
            return CurrentSnapshot;
        }

        try
        {
            if (Volatile.Read(ref _disposed))
            {
                return CurrentSnapshot;
            }

            var (generation, profile, client, isConnected, isHttpsConnected, sessionToken) = CaptureSessionContext();
            if (!isHttpsConnected || client is null || profile is null)
            {
                var localSnapshot = BuildLocalOnlySnapshot(isConnected, isHttpsConnected: false);
                PublishSnapshotIfGenerationMatches(generation, localSnapshot);
                return CurrentSnapshot;
            }

            using var linkedCts = TryCreateLinkedCts(cancellationToken, sessionToken);
            if (linkedCts is null)
            {
                return CurrentSnapshot;
            }

            try
            {
                if (IsConnectSyncPending(generation))
                {
                    await SyncLocalStampsOnConnectCoreAsync(
                        generation,
                        client,
                        profile,
                        linkedCts.Token).ConfigureAwait(false);
                }
                else
                {
                    await RefreshCoreAsync(
                        generation,
                        client,
                        profile,
                        linkedCts.Token).ConfigureAwait(false);
                }

                return CurrentSnapshot;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                // Session switched, disconnected, or disposed mid-flight; keep the newer session's snapshot.
                return CurrentSnapshot;
            }
            catch (ObjectDisposedException) when (IsSessionOrServiceCancelled(sessionToken, linkedCts.Token))
            {
                // Client or service was disposed concurrently with session switch, disconnect, or Dispose().
                return CurrentSnapshot;
            }
        }
        finally
        {
            ReleaseSyncLockSafe();
        }
    }

    public async Task SyncLocalStampsOnConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        try
        {
            await _syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed))
        {
            return;
        }

        try
        {
            if (Volatile.Read(ref _disposed))
            {
                return;
            }

            var (generation, profile, client, isConnected, isHttpsConnected, sessionToken) = CaptureSessionContext();
            if (!isHttpsConnected || client is null || profile is null)
            {
                var localSnapshot = BuildLocalOnlySnapshot(isConnected, isHttpsConnected: false);
                PublishSnapshotIfGenerationMatches(generation, localSnapshot);
                return;
            }

            using var linkedCts = TryCreateLinkedCts(cancellationToken, sessionToken);
            if (linkedCts is null)
            {
                return;
            }

            try
            {
                await SyncLocalStampsOnConnectCoreAsync(
                    generation,
                    client,
                    profile,
                    linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                // Session switched, disconnected, or disposed.
            }
            catch (ObjectDisposedException) when (IsSessionOrServiceCancelled(sessionToken, linkedCts.Token))
            {
                // Client or service was disposed concurrently with session switch, disconnect, or Dispose().
            }
        }
        finally
        {
            ReleaseSyncLockSafe();
        }
    }

    public async Task<SyncOperationResult> SaveStampAsync(
        string title,
        IReadOnlyList<StrokeData> strokes,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        if (!StampFilenameCodec.ValidateTitle(title, out var normalizedTitle, out var validationError))
        {
            return new SyncOperationResult(SyncOperationStatus.Failed, validationError);
        }

        if (strokes is null || strokes.Count == 0)
        {
            return new SyncOperationResult(SyncOperationStatus.Failed, "无法保存空白笔迹图案。");
        }

        try
        {
            await _syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "保存操作已取消。");
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed))
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "保存操作已取消。");
        }

        try
        {
            if (Volatile.Read(ref _disposed))
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "保存操作已取消。");
            }

            var stamp = _localStampRepository.CreateFromStrokes(normalizedTitle, strokes);
            var (generation, profile, client, isConnected, isHttpsConnected, sessionToken) = CaptureSessionContext();

            if (!isHttpsConnected || client is null || profile is null)
            {
                var localSnapshot = BuildLocalOnlySnapshot(isConnected, isHttpsConnected: false);
                PublishSnapshotIfGenerationMatches(generation, localSnapshot);
                var localItem = FindItemByStampId(localSnapshot.Items, stamp.Id);
                return new SyncOperationResult(
                    SyncOperationStatus.LocalOnly,
                    isConnected
                        ? "已保存到本机（当前为 HTTP 连接，需 HTTPS 才可同步）。"
                        : "已保存到本机图案库。",
                    localItem);
            }

            var fileName = StampFilenameCodec.FormatRemoteFileName(stamp.Id, stamp.Name);
            var bytes = CustomStampJsonCodec.SerializeToUtf8Bytes(stamp);
            var pendingQueue = GetPendingQueue(profile.ServerUri);
            pendingQueue.Enqueue(fileName, bytes);

            using var linkedCts = TryCreateLinkedCts(cancellationToken, sessionToken);
            if (linkedCts is null)
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "同步操作已取消，图案已保留在待同步队列。");
            }

            try
            {
                return await UploadAndVerifyCoreAsync(
                    generation,
                    client,
                    profile,
                    stamp,
                    fileName,
                    bytes,
                    linkedCts.Token,
                    isRetry: false,
                    refreshSnapshot: true).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "同步操作已取消，图案已保留在待同步队列。");
            }
            catch (ObjectDisposedException) when (IsSessionOrServiceCancelled(sessionToken, linkedCts.Token))
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "同步操作已取消，图案已保留在待同步队列。");
            }
        }
        finally
        {
            ReleaseSyncLockSafe();
        }
    }

    public async Task<SyncOperationResult> RenameStampAsync(
        GalleryStampItem item,
        string newTitle,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        if (!StampFilenameCodec.ValidateTitle(newTitle, out var normalizedTitle, out var validationError))
        {
            return new SyncOperationResult(SyncOperationStatus.Failed, validationError);
        }

        var newFileName = StampFilenameCodec.FormatRemoteFileName(item.StampId, normalizedTitle);
        if (string.Equals(normalizedTitle, item.Title, StringComparison.Ordinal) &&
            (item.RemoteFileName is null ||
             string.Equals(item.RemoteFileName, newFileName, StringComparison.Ordinal)))
        {
            return new SyncOperationResult(SyncOperationStatus.Succeeded, "图案名称未发生变化。", item);
        }

        try
        {
            await _syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "重命名操作已取消。");
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed))
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "重命名操作已取消。");
        }

        try
        {
            if (Volatile.Read(ref _disposed))
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "重命名操作已取消。");
            }

            var (generation, profile, client, isConnected, isHttpsConnected, sessionToken) = CaptureSessionContext();

            if (item.RemotePath is null)
            {
                return await RenameLocalOrPendingCoreAsync(
                    item,
                    normalizedTitle,
                    newFileName,
                    generation,
                    profile,
                    client,
                    isConnected,
                    isHttpsConnected,
                    sessionToken,
                    cancellationToken).ConfigureAwait(false);
            }

            if (!isHttpsConnected || client is null || profile is null)
            {
                return new SyncOperationResult(
                    SyncOperationStatus.Failed,
                    "当前未连接到 HTTPS Seafile 服务器，无法重命名云端图案。");
            }

            using var linkedCts = TryCreateLinkedCts(cancellationToken, sessionToken);
            if (linkedCts is null)
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "重命名操作已取消。");
            }

            try
            {
                var syncedIndex = GetSyncedIndex(profile.ServerUri);
                var currentEntries = await ListGalleryFilesAllow404Async(client, linkedCts.Token).ConfigureAwait(false);

                var currentEntry = FindRemoteEntry(currentEntries, item.RemotePath, item.RemoteFileName);
                if (currentEntry is null)
                {
                    _cache.Remove(item.RemotePath, item.RemoteVersion);
                    await RefreshCoreAsync(generation, client, profile, linkedCts.Token).ConfigureAwait(false);
                    return new SyncOperationResult(
                        SyncOperationStatus.Conflict,
                        "图案已被其他设备修改或删除，已刷新列表。");
                }

                var collision = currentEntries.Any(e =>
                    !string.Equals(e.Path, currentEntry.Path, StringComparison.Ordinal) &&
                    string.Equals(e.Name, newFileName, StringComparison.OrdinalIgnoreCase));
                if (collision)
                {
                    return new SyncOperationResult(
                        SyncOperationStatus.Conflict,
                        $"云端已存在同名图案 \"{normalizedTitle}\"，无法重命名。");
                }

                // Always bypass _cache and re-read authoritative remote bytes before mutation.
                var freshRead = await client.ReadFileBytesAsync(currentEntry, linkedCts.Token).ConfigureAwait(false);
                if (!freshRead.Bytes.AsSpan().SequenceEqual(item.LastDisplayedBytes))
                {
                    _cache.Remove(item.RemotePath, item.RemoteVersion);
                    _cache.Remove(currentEntry.Path, currentEntry.Version);
                    var freshVersion = currentEntry.Version ?? freshRead.Version;
                    if (!string.IsNullOrWhiteSpace(freshVersion))
                    {
                        _cache.Set(currentEntry.Path, freshVersion, freshRead.Bytes);
                    }

                    await RefreshCoreAsync(generation, client, profile, linkedCts.Token).ConfigureAwait(false);
                    return new SyncOperationResult(
                        SyncOperationStatus.Conflict,
                        "图案已被其他设备修改或删除，已刷新列表。");
                }

                await client.RenameFileAsync(currentEntry.Path, newFileName, linkedCts.Token).ConfigureAwait(false);

                var postEntries = await ListGalleryFilesAllow404Async(client, linkedCts.Token).ConfigureAwait(false);
                var oldStillExists = postEntries.Any(e =>
                    string.Equals(e.Name, currentEntry.Name, StringComparison.Ordinal));
                var renamedEntry = postEntries.FirstOrDefault(e =>
                    string.Equals(e.Name, newFileName, StringComparison.OrdinalIgnoreCase));

                if (oldStillExists || renamedEntry is null)
                {
                    await RefreshCoreAsync(generation, client, profile, linkedCts.Token).ConfigureAwait(false);
                    return new SyncOperationResult(
                        SyncOperationStatus.Failed,
                        "重命名后未能确认云端文件状态，已刷新列表。");
                }

                _cache.Remove(item.RemotePath, item.RemoteVersion);
                _cache.Remove(currentEntry.Path, currentEntry.Version);
                var renamedVersion = renamedEntry.Version ?? freshRead.Version;
                if (!string.IsNullOrWhiteSpace(renamedVersion))
                {
                    _cache.Set(renamedEntry.Path, renamedVersion, freshRead.Bytes);
                }

                syncedIndex.RecordSynced(item.StampId, renamedEntry.Name);
                if (_localStampRepository.TryGetById(item.StampId, out _))
                {
                    _localStampRepository.Rename(item.StampId, normalizedTitle);
                }

                await RefreshCoreAsync(generation, client, profile, linkedCts.Token).ConfigureAwait(false);
                var updatedItem = FindRemoteItemByPath(CurrentSnapshot.Items, renamedEntry.Path)
                                  ?? FindItemByStampId(CurrentSnapshot.Items, item.StampId);

                return new SyncOperationResult(
                    SyncOperationStatus.Succeeded,
                    "已重命名图案并同步到云端。",
                    updatedItem);
            }
            catch (OperationCanceledException)
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "重命名操作已取消。");
            }
            catch (ObjectDisposedException) when (IsSessionOrServiceCancelled(sessionToken, linkedCts.Token))
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "重命名操作已取消。");
            }
            catch (CloudResourceException ex)
            {
                return new SyncOperationResult(SyncOperationStatus.Failed, FormatCloudError(ex));
            }
        }
        finally
        {
            ReleaseSyncLockSafe();
        }
    }

    public async Task<SyncOperationResult> DeleteStampAsync(
        GalleryStampItem item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        try
        {
            await _syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "删除操作已取消。");
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed))
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "删除操作已取消。");
        }

        try
        {
            if (Volatile.Read(ref _disposed))
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "删除操作已取消。");
            }

            var (generation, profile, client, isConnected, isHttpsConnected, sessionToken) = CaptureSessionContext();

            if (item.RemotePath is null)
            {
                if (item.PendingFileName is not null && profile is not null)
                {
                    var pendingQueue = GetPendingQueue(profile.ServerUri);
                    pendingQueue.Remove(item.PendingFileName);
                    ClearPendingFailure(item.PendingFileName);
                }

                _localStampRepository.Delete(item.StampId);

                if (isHttpsConnected && client is not null && profile is not null)
                {
                    using var refreshCts = TryCreateLinkedCts(cancellationToken, sessionToken);
                    if (refreshCts is null)
                    {
                        return new SyncOperationResult(SyncOperationStatus.Cancelled, "删除操作已取消。");
                    }

                    try
                    {
                        await RefreshCoreAsync(generation, client, profile, refreshCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return new SyncOperationResult(SyncOperationStatus.Cancelled, "删除操作已取消。");
                    }
                    catch (ObjectDisposedException) when (IsSessionOrServiceCancelled(sessionToken, refreshCts.Token))
                    {
                        return new SyncOperationResult(SyncOperationStatus.Cancelled, "删除操作已取消。");
                    }
                }
                else
                {
                    var localSnapshot = BuildLocalOnlySnapshot(isConnected, isHttpsConnected: false);
                    PublishSnapshotIfGenerationMatches(generation, localSnapshot);
                }

                return new SyncOperationResult(SyncOperationStatus.Succeeded, "已删除本机待同步图案。");
            }

            if (!isHttpsConnected || client is null || profile is null)
            {
                return new SyncOperationResult(
                    SyncOperationStatus.Failed,
                    "当前未连接到 HTTPS Seafile 服务器，无法删除云端图案。");
            }

            using var linkedCts = TryCreateLinkedCts(cancellationToken, sessionToken);
            if (linkedCts is null)
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "删除操作已取消。");
            }

            try
            {
                var syncedIndex = GetSyncedIndex(profile.ServerUri);
                var currentEntries = await ListGalleryFilesAllow404Async(client, linkedCts.Token).ConfigureAwait(false);

                var currentEntry = FindRemoteEntry(currentEntries, item.RemotePath, item.RemoteFileName);
                if (currentEntry is null)
                {
                    _cache.Remove(item.RemotePath, item.RemoteVersion);
                    await RefreshCoreAsync(generation, client, profile, linkedCts.Token).ConfigureAwait(false);
                    return new SyncOperationResult(
                        SyncOperationStatus.Conflict,
                        "图案已被其他设备修改或删除，已刷新列表。");
                }

                // Always bypass _cache and re-read authoritative remote bytes before delete.
                var freshRead = await client.ReadFileBytesAsync(currentEntry, linkedCts.Token).ConfigureAwait(false);
                if (!freshRead.Bytes.AsSpan().SequenceEqual(item.LastDisplayedBytes))
                {
                    _cache.Remove(item.RemotePath, item.RemoteVersion);
                    _cache.Remove(currentEntry.Path, currentEntry.Version);
                    var freshVersion = currentEntry.Version ?? freshRead.Version;
                    if (!string.IsNullOrWhiteSpace(freshVersion))
                    {
                        _cache.Set(currentEntry.Path, freshVersion, freshRead.Bytes);
                    }

                    await RefreshCoreAsync(generation, client, profile, linkedCts.Token).ConfigureAwait(false);
                    return new SyncOperationResult(
                        SyncOperationStatus.Conflict,
                        "图案已被其他设备修改或删除，已刷新列表。");
                }

                await client.DeleteFileAsync(currentEntry.Path, linkedCts.Token).ConfigureAwait(false);

                var postEntries = await ListGalleryFilesAllow404Async(client, linkedCts.Token).ConfigureAwait(false);
                var stillExists = postEntries.Any(e =>
                    string.Equals(e.Name, currentEntry.Name, StringComparison.OrdinalIgnoreCase));

                if (stillExists)
                {
                    await RefreshCoreAsync(generation, client, profile, linkedCts.Token).ConfigureAwait(false);
                    return new SyncOperationResult(
                        SyncOperationStatus.Failed,
                        "删除后云端文件仍存在，已刷新列表。");
                }

                _cache.Remove(item.RemotePath, item.RemoteVersion);
                _cache.Remove(currentEntry.Path, currentEntry.Version);
                syncedIndex.Remove(item.StampId);
                _localStampRepository.Delete(item.StampId);

                await RefreshCoreAsync(generation, client, profile, linkedCts.Token).ConfigureAwait(false);

                return new SyncOperationResult(SyncOperationStatus.Succeeded, "已从云端和本机删除图案。");
            }
            catch (OperationCanceledException)
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "删除操作已取消。");
            }
            catch (ObjectDisposedException) when (IsSessionOrServiceCancelled(sessionToken, linkedCts.Token))
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "删除操作已取消。");
            }
            catch (CloudResourceException ex)
            {
                return new SyncOperationResult(SyncOperationStatus.Failed, FormatCloudError(ex));
            }
        }
        finally
        {
            ReleaseSyncLockSafe();
        }
    }

    public async Task<SyncOperationResult> RetryPendingAsync(
        GalleryStampItem item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        try
        {
            await _syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "重试同步已取消。");
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed))
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "重试同步已取消。");
        }

        try
        {
            if (Volatile.Read(ref _disposed))
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "重试同步已取消。");
            }

            var (generation, profile, client, _, isHttpsConnected, sessionToken) = CaptureSessionContext();
            if (!isHttpsConnected || client is null || profile is null)
            {
                return new SyncOperationResult(
                    SyncOperationStatus.Failed,
                    "当前未连接到 HTTPS Seafile 服务器，无法重试同步。");
            }

            if (!StampFilenameCodec.ValidateTitle(item.Title, out var normalizedTitle, out var validationError))
            {
                return new SyncOperationResult(SyncOperationStatus.Failed, validationError, item);
            }

            var pendingQueue = GetPendingQueue(profile.ServerUri);
            var stampToUpload = item.Stamp.Name == normalizedTitle
                ? item.Stamp
                : item.Stamp with { Name = normalizedTitle };

            string fileName;
            byte[] bytes;

            if (!string.IsNullOrWhiteSpace(item.PendingFileName) &&
                StampFilenameCodec.TryParseRemoteFileName(item.PendingFileName, out var parsedPending))
            {
                fileName = parsedPending.FileName;
                var existingPending = pendingQueue.ListAll()
                    .FirstOrDefault(p => string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase));

                if (existingPending is not null)
                {
                    bytes = existingPending.JsonBytes;
                }
                else
                {
                    bytes = item.LastDisplayedBytes.Length > 0
                        ? item.LastDisplayedBytes
                        : CustomStampJsonCodec.SerializeToUtf8Bytes(stampToUpload);
                    pendingQueue.Enqueue(fileName, bytes);
                }
            }
            else
            {
                fileName = StampFilenameCodec.FormatRemoteFileName(stampToUpload.Id, stampToUpload.Name);
                bytes = CustomStampJsonCodec.SerializeToUtf8Bytes(stampToUpload);
                pendingQueue.Enqueue(fileName, bytes);
            }

            using var linkedCts = TryCreateLinkedCts(cancellationToken, sessionToken);
            if (linkedCts is null)
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "重试同步已取消。");
            }

            try
            {
                return await UploadAndVerifyCoreAsync(
                    generation,
                    client,
                    profile,
                    stampToUpload,
                    fileName,
                    bytes,
                    linkedCts.Token,
                    isRetry: true,
                    refreshSnapshot: true).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "重试同步已取消。");
            }
            catch (ObjectDisposedException) when (IsSessionOrServiceCancelled(sessionToken, linkedCts.Token))
            {
                return new SyncOperationResult(SyncOperationStatus.Cancelled, "重试同步已取消。");
            }
        }
        finally
        {
            ReleaseSyncLockSafe();
        }
    }

    public void Dispose()
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _lastRemoteItems.Clear();
            _pendingFailures.Clear();

            try
            {
                _disposeCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Ignore if already disposed.
            }
        }

        _sessionService.SessionChanged -= OnSessionChanged;
        _cache.Clear();

        _disposeCts.Dispose();
        _syncLock.Dispose();
    }

    private void OnSessionChanged(object? sender, SeafileSessionChangedEventArgs e)
    {
        long generation;
        GallerySyncSnapshot immediateSnapshot;
        var isHttps = _sessionService.IsHttpsConnected;
        var isConnected = _sessionService.IsConnected;
        var sessionToken = _sessionService.SessionToken;

        _cache.Clear();

        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _sessionGeneration++;
            generation = _sessionGeneration;
            _connectSyncHandledGeneration = -1;
            _lastRemoteItems = [];
            _pendingFailures.Clear();
            _activeScopeUri = null;
            _activePendingQueue = null;
            _activeSyncedIndex = null;

            immediateSnapshot = isHttps
                ? BuildConnectingSnapshot()
                : BuildLocalOnlySnapshot(isConnected, isHttpsConnected: false);

            _currentSnapshot = immediateSnapshot;
        }

        StateChanged?.Invoke(this, immediateSnapshot);

        if (isHttps)
        {
            ScheduleConnectSync(generation, sessionToken);
        }
    }

    private void ScheduleConnectSync(long expectedGeneration, CancellationToken sessionToken)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await RunAutoConnectSyncIfPendingAsync(expectedGeneration, sessionToken).ConfigureAwait(false);
            }
            catch
            {
                // Background connect-sync failures are reflected via CurrentSnapshot / StateChanged.
            }
        });
    }

    private async Task RunAutoConnectSyncIfPendingAsync(long expectedGeneration, CancellationToken sessionToken)
    {
        if (Volatile.Read(ref _disposed) || sessionToken.IsCancellationRequested || _disposeToken.IsCancellationRequested)
        {
            return;
        }

        using var linkedCts = TryCreateLinkedCts(sessionToken);
        if (linkedCts is null)
        {
            return;
        }

        try
        {
            await _syncLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ObjectDisposedException) when (IsSessionOrServiceCancelled(sessionToken, linkedCts.Token))
        {
            return;
        }

        try
        {
            if (Volatile.Read(ref _disposed) || linkedCts.Token.IsCancellationRequested)
            {
                return;
            }

            var (currentGeneration, profile, client, _, isHttpsConnected, currentToken) = CaptureSessionContext();
            if (currentGeneration != expectedGeneration ||
                !isHttpsConnected ||
                client is null ||
                profile is null ||
                currentToken.IsCancellationRequested)
            {
                return;
            }

            if (!IsConnectSyncPending(currentGeneration))
            {
                return;
            }

            await SyncLocalStampsOnConnectCoreAsync(
                currentGeneration,
                client,
                profile,
                linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on quick disconnect/switch/dispose.
        }
        catch (ObjectDisposedException) when (IsSessionOrServiceCancelled(sessionToken, linkedCts.Token))
        {
            // Expected when client or service is disposed concurrently.
        }
        finally
        {
            ReleaseSyncLockSafe();
        }
    }

    private async Task SyncLocalStampsOnConnectCoreAsync(
        long generation,
        ISeafileGalleryClient client,
        SeafileConnectionProfile profile,
        CancellationToken linkedCt)
    {
        var initialRefreshOk = await RefreshCoreAsync(generation, client, profile, linkedCt).ConfigureAwait(false);
        if (!initialRefreshOk)
        {
            return;
        }

        var pendingQueue = GetPendingQueue(profile.ServerUri);
        var syncedIndex = GetSyncedIndex(profile.ServerUri);

        // Retry any pending items queued for this server scope.
        foreach (var pending in pendingQueue.ListAll())
        {
            linkedCt.ThrowIfCancellationRequested();

            if (!CustomStampJsonCodec.TryDeserialize(
                    pending.JsonBytes,
                    out var pendingStamp,
                    authoritativeTitle: pending.Title) ||
                pendingStamp is null)
            {
                continue;
            }

            _ = await UploadAndVerifyCoreAsync(
                generation,
                client,
                profile,
                pendingStamp,
                pending.FileName,
                pending.JsonBytes,
                linkedCt,
                isRetry: true,
                refreshSnapshot: false).ConfigureAwait(false);
        }

        // Auto-upload pre-existing local stamps never synced to this server and not already in PendingQueue.
        var pendingIds = new HashSet<Guid>(pendingQueue.ListAll().Select(static p => p.StampId));
        var localStamps = _localStampRepository.ListAll();

        foreach (var localStamp in localStamps)
        {
            linkedCt.ThrowIfCancellationRequested();

            if (syncedIndex.Contains(localStamp.Id) || pendingIds.Contains(localStamp.Id))
            {
                continue;
            }

            if (!StampFilenameCodec.ValidateTitle(localStamp.Name, out var normalizedTitle, out _))
            {
                // Invalid-title local stamps cannot be uploaded yet; RefreshCoreAsync surfaces them as SyncFailed.
                continue;
            }

            var stampToUpload = localStamp.Name == normalizedTitle
                ? localStamp
                : localStamp with { Name = normalizedTitle };

            var fileName = StampFilenameCodec.FormatRemoteFileName(stampToUpload.Id, stampToUpload.Name);
            var bytes = CustomStampJsonCodec.SerializeToUtf8Bytes(stampToUpload);
            pendingQueue.Enqueue(fileName, bytes);
            pendingIds.Add(stampToUpload.Id);

            _ = await UploadAndVerifyCoreAsync(
                generation,
                client,
                profile,
                stampToUpload,
                fileName,
                bytes,
                linkedCt,
                isRetry: false,
                refreshSnapshot: false).ConfigureAwait(false);
        }

        // _syncLock serializes all entry points. Leave the scan pending if the initial
        // listing failed or the scan was cancelled. Individual failures stay queued.
        linkedCt.ThrowIfCancellationRequested();
        lock (_stateGate)
        {
            if (_disposed || generation != _sessionGeneration)
            {
                return;
            }

            _connectSyncHandledGeneration = generation;
        }

        await RefreshCoreAsync(generation, client, profile, linkedCt).ConfigureAwait(false);
    }

    private async Task<bool> RefreshCoreAsync(
        long generation,
        ISeafileGalleryClient client,
        SeafileConnectionProfile profile,
        CancellationToken linkedCt)
    {
        var pendingQueue = GetPendingQueue(profile.ServerUri);
        var syncedIndex = GetSyncedIndex(profile.ServerUri);

        IReadOnlyList<CloudResourceEntry> remoteEntries;
        try
        {
            remoteEntries = await ListGalleryFilesAllow404Async(client, linkedCt).ConfigureAwait(false);
        }
        catch (CloudResourceException ex)
        {
            PublishRetainedErrorSnapshot(generation, profile.ServerUri, FormatCloudError(ex));
            return false;
        }

        if (remoteEntries.Count > GallerySyncLimits.MaxGalleryFiles)
        {
            PublishRetainedErrorSnapshot(
                generation,
                profile.ServerUri,
                $"云端图案数量超过 {GallerySyncLimits.MaxGalleryFiles} 个上限");
            return false;
        }

        long totalRemoteBytes = 0;
        var skippedCount = 0;
        var parsedRemoteItems = new List<GalleryStampItem>(remoteEntries.Count);

        foreach (var entry in remoteEntries)
        {
            linkedCt.ThrowIfCancellationRequested();

            byte[] bytes;
            string? resolvedVersion = entry.Version;

            if (!_cache.TryGet(entry.Path, entry.Version, out bytes))
            {
                CloudReadResult readResult;
                try
                {
                    readResult = await client.ReadFileBytesAsync(entry, linkedCt).ConfigureAwait(false);
                }
                catch (CloudResourceException ex)
                {
                    PublishRetainedErrorSnapshot(generation, profile.ServerUri, FormatCloudError(ex));
                    return false;
                }

                bytes = readResult.Bytes;
                resolvedVersion ??= readResult.Version;
                if (!string.IsNullOrWhiteSpace(resolvedVersion))
                {
                    _cache.Set(entry.Path, resolvedVersion, bytes);
                }
            }

            totalRemoteBytes += entry.SizeBytes ?? bytes.LongLength;
            if (totalRemoteBytes > GallerySyncLimits.MaxGalleryTotalBytes)
            {
                PublishRetainedErrorSnapshot(
                    generation,
                    profile.ServerUri,
                    "云端图案总大小超过 48 MiB 上限");
                return false;
            }

            if (!StampFilenameCodec.TryParseRemoteFileName(entry.Name, out var parsedName))
            {
                skippedCount++;
                continue;
            }

            if (!CustomStampJsonCodec.TryDeserialize(
                    bytes,
                    out var stamp,
                    authoritativeTitle: parsedName.Title) ||
                stamp is null)
            {
                skippedCount++;
                continue;
            }

            if (stamp.Id != parsedName.Id)
            {
                stamp = stamp with { Id = parsedName.Id };
            }

            parsedRemoteItems.Add(new GalleryStampItem(
                StampId: stamp.Id,
                Title: parsedName.Title,
                Stamp: stamp,
                RemoteFileName: entry.Name,
                RemotePath: entry.Path,
                RemoteVersion: resolvedVersion,
                PendingFileName: null,
                LastDisplayedBytes: bytes,
                SyncState: StampSyncState.Synced,
                ErrorDetail: null));
        }

        var snapshot = BuildMergedRemoteSnapshot(
            parsedRemoteItems,
            pendingQueue,
            syncedIndex,
            hasError: false,
            errorStatusPrefix: null,
            skippedCount: skippedCount);

        lock (_stateGate)
        {
            if (_disposed || generation != _sessionGeneration)
            {
                return false;
            }

            _lastRemoteItems = parsedRemoteItems;
            _currentSnapshot = snapshot;
        }

        StateChanged?.Invoke(this, snapshot);
        return true;
    }

    private async Task<SyncOperationResult> UploadAndVerifyCoreAsync(
        long generation,
        ISeafileGalleryClient client,
        SeafileConnectionProfile profile,
        CustomStamp stamp,
        string fileName,
        byte[] bytes,
        CancellationToken linkedCt,
        bool isRetry,
        bool refreshSnapshot)
    {
        var pendingQueue = GetPendingQueue(profile.ServerUri);
        var syncedIndex = GetSyncedIndex(profile.ServerUri);
        var failureStatus = isRetry ? SyncOperationStatus.Failed : SyncOperationStatus.PendingSaved;

        if (bytes.Length > GallerySyncLimits.MaxSingleFileBytes)
        {
            var msg = $"单个图案文件超过 {GallerySyncLimits.MaxSingleFileBytes / (1024 * 1024)} MiB 上限。";
            RecordPendingFailure(fileName, StampSyncState.SyncFailed, msg);
            if (refreshSnapshot)
            {
                PublishRetainedErrorSnapshot(generation, profile.ServerUri, msg);
            }

            return new SyncOperationResult(failureStatus, msg);
        }

        try
        {
            var existingEntries = await client.EnsureDirectoryAsync(linkedCt).ConfigureAwait(false);

            var existingSameName = existingEntries.FirstOrDefault(e =>
                string.Equals(e.Name, fileName, StringComparison.OrdinalIgnoreCase));

            if (existingSameName is not null)
            {
                var remoteRead = await client.ReadFileBytesAsync(existingSameName, linkedCt).ConfigureAwait(false);
                if (remoteRead.Bytes.AsSpan().SequenceEqual(bytes))
                {
                    pendingQueue.TryRemoveIfBytesMatch(fileName, bytes);
                    ClearPendingFailure(fileName);

                    var existingVersion = existingSameName.Version ?? remoteRead.Version;
                    if (!string.IsNullOrWhiteSpace(existingVersion))
                    {
                        _cache.Set(existingSameName.Path, existingVersion, bytes);
                    }

                    syncedIndex.RecordSynced(stamp.Id, existingSameName.Name);

                    if (refreshSnapshot)
                    {
                        await RefreshCoreAsync(generation, client, profile, linkedCt).ConfigureAwait(false);
                    }

                    var syncedItem = FindItemByStampId(CurrentSnapshot.Items, stamp.Id);
                    return new SyncOperationResult(
                        SyncOperationStatus.Succeeded,
                        "已同步到 Seafile 图案库。",
                        syncedItem);
                }

                const string conflictMsg = "云端已存在同名但内容不同的图案，已保留冲突项，未覆盖云端文件。";
                RecordPendingFailure(fileName, StampSyncState.Conflict, conflictMsg);

                if (refreshSnapshot)
                {
                    await RefreshCoreAsync(generation, client, profile, linkedCt).ConfigureAwait(false);
                }

                var conflictItem = FindPendingItemByFileName(CurrentSnapshot.Items, fileName);
                return new SyncOperationResult(SyncOperationStatus.Conflict, conflictMsg, conflictItem);
            }

            if (existingEntries.Count >= GallerySyncLimits.MaxGalleryFiles)
            {
                var countMsg = $"云端图案数量已达 {GallerySyncLimits.MaxGalleryFiles} 个上限，无法继续上传。";
                RecordPendingFailure(fileName, StampSyncState.SyncFailed, countMsg);
                if (refreshSnapshot)
                {
                    PublishRetainedErrorSnapshot(generation, profile.ServerUri, countMsg);
                }

                return new SyncOperationResult(failureStatus, countMsg);
            }

            long totalRemoteBytes = 0;
            foreach (var entry in existingEntries)
            {
                linkedCt.ThrowIfCancellationRequested();

                if (entry.SizeBytes is { } size)
                {
                    totalRemoteBytes += size;
                }
                else if (_cache.TryGet(entry.Path, entry.Version, out var cachedBytes))
                {
                    totalRemoteBytes += cachedBytes.LongLength;
                }
                else
                {
                    var entryRead = await client.ReadFileBytesAsync(entry, linkedCt).ConfigureAwait(false);
                    var entryVersion = entry.Version ?? entryRead.Version;
                    if (!string.IsNullOrWhiteSpace(entryVersion))
                    {
                        _cache.Set(entry.Path, entryVersion, entryRead.Bytes);
                    }

                    totalRemoteBytes += entryRead.Bytes.LongLength;
                }
            }

            if (totalRemoteBytes + bytes.LongLength > GallerySyncLimits.MaxGalleryTotalBytes)
            {
                const string sizeMsg = "云端图案总大小将超过 48 MiB 上限，无法继续上传。";
                RecordPendingFailure(fileName, StampSyncState.SyncFailed, sizeMsg);
                if (refreshSnapshot)
                {
                    PublishRetainedErrorSnapshot(generation, profile.ServerUri, sizeMsg);
                }

                return new SyncOperationResult(failureStatus, sizeMsg);
            }

            await client.UploadFileAsync(fileName, bytes, linkedCt).ConfigureAwait(false);

            var postEntries = await client.ListGalleryFilesAsync(linkedCt).ConfigureAwait(false);
            var uploadedEntry = postEntries.FirstOrDefault(e =>
                string.Equals(e.Name, fileName, StringComparison.OrdinalIgnoreCase));

            if (uploadedEntry is null)
            {
                const string missingVerifyMsg = "上传后未在云端目录确认到图案文件，已保留待同步状态。";
                RecordPendingFailure(fileName, StampSyncState.SyncFailed, missingVerifyMsg);
                if (refreshSnapshot)
                {
                    await RefreshCoreAsync(generation, client, profile, linkedCt).ConfigureAwait(false);
                }

                return new SyncOperationResult(failureStatus, missingVerifyMsg);
            }

            var verifiedRead = await client.ReadFileBytesAsync(uploadedEntry, linkedCt).ConfigureAwait(false);
            if (!verifiedRead.Bytes.AsSpan().SequenceEqual(bytes))
            {
                const string mismatchVerifyMsg = "上传后字节校验不一致，已保留待同步状态。";
                RecordPendingFailure(fileName, StampSyncState.SyncFailed, mismatchVerifyMsg);
                if (refreshSnapshot)
                {
                    await RefreshCoreAsync(generation, client, profile, linkedCt).ConfigureAwait(false);
                }

                return new SyncOperationResult(failureStatus, mismatchVerifyMsg);
            }

            pendingQueue.TryRemoveIfBytesMatch(fileName, bytes);
            ClearPendingFailure(fileName);

            var uploadedVersion = uploadedEntry.Version ?? verifiedRead.Version;
            if (!string.IsNullOrWhiteSpace(uploadedVersion))
            {
                _cache.Set(uploadedEntry.Path, uploadedVersion, bytes);
            }

            syncedIndex.RecordSynced(stamp.Id, uploadedEntry.Name);

            if (refreshSnapshot)
            {
                await RefreshCoreAsync(generation, client, profile, linkedCt).ConfigureAwait(false);
            }

            var uploadedItem = FindRemoteItemByPath(CurrentSnapshot.Items, uploadedEntry.Path)
                               ?? FindItemByStampId(CurrentSnapshot.Items, stamp.Id);

            return new SyncOperationResult(
                SyncOperationStatus.Succeeded,
                "已保存并同步到 Seafile 图案库。",
                uploadedItem);
        }
        catch (CloudResourceException ex)
        {
            var errMsg = FormatCloudError(ex);
            RecordPendingFailure(fileName, StampSyncState.SyncFailed, errMsg);
            if (refreshSnapshot)
            {
                PublishRetainedErrorSnapshot(generation, profile.ServerUri, errMsg);
            }

            var pendingItem = FindPendingItemByFileName(CurrentSnapshot.Items, fileName);
            return new SyncOperationResult(failureStatus, errMsg, pendingItem);
        }
    }

    private async Task<SyncOperationResult> RenameLocalOrPendingCoreAsync(
        GalleryStampItem item,
        string normalizedTitle,
        string newFileName,
        long generation,
        SeafileConnectionProfile? profile,
        ISeafileGalleryClient? client,
        bool isConnected,
        bool isHttpsConnected,
        CancellationToken sessionToken,
        CancellationToken callerCt)
    {
        CustomStamp updatedStamp;
        if (_localStampRepository.TryGetById(item.StampId, out var existingLocal) && existingLocal is not null)
        {
            _localStampRepository.Rename(item.StampId, normalizedTitle);
            updatedStamp = _localStampRepository.TryGetById(item.StampId, out var reloaded) && reloaded is not null
                ? reloaded
                : existingLocal with { Name = normalizedTitle };
        }
        else
        {
            updatedStamp = item.Stamp with { Name = normalizedTitle };
            _localStampRepository.Save(updatedStamp);
        }

        if (item.PendingFileName is not null && profile is not null)
        {
            var existingPendingQueue = GetPendingQueue(profile.ServerUri);
            existingPendingQueue.Remove(item.PendingFileName);
            ClearPendingFailure(item.PendingFileName);
        }

        if (!isHttpsConnected || client is null || profile is null)
        {
            var localSnapshot = BuildLocalOnlySnapshot(isConnected, isHttpsConnected: false);
            PublishSnapshotIfGenerationMatches(generation, localSnapshot);
            var localItem = FindItemByStampId(localSnapshot.Items, updatedStamp.Id);
            return new SyncOperationResult(SyncOperationStatus.LocalOnly, "已在本机重命名图案。", localItem);
        }

        var pendingQueue = GetPendingQueue(profile.ServerUri);
        var newBytes = CustomStampJsonCodec.SerializeToUtf8Bytes(updatedStamp);
        pendingQueue.Enqueue(newFileName, newBytes);

        using var linkedCts = TryCreateLinkedCts(callerCt, sessionToken);
        if (linkedCts is null)
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "重命名同步已取消。");
        }

        try
        {
            return await UploadAndVerifyCoreAsync(
                generation,
                client,
                profile,
                updatedStamp,
                newFileName,
                newBytes,
                linkedCts.Token,
                isRetry: false,
                refreshSnapshot: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "重命名同步已取消。");
        }
        catch (ObjectDisposedException) when (IsSessionOrServiceCancelled(sessionToken, linkedCts.Token))
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "重命名同步已取消。");
        }
    }

    private GallerySyncSnapshot BuildMergedRemoteSnapshot(
        IReadOnlyList<GalleryStampItem> remoteItems,
        IPendingStampQueue pendingQueue,
        FileSyncedStampIndex syncedIndex,
        bool hasError,
        string? errorStatusPrefix,
        int skippedCount = 0)
    {
        var remoteByFileName = new Dictionary<string, GalleryStampItem>(StringComparer.OrdinalIgnoreCase);
        var representedStampIds = new HashSet<Guid>();

        foreach (var remoteItem in remoteItems)
        {
            if (!string.IsNullOrWhiteSpace(remoteItem.RemoteFileName))
            {
                remoteByFileName[remoteItem.RemoteFileName] = remoteItem;
            }

            representedStampIds.Add(remoteItem.StampId);
        }

        var unsyncedItems = new List<GalleryStampItem>();
        foreach (var pending in pendingQueue.ListAll())
        {
            if (remoteByFileName.TryGetValue(pending.FileName, out var remoteMatch))
            {
                if (pending.JsonBytes.AsSpan().SequenceEqual(remoteMatch.LastDisplayedBytes))
                {
                    pendingQueue.TryRemoveIfBytesMatch(pending.FileName, remoteMatch.LastDisplayedBytes);
                    syncedIndex.RecordSynced(remoteMatch.StampId, remoteMatch.RemoteFileName!);
                    ClearPendingFailure(pending.FileName);
                    continue;
                }

                if (!CustomStampJsonCodec.TryDeserialize(
                        pending.JsonBytes,
                        out var conflictStamp,
                        authoritativeTitle: pending.Title) ||
                    conflictStamp is null)
                {
                    continue;
                }

                unsyncedItems.Add(new GalleryStampItem(
                    StampId: pending.StampId,
                    Title: pending.Title,
                    Stamp: conflictStamp,
                    RemoteFileName: null,
                    RemotePath: null,
                    RemoteVersion: null,
                    PendingFileName: pending.FileName,
                    LastDisplayedBytes: pending.JsonBytes,
                    SyncState: StampSyncState.Conflict,
                    ErrorDetail: "云端已存在同名但内容不同的图案，请重命名或删除此待同步版本。"));

                representedStampIds.Add(pending.StampId);
                continue;
            }

            if (!CustomStampJsonCodec.TryDeserialize(
                    pending.JsonBytes,
                    out var pendingStamp,
                    authoritativeTitle: pending.Title) ||
                pendingStamp is null)
            {
                continue;
            }

            var pendingState = StampSyncState.PendingSync;
            string? pendingError = null;
            if (TryGetPendingFailure(pending.FileName, out var failureInfo))
            {
                pendingState = failureInfo.State;
                pendingError = failureInfo.Detail;
            }

            unsyncedItems.Add(new GalleryStampItem(
                StampId: pending.StampId,
                Title: pending.Title,
                Stamp: pendingStamp,
                RemoteFileName: null,
                RemotePath: null,
                RemoteVersion: null,
                PendingFileName: pending.FileName,
                LastDisplayedBytes: pending.JsonBytes,
                SyncState: pendingState,
                ErrorDetail: pendingError));

            representedStampIds.Add(pending.StampId);
        }

        foreach (var localStamp in _localStampRepository.ListAll())
        {
            if (representedStampIds.Contains(localStamp.Id))
            {
                continue;
            }

            if (syncedIndex.Contains(localStamp.Id))
            {
                // Previously synced to this server and deleted remotely -> do not resurrect.
                continue;
            }

            var localBytes = CustomStampJsonCodec.SerializeToUtf8Bytes(localStamp);
            if (!StampFilenameCodec.ValidateTitle(localStamp.Name, out _, out var validationError))
            {
                unsyncedItems.Add(new GalleryStampItem(
                    StampId: localStamp.Id,
                    Title: localStamp.Name,
                    Stamp: localStamp,
                    RemoteFileName: null,
                    RemotePath: null,
                    RemoteVersion: null,
                    PendingFileName: null,
                    LastDisplayedBytes: localBytes,
                    SyncState: StampSyncState.SyncFailed,
                    ErrorDetail: validationError));
            }
            else
            {
                unsyncedItems.Add(new GalleryStampItem(
                    StampId: localStamp.Id,
                    Title: localStamp.Name,
                    Stamp: localStamp,
                    RemoteFileName: null,
                    RemotePath: null,
                    RemoteVersion: null,
                    PendingFileName: null,
                    LastDisplayedBytes: localBytes,
                    SyncState: StampSyncState.PendingSync,
                    ErrorDetail: null));
            }
        }

        var merged = new List<GalleryStampItem>(unsyncedItems.Count + remoteItems.Count);
        merged.AddRange(unsyncedItems);
        merged.AddRange(remoteItems);

        merged.Sort(static (left, right) =>
        {
            var createdComparison = right.Stamp.CreatedAtUtc.CompareTo(left.Stamp.CreatedAtUtc);
            if (createdComparison != 0)
            {
                return createdComparison;
            }

            var unsyncedComparison = right.IsUnsynced.CompareTo(left.IsUnsynced);
            if (unsyncedComparison != 0)
            {
                return unsyncedComparison;
            }

            return string.Compare(left.Title, right.Title, StringComparison.Ordinal);
        });

        var remoteCount = remoteItems.Count;
        var pendingCount = unsyncedItems.Count;

        string statusText;
        if (hasError && !string.IsNullOrWhiteSpace(errorStatusPrefix))
        {
            statusText = $"{errorStatusPrefix}（保留上次列表）";
        }
        else
        {
            statusText = pendingCount > 0
                ? $"云端 {remoteCount} 个 · 待同步 {pendingCount} 个"
                : $"云端 {remoteCount} 个";

            if (skippedCount > 0)
            {
                statusText = $"{statusText}（已跳过 {skippedCount} 个异常文件）";
            }
        }

        return new GallerySyncSnapshot(
            Items: merged,
            IsConnected: true,
            IsHttpsConnected: true,
            RemoteCount: remoteCount,
            PendingCount: pendingCount,
            StatusText: statusText,
            HasError: hasError);
    }

    private GallerySyncSnapshot BuildLocalOnlySnapshot(bool isConnected, bool isHttpsConnected)
    {
        var localStamps = _localStampRepository.ListAll();
        var items = new List<GalleryStampItem>(localStamps.Count);

        foreach (var stamp in localStamps)
        {
            items.Add(new GalleryStampItem(
                StampId: stamp.Id,
                Title: stamp.Name,
                Stamp: stamp,
                RemoteFileName: null,
                RemotePath: null,
                RemoteVersion: null,
                PendingFileName: null,
                LastDisplayedBytes: CustomStampJsonCodec.SerializeToUtf8Bytes(stamp),
                SyncState: StampSyncState.LocalOnly,
                ErrorDetail: null));
        }

        var statusText = isConnected && !isHttpsConnected
            ? "需要 HTTPS 连接才可同步图案库（当前仅本机）"
            : "未连接 Seafile（仅本机）";

        return new GallerySyncSnapshot(
            Items: items,
            IsConnected: isConnected,
            IsHttpsConnected: false,
            RemoteCount: 0,
            PendingCount: 0,
            StatusText: statusText,
            HasError: false);
    }

    private static GallerySyncSnapshot BuildConnectingSnapshot()
    {
        return new GallerySyncSnapshot(
            Items: [],
            IsConnected: true,
            IsHttpsConnected: true,
            RemoteCount: 0,
            PendingCount: 0,
            StatusText: "正在同步 Seafile 图案库...",
            HasError: false);
    }

    private void PublishRetainedErrorSnapshot(long generation, Uri serverUri, string errorMessage)
    {
        List<GalleryStampItem> retainedRemote;
        lock (_stateGate)
        {
            if (_disposed || generation != _sessionGeneration)
            {
                return;
            }

            retainedRemote = [.. _lastRemoteItems];
        }

        var pendingQueue = GetPendingQueue(serverUri);
        var syncedIndex = GetSyncedIndex(serverUri);
        var snapshot = BuildMergedRemoteSnapshot(
            retainedRemote,
            pendingQueue,
            syncedIndex,
            hasError: true,
            errorStatusPrefix: errorMessage);

        PublishSnapshotIfGenerationMatches(generation, snapshot);
    }

    private void PublishSnapshotIfGenerationMatches(long generation, GallerySyncSnapshot snapshot)
    {
        lock (_stateGate)
        {
            if (_disposed || generation != _sessionGeneration)
            {
                return;
            }

            _currentSnapshot = snapshot;
        }

        StateChanged?.Invoke(this, snapshot);
    }

    private (
        long Generation,
        SeafileConnectionProfile? Profile,
        ISeafileGalleryClient? Client,
        bool IsConnected,
        bool IsHttpsConnected,
        CancellationToken SessionToken) CaptureSessionContext()
    {
        lock (_stateGate)
        {
            return (
                _sessionGeneration,
                _sessionService.CurrentProfile,
                _sessionService.GetCurrentGalleryClient(),
                _sessionService.IsConnected,
                _sessionService.IsHttpsConnected,
                _sessionService.SessionToken);
        }
    }

    private bool IsConnectSyncPending(long generation)
    {
        lock (_stateGate)
        {
            return !_disposed && generation == _sessionGeneration && _connectSyncHandledGeneration != generation;
        }
    }

    private IPendingStampQueue GetPendingQueue(Uri serverUri)
    {
        lock (_stateGate)
        {
            if (_activePendingQueue is not null &&
                _activeScopeUri is not null &&
                string.Equals(_activeScopeUri.AbsoluteUri, serverUri.AbsoluteUri, StringComparison.Ordinal))
            {
                return _activePendingQueue;
            }

            var queue = _pendingQueueFactory(serverUri);
            _activeScopeUri = serverUri;
            _activePendingQueue = queue;
            if (_activeSyncedIndex is null ||
                !string.Equals(_activeSyncedIndex.ServerScopeId, queue.ServerScopeId, StringComparison.Ordinal))
            {
                _activeSyncedIndex = _syncedIndexFactory(serverUri);
            }

            return queue;
        }
    }

    private FileSyncedStampIndex GetSyncedIndex(Uri serverUri)
    {
        lock (_stateGate)
        {
            if (_activeSyncedIndex is not null &&
                _activeScopeUri is not null &&
                string.Equals(_activeScopeUri.AbsoluteUri, serverUri.AbsoluteUri, StringComparison.Ordinal))
            {
                return _activeSyncedIndex;
            }

            var index = _syncedIndexFactory(serverUri);
            _activeScopeUri = serverUri;
            _activeSyncedIndex = index;
            if (_activePendingQueue is null ||
                !string.Equals(_activePendingQueue.ServerScopeId, index.ServerScopeId, StringComparison.Ordinal))
            {
                _activePendingQueue = _pendingQueueFactory(serverUri);
            }

            return index;
        }
    }

    private void RecordPendingFailure(string fileName, StampSyncState state, string detail)
    {
        lock (_stateGate)
        {
            _pendingFailures[fileName] = new PendingFailureInfo(state, detail);
        }
    }

    private void ClearPendingFailure(string fileName)
    {
        lock (_stateGate)
        {
            _pendingFailures.Remove(fileName);
        }
    }

    private bool TryGetPendingFailure(string fileName, out PendingFailureInfo failureInfo)
    {
        lock (_stateGate)
        {
            return _pendingFailures.TryGetValue(fileName, out failureInfo);
        }
    }

    private bool IsSessionOrServiceCancelled(
        CancellationToken sessionToken,
        CancellationToken linkedToken = default)
    {
        return Volatile.Read(ref _disposed) ||
               _disposeToken.IsCancellationRequested ||
               sessionToken.IsCancellationRequested ||
               linkedToken.IsCancellationRequested;
    }

    private CancellationTokenSource? TryCreateLinkedCts(
        CancellationToken callerToken,
        CancellationToken sessionToken)
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return null;
            }

            try
            {
                return CancellationTokenSource.CreateLinkedTokenSource(
                    callerToken,
                    sessionToken,
                    _disposeToken);
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }
    }

    private CancellationTokenSource? TryCreateLinkedCts(CancellationToken sessionToken)
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return null;
            }

            try
            {
                return CancellationTokenSource.CreateLinkedTokenSource(
                    sessionToken,
                    _disposeToken);
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }
    }

    private void ReleaseSyncLockSafe()
    {
        try
        {
            _syncLock.Release();
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed))
        {
            // Ignore if Dispose() raced with an in-flight operation releasing the semaphore.
        }
    }

    private static async Task<IReadOnlyList<CloudResourceEntry>> ListGalleryFilesAllow404Async(
        ISeafileGalleryClient client,
        CancellationToken cancellationToken)
    {
        try
        {
            return await client.ListGalleryFilesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (CloudResourceException ex) when (ex.ErrorKind == CloudResourceErrorKind.NotFound)
        {
            return [];
        }
    }

    private static CloudResourceEntry? FindRemoteEntry(
        IReadOnlyList<CloudResourceEntry> entries,
        string? remotePath,
        string? remoteFileName)
    {
        if (!string.IsNullOrWhiteSpace(remotePath))
        {
            var byPath = entries.FirstOrDefault(e =>
                string.Equals(e.Path, remotePath, StringComparison.Ordinal));
            if (byPath is not null)
            {
                return byPath;
            }
        }

        if (!string.IsNullOrWhiteSpace(remoteFileName))
        {
            return entries.FirstOrDefault(e =>
                string.Equals(e.Name, remoteFileName, StringComparison.OrdinalIgnoreCase));
        }

        return null;
    }

    private static GalleryStampItem? FindItemByStampId(IReadOnlyList<GalleryStampItem> items, Guid stampId)
    {
        return items.FirstOrDefault(i => i.StampId == stampId);
    }

    private static GalleryStampItem? FindRemoteItemByPath(IReadOnlyList<GalleryStampItem> items, string remotePath)
    {
        return items.FirstOrDefault(i =>
            i.RemotePath is not null &&
            string.Equals(i.RemotePath, remotePath, StringComparison.Ordinal));
    }

    private static GalleryStampItem? FindPendingItemByFileName(IReadOnlyList<GalleryStampItem> items, string fileName)
    {
        return items.FirstOrDefault(i =>
            i.PendingFileName is not null &&
            string.Equals(i.PendingFileName, fileName, StringComparison.OrdinalIgnoreCase));
    }

    private static string FormatCloudError(CloudResourceException ex)
    {
        return ex.ErrorKind switch
        {
            CloudResourceErrorKind.Unauthorized => "Seafile 身份验证失败（HTTP 401）",
            CloudResourceErrorKind.Forbidden => "无权访问 Seafile 图案库（HTTP 403）",
            CloudResourceErrorKind.NotFound => "Seafile 图案库路径不存在（HTTP 404）",
            CloudResourceErrorKind.NetworkOrTimeout => "网络连接失败或请求超时",
            CloudResourceErrorKind.RedirectRejected => "服务器返回了不安全的重定向，已拒绝",
            CloudResourceErrorKind.UnexpectedHtmlResponse => "服务器返回了异常网页内容，请检查服务器地址",
            CloudResourceErrorKind.CrossOriginRejected => "传输链接跨域校验失败，已拒绝",
            CloudResourceErrorKind.InvalidLink => "服务器返回的传输链接无效",
            CloudResourceErrorKind.PayloadTooLarge => "图案文件大小超过 24 MiB 限制",
            CloudResourceErrorKind.InvalidConfiguration => "当前连接配置不支持此操作（需 HTTPS）",
            CloudResourceErrorKind.InvalidName => "图案文件名无效",
            CloudResourceErrorKind.InvalidResponse => "Seafile 服务器返回了无效响应",
            _ => "Seafile 同步失败"
        };
    }

    private readonly record struct PendingFailureInfo(StampSyncState State, string Detail);
}
