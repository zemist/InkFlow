using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using InkFlow.App.ViewModels;
using InkFlow.Core.Models;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Windowing;

namespace InkFlow.App.Views;

public partial class PinnedToolPanelWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly IOverlayWindowService _overlayWindowService;
    private nint _hwnd;

    public PinnedToolPanelWindow(
        PinnedPanelKind panelKind,
        MainViewModel viewModel,
        IOverlayWindowService overlayWindowService)
    {
        PanelKind = panelKind;
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _overlayWindowService = overlayWindowService ?? throw new ArgumentNullException(nameof(overlayWindowService));

        InitializeComponent();
        DataContext = _viewModel;

        ConfigureSection(panelKind);

        _viewModel.TargetDisplayChanged += OnTargetDisplayChanged;
        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => DockToEdgeOfCurrentDisplay();
        Closed += (_, _) => _viewModel.TargetDisplayChanged -= OnTargetDisplayChanged;
    }

    public PinnedPanelKind PanelKind { get; }

    private void ConfigureSection(PinnedPanelKind kind)
    {
        switch (kind)
        {
            case PinnedPanelKind.Pen:
                TitleText.Text = "固定 · 画笔";
                PenSection.Visibility = Visibility.Visible;
                break;
            case PinnedPanelKind.Highlighter:
                TitleText.Text = "固定 · 荧光笔";
                HighlighterSection.Visibility = Visibility.Visible;
                break;
            case PinnedPanelKind.Shape:
                TitleText.Text = "固定 · 图形与图案";
                ShapeSection.Visibility = Visibility.Visible;
                break;
            case PinnedPanelKind.Eraser:
                TitleText.Text = "固定 · 橡皮与清屏";
                EraserSection.Visibility = Visibility.Visible;
                break;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _overlayWindowService.HideFromAltTab(_hwnd, hide: true);
        _overlayWindowService.SetTopMost(_hwnd, topMost: true);
    }

    private void OnTargetDisplayChanged(object? sender, DisplayInfo display)
    {
        DockToEdge(display);
    }

    private void DockToEdgeOfCurrentDisplay()
    {
        if (_viewModel.SelectedDisplay is { } display)
        {
            DockToEdge(display.Info);
        }
    }

    private void DockToEdge(DisplayInfo display)
    {
        double scale = display.SafeScaleFactor;
        RectPx work = (display.WorkAreaPx.Width > 0 && display.WorkAreaPx.Height > 0)
            ? display.WorkAreaPx
            : display.BoundsPx;

        double areaLeftDip = work.Left / scale;
        double areaTopDip = work.Top / scale;
        double areaWidthDip = work.Width / scale;
        double widthDip = ActualWidth > 1 ? ActualWidth : 260;
        double heightDip = ActualHeight > 1 ? ActualHeight : 280;

        // Dock Pen/Highlighter on the left edge, Shape/Eraser on the right edge by default.
        bool dockLeft = PanelKind is PinnedPanelKind.Pen or PinnedPanelKind.Highlighter;
        double desiredLeft = dockLeft ? areaLeftDip + 16 : areaLeftDip + areaWidthDip - widthDip - 16;
        double desiredTop = areaTopDip + 80 + ((int)PanelKind % 2) * 240;

        var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
            desiredLeft, desiredTop, widthDip, heightDip, display, marginDip: 8.0);

        Left = clampedLeft;
        Top = clampedTop;

        if (_hwnd != nint.Zero)
        {
            _overlayWindowService.SetTopMost(_hwnd, topMost: true);
        }
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }

        if (_viewModel.SelectedDisplay is { } display)
        {
            var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
                Left, Top, ActualWidth, ActualHeight, display.Info, marginDip: 8.0);
            Left = clampedLeft;
            Top = clampedTop;
        }
    }

    private void OnSelectPenColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ColorRgba color })
        {
            _viewModel.PenColor = color;
            _viewModel.SelectPenCommand.Execute(null);
        }
    }

    private void OnSelectHighlighterColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ColorRgba color })
        {
            _viewModel.PenColor = color;
            _viewModel.SelectHighlighterCommand.Execute(null);
        }
    }

    private void OnSelectRangeEraserClick(object sender, RoutedEventArgs e)
    {
        _viewModel.UseStrokeEraser = false;
        _viewModel.SelectEraserCommand.Execute(null);
    }

    private void OnSelectStrokeEraserClick(object sender, RoutedEventArgs e)
    {
        _viewModel.UseStrokeEraser = true;
        _viewModel.SelectEraserCommand.Execute(null);
    }

    private void OnUnpinClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
