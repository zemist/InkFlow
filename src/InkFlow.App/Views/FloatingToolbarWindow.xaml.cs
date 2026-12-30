using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using InkFlow.App.ViewModels;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Windowing;

namespace InkFlow.App.Views;

public sealed record ToolPanelAnchorRequest(PinnedPanelKind Kind, Point AnchorCenterDip, double AnchorTopDip);

public partial class FloatingToolbarWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly IOverlayWindowService _overlayWindowService;
    private readonly AppUpdateViewModel? _updateViewModel;
    private nint _hwnd;

    public FloatingToolbarWindow(
        MainViewModel viewModel,
        IOverlayWindowService overlayWindowService,
        AppUpdateViewModel? updateViewModel = null)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _overlayWindowService = overlayWindowService ?? throw new ArgumentNullException(nameof(overlayWindowService));
        _updateViewModel = updateViewModel;

        InitializeComponent();
        DataContext = _viewModel;
        if (_updateViewModel is not null)
        {
            MoreUpdatePanel.DataContext = _updateViewModel;
            MoreUpdateVersionSummary.Text = _updateViewModel.CurrentVersionLabel;
        }

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.TargetDisplayChanged += OnTargetDisplayChanged;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        SizeChanged += OnToolbarSizeChanged;
        KeyDown += OnWindowKeyDown;
        Closed += OnWindowClosed;
    }

    public event EventHandler<ToolPanelAnchorRequest>? ToolPanelToggleRequested;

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
            or nameof(MainViewModel.IsLaserPointerTool)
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
        SetActiveTag(LaserButton, _viewModel.IsLaserPointerTool);
        SetActiveTag(ShapeButton, _viewModel.IsShapeTool);
        SetActiveTag(EraserButton, _viewModel.IsEraserTool);
        SetActiveTag(MoreButton, _viewModel.IsHighlighterTool);
        ModeToggleButton.Tag = _viewModel.IsWhiteboardMode ? "ExitBoard" : null;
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
            if (!IsLoaded || _hwnd == 0 || _viewModel.SelectedDisplay?.Info != display)
            {
                return;
            }

            double scale = display.SafeScaleFactor;
            RectPx work = (display.WorkAreaPx.Width > 0 && display.WorkAreaPx.Height > 0)
                ? display.WorkAreaPx
                : display.BoundsPx;

            double areaLeftDip = work.Left / scale;
            double areaTopDip = work.Top / scale;
            double areaWidthDip = work.Width / scale;
            double areaHeightDip = work.Height / scale;

            double widthDip = ActualWidth > 1 ? ActualWidth : 740;
            double heightDip = ActualHeight > 1 ? ActualHeight : 84;

            double desiredLeft = areaLeftDip + (areaWidthDip - widthDip) / 2.0;
            double desiredTop = areaTopDip + areaHeightDip - heightDip - 16.0;

            var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
                desiredLeft, desiredTop, widthDip, heightDip, display, marginDip: 8.0);

            _overlayWindowService.MoveFloatingWindow(_hwnd, clampedLeft, clampedTop, display);
            _overlayWindowService.SetTopMost(_hwnd, topMost: true);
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
        if (_hwnd == 0 || _viewModel.SelectedDisplay is not { } display || ActualWidth <= 1 || ActualHeight <= 1)
        {
            return;
        }

        var (clampedLeft, clampedTop) = _overlayWindowService.ClampFloatingBounds(
            Left, Top, ActualWidth, ActualHeight, display.Info, marginDip: 8.0);

        _overlayWindowService.MoveFloatingWindow(_hwnd, clampedLeft, clampedTop, display.Info);
    }

    private void RequestToolPanel(PinnedPanelKind kind, FrameworkElement anchorButton)
    {
        CloseAllPopups();
        var topLeftInWindow = anchorButton.TranslatePoint(new Point(0, 0), this);
        var centerX = Left + topLeftInWindow.X + anchorButton.ActualWidth * 0.5;
        var topY = Top + topLeftInWindow.Y;
        ToolPanelToggleRequested?.Invoke(this, new ToolPanelAnchorRequest(kind, new Point(centerX, topY), topY));
    }

    private void OnPenButtonClick(object sender, RoutedEventArgs e)
    {
        bool wasPen = _viewModel.IsPenTool;
        _viewModel.SelectPenCommand.Execute(null);
        if (wasPen) RequestToolPanel(PinnedPanelKind.Pen, PenButton);
        else CloseAllPopups();
    }

    private void OnLaserButtonClick(object sender, RoutedEventArgs e)
    {
        bool wasLaser = _viewModel.IsLaserPointerTool;
        _viewModel.SelectLaserPointerCommand.Execute(null);
        if (wasLaser) RequestToolPanel(PinnedPanelKind.Laser, LaserButton);
        else CloseAllPopups();
    }

    private void OnShapeButtonClick(object sender, RoutedEventArgs e)
    {
        RequestToolPanel(PinnedPanelKind.Shape, ShapeButton);
    }

    private void OnEraserButtonClick(object sender, RoutedEventArgs e)
    {
        bool wasEraser = _viewModel.IsEraserTool;
        _viewModel.SelectEraserCommand.Execute(null);
        if (wasEraser) RequestToolPanel(PinnedPanelKind.Eraser, EraserButton);
        else CloseAllPopups();
    }

    private void OnMoreHighlighterButtonClick(object sender, RoutedEventArgs e)
    {
        _viewModel.SelectHighlighterCommand.Execute(null);
        CloseAllPopups();
    }

    private void OnMoreHighlighterColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Core.Models.ColorRgba color })
        {
            _viewModel.PenColor = color;
            _viewModel.SelectHighlighterCommand.Execute(null);
            CloseAllPopups();
        }
    }

    private void OnBackgroundButtonClick(object sender, RoutedEventArgs e) => TogglePopup(BackgroundPopup);
    private void OnPageListButtonClick(object sender, RoutedEventArgs e) => TogglePopup(PageListPopup);

    private void OnMoreButtonClick(object sender, RoutedEventArgs e)
    {
        ShowMoreSubmenu(MoreSubmenuPage.Root);
        TogglePopup(MorePopup);
    }

    private void OnMorePopupClosed(object? sender, EventArgs e) => ShowMoreSubmenu(MoreSubmenuPage.Root);
    private void OnBackToMoreRootClick(object sender, RoutedEventArgs e) => ShowMoreSubmenu(MoreSubmenuPage.Root);
    private void OnOpenHighlighterSubmenuClick(object sender, RoutedEventArgs e) => ShowMoreSubmenu(MoreSubmenuPage.Highlighter);
    private void OnOpenGestureSubmenuClick(object sender, RoutedEventArgs e) => ShowMoreSubmenu(MoreSubmenuPage.Gesture);
    private void OnOpenDisplaySubmenuClick(object sender, RoutedEventArgs e) => ShowMoreSubmenu(MoreSubmenuPage.Display);
    private void OnOpenFileSubmenuClick(object sender, RoutedEventArgs e) => ShowMoreSubmenu(MoreSubmenuPage.File);
    private void OnOpenUpdateSubmenuClick(object sender, RoutedEventArgs e) => ShowMoreSubmenu(MoreSubmenuPage.Update);

    private void OnPopupActionCompleted(object sender, RoutedEventArgs e) => CloseAllPopups();

    private void ShowMoreSubmenu(MoreSubmenuPage page)
    {
        MoreRootPanel.Visibility = page == MoreSubmenuPage.Root ? Visibility.Visible : Visibility.Collapsed;
        MoreHighlighterPanel.Visibility = page == MoreSubmenuPage.Highlighter ? Visibility.Visible : Visibility.Collapsed;
        MoreGesturePanel.Visibility = page == MoreSubmenuPage.Gesture ? Visibility.Visible : Visibility.Collapsed;
        MoreDisplayPanel.Visibility = page == MoreSubmenuPage.Display ? Visibility.Visible : Visibility.Collapsed;
        MoreFilePanel.Visibility = page == MoreSubmenuPage.File ? Visibility.Visible : Visibility.Collapsed;
        MoreUpdatePanel.Visibility = page == MoreSubmenuPage.Update ? Visibility.Visible : Visibility.Collapsed;
        MoreMenuScrollViewer.ScrollToTop();
    }

    private enum MoreSubmenuPage
    {
        Root,
        Highlighter,
        Gesture,
        Display,
        File,
        Update
    }

    private void TogglePopup(System.Windows.Controls.Primitives.Popup target)
    {
        bool openNext = !target.IsOpen;
        CloseAllPopups();
        target.IsOpen = openNext;
    }

    private void CloseAllPopups()
    {
        BackgroundPopup.IsOpen = false;
        PageListPopup.IsOpen = false;
        MorePopup.IsOpen = false;
        ShowMoreSubmenu(MoreSubmenuPage.Root);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.TargetDisplayChanged -= OnTargetDisplayChanged;
    }
}
