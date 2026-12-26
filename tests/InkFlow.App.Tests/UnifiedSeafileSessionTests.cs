using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InkFlow.App.Services;
using InkFlow.App.Tests.TestHelpers;
using InkFlow.App.ViewModels;
using InkFlow.Core.Models;
using InkFlow.Core.Preferences;
using InkFlow.Core.Services;
using InkFlow.Core.Shapes;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Sync;

namespace InkFlow.App.Tests;

public sealed class UnifiedSeafileSessionTests : IDisposable
{
    private const string SecretToken = "unified-stage2-token-12345";
    private static readonly Uri HttpsServerUri = new("https://seafile.example.edu/repo/");
    private static readonly Uri HttpServerUri = new("http://seafile.example.local/repo/");

    private readonly string _tempRoot;
    private readonly string _localStampsDir;
    private readonly string _pendingRoot;
    private readonly string _syncedIndexRoot;
    private readonly string _prefsPath;

    public UnifiedSeafileSessionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"inkflow-unified-tests-{Guid.NewGuid():N}");
        _localStampsDir = Path.Combine(_tempRoot, "LocalStamps");
        _pendingRoot = Path.Combine(_tempRoot, "SyncPending");
        _syncedIndexRoot = Path.Combine(_tempRoot, "SyncState");
        _prefsPath = Path.Combine(_tempRoot, "prefs.json");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp test directory.
        }
    }

    [Fact]
    public Task ConnectOnceViaCloudAlbum_PowersBothAlbumAndGalleryAutoSync_AndUploadsPreExistingLocalStamps()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var server = new MockSeafileServer(galleryDirExists: false);
            var remoteId = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var remoteFileName = StampFilenameCodec.FormatRemoteFileName(remoteId, "云端弹簧");
            server.SeedRemoteFile(remoteFileName, CreateStampJsonBytes(remoteId, "云端弹簧"), version: "remote-v1");

            using var harness = CreateHarness(server);

            // Pre-existing local stamp created before connecting to Seafile.
            var preExistingLocal = harness.LocalRepo.CreateFromStrokes("实验滑块", CreateSampleStrokes());
            await harness.GalleryVm.RefreshOnPanelOpenedAsync();
            Assert.Equal("未连接 Seafile（仅本机 · 1 个）", harness.GalleryVm.StatusText);
            Assert.Single(harness.GalleryVm.Items);

            harness.AlbumVm.ServerAddress = HttpsServerUri.AbsoluteUri;
            harness.AlbumVm.IsRememberConnection = true;
            await harness.AlbumVm.ConnectSeafileAsync(SecretToken);

            // Wait deterministically for background connect-sync and UI dispatch.
            await harness.SyncService.RefreshAsync();
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.True(harness.AlbumVm.IsConnected);
            Assert.True(harness.Session.IsConnected);
            Assert.True(harness.Session.IsHttpsConnected);
            Assert.Equal("Seafile 已连接", harness.MainVm.CloudConnectionStatus);
            Assert.NotNull(harness.Store.Load());

            // Pre-existing local stamp must have been uploaded with replace=0.
            var expectedLocalRemoteName = StampFilenameCodec.FormatRemoteFileName(preExistingLocal.Id, "实验滑块");
            Assert.True(server.RemoteFileExists(expectedLocalRemoteName));
            var upload = Assert.Single(server.UploadedRecords);
            Assert.Equal("/InkFlow/Gallery/v1/", upload.ParentDir);
            Assert.Equal("0", upload.Replace);
            Assert.Equal(expectedLocalRemoteName, upload.FileName);
            Assert.All(server.TransferRequests, r => Assert.Null(r.AuthorizationScheme));

            // Gallery ViewModel now displays both cloud & auto-uploaded stamps without pending badges.
            Assert.True(harness.GalleryVm.IsConnected);
            Assert.True(harness.GalleryVm.IsHttpsConnected);
            Assert.Equal("云端 2 个", harness.GalleryVm.StatusText);
            Assert.Equal(2, harness.GalleryVm.Items.Count);
            Assert.All(harness.GalleryVm.Items, i => Assert.False(i.ShowPendingBadge));

            // Saving a new stamp via StampGalleryViewModel syncs to Seafile and updates Items.
            var saveResult = await harness.GalleryVm.SaveStampAsync("电压表", CreateSampleStrokes());
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.Equal(SyncOperationStatus.Succeeded, saveResult.Status);
            Assert.Equal("云端 3 个", harness.GalleryVm.StatusText);
            Assert.Equal(3, harness.GalleryVm.Items.Count);
            Assert.Contains(harness.GalleryVm.Items, i => i.Title == "电压表" && !i.ShowPendingBadge);
        });
    }

    [Fact]
    public Task OpeningGalleryBeforeCloudAlbum_RestoresOnceAndCloudAlbumAdoptsSessionWithoutCancellingToken()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var server = new MockSeafileServer(galleryDirExists: true);
            var remoteId = Guid.Parse("22222222-3333-4444-5555-666666666666");
            var remoteName = StampFilenameCodec.FormatRemoteFileName(remoteId, "光学棱镜");
            server.SeedRemoteFile(remoteName, CreateStampJsonBytes(remoteId, "光学棱镜"), version: "v1");

            var savedProfile = SeafileConnectionProfile.Create(HttpsServerUri.AbsoluteUri, SecretToken);
            var store = new InMemoryConnectionStore(savedProfile);
            var localRepo = new FileCustomStampRepository(_localStampsDir);
            var mainVm = CreateMainViewModel(localRepo);

            using var session = new SeafileSessionService(
                store,
                galleryClientFactory: p => new SeafileApiResourceSource(p, server.ApiHandler, server.TransferHandler, disposeHandlers: false),
                albumSourceFactory: p => new SeafileApiResourceSource(p, server.ApiHandler, server.TransferHandler, disposeHandlers: false));

            session.SessionChanged += (_, e) =>
            {
                mainVm.CloudConnectionStatus = e.ChangeKind == SeafileSessionChangeKind.Disconnected
                    ? "未连接"
                    : "Seafile 已连接";
            };

            using var syncService = new SeafileGallerySyncService(
                session,
                localRepo,
                uri => new FilePendingStampQueue(uri, _pendingRoot),
                uri => new FileSyncedStampIndex(uri, _syncedIndexRoot));

            using var galleryVm = new StampGalleryViewModel(syncService, session);

            // 1) Open Gallery BEFORE CloudAlbumViewModel exists/opens.
            await galleryVm.RefreshOnPanelOpenedAsync();
            await syncService.RefreshAsync();
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.True(session.HasAttemptedAutoRestore);
            Assert.True(session.IsHttpsConnected);
            Assert.Equal("Seafile 已连接", mainVm.CloudConnectionStatus);
            Assert.Equal(1, server.RootListCalls);
            Assert.Equal("云端 1 个", galleryVm.StatusText);
            var galleryItem = Assert.Single(galleryVm.Items);
            Assert.Equal("光学棱镜", galleryItem.Title);

            var activeSessionToken = session.SessionToken;
            var sessionChangedAfterRestore = 0;
            session.SessionChanged += (_, _) => sessionChangedAfterRestore++;

            // 2) Subsequently open CloudAlbumViewModel -> adopts active session without re-activating or cancelling token.
            using var albumVm = new CloudAlbumViewModel(mainVm, store, new FakeFileDialogService(), session);
            await albumVm.OpenAsync(openSettings: false);

            Assert.False(activeSessionToken.IsCancellationRequested);
            Assert.Equal(0, sessionChangedAfterRestore);
            Assert.Equal(2, server.RootListCalls);
            Assert.True(albumVm.IsConnected);
            Assert.False(albumVm.IsSettingsVisible);
            Assert.True(albumVm.IsRememberConnection);
            Assert.Equal(HttpsServerUri.AbsoluteUri, albumVm.ServerAddress);
            Assert.Equal("Seafile 已连接", mainVm.CloudConnectionStatus);
        });
    }

    [Fact]
    public Task DisconnectAndSwitchToLocalFolder_ClearsSessionTokenCacheAndResetsGalleryToLocalOnly()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var server = new MockSeafileServer(galleryDirExists: true);
            var remoteOnlyId = Guid.Parse("33333333-4444-5555-6666-777777777777");
            var remoteOnlyName = StampFilenameCodec.FormatRemoteFileName(remoteOnlyId, "云端天平");
            var remoteOnlyBytes = CreateStampJsonBytes(remoteOnlyId, "云端天平");
            server.SeedRemoteFile(remoteOnlyName, remoteOnlyBytes, version: "v1");

            var localAlbumDir = Path.Combine(_tempRoot, "LocalPhotos");
            Directory.CreateDirectory(localAlbumDir);

            using var harness = CreateHarness(server);

            // Connect to Seafile HTTPS with zero local stamps so disconnect drops back to empty local state.
            harness.AlbumVm.ServerAddress = HttpsServerUri.AbsoluteUri;
            harness.AlbumVm.IsRememberConnection = true;
            await harness.AlbumVm.ConnectSeafileAsync(SecretToken);
            await harness.SyncService.RefreshAsync();
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.Equal("云端 1 个", harness.GalleryVm.StatusText);
            Assert.Single(harness.GalleryVm.Items);
            Assert.Equal(1, server.GetDownloadCount($"/InkFlow/Gallery/v1/{remoteOnlyName}"));

            // 1) DisconnectAndForget clears session, cancels SessionToken, clears cache, and resets Gallery status.
            var tokenBeforeDisconnect = harness.Session.SessionToken;
            server.ClearLogs();

            harness.AlbumVm.DisconnectAndForgetCommand.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.True(tokenBeforeDisconnect.IsCancellationRequested);
            Assert.False(harness.Session.IsConnected);
            Assert.False(harness.Session.IsHttpsConnected);
            Assert.Null(harness.Session.GetCurrentGalleryClient());
            Assert.Equal(1, harness.Store.ForgetCallCount);
            Assert.Null(harness.Store.Load());
            Assert.Equal("未连接", harness.MainVm.CloudConnectionStatus);
            Assert.False(harness.GalleryVm.IsConnected);
            Assert.False(harness.GalleryVm.IsHttpsConnected);
            Assert.Empty(harness.GalleryVm.Items);
            Assert.Equal("未连接 Seafile（仅本机）", harness.GalleryVm.StatusText);

            // Reconnect -> cache was cleared on disconnect, so remote file must be re-downloaded.
            harness.AlbumVm.ServerAddress = HttpsServerUri.AbsoluteUri;
            await harness.AlbumVm.ConnectSeafileAsync(SecretToken);
            await harness.SyncService.RefreshAsync();
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.Equal(2, server.GetDownloadCount($"/InkFlow/Gallery/v1/{remoteOnlyName}"));
            Assert.Single(harness.GalleryVm.Items);

            // Add a local stamp while disconnected? First create local stamp, then switch album to a local folder.
            var localStamp = harness.LocalRepo.CreateFromStrokes("本机量筒", CreateSampleStrokes());
            var tokenBeforeLocalSwitch = harness.Session.SessionToken;

            await harness.AlbumVm.ConnectLocalFolderPathCommand.ExecuteAsync(localAlbumDir);
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.True(tokenBeforeLocalSwitch.IsCancellationRequested);
            Assert.False(harness.Session.IsConnected);
            Assert.Null(harness.Session.GetCurrentGalleryClient());
            Assert.True(harness.AlbumVm.IsConnected);
            Assert.Equal("本地目录", harness.MainVm.CloudConnectionStatus);

            // Remote-only item dropped; only local stamp remains with local-only status.
            Assert.False(harness.GalleryVm.IsConnected);
            Assert.Equal("未连接 Seafile（仅本机 · 1 个）", harness.GalleryVm.StatusText);
            var remainingLocal = Assert.Single(harness.GalleryVm.Items);
            Assert.Equal(localStamp.Id, remainingLocal.Stamp.Id);
            Assert.False(remainingLocal.ShowPendingBadge);
        });
    }

    [Fact]
    public Task ExternalSessionActivationAfterLocalFolder_AndServerSwitch_AdoptsNewSeafileSourceOnOpen()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var serverAUri = new Uri("https://server-a.example.edu/repo/");
            var serverBUri = new Uri("https://server-b.example.edu/repo/");

            var serverA = new MockSeafileServer(galleryDirExists: true);
            serverA.SeedRootImage("server-a-photo.jpg", SyntheticImageFactory.CreateJpegWithExifOrientation(32, 32, 1));

            var serverB = new MockSeafileServer(galleryDirExists: true);
            serverB.SeedRootImage("server-b-photo.jpg", SyntheticImageFactory.CreateJpegWithExifOrientation(32, 32, 1));

            var servers = new Dictionary<string, MockSeafileServer>(StringComparer.OrdinalIgnoreCase)
            {
                [serverAUri.Host] = serverA,
                [serverBUri.Host] = serverB
            };

            var localAlbumDir = Path.Combine(_tempRoot, "LocalPhotosBeforeExternalConnect");
            Directory.CreateDirectory(localAlbumDir);
            await File.WriteAllBytesAsync(Path.Combine(localAlbumDir, "local-only.png"), CreateSamplePngBytes(24, 24));

            var store = new InMemoryConnectionStore();
            var localRepo = new FileCustomStampRepository(_localStampsDir);
            var mainVm = CreateMainViewModel(localRepo);

            using var session = new SeafileSessionService(
                store,
                galleryClientFactory: p =>
                {
                    var target = servers[p.ServerUri.Host];
                    return new SeafileApiResourceSource(p, target.ApiHandler, target.TransferHandler, disposeHandlers: false);
                },
                albumSourceFactory: p =>
                {
                    var target = servers[p.ServerUri.Host];
                    return new SeafileApiResourceSource(p, target.ApiHandler, target.TransferHandler, disposeHandlers: false);
                });

            using var albumVm = new CloudAlbumViewModel(mainVm, store, new FakeFileDialogService(), session);

            // 1. Connect CloudAlbumViewModel to a local folder containing local-only.png.
            await albumVm.ConnectLocalFolderPathCommand.ExecuteAsync(localAlbumDir);
            Assert.True(albumVm.IsConnected);
            Assert.False(albumVm.IsSettingsVisible);
            Assert.Equal("本地目录", mainVm.CloudConnectionStatus);
            Assert.Contains(albumVm.PageItems, item => item.Name == "local-only.png");

            // 2. Externally activate Seafile HTTPS session on serverA (e.g. from another entry point).
            var profileA = SeafileConnectionProfile.Create(serverAUri.AbsoluteUri, SecretToken);
            session.ActivateSeafileSession(profileA);
            await Dispatcher.Yield(DispatcherPriority.Background);

            // 3. Open CloudAlbumViewModel -> must dispose local folder source and adopt serverA.
            await albumVm.OpenAsync(openSettings: false);

            Assert.True(albumVm.IsConnected);
            Assert.False(albumVm.IsSettingsVisible);
            Assert.Equal(serverAUri.AbsoluteUri, albumVm.ServerAddress);
            Assert.Equal("Seafile 已连接", mainVm.CloudConnectionStatus);
            Assert.True(serverA.RootListCalls >= 1);
            Assert.DoesNotContain(albumVm.PageItems, item => item.Name == "local-only.png");
            Assert.Contains(albumVm.PageItems, item => item.Name == "server-a-photo.jpg");

            // 4. Externally switch from serverA to serverB -> OpenAsync(false) must adopt serverB.
            var profileB = SeafileConnectionProfile.Create(serverBUri.AbsoluteUri, "second-server-token");
            session.ActivateSeafileSession(profileB);
            await Dispatcher.Yield(DispatcherPriority.Background);

            await albumVm.OpenAsync(openSettings: false);

            Assert.True(albumVm.IsConnected);
            Assert.False(albumVm.IsSettingsVisible);
            Assert.Equal(serverBUri.AbsoluteUri, albumVm.ServerAddress);
            Assert.Equal("Seafile 已连接", mainVm.CloudConnectionStatus);
            Assert.True(serverB.RootListCalls >= 1);
            Assert.DoesNotContain(albumVm.PageItems, item => item.Name == "local-only.png");
            Assert.DoesNotContain(albumVm.PageItems, item => item.Name == "server-a-photo.jpg");
            Assert.Contains(albumVm.PageItems, item => item.Name == "server-b-photo.jpg");
        });
    }

    [Fact]
    public Task ConnectPlainHttpViaCloudAlbum_ActivatesSessionWithoutGalleryClientAndShowsHttpsWarning()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var server = new MockSeafileServer(galleryDirExists: true);
            using var harness = CreateHarness(server);

            harness.AlbumVm.ServerAddress = HttpServerUri.AbsoluteUri;
            harness.AlbumVm.ConfirmPlainHttpCallback = _ => true;
            await harness.AlbumVm.ConnectSeafileAsync(SecretToken);
            await Dispatcher.Yield(DispatcherPriority.Background);

            Assert.True(harness.AlbumVm.IsConnected);
            Assert.True(harness.Session.IsConnected);
            Assert.False(harness.Session.IsHttpsConnected);
            Assert.Null(harness.Session.GetCurrentGalleryClient());
            Assert.True(harness.GalleryVm.IsConnected);
            Assert.False(harness.GalleryVm.IsHttpsConnected);
            Assert.Equal("需要 HTTPS 连接才可同步图案库（当前仅本机）", harness.GalleryVm.StatusText);
        });
    }

    [Fact]
    public void ScopeGuardrails_NoForbiddenCategoryModeOrReadOnlyPropertiesOrMenuItemsExist()
    {
        string[] forbiddenMemberFragments =
        [
            "Category",
            "Categories",
            "ReadOnly",
            "SyncMode",
            "ModePicker",
            "LocalSyncFolder"
        ];

        var vmMembers = typeof(StampGalleryViewModel)
            .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Select(static m => m.Name)
            .Concat(typeof(StampGalleryItemViewModel)
                .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                .Select(static m => m.Name))
            .ToArray();

        foreach (var fragment in forbiddenMemberFragments)
        {
            Assert.DoesNotContain(
                vmMembers,
                name => name.Contains(fragment, StringComparison.OrdinalIgnoreCase));
        }

        var pinnedPanelXamlPath = FindWorkspaceFile("src/InkFlow.App/Views/PinnedToolPanelWindow.xaml");
        Assert.NotNull(pinnedPanelXamlPath);
        var xaml = File.ReadAllText(pinnedPanelXamlPath!);

        Assert.DoesNotContain("修改分类", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("复制本机已有收藏到同步目录", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("图库同步", xaml, StringComparison.Ordinal);
        Assert.Contains("插入画布", xaml, StringComparison.Ordinal);
        Assert.Contains("重命名", xaml, StringComparison.Ordinal);
        Assert.Contains("删除", xaml, StringComparison.Ordinal);
        Assert.Contains("重试同步", xaml, StringComparison.Ordinal);
    }

    private UnifiedHarness CreateHarness(MockSeafileServer server)
    {
        var store = new InMemoryConnectionStore();
        var localRepo = new FileCustomStampRepository(_localStampsDir);
        var mainVm = CreateMainViewModel(localRepo);

        var session = new SeafileSessionService(
            store,
            galleryClientFactory: p => new SeafileApiResourceSource(p, server.ApiHandler, server.TransferHandler, disposeHandlers: false),
            albumSourceFactory: p => new SeafileApiResourceSource(p, server.ApiHandler, server.TransferHandler, disposeHandlers: false));

        var syncService = new SeafileGallerySyncService(
            session,
            localRepo,
            uri => new FilePendingStampQueue(uri, _pendingRoot),
            uri => new FileSyncedStampIndex(uri, _syncedIndexRoot));

        var galleryVm = new StampGalleryViewModel(syncService, session);
        var albumVm = new CloudAlbumViewModel(mainVm, store, new FakeFileDialogService(), session);

        return new UnifiedHarness(store, localRepo, mainVm, session, syncService, galleryVm, albumVm);
    }

    private MainViewModel CreateMainViewModel(ICustomStampRepository localRepo)
    {
        var boardSession = new BoardSessionService(new InkDocument([new BoardPage(Guid.NewGuid(), BoardBackground.WarmYellow)]));
        return new MainViewModel(
            boardSession,
            new ShapeGeneratorRegistry(),
            new JsonDocumentSerializer(),
            new FakeDisplayService(),
            new FakeFileDialogService(),
            localRepo,
            new JsonUserPreferencesService(_prefsPath));
    }

    private static string? FindWorkspaceFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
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

    private static byte[] CreateSamplePngBytes(int width, int height)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private sealed class UnifiedHarness : IDisposable
    {
        public UnifiedHarness(
            InMemoryConnectionStore store,
            FileCustomStampRepository localRepo,
            MainViewModel mainVm,
            SeafileSessionService session,
            SeafileGallerySyncService syncService,
            StampGalleryViewModel galleryVm,
            CloudAlbumViewModel albumVm)
        {
            Store = store;
            LocalRepo = localRepo;
            MainVm = mainVm;
            Session = session;
            SyncService = syncService;
            GalleryVm = galleryVm;
            AlbumVm = albumVm;
        }

        public InMemoryConnectionStore Store { get; }
        public FileCustomStampRepository LocalRepo { get; }
        public MainViewModel MainVm { get; }
        public SeafileSessionService Session { get; }
        public SeafileGallerySyncService SyncService { get; }
        public StampGalleryViewModel GalleryVm { get; }
        public CloudAlbumViewModel AlbumVm { get; }

        public void Dispose()
        {
            AlbumVm.Dispose();
            GalleryVm.Dispose();
            SyncService.Dispose();
            Session.Dispose();
        }
    }

    private sealed class FakeDisplayService : IDisplayService
    {
        private static readonly DisplayInfo Primary = new(
            @"\\.\DISPLAY1",
            "Test Display",
            new RectPx(0, 0, 1920, 1080),
            new RectPx(0, 0, 1920, 1040),
            1.0,
            IsPrimary: true);

        public event EventHandler? DisplaysChanged
        {
            add { }
            remove { }
        }

        public IReadOnlyList<DisplayInfo> GetDisplays() => [Primary];
        public DisplayInfo GetPrimaryDisplay() => Primary;
        public DisplayInfo? FindById(string id) => id == Primary.Id ? Primary : null;
    }

    private sealed class FakeFileDialogService : IFileDialogService
    {
        public string? ShowSaveDocumentDialog(string defaultFileName) => null;
        public string? ShowOpenDocumentDialog() => null;
        public string? ShowExportPngDialog(string defaultFileName) => null;
        public string? ShowSelectFolderDialog(string title) => null;
    }

    private sealed class InMemoryConnectionStore(SeafileConnectionProfile? initialProfile = null) : IConnectionStore
    {
        private SeafileConnectionProfile? _stored = initialProfile;

        public int ForgetCallCount { get; private set; }

        public SeafileConnectionProfile? Load() => _stored;
        public void Save(SeafileConnectionProfile profile) => _stored = profile;

        public void Forget()
        {
            ForgetCallCount++;
            _stored = null;
        }
    }

    private sealed class MockSeafileServer
    {
        private readonly object _gate = new();
        private readonly HashSet<string> _directories = new(StringComparer.Ordinal);
        private readonly Dictionary<string, RemoteFileRecord> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RemoteFileRecord> _rootFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, byte[]> _pendingTransfers = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, int> _downloadCounts = new(StringComparer.Ordinal);
        private int _versionCounter;

        public MockSeafileServer(bool galleryDirExists)
        {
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
        public List<RecordedHttpRequest> TransferRequests { get; } = [];
        public List<UploadRecord> UploadedRecords { get; } = [];
        public int RootListCalls { get; private set; }

        public void ClearLogs()
        {
            lock (_gate)
            {
                TransferRequests.Clear();
                UploadedRecords.Clear();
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

        public void SeedRootImage(string fileName, byte[] bytes, string? version = null)
        {
            lock (_gate)
            {
                var ver = version ?? $"v{++_versionCounter}";
                _rootFiles[fileName] = new RemoteFileRecord(fileName, (byte[])bytes.Clone(), ver, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
        }

        public bool RemoteFileExists(string fileName)
        {
            lock (_gate)
            {
                return _files.ContainsKey(fileName);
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

            var uri = request.RequestUri!;
            var queryPath = ExtractQueryPath(uri) ?? "/";

            if (uri.AbsolutePath.EndsWith("/dir/", StringComparison.Ordinal))
            {
                if (request.Method == HttpMethod.Get)
                {
                    if (string.Equals(queryPath, "/", StringComparison.Ordinal))
                    {
                        lock (_gate)
                        {
                            RootListCalls++;
                        }
                    }

                    return HandleGetDir(queryPath);
                }

                if (request.Method == HttpMethod.Post && body == "operation=mkdir")
                {
                    lock (_gate)
                    {
                        _directories.Add(queryPath);
                    }

                    return JsonResponse(HttpStatusCode.OK, "\"success\"");
                }
            }

            if (uri.AbsolutePath.EndsWith("/download-link/", StringComparison.Ordinal) &&
                request.Method == HttpMethod.Get)
            {
                var isGalleryFile = queryPath.StartsWith("/InkFlow/Gallery/v1/", StringComparison.Ordinal);
                var fileName = isGalleryFile
                    ? queryPath["/InkFlow/Gallery/v1/".Length..]
                    : queryPath.TrimStart('/');

                byte[]? bytesToServe;
                lock (_gate)
                {
                    var map = isGalleryFile ? _files : _rootFiles;
                    bytesToServe = map.TryGetValue(fileName, out var rec) ? (byte[])rec.Bytes.Clone() : null;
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
                        _files[newName] = existing with { FileName = newName, Version = $"v{++_versionCounter}" };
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

                    if (normalizedNoSlash == "/")
                    {
                        foreach (var rec in _rootFiles.Values)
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
                    request.Headers.Authorization?.Scheme));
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
                string? parentDir = null;
                string? replace = null;
                string? fileName = null;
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
                        fileBytes = await part.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    }
                }

                if (string.IsNullOrWhiteSpace(fileName) || fileBytes is null)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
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
                        fileName));

                    _files[fileName] = new RemoteFileRecord(
                        fileName,
                        (byte[])fileBytes.Clone(),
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

    private sealed record RecordedHttpRequest(HttpMethod Method, Uri Uri, string? AuthorizationScheme);
    private sealed record UploadRecord(string ParentDir, string Replace, string FileName);

    private sealed class DelegateHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }
}
