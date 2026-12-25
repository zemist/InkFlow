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
        viewModel.ExitRequested += (_, _) => Shutdown();

        _canvasWindow = _serviceProvider.GetRequiredService<CanvasOverlayWindow>();
        _toolbarWindow = _serviceProvider.GetRequiredService<FloatingToolbarWindow>();

        _toolbarWindow.Closed += (_, _) => Shutdown();

        _canvasWindow.Show();
        _toolbarWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _canvasWindow?.Close();
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Core services (zero WPF/Windows dependency)
        services.AddSingleton<IWidthPolicy, UniformWidthPolicy>();
        services.AddSingleton<IShapeGeneratorRegistry, ShapeGeneratorRegistry>();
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
