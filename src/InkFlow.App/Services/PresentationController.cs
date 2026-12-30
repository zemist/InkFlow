using System.ComponentModel;
using System.Windows.Input;
using InkFlow.App.ViewModels;
using InkFlow.App.Views;
using InkFlow.Platform.Presentations;
using InkFlow.Platform.Windowing;

namespace InkFlow.App.Services;

internal sealed class PresentationController : IDisposable
{
    private readonly WpsMonitor _monitor = new();
    private readonly MainViewModel _vm;
    private readonly CanvasOverlayWindow _canvas;
    private readonly FloatingToolbarWindow _toolbar;
    private readonly SlideNavigationWindow _navigation;
    private bool _disposed;

    public PresentationController(MainViewModel vm, CanvasOverlayWindow canvas,
        FloatingToolbarWindow toolbar, IOverlayWindowService overlay)
    {
        _vm = vm;
        _canvas = canvas;
        _toolbar = toolbar;
        _navigation = new SlideNavigationWindow(overlay) { Owner = canvas };
        _navigation.StepRequested += OnNavigation;
        _canvas.PreviewKeyDown += OnKey;
        _toolbar.PreviewKeyDown += OnKey;
        _vm.SlideStepRequested += OnStep;
        _vm.PresentationExitRequested += OnExit;
        _vm.PropertyChanged += OnPropertyChanged;
        _monitor.Changed += OnSlide;
        _monitor.CommandFailed += OnCommandFailed;
        _monitor.Start();
    }

    private void OnSlide(object? sender, WpsSlide? slide) => Dispatch(() => _vm.UpdatePresentation(slide));

    private void OnCommandFailed(object? sender, EventArgs e) =>
        Dispatch(() => _vm.StatusMessage = "WPS 暂时无法响应，请重试或切换到穿透模式");

    private void Dispatch(Action action)
    {
        if (_canvas.Dispatcher.HasShutdownStarted) return;
        _canvas.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed) action();
        });
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(MainViewModel.PresentationSlide)
            or nameof(MainViewModel.CanvasMode) or nameof(MainViewModel.SelectedDisplay))) return;

        if (_vm.IsPresentationCanvas && _vm.PresentationSlide is { } slide && _vm.SelectedDisplay is { } display)
        {
            _navigation.ShowFor(display.Info, slide.PageNumber, slide.PageCount);
        }
        else if (_navigation.IsVisible)
        {
            _navigation.Hide();
        }
    }

    private void OnNavigation(object? sender, bool forward) => _vm.RequestSlideStep(forward);

    private void OnStep(object? sender, bool forward)
    {
        if (_vm.PresentationSlide is { } slide) _monitor.Step(slide, forward);
    }

    private void OnExit(object? sender, EventArgs e)
    {
        if (_vm.PresentationSlide is { } slide) _monitor.Exit(slide);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        // Only handle keys delivered to InkFlow. WPS gets its own events normally.
        if (!_vm.IsPresentationCanvas || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key is Key.PageDown or Key.PageUp or Key.Right or Key.Left or Key.Down or Key.Up or Key.Space)
        {
            _vm.RequestSlideStep(e.Key is Key.PageDown or Key.Right or Key.Down or Key.Space);
            e.Handled = true;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _monitor.Changed -= OnSlide;
        _monitor.CommandFailed -= OnCommandFailed;
        _monitor.Dispose();
        _vm.PropertyChanged -= OnPropertyChanged;
        _vm.PresentationExitRequested -= OnExit;
        _vm.SlideStepRequested -= OnStep;
        _canvas.PreviewKeyDown -= OnKey;
        _toolbar.PreviewKeyDown -= OnKey;
        _navigation.StepRequested -= OnNavigation;
        if (_navigation.IsLoaded) _navigation.Close();
    }
}
