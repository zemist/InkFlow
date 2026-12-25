using System.Windows;
using InkFlow.App.Services;
using InkFlow.App.ViewModels;
using InkFlow.App.Views;
using InkFlow.Core.Input;
using InkFlow.Core.Preferences;
using InkFlow.Core.Services;
using InkFlow.Core.Shapes;
using InkFlow.Core.Stamps;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Touch;
using InkFlow.Platform.Windowing;
using Microsoft.Extensions.DependencyInjection;

namespace InkFlow.App;

public partial class App : Application
{
    private readonly Dictionary<PinnedPanelKind, PinnedToolPanelWindow> _pinnedPanels = [];
    private ServiceProvider? _serviceProvider;
    private CanvasOverlayWindow? _canvasWindow;
    private FloatingToolbarWindow? _toolbarWindow;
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

        var viewModel = _serviceProvider.GetRequiredService<MainViewModel>();
        viewModel.ExitRequested += (_, _) => RequestShutdown();
        viewModel.TogglePinPanelRequested += OnTogglePinPanelRequested;

        _canvasWindow = _serviceProvider.GetRequiredService<CanvasOverlayWindow>();
        _toolbarWindow = _serviceProvider.GetRequiredService<FloatingToolbarWindow>();

        _canvasWindow.Closed += (_, _) => RequestShutdown();
        _toolbarWindow.Closed += (_, _) => RequestShutdown();

        _canvasWindow.Show();

        // Owner guarantees Windows always keeps the floating toolbar strictly above the canvas.
        _toolbarWindow.Owner = _canvasWindow;
        _toolbarWindow.Show();
        _toolbarWindow.Activate();
    }

    private void OnTogglePinPanelRequested(object? sender, PinnedPanelKind kind)
    {
        if (_serviceProvider is null || _canvasWindow is null)
        {
            return;
        }

        if (_pinnedPanels.TryGetValue(kind, out var existing))
        {
            existing.Close();
            _pinnedPanels.Remove(kind);
            return;
        }

        var panel = new PinnedToolPanelWindow(
            kind,
            _serviceProvider.GetRequiredService<MainViewModel>(),
            _serviceProvider.GetRequiredService<IOverlayWindowService>())
        {
            Owner = _canvasWindow
        };

        panel.Closed += (_, _) => _pinnedPanels.Remove(kind);
        _pinnedPanels[kind] = panel;
        panel.Show();
    }

    private void RequestShutdown()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        foreach (var panel in _pinnedPanels.Values.ToList())
        {
            if (panel.IsLoaded)
            {
                panel.Close();
            }
        }

        _pinnedPanels.Clear();

        if (_toolbarWindow is { IsLoaded: true })
        {
            _toolbarWindow.Close();
        }

        if (_canvasWindow is { IsLoaded: true })
        {
            _canvasWindow.Close();
        }

        _serviceProvider?.Dispose();
        base.OnExit(e);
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

        // Platform services (Win32 displays, overlay windowing, classroom infrared touch)
        services.AddSingleton<IDisplayService, Win32DisplayService>();
        services.AddSingleton<IOverlayWindowService, Win32OverlayWindowService>();
        services.AddSingleton<ITouchContactClassifier, TouchContactClassifier>();

        // App services & MVVM
        services.AddSingleton<IFileDialogService, WpfFileDialogService>();
        services.AddSingleton<IPngExportService, WpfPngExportService>();
        services.AddSingleton<MainViewModel>();

        // Views
        services.AddSingleton<CanvasOverlayWindow>();
        services.AddSingleton<FloatingToolbarWindow>();
    }
}
