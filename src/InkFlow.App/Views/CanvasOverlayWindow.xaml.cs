using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using InkFlow.App.Adapters;
using InkFlow.App.Services;
using InkFlow.App.ViewModels;
using InkFlow.Core.Editing;
using InkFlow.Core.Models;
using InkFlow.Core.Shapes;
using InkFlow.Core.Stamps;
using InkFlow.Platform.Displays;
using InkFlow.Platform.Touch;
using InkFlow.Platform.Windowing;
using PlatformTouchAction = InkFlow.Platform.Touch.TouchAction;

namespace InkFlow.App.Views;

public partial class CanvasOverlayWindow : Window
{
    private static readonly Brush HitCatchTransparentBrush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    private static readonly Brush WhiteBoardBrush = new SolidColorBrush(Color.FromRgb(248, 250, 252));
    private static readonly Brush WarmYellowBrush = new SolidColorBrush(Color.FromRgb(250, 243, 220));
    private static readonly Brush SoftGrayBrush = new SolidColorBrush(Color.FromRgb(238, 242, 246));
    private static readonly Brush SoftMintBrush = new SolidColorBrush(Color.FromRgb(234, 244, 236));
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

    // Shape drawing state
    private bool _isDrawingShape;
    private Point _shapeStartPoint;
    private IReadOnlyList<StrokeData>? _latestPreviewStrokes;

    // Single-finger Pan state
    private bool _isPanning;
    private Point _panStartScreenPoint;
    private double _panStartOffsetX;
    private double _panStartOffsetY;

    // Selection & transform state
    private readonly HashSet<Guid> _selectedStrokeIds = [];
    private bool _isMarqueeSelecting;
    private Point _marqueeStartPoint;
    private bool _isDraggingSelection;
    private Point _selectionDragStart;
    private IReadOnlyList<StrokeData>? _selectionOriginalPageStrokes;
    private IReadOnlyList<StrokeData>? _selectionOriginalSelected;
    private StrokeBounds _selectionOriginalBounds;
    private string? _activeResizeHandle;

    static CanvasOverlayWindow()
    {
        HitCatchTransparentBrush.Freeze();
        WhiteBoardBrush.Freeze();
        WarmYellowBrush.Freeze();
        SoftGrayBrush.Freeze();
        SoftMintBrush.Freeze();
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
        _viewModel.PlaceStampRequested += OnPlaceStampRequested;
        _viewModel.ResetViewportRequested += OnResetViewportRequested;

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

    private void OnResetViewportRequested(object? sender, EventArgs e)
    {
        ViewportScaleTransform.ScaleX = 1.0;
        ViewportScaleTransform.ScaleY = 1.0;
        ViewportTranslateTransform.X = 0.0;
        ViewportTranslateTransform.Y = 0.0;
    }

    private void OnActiveCanvasRefreshRequested(object? sender, EventArgs e)
    {
        ApplyViewModelState();
    }

    private void ApplyViewModelState()
    {
        if (_viewModel.ActiveTool != ToolKind.Select && _selectedStrokeIds.Count > 0)
        {
            ClearSelectionVisual();
        }

        SyncStrokesFromSession();
        ApplyBackgroundAndClickThrough();
        ApplyViewportTransform();
        ApplyEditingModeAndStyle();
        RefreshSelectionVisualFromSession();
    }

    private void ApplyViewportTransform()
    {
        if (_viewModel.CanvasMode == CanvasMode.DesktopAnnotation)
        {
            ViewportScaleTransform.ScaleX = 1.0;
            ViewportScaleTransform.ScaleY = 1.0;
            ViewportTranslateTransform.X = 0.0;
            ViewportTranslateTransform.Y = 0.0;
        }
        else
        {
            double z = _viewModel.ViewportZoom;
            ViewportScaleTransform.ScaleX = z;
            ViewportScaleTransform.ScaleY = z;
        }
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
            PaperPatternLayer.Pattern = BoardPaperPattern.None;
            MainInkCanvas.Background = clickThrough ? Brushes.Transparent : HitCatchTransparentBrush;
        }
        else
        {
            var bg = _viewModel.ActiveBackground;
            BoardBackgroundLayer.Background = bg switch
            {
                BoardBackground.WarmYellow => WarmYellowBrush,
                BoardBackground.SoftGray => SoftGrayBrush,
                BoardBackground.SoftMint => SoftMintBrush,
                BoardBackground.Blackboard => BlackboardBrush,
                BoardBackground.ChalkGreen => ChalkGreenBrush,
                _ => WhiteBoardBrush
            };

            PaperPatternLayer.IsDarkSurface = bg is BoardBackground.Blackboard or BoardBackground.ChalkGreen;
            PaperPatternLayer.Pattern = _viewModel.ActivePaperPattern;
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
            ToolKind.Select => InkCanvasEditingMode.None,
            ToolKind.Pan => InkCanvasEditingMode.None,
            _ => InkCanvasEditingMode.Ink
        };

        MainInkCanvas.UseCustomCursor = _viewModel.ActiveTool is ToolKind.PointEraser
            or ToolKind.Pan
            or ToolKind.Shape
            or ToolKind.Select;

        MainInkCanvas.Cursor = _viewModel.ActiveTool switch
        {
            ToolKind.Pan => Cursors.Hand,
            ToolKind.Shape => Cursors.Cross,
            ToolKind.Select => Cursors.Arrow,
            ToolKind.PointEraser => Cursors.None,
            _ => Cursors.Pen
        };

        if (_viewModel.ActiveTool == ToolKind.PointEraser)
        {
            double d = Math.Clamp(_viewModel.EraserDiameterDip, 14.0, 120.0);
            MainInkCanvas.EraserShape = new EllipseStylusShape(d, d);
            EraserCircleIndicator.Width = d;
            EraserCircleIndicator.Height = d;
        }
        else
        {
            EraserCircleIndicator.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateEraserCirclePosition(Point pos, double diameterDip)
    {
        EraserCircleIndicator.Width = diameterDip;
        EraserCircleIndicator.Height = diameterDip;
        Canvas.SetLeft(EraserCircleIndicator, pos.X - diameterDip * 0.5);
        Canvas.SetTop(EraserCircleIndicator, pos.Y - diameterDip * 0.5);
        EraserCircleIndicator.Visibility = Visibility.Visible;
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
        if (_isPalmEraseOverride)
        {
            return;
        }

        if (_viewModel.ActiveTool == ToolKind.PointEraser)
        {
            UpdateEraserCirclePosition(e.GetPosition(MainInkCanvas), _viewModel.EraserDiameterDip);
            return;
        }

        if (_viewModel.ActiveTool == ToolKind.Pan)
        {
            _isPanning = true;
            _panStartScreenPoint = e.GetPosition(RootCanvasHost);
            _panStartOffsetX = ViewportTranslateTransform.X;
            _panStartOffsetY = ViewportTranslateTransform.Y;
            MainInkCanvas.CaptureMouse();
            e.Handled = true;
            return;
        }

        if (_viewModel.ActiveTool == ToolKind.Select)
        {
            ClearSelectionVisual();
            _isMarqueeSelecting = true;
            _marqueeStartPoint = e.GetPosition(MainInkCanvas);
            Canvas.SetLeft(MarqueeSelectionRect, _marqueeStartPoint.X);
            Canvas.SetTop(MarqueeSelectionRect, _marqueeStartPoint.Y);
            MarqueeSelectionRect.Width = 0;
            MarqueeSelectionRect.Height = 0;
            MarqueeSelectionRect.Visibility = Visibility.Visible;
            MainInkCanvas.CaptureMouse();
            e.Handled = true;
            return;
        }

        if (_viewModel.ActiveTool == ToolKind.Shape)
        {
            _isDrawingShape = true;
            _shapeStartPoint = e.GetPosition(MainInkCanvas);
            _latestPreviewStrokes = null;
            ShapePreviewInkCanvas.Strokes.Clear();

            if (_viewModel.ActiveShapeKind == ShapeKind.CircleFromCenter)
            {
                Canvas.SetLeft(CircleCenterIndicator, _shapeStartPoint.X - 5);
                Canvas.SetTop(CircleCenterIndicator, _shapeStartPoint.Y - 5);
                CircleCenterIndicator.Visibility = Visibility.Visible;
            }

            MainInkCanvas.CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnCanvasPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_viewModel.ActiveTool == ToolKind.PointEraser || _isPalmEraseOverride)
        {
            double diameter = _isPalmEraseOverride ? EraserCircleIndicator.Width : _viewModel.EraserDiameterDip;
            UpdateEraserCirclePosition(e.GetPosition(MainInkCanvas), diameter);
        }

        if (_isPanning)
        {
            var cur = e.GetPosition(RootCanvasHost);
            ViewportTranslateTransform.X = _panStartOffsetX + (cur.X - _panStartScreenPoint.X);
            ViewportTranslateTransform.Y = _panStartOffsetY + (cur.Y - _panStartScreenPoint.Y);
            e.Handled = true;
            return;
        }

        if (_isMarqueeSelecting)
        {
            var cur = e.GetPosition(MainInkCanvas);
            double x = Math.Min(_marqueeStartPoint.X, cur.X);
            double y = Math.Min(_marqueeStartPoint.Y, cur.Y);
            double w = Math.Abs(cur.X - _marqueeStartPoint.X);
            double h = Math.Abs(cur.Y - _marqueeStartPoint.Y);
            Canvas.SetLeft(MarqueeSelectionRect, x);
            Canvas.SetTop(MarqueeSelectionRect, y);
            MarqueeSelectionRect.Width = w;
            MarqueeSelectionRect.Height = h;

            // Real-time stroke glow preview while dragging selection!
            var liveRect = new StrokeBounds(x, y, x + w, y + h);
            var liveHits = StrokeTransformService.SelectByRectangle(_viewModel.ActiveSession.CurrentPage.Strokes, liveRect);
            RenderSelectionHalo(liveHits);
            e.Handled = true;
            return;
        }

        if (_isDrawingShape)
        {
            var rawEnd = e.GetPosition(MainInkCanvas);
            bool align = _viewModel.ShapeAlignmentEnabled || (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            var startPt = new StrokePoint(_shapeStartPoint.X, _shapeStartPoint.Y);
            var endPt = ShapeConstraintHelper.ApplyAlignment(
                startPt,
                new StrokePoint(rawEnd.X, rawEnd.Y),
                _viewModel.ActiveShapeKind,
                align);

            var generator = _viewModel.ShapeRegistry.Get(_viewModel.ActiveShapeKind);
            var style = _viewModel.GetCurrentDrawingStyle();
            var generated = generator.Generate(startPt, endPt, style);

            _latestPreviewStrokes = generated;
            ShapePreviewInkCanvas.Strokes = WpfStrokeMapper.ToStrokeCollection(generated);
            e.Handled = true;
        }
    }

    private void OnCanvasPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPanning)
        {
            _isPanning = false;
            MainInkCanvas.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }

        if (_isMarqueeSelecting)
        {
            _isMarqueeSelecting = false;
            MainInkCanvas.ReleaseMouseCapture();
            MarqueeSelectionRect.Visibility = Visibility.Collapsed;

            var end = e.GetPosition(MainInkCanvas);
            var rect = new StrokeBounds(
                Math.Min(_marqueeStartPoint.X, end.X),
                Math.Min(_marqueeStartPoint.Y, end.Y),
                Math.Max(_marqueeStartPoint.X, end.X),
                Math.Max(_marqueeStartPoint.Y, end.Y));

            if (rect.Width < 6 && rect.Height < 6)
            {
                // Small tap selects nearest stroke within 14px box
                rect = new StrokeBounds(end.X - 14, end.Y - 14, end.X + 14, end.Y + 14);
            }

            var hits = StrokeTransformService.SelectByRectangle(_viewModel.ActiveSession.CurrentPage.Strokes, rect);
            SetSelectedStrokeIds(hits.Select(s => s.Id));
            e.Handled = true;
            return;
        }

        if (_isDrawingShape)
        {
            _isDrawingShape = false;
            MainInkCanvas.ReleaseMouseCapture();
            ShapePreviewInkCanvas.Strokes.Clear();
            CircleCenterIndicator.Visibility = Visibility.Collapsed;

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

    private void OnCanvasMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isPalmEraseOverride)
        {
            EraserCircleIndicator.Visibility = Visibility.Collapsed;
        }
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
            UpdateEraserCirclePosition(touchPoint.Position, diameter);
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

        if (action == PlatformTouchAction.AreaErase && !_viewModel.IsClickThroughActive)
        {
            if (!_isPalmEraseOverride)
            {
                _isPalmEraseOverride = true;
                _activePalmTouchId = e.TouchDevice.Id;
                double diameter = Math.Clamp(Math.Max(touchPoint.Size.Width, touchPoint.Size.Height), 36.0, 140.0);
                MainInkCanvas.EraserShape = new EllipseStylusShape(diameter, diameter);
                MainInkCanvas.EditingMode = InkCanvasEditingMode.EraseByPoint;
            }

            UpdateEraserCirclePosition(touchPoint.Position, EraserCircleIndicator.Width > 1 ? EraserCircleIndicator.Width : 48.0);
        }
    }

    private void OnCanvasPreviewTouchUp(object sender, TouchEventArgs e)
    {
        FlushPendingEraserCommit();

        if (_isPalmEraseOverride && (_activePalmTouchId is null || _activePalmTouchId == e.TouchDevice.Id))
        {
            _isPalmEraseOverride = false;
            _activePalmTouchId = null;
            EraserCircleIndicator.Visibility = Visibility.Collapsed;
            ApplyEditingModeAndStyle();
        }
    }

    // ---- Selection Visuals & Transform Interactions ----

    private void SetSelectedStrokeIds(IEnumerable<Guid> ids)
    {
        _selectedStrokeIds.Clear();
        foreach (var id in ids)
        {
            _selectedStrokeIds.Add(id);
        }

        RefreshSelectionVisualFromSession();
    }

    private void ClearSelectionVisual()
    {
        _selectedStrokeIds.Clear();
        SelectionHighlightInkCanvas.Strokes.Clear();
        SelectionFrameHost.Visibility = Visibility.Collapsed;
        SelectionActionBar.Visibility = Visibility.Collapsed;
    }

    private void RenderSelectionHalo(IReadOnlyList<StrokeData> strokes)
    {
        if (strokes.Count == 0)
        {
            SelectionHighlightInkCanvas.Strokes.Clear();
            return;
        }

        var haloCollection = new StrokeCollection();
        var haloColor = new ColorRgba(56, 189, 248, 125); // Soft sky-blue glow halo
        foreach (var s in strokes)
        {
            var haloStyle = new DrawingStyle(haloColor, s.Style.Thickness + 10.0, IsHighlighter: false);
            var haloStroke = WpfStrokeMapper.ToWpfStroke(s with { Style = haloStyle });
            haloCollection.Add(haloStroke);
        }

        SelectionHighlightInkCanvas.Strokes = haloCollection;
    }

    private IReadOnlyList<StrokeData> GetCurrentlySelectedStrokes()
    {
        if (_selectedStrokeIds.Count == 0)
        {
            return [];
        }

        return _viewModel.ActiveSession.CurrentPage.Strokes
            .Where(s => _selectedStrokeIds.Contains(s.Id))
            .ToList();
    }

    private void RefreshSelectionVisualFromSession()
    {
        var selected = GetCurrentlySelectedStrokes();
        if (selected.Count == 0 || _viewModel.ActiveTool != ToolKind.Select)
        {
            SelectionHighlightInkCanvas.Strokes.Clear();
            SelectionFrameHost.Visibility = Visibility.Collapsed;
            SelectionActionBar.Visibility = Visibility.Collapsed;
            return;
        }

        RenderSelectionHalo(selected);

        var bounds = StrokeTransformService.ComputeBounds(selected);
        if (bounds.IsEmpty)
        {
            ClearSelectionVisual();
            return;
        }

        const double pad = 10.0;
        double left = bounds.MinX - pad;
        double top = bounds.MinY - pad;
        double width = Math.Max(28.0, bounds.Width + pad * 2);
        double height = Math.Max(28.0, bounds.Height + pad * 2);

        Canvas.SetLeft(SelectionFrameHost, left);
        Canvas.SetTop(SelectionFrameHost, top);
        SelectionFrameHost.Width = width;
        SelectionFrameHost.Height = height;
        SelectionFrameHost.Visibility = Visibility.Visible;

        double barLeft = Math.Max(12.0, left);
        double barTop = top + height + 10.0;
        if (barTop + 50.0 > ActualHeight - 90.0)
        {
            barTop = Math.Max(12.0, top - 52.0);
        }

        Canvas.SetLeft(SelectionActionBar, barLeft);
        Canvas.SetTop(SelectionActionBar, barTop);
        SelectionActionBar.Visibility = Visibility.Visible;
    }

    private void OnSelectionFrameMouseDown(object sender, MouseButtonEventArgs e)
    {
        var selected = GetCurrentlySelectedStrokes();
        if (selected.Count == 0)
        {
            return;
        }

        _isDraggingSelection = true;
        _selectionDragStart = e.GetPosition(MainInkCanvas);
        _selectionOriginalPageStrokes = _viewModel.ActiveSession.CurrentPage.Strokes.ToList();
        _selectionOriginalSelected = selected;
        _selectionOriginalBounds = StrokeTransformService.ComputeBounds(selected);
        SelectionFrameBorder.CaptureMouse();
        e.Handled = true;
    }

    private void OnSelectionFrameMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingSelection || _selectionOriginalPageStrokes is null || _selectionOriginalSelected is null)
        {
            return;
        }

        var cur = e.GetPosition(MainInkCanvas);
        double dx = cur.X - _selectionDragStart.X;
        double dy = cur.Y - _selectionDragStart.Y;

        var moved = StrokeTransformService.Translate(_selectionOriginalSelected, dx, dy, preserveIds: true);
        PreviewTransformedSelection(moved);
        e.Handled = true;
    }

    private void OnSelectionFrameMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSelection || _selectionOriginalPageStrokes is null || _selectionOriginalSelected is null)
        {
            return;
        }

        _isDraggingSelection = false;
        SelectionFrameBorder.ReleaseMouseCapture();

        var cur = e.GetPosition(MainInkCanvas);
        double dx = cur.X - _selectionDragStart.X;
        double dy = cur.Y - _selectionDragStart.Y;

        if (Math.Abs(dx) > 0.5 || Math.Abs(dy) > 0.5)
        {
            var moved = StrokeTransformService.Translate(_selectionOriginalSelected, dx, dy, preserveIds: true);
            CommitSelectionReplacement(moved, "移动选中笔迹");
        }

        _selectionOriginalPageStrokes = null;
        _selectionOriginalSelected = null;
        e.Handled = true;
    }

    private void OnResizeHandleMouseDown(object sender, MouseButtonEventArgs e)
    {
        var selected = GetCurrentlySelectedStrokes();
        if (selected.Count == 0 || sender is not FrameworkElement { Tag: string handle })
        {
            return;
        }

        _activeResizeHandle = handle;
        _selectionDragStart = e.GetPosition(MainInkCanvas);
        _selectionOriginalPageStrokes = _viewModel.ActiveSession.CurrentPage.Strokes.ToList();
        _selectionOriginalSelected = selected;
        _selectionOriginalBounds = StrokeTransformService.ComputeBounds(selected);
        ((FrameworkElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void OnResizeHandleMouseMove(object sender, MouseEventArgs e)
    {
        if (_activeResizeHandle is null || _selectionOriginalSelected is null)
        {
            return;
        }

        var scaled = ComputeScaledSelection(e.GetPosition(MainInkCanvas), _activeResizeHandle);
        PreviewTransformedSelection(scaled);
        e.Handled = true;
    }

    private void OnResizeHandleMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_activeResizeHandle is null || _selectionOriginalSelected is null)
        {
            return;
        }

        string handle = _activeResizeHandle;
        _activeResizeHandle = null;
        ((FrameworkElement)sender).ReleaseMouseCapture();

        var scaled = ComputeScaledSelection(e.GetPosition(MainInkCanvas), handle);
        CommitSelectionReplacement(scaled, "缩放选中笔迹");
        _selectionOriginalPageStrokes = null;
        _selectionOriginalSelected = null;
        e.Handled = true;
    }

    private IReadOnlyList<StrokeData> ComputeScaledSelection(Point current, string handle)
    {
        var b = _selectionOriginalBounds;
        double origW = Math.Max(10.0, b.Width);
        double origH = Math.Max(10.0, b.Height);

        StrokePoint anchor = handle switch
        {
            "TL" => new StrokePoint(b.MaxX, b.MaxY),
            "TR" => new StrokePoint(b.MinX, b.MaxY),
            "BL" => new StrokePoint(b.MaxX, b.MinY),
            _ => new StrokePoint(b.MinX, b.MinY)
        };

        double newW = handle is "TL" or "BL" ? anchor.X - current.X : current.X - anchor.X;
        double newH = handle is "TL" or "TR" ? anchor.Y - current.Y : current.Y - anchor.Y;
        double sx = Math.Clamp(newW / origW, 0.15, 8.0);
        double sy = Math.Clamp(newH / origH, 0.15, 8.0);

        return StrokeTransformService.Scale(_selectionOriginalSelected!, anchor, sx, sy, preserveIds: true);
    }

    private void PreviewTransformedSelection(IReadOnlyList<StrokeData> transformed)
    {
        if (_selectionOriginalPageStrokes is null)
        {
            return;
        }

        var merged = MergeStrokeReplacements(_selectionOriginalPageStrokes, transformed);
        _isSyncingFromSession = true;
        try
        {
            MainInkCanvas.Strokes = WpfStrokeMapper.ToStrokeCollection(merged);
            RenderSelectionHalo(transformed);
        }
        finally
        {
            _isSyncingFromSession = false;
        }

        var b = StrokeTransformService.ComputeBounds(transformed);
        if (!b.IsEmpty)
        {
            const double pad = 10.0;
            Canvas.SetLeft(SelectionFrameHost, b.MinX - pad);
            Canvas.SetTop(SelectionFrameHost, b.MinY - pad);
            SelectionFrameHost.Width = Math.Max(28.0, b.Width + pad * 2);
            SelectionFrameHost.Height = Math.Max(28.0, b.Height + pad * 2);
            Canvas.SetLeft(SelectionActionBar, Math.Max(12.0, b.MinX - pad));
            Canvas.SetTop(SelectionActionBar, b.MaxY + pad + 10.0);
        }
    }

    private void CommitSelectionReplacement(IReadOnlyList<StrokeData> transformed, string description)
    {
        var baseList = _selectionOriginalPageStrokes ?? _viewModel.ActiveSession.CurrentPage.Strokes;
        var merged = MergeStrokeReplacements(baseList, transformed);
        _viewModel.ActiveSession.ReplaceCurrentPageStrokes(merged, description);
        RefreshSelectionVisualFromSession();
    }

    private static IReadOnlyList<StrokeData> MergeStrokeReplacements(
        IReadOnlyList<StrokeData> originalPage,
        IReadOnlyList<StrokeData> replacements)
    {
        // Defensive against duplicate IDs (e.g., from legacy documents or split strokes).
        var map = new Dictionary<Guid, StrokeData>(replacements.Count);
        foreach (var r in replacements)
        {
            map[r.Id] = r;
        }

        var merged = new List<StrokeData>(originalPage.Count);
        foreach (var stroke in originalPage)
        {
            merged.Add(map.TryGetValue(stroke.Id, out var updated) ? updated : stroke);
        }

        return merged;
    }

    private void OnSelectionRotateLeftClick(object sender, RoutedEventArgs e) => ApplyImmediateSelectionRotation(-15.0);
    private void OnSelectionRotateRightClick(object sender, RoutedEventArgs e) => ApplyImmediateSelectionRotation(15.0);

    private void ApplyImmediateSelectionRotation(double degrees)
    {
        var selected = GetCurrentlySelectedStrokes();
        if (selected.Count == 0) return;

        var b = StrokeTransformService.ComputeBounds(selected);
        var rotated = StrokeTransformService.Rotate(selected, new StrokePoint(b.CenterX, b.CenterY), degrees, preserveIds: true);
        _selectionOriginalPageStrokes = _viewModel.ActiveSession.CurrentPage.Strokes.ToList();
        CommitSelectionReplacement(rotated, degrees < 0 ? "左转笔迹" : "右转笔迹");
        _selectionOriginalPageStrokes = null;
    }

    private void OnSelectionFlipHClick(object sender, RoutedEventArgs e)
    {
        var selected = GetCurrentlySelectedStrokes();
        if (selected.Count == 0) return;

        var b = StrokeTransformService.ComputeBounds(selected);
        var flipped = StrokeTransformService.FlipHorizontal(selected, b.CenterX, preserveIds: true);
        _selectionOriginalPageStrokes = _viewModel.ActiveSession.CurrentPage.Strokes.ToList();
        CommitSelectionReplacement(flipped, "水平翻转笔迹");
        _selectionOriginalPageStrokes = null;
    }

    private void OnSelectionFlipVClick(object sender, RoutedEventArgs e)
    {
        var selected = GetCurrentlySelectedStrokes();
        if (selected.Count == 0) return;

        var b = StrokeTransformService.ComputeBounds(selected);
        var flipped = StrokeTransformService.FlipVertical(selected, b.CenterY, preserveIds: true);
        _selectionOriginalPageStrokes = _viewModel.ActiveSession.CurrentPage.Strokes.ToList();
        CommitSelectionReplacement(flipped, "垂直翻转笔迹");
        _selectionOriginalPageStrokes = null;
    }

    private void OnSelectionDuplicateClick(object sender, RoutedEventArgs e)
    {
        var selected = GetCurrentlySelectedStrokes();
        if (selected.Count == 0) return;

        var clones = StrokeTransformService.CloneWithOffset(selected, 32.0, 32.0);
        _viewModel.ActiveSession.AddStrokes(clones, "复制笔迹");
        SetSelectedStrokeIds(clones.Select(s => s.Id));
    }

    private void OnSelectionSaveStampClick(object sender, RoutedEventArgs e)
    {
        var selected = GetCurrentlySelectedStrokes();
        if (selected.Count == 0) return;

        var dialog = new StampNameDialog($"物理图案 {_viewModel.CustomStamps.Count + 1}")
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            _viewModel.SaveCustomStamp(dialog.StampName, selected);
        }
    }

    private void OnSelectionDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_selectedStrokeIds.Count == 0) return;

        var ids = _selectedStrokeIds.ToList();
        ClearSelectionVisual();
        _viewModel.ActiveSession.RemoveStrokes(ids, "删除选中笔迹");
    }

    private void OnPlaceStampRequested(object? sender, CustomStamp stamp)
    {
        double centerX = (ActualWidth > 1 ? ActualWidth : 1280) * 0.5 - ViewportTranslateTransform.X;
        double centerY = (ActualHeight > 1 ? ActualHeight : 720) * 0.5 - ViewportTranslateTransform.Y;

        var placed = _viewModel.StampRepository.InstantiateAt(stamp, new StrokePoint(centerX, centerY));
        _viewModel.ActiveTool = ToolKind.Select;
        _viewModel.ActiveSession.AddStrokes(placed, $"插入自建图案 {stamp.Name}");
        SetSelectedStrokeIds(placed.Select(s => s.Id));
        _viewModel.StatusMessage = $"已放入图案「{stamp.Name}」，可直接拖动和缩放";
    }

    private void OnExportPngRequested(object? sender, string path)
    {
        try
        {
            var prevFrameVis = SelectionFrameHost.Visibility;
            var prevBarVis = SelectionActionBar.Visibility;
            var prevHaloVis = SelectionHighlightInkCanvas.Visibility;
            SelectionFrameHost.Visibility = Visibility.Collapsed;
            SelectionActionBar.Visibility = Visibility.Collapsed;
            SelectionHighlightInkCanvas.Visibility = Visibility.Collapsed;

            double scale = _viewModel.SelectedDisplay?.Info.SafeScaleFactor ?? 1.0;
            _pngExportService.ExportElementToPng(RootCanvasHost, path, scale);

            SelectionFrameHost.Visibility = prevFrameVis;
            SelectionActionBar.Visibility = prevBarVis;
            SelectionHighlightInkCanvas.Visibility = prevHaloVis;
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
            if (_selectedStrokeIds.Count > 0)
            {
                ClearSelectionVisual();
            }
            else
            {
                _viewModel.SelectPointerCommand.Execute(null);
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Delete && _selectedStrokeIds.Count > 0)
        {
            OnSelectionDeleteClick(sender, e);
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

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _hwndSource?.RemoveHook(WndProc);
        _viewModel.ActiveCanvasRefreshRequested -= OnActiveCanvasRefreshRequested;
        _viewModel.TargetDisplayChanged -= OnTargetDisplayChanged;
        _viewModel.ExportPngRequested -= OnExportPngRequested;
        _viewModel.PlaceStampRequested -= OnPlaceStampRequested;
        _viewModel.ResetViewportRequested -= OnResetViewportRequested;
    }
}
