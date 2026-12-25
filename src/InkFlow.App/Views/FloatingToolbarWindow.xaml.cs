using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using InkFlow.App.ViewModels;
using InkFlow.Core.Models;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Windowing;

namespace InkFlow.App.Views;

public partial class FloatingToolbarWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly IOverlayWindowService _overlayWindowService;
    private nint _hwnd;

    public FloatingToolbarWindow(
        MainViewModel viewModel,
        IOverlayWindowService overlayWindowService)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _overlayWindowService = overlayWindowService ?? throw new ArgumentNullException(nameof(overlayWindowService));

        InitializeComponent();
        DataContext = _viewModel;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.TargetDisplayChanged += OnTargetDisplayChanged;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        SizeChanged += OnToolbarSizeChanged;
        KeyDown += OnWindowKeyDown;
        Closed += OnWindowClosed;
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _viewModel.SelectPointerCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (_viewModel.UndoCommand.CanExecute(null)) _viewModel.UndoCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Y && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (_viewModel.RedoCommand.CanExecute(null)) _viewModel.RedoCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _overlayWindowService.SetTopMost(_hwnd, topMost: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateActiveToolHighlights();
        if (_viewModel.SelectedDisplay is { } display)
        {
            PositionBottomCenterOnDisplay(display.Info);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.ActiveTool)
            or nameof(MainViewModel.CanvasMode)
            or nameof(MainViewModel.IsPointerTool)
            or nameof(MainViewModel.IsSelectTool)
            or nameof(MainViewModel.IsPenTool)
            or nameof(MainViewModel.IsHighlighterTool)
            or nameof(MainViewModel.IsEraserTool)
            or nameof(MainViewModel.IsShapeTool)
            or nameof(MainViewModel.IsPanTool))
        {
            UpdateActiveToolHighlights();
        }
    }

    private void UpdateActiveToolHighlights()
    {
        SetActiveTag(PointerButton, _viewModel.IsPointerTool);
        SetActiveTag(SelectButton, _viewModel.IsSelectTool);
        SetActiveTag(PenButton, _viewModel.IsPenTool);
        SetActiveTag(HighlighterButton, _viewModel.IsHighlighterTool);
        SetActiveTag(ShapeButton, _viewModel.IsShapeTool);
        SetActiveTag(EraserButton, _viewModel.IsEraserTool);
        SetActiveTag(ModeToggleButton, _viewModel.IsWhiteboardMode);
        SetActiveTag(PanButton, _viewModel.IsPanTool);
    }

    private static void SetActiveTag(Button button, bool isActive) => button.Tag = isActive ? "Active" : null;

    private void OnTargetDisplayChanged(object? sender, DisplayInfo display)
    {
        PositionBottomCenterOnDisplay(display);
    }

    private void PositionBottomCenterOnDisplay(DisplayInfo display)
    {
        void Place()
        {
            double scale = display.SafeScaleFactor;
            RectPx work = (display.WorkAreaPx.Width > 0 && display.WorkAreaPx.Height > 0)
                ? display.WorkAreaPx
                : display.BoundsPx;

            double areaLeftDip = work.Left / scale;
            double areaTopDip = work.Top / scale;
            double areaWidthDip = work.Width / scale;
            double areaHeightDip = work.Height / scale;

            double widthDip = ActualWidth > 1 ? ActualWidth : 740;
            double heightDip = ActualHeight > 1 ? ActualHeight : 88;

            double desiredLeft = areaLeftDip + (areaWidthDip - widthDip) / 2.0;
            double desiredTop = areaTopDip + areaHeightDip - heightDip - 18.0;

            var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
                desiredLeft, desiredTop, widthDip, heightDip, display, marginDip: 8.0);

            Left = clampedLeft;
            Top = clampedTop;

            if (_hwnd != nint.Zero)
            {
                _overlayWindowService.SetTopMost(_hwnd, topMost: true);
            }
        }

        Place();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
    }

    private void OnToolbarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ClampToCurrentDisplay();
    }

    private void OnDragHandleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        CloseAllPopups();
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }

        ClampToCurrentDisplay();
    }

    private void ClampToCurrentDisplay()
    {
        if (_viewModel.SelectedDisplay is not { } display || ActualWidth <= 1 || ActualHeight <= 1)
        {
            return;
        }

        var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
            Left, Top, ActualWidth, ActualHeight, display.Info, marginDip: 8.0);

        Left = clampedLeft;
        Top = clampedTop;
    }

    private void OnPenButtonClick(object sender, RoutedEventArgs e)
    {
        bool wasPen = _viewModel.IsPenTool;
        _viewModel.SelectPenCommand.Execute(null);
        if (wasPen) TogglePopup(PenPopup);
        else CloseAllPopups();
    }

    private void OnHighlighterButtonClick(object sender, RoutedEventArgs e)
    {
        bool wasHi = _viewModel.IsHighlighterTool;
        _viewModel.SelectHighlighterCommand.Execute(null);
        if (wasHi) TogglePopup(HighlighterPopup);
        else CloseAllPopups();
    }

    private void OnSelectHighlighterColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ColorRgba color })
        {
            _viewModel.PenColor = color;
            _viewModel.SelectHighlighterCommand.Execute(null);
        }

        CloseAllPopups();
    }

    private void OnShapeButtonClick(object sender, RoutedEventArgs e) => TogglePopup(ShapePopup);

    private void OnEraserButtonClick(object sender, RoutedEventArgs e)
    {
        bool wasEraser = _viewModel.IsEraserTool;
        _viewModel.SelectEraserCommand.Execute(null);
        if (wasEraser) TogglePopup(EraserPopup);
        else CloseAllPopups();
    }

    private void OnSelectPointEraserClick(object sender, RoutedEventArgs e)
    {
        _viewModel.UseStrokeEraser = false;
        _viewModel.SelectEraserCommand.Execute(null);
        CloseAllPopups();
    }

    private void OnSelectStrokeEraserClick(object sender, RoutedEventArgs e)
    {
        _viewModel.UseStrokeEraser = true;
        _viewModel.SelectEraserCommand.Execute(null);
        CloseAllPopups();
    }

    private void OnBackgroundButtonClick(object sender, RoutedEventArgs e) => TogglePopup(BackgroundPopup);
    private void OnPageListButtonClick(object sender, RoutedEventArgs e) => TogglePopup(PageListPopup);
    private void OnDisplayButtonClick(object sender, RoutedEventArgs e) => TogglePopup(DisplayPopup);
    private void OnMoreButtonClick(object sender, RoutedEventArgs e) => TogglePopup(MorePopup);
    private void OnPopupActionCompleted(object sender, RoutedEventArgs e) => CloseAllPopups();

    private void TogglePopup(System.Windows.Controls.Primitives.Popup target)
    {
        bool openNext = !target.IsOpen;
        CloseAllPopups();
        target.IsOpen = openNext;
    }

    private void CloseAllPopups()
    {
        PenPopup.IsOpen = false;
        HighlighterPopup.IsOpen = false;
        ShapePopup.IsOpen = false;
        EraserPopup.IsOpen = false;
        BackgroundPopup.IsOpen = false;
        PageListPopup.IsOpen = false;
        DisplayPopup.IsOpen = false;
        MorePopup.IsOpen = false;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.TargetDisplayChanged -= OnTargetDisplayChanged;
    }
}
