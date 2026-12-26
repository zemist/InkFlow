using InkFlow.Core.Models;
using InkFlow.Core.Stamps;

namespace InkFlow.Core.Sync;

public static class GallerySyncLimits
{
    public const int MaxGalleryFiles = 500;
    public const long MaxGalleryTotalBytes = 48L * 1024 * 1024;
    public const int MaxSingleFileBytes = CloudSyncRules.MaxFileBytes;
}

public enum StampSyncState
{
    LocalOnly,
    Synced,
    PendingSync,
    SyncFailed,
    Conflict
}

public enum SyncOperationStatus
{
    Succeeded,
    LocalOnly,
    PendingSaved,
    Conflict,
    Failed,
    Cancelled
}

public sealed record SyncOperationResult(
    SyncOperationStatus Status,
    string Message,
    GalleryStampItem? Item = null);

public sealed record PendingStampEntry(
    string FileName,
    Guid StampId,
    string Title,
    byte[] JsonBytes,
    DateTimeOffset LastWriteUtc);

public sealed record GallerySyncSnapshot(
    IReadOnlyList<GalleryStampItem> Items,
    bool IsConnected,
    bool IsHttpsConnected,
    int RemoteCount,
    int PendingCount,
    string StatusText,
    bool HasError);

public enum SeafileSessionChangeKind
{
    Connected,
    Switched,
    Disconnected
}

public sealed class SeafileSessionChangedEventArgs : EventArgs
{
    public SeafileSessionChangedEventArgs(
        SeafileSessionChangeKind changeKind,
        SeafileConnectionProfile? profile = null)
    {
        ChangeKind = changeKind;
        Profile = profile;
    }

    public SeafileSessionChangeKind ChangeKind { get; }
    public SeafileConnectionProfile? Profile { get; }
}

public sealed record GalleryStampItem(
    Guid StampId,
    string Title,
    CustomStamp Stamp,
    string? RemoteFileName,
    string? RemotePath,
    string? RemoteVersion,
    string? PendingFileName,
    byte[] LastDisplayedBytes,
    StampSyncState SyncState,
    string? ErrorDetail = null)
{
    public bool IsUnsynced =>
        SyncState is StampSyncState.PendingSync or StampSyncState.SyncFailed or StampSyncState.Conflict;
}

public interface ISeafileGalleryClient : IDisposable
{
    Uri ServerUri { get; }

    Task<IReadOnlyList<CloudResourceEntry>> ListGalleryFilesAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CloudResourceEntry>> EnsureDirectoryAsync(
        CancellationToken cancellationToken = default);

    Task<CloudReadResult> ReadFileBytesAsync(
        CloudResourceEntry entry,
        CancellationToken cancellationToken = default);

    Task UploadFileAsync(
        string fileName,
        byte[] content,
        CancellationToken cancellationToken = default);

    Task RenameFileAsync(
        string currentFilePath,
        string newFileName,
        CancellationToken cancellationToken = default);

    Task DeleteFileAsync(
        string filePath,
        CancellationToken cancellationToken = default);
}

public interface IPendingStampQueue
{
    string ServerScopeId { get; }
    void Enqueue(string fileName, byte[] jsonBytes);
    IReadOnlyList<PendingStampEntry> ListAll();
    bool TryRemoveIfBytesMatch(string fileName, ReadOnlySpan<byte> remoteBytes);
    bool Remove(string fileName);
}

public interface ISeafileSessionService
{
    SeafileConnectionProfile? CurrentProfile { get; }
    bool IsConnected { get; }
    bool IsHttpsConnected { get; }
    bool HasAttemptedAutoRestore { get; }
    CancellationToken SessionToken { get; }

    event EventHandler<SeafileSessionChangedEventArgs>? SessionChanged;

    void ActivateSeafileSession(SeafileConnectionProfile profile);
    void ClearSeafileSession();
    ISeafileGalleryClient? GetCurrentGalleryClient();
    ICloudResourceSource CreateAlbumSource(SeafileConnectionProfile profile);
    Task<bool> TryRestoreFromStoreAsync(CancellationToken cancellationToken = default);
}

public interface IGallerySyncService : IDisposable
{
    event EventHandler<GallerySyncSnapshot>? StateChanged;
    GallerySyncSnapshot CurrentSnapshot { get; }

    Task<GallerySyncSnapshot> RefreshAsync(
        CancellationToken cancellationToken = default);

    Task<SyncOperationResult> SaveStampAsync(
        string title,
        IReadOnlyList<StrokeData> strokes,
        CancellationToken cancellationToken = default);

    Task<SyncOperationResult> RenameStampAsync(
        GalleryStampItem item,
        string newTitle,
        CancellationToken cancellationToken = default);

    Task<SyncOperationResult> DeleteStampAsync(
        GalleryStampItem item,
        CancellationToken cancellationToken = default);

    Task<SyncOperationResult> RetryPendingAsync(
        GalleryStampItem item,
        CancellationToken cancellationToken = default);

    Task SyncLocalStampsOnConnectAsync(
        CancellationToken cancellationToken = default);
}
