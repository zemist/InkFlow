using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkFlow.App.Services;
using InkFlow.Core.Models;
using InkFlow.Core.Preferences;
using InkFlow.Core.Services;
using InkFlow.Core.Shapes;
using InkFlow.Core.Stamps;
using InkFlow.Platform.Displays;

namespace InkFlow.App.ViewModels;

public sealed record ColorPresetItem(string Name, ColorRgba Color, string Hex);

public sealed record ShapeOptionItem(ShapeKind Kind, string Label, string ShortHint, string IconData);

public sealed record DisplayOptionItem(
    DisplayInfo Info,
    int Index,
    string ShortLabel,
    string DetailLabel);

public sealed record PageSummaryItem(
    int Index,
    string Title,
    string Detail,
    bool IsCurrent);

public enum PinnedPanelKind
{
    Pen,
    Highlighter,
    Laser,
    Shape,
    Eraser
}

[Flags]
public enum CanvasRefreshScope
{
    None = 0,
    ToolAndStyle = 1 << 0,
    Background = 1 << 1,
    Viewport = 1 << 2,
    Strokes = 1 << 3,
    Images = 1 << 4,
    Selection = 1 << 5,
    All = ToolAndStyle | Background | Viewport | Strokes | Images | Selection
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IBoardSessionService _whiteboardSession;
    private readonly IBoardSessionService _annotationSession;
    private readonly IShapeGeneratorRegistry _shapeRegistry;
    private readonly IDocumentSerializer _documentSerializer;
    private readonly IDisplayService _displayService;
    private readonly IFileDialogService _fileDialogService;
    private readonly ICustomStampRepository _stampRepository;
    private readonly IUserPreferencesService _preferencesService;

    private string? _lastSavedFilePath;
    private bool _isLoadingPreferences;

    public MainViewModel(
        IBoardSessionService whiteboardSession,
        IShapeGeneratorRegistry shapeRegistry,
        IDocumentSerializer documentSerializer,
        IDisplayService displayService,
        IFileDialogService fileDialogService,
        ICustomStampRepository stampRepository,
        IUserPreferencesService preferencesService)
    {
        _whiteboardSession = whiteboardSession ?? throw new ArgumentNullException(nameof(whiteboardSession));
        _shapeRegistry = shapeRegistry ?? throw new ArgumentNullException(nameof(shapeRegistry));
        _documentSerializer = documentSerializer ?? throw new ArgumentNullException(nameof(documentSerializer));
        _displayService = displayService ?? throw new ArgumentNullException(nameof(displayService));
        _fileDialogService = fileDialogService ?? throw new ArgumentNullException(nameof(fileDialogService));
        _stampRepository = stampRepository ?? throw new ArgumentNullException(nameof(stampRepository));
        _preferencesService = preferencesService ?? throw new ArgumentNullException(nameof(preferencesService));

        var annotationDoc = new InkDocument(
            [new BoardPage(Guid.NewGuid(), BoardBackground.Transparent)],
            activePageIndex: 0);
        _annotationSession = new BoardSessionService(annotationDoc);

        _whiteboardSession.PageContentChanged += OnSessionChanged;
        _whiteboardSession.NavigationChanged += OnSessionChanged;
        _annotationSession.PageContentChanged += OnSessionChanged;
        _annotationSession.NavigationChanged += OnSessionChanged;
        _displayService.DisplaysChanged += OnDisplaysChanged;

        ColorPresets =
        [
            new ColorPresetItem("深黑", ColorRgba.Black, "#141414"),
            new ColorPresetItem("红", ColorRgba.Red, "#DC2626"),
            new ColorPresetItem("蓝", ColorRgba.Blue, "#2563EB"),
            new ColorPresetItem("绿", ColorRgba.Green, "#16A34A"),
            new ColorPresetItem("橙", ColorRgba.Orange, "#EA580C"),
            new ColorPresetItem("黄", ColorRgba.Yellow, "#FACC15"),
            new ColorPresetItem("白", ColorRgba.White, "#FAFAFA")
        ];

        LaserColorPresets =
        [
            new ColorPresetItem("激光红", new ColorRgba(255, 59, 48, 255), "#FF3B30"),
            new ColorPresetItem("激光绿", new ColorRgba(34, 197, 94, 255), "#22C55E"),
            new ColorPresetItem("激光蓝", new ColorRgba(56, 189, 248, 255), "#38BDF8"),
            new ColorPresetItem("激光橙", new ColorRgba(249, 115, 22, 255), "#F97316"),
            new ColorPresetItem("激光紫", new ColorRgba(168, 85, 247, 255), "#A855F7")
        ];

        ShapeOptions =
        [
            new ShapeOptionItem(ShapeKind.Line, "直线", "横线 / 线段", "M3,19 L21,5"),
            new ShapeOptionItem(ShapeKind.DashedLine, "虚线", "法线 / 辅助线", "M3,19 L7,16 M10,13.5 L14,10.5 M17,8 L21,5"),
            new ShapeOptionItem(ShapeKind.Arrow, "箭头", "力的图示 / 光线", "M3,19 L20,6 M14,5 L20,6 L18,12"),
            new ShapeOptionItem(ShapeKind.DashedArrow, "虚箭头", "虚像延长线", "M3,19 L7,16 M10,13.5 L14,10.5 M17,8 L20,6 M14,5 L20,6 L18,12"),
            new ShapeOptionItem(ShapeKind.DoubleArrow, "双箭头", "标注长度距离", "M4,12 L20,12 M8,8 L4,12 L8,16 M16,8 L20,12 L16,16"),
            new ShapeOptionItem(ShapeKind.Rectangle, "矩形", "滑块 / 木块", "M4,6 H20 V18 H4 Z"),
            new ShapeOptionItem(ShapeKind.RightTriangle, "斜面", "直角三角形", "M5,5 V19 H20 Z"),
            new ShapeOptionItem(ShapeKind.CircleFromCenter, "圆", "圆心→圆周（滑轮）", "M12,4 A8,8 0 1 0 12,20 A8,8 0 1 0 12,4 M11.5,11.5 A0.6,0.6 0 1 0 12.5,11.5 A0.6,0.6 0 1 0 11.5,11.5"),
            new ShapeOptionItem(ShapeKind.Ellipse, "椭圆", "自由椭圆", "M12,6 A9,6 0 1 0 12,18 A9,6 0 1 0 12,6"),
            new ShapeOptionItem(ShapeKind.FirstQuadrantAxes, "一象限", "v-t / I-U 图像", "M5,19 H21 M18,16.5 L21,19 L18,21.5 M5,19 V3 M2.5,6 L5,3 L7.5,6"),
            new ShapeOptionItem(ShapeKind.CoordinatePlane, "坐标系", "四象限平面坐标", "M2,12 H22 M19,9.5 L22,12 L19,14.5 M12,22 V2 M9.5,5 L12,2 L14.5,5")
        ];

        Displays = [];
        CustomStamps = [];
        PageSummaries = [];

        LoadPreferences();
        ReloadStamps();
        RefreshDisplays(preferNonPrimaryOnFirstLoad: false);
        SyncSessionProperties();
    }

    public IReadOnlyList<ColorPresetItem> ColorPresets { get; }
    public IReadOnlyList<ColorPresetItem> LaserColorPresets { get; }
    public IReadOnlyList<ShapeOptionItem> ShapeOptions { get; }
    public ObservableCollection<DisplayOptionItem> Displays { get; }
    public ObservableCollection<CustomStamp> CustomStamps { get; }
    public ObservableCollection<PageSummaryItem> PageSummaries { get; }

    public IBoardSessionService ActiveSession =>
        IsWhiteboardMode ? _whiteboardSession : _slideBoard ?? _annotationSession;

    public IShapeGeneratorRegistry ShapeRegistry => _shapeRegistry;
    public ICustomStampRepository StampRepository => _stampRepository;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWhiteboardMode))]
    [NotifyPropertyChangedFor(nameof(IsDesktopAnnotationMode))]
    [NotifyPropertyChangedFor(nameof(IsPresentationCanvas))]
    [NotifyPropertyChangedFor(nameof(IsClickThroughActive))]
    [NotifyPropertyChangedFor(nameof(ActiveBackground))]
    [NotifyPropertyChangedFor(nameof(ActivePaperPattern))]
    private CanvasMode _canvasMode = CanvasMode.DesktopAnnotation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPointerTool))]
    [NotifyPropertyChangedFor(nameof(IsPenTool))]
    [NotifyPropertyChangedFor(nameof(IsHighlighterTool))]
    [NotifyPropertyChangedFor(nameof(IsLaserPointerTool))]
    [NotifyPropertyChangedFor(nameof(IsEraserTool))]
    [NotifyPropertyChangedFor(nameof(IsShapeTool))]
    [NotifyPropertyChangedFor(nameof(IsSelectTool))]
    [NotifyPropertyChangedFor(nameof(IsPanTool))]
    [NotifyPropertyChangedFor(nameof(IsClickThroughActive))]
    private ToolKind _activeTool = ToolKind.Pointer;

    [ObservableProperty]
    private ShapeKind _activeShapeKind = ShapeKind.Line;

    [ObservableProperty]
    private bool _shapeAlignmentEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WhiteboardGestureSummary))]
    private bool _twoFingerPanEnabled = true;

    [ObservableProperty]
    private bool _showPanToolbarButton = true;

    [ObservableProperty]
    private ColorRgba _penColor = ColorRgba.Black;

    [ObservableProperty]
    private double _penThickness = 4.0;

    [ObservableProperty]
    private double _highlighterThickness = 24.0;

    [ObservableProperty]
    private ColorRgba _laserColor = new(255, 59, 48, 255);

    [ObservableProperty]
    private double _laserHoldSeconds = 1.2;

    [ObservableProperty]
    private double _laserThickness = 9.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EraserModeLabel))]
    private bool _useStrokeEraser;

    [ObservableProperty]
    private double _eraserDiameterDip = 36.0;

    [ObservableProperty]
    private bool _isToolbarCollapsed;

    [ObservableProperty]
    private double _viewportZoom = 1.0;

    [ObservableProperty]
    private DisplayOptionItem? _selectedDisplay;

    [ObservableProperty]
    private string _statusMessage = "鼠标穿透（可操作桌面/PPT）";

    [ObservableProperty]
    private int _currentPageNumber = 1;

    [ObservableProperty]
    private int _pageCount = 1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    private bool _canUndo;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RedoCommand))]
    private bool _canRedo;

    [ObservableProperty]
    private string _cloudConnectionStatus = "未连接";

    public bool IsWhiteboardMode => CanvasMode == CanvasMode.Whiteboard;
    public bool IsDesktopAnnotationMode => CanvasMode == CanvasMode.DesktopAnnotation;
    public bool IsPointerTool => ActiveTool == ToolKind.Pointer;
    public bool IsPenTool => ActiveTool == ToolKind.Pen;
    public bool IsHighlighterTool => ActiveTool == ToolKind.Highlighter;
    public bool IsLaserPointerTool => ActiveTool == ToolKind.LaserPointer;
    public bool IsEraserTool => ActiveTool is ToolKind.PointEraser or ToolKind.StrokeEraser;
    public bool IsShapeTool => ActiveTool == ToolKind.Shape;
    public bool IsSelectTool => ActiveTool == ToolKind.Select;
    public bool IsPanTool => ActiveTool == ToolKind.Pan;
    public bool IsClickThroughActive => CanvasMode == CanvasMode.DesktopAnnotation && ActiveTool == ToolKind.Pointer;

    public BoardBackground ActiveBackground =>
        CanvasMode == CanvasMode.DesktopAnnotation
            ? BoardBackground.Transparent
            : _whiteboardSession.CurrentPage.Background;

    public BoardPaperPattern ActivePaperPattern =>
        CanvasMode == CanvasMode.DesktopAnnotation
            ? BoardPaperPattern.None
            : _whiteboardSession.CurrentPage.PaperPattern;

    public string CurrentDisplayShortLabel => SelectedDisplay?.ShortLabel ?? "主屏";
    public string WhiteboardGestureSummary => TwoFingerPanEnabled ? "双指开" : "双指关";
    public string PageIndicatorText => $"{CurrentPageNumber} / {PageCount}";
    public string ZoomLabel => $"{Math.Round(ViewportZoom * 100)}%";
    public string EraserModeLabel => UseStrokeEraser ? "笔迹擦" : "范围擦";

    public event EventHandler<CanvasRefreshScope>? ActiveCanvasRefreshRequested;
    public event EventHandler<DisplayInfo>? TargetDisplayChanged;
    public event EventHandler<string>? ExportPngRequested;
    public event EventHandler<PinnedPanelKind>? TogglePinPanelRequested;
    public event EventHandler<CustomStamp>? PlaceStampRequested;
    public event EventHandler? ResetViewportRequested;
    public event EventHandler<bool>? CloudAlbumOpenRequested;
    public event EventHandler<Guid>? BoardImageSelectedRequested;
    public event EventHandler? ExitRequested;

    public Func<(double CenterX, double CenterY, double ViewportWidthDip, double ViewportHeightDip)>? ViewportInfoProvider { get; set; }

    public DrawingStyle GetCurrentDrawingStyle()
    {
        if (ActiveTool == ToolKind.Highlighter)
        {
            var c = PenColor;
            return new DrawingStyle(new ColorRgba(c.R, c.G, c.B, 115), HighlighterThickness, IsHighlighter: true);
        }

        return new DrawingStyle(PenColor, PenThickness, IsHighlighter: false);
    }

    public void ReloadStamps()
    {
        CustomStamps.Clear();
        foreach (var stamp in _stampRepository.ListAll())
        {
            CustomStamps.Add(stamp);
        }
    }

    public CustomStamp SaveCustomStamp(string name, IReadOnlyList<StrokeData> strokes)
    {
        var created = _stampRepository.CreateFromStrokes(name, strokes);
        ReloadStamps();
        StatusMessage = $"已保存图案：{created.Name}";
        return created;
    }

    private void RequestCanvasRefresh(CanvasRefreshScope scope)
    {
        if (scope != CanvasRefreshScope.None)
        {
            ActiveCanvasRefreshRequested?.Invoke(this, scope);
        }
    }

    partial void OnCanvasModeChanged(CanvasMode value)
    {
        if (value == CanvasMode.Whiteboard && ActiveTool == ToolKind.Pointer)
        {
            ActiveTool = ToolKind.Pen;
        }
        else if (value == CanvasMode.DesktopAnnotation && ActiveTool == ToolKind.Pan)
        {
            ActiveTool = ToolKind.Pen;
        }

        SyncSessionProperties();
        RequestCanvasRefresh(CanvasRefreshScope.All);
    }

    partial void OnActiveToolChanged(ToolKind value)
    {
        if (value == ToolKind.Pointer && CanvasMode == CanvasMode.Whiteboard)
        {
            CanvasMode = CanvasMode.DesktopAnnotation;
        }
        else if (value == ToolKind.Pan && CanvasMode == CanvasMode.DesktopAnnotation)
        {
            CanvasMode = CanvasMode.Whiteboard;
        }

        RequestCanvasRefresh(CanvasRefreshScope.ToolAndStyle | CanvasRefreshScope.Background | CanvasRefreshScope.Selection);
    }

    partial void OnPenColorChanged(ColorRgba value)
    {
        if (!_isLoadingPreferences && ActiveTool is ToolKind.Pointer or ToolKind.PointEraser or ToolKind.StrokeEraser or ToolKind.Select or ToolKind.Pan or ToolKind.LaserPointer)
        {
            ActiveTool = ToolKind.Pen;
        }

        SavePreferences();
        RequestCanvasRefresh(CanvasRefreshScope.ToolAndStyle);
    }

    partial void OnLaserColorChanged(ColorRgba value)
    {
        SavePreferences();
        RequestCanvasRefresh(CanvasRefreshScope.ToolAndStyle);
    }

    partial void OnLaserHoldSecondsChanged(double value)
    {
        SavePreferences();
    }

    partial void OnLaserThicknessChanged(double value)
    {
        SavePreferences();
        RequestCanvasRefresh(CanvasRefreshScope.ToolAndStyle);
    }

    partial void OnPenThicknessChanged(double value)
    {
        SavePreferences();
        RequestCanvasRefresh(CanvasRefreshScope.ToolAndStyle);
    }

    partial void OnHighlighterThicknessChanged(double value)
    {
        SavePreferences();
        RequestCanvasRefresh(CanvasRefreshScope.ToolAndStyle);
    }

    partial void OnShapeAlignmentEnabledChanged(bool value)
    {
        SavePreferences();
        StatusMessage = value ? "触摸图形对齐：已开启" : "触摸图形对齐：已关闭";
    }

    partial void OnTwoFingerPanEnabledChanged(bool value)
    {
        SavePreferences();
        StatusMessage = value ? "双指拖动白板：已开启" : "双指拖动白板：已关闭";
        RequestCanvasRefresh(CanvasRefreshScope.ToolAndStyle);
    }

    partial void OnShowPanToolbarButtonChanged(bool value)
    {
        if (!value && ActiveTool == ToolKind.Pan)
        {
            ActiveTool = ToolKind.Pen;
        }

        SavePreferences();
        StatusMessage = value ? "工具栏平移按钮：已显示" : "工具栏平移按钮：已隐藏";
    }

    partial void OnUseStrokeEraserChanged(bool value)
    {
        if (IsEraserTool)
        {
            ActiveTool = value ? ToolKind.StrokeEraser : ToolKind.PointEraser;
        }

        SavePreferences();
        RequestCanvasRefresh(CanvasRefreshScope.ToolAndStyle);
    }

    partial void OnEraserDiameterDipChanged(double value)
    {
        SavePreferences();
        RequestCanvasRefresh(CanvasRefreshScope.ToolAndStyle);
    }

    partial void OnViewportZoomChanged(double value)
    {
        OnPropertyChanged(nameof(ZoomLabel));
        RequestCanvasRefresh(CanvasRefreshScope.Viewport);
    }

    partial void OnSelectedDisplayChanged(DisplayOptionItem? value)
    {
        OnPropertyChanged(nameof(CurrentDisplayShortLabel));
        if (value is not null)
        {
            SavePreferences();
            TargetDisplayChanged?.Invoke(this, value.Info);
            StatusMessage = $"已切换到 {value.ShortLabel}";
        }
    }

    partial void OnCurrentPageNumberChanged(int value) => OnPropertyChanged(nameof(PageIndicatorText));
    partial void OnPageCountChanged(int value) => OnPropertyChanged(nameof(PageIndicatorText));

    [RelayCommand]
    private void SwitchToDesktopAnnotation()
    {
        CanvasMode = CanvasMode.DesktopAnnotation;
        StatusMessage = IsClickThroughActive ? "桌面穿透模式" : "桌面批注模式";
    }

    [RelayCommand]
    private void SwitchToWhiteboard()
    {
        CanvasMode = CanvasMode.Whiteboard;
        if (ActiveTool == ToolKind.Pointer)
        {
            ActiveTool = ToolKind.Pen;
        }

        StatusMessage = $"白板模式（第 {CurrentPageNumber} 页）";
    }

    [RelayCommand]
    private void ToggleCanvasMode()
    {
        if (IsWhiteboardMode) SwitchToDesktopAnnotation();
        else SwitchToWhiteboard();
    }

    [RelayCommand]
    private void SelectPointer()
    {
        CanvasMode = CanvasMode.DesktopAnnotation;
        ActiveTool = ToolKind.Pointer;
        StatusMessage = "鼠标穿透（可操作桌面/PPT）";
    }

    [RelayCommand]
    private void TogglePointerPen()
    {
        if (IsClickThroughActive)
        {
            ActiveTool = ToolKind.Pen;
            StatusMessage = "已切回画笔（Ctrl+Alt+P 切穿透）";
        }
        else
        {
            CanvasMode = CanvasMode.DesktopAnnotation;
            ActiveTool = ToolKind.Pointer;
            StatusMessage = "已切到穿透，可点击视频/课件（Ctrl+Alt+P 回画笔）";
        }
    }

    [RelayCommand]
    private void SelectPen()
    {
        ActiveTool = ToolKind.Pen;
        StatusMessage = "画笔";
    }

    [RelayCommand]
    private void SelectHighlighter()
    {
        ActiveTool = ToolKind.Highlighter;
        StatusMessage = "荧光笔";
    }

    [RelayCommand]
    private void SelectLaserPointer()
    {
        ActiveTool = ToolKind.LaserPointer;
        StatusMessage = "激光笔（划动临时发光指引，松手后自动消失）";
    }

    [RelayCommand]
    private void SelectEraser()
    {
        ActiveTool = UseStrokeEraser ? ToolKind.StrokeEraser : ToolKind.PointEraser;
        StatusMessage = UseStrokeEraser ? "笔迹擦（碰到整笔擦除）" : "范围擦（圆形区域擦除）";
    }

    [RelayCommand]
    private void SelectSelectTool()
    {
        ActiveTool = ToolKind.Select;
        StatusMessage = "选择模式（自由划线圈选笔迹，拖动顶部圆柄可自由旋转）";
    }

    [RelayCommand]
    private void TogglePanTool()
    {
        if (IsPanTool)
        {
            ActiveTool = ToolKind.Pen;
            StatusMessage = "已退出平移，回到画笔";
        }
        else
        {
            CanvasMode = CanvasMode.Whiteboard;
            ActiveTool = ToolKind.Pan;
            StatusMessage = "单指抓手平移模式（拖动画布漫游）";
        }
    }

    [RelayCommand]
    private void ZoomIn()
    {
        ViewportZoom = Math.Clamp(Math.Round((ViewportZoom + 0.15) * 100) / 100.0, 0.5, 3.0);
    }

    [RelayCommand]
    private void ZoomOut()
    {
        ViewportZoom = Math.Clamp(Math.Round((ViewportZoom - 0.15) * 100) / 100.0, 0.5, 3.0);
    }

    [RelayCommand]
    private void ResetViewport()
    {
        ViewportZoom = 1.0;
        ResetViewportRequested?.Invoke(this, EventArgs.Empty);
        StatusMessage = "视图已复位 100%";
    }

    [RelayCommand]
    private void SelectShape(ShapeKind kind)
    {
        ActiveShapeKind = kind;
        ActiveTool = ToolKind.Shape;
        StatusMessage = $"图形：{ShapeOptions.FirstOrDefault(s => s.Kind == kind)?.Label ?? kind.ToString()}";
    }

    [RelayCommand]
    private void SelectColor(ColorRgba color)
    {
        PenColor = color;
    }

    [RelayCommand]
    private void SetWhiteboardBackground(BoardBackground background)
    {
        if (CanvasMode != CanvasMode.Whiteboard)
        {
            CanvasMode = CanvasMode.Whiteboard;
        }

        _whiteboardSession.SetCurrentPageBackground(background);
        SavePreferences();
        OnPropertyChanged(nameof(ActiveBackground));
        RequestCanvasRefresh(CanvasRefreshScope.Background);
    }

    [RelayCommand]
    private void SetWhiteboardPaperPattern(BoardPaperPattern pattern)
    {
        if (CanvasMode != CanvasMode.Whiteboard)
        {
            CanvasMode = CanvasMode.Whiteboard;
        }

        _whiteboardSession.SetCurrentPagePaperPattern(pattern);
        SavePreferences();
        OnPropertyChanged(nameof(ActivePaperPattern));
        RequestCanvasRefresh(CanvasRefreshScope.Background);
    }

    [RelayCommand]
    private void TogglePinPanel(PinnedPanelKind kind)
    {
        TogglePinPanelRequested?.Invoke(this, kind);
    }

    [RelayCommand]
    private void PlaceStamp(CustomStamp? stamp)
    {
        if (stamp is null)
        {
            return;
        }

        PlaceStampRequested?.Invoke(this, stamp);
    }

    [RelayCommand]
    private void DeleteStamp(CustomStamp? stamp)
    {
        if (stamp is null)
        {
            return;
        }

        if (_stampRepository.Delete(stamp.Id))
        {
            ReloadStamps();
            StatusMessage = $"已删除图案：{stamp.Name}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (ActiveSession.Undo())
        {
            StatusMessage = "已撤销";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (ActiveSession.Redo())
        {
            StatusMessage = "已重做";
        }
    }

    [RelayCommand]
    private void ClearPage()
    {
        bool hadStrokes = ActiveSession.CurrentPage.Strokes.Count > 0;
        bool hasImages = ActiveSession.CurrentPage.Images.Count > 0;

        if (!hadStrokes)
        {
            StatusMessage = hasImages
                ? "无笔迹可清（如需删图片，请用「选择」点选图片后删除）"
                : "当前页已经是空的";
            return;
        }

        ActiveSession.ClearCurrentPageStrokes();
        StatusMessage = hasImages
            ? "已清空笔迹（已保留图片，可撤销）"
            : "已清屏（可撤销）";
    }

    [RelayCommand]
    private void AddWhiteboardPage()
    {
        if (!IsWhiteboardMode)
        {
            CanvasMode = CanvasMode.Whiteboard;
        }

        var currentBg = _whiteboardSession.CurrentPage.Background;
        var nextBg = currentBg == BoardBackground.Transparent ? BoardBackground.WarmYellow : currentBg;
        var nextPattern = _whiteboardSession.CurrentPage.PaperPattern;
        _whiteboardSession.AddPage(nextBg, nextPattern);
        ResetViewport();
        StatusMessage = $"已新建第 {CurrentPageNumber} 页";
    }

    [RelayCommand]
    private void GoToPageIndex(int index)
    {
        if (IsWhiteboardMode && _whiteboardSession.GoToPage(index))
        {
            ResetViewport();
            StatusMessage = $"第 {CurrentPageNumber} / {PageCount} 页";
        }
    }

    [RelayCommand]
    private void DeletePageIndex(int index)
    {
        if (IsWhiteboardMode && _whiteboardSession.DeletePage(index))
        {
            StatusMessage = $"已更新页面（当前共 {PageCount} 页）";
        }
    }

    [RelayCommand]
    private void PreviousPage()
    {
        if (IsWhiteboardMode && _whiteboardSession.PreviousPage())
        {
            ResetViewport();
            StatusMessage = $"第 {CurrentPageNumber} / {PageCount} 页";
        }
    }

    [RelayCommand]
    private void NextPage()
    {
        if (IsWhiteboardMode && _whiteboardSession.NextPage())
        {
            ResetViewport();
            StatusMessage = $"第 {CurrentPageNumber} / {PageCount} 页";
        }
    }

    [RelayCommand]
    private void ToggleCollapse()
    {
        IsToolbarCollapsed = !IsToolbarCollapsed;
    }

    [RelayCommand]
    private void SelectDisplay(DisplayOptionItem? display)
    {
        if (display is not null)
        {
            SelectedDisplay = display;
        }
    }

    [RelayCommand]
    public void RefreshDisplaysCommandAction()
    {
        RefreshDisplays(preferNonPrimaryOnFirstLoad: false);
    }

    [RelayCommand]
    private void SaveDocument()
    {
        var defaultName = string.IsNullOrWhiteSpace(_lastSavedFilePath)
            ? $"InkFlow-{DateTime.Now:yyyyMMdd-HHmm}.inkflow.json"
            : Path.GetFileName(_lastSavedFilePath);

        var path = _fileDialogService.ShowSaveDocumentDialog(defaultName);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var json = _documentSerializer.Serialize(_whiteboardSession.Document);
            File.WriteAllText(path, json);
            _lastSavedFilePath = path;
            StatusMessage = $"已保存：{Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"保存失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenDocument()
    {
        var path = _fileDialogService.ShowOpenDocumentDialog();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(path);
            var doc = _documentSerializer.Deserialize(json);
            _whiteboardSession.LoadDocument(doc);
            _lastSavedFilePath = path;
            CanvasMode = CanvasMode.Whiteboard;
            ResetViewport();
            StatusMessage = $"已打开：{Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"打开失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void ExportPng()
    {
        var modeTag = IsWhiteboardMode ? $"Page{CurrentPageNumber}" : "Desktop";
        var path = _fileDialogService.ShowExportPngDialog($"InkFlow-{modeTag}-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        ExportPngRequested?.Invoke(this, path);
    }

    [RelayCommand]
    private void OpenCloudAlbum()
    {
        CloudAlbumOpenRequested?.Invoke(this, false);
    }

    [RelayCommand]
    private void OpenCloudSettings()
    {
        CloudAlbumOpenRequested?.Invoke(this, true);
    }

    public void PrepareWhiteboardForImageInsert(bool insertToNewPage)
    {
        if (CanvasMode != CanvasMode.Whiteboard)
        {
            CanvasMode = CanvasMode.Whiteboard;
        }

        if (insertToNewPage)
        {
            var currentBg = _whiteboardSession.CurrentPage.Background;
            var nextBg = currentBg == BoardBackground.Transparent ? BoardBackground.WarmYellow : currentBg;
            var nextPattern = _whiteboardSession.CurrentPage.PaperPattern;
            _whiteboardSession.AddPage(nextBg, nextPattern);
            ResetViewport();
            StatusMessage = $"已新建第 {CurrentPageNumber} 页";
        }
    }

    public void InsertImageToWhiteboard(BoardImageItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (CanvasMode != CanvasMode.Whiteboard)
        {
            CanvasMode = CanvasMode.Whiteboard;
        }

        _whiteboardSession.AddImage(item, "插入图片");
        ActiveTool = ToolKind.Select;
        BoardImageSelectedRequested?.Invoke(this, item.Id);
        StatusMessage = "已插入图片，可拖动、缩放、旋转或在其上批注";
    }

    [RelayCommand]
    private void ExitApp()
    {
        SavePreferences();
        ExitRequested?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshDisplays(bool preferNonPrimaryOnFirstLoad)
    {
        var preferredId = SelectedDisplay?.Info.Id ?? _preferencesService.Load().LastDisplayId;
        var rawDisplays = _displayService.GetDisplays();

        Displays.Clear();
        for (int i = 0; i < rawDisplays.Count; i++)
        {
            var d = rawDisplays[i];
            var roleTag = d.IsPrimary ? "主屏" : $"副屏 {i + 1}";
            var scalePct = (int)Math.Round(d.SafeScaleFactor * 100);
            var shortLabel = d.IsPrimary ? $"屏幕 {i + 1} (主)" : $"屏幕 {i + 1} (副)";
            var detailLabel = $"{roleTag} · {d.BoundsPx.Width}×{d.BoundsPx.Height} ({scalePct}%)";
            Displays.Add(new DisplayOptionItem(d, i + 1, shortLabel, detailLabel));
        }

        DisplayOptionItem? nextSelection = null;
        if (!string.IsNullOrWhiteSpace(preferredId))
        {
            nextSelection = Displays.FirstOrDefault(x =>
                string.Equals(x.Info.Id, preferredId, StringComparison.OrdinalIgnoreCase));
        }

        if (nextSelection is null && preferNonPrimaryOnFirstLoad)
        {
            nextSelection = Displays.FirstOrDefault(x => !x.Info.IsPrimary);
        }

        nextSelection ??= Displays.FirstOrDefault(x => x.Info.IsPrimary) ?? Displays.FirstOrDefault();

        if (nextSelection is not null)
        {
            SelectedDisplay = nextSelection;
            TargetDisplayChanged?.Invoke(this, nextSelection.Info);
        }
    }

    private void LoadPreferences()
    {
        _isLoadingPreferences = true;
        try
        {
            var prefs = _preferencesService.Load();
            _whiteboardSession.CurrentPage.Background =
                prefs.WhiteboardBackground == BoardBackground.Transparent
                    ? BoardBackground.WarmYellow
                    : prefs.WhiteboardBackground;
            _whiteboardSession.CurrentPage.PaperPattern = prefs.WhiteboardPaperPattern;

            try
            {
                PenColor = ColorRgba.FromHex(prefs.PenColorHex);
            }
            catch
            {
                PenColor = ColorRgba.Black;
            }

            PenThickness = prefs.PenThickness;
            HighlighterThickness = prefs.HighlighterThickness;
            UseStrokeEraser = prefs.UseStrokeEraser;
            EraserDiameterDip = prefs.EraserDiameterDip;
            ShapeAlignmentEnabled = prefs.ShapeAlignmentEnabled;
            try
            {
                LaserColor = ColorRgba.FromHex(prefs.LaserColorHex);
            }
            catch
            {
                LaserColor = new ColorRgba(255, 59, 48, 255);
            }

            LaserHoldSeconds = prefs.LaserHoldSeconds;
            LaserThickness = prefs.LaserThickness;
            TwoFingerPanEnabled = prefs.TwoFingerPanEnabled;
            ShowPanToolbarButton = prefs.ShowPanToolbarButton;
        }
        finally
        {
            _isLoadingPreferences = false;
        }
    }

    private void SavePreferences()
    {
        if (_isLoadingPreferences)
        {
            return;
        }

        try
        {
            var currentPage = _whiteboardSession.CurrentPage;
            _preferencesService.Save(new UserPreferences
            {
                WhiteboardBackground = currentPage.Background == BoardBackground.Transparent
                    ? BoardBackground.WarmYellow
                    : currentPage.Background,
                WhiteboardPaperPattern = currentPage.PaperPattern,
                PenColorHex = PenColor.ToHex(),
                PenThickness = PenThickness,
                HighlighterThickness = HighlighterThickness,
                UseStrokeEraser = UseStrokeEraser,
                EraserDiameterDip = EraserDiameterDip,
                ShapeAlignmentEnabled = ShapeAlignmentEnabled,
                LaserColorHex = LaserColor.ToHex(),
                LaserHoldSeconds = LaserHoldSeconds,
                LaserThickness = LaserThickness,
                TwoFingerPanEnabled = TwoFingerPanEnabled,
                ShowPanToolbarButton = ShowPanToolbarButton,
                LastDisplayId = _beforeShow?.DisplayId ?? SelectedDisplay?.Info.Id
            });
        }
        catch
        {
            // Non-fatal preference save failure.
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        SyncSessionProperties();
        if (ReferenceEquals(sender, ActiveSession))
        {
            RequestCanvasRefresh(
                CanvasRefreshScope.Strokes |
                CanvasRefreshScope.Images |
                CanvasRefreshScope.Background |
                CanvasRefreshScope.Selection);
        }
    }

    private void OnDisplaysChanged(object? sender, EventArgs e)
    {
        RefreshDisplays(preferNonPrimaryOnFirstLoad: false);
    }

    private void SyncSessionProperties()
    {
        var session = ActiveSession;
        CurrentPageNumber = session.CurrentPageIndex + 1;
        PageCount = session.PageCount;
        CanUndo = session.CanUndo;
        CanRedo = session.CanRedo;

        var pages = _whiteboardSession.Document.Pages;
        if (PageSummaries.Count != pages.Count)
        {
            PageSummaries.Clear();
            for (int i = 0; i < pages.Count; i++)
            {
                PageSummaries.Add(BuildPageSummary(pages[i], i));
            }
        }
        else
        {
            for (int i = 0; i < pages.Count; i++)
            {
                var updated = BuildPageSummary(pages[i], i);
                if (PageSummaries[i] != updated)
                {
                    PageSummaries[i] = updated;
                }
            }
        }

        OnPropertyChanged(nameof(ActiveBackground));
        OnPropertyChanged(nameof(ActivePaperPattern));
    }

    private PageSummaryItem BuildPageSummary(BoardPage page, int index)
    {
        var detail = page.Images.Count > 0
            ? $"{page.Strokes.Count} 笔 · {page.Images.Count} 图 · {FormatPatternName(page.PaperPattern)}"
            : $"{page.Strokes.Count} 笔 · {FormatPatternName(page.PaperPattern)}";
        return new PageSummaryItem(
            index,
            $"第 {index + 1} 页",
            detail,
            index == _whiteboardSession.CurrentPageIndex);
    }

    private static string FormatPatternName(BoardPaperPattern pattern) => pattern switch
    {
        BoardPaperPattern.Grid => "方格纸",
        BoardPaperPattern.Ruled => "横线纸",
        BoardPaperPattern.Coordinate => "坐标纸",
        _ => "空白纸"
    };
}
