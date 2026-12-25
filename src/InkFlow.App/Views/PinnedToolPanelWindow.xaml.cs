using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using InkFlow.App.ViewModels;
using InkFlow.Core.Models;
using InkFlow.Core.Stamps;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Windowing;

namespace InkFlow.App.Views;

/// <summary>
/// Unified floating tool panel window for Pen, Highlighter, Shapes/Stamps, and Eraser.
/// Toggling Pin ON/OFF NEVER moves the window — it simply changes whether the panel stays open
/// like an independent draggable window or auto-hides after picking / losing focus.
/// </summary>
public partial class PinnedToolPanelWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly IOverlayWindowService _overlayWindowService;
    private nint _hwnd;
    private bool _isPinned;
    private bool _hasBeenManuallyPositioned;
    private DateTime _lastAutoHideUtc = DateTime.MinValue;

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
        UpdatePinVisual();

        _viewModel.TargetDisplayChanged += OnTargetDisplayChanged;
        SourceInitialized += OnSourceInitialized;
        Deactivated += OnWindowDeactivated;
        Closed += (_, _) => _viewModel.TargetDisplayChanged -= OnTargetDisplayChanged;
    }

    public PinnedPanelKind PanelKind { get; }
    public bool IsPinned => _isPinned;

    public void ShowAnchoredAbove(Point anchorCenterDip, double anchorTopDip)
    {
        if (!_isPinned && !IsVisible && (DateTime.UtcNow - _lastAutoHideUtc).TotalMilliseconds < 220)
        {
            return;
        }

        bool shouldPosition = !_hasBeenManuallyPositioned && !_isPinned;
        bool wasVisible = IsVisible;

        if (shouldPosition)
        {
            // Pre-measure before Show() so the native HWND is created directly at the target position
            // instead of flashing at Windows' default top-left cascade position on first open.
            Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double estW = ActualWidth > 1 ? ActualWidth : (DesiredSize.Width > 1 ? DesiredSize.Width : 280);
            double estH = ActualHeight > 1 ? ActualHeight : (DesiredSize.Height > 1 ? DesiredSize.Height : 220);
            ApplyAnchoredPosition(anchorCenterDip, anchorTopDip, estW, estH);
        }

        if (!wasVisible)
        {
            bool firstShow = !IsLoaded;
            if (firstShow)
            {
                Opacity = 0;
            }

            Show();

            if (shouldPosition)
            {
                UpdateLayout();
                double realW = ActualWidth > 1 ? ActualWidth : DesiredSize.Width;
                double realH = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;
                ApplyAnchoredPosition(anchorCenterDip, anchorTopDip, realW, realH);
            }

            if (firstShow)
            {
                Opacity = 1;
            }
        }
        else if (shouldPosition)
        {
            UpdateLayout();
            double realW = ActualWidth > 1 ? ActualWidth : DesiredSize.Width;
            double realH = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;
            ApplyAnchoredPosition(anchorCenterDip, anchorTopDip, realW, realH);
        }

        Activate();
        if (_hwnd != nint.Zero)
        {
            _overlayWindowService.SetTopMost(_hwnd, topMost: true);
        }
    }

    private void ApplyAnchoredPosition(Point anchorCenterDip, double anchorTopDip, double width, double height)
    {
        double w = width > 1 ? width : 280;
        double h = height > 1 ? height : 220;
        double desiredLeft = anchorCenterDip.X - w * 0.5;
        double desiredTop = anchorTopDip - h - 6.0;

        if (_viewModel.SelectedDisplay is { } display)
        {
            var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
                desiredLeft, desiredTop, w, h, display.Info, marginDip: 8.0);
            Left = clampedLeft;
            Top = clampedTop;
        }
        else
        {
            Left = desiredLeft;
            Top = desiredTop;
        }
    }

    public void HideIfNotPinned()
    {
        if (!_isPinned && IsVisible)
        {
            Hide();
        }
    }

    private void ConfigureSection(PinnedPanelKind kind)
    {
        switch (kind)
        {
            case PinnedPanelKind.Pen:
                TitleText.Text = "画笔";
                PenSection.Visibility = Visibility.Visible;
                break;
            case PinnedPanelKind.Highlighter:
                TitleText.Text = "荧光笔";
                HighlighterSection.Visibility = Visibility.Visible;
                break;
            case PinnedPanelKind.Laser:
                TitleText.Text = "激光笔";
                LaserSection.Visibility = Visibility.Visible;
                break;
            case PinnedPanelKind.Shape:
                TitleText.Text = "图形与图案";
                ShapeSection.Visibility = Visibility.Visible;
                break;
            case PinnedPanelKind.Eraser:
                TitleText.Text = "橡皮";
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

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (!_isPinned && IsVisible)
        {
            _lastAutoHideUtc = DateTime.UtcNow;
            Hide();
        }
    }

    private void OnTargetDisplayChanged(object? sender, DisplayInfo display)
    {
        _hasBeenManuallyPositioned = false;
        if (IsVisible)
        {
            var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
                Left, Top, ActualWidth > 1 ? ActualWidth : 280, ActualHeight > 1 ? ActualHeight : 220, display, marginDip: 8.0);
            Left = clampedLeft;
            Top = clampedTop;
            if (_hwnd != nint.Zero)
            {
                _overlayWindowService.SetTopMost(_hwnd, topMost: true);
            }
        }
    }

    private void OnTogglePinClick(object sender, RoutedEventArgs e)
    {
        // Never changes window Left/Top — strictly toggles pinned behavior in-place.
        _isPinned = !_isPinned;
        UpdatePinVisual();
    }

    private void UpdatePinVisual()
    {
        PinToggleButton.Tag = _isPinned ? "Pinned" : null;
        PinIconPath.Fill = _isPinned ? Brushes.White : new SolidColorBrush(Color.FromRgb(148, 163, 184));
        PinIconPath.RenderTransformOrigin = new Point(0.5, 0.5);
        PinIconPath.RenderTransform = _isPinned ? Transform.Identity : new RotateTransform(35);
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
            _hasBeenManuallyPositioned = true;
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
            HideIfNotPinned();
        }
    }

    private void OnSelectHighlighterColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ColorRgba color })
        {
            _viewModel.PenColor = color;
            _viewModel.SelectHighlighterCommand.Execute(null);
            HideIfNotPinned();
        }
    }

    private void OnSelectLaserColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ColorRgba color })
        {
            _viewModel.LaserColor = color;
            _viewModel.SelectLaserPointerCommand.Execute(null);
            HideIfNotPinned();
        }
    }

    private void OnSelectShapeTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ShapeKind kind })
        {
            _viewModel.SelectShapeCommand.Execute(kind);
            HideIfNotPinned();
        }
    }

    private void OnPlaceStampTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CustomStamp stamp })
        {
            _viewModel.PlaceStampCommand.Execute(stamp);
            HideIfNotPinned();
        }
    }

    private void OnSelectRangeEraserClick(object sender, RoutedEventArgs e)
    {
        _viewModel.UseStrokeEraser = false;
        _viewModel.SelectEraserCommand.Execute(null);
        HideIfNotPinned();
    }

    private void OnSelectStrokeEraserClick(object sender, RoutedEventArgs e)
    {
        _viewModel.UseStrokeEraser = true;
        _viewModel.SelectEraserCommand.Execute(null);
        HideIfNotPinned();
    }

    private void OnCloseButtonClick(object sender, RoutedEventArgs e)
    {
        _isPinned = false;
        _hasBeenManuallyPositioned = false;
        UpdatePinVisual();
        Hide();
    }
}
