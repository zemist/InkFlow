using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using InkFlow.App.Adapters;
using InkFlow.App.Services;
using InkFlow.App.ViewModels;
using InkFlow.Core.Models;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Touch;
using InkFlow.Platform.Windowing;
using PlatformTouchAction = InkFlow.Platform.Touch.TouchAction;

namespace InkFlow.App.Views;

public partial class CanvasOverlayWindow : Window
{
    private static readonly Brush HitCatchTransparentBrush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    private static readonly Brush WhiteBoardBrush = new SolidColorBrush(Color.FromRgb(248, 250, 252));
    private static readonly Brush BlackboardBrush = new SolidColorBrush(Color.FromRgb(24, 28, 32));
    private static readonly Brush ChalkGreenBrush = new SolidColorBrush(Color.FromRgb(27, 67, 50));

    private readonly MainViewModel _viewModel;
    private readonly IDisplayService _displayService;
    private readonly IOverlayWindowService _overlayWindowService;
    private readonly ITouchContactClassifier _touchClassifier;
    private readonly IPngExportService _pngExportService;

    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _isSyncingFromSession;
    private bool _pendingEraserCommit;
    private bool _isPalmEraseOverride;
    private int? _activePalmTouchId;

    private bool _isDrawingShape;
    private Point _shapeStartPoint;
    private IReadOnlyList<StrokeData>? _latestPreviewStrokes;

    static CanvasOverlayWindow()
    {
        HitCatchTransparentBrush.Freeze();
        WhiteBoardBrush.Freeze();
        BlackboardBrush.Freeze();
        ChalkGreenBrush.Freeze();
    }

    public CanvasOverlayWindow(
        MainViewModel viewModel,
        IDisplayService displayService,
        IOverlayWindowService overlayWindowService,
        ITouchContactClassifier touchClassifier,
        IPngExportService pngExportService)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _displayService = displayService ?? throw new ArgumentNullException(nameof(displayService));
        _overlayWindowService = overlayWindowService ?? throw new ArgumentNullException(nameof(overlayWindowService));
        _touchClassifier = touchClassifier ?? throw new ArgumentNullException(nameof(touchClassifier));
        _pngExportService = pngExportService ?? throw new ArgumentNullException(nameof(pngExportService));

        InitializeComponent();
        DataContext = _viewModel;

        _viewModel.ActiveCanvasRefreshRequested += OnActiveCanvasRefreshRequested;
        _viewModel.TargetDisplayChanged += OnTargetDisplayChanged;
        _viewModel.ExportPngRequested += OnExportPngRequested;

        SourceInitialized += OnSourceInitialized;
        KeyDown += OnWindowKeyDown;
        Closed += OnWindowClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        _overlayWindowService.HideFromAltTab(_hwnd, hide: true);
        _overlayWindowService.SetTopMost(_hwnd, topMost: true);

        if (_viewModel.SelectedDisplay is { } display)
        {
            AttachToDisplay(display.Info);
        }

        ApplyViewModelState();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_displayService is Win32DisplayService win32Display && win32Display.HandleWindowMessage(msg))
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_viewModel.SelectedDisplay is { } current)
                {
                    AttachToDisplay(current.Info);
                }
            });
        }

        return nint.Zero;
    }

    private void OnTargetDisplayChanged(object? sender, DisplayInfo display)
    {
        if (_hwnd != nint.Zero)
        {
            AttachToDisplay(display);
        }
    }

    private void AttachToDisplay(DisplayInfo display)
    {
        _overlayWindowService.AttachWindowToDisplay(_hwnd, display);
        _overlayWindowService.SetTopMost(_hwnd, topMost: true);
    }

    private void OnActiveCanvasRefreshRequested(object? sender, EventArgs e)
    {
        ApplyViewModelState();
    }

    private void ApplyViewModelState()
    {
        SyncStrokesFromSession();
        ApplyBackgroundAndClickThrough();
        ApplyEditingModeAndStyle();
    }

    private void SyncStrokesFromSession()
    {
        _isSyncingFromSession = true;
        try
        {
            var strokes = _viewModel.ActiveSession.CurrentPage.Strokes;
            MainInkCanvas.Strokes = WpfStrokeMapper.ToStrokeCollection(strokes);
        }
        finally
        {
            _isSyncingFromSession = false;
        }
    }

    private void ApplyBackgroundAndClickThrough()
    {
        bool clickThrough = _viewModel.IsClickThroughActive;

        if (_viewModel.CanvasMode == CanvasMode.DesktopAnnotation)
        {
            BoardBackgroundLayer.Background = Brushes.Transparent;
            MainInkCanvas.Background = clickThrough ? Brushes.Transparent : HitCatchTransparentBrush;
        }
        else
        {
            BoardBackgroundLayer.Background = _viewModel.ActiveBackground switch
            {
                BoardBackground.Blackboard => BlackboardBrush,
                BoardBackground.ChalkGreen => ChalkGreenBrush,
                _ => WhiteBoardBrush
            };
            MainInkCanvas.Background = HitCatchTransparentBrush;
        }

        if (_hwnd != nint.Zero)
        {
            _overlayWindowService.SetClickThrough(_hwnd, clickThrough);
        }
    }

    private void ApplyEditingModeAndStyle()
    {
        if (_isPalmEraseOverride)
        {
            return;
        }

        var style = _viewModel.GetCurrentDrawingStyle();
        MainInkCanvas.DefaultDrawingAttributes = WpfStrokeMapper.ToDrawingAttributes(style);

        MainInkCanvas.EditingMode = _viewModel.ActiveTool switch
        {
            ToolKind.Pointer => InkCanvasEditingMode.None,
            ToolKind.Pen => InkCanvasEditingMode.Ink,
            ToolKind.Highlighter => InkCanvasEditingMode.Ink,
            ToolKind.PointEraser => InkCanvasEditingMode.EraseByPoint,
            ToolKind.StrokeEraser => InkCanvasEditingMode.EraseByStroke,
            ToolKind.Shape => InkCanvasEditingMode.None,
            _ => InkCanvasEditingMode.Ink
        };

        if (_viewModel.ActiveTool == ToolKind.PointEraser)
        {
            MainInkCanvas.EraserShape = new EllipseStylusShape(28, 28);
        }
    }

    private void OnMainInkCanvasStrokeCollected(object sender, InkCanvasStrokeCollectedEventArgs e)
    {
        if (_isSyncingFromSession)
        {
            return;
        }

        var strokeData = WpfStrokeMapper.FromWpfStroke(e.Stroke);
        _viewModel.ActiveSession.AddStroke(strokeData);
    }

    private void OnMainInkCanvasStrokeErased(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFromSession)
        {
            return;
        }

        _pendingEraserCommit = true;
    }

    private void FlushPendingEraserCommit()
    {
        if (!_pendingEraserCommit || _isSyncingFromSession)
        {
            return;
        }

        _pendingEraserCommit = false;
        var updated = WpfStrokeMapper.FromStrokeCollection(MainInkCanvas.Strokes);
        _viewModel.ActiveSession.ReplaceCurrentPageStrokes(updated, "擦除笔迹");
    }

    private void OnCanvasPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.ActiveTool != ToolKind.Shape || _isPalmEraseOverride)
        {
            return;
        }

        _isDrawingShape = true;
        _shapeStartPoint = e.GetPosition(MainInkCanvas);
        _latestPreviewStrokes = null;
        ShapePreviewInkCanvas.Strokes.Clear();
        MainInkCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void OnCanvasPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDrawingShape)
        {
            return;
        }

        var rawEnd = e.GetPosition(MainInkCanvas);
        var adjustedEnd = ApplyShiftConstraint(_shapeStartPoint, rawEnd, _viewModel.ActiveShapeKind);

        var generator = _viewModel.ShapeRegistry.Get(_viewModel.ActiveShapeKind);
        var style = _viewModel.GetCurrentDrawingStyle();
        var generated = generator.Generate(
            new StrokePoint(_shapeStartPoint.X, _shapeStartPoint.Y),
            new StrokePoint(adjustedEnd.X, adjustedEnd.Y),
            style);

        _latestPreviewStrokes = generated;
        ShapePreviewInkCanvas.Strokes = WpfStrokeMapper.ToStrokeCollection(generated);
        e.Handled = true;
    }

    private void OnCanvasPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDrawingShape)
        {
            _isDrawingShape = false;
            MainInkCanvas.ReleaseMouseCapture();
            ShapePreviewInkCanvas.Strokes.Clear();

            if (_latestPreviewStrokes is { Count: > 0 } strokes)
            {
                _latestPreviewStrokes = null;
                _viewModel.ActiveSession.AddStrokes(strokes, $"绘制图形 {_viewModel.ActiveShapeKind}");
            }

            e.Handled = true;
            return;
        }

        FlushPendingEraserCommit();
    }

    private void OnCanvasPreviewStylusUp(object sender, StylusEventArgs e)
    {
        FlushPendingEraserCommit();
    }

    private void OnCanvasPreviewTouchDown(object sender, TouchEventArgs e)
    {
        var touchPoint = e.GetTouchPoint(MainInkCanvas);
        var action = _touchClassifier.Classify(touchPoint.Size.Width, touchPoint.Size.Height);

        if (action == PlatformTouchAction.Ignore)
        {
            e.Handled = true;
            return;
        }

        if (action == PlatformTouchAction.AreaErase && !_viewModel.IsClickThroughActive)
        {
            _isPalmEraseOverride = true;
            _activePalmTouchId = e.TouchDevice.Id;
            double diameter = Math.Clamp(Math.Max(touchPoint.Size.Width, touchPoint.Size.Height), 36.0, 140.0);
            MainInkCanvas.EraserShape = new EllipseStylusShape(diameter, diameter);
            MainInkCanvas.EditingMode = InkCanvasEditingMode.EraseByPoint;
        }
    }

    private void OnCanvasPreviewTouchMove(object sender, TouchEventArgs e)
    {
        var touchPoint = e.GetTouchPoint(MainInkCanvas);
        var action = _touchClassifier.Classify(touchPoint.Size.Width, touchPoint.Size.Height);

        if (action == PlatformTouchAction.Ignore)
        {
            e.Handled = true;
            return;
        }

        if (action == PlatformTouchAction.AreaErase && !_isPalmEraseOverride && !_viewModel.IsClickThroughActive)
        {
            _isPalmEraseOverride = true;
            _activePalmTouchId = e.TouchDevice.Id;
            double diameter = Math.Clamp(Math.Max(touchPoint.Size.Width, touchPoint.Size.Height), 36.0, 140.0);
            MainInkCanvas.EraserShape = new EllipseStylusShape(diameter, diameter);
            MainInkCanvas.EditingMode = InkCanvasEditingMode.EraseByPoint;
        }
    }

    private void OnCanvasPreviewTouchUp(object sender, TouchEventArgs e)
    {
        FlushPendingEraserCommit();

        if (_isPalmEraseOverride && (_activePalmTouchId is null || _activePalmTouchId == e.TouchDevice.Id))
        {
            _isPalmEraseOverride = false;
            _activePalmTouchId = null;
            ApplyEditingModeAndStyle();
        }
    }

    private static Point ApplyShiftConstraint(Point start, Point end, ShapeKind kind)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            return end;
        }

        double dx = end.X - start.X;
        double dy = end.Y - start.Y;

        if (kind is ShapeKind.Line or ShapeKind.DashedLine or ShapeKind.Arrow)
        {
            double angle = Math.Atan2(dy, dx);
            double snapped = Math.Round(angle / (Math.PI / 4.0)) * (Math.PI / 4.0);
            double length = double.Hypot(dx, dy);
            return new Point(start.X + Math.Cos(snapped) * length, start.Y + Math.Sin(snapped) * length);
        }

        double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
        return new Point(
            start.X + Math.Sign(dx == 0 ? 1 : dx) * side,
            start.Y + Math.Sign(dy == 0 ? 1 : dy) * side);
    }

    private void OnExportPngRequested(object? sender, string path)
    {
        try
        {
            double scale = _viewModel.SelectedDisplay?.Info.SafeScaleFactor ?? 1.0;
            _pngExportService.ExportElementToPng(RootCanvasHost, path, scale);
            _viewModel.StatusMessage = $"已导出图片：{System.IO.Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"导出失败：{ex.Message}";
        }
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
            if (_viewModel.UndoCommand.CanExecute(null))
            {
                _viewModel.UndoCommand.Execute(null);
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Y && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (_viewModel.RedoCommand.CanExecute(null))
            {
                _viewModel.RedoCommand.Execute(null);
            }

            e.Handled = true;
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _hwndSource?.RemoveHook(WndProc);
        _viewModel.ActiveCanvasRefreshRequested -= OnActiveCanvasRefreshRequested;
        _viewModel.TargetDisplayChanged -= OnTargetDisplayChanged;
        _viewModel.ExportPngRequested -= OnExportPngRequested;
    }
}
