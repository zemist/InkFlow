using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InkFlow.App.Services;
using InkFlow.App.ViewModels;
using InkFlow.App.Views;
using InkFlow.Core.Input;
using InkFlow.Core.Preferences;
using InkFlow.Core.Services;
using InkFlow.Core.Shapes;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Security;
using InkFlow.Platform.Sync;
using InkFlow.Platform.Touch;
using InkFlow.Platform.Updates;
using InkFlow.Platform.Windowing;
using Microsoft.Extensions.DependencyInjection;

namespace InkFlow.App;

public partial class App : Application
{
    private readonly Dictionary<PinnedPanelKind, PinnedToolPanelWindow> _toolPanels = [];
    private ServiceProvider? _serviceProvider;
    private MainViewModel? _mainViewModel;
    private AppUpdateViewModel? _updateViewModel;
    private ISeafileSessionService? _sessionService;
    private CanvasOverlayWindow? _canvasWindow;
    private FloatingToolbarWindow? _toolbarWindow;
    private CloudAlbumWindow? _cloudAlbumWindow;
    private PresentationController? _presentation;
    private ImageSource? _appIcon;
    private bool _isShuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                $"InkFlow 遇到未预期的异常：{args.Exception.Message}",
                "InkFlow 提示",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            args.Handled = true;
        };

        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();

        _mainViewModel = _serviceProvider.GetRequiredService<MainViewModel>();
        _mainViewModel.ExitRequested += (_, _) => RequestShutdown();
        _mainViewModel.CloudAlbumOpenRequested += OnCloudAlbumOpenRequested;

        _updateViewModel = _serviceProvider.GetRequiredService<AppUpdateViewModel>();
        _updateViewModel.RestartForUpdateRequested += OnRestartForUpdateRequested;

        _sessionService = _serviceProvider.GetRequiredService<ISeafileSessionService>();
        _sessionService.SessionChanged += OnSeafileSessionChanged;

        // Instantiate gallery sync service & ViewModel at startup so session changes propagate immediately.
        _ = _serviceProvider.GetRequiredService<StampGalleryViewModel>();

        _appIcon = TryLoadAppIcon();

        _canvasWindow = _serviceProvider.GetRequiredService<CanvasOverlayWindow>();
        _toolbarWindow = _serviceProvider.GetRequiredService<FloatingToolbarWindow>();
        ApplyAppIcon(_canvasWindow);
        ApplyAppIcon(_toolbarWindow);
        _toolbarWindow.ToolPanelToggleRequested += OnToolPanelToggleRequested;

        _canvasWindow.Closed += (_, _) => RequestShutdown();
        _toolbarWindow.Closed += (_, _) => RequestShutdown();

        _canvasWindow.Show();

        // Owner guarantees Windows always keeps the floating toolbar strictly above the canvas.
        _toolbarWindow.Owner = _canvasWindow;
        _toolbarWindow.Show();
        _toolbarWindow.Activate();
        _presentation = new PresentationController(_mainViewModel, _canvasWindow, _toolbarWindow,
            _serviceProvider.GetRequiredService<IOverlayWindowService>());
    }

    private void OnToolPanelToggleRequested(object? sender, ToolPanelAnchorRequest request)
    {
        if (_serviceProvider is null || _canvasWindow is null)
        {
            return;
        }

        // Hide other unpinned panels so only one transient panel is open at a time.
        foreach (var (otherKind, otherPanel) in _toolPanels)
        {
            if (otherKind != request.Kind)
            {
                otherPanel.HideIfNotPinned();
            }
        }

        if (!_toolPanels.TryGetValue(request.Kind, out var panel))
        {
            panel = new PinnedToolPanelWindow(
                request.Kind,
                _serviceProvider.GetRequiredService<MainViewModel>(),
                _serviceProvider.GetRequiredService<IOverlayWindowService>(),
                _serviceProvider.GetRequiredService<StampGalleryViewModel>())
            {
                Owner = _canvasWindow
            };
            ApplyAppIcon(panel);
            _toolPanels[request.Kind] = panel;
        }

        if (panel.IsVisible && !panel.IsPinned)
        {
            panel.Hide();
            return;
        }

        panel.ShowAnchoredAbove(request.AnchorCenterDip, request.AnchorTopDip);
    }

    private void OnCloudAlbumOpenRequested(object? sender, bool openSettings)
    {
        if (_serviceProvider is null || _canvasWindow is null)
        {
            return;
        }

        foreach (var otherPanel in _toolPanels.Values)
        {
            otherPanel.HideIfNotPinned();
        }

        if (_cloudAlbumWindow is null)
        {
            _cloudAlbumWindow = _serviceProvider.GetRequiredService<CloudAlbumWindow>();
            _cloudAlbumWindow.Owner = _canvasWindow;
            ApplyAppIcon(_cloudAlbumWindow);
        }

        _cloudAlbumWindow.ShowOrToggleAlbum(openSettings);
    }

    private void ApplyAppIcon(Window window)
    {
        if (_appIcon is not null)
        {
            window.Icon = _appIcon;
        }
    }

    private static ImageSource? TryLoadAppIcon()
    {
        try
        {
            var icon = BitmapFrame.Create(
                new Uri("pack://application:,,,/InkFlow;component/Assets/InkFlow.ico", UriKind.Absolute),
                BitmapCreateOptions.None,
                BitmapCacheOption.OnLoad);
            icon.Freeze();
            return icon;
        }
        catch
        {
            return null;
        }
    }

    private void RequestShutdown()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        _presentation?.Dispose();
        _presentation = null;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _presentation?.Dispose();
        foreach (var panel in _toolPanels.Values.ToList())
        {
            if (panel.IsLoaded)
            {
                panel.Close();
            }
        }

        _toolPanels.Clear();

        if (_cloudAlbumWindow is { IsLoaded: true })
        {
            _cloudAlbumWindow.Close();
        }

        _cloudAlbumWindow = null;

        if (_toolbarWindow is { IsLoaded: true })
        {
            _toolbarWindow.Close();
        }

        if (_canvasWindow is { IsLoaded: true })
        {
            _canvasWindow.Close();
        }

        if (_sessionService is not null)
        {
            _sessionService.SessionChanged -= OnSeafileSessionChanged;
            _sessionService = null;
        }

        if (_updateViewModel is not null)
        {
            _updateViewModel.RestartForUpdateRequested -= OnRestartForUpdateRequested;
            _updateViewModel = null;
        }

        _mainViewModel = null;
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }

    private void OnRestartForUpdateRequested(object? sender, EventArgs e)
    {
        RequestShutdown();
    }

    private static Version ResolveCurrentAppVersion()
    {
        try
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath) &&
                processPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(System.IO.Path.GetFileName(processPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                var info = FileVersionInfo.GetVersionInfo(processPath);
                if (info.FileMajorPart > 0 || info.FileMinorPart > 0 || info.FileBuildPart > 0)
                {
                    return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, Math.Max(0, info.FilePrivatePart));
                }
            }
        }
        catch
        {
            // Fall back to compile-time version below.
        }

        return new Version(1, 2, 1, 0);
    }

    private void OnSeafileSessionChanged(object? sender, SeafileSessionChangedEventArgs e)
    {
        var mainViewModel = _mainViewModel;
        if (mainViewModel is null)
        {
            return;
        }

        var nextStatus = e.ChangeKind == SeafileSessionChangeKind.Disconnected
            ? "未连接"
            : "Seafile 已连接";

        if (Dispatcher.CheckAccess())
        {
            mainViewModel.CloudConnectionStatus = nextStatus;
        }
        else if (!Dispatcher.HasShutdownStarted)
        {
            Dispatcher.BeginInvoke(() => mainViewModel.CloudConnectionStatus = nextStatus);
        }
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Core services (zero WPF/Windows dependency)
        services.AddSingleton<IWidthPolicy, UniformWidthPolicy>();
        services.AddSingleton<IShapeGeneratorRegistry>(_ => new ShapeGeneratorRegistry());
        services.AddSingleton<IDocumentSerializer, JsonDocumentSerializer>();
        services.AddSingleton<IBoardSessionService>(_ => new BoardSessionService());
        services.AddSingleton<ICustomStampRepository>(_ => new FileCustomStampRepository());
        services.AddSingleton<IUserPreferencesService>(_ => new JsonUserPreferencesService());

        // Platform services (Win32 displays, overlay windowing, classroom infrared touch, DPAPI store, Seafile sync)
        services.AddSingleton<IDisplayService, Win32DisplayService>();
        services.AddSingleton<IOverlayWindowService, Win32OverlayWindowService>();
        services.AddSingleton<IGlobalHotkeyService, Win32GlobalHotkeyService>();
        services.AddSingleton<ITouchContactClassifier, TouchContactClassifier>();
        services.AddSingleton<IConnectionStore>(_ => new DpapiConnectionStore());
        services.AddSingleton<ISeafileSessionService>(sp =>
            new SeafileSessionService(sp.GetRequiredService<IConnectionStore>()));
        services.AddSingleton<IGallerySyncService>(sp =>
            new SeafileGallerySyncService(
                sp.GetRequiredService<ISeafileSessionService>(),
                sp.GetRequiredService<ICustomStampRepository>()));
        services.AddSingleton<IAppUpdater>(_ => new PortableAppUpdater(ResolveCurrentAppVersion()));

        // App services & MVVM
        services.AddSingleton<IFileDialogService, WpfFileDialogService>();
        services.AddSingleton<IPngExportService, WpfPngExportService>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<AppUpdateViewModel>();
        services.AddSingleton<CloudAlbumViewModel>();
        services.AddSingleton<StampGalleryViewModel>();

        // Views
        services.AddSingleton<CanvasOverlayWindow>();
        services.AddSingleton<FloatingToolbarWindow>();
        services.AddSingleton<CloudAlbumWindow>();
    }
}
