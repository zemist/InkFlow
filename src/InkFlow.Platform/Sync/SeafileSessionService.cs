using InkFlow.Core.Sync;

namespace InkFlow.Platform.Sync;

public sealed class SeafileSessionService : ISeafileSessionService, IDisposable
{
    private readonly IConnectionStore _connectionStore;
    private readonly Func<SeafileConnectionProfile, ISeafileGalleryClient> _galleryClientFactory;
    private readonly Func<SeafileConnectionProfile, ICloudResourceSource> _albumSourceFactory;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _restoreLock = new(1, 1);

    private CancellationTokenSource _sessionCts = new();
    private SeafileConnectionProfile? _currentProfile;
    private ISeafileGalleryClient? _galleryClient;
    private bool _hasAttemptedAutoRestore;
    private bool _disposed;

    public SeafileSessionService(
        IConnectionStore connectionStore,
        Func<SeafileConnectionProfile, ISeafileGalleryClient>? galleryClientFactory = null,
        Func<SeafileConnectionProfile, ICloudResourceSource>? albumSourceFactory = null)
    {
        ArgumentNullException.ThrowIfNull(connectionStore);

        _connectionStore = connectionStore;
        _galleryClientFactory = galleryClientFactory ?? (static p => new SeafileApiResourceSource(p));
        _albumSourceFactory = albumSourceFactory ?? (static p => new SeafileApiResourceSource(p));
    }

    public SeafileConnectionProfile? CurrentProfile
    {
        get
        {
            lock (_gate)
            {
                return _currentProfile;
            }
        }
    }

    public bool IsConnected
    {
        get
        {
            lock (_gate)
            {
                return _currentProfile is not null;
            }
        }
    }

    public bool IsHttpsConnected
    {
        get
        {
            lock (_gate)
            {
                return IsHttpsProfile(_currentProfile);
            }
        }
    }

    public bool HasAttemptedAutoRestore
    {
        get
        {
            lock (_gate)
            {
                return _hasAttemptedAutoRestore;
            }
        }
    }

    public CancellationToken SessionToken
    {
        get
        {
            lock (_gate)
            {
                return _sessionCts.Token;
            }
        }
    }

    public event EventHandler<SeafileSessionChangedEventArgs>? SessionChanged;

    public void ActivateSeafileSession(SeafileConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        CancellationTokenSource oldCts;
        ISeafileGalleryClient? oldClient;
        SeafileSessionChangeKind changeKind;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            changeKind = _currentProfile is null
                ? SeafileSessionChangeKind.Connected
                : SeafileSessionChangeKind.Switched;

            oldCts = _sessionCts;
            _sessionCts = new CancellationTokenSource();

            oldClient = _galleryClient;
            _galleryClient = null;
            _currentProfile = profile;

            if (IsHttpsProfile(profile))
            {
                _galleryClient = _galleryClientFactory(profile);
            }
        }

        CancelAndDispose(oldCts, oldClient);
        SessionChanged?.Invoke(this, new SeafileSessionChangedEventArgs(changeKind, profile));
    }

    public void ClearSeafileSession()
    {
        CancellationTokenSource? oldCts = null;
        ISeafileGalleryClient? oldClient = null;
        var raisedDisconnect = false;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_currentProfile is null && _galleryClient is null)
            {
                return;
            }

            oldCts = _sessionCts;
            _sessionCts = new CancellationTokenSource();

            oldClient = _galleryClient;
            _galleryClient = null;
            _currentProfile = null;
            raisedDisconnect = true;
        }

        if (oldCts is not null)
        {
            CancelAndDispose(oldCts, oldClient);
        }

        if (raisedDisconnect)
        {
            SessionChanged?.Invoke(
                this,
                new SeafileSessionChangedEventArgs(SeafileSessionChangeKind.Disconnected, null));
        }
    }

    public ISeafileGalleryClient? GetCurrentGalleryClient()
    {
        lock (_gate)
        {
            if (_disposed || !IsHttpsProfile(_currentProfile))
            {
                return null;
            }

            return _galleryClient;
        }
    }

    public ICloudResourceSource CreateAlbumSource(SeafileConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _albumSourceFactory(profile);
    }

    public async Task<bool> TryRestoreFromStoreAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (_currentProfile is not null)
            {
                _hasAttemptedAutoRestore = true;
                return true;
            }

            if (_hasAttemptedAutoRestore)
            {
                return false;
            }
        }

        await _restoreLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return false;
                }

                if (_currentProfile is not null)
                {
                    _hasAttemptedAutoRestore = true;
                    return true;
                }

                if (_hasAttemptedAutoRestore)
                {
                    return false;
                }
            }

            var saved = _connectionStore.Load();
            if (saved is null)
            {
                lock (_gate)
                {
                    _hasAttemptedAutoRestore = true;
                }

                return false;
            }

            try
            {
                using var source = CreateAlbumSource(saved);
                _ = await source.ListAsync("/", cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Preserve IConnectionStore on transient/auth failure; never call Forget().
                lock (_gate)
                {
                    _hasAttemptedAutoRestore = true;
                }

                return false;
            }

            var shouldActivate = false;
            lock (_gate)
            {
                _hasAttemptedAutoRestore = true;
                if (!_disposed && _currentProfile is null)
                {
                    shouldActivate = true;
                }
            }

            if (shouldActivate)
            {
                ActivateSeafileSession(saved);
            }

            return IsConnected;
        }
        finally
        {
            _restoreLock.Release();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource oldCts;
        ISeafileGalleryClient? oldClient;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            oldCts = _sessionCts;
            oldClient = _galleryClient;
            _galleryClient = null;
            _currentProfile = null;
        }

        CancelAndDispose(oldCts, oldClient);
        _restoreLock.Dispose();
    }

    private static bool IsHttpsProfile(SeafileConnectionProfile? profile)
    {
        return profile is not null &&
               string.Equals(profile.ServerUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    private static void CancelAndDispose(CancellationTokenSource cts, ISeafileGalleryClient? client)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore if already disposed.
        }

        cts.Dispose();
        client?.Dispose();
    }
}
