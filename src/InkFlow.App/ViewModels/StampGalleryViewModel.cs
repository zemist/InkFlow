using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkFlow.Core.Models;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;

namespace InkFlow.App.ViewModels;

public sealed class StampGalleryItemViewModel
{
    private readonly bool _isHttpsConnected;

    public StampGalleryItemViewModel(GalleryStampItem item, bool isHttpsConnected = true)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        _isHttpsConnected = isHttpsConnected;
    }

    public GalleryStampItem Item { get; }
    public CustomStamp Stamp => Item.Stamp;
    public string Title => Item.Title;
    public StampSyncState SyncState => Item.SyncState;
    public bool ShowPendingBadge => Item.IsUnsynced;
    public bool IsConflict => Item.SyncState == StampSyncState.Conflict;

    public string BadgeText => Item.SyncState switch
    {
        StampSyncState.Conflict => "冲突",
        StampSyncState.PendingSync or StampSyncState.SyncFailed => "待同步",
        _ => string.Empty
    };

    public bool CanRetrySync => Item.IsUnsynced && _isHttpsConnected;
    public string? ErrorDetail => Item.ErrorDetail;

    public string ToolTipText => string.IsNullOrWhiteSpace(ErrorDetail)
        ? Title
        : $"{Title}\n{ErrorDetail}";
}

public sealed partial class StampGalleryViewModel : ObservableObject, IDisposable
{
    private readonly IGallerySyncService _syncService;
    private readonly ISeafileSessionService _sessionService;
    private readonly SynchronizationContext? _uiContext;

    private int _activeOperations;
    private bool _disposed;

    public StampGalleryViewModel(
        IGallerySyncService syncService,
        ISeafileSessionService sessionService,
        SynchronizationContext? uiContext = null)
    {
        _syncService = syncService ?? throw new ArgumentNullException(nameof(syncService));
        _sessionService = sessionService ?? throw new ArgumentNullException(nameof(sessionService));
        _uiContext = uiContext ?? SynchronizationContext.Current;

        _syncService.StateChanged += OnSyncStateChanged;
        _sessionService.SessionChanged += OnSessionChanged;

        ApplySnapshotCore(_syncService.CurrentSnapshot);
    }

    public ObservableCollection<StampGalleryItemViewModel> Items { get; } = [];

    [ObservableProperty]
    private string _statusText = "未连接 Seafile（仅本机）";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isHttpsConnected;

    [ObservableProperty]
    private bool _hasError;

    public async Task RefreshOnPanelOpenedAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        BeginBusy();
        try
        {
            if (!_sessionService.IsConnected && !_sessionService.HasAttemptedAutoRestore)
            {
                await _sessionService.TryRestoreFromStoreAsync(cancellationToken);
            }

            var snapshot = await _syncService.RefreshAsync(cancellationToken);
            ApplySnapshot(snapshot);
        }
        catch (OperationCanceledException)
        {
            // Panel closed or session switched mid-refresh.
        }
        finally
        {
            EndBusy();
        }
    }

    public async Task<SyncOperationResult> SaveStampAsync(
        string title,
        IReadOnlyList<StrokeData> strokes,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "图案库已关闭。");
        }

        BeginBusy();
        try
        {
            var result = await _syncService.SaveStampAsync(title, strokes, cancellationToken);
            ApplySnapshot(_syncService.CurrentSnapshot);
            return result;
        }
        finally
        {
            EndBusy();
        }
    }

    public async Task<SyncOperationResult> RenameStampAsync(
        StampGalleryItemViewModel item,
        string newTitle,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (_disposed)
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "图案库已关闭。");
        }

        BeginBusy();
        try
        {
            var result = await _syncService.RenameStampAsync(item.Item, newTitle, cancellationToken);
            ApplySnapshot(_syncService.CurrentSnapshot);
            return result;
        }
        finally
        {
            EndBusy();
        }
    }

    public async Task<SyncOperationResult> DeleteStampAsync(
        StampGalleryItemViewModel item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (_disposed)
        {
            return new SyncOperationResult(SyncOperationStatus.Cancelled, "图案库已关闭。");
        }

        BeginBusy();
        try
        {
            var result = await _syncService.DeleteStampAsync(item.Item, cancellationToken);
            ApplySnapshot(_syncService.CurrentSnapshot);
            return result;
        }
        finally
        {
            EndBusy();
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (_disposed)
        {
            return;
        }

        BeginBusy();
        try
        {
            var snapshot = await _syncService.RefreshAsync();
            ApplySnapshot(snapshot);
        }
        catch (OperationCanceledException)
        {
            // Session switched or disposed mid-refresh.
        }
        finally
        {
            EndBusy();
        }
    }

    [RelayCommand]
    private async Task RetrySyncAsync(StampGalleryItemViewModel? item)
    {
        if (_disposed || item is null)
        {
            return;
        }

        BeginBusy();
        try
        {
            await _syncService.RetryPendingAsync(item.Item);
            ApplySnapshot(_syncService.CurrentSnapshot);
        }
        catch (OperationCanceledException)
        {
            // Session switched or disposed mid-retry.
        }
        finally
        {
            EndBusy();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _syncService.StateChanged -= OnSyncStateChanged;
        _sessionService.SessionChanged -= OnSessionChanged;
    }

    private void OnSyncStateChanged(object? sender, GallerySyncSnapshot snapshot)
    {
        ApplySnapshot(snapshot);
    }

    private void OnSessionChanged(object? sender, SeafileSessionChangedEventArgs e)
    {
        MarshalToUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            ApplySnapshotCore(_syncService.CurrentSnapshot);
        });
    }

    private void ApplySnapshot(GallerySyncSnapshot snapshot)
    {
        MarshalToUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            ApplySnapshotCore(snapshot);
        });
    }

    private void ApplySnapshotCore(GallerySyncSnapshot snapshot)
    {
        IsConnected = snapshot.IsConnected;
        IsHttpsConnected = snapshot.IsHttpsConnected;
        HasError = snapshot.HasError;
        StatusText = FormatStatusText(snapshot);

        Items.Clear();
        foreach (var item in snapshot.Items)
        {
            Items.Add(new StampGalleryItemViewModel(item, snapshot.IsHttpsConnected));
        }
    }

    private static string FormatStatusText(GallerySyncSnapshot snapshot)
    {
        if (!snapshot.IsConnected)
        {
            return snapshot.Items.Count > 0
                ? $"未连接 Seafile（仅本机 · {snapshot.Items.Count} 个）"
                : "未连接 Seafile（仅本机）";
        }

        if (!snapshot.IsHttpsConnected)
        {
            return "需要 HTTPS 连接才可同步图案库（当前仅本机）";
        }

        var summary = snapshot.PendingCount > 0
            ? $"云端 {snapshot.RemoteCount} 个 · 待同步 {snapshot.PendingCount} 个"
            : $"云端 {snapshot.RemoteCount} 个";

        if (snapshot.HasError)
        {
            if (string.IsNullOrWhiteSpace(snapshot.StatusText))
            {
                return $"{summary} · 同步失败（保留上次列表）";
            }

            return snapshot.StatusText.Contains("云端 ", StringComparison.Ordinal)
                ? snapshot.StatusText
                : $"{summary} · {snapshot.StatusText}";
        }

        if (!string.IsNullOrWhiteSpace(snapshot.StatusText))
        {
            return snapshot.StatusText;
        }

        return summary;
    }

    private void BeginBusy()
    {
        var count = Interlocked.Increment(ref _activeOperations);
        if (count > 0)
        {
            MarshalToUi(() =>
            {
                if (!_disposed)
                {
                    IsBusy = Volatile.Read(ref _activeOperations) > 0;
                }
            });
        }
    }

    private void EndBusy()
    {
        var count = Interlocked.Decrement(ref _activeOperations);
        if (count <= 0)
        {
            Interlocked.Exchange(ref _activeOperations, 0);
        }

        MarshalToUi(() =>
        {
            if (!_disposed)
            {
                IsBusy = Volatile.Read(ref _activeOperations) > 0;
            }
        });
    }

    private void MarshalToUi(Action action)
    {
        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            action();
            return;
        }

        _uiContext.Post(static state => ((Action)state!)(), action);
    }
}
