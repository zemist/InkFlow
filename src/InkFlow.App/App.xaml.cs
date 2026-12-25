using System.Windows;
using InkFlow.App.Services;
using InkFlow.App.ViewModels;
using InkFlow.App.Views;
using InkFlow.Core.Input;
using InkFlow.Core.Services;
using InkFlow.Core.Shapes;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Touch;
using InkFlow.Platform.Windowing;
using Microsoft.Extensions.DependencyInjection;

namespace InkFlow.App;

public partial class App : Application
{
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

        _canvasWindow = _serviceProvider.GetRequiredService<CanvasOverlayWindow>();
        _toolbarWindow = _serviceProvider.GetRequiredService<FloatingToolbarWindow>();

        _canvasWindow.Closed += (_, _) => RequestShutdown();
        _toolbarWindow.Closed += (_, _) => RequestShutdown();

        _canvasWindow.Show();

        // Owner guarantees Windows always keeps the floating toolbar strictly above the canvas,
        // even after clicking/drawing on the canvas window.
        _toolbarWindow.Owner = _canvasWindow;
        _toolbarWindow.Show();
        _toolbarWindow.Activate();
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
