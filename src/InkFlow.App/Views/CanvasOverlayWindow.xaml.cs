using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using InkFlow.App.Adapters;
using InkFlow.App.Controls;
using InkFlow.App.Services;
using InkFlow.App.ViewModels;
using InkFlow.Core.Editing;
using InkFlow.Core.Models;
using InkFlow.Core.Shapes;
using InkFlow.Core.Stamps;
using InkFlow.Core.Sync;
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
    private readonly StampGalleryViewModel? _stampGalleryViewModel;
    private readonly IGlobalHotkeyService? _globalHotkeyService;
    private bool _pointerPenHotkeyRegistered;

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

    // Two-finger whiteboard Pan state
    private readonly TwoFingerPanTracker _twoFingerPanTracker = new();
    private bool _suppressCollectedStrokeDuringTwoFingerPan;

    private static readonly Brush SnappedAngleBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248));
    private static readonly Brush FreeAngleBorderBrush = new SolidColorBrush(Color.FromArgb(102, 255, 255, 255));

    // Selection & transform state
    private readonly HashSet<Guid> _selectedStrokeIds = [];
    private Guid? _selectedImageId;
    private BoardImageItem? _originalSelectedImage;
    private double _currentImageCenterX;
    private double _currentImageCenterY;
    private double _currentImageWidth;
    private double _currentImageHeight;
    private readonly List<StrokePoint> _lassoPoints = [];
    private bool _isLassoSelecting;
    private bool _isDraggingSelection;
    private Point _selectionDragStart;
    private IReadOnlyList<StrokeData>? _selectionOriginalPageStrokes;
    private IReadOnlyList<StrokeData>? _selectionOriginalSelected;
    private StrokeBounds _selectionOriginalBounds;
    private string? _activeResizeHandle;
    private bool _isRotatingSelection;
    private StrokePoint _rotationCenter;
    private double _rotationStartPointerAngle;
    private double _rotationBaseAngle;
    private double _currentRotationAngle;

    static CanvasOverlayWindow()
    {
        HitCatchTransparentBrush.Freeze();
        WhiteBoardBrush.Freeze();
        WarmYellowBrush.Freeze();
        SoftGrayBrush.Freeze();
        SoftMintBrush.Freeze();
        BlackboardBrush.Freeze();
        ChalkGreenBrush.Freeze();
        SnappedAngleBrush.Freeze();
        FreeAngleBorderBrush.Freeze();
    }

    public CanvasOverlayWindow(
        MainViewModel viewModel,
        IDisplayService displayService,
        IOverlayWindowService overlayWindowService,
        ITouchContactClassifier touchClassifier,
        IPngExportService pngExportService,
        StampGalleryViewModel? stampGalleryViewModel = null,
        IGlobalHotkeyService? globalHotkeyService = null)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _displayService = displayService ?? throw new ArgumentNullException(nameof(displayService));
        _overlayWindowService = overlayWindowService ?? throw new ArgumentNullException(nameof(overlayWindowService));
        _touchClassifier = touchClassifier ?? throw new ArgumentNullException(nameof(touchClassifier));
        _pngExportService = pngExportService ?? throw new ArgumentNullException(nameof(pngExportService));
        _stampGalleryViewModel = stampGalleryViewModel;
        _globalHotkeyService = globalHotkeyService;

        InitializeComponent();
        DataContext = _viewModel;

        _viewModel.ActiveCanvasRefreshRequested += OnActiveCanvasRefreshRequested;
        _viewModel.PresentationPageChanging += OnPresentationPageChanging;
        _viewModel.TargetDisplayChanged += OnTargetDisplayChanged;
        _viewModel.ExportPngRequested += OnExportPngRequested;
        _viewModel.PlaceStampRequested += OnPlaceStampRequested;
        _viewModel.ResetViewportRequested += OnResetViewportRequested;
        _viewModel.BoardImageSelectedRequested += OnBoardImageSelectedRequested;
        _viewModel.ViewportInfoProvider = GetCurrentViewportInfo;

        MainInkCanvas.PreviewMouseRightButtonDown += OnCanvasPreviewMouseRightButtonDown;
        MainInkCanvas.PreviewMouseWheel += OnCanvasPreviewMouseWheel;
        SourceInitialized += OnSourceInitialized;
        KeyDown += OnWindowKeyDown;
        Deactivated += (_, _) =>
        {
            LaserOverlay.EndActiveTrail();
            ResetTwoFingerPan(restoreEditingMode: true);
        };
        LostMouseCapture += (_, _) => LaserOverlay.EndActiveTrail();
        Closed += OnWindowClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        _overlayWindowService.HideFromAltTab(_hwnd, hide: true);
        _overlayWindowService.SetTopMost(_hwnd, topMost: true);

        _pointerPenHotkeyRegistered = _globalHotkeyService?.Register(
            _hwnd,
            GlobalHotkeyConstants.TogglePointerPenId,
            GlobalHotkeyModifiers.Control | GlobalHotkeyModifiers.Alt | GlobalHotkeyModifiers.NoRepeat,
            GlobalHotkeyConstants.VkP) == true;

        if (_viewModel.SelectedDisplay is { } display)
        {
            AttachToDisplay(display.Info);
        }

        ApplyViewModelState();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_globalHotkeyService is not null &&
            _globalHotkeyService.TryMatchHotkey(msg, wParam, GlobalHotkeyConstants.TogglePointerPenId))
        {
            handled = true;
            Dispatcher.BeginInvoke(() => _viewModel.TogglePointerPenCommand.Execute(null));
            return nint.Zero;
        }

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
        if (!_viewModel.IsWhiteboardMode || !_viewModel.TwoFingerPanEnabled)
        {
            ResetTwoFingerPan(restoreEditingMode: false);
        }

        if (_viewModel.ActiveTool != ToolKind.Select && (_selectedStrokeIds.Count > 0 || _selectedImageId.HasValue))
        {
            ClearSelectionVisual();
        }

        if (_viewModel.ActiveTool != ToolKind.LaserPointer)
        {
            LaserOverlay.ClearAll();
        }
        else
        {
            LaserOverlay.ConfigureStyle(GetLaserMediaColor(), _viewModel.LaserThickness);
        }

        SyncStrokesFromSession();
        SyncImagesFromSession();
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

    private void SyncImagesFromSession()
    {
        BoardImageLayer.SetImages(_viewModel.ActiveSession.CurrentPage.Images);
    }

    private (double CenterX, double CenterY, double ViewportWidthDip, double ViewportHeightDip) GetCurrentViewportInfo()
    {
        if (RootCanvasHost.ActualWidth > 1 && RootCanvasHost.ActualHeight > 1)
        {
            try
            {
                var center = RootCanvasHost.TransformToDescendant(CanvasViewport)
                    .Transform(new Point(RootCanvasHost.ActualWidth * 0.5, RootCanvasHost.ActualHeight * 0.5));
                var zoom = Math.Max(0.1, ViewportScaleTransform.ScaleX);
                var widthDip = RootCanvasHost.ActualWidth / zoom;
                var heightDip = RootCanvasHost.ActualHeight / zoom;
                if (double.IsFinite(center.X) && double.IsFinite(center.Y) && widthDip > 1 && heightDip > 1)
                {
                    return (center.X, center.Y, widthDip, heightDip);
                }
            }
            catch (InvalidOperationException)
            {
                // Visual tree not connected yet; fall back to display bounds.
            }
        }

        if (_viewModel.SelectedDisplay is { } display)
        {
            var scale = display.Info.SafeScaleFactor;
            var w = Math.Max(320.0, display.Info.BoundsPx.Width / scale);
            var h = Math.Max(240.0, display.Info.BoundsPx.Height / scale);
            return (w * 0.5, h * 0.5, w, h);
        }

        return (640.0, 360.0, 1280.0, 720.0);
    }

    private void OnBoardImageSelectedRequested(object? sender, Guid imageId)
    {
        SelectImageById(imageId);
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
            ToolKind.LaserPointer => InkCanvasEditingMode.None,
            ToolKind.PointEraser => InkCanvasEditingMode.EraseByPoint,
            ToolKind.StrokeEraser => InkCanvasEditingMode.EraseByStroke,
            ToolKind.Shape => InkCanvasEditingMode.None,
            ToolKind.Select => InkCanvasEditingMode.None,
            ToolKind.Pan => InkCanvasEditingMode.None,
            _ => InkCanvasEditingMode.Ink
        };

        MainInkCanvas.UseCustomCursor = _viewModel.ActiveTool is ToolKind.PointEraser
            or ToolKind.LaserPointer
            or ToolKind.Pan
            or ToolKind.Shape
            or ToolKind.Select;

        MainInkCanvas.Cursor = _viewModel.ActiveTool switch
        {
            ToolKind.Pan => Cursors.Hand,
            ToolKind.Shape => Cursors.Cross,
            ToolKind.Select => Cursors.Cross,
            ToolKind.PointEraser => Cursors.None,
            ToolKind.LaserPointer => Cursors.None,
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
        if (_suppressCollectedStrokeDuringTwoFingerPan)
        {
            MainInkCanvas.Strokes.Remove(e.Stroke);
            return;
        }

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
        if (_twoFingerPanTracker.IsPanningOrCoolingDown)
        {
            e.Handled = true;
            return;
        }

        if (TryStepPresentation(e))
        {
            return;
        }

        if (_isPalmEraseOverride)
        {
            return;
        }

        if (_viewModel.ActiveTool == ToolKind.PointEraser)
        {
            UpdateEraserCirclePosition(e.GetPosition(MainInkCanvas), _viewModel.EraserDiameterDip);
            return;
        }

        if (_viewModel.ActiveTool == ToolKind.LaserPointer)
        {
            var pos = e.GetPosition(MainInkCanvas);
            LaserOverlay.ConfigureStyle(GetLaserMediaColor(), _viewModel.LaserThickness);
            LaserOverlay.UpdateHoverDot(pos);
            LaserOverlay.StartTrail(pos, _viewModel.LaserHoldSeconds);
            MainInkCanvas.CaptureMouse();
            e.Handled = true;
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
            _isLassoSelecting = true;
            var start = e.GetPosition(MainInkCanvas);
            _lassoPoints.Clear();
            _lassoPoints.Add(new StrokePoint(start.X, start.Y));

            LassoSelectionFill.Points = new PointCollection { start };
            LassoSelectionPath.Points = new PointCollection { start };
            LassoSelectionFill.Visibility = Visibility.Visible;
            LassoSelectionPath.Visibility = Visibility.Visible;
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
        if (_twoFingerPanTracker.IsPanningOrCoolingDown)
        {
            e.Handled = true;
            return;
        }

        if (_viewModel.ActiveTool == ToolKind.PointEraser || _isPalmEraseOverride)
        {
            double diameter = _isPalmEraseOverride ? EraserCircleIndicator.Width : _viewModel.EraserDiameterDip;
            UpdateEraserCirclePosition(e.GetPosition(MainInkCanvas), diameter);
        }

        if (_viewModel.ActiveTool == ToolKind.LaserPointer && !_isPalmEraseOverride)
        {
            var pos = e.GetPosition(MainInkCanvas);
            LaserOverlay.UpdateHoverDot(pos);
            if (LaserOverlay.HasActiveTrail)
            {
                LaserOverlay.AppendPoint(pos);
            }

            e.Handled = true;
            return;
        }

        if (_isPanning)
        {
            var cur = e.GetPosition(RootCanvasHost);
            ViewportTranslateTransform.X = _panStartOffsetX + (cur.X - _panStartScreenPoint.X);
            ViewportTranslateTransform.Y = _panStartOffsetY + (cur.Y - _panStartScreenPoint.Y);
            e.Handled = true;
            return;
        }

        if (_isLassoSelecting)
        {
            var cur = e.GetPosition(MainInkCanvas);
            if (_lassoPoints.Count == 0 ||
                double.Hypot(cur.X - _lassoPoints[^1].X, cur.Y - _lassoPoints[^1].Y) >= 4.0)
            {
                _lassoPoints.Add(new StrokePoint(cur.X, cur.Y));
                LassoSelectionFill.Points.Add(cur);
                LassoSelectionPath.Points.Add(cur);

                // Real-time stroke glow preview while drawing freeform lasso!
                if (_lassoPoints.Count >= 3)
                {
                    var liveHits = StrokeTransformService.SelectByLasso(
                        _viewModel.ActiveSession.CurrentPage.Strokes,
                        _lassoPoints);
                    RenderSelectionHalo(liveHits);
                }
            }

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
        if (_twoFingerPanTracker.IsPanningOrCoolingDown)
        {
            e.Handled = true;
            return;
        }

        if (IsPresentationMouse(e))
        {
            e.Handled = true;
            return;
        }

        if (LaserOverlay.HasActiveTrail)
        {
            LaserOverlay.EndActiveTrail();
            MainInkCanvas.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }

        if (_isPanning)
        {
            _isPanning = false;
            MainInkCanvas.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }

        if (_isLassoSelecting)
        {
            _isLassoSelecting = false;
            MainInkCanvas.ReleaseMouseCapture();
            LassoSelectionFill.Visibility = Visibility.Collapsed;
            LassoSelectionPath.Visibility = Visibility.Collapsed;

            var end = e.GetPosition(MainInkCanvas);
            if (_lassoPoints.Count == 0 ||
                double.Hypot(end.X - _lassoPoints[^1].X, end.Y - _lassoPoints[^1].Y) >= 1.0)
            {
                _lassoPoints.Add(new StrokePoint(end.X, end.Y));
            }

            if (_lassoPoints.Count < 3 || IsTinyLassoTap(_lassoPoints))
            {
                // Single tap / tiny click: check stroke hit first, then image hit.
                var tapRect = new StrokeBounds(end.X - 10, end.Y - 10, end.X + 10, end.Y + 10);
                var strokeHits = StrokeTransformService.SelectByRectangle(_viewModel.ActiveSession.CurrentPage.Strokes, tapRect);
                _lassoPoints.Clear();
                if (strokeHits.Count > 0)
                {
                    SetSelectedStrokeIds(strokeHits.Select(s => s.Id));
                }
                else if (BoardImageLayer.HitTest(end) is { } hitImage)
                {
                    SelectImageById(hitImage.Id);
                }
                else
                {
                    ClearSelectionVisual();
                }
            }
            else
            {
                var strokeHits = StrokeTransformService.SelectByLasso(_viewModel.ActiveSession.CurrentPage.Strokes, _lassoPoints);
                _lassoPoints.Clear();
                SetSelectedStrokeIds(strokeHits.Select(s => s.Id));
            }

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

        LaserOverlay.HideHoverDot();
        LaserOverlay.EndActiveTrail();
    }

    private Color GetLaserMediaColor()
    {
        var c = _viewModel.LaserColor;
        return Color.FromRgb(c.R, c.G, c.B);
    }

    private void OnCanvasPreviewStylusUp(object sender, StylusEventArgs e)
    {
        FlushPendingEraserCommit();
    }

    private void BeginTwoFingerPan()
    {
        _suppressCollectedStrokeDuringTwoFingerPan = true;

        if (_isPanning)
        {
            _isPanning = false;
            MainInkCanvas.ReleaseMouseCapture();
        }

        if (_isDrawingShape)
        {
            _isDrawingShape = false;
            _latestPreviewStrokes = null;
            ShapePreviewInkCanvas.Strokes.Clear();
            CircleCenterIndicator.Visibility = Visibility.Collapsed;
            MainInkCanvas.ReleaseMouseCapture();
        }

        if (_isLassoSelecting)
        {
            _isLassoSelecting = false;
            _lassoPoints.Clear();
            LassoSelectionFill.Visibility = Visibility.Collapsed;
            LassoSelectionPath.Visibility = Visibility.Collapsed;
            SelectionHighlightInkCanvas.Strokes.Clear();
            MainInkCanvas.ReleaseMouseCapture();
        }

        if (LaserOverlay.HasActiveTrail)
        {
            LaserOverlay.EndActiveTrail();
            MainInkCanvas.ReleaseMouseCapture();
        }

        MainInkCanvas.EditingMode = InkCanvasEditingMode.None;
    }

    private void ResetTwoFingerPan(bool restoreEditingMode)
    {
        bool wasActive = _twoFingerPanTracker.Reset();
        bool wasSuppressing = _suppressCollectedStrokeDuringTwoFingerPan;
        _suppressCollectedStrokeDuringTwoFingerPan = false;
        if (restoreEditingMode && (wasActive || wasSuppressing))
        {
            ApplyEditingModeAndStyle();
        }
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
            ResetTwoFingerPan(restoreEditingMode: false);
            _isPalmEraseOverride = true;
            _activePalmTouchId = e.TouchDevice.Id;
            double diameter = Math.Clamp(Math.Max(touchPoint.Size.Width, touchPoint.Size.Height), 36.0, 140.0);
            MainInkCanvas.EraserShape = new EllipseStylusShape(diameter, diameter);
            MainInkCanvas.EditingMode = InkCanvasEditingMode.EraseByPoint;
            UpdateEraserCirclePosition(touchPoint.Position, diameter);
            return;
        }

        bool canStartTwoFingerPan =
            _viewModel.IsWhiteboardMode &&
            _viewModel.TwoFingerPanEnabled &&
            !_viewModel.IsClickThroughActive &&
            !_isPalmEraseOverride;

        var panUpdate = _twoFingerPanTracker.OnTouchDown(
            e.TouchDevice.Id,
            e.GetTouchPoint(RootCanvasHost).Position,
            canStartTwoFingerPan);

        if (panUpdate.Kind == TwoFingerPanKind.Started)
        {
            BeginTwoFingerPan();
            e.Handled = true;
            return;
        }

        if (panUpdate.IsBlockingSingleTouch)
        {
            e.Handled = true;
        }
    }

    private void OnCanvasPreviewTouchMove(object sender, TouchEventArgs e)
    {
        if (_twoFingerPanTracker.IsPanningOrCoolingDown)
        {
            var panUpdate = _twoFingerPanTracker.OnTouchMove(
                e.TouchDevice.Id,
                e.GetTouchPoint(RootCanvasHost).Position);

            if (panUpdate.Kind == TwoFingerPanKind.Active)
            {
                ViewportTranslateTransform.X += panUpdate.DeltaX;
                ViewportTranslateTransform.Y += panUpdate.DeltaY;
            }

            e.Handled = true;
            return;
        }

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
            return;
        }

        // Keep first-finger position fresh in host coordinates so adding a second finger starts smoothly without jumping.
        _ = _twoFingerPanTracker.OnTouchMove(e.TouchDevice.Id, e.GetTouchPoint(RootCanvasHost).Position);
    }

    private void OnCanvasPreviewTouchUp(object sender, TouchEventArgs e)
    {
        var panUpdate = _twoFingerPanTracker.OnTouchUp(e.TouchDevice.Id);
        if (panUpdate.Kind == TwoFingerPanKind.Ended)
        {
            _suppressCollectedStrokeDuringTwoFingerPan = false;
            ApplyEditingModeAndStyle();
            e.Handled = true;
            return;
        }

        if (panUpdate.IsBlockingSingleTouch)
        {
            e.Handled = true;
            return;
        }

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

    private static bool IsTinyLassoTap(IReadOnlyList<StrokePoint> points)
    {
        if (points.Count == 0)
        {
            return true;
        }

        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        foreach (var p in points)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }

        return (maxX - minX) < 8.0 && (maxY - minY) < 8.0;
    }

    private void SetSelectedStrokeIds(IEnumerable<Guid> ids)
    {
        _selectedImageId = null;
        _selectedStrokeIds.Clear();
        foreach (var id in ids)
        {
            _selectedStrokeIds.Add(id);
        }

        RefreshSelectionVisualFromSession();
    }

    private void SelectImageById(Guid imageId)
    {
        _selectedStrokeIds.Clear();
        SelectionHighlightInkCanvas.Strokes.Clear();
        _selectedImageId = imageId;
        RefreshSelectionVisualFromSession();
    }

    private void ClearSelectionVisual()
    {
        _selectedStrokeIds.Clear();
        _selectedImageId = null;
        _originalSelectedImage = null;
        SelectionHighlightInkCanvas.Strokes.Clear();
        SelectionFrameRotateTransform.Angle = 0;
        SelectionFrameHost.Visibility = Visibility.Collapsed;
        SelectionActionBar.Visibility = Visibility.Collapsed;
        RotationAngleBadge.Visibility = Visibility.Collapsed;
        SetStrokeOnlyActionButtonsVisibility(Visibility.Visible);
    }

    private void SetStrokeOnlyActionButtonsVisibility(Visibility visibility)
    {
        SelectionFlipHButton.Visibility = visibility;
        SelectionFlipVButton.Visibility = visibility;
        SelectionDuplicateButton.Visibility = visibility;
        SelectionSaveStampButton.Visibility = visibility;
        SelectionDeleteButton.Visibility = Visibility.Visible;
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

    private BoardImageItem? GetCurrentlySelectedImage()
    {
        if (_selectedImageId is not { } imageId)
        {
            return null;
        }

        foreach (var image in _viewModel.ActiveSession.CurrentPage.Images)
        {
            if (image.Id == imageId)
            {
                return image;
            }
        }

        return null;
    }

    private void PositionSelectionFrame(StrokeBounds bounds)
    {
        const double pad = 10.0;
        double width = Math.Max(28.0, bounds.Width + pad * 2);
        double height = Math.Max(28.0, bounds.Height + pad * 2);
        double left = bounds.CenterX - width * 0.5;
        double top = bounds.CenterY - height * 0.5;

        PositionSelectionFrameFromAabb(left, top, width, height, left, top, top + height);
    }

    private void PositionSelectionFrameForRotatedImage(
        double centerX,
        double centerY,
        double width,
        double height,
        double rotationDegrees)
    {
        double frameLeft = centerX - width * 0.5;
        double frameTop = centerY - height * 0.5;

        double rad = rotationDegrees * Math.PI / 180.0;
        double cos = Math.Abs(Math.Cos(rad));
        double sin = Math.Abs(Math.Sin(rad));
        double halfW = width * 0.5 * cos + height * 0.5 * sin;
        double halfH = width * 0.5 * sin + height * 0.5 * cos;

        double aabbLeft = centerX - halfW;
        double aabbTop = centerY - halfH;
        double aabbBottom = centerY + halfH;

        PositionSelectionFrameFromAabb(frameLeft, frameTop, width, height, aabbLeft, aabbTop, aabbBottom);
    }

    private void PositionSelectionFrameFromAabb(
        double frameLeft,
        double frameTop,
        double frameWidth,
        double frameHeight,
        double aabbLeft,
        double aabbTop,
        double aabbBottom)
    {
        Canvas.SetLeft(SelectionFrameHost, frameLeft);
        Canvas.SetTop(SelectionFrameHost, frameTop);
        SelectionFrameHost.Width = frameWidth;
        SelectionFrameHost.Height = frameHeight;

        // Flip rotation handle below the selection if too close to the top edge
        bool flipHandleBottom = aabbTop < 54.0;
        if (flipHandleBottom)
        {
            RotationHandleContainer.VerticalAlignment = VerticalAlignment.Bottom;
            RotationHandleContainer.Margin = new Thickness(0, 0, 0, -46);
            RotationHandleStem.VerticalAlignment = VerticalAlignment.Top;
            RotationHandleStem.Margin = new Thickness(0, -20, 0, 0);
        }
        else
        {
            RotationHandleContainer.VerticalAlignment = VerticalAlignment.Top;
            RotationHandleContainer.Margin = new Thickness(0, -46, 0, 0);
            RotationHandleStem.VerticalAlignment = VerticalAlignment.Bottom;
            RotationHandleStem.Margin = new Thickness(0, 0, 0, -20);
        }

        double barLeft = Math.Max(12.0, aabbLeft);
        double barTop = flipHandleBottom ? aabbBottom + 54.0 : aabbBottom + 12.0;
        if (ActualHeight > 200 && barTop + 50.0 > ActualHeight - 90.0)
        {
            barTop = !flipHandleBottom && aabbTop >= 108.0
                ? aabbTop - 96.0
                : Math.Max(12.0, aabbTop - 52.0);
        }

        Canvas.SetLeft(SelectionActionBar, barLeft);
        Canvas.SetTop(SelectionActionBar, barTop);
    }

    private void RefreshSelectionVisualFromSession()
    {
        if (_viewModel.ActiveTool != ToolKind.Select)
        {
            SelectionHighlightInkCanvas.Strokes.Clear();
            SelectionFrameRotateTransform.Angle = 0;
            SelectionFrameHost.Visibility = Visibility.Collapsed;
            SelectionActionBar.Visibility = Visibility.Collapsed;
            RotationAngleBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var selectedStrokes = GetCurrentlySelectedStrokes();
        if (selectedStrokes.Count > 0)
        {
            _selectedImageId = null;
            RenderSelectionHalo(selectedStrokes);

            var bounds = StrokeTransformService.ComputeBounds(selectedStrokes);
            if (bounds.IsEmpty)
            {
                ClearSelectionVisual();
                return;
            }

            SetStrokeOnlyActionButtonsVisibility(Visibility.Visible);
            SelectionFrameRotateTransform.Angle = 0;
            PositionSelectionFrame(bounds);
            SelectionFrameHost.Visibility = Visibility.Visible;
            SelectionActionBar.Visibility = Visibility.Visible;
            return;
        }

        if (_selectedImageId.HasValue)
        {
            var selectedImage = GetCurrentlySelectedImage();
            if (selectedImage is null)
            {
                ClearSelectionVisual();
                return;
            }

            SelectionHighlightInkCanvas.Strokes.Clear();
            SetStrokeOnlyActionButtonsVisibility(Visibility.Collapsed);
            SelectionFrameRotateTransform.Angle = selectedImage.RotationDegrees;
            PositionSelectionFrameForRotatedImage(
                selectedImage.CenterX,
                selectedImage.CenterY,
                selectedImage.Width,
                selectedImage.Height,
                selectedImage.RotationDegrees);
            SelectionFrameHost.Visibility = Visibility.Visible;
            SelectionActionBar.Visibility = Visibility.Visible;
            return;
        }

        SelectionHighlightInkCanvas.Strokes.Clear();
        SelectionFrameRotateTransform.Angle = 0;
        SelectionFrameHost.Visibility = Visibility.Collapsed;
        SelectionActionBar.Visibility = Visibility.Collapsed;
        RotationAngleBadge.Visibility = Visibility.Collapsed;
    }

    private void OnSelectionFrameMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (GetCurrentlySelectedImage() is { } selectedImage)
        {
            _isDraggingSelection = true;
            _selectionDragStart = e.GetPosition(MainInkCanvas);
            _originalSelectedImage = selectedImage;
            _currentImageCenterX = selectedImage.CenterX;
            _currentImageCenterY = selectedImage.CenterY;
            _currentImageWidth = selectedImage.Width;
            _currentImageHeight = selectedImage.Height;
            SelectionActionBar.Visibility = Visibility.Collapsed;
            SelectionFrameBorder.CaptureMouse();
            e.Handled = true;
            return;
        }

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
        SelectionActionBar.Visibility = Visibility.Collapsed;
        SelectionFrameBorder.CaptureMouse();
        e.Handled = true;
    }

    private void OnSelectionFrameMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingSelection)
        {
            return;
        }

        if (_originalSelectedImage is not null)
        {
            var curImagePt = e.GetPosition(MainInkCanvas);
            double imageDx = curImagePt.X - _selectionDragStart.X;
            double imageDy = curImagePt.Y - _selectionDragStart.Y;
            _currentImageCenterX = _originalSelectedImage.CenterX + imageDx;
            _currentImageCenterY = _originalSelectedImage.CenterY + imageDy;

            BoardImageLayer.PreviewImageTransform(
                _originalSelectedImage.Id,
                _currentImageCenterX,
                _currentImageCenterY,
                _originalSelectedImage.Width,
                _originalSelectedImage.Height,
                _originalSelectedImage.RotationDegrees);

            SelectionFrameRotateTransform.Angle = _originalSelectedImage.RotationDegrees;
            PositionSelectionFrameForRotatedImage(
                _currentImageCenterX,
                _currentImageCenterY,
                _originalSelectedImage.Width,
                _originalSelectedImage.Height,
                _originalSelectedImage.RotationDegrees);
            e.Handled = true;
            return;
        }

        if (_selectionOriginalPageStrokes is null || _selectionOriginalSelected is null)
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
        if (!_isDraggingSelection)
        {
            return;
        }

        if (_originalSelectedImage is not null)
        {
            _isDraggingSelection = false;
            SelectionFrameBorder.ReleaseMouseCapture();

            var curImagePt = e.GetPosition(MainInkCanvas);
            double imageDx = curImagePt.X - _selectionDragStart.X;
            double imageDy = curImagePt.Y - _selectionDragStart.Y;
            var orig = _originalSelectedImage;
            _originalSelectedImage = null;

            if (Math.Abs(imageDx) > 0.5 || Math.Abs(imageDy) > 0.5)
            {
                _viewModel.ActiveSession.UpdateImageTransform(
                    orig.Id,
                    orig.CenterX + imageDx,
                    orig.CenterY + imageDy,
                    orig.Width,
                    orig.Height,
                    orig.RotationDegrees,
                    "移动图片");
            }
            else
            {
                RefreshSelectionVisualFromSession();
            }

            e.Handled = true;
            return;
        }

        if (_selectionOriginalPageStrokes is null || _selectionOriginalSelected is null)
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
        else
        {
            RefreshSelectionVisualFromSession();
        }

        _selectionOriginalPageStrokes = null;
        _selectionOriginalSelected = null;
        e.Handled = true;
    }

    private void OnResizeHandleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string handle })
        {
            return;
        }

        if (GetCurrentlySelectedImage() is { } selectedImage)
        {
            _activeResizeHandle = handle;
            _selectionDragStart = e.GetPosition(MainInkCanvas);
            _originalSelectedImage = selectedImage;
            _currentImageCenterX = selectedImage.CenterX;
            _currentImageCenterY = selectedImage.CenterY;
            _currentImageWidth = selectedImage.Width;
            _currentImageHeight = selectedImage.Height;
            SelectionActionBar.Visibility = Visibility.Collapsed;
            ((FrameworkElement)sender).CaptureMouse();
            e.Handled = true;
            return;
        }

        var selected = GetCurrentlySelectedStrokes();
        if (selected.Count == 0)
        {
            return;
        }

        _activeResizeHandle = handle;
        _selectionDragStart = e.GetPosition(MainInkCanvas);
        _selectionOriginalPageStrokes = _viewModel.ActiveSession.CurrentPage.Strokes.ToList();
        _selectionOriginalSelected = selected;
        _selectionOriginalBounds = StrokeTransformService.ComputeBounds(selected);
        SelectionActionBar.Visibility = Visibility.Collapsed;
        ((FrameworkElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void OnResizeHandleMouseMove(object sender, MouseEventArgs e)
    {
        if (_activeResizeHandle is null)
        {
            return;
        }

        if (_originalSelectedImage is not null)
        {
            var (newCx, newCy, newW, newH) = BoardImageLayerControl.ComputeRotatedResize(
                _originalSelectedImage,
                e.GetPosition(MainInkCanvas),
                _activeResizeHandle);

            _currentImageCenterX = newCx;
            _currentImageCenterY = newCy;
            _currentImageWidth = newW;
            _currentImageHeight = newH;

            BoardImageLayer.PreviewImageTransform(
                _originalSelectedImage.Id,
                newCx,
                newCy,
                newW,
                newH,
                _originalSelectedImage.RotationDegrees);

            SelectionFrameRotateTransform.Angle = _originalSelectedImage.RotationDegrees;
            PositionSelectionFrameForRotatedImage(
                newCx,
                newCy,
                newW,
                newH,
                _originalSelectedImage.RotationDegrees);
            e.Handled = true;
            return;
        }

        if (_selectionOriginalSelected is null)
        {
            return;
        }

        var scaled = ComputeScaledSelection(e.GetPosition(MainInkCanvas), _activeResizeHandle);
        PreviewTransformedSelection(scaled);
        e.Handled = true;
    }

    private void OnResizeHandleMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_activeResizeHandle is null)
        {
            return;
        }

        string handle = _activeResizeHandle;
        _activeResizeHandle = null;
        ((FrameworkElement)sender).ReleaseMouseCapture();

        if (_originalSelectedImage is not null)
        {
            var orig = _originalSelectedImage;
            _originalSelectedImage = null;

            var (newCx, newCy, newW, newH) = BoardImageLayerControl.ComputeRotatedResize(
                orig,
                e.GetPosition(MainInkCanvas),
                handle);

            _viewModel.ActiveSession.UpdateImageTransform(
                orig.Id,
                newCx,
                newCy,
                newW,
                newH,
                orig.RotationDegrees,
                "缩放图片");
            RefreshSelectionVisualFromSession();
            e.Handled = true;
            return;
        }

        if (_selectionOriginalSelected is null)
        {
            return;
        }

        var scaled = ComputeScaledSelection(e.GetPosition(MainInkCanvas), handle);
        CommitSelectionReplacement(scaled, "缩放选中笔迹");
        _selectionOriginalPageStrokes = null;
        _selectionOriginalSelected = null;
        e.Handled = true;
    }

    private void OnRotateHandleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (GetCurrentlySelectedImage() is { } selectedImage)
        {
            _isRotatingSelection = true;
            _originalSelectedImage = selectedImage;
            _rotationCenter = new StrokePoint(selectedImage.CenterX, selectedImage.CenterY);
            _rotationBaseAngle = selectedImage.RotationDegrees;
            _currentRotationAngle = NormalizeAngle(_rotationBaseAngle);

            var imageStartPt = e.GetPosition(MainInkCanvas);
            _rotationStartPointerAngle = Math.Atan2(
                imageStartPt.Y - _rotationCenter.Y,
                imageStartPt.X - _rotationCenter.X) * 180.0 / Math.PI;

            SelectionActionBar.Visibility = Visibility.Collapsed;
            UpdateRotationAngleBadge(imageStartPt, _currentRotationAngle, isSnapped: false);
            RotationAngleBadge.Visibility = Visibility.Visible;

            RotationHandle.CaptureMouse();
            e.Handled = true;
            return;
        }

        var selected = GetCurrentlySelectedStrokes();
        if (selected.Count == 0)
        {
            return;
        }

        var bounds = StrokeTransformService.ComputeBounds(selected);
        if (bounds.IsEmpty)
        {
            return;
        }

        _isRotatingSelection = true;
        _selectionOriginalPageStrokes = _viewModel.ActiveSession.CurrentPage.Strokes.ToList();
        _selectionOriginalSelected = selected;
        _selectionOriginalBounds = bounds;
        _rotationCenter = new StrokePoint(bounds.CenterX, bounds.CenterY);
        _rotationBaseAngle = 0.0;

        var startPt = e.GetPosition(MainInkCanvas);
        _rotationStartPointerAngle = Math.Atan2(startPt.Y - _rotationCenter.Y, startPt.X - _rotationCenter.X) * 180.0 / Math.PI;
        _currentRotationAngle = 0.0;

        SelectionActionBar.Visibility = Visibility.Collapsed;
        UpdateRotationAngleBadge(startPt, 0.0, isSnapped: true);
        RotationAngleBadge.Visibility = Visibility.Visible;

        RotationHandle.CaptureMouse();
        e.Handled = true;
    }

    private void OnRotateHandleMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isRotatingSelection)
        {
            return;
        }

        var cur = e.GetPosition(MainInkCanvas);
        double curPointerAngle = Math.Atan2(cur.Y - _rotationCenter.Y, cur.X - _rotationCenter.X) * 180.0 / Math.PI;
        double rawTotal = _rotationBaseAngle + (curPointerAngle - _rotationStartPointerAngle);

        bool bypassSnap = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        double angle;
        bool isSnapped;
        if (bypassSnap)
        {
            angle = NormalizeAngle(rawTotal);
            isSnapped = false;
        }
        else
        {
            (angle, isSnapped) = StrokeTransformService.SnapRotationAngle(rawTotal, thresholdDegrees: 2.5);
        }

        _currentRotationAngle = angle;

        if (_originalSelectedImage is not null)
        {
            BoardImageLayer.PreviewImageTransform(
                _originalSelectedImage.Id,
                _originalSelectedImage.CenterX,
                _originalSelectedImage.CenterY,
                _originalSelectedImage.Width,
                _originalSelectedImage.Height,
                angle);

            SelectionFrameRotateTransform.Angle = angle;
            UpdateRotationAngleBadge(cur, angle, isSnapped);
            e.Handled = true;
            return;
        }

        if (_selectionOriginalPageStrokes is null || _selectionOriginalSelected is null)
        {
            return;
        }

        var rotated = StrokeTransformService.Rotate(_selectionOriginalSelected, _rotationCenter, angle, preserveIds: true);
        var merged = MergeStrokeReplacements(_selectionOriginalPageStrokes, rotated);
        _isSyncingFromSession = true;
        try
        {
            MainInkCanvas.Strokes = WpfStrokeMapper.ToStrokeCollection(merged);
            RenderSelectionHalo(rotated);
        }
        finally
        {
            _isSyncingFromSession = false;
        }

        // Smoothly spin the dashed frame and handles around the exact selection center
        SelectionFrameRotateTransform.Angle = angle;
        UpdateRotationAngleBadge(cur, angle, isSnapped);
        e.Handled = true;
    }

    private void OnRotateHandleMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isRotatingSelection)
        {
            return;
        }

        _isRotatingSelection = false;
        RotationHandle.ReleaseMouseCapture();
        RotationAngleBadge.Visibility = Visibility.Collapsed;

        if (_originalSelectedImage is not null)
        {
            var orig = _originalSelectedImage;
            _originalSelectedImage = null;

            if (Math.Abs(_currentRotationAngle - orig.RotationDegrees) > 0.2)
            {
                _viewModel.ActiveSession.UpdateImageTransform(
                    orig.Id,
                    orig.CenterX,
                    orig.CenterY,
                    orig.Width,
                    orig.Height,
                    _currentRotationAngle,
                    $"旋转图片 ({Math.Round(_currentRotationAngle)}°)");
            }

            RefreshSelectionVisualFromSession();
            e.Handled = true;
            return;
        }

        if (_selectionOriginalPageStrokes is null || _selectionOriginalSelected is null)
        {
            return;
        }

        SelectionFrameRotateTransform.Angle = 0;

        if (Math.Abs(_currentRotationAngle) > 0.2)
        {
            var rotated = StrokeTransformService.Rotate(
                _selectionOriginalSelected,
                _rotationCenter,
                _currentRotationAngle,
                preserveIds: true);
            CommitSelectionReplacement(rotated, $"旋转笔迹 ({Math.Round(_currentRotationAngle)}°)");
        }
        else
        {
            RefreshSelectionVisualFromSession();
        }

        _selectionOriginalPageStrokes = null;
        _selectionOriginalSelected = null;
        e.Handled = true;
    }

    private void UpdateRotationAngleBadge(Point pointerPos, double angleDegrees, bool isSnapped)
    {
        int rounded = (int)Math.Round(angleDegrees);
        if (rounded == -180) rounded = 180;
        RotationAngleText.Text = $"{rounded}°";
        RotationAngleText.Foreground = isSnapped ? SnappedAngleBrush : Brushes.White;
        RotationAngleBadge.BorderBrush = isSnapped ? SnappedAngleBrush : FreeAngleBorderBrush;

        double left = pointerPos.X + 20.0;
        double top = pointerPos.Y - 14.0;
        if (ActualWidth > 100)
        {
            left = Math.Clamp(left, 8.0, ActualWidth - 68.0);
        }

        if (ActualHeight > 100)
        {
            top = Math.Clamp(top, 8.0, ActualHeight - 40.0);
        }

        Canvas.SetLeft(RotationAngleBadge, left);
        Canvas.SetTop(RotationAngleBadge, top);
    }

    private static double NormalizeAngle(double degrees)
    {
        double normalized = degrees % 360.0;
        if (normalized > 180.0) normalized -= 360.0;
        if (normalized <= -180.0) normalized += 360.0;
        return normalized;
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
            PositionSelectionFrame(b);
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

    private async void OnSelectionSaveStampClick(object sender, RoutedEventArgs e)
    {
        var selected = GetCurrentlySelectedStrokes();
        if (selected.Count == 0) return;

        var defaultIndex = _stampGalleryViewModel is not null
            ? _stampGalleryViewModel.Items.Count + 1
            : _viewModel.CustomStamps.Count + 1;

        var dialog = new StampNameDialog($"物理图案 {defaultIndex}")
        {
            Owner = this
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        if (_stampGalleryViewModel is null)
        {
            _viewModel.SaveCustomStamp(dialog.StampName, selected);
            return;
        }

        try
        {
            _viewModel.StatusMessage = $"正在保存图案：{dialog.StampName}...";
            var result = await _stampGalleryViewModel.SaveStampAsync(dialog.StampName, selected);
            _viewModel.ReloadStamps();
            _viewModel.StatusMessage = result.Status switch
            {
                SyncOperationStatus.Succeeded => $"已保存并同步图案：{dialog.StampName}",
                SyncOperationStatus.LocalOnly => result.Message,
                SyncOperationStatus.PendingSaved => $"已保存到本机（待同步）：{result.Message}",
                SyncOperationStatus.Conflict => $"图案保存存在冲突：{result.Message}",
                _ => result.Message
            };
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"保存图案失败：{ex.Message}";
        }
    }

    private void OnSelectionDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_selectedImageId is { } imageId)
        {
            ClearSelectionVisual();
            _viewModel.ActiveSession.RemoveImage(imageId, "删除选中图片");
            return;
        }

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
            var prevLaserVis = LaserOverlay.Visibility;
            SelectionFrameHost.Visibility = Visibility.Collapsed;
            SelectionActionBar.Visibility = Visibility.Collapsed;
            SelectionHighlightInkCanvas.Visibility = Visibility.Collapsed;
            LaserOverlay.Visibility = Visibility.Collapsed;

            double scale = _viewModel.SelectedDisplay?.Info.SafeScaleFactor ?? 1.0;
            _pngExportService.ExportElementToPng(RootCanvasHost, path, scale);

            SelectionFrameHost.Visibility = prevFrameVis;
            SelectionActionBar.Visibility = prevBarVis;
            SelectionHighlightInkCanvas.Visibility = prevHaloVis;
            LaserOverlay.Visibility = prevLaserVis;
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
            if (_selectedStrokeIds.Count > 0 || _selectedImageId.HasValue)
            {
                ClearSelectionVisual();
            }
            else
            {
                _viewModel.SelectPointerCommand.Execute(null);
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Delete && (_selectedStrokeIds.Count > 0 || _selectedImageId.HasValue))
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
        if (_pointerPenHotkeyRegistered && _hwnd != nint.Zero)
        {
            _globalHotkeyService?.Unregister(_hwnd, GlobalHotkeyConstants.TogglePointerPenId);
            _pointerPenHotkeyRegistered = false;
        }

        LaserOverlay.ClearAll();
        _hwndSource?.RemoveHook(WndProc);
        _viewModel.ActiveCanvasRefreshRequested -= OnActiveCanvasRefreshRequested;
        _viewModel.PresentationPageChanging -= OnPresentationPageChanging;
        _viewModel.TargetDisplayChanged -= OnTargetDisplayChanged;
        _viewModel.ExportPngRequested -= OnExportPngRequested;
        _viewModel.PlaceStampRequested -= OnPlaceStampRequested;
        _viewModel.ResetViewportRequested -= OnResetViewportRequested;
        _viewModel.BoardImageSelectedRequested -= OnBoardImageSelectedRequested;
        if (ReferenceEquals(_viewModel.ViewportInfoProvider?.Target, this))
        {
            _viewModel.ViewportInfoProvider = null;
        }
    }
}
