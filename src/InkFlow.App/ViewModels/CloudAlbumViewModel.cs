using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkFlow.App.Controls;
using InkFlow.App.Services;
using InkFlow.Core.Models;
using InkFlow.Core.Sync;

namespace InkFlow.App.ViewModels;

public sealed record CloudBreadcrumbSegment(string Label, string FolderPath, bool IsCurrent);

public sealed partial class CloudAlbumItemViewModel : ObservableObject
{
    public CloudAlbumItemViewModel(CloudResourceEntry entry)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
    }

    public CloudResourceEntry Entry { get; }
    public string Name => Entry.Name;
    public string Path => Entry.Path;
    public bool IsDirectory => Entry.Kind == CloudResourceKind.Directory;
    public bool IsFile => Entry.Kind == CloudResourceKind.File;

    [ObservableProperty]
    private BitmapSource? _thumbnail;

    [ObservableProperty]
    private bool _isThumbnailLoading;

    [ObservableProperty]
    private bool _hasThumbnailError;
}

public sealed partial class CloudAlbumViewModel : ObservableObject, IDisposable
{
    public const int PageSize = 8;
    private static readonly TimeSpan AutoRefreshInterval = TimeSpan.FromSeconds(10);

    private readonly MainViewModel _mainViewModel;
    private readonly IConnectionStore _connectionStore;
    private readonly IFileDialogService _fileDialogService;
    private readonly ISeafileSessionService? _sessionService;
    private readonly ByteLruCache _cache = new();
    private readonly DispatcherTimer _refreshTimer;

    private ICloudResourceSource? _activeSource;
    private string? _inMemoryToken;
    private Uri? _lastConnectedServerUri;
    private Uri? _confirmedHttpUri;
    private IReadOnlyList<CloudResourceEntry> _allEntries = [];

    private long _loadRevision;
    private long _renderRevision;
    private CancellationTokenSource? _sessionCts;
    private CancellationTokenSource? _directoryLoadCts;
    private CancellationTokenSource? _pageRenderCts;

    private bool _isWindowVisible;
    private bool _isLoading;
    private bool _isInserting;
    private bool _hasAttemptedInitialRestore;
    private bool _isSeafileSessionActive;
    private bool _isUpdatingSessionService;
    private bool _disposed;

    public CloudAlbumViewModel(
        MainViewModel mainViewModel,
        IConnectionStore connectionStore,
        IFileDialogService fileDialogService,
        ISeafileSessionService? sessionService = null)
    {
        _mainViewModel = mainViewModel ?? throw new ArgumentNullException(nameof(mainViewModel));
        _connectionStore = connectionStore ?? throw new ArgumentNullException(nameof(connectionStore));
        _fileDialogService = fileDialogService ?? throw new ArgumentNullException(nameof(fileDialogService));
        _sessionService = sessionService;

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = AutoRefreshInterval
        };
        _refreshTimer.Tick += OnRefreshTimerTick;

        if (_sessionService is not null)
        {
            _sessionService.SessionChanged += OnSeafileSessionChanged;
        }

        RebuildBreadcrumbs("/");
        UpdatePaginationSummary();
    }

    public ObservableCollection<CloudAlbumItemViewModel> PageItems { get; } = [];
    public ObservableCollection<CloudBreadcrumbSegment> Breadcrumbs { get; } = [];

    public Func<string, bool>? ConfirmPlainHttpCallback { get; set; }
    public Action<bool>? ModalDialogStateAction { get; set; }
    public Action? HideAlbumIfUnpinnedAction { get; set; }
    public Action? ClearPasswordInputAction { get; set; }

    [ObservableProperty]
    private bool _isSettingsVisible = true;

    [ObservableProperty]
    private string _serverAddress = string.Empty;

    [ObservableProperty]
    private bool _isRememberConnection;

    [ObservableProperty]
    private string _localFolderPath = string.Empty;

    [ObservableProperty]
    private string _statusText = "请选择本地同步目录或输入 Seafile 站点地址与资料库令牌";

    [ObservableProperty]
    private string _currentFolder = "/";

    [ObservableProperty]
    private bool _canGoUp;

    [ObservableProperty]
    private int _currentPageIndex = 1;

    [ObservableProperty]
    private int _totalPages = 1;

    [ObservableProperty]
    private bool _canGoPrevious;

    [ObservableProperty]
    private bool _canGoNext;

    [ObservableProperty]
    private string _pageIndicatorText = "第 1 / 1 页";

    [ObservableProperty]
    private bool _insertToNewPage;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isEmptyDirectory;

    public string SettingsToggleLabel => IsSettingsVisible ? "← 返回相册" : "⚙️ 连接设置";

    partial void OnIsSettingsVisibleChanged(bool value)
    {
        OnPropertyChanged(nameof(SettingsToggleLabel));
        SyncRefreshTimerState();
    }

    partial void OnIsConnectedChanged(bool value)
    {
        SyncRefreshTimerState();
    }

    public void OnWindowVisibilityChanged(bool isVisible)
    {
        _isWindowVisible = isVisible;
        if (!isVisible)
        {
            _refreshTimer.Stop();
            CancelPendingDirectoryLoad();
            CancelPendingPageRender();
            ClearPasswordInputAction?.Invoke();
        }
        else
        {
            SyncRefreshTimerState();
        }
    }

    public async Task OpenAsync(bool openSettings)
    {
        if (_disposed)
        {
            return;
        }

        if (openSettings)
        {
            IsSettingsVisible = true;
        }

        if (_sessionService is { IsConnected: true, CurrentProfile: { } activeProfile })
        {
            _hasAttemptedInitialRestore = true;

            var needsAdoption = !IsConnected ||
                                !_isSeafileSessionActive ||
                                _activeSource is null ||
                                !IsSameProfile(_lastConnectedServerUri, _inMemoryToken, activeProfile);

            if (needsAdoption)
            {
                await AdoptActiveSeafileSessionAsync(activeProfile, openSettings);
                return;
            }

            if (!openSettings)
            {
                IsSettingsVisible = false;
                await LoadDirectoryAsync(CurrentFolder, resetPageIndex: false, isAutoRefresh: false);
            }

            SyncRefreshTimerState();
            return;
        }

        if (!_hasAttemptedInitialRestore)
        {
            _hasAttemptedInitialRestore = true;
            await TryAutoRestoreSavedConnectionAsync(forceShowSettings: openSettings);
            return;
        }

        if (!openSettings && IsConnected)
        {
            IsSettingsVisible = false;
            await LoadDirectoryAsync(CurrentFolder, resetPageIndex: false, isAutoRefresh: false);
        }
        else if (!IsConnected)
        {
            IsSettingsVisible = true;
        }

        SyncRefreshTimerState();
    }

    [RelayCommand]
    private void ToggleSettingsView()
    {
        if (!IsConnected && IsSettingsVisible)
        {
            StatusText = "请先连接本地目录或 Seafile 资料库";
            return;
        }

        IsSettingsVisible = !IsSettingsVisible;
        if (!IsSettingsVisible && IsConnected)
        {
            _ = LoadDirectoryAsync(CurrentFolder, resetPageIndex: false, isAutoRefresh: false);
        }
    }

    [RelayCommand]
    private async Task BrowseAndConnectLocalFolderAsync()
    {
        if (_disposed)
        {
            return;
        }

        ClearPasswordInputAction?.Invoke();

        string? selectedFolder;
        ModalDialogStateAction?.Invoke(true);
        try
        {
            selectedFolder = _fileDialogService.ShowSelectFolderDialog("选择 Seafile 本地同步照片目录");
        }
        finally
        {
            ModalDialogStateAction?.Invoke(false);
        }

        if (string.IsNullOrWhiteSpace(selectedFolder))
        {
            return;
        }

        LocalFolderPath = selectedFolder;
        await ConnectLocalFolderPathAsync(selectedFolder);
    }

    [RelayCommand]
    private async Task ConnectLocalFolderPathAsync(string? pathOverride = null)
    {
        if (_disposed)
        {
            return;
        }

        ClearPasswordInputAction?.Invoke();

        var folder = string.IsNullOrWhiteSpace(pathOverride) ? LocalFolderPath : pathOverride;
        if (string.IsNullOrWhiteSpace(folder))
        {
            StatusText = "请先选择一个本地同步目录";
            return;
        }

        LocalFolderResourceSource? candidate = null;
        try
        {
            candidate = new LocalFolderResourceSource(folder);
        }
        catch (CloudResourceException ex)
        {
            StatusText = FormatCloudError(ex);
            return;
        }

        await ConnectWithSourceAsync(
            candidate,
            connectionStatusBadge: "本地目录",
            seafileProfileToSave: null,
            seafileProfileToActivate: null,
            isLocalFolder: true,
            forceShowSettings: false);
    }

    public async Task ConnectSeafileAsync(string? rawPasswordBoxToken)
    {
        if (_disposed)
        {
            return;
        }

        var trimmedAddress = ServerAddress?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedAddress))
        {
            StatusText = "请输入 Seafile 站点根地址（例如 https://seafile.example.com/）";
            return;
        }

        if (!Uri.TryCreate(trimmedAddress, UriKind.Absolute, out var parsedUri))
        {
            StatusText = "站点地址格式无效，请填写完整网址（例如 https://seafile.example.com/）";
            return;
        }

        var normalizedInputUri = NormalizeBaseUri(parsedUri);
        var effectiveToken = !string.IsNullOrWhiteSpace(rawPasswordBoxToken)
            ? rawPasswordBoxToken.Trim()
            : (IsSameOriginAndPath(normalizedInputUri, _lastConnectedServerUri) ? _inMemoryToken : null);

        if (string.IsNullOrWhiteSpace(effectiveToken))
        {
            StatusText = "请输入资料库 API 令牌";
            return;
        }

        var allowHttp = false;
        if (string.Equals(parsedUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            if (IsSameOriginAndPath(normalizedInputUri, _confirmedHttpUri))
            {
                allowHttp = true;
            }
            else
            {
                bool confirmed;
                ModalDialogStateAction?.Invoke(true);
                try
                {
                    confirmed = ConfirmPlainHttpCallback?.Invoke(
                        "当前地址使用未加密的 HTTP 协议，资料库令牌与照片数据可能被网络窃听。\n\n仅建议在受信任的内网测试环境中使用，是否继续？") == true;
                }
                finally
                {
                    ModalDialogStateAction?.Invoke(false);
                }

                if (!confirmed)
                {
                    StatusText = "已取消明文 HTTP 连接，建议使用 HTTPS 地址";
                    return;
                }

                allowHttp = true;
                _confirmedHttpUri = normalizedInputUri;
            }
        }

        SeafileConnectionProfile profile;
        try
        {
            profile = SeafileConnectionProfile.Create(trimmedAddress, effectiveToken, allowHttp);
        }
        catch (ArgumentException ex)
        {
            StatusText = FormatProfileValidationError(ex);
            return;
        }

        ICloudResourceSource candidate;
        try
        {
            candidate = _sessionService is not null
                ? _sessionService.CreateAlbumSource(profile)
                : new SeafileApiResourceSource(profile);
        }
        catch (Exception ex)
        {
            StatusText = FormatCloudError(ex);
            return;
        }

        ServerAddress = profile.ServerUri.AbsoluteUri;
        _inMemoryToken = profile.Token;
        _lastConnectedServerUri = profile.ServerUri;

        var connected = await ConnectWithSourceAsync(
            candidate,
            connectionStatusBadge: "Seafile 已连接",
            seafileProfileToSave: profile,
            seafileProfileToActivate: profile,
            isLocalFolder: false,
            forceShowSettings: false);

        if (connected)
        {
            ClearPasswordInputAction?.Invoke();
        }
    }

    [RelayCommand]
    private void DisconnectAndForget()
    {
        _refreshTimer.Stop();
        var myLoadRev = Interlocked.Increment(ref _loadRevision);
        _ = myLoadRev;
        Interlocked.Increment(ref _renderRevision);

        CancelPendingDirectoryLoad();
        CancelPendingPageRender();
        ResetSessionCancellation();

        _cache.Clear();
        DisposeActiveSource();

        _isSeafileSessionActive = false;
        _inMemoryToken = null;
        _lastConnectedServerUri = null;
        _confirmedHttpUri = null;

        try
        {
            _connectionStore.Forget();
        }
        catch
        {
            // Best-effort cleanup of stored credential file.
        }

        if (_sessionService is not null)
        {
            _isUpdatingSessionService = true;
            try
            {
                _sessionService.ClearSeafileSession();
            }
            finally
            {
                _isUpdatingSessionService = false;
            }
        }

        IsRememberConnection = false;
        IsConnected = false;
        IsBusy = false;
        _isLoading = false;

        _allEntries = [];
        PageItems.Clear();
        CurrentFolder = "/";
        CurrentPageIndex = 1;
        IsEmptyDirectory = false;
        RebuildBreadcrumbs("/");
        UpdatePaginationSummary();

        _mainViewModel.CloudConnectionStatus = "未连接";
        IsSettingsVisible = true;
        ClearPasswordInputAction?.Invoke();
        StatusText = "已断开连接并清空缓存与已保存凭据";
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (!IsConnected || _activeSource is null)
        {
            return;
        }

        await LoadDirectoryAsync(CurrentFolder, resetPageIndex: false, isAutoRefresh: false);
    }

    [RelayCommand]
    private async Task GoUpFolderAsync()
    {
        if (!IsConnected || CurrentFolder == "/")
        {
            return;
        }

        var parent = GetParentFolderPath(CurrentFolder);
        await NavigateToFolderAsync(parent);
    }

    [RelayCommand]
    private async Task NavigateToBreadcrumbAsync(CloudBreadcrumbSegment? segment)
    {
        if (segment is null || !IsConnected)
        {
            return;
        }

        await NavigateToFolderAsync(segment.FolderPath);
    }

    [RelayCommand]
    private void PreviousPage()
    {
        if (!CanGoPrevious)
        {
            return;
        }

        CurrentPageIndex--;
        _ = RenderCurrentPageAsync();
    }

    [RelayCommand]
    private void NextPage()
    {
        if (!CanGoNext)
        {
            return;
        }

        CurrentPageIndex++;
        _ = RenderCurrentPageAsync();
    }

    [RelayCommand]
    private async Task OpenItemAsync(CloudAlbumItemViewModel? item)
    {
        if (item is null || _disposed || !IsConnected || _activeSource is null)
        {
            return;
        }

        if (item.IsDirectory)
        {
            await NavigateToFolderAsync(item.Path);
            return;
        }

        await InsertPhotoToWhiteboardAsync(item);
    }

    public async Task NavigateToFolderAsync(string folderPath)
    {
        if (_disposed || !IsConnected || _activeSource is null)
        {
            return;
        }

        var normalized = NormalizeDisplayFolderPath(folderPath);
        CurrentFolder = normalized;
        CurrentPageIndex = 1;
        RebuildBreadcrumbs(normalized);
        CancelPendingPageRender();
        Interlocked.Increment(ref _renderRevision);

        await LoadDirectoryAsync(normalized, resetPageIndex: true, isAutoRefresh: false);
    }

    private async Task TryAutoRestoreSavedConnectionAsync(bool forceShowSettings)
    {
        SeafileConnectionProfile? saved;
        try
        {
            saved = _connectionStore.Load();
        }
        catch
        {
            saved = null;
        }

        if (saved is null)
        {
            IsSettingsVisible = true;
            _mainViewModel.CloudConnectionStatus = "未连接";
            StatusText = "请选择本地同步目录或输入 Seafile 站点地址与资料库令牌";
            return;
        }

        ServerAddress = saved.ServerUri.AbsoluteUri;
        IsRememberConnection = true;
        _inMemoryToken = saved.Token;
        _lastConnectedServerUri = saved.ServerUri;
        if (string.Equals(saved.ServerUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            _confirmedHttpUri = saved.ServerUri;
        }

        ICloudResourceSource candidate;
        try
        {
            candidate = _sessionService is not null
                ? _sessionService.CreateAlbumSource(saved)
                : new SeafileApiResourceSource(saved);
        }
        catch (Exception ex)
        {
            IsSettingsVisible = true;
            IsConnected = false;
            _mainViewModel.CloudConnectionStatus = "未连接";
            StatusText = $"自动重连失败：{FormatCloudError(ex)}";
            return;
        }

        var ok = await ConnectWithSourceAsync(
            candidate,
            connectionStatusBadge: "Seafile 已连接",
            seafileProfileToSave: null,
            seafileProfileToActivate: saved,
            isLocalFolder: false,
            forceShowSettings: forceShowSettings,
            preserveSavedCredentialOnFailure: true);

        if (!ok)
        {
            // Keep ServerAddress, IsRememberConnection = true, and DPAPI store intact.
            IsSettingsVisible = true;
            IsConnected = false;
            _mainViewModel.CloudConnectionStatus = "未连接";
        }
    }

    private async Task AdoptActiveSeafileSessionAsync(SeafileConnectionProfile activeProfile, bool openSettings)
    {
        if (_sessionService is null || _disposed)
        {
            return;
        }

        _refreshTimer.Stop();
        Interlocked.Increment(ref _loadRevision);
        Interlocked.Increment(ref _renderRevision);
        CancelPendingDirectoryLoad();
        CancelPendingPageRender();
        ResetSessionCancellation();

        _cache.Clear();
        DisposeActiveSource();

        ServerAddress = activeProfile.ServerUri.AbsoluteUri;
        IsRememberConnection = SafeLoadStoredProfile() is not null;
        _inMemoryToken = activeProfile.Token;
        _lastConnectedServerUri = activeProfile.ServerUri;
        if (string.Equals(activeProfile.ServerUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            _confirmedHttpUri = activeProfile.ServerUri;
        }

        _activeSource = _sessionService.CreateAlbumSource(activeProfile);
        _isSeafileSessionActive = true;
        IsConnected = true;
        CurrentFolder = "/";
        CurrentPageIndex = 1;
        _allEntries = [];
        RebuildBreadcrumbs("/");
        _mainViewModel.CloudConnectionStatus = "Seafile 已连接";
        IsSettingsVisible = openSettings;

        await LoadDirectoryAsync("/", resetPageIndex: true, isAutoRefresh: false);
        SyncRefreshTimerState();
    }

    private async Task<bool> ConnectWithSourceAsync(
        ICloudResourceSource candidateSource,
        string connectionStatusBadge,
        SeafileConnectionProfile? seafileProfileToSave,
        SeafileConnectionProfile? seafileProfileToActivate,
        bool isLocalFolder,
        bool forceShowSettings,
        bool preserveSavedCredentialOnFailure = false)
    {
        _refreshTimer.Stop();
        var myLoadRev = Interlocked.Increment(ref _loadRevision);
        Interlocked.Increment(ref _renderRevision);
        CancelPendingDirectoryLoad();
        CancelPendingPageRender();
        ResetSessionCancellation();

        _cache.Clear();
        DisposeActiveSource();

        _isLoading = true;
        IsBusy = true;
        StatusText = "正在验证连接并读取根目录...";

        var ct = _sessionCts!.Token;
        try
        {
            var rootEntries = await candidateSource.ListAsync("/", ct);
            if (_disposed || myLoadRev != Volatile.Read(ref _loadRevision) || ct.IsCancellationRequested)
            {
                candidateSource.Dispose();
                return false;
            }

            _activeSource = candidateSource;
            IsConnected = true;
            CurrentFolder = "/";
            CurrentPageIndex = 1;
            _allEntries = rootEntries;
            RebuildBreadcrumbs("/");

            if (seafileProfileToSave is not null)
            {
                if (IsRememberConnection)
                {
                    _connectionStore.Save(seafileProfileToSave);
                }
                else
                {
                    _connectionStore.Forget();
                }
            }

            if (isLocalFolder)
            {
                _isSeafileSessionActive = false;
                _lastConnectedServerUri = null;
                _inMemoryToken = null;
                if (_sessionService is not null)
                {
                    _isUpdatingSessionService = true;
                    try
                    {
                        _sessionService.ClearSeafileSession();
                    }
                    finally
                    {
                        _isUpdatingSessionService = false;
                    }
                }

                _mainViewModel.CloudConnectionStatus = connectionStatusBadge;
            }
            else if (seafileProfileToActivate is not null)
            {
                _isSeafileSessionActive = true;
                _mainViewModel.CloudConnectionStatus = connectionStatusBadge;

                if (_sessionService is not null)
                {
                    _isUpdatingSessionService = true;
                    try
                    {
                        _sessionService.ActivateSeafileSession(seafileProfileToActivate);
                    }
                    finally
                    {
                        _isUpdatingSessionService = false;
                    }
                }
            }
            else
            {
                _mainViewModel.CloudConnectionStatus = connectionStatusBadge;
            }

            IsSettingsVisible = forceShowSettings;
            StatusText = $"已连接（{candidateSource.SourceDisplayName}），当前目录共 {rootEntries.Count} 项";
            await RenderCurrentPageAsync();
            SyncRefreshTimerState();
            return true;
        }
        catch (OperationCanceledException)
        {
            candidateSource.Dispose();
            return false;
        }
        catch (Exception ex)
        {
            candidateSource.Dispose();
            if (myLoadRev == Volatile.Read(ref _loadRevision))
            {
                IsConnected = false;
                _isSeafileSessionActive = false;
                _mainViewModel.CloudConnectionStatus = "未连接";
                IsSettingsVisible = true;
                StatusText = preserveSavedCredentialOnFailure
                    ? $"自动连接失败（已保留保存的设置）：{FormatCloudError(ex)}"
                    : FormatCloudError(ex);
            }

            return false;
        }
        finally
        {
            if (myLoadRev == Volatile.Read(ref _loadRevision))
            {
                _isLoading = false;
                IsBusy = false;
            }
        }
    }

    private async Task LoadDirectoryAsync(string directoryPath, bool resetPageIndex, bool isAutoRefresh)
    {
        if (_disposed || _activeSource is null || !IsConnected || _sessionCts is null)
        {
            return;
        }

        if (isAutoRefresh && _isLoading)
        {
            return;
        }

        CancelPendingDirectoryLoad();
        _directoryLoadCts = CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token);
        var ct = _directoryLoadCts.Token;

        var source = _activeSource;
        var myLoadRev = Interlocked.Increment(ref _loadRevision);

        _isLoading = true;
        if (!isAutoRefresh)
        {
            IsBusy = true;
            StatusText = $"正在读取 {directoryPath} ...";
        }

        try
        {
            var entries = await source.ListAsync(directoryPath, ct);
            if (_disposed ||
                myLoadRev != Volatile.Read(ref _loadRevision) ||
                ct.IsCancellationRequested ||
                !ReferenceEquals(_activeSource, source))
            {
                return;
            }

            _allEntries = entries;
            if (resetPageIndex)
            {
                CurrentPageIndex = 1;
            }

            StatusText = $"当前目录：{directoryPath}（共 {entries.Count} 项）";
            await RenderCurrentPageAsync();
        }
        catch (OperationCanceledException)
        {
            // Navigation or disconnect cancelled this request; ignore silently.
        }
        catch (Exception ex)
        {
            if (myLoadRev == Volatile.Read(ref _loadRevision) && !ct.IsCancellationRequested)
            {
                StatusText = FormatCloudError(ex);
            }
        }
        finally
        {
            if (myLoadRev == Volatile.Read(ref _loadRevision))
            {
                _isLoading = false;
                IsBusy = false;
            }
        }
    }

    private async Task RenderCurrentPageAsync()
    {
        var totalCount = _allEntries.Count;
        var pages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)PageSize));
        TotalPages = pages;
        CurrentPageIndex = Math.Clamp(CurrentPageIndex, 1, pages);
        IsEmptyDirectory = totalCount == 0;
        UpdatePaginationSummary();

        var skip = (CurrentPageIndex - 1) * PageSize;
        var slice = _allEntries.Skip(skip).Take(PageSize).ToList();

        PageItems.Clear();
        foreach (var entry in slice)
        {
            var itemVm = new CloudAlbumItemViewModel(entry)
            {
                IsThumbnailLoading = entry.Kind == CloudResourceKind.File
            };
            PageItems.Add(itemVm);
        }

        CancelPendingPageRender();
        var myRenderRev = Interlocked.Increment(ref _renderRevision);

        if (_activeSource is null || _sessionCts is null || _sessionCts.IsCancellationRequested)
        {
            return;
        }

        var source = _activeSource;
        _pageRenderCts = CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token);
        var ct = _pageRenderCts.Token;

        using var concurrency = new SemaphoreSlim(3, 3);
        var tasks = new List<Task>();

        foreach (var itemVm in PageItems)
        {
            if (!itemVm.IsFile)
            {
                continue;
            }

            tasks.Add(LoadThumbnailForItemAsync(itemVm, source, myRenderRev, concurrency, ct));
        }

        if (tasks.Count > 0)
        {
            try
            {
                await Task.WhenAll(tasks);
            }
            catch (OperationCanceledException)
            {
                // Expected on folder switch / page change / disconnect.
            }
        }
    }

    private async Task LoadThumbnailForItemAsync(
        CloudAlbumItemViewModel itemVm,
        ICloudResourceSource source,
        long expectedRenderRev,
        SemaphoreSlim concurrency,
        CancellationToken ct)
    {
        await concurrency.WaitAsync(ct);
        try
        {
            if (ct.IsCancellationRequested || expectedRenderRev != Volatile.Read(ref _renderRevision))
            {
                return;
            }

            var bytes = await ReadEntryBytesCachedAsync(source, itemVm.Entry, ct);
            if (ct.IsCancellationRequested || expectedRenderRev != Volatile.Read(ref _renderRevision))
            {
                return;
            }

            var thumb = await Task.Run(
                () => SafeImageDecoder.DecodeThumbnail(bytes, SafeImageDecoder.ThumbnailMaxEdgePx),
                ct);

            if (ct.IsCancellationRequested ||
                expectedRenderRev != Volatile.Read(ref _renderRevision) ||
                !ReferenceEquals(_activeSource, source))
            {
                return;
            }

            itemVm.Thumbnail = thumb;
            itemVm.HasThumbnailError = false;
        }
        catch (OperationCanceledException)
        {
            // Ignore cancelled thumbnail load.
        }
        catch
        {
            if (expectedRenderRev == Volatile.Read(ref _renderRevision))
            {
                itemVm.HasThumbnailError = true;
            }
        }
        finally
        {
            concurrency.Release();
            if (expectedRenderRev == Volatile.Read(ref _renderRevision))
            {
                itemVm.IsThumbnailLoading = false;
            }
        }
    }

    private async Task InsertPhotoToWhiteboardAsync(CloudAlbumItemViewModel itemVm)
    {
        if (_isInserting || _activeSource is null || _sessionCts is null)
        {
            return;
        }

        var source = _activeSource;
        var ct = _sessionCts.Token;
        var expectedLoadRev = Volatile.Read(ref _loadRevision);

        _isInserting = true;
        IsBusy = true;
        StatusText = $"正在读取并插入「{itemVm.Name}」...";

        try
        {
            var bytes = await ReadEntryBytesCachedAsync(source, itemVm.Entry, ct);
            var encoded = await Task.Run(
                () => SafeImageDecoder.EncodeForBoardInsert(
                    bytes,
                    SafeImageDecoder.InsertMaxLongEdgePx,
                    SafeImageDecoder.InsertJpegQuality),
                ct);

            if (_disposed ||
                ct.IsCancellationRequested ||
                !ReferenceEquals(_activeSource, source) ||
                expectedLoadRev != Volatile.Read(ref _loadRevision))
            {
                return;
            }

            _mainViewModel.PrepareWhiteboardForImageInsert(InsertToNewPage);

            var viewport = _mainViewModel.ViewportInfoProvider?.Invoke()
                ?? (CenterX: 640.0, CenterY: 360.0, ViewportWidthDip: 1280.0, ViewportHeightDip: 720.0);

            var maxWidth = Math.Max(120.0, viewport.ViewportWidthDip * 0.75);
            var maxHeight = Math.Max(120.0, viewport.ViewportHeightDip * 0.75);
            var scale = Math.Min(
                1.0,
                Math.Min(maxWidth / encoded.PixelWidth, maxHeight / encoded.PixelHeight));

            var widthDip = Math.Max(24.0, Math.Round(encoded.PixelWidth * scale, 1));
            var heightDip = Math.Max(24.0, Math.Round(encoded.PixelHeight * scale, 1));

            var boardItem = new BoardImageItem(
                Guid.NewGuid(),
                encoded.MediaType,
                encoded.JpegBytes,
                viewport.CenterX,
                viewport.CenterY,
                widthDip,
                heightDip,
                RotationDegrees: 0.0);

            _mainViewModel.InsertImageToWhiteboard(boardItem);
            StatusText = $"已插入「{itemVm.Name}」";
            HideAlbumIfUnpinnedAction?.Invoke();
        }
        catch (OperationCanceledException)
        {
            // Cancelled due to source switch or disconnect.
        }
        catch (Exception ex)
        {
            StatusText = $"插入失败：{FormatCloudError(ex)}";
        }
        finally
        {
            _isInserting = false;
            IsBusy = false;
        }
    }

    private async Task<byte[]> ReadEntryBytesCachedAsync(
        ICloudResourceSource source,
        CloudResourceEntry entry,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(entry.Version) &&
            _cache.TryGet(entry.Path, entry.Version, out var cachedBytes))
        {
            return cachedBytes;
        }

        var result = await source.ReadBytesAsync(entry, ct);
        var effectiveVersion = !string.IsNullOrWhiteSpace(result.Version)
            ? result.Version
            : entry.Version;

        if (!string.IsNullOrWhiteSpace(effectiveVersion))
        {
            _cache.Set(entry.Path, effectiveVersion, result.Bytes);
        }

        return result.Bytes;
    }

    private void OnRefreshTimerTick(object? sender, EventArgs e)
    {
        if (_disposed ||
            !_isWindowVisible ||
            !IsConnected ||
            IsSettingsVisible ||
            _isLoading ||
            _isInserting ||
            _activeSource is null)
        {
            return;
        }

        _ = LoadDirectoryAsync(CurrentFolder, resetPageIndex: false, isAutoRefresh: true);
    }

    private void SyncRefreshTimerState()
    {
        if (!_disposed && _isWindowVisible && IsConnected && !IsSettingsVisible)
        {
            if (!_refreshTimer.IsEnabled)
            {
                _refreshTimer.Start();
            }
        }
        else if (_refreshTimer.IsEnabled)
        {
            _refreshTimer.Stop();
        }
    }

    private void UpdatePaginationSummary()
    {
        CanGoPrevious = CurrentPageIndex > 1;
        CanGoNext = CurrentPageIndex < TotalPages;
        PageIndicatorText = $"第 {CurrentPageIndex} / {TotalPages} 页";
        CanGoUp = CurrentFolder != "/";
    }

    private void RebuildBreadcrumbs(string folderPath)
    {
        Breadcrumbs.Clear();
        var normalized = NormalizeDisplayFolderPath(folderPath);
        if (normalized == "/")
        {
            Breadcrumbs.Add(new CloudBreadcrumbSegment("根目录", "/", IsCurrent: true));
            CanGoUp = false;
            return;
        }

        Breadcrumbs.Add(new CloudBreadcrumbSegment("根目录", "/", IsCurrent: false));
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var running = string.Empty;
        for (var i = 0; i < parts.Length; i++)
        {
            running = $"{running}/{parts[i]}";
            Breadcrumbs.Add(new CloudBreadcrumbSegment(parts[i], running, IsCurrent: i == parts.Length - 1));
        }

        CanGoUp = true;
    }

    private void ResetSessionCancellation()
    {
        if (_sessionCts is not null)
        {
            try
            {
                _sessionCts.Cancel();
            }
            catch
            {
            }

            _sessionCts.Dispose();
        }

        _sessionCts = new CancellationTokenSource();
    }

    private void CancelPendingDirectoryLoad()
    {
        if (_directoryLoadCts is null)
        {
            return;
        }

        try
        {
            _directoryLoadCts.Cancel();
        }
        catch
        {
        }

        _directoryLoadCts.Dispose();
        _directoryLoadCts = null;
    }

    private void CancelPendingPageRender()
    {
        if (_pageRenderCts is null)
        {
            return;
        }

        try
        {
            _pageRenderCts.Cancel();
        }
        catch
        {
        }

        _pageRenderCts.Dispose();
        _pageRenderCts = null;
    }

    private void DisposeActiveSource()
    {
        if (_activeSource is null)
        {
            return;
        }

        try
        {
            _activeSource.Dispose();
        }
        catch
        {
        }

        _activeSource = null;
    }

    private static string NormalizeDisplayFolderPath(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || folderPath.Trim() == "/")
        {
            return "/";
        }

        var parts = folderPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? "/" : $"/{string.Join('/', parts)}";
    }

    private static string GetParentFolderPath(string folderPath)
    {
        var normalized = NormalizeDisplayFolderPath(folderPath);
        if (normalized == "/")
        {
            return "/";
        }

        var lastSlash = normalized.LastIndexOf('/');
        return lastSlash <= 0 ? "/" : normalized[..lastSlash];
    }

    private static Uri NormalizeBaseUri(Uri uri)
    {
        var builder = new UriBuilder(uri);
        if (!builder.Path.EndsWith('/'))
        {
            builder.Path += "/";
        }

        return builder.Uri;
    }

    private static bool IsSameOriginAndPath(Uri a, Uri? b)
    {
        if (b is null)
        {
            return false;
        }

        return string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) &&
               a.Port == b.Port &&
               string.Equals(a.AbsolutePath, b.AbsolutePath, StringComparison.Ordinal);
    }

    private static string FormatProfileValidationError(ArgumentException ex)
    {
        return ex.ParamName switch
        {
            "serverAddress" => "站点地址无效：请填写有效的 HTTPS 根地址（不含账号密码或查询参数）",
            "token" => "资料库令牌格式无效，请检查后重试",
            _ => "连接参数格式不正确，请检查站点地址与资料库令牌"
        };
    }

    private static string FormatCloudError(Exception ex)
    {
        if (ex is CloudResourceException cloudEx)
        {
            return cloudEx.ErrorKind switch
            {
                CloudResourceErrorKind.Unauthorized => "认证失败（401）：请检查资料库令牌是否正确或已过期",
                CloudResourceErrorKind.Forbidden => "没有访问权限（403）：请检查令牌权限或本地目录权限",
                CloudResourceErrorKind.NotFound => "目标目录或文件不存在（404）",
                CloudResourceErrorKind.InvalidConfiguration => "目录或连接配置无效，请检查设置",
                CloudResourceErrorKind.InvalidName => "文件名或路径包含不安全字符，已拒绝访问",
                CloudResourceErrorKind.InvalidLink => "服务器返回的下载链接无效",
                CloudResourceErrorKind.CrossOriginRejected => "安全拦截：临时下载链接与站点不同源或包含内嵌凭据",
                CloudResourceErrorKind.RedirectRejected => "安全拦截：服务器返回了重定向响应，已拒绝自动跳转",
                CloudResourceErrorKind.UnexpectedHtmlResponse => "服务器返回了网页登录页而非数据，请检查站点地址或反代配置",
                CloudResourceErrorKind.PayloadTooLarge => "照片体积超过 24 MiB 上限，已跳过",
                CloudResourceErrorKind.NetworkOrTimeout => "网络连接失败或超时，请检查网络与服务器状态",
                CloudResourceErrorKind.InvalidResponse => cloudEx.StatusCode.HasValue
                    ? $"服务器响应异常（HTTP {cloudEx.StatusCode.Value}）"
                    : "服务器返回了无法解析的响应数据",
                _ => "读取云相册数据失败，请稍后重试"
            };
        }

        if (ex is InvalidDataException)
        {
            return "图片文件损坏、体积超限或超过 6400 万像素限制";
        }

        return "操作失败，请检查网络连接或文件格式后重试";
    }

    private void OnSeafileSessionChanged(object? sender, SeafileSessionChangedEventArgs e)
    {
        if (_disposed || _isUpdatingSessionService)
        {
            return;
        }

        void HandleSessionChanged()
        {
            if (_disposed || _isUpdatingSessionService)
            {
                return;
            }

            if (e.ChangeKind == SeafileSessionChangeKind.Disconnected)
            {
                if (_isSeafileSessionActive)
                {
                    _refreshTimer.Stop();
                    Interlocked.Increment(ref _loadRevision);
                    Interlocked.Increment(ref _renderRevision);
                    CancelPendingDirectoryLoad();
                    CancelPendingPageRender();
                    ResetSessionCancellation();
                    _cache.Clear();
                    DisposeActiveSource();

                    _isSeafileSessionActive = false;
                    IsConnected = false;
                    IsBusy = false;
                    _isLoading = false;
                    _allEntries = [];
                    PageItems.Clear();
                    CurrentFolder = "/";
                    CurrentPageIndex = 1;
                    IsEmptyDirectory = false;
                    RebuildBreadcrumbs("/");
                    UpdatePaginationSummary();
                    IsSettingsVisible = true;
                    _mainViewModel.CloudConnectionStatus = "未连接";
                    StatusText = "已断开 Seafile 连接";
                }

                return;
            }

            if (e.Profile is { } profile)
            {
                var matchesActiveSeafileSource =
                    _isSeafileSessionActive &&
                    _activeSource is not null &&
                    IsSameProfile(_lastConnectedServerUri, _inMemoryToken, profile);

                if (!matchesActiveSeafileSource)
                {
                    _refreshTimer.Stop();
                    Interlocked.Increment(ref _loadRevision);
                    Interlocked.Increment(ref _renderRevision);
                    CancelPendingDirectoryLoad();
                    CancelPendingPageRender();
                    ResetSessionCancellation();
                    _cache.Clear();
                    DisposeActiveSource();

                    _isSeafileSessionActive = false;
                    _isLoading = false;
                    IsBusy = false;
                    _allEntries = [];
                    PageItems.Clear();
                    CurrentFolder = "/";
                    CurrentPageIndex = 1;
                    IsEmptyDirectory = false;
                    RebuildBreadcrumbs("/");
                    UpdatePaginationSummary();
                    StatusText = "已连接 Seafile，打开云相册后将自动刷新";
                }

                ServerAddress = profile.ServerUri.AbsoluteUri;
                IsRememberConnection = SafeLoadStoredProfile() is not null;
                _inMemoryToken = profile.Token;
                _lastConnectedServerUri = profile.ServerUri;
                if (string.Equals(profile.ServerUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
                {
                    _confirmedHttpUri = profile.ServerUri;
                }

                IsConnected = true;
                _mainViewModel.CloudConnectionStatus = "Seafile 已连接";
            }
        }

        if (_refreshTimer.Dispatcher.CheckAccess())
        {
            HandleSessionChanged();
        }
        else
        {
            _refreshTimer.Dispatcher.BeginInvoke(HandleSessionChanged);
        }
    }

    private SeafileConnectionProfile? SafeLoadStoredProfile()
    {
        try
        {
            return _connectionStore.Load();
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSameProfile(
        Uri? currentUri,
        string? currentToken,
        SeafileConnectionProfile profile)
    {
        return currentUri is not null &&
               IsSameOriginAndPath(currentUri, profile.ServerUri) &&
               string.Equals(currentToken, profile.Token, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_sessionService is not null)
        {
            _sessionService.SessionChanged -= OnSeafileSessionChanged;
        }

        _refreshTimer.Stop();
        _refreshTimer.Tick -= OnRefreshTimerTick;
        CancelPendingDirectoryLoad();
        CancelPendingPageRender();
        if (_sessionCts is not null)
        {
            try
            {
                _sessionCts.Cancel();
            }
            catch
            {
            }

            _sessionCts.Dispose();
            _sessionCts = null;
        }

        _cache.Clear();
        DisposeActiveSource();
    }
}
