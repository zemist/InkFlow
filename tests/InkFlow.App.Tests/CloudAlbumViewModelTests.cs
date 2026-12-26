using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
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

namespace InkFlow.App.Tests;

public sealed class CloudAlbumViewModelTests : IDisposable
{
    private readonly string _tempRoot;

    public CloudAlbumViewModelTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"inkflow-app-tests-{Guid.NewGuid():N}");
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
    public Task LocalFolderSource_PaginationNavigationAndPhotoInsertion_WorksEndToEnd()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var albumDir = Path.Combine(_tempRoot, "album");
            var subDir = Path.Combine(albumDir, "SubFolder");
            Directory.CreateDirectory(subDir);

            // 10 images + 1 subdirectory = 11 root entries (2 pages at PageSize = 8)
            var wideJpeg = SyntheticImageFactory.CreateJpegWithExifOrientation(2400, 1200, 1);
            for (var i = 1; i <= 10; i++)
            {
                await File.WriteAllBytesAsync(Path.Combine(albumDir, $"photo-{i:D2}.jpg"), wideJpeg);
            }

            await File.WriteAllBytesAsync(Path.Combine(subDir, "nested.jpg"), wideJpeg);

            var (mainVm, session) = CreateMainViewModel();
            mainVm.CanvasMode = CanvasMode.DesktopAnnotation;
            mainVm.ViewportInfoProvider = () => (
                CenterX: 1000.0,
                CenterY: 500.0,
                ViewportWidthDip: 1200.0,
                ViewportHeightDip: 800.0);

            var fileDialogs = new FakeFileDialogService { FolderToReturn = albumDir };
            var connectionStore = new MockConnectionStore();

            using var vm = new CloudAlbumViewModel(mainVm, connectionStore, fileDialogs);
            await vm.BrowseAndConnectLocalFolderCommand.ExecuteAsync(null);

            Assert.True(vm.IsConnected);
            Assert.False(vm.IsSettingsVisible);
            Assert.Equal("/", vm.CurrentFolder);
            Assert.False(vm.CanGoUp);
            Assert.Equal(2, vm.TotalPages);
            Assert.Equal(1, vm.CurrentPageIndex);
            Assert.Equal(CloudAlbumViewModel.PageSize, vm.PageItems.Count);
            Assert.False(vm.CanGoPrevious);
            Assert.True(vm.CanGoNext);

            await WaitForThumbnailsAsync(vm);

            // Page 2 should contain the remaining 3 items
            vm.NextPageCommand.Execute(null);
            Assert.Equal(2, vm.CurrentPageIndex);
            Assert.Equal(3, vm.PageItems.Count);
            Assert.True(vm.CanGoPrevious);
            Assert.False(vm.CanGoNext);

            await WaitForThumbnailsAsync(vm);

            // Previous back to Page 1
            vm.PreviousPageCommand.Execute(null);
            Assert.Equal(1, vm.CurrentPageIndex);
            Assert.Equal(CloudAlbumViewModel.PageSize, vm.PageItems.Count);

            await WaitForThumbnailsAsync(vm);

            // Folder navigation (LocalFolderResourceSource sorts directories first, so SubFolder is on Page 1)
            var folderItem = Assert.Single(vm.PageItems, item => item.IsDirectory && item.Name == "SubFolder");
            await vm.OpenItemCommand.ExecuteAsync(folderItem);

            Assert.Equal("/SubFolder", vm.CurrentFolder);
            Assert.True(vm.CanGoUp);
            Assert.Single(vm.PageItems);
            Assert.Equal("nested.jpg", vm.PageItems[0].Name);

            await WaitForThumbnailsAsync(vm);

            // Go up back to root
            await vm.GoUpFolderCommand.ExecuteAsync(null);
            Assert.Equal("/", vm.CurrentFolder);
            Assert.False(vm.CanGoUp);

            await WaitForThumbnailsAsync(vm);

            // Insert photo into a new whiteboard page, centered and fitted <= 75% of viewport
            var initialPageCount = session.PageCount;
            vm.InsertToNewPage = true;
            var photoItem = vm.PageItems.First(item => item.IsFile);
            await vm.OpenItemCommand.ExecuteAsync(photoItem);

            Assert.Equal(CanvasMode.Whiteboard, mainVm.CanvasMode);
            Assert.Equal(initialPageCount + 1, session.PageCount);

            var inserted = Assert.Single(session.CurrentPage.Images);
            Assert.Equal("image/jpeg", inserted.MediaType);
            Assert.NotEmpty(inserted.ImageBytes);
            Assert.Equal(1000.0, inserted.CenterX, precision: 2);
            Assert.Equal(500.0, inserted.CenterY, precision: 2);
            Assert.True(inserted.Width <= 1200.0 * 0.75 + 0.1);
            Assert.True(inserted.Height <= 800.0 * 0.75 + 0.1);
            Assert.InRange(inserted.Width / inserted.Height, 1.95, 2.05);
        });
    }

    [Fact]
    public Task FailedAutoRestore_Unauthorized401_KeepsSettingsVisibleAndPreservesConnectionStore()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var serverTask = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                await using var stream = client.GetStream();
                await DrainHttpHeadersAsync(stream);
                var payload = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(payload);
            });

            var savedProfile = SeafileConnectionProfile.Create(
                $"http://127.0.0.1:{port}/",
                "expired-test-token",
                allowHttp: true);

            var (mainVm, _) = CreateMainViewModel();
            var connectionStore = new MockConnectionStore(savedProfile);

            using var vm = new CloudAlbumViewModel(mainVm, connectionStore, new FakeFileDialogService());
            await vm.OpenAsync(openSettings: false);
            await serverTask;

            Assert.True(vm.IsSettingsVisible);
            Assert.False(vm.IsConnected);
            Assert.True(vm.IsRememberConnection);
            Assert.Contains("认证失败", vm.StatusText);
            Assert.Contains("401", vm.StatusText);
            Assert.Equal(0, connectionStore.ForgetCallCount);
            Assert.NotNull(connectionStore.Load());
            Assert.Equal("未连接", mainVm.CloudConnectionStatus);
        });
    }

    [Fact]
    public Task FailedAutoRestore_NetworkError_KeepsSettingsVisibleAndPreservesConnectionStore()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            int closedPort;
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
            }

            var savedProfile = SeafileConnectionProfile.Create(
                $"http://127.0.0.1:{closedPort}/",
                "saved-token",
                allowHttp: true);

            var (mainVm, _) = CreateMainViewModel();
            var connectionStore = new MockConnectionStore(savedProfile);

            using var vm = new CloudAlbumViewModel(mainVm, connectionStore, new FakeFileDialogService());
            await vm.OpenAsync(openSettings: false);

            Assert.True(vm.IsSettingsVisible);
            Assert.False(vm.IsConnected);
            Assert.True(vm.IsRememberConnection);
            Assert.Contains("网络", vm.StatusText);
            Assert.Equal(0, connectionStore.ForgetCallCount);
            Assert.NotNull(connectionStore.Load());
        });
    }

    [Fact]
    public Task DisconnectAndForget_ClearsCacheAndStateAndCallsStoreForget()
    {
        return StaThreadRunner.RunAsync(async () =>
        {
            var albumDir = Path.Combine(_tempRoot, "cache-check");
            Directory.CreateDirectory(albumDir);

            var photoPath = Path.Combine(albumDir, "sample.jpg");
            var fixedTimestampUtc = new DateTime(2026, 1, 15, 8, 30, 0, DateTimeKind.Utc);

            // First version: wide 200x100
            await File.WriteAllBytesAsync(photoPath, SyntheticImageFactory.CreateJpegWithExifOrientation(200, 100, 1));
            File.SetLastWriteTimeUtc(photoPath, fixedTimestampUtc);

            var (mainVm, _) = CreateMainViewModel();
            var connectionStore = new MockConnectionStore(
                SeafileConnectionProfile.Create("https://seafile.invalid/", "placeholder-token"));

            using var vm = new CloudAlbumViewModel(mainVm, connectionStore, new FakeFileDialogService());
            vm.LocalFolderPath = albumDir;
            vm.IsRememberConnection = true;
            await vm.ConnectLocalFolderPathCommand.ExecuteAsync(albumDir);
            await WaitForThumbnailsAsync(vm);

            var firstThumb = Assert.Single(vm.PageItems).Thumbnail;
            Assert.NotNull(firstThumb);
            Assert.True(firstThumb.PixelWidth > firstThumb.PixelHeight);

            // Overwrite file with portrait 100x200 while keeping the exact same mtime (cache version key)
            await File.WriteAllBytesAsync(photoPath, SyntheticImageFactory.CreateJpegWithExifOrientation(100, 200, 1));
            File.SetLastWriteTimeUtc(photoPath, fixedTimestampUtc);

            // Before disconnect, refresh hits ByteLruCache and keeps the 200x100 wide thumbnail
            await vm.RefreshCommand.ExecuteAsync(null);
            await WaitForThumbnailsAsync(vm);
            var cachedThumb = Assert.Single(vm.PageItems).Thumbnail;
            Assert.NotNull(cachedThumb);
            Assert.True(cachedThumb.PixelWidth > cachedThumb.PixelHeight);

            // Disconnect clears ByteLruCache, state, and calls IConnectionStore.Forget()
            vm.DisconnectAndForgetCommand.Execute(null);

            Assert.Equal(1, connectionStore.ForgetCallCount);
            Assert.Null(connectionStore.Load());
            Assert.False(vm.IsConnected);
            Assert.True(vm.IsSettingsVisible);
            Assert.False(vm.IsRememberConnection);
            Assert.Empty(vm.PageItems);
            Assert.Equal("/", vm.CurrentFolder);
            Assert.Equal("未连接", mainVm.CloudConnectionStatus);

            // Reconnect to the same folder -> cache was cleared, so portrait 100x200 is decoded from disk
            await vm.ConnectLocalFolderPathCommand.ExecuteAsync(albumDir);
            await WaitForThumbnailsAsync(vm);

            var reloadedThumb = Assert.Single(vm.PageItems).Thumbnail;
            Assert.NotNull(reloadedThumb);
            Assert.True(reloadedThumb.PixelHeight > reloadedThumb.PixelWidth);
        });
    }

    private (MainViewModel MainViewModel, BoardSessionService Session) CreateMainViewModel()
    {
        var session = new BoardSessionService(new InkDocument([new BoardPage(Guid.NewGuid(), BoardBackground.WarmYellow)]));
        var stampsDir = Path.Combine(_tempRoot, "stamps");
        var prefsPath = Path.Combine(_tempRoot, "prefs.json");

        var mainVm = new MainViewModel(
            session,
            new ShapeGeneratorRegistry(),
            new JsonDocumentSerializer(),
            new FakeDisplayService(),
            new FakeFileDialogService(),
            new FileCustomStampRepository(stampsDir),
            new JsonUserPreferencesService(prefsPath));

        return (mainVm, session);
    }

    private static async Task WaitForThumbnailsAsync(CloudAlbumViewModel vm)
    {
        for (var i = 0; i < 100; i++)
        {
            if (vm.PageItems.Where(item => item.IsFile).All(item => !item.IsThumbnailLoading))
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("Timed out waiting for cloud album thumbnails to finish loading.");
    }

    private static async Task DrainHttpHeadersAsync(NetworkStream stream)
    {
        var buffer = new byte[1024];
        var builder = new StringBuilder();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        while (!builder.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer, cts.Token);
            if (read <= 0)
            {
                break;
            }

            builder.Append(Encoding.ASCII.GetString(buffer, 0, read));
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
        public string? FolderToReturn { get; set; }

        public string? ShowSaveDocumentDialog(string defaultFileName) => null;
        public string? ShowOpenDocumentDialog() => null;
        public string? ShowExportPngDialog(string defaultFileName) => null;
        public string? ShowSelectFolderDialog(string title) => FolderToReturn;
    }

    private sealed class MockConnectionStore(SeafileConnectionProfile? initialProfile = null) : IConnectionStore
    {
        private SeafileConnectionProfile? _stored = initialProfile;

        public int SaveCallCount { get; private set; }
        public int ForgetCallCount { get; private set; }

        public void Save(SeafileConnectionProfile profile)
        {
            SaveCallCount++;
            _stored = profile;
        }

        public SeafileConnectionProfile? Load() => _stored;

        public void Forget()
        {
            ForgetCallCount++;
            _stored = null;
        }
    }
}
