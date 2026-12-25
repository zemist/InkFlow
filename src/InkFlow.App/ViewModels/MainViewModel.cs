using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkFlow.App.Services;
using InkFlow.Core.Models;
using InkFlow.Core.Services;
using InkFlow.Core.Shapes;
using InkFlow.Platform.Displays;

namespace InkFlow.App.ViewModels;

public sealed record ColorPresetItem(string Name, ColorRgba Color, string Hex);

public sealed record ShapeOptionItem(ShapeKind Kind, string Label);

public sealed record DisplayOptionItem(
    DisplayInfo Info,
    int Index,
    string ShortLabel,
    string DetailLabel);

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IBoardSessionService _whiteboardSession;
    private readonly IBoardSessionService _annotationSession;
    private readonly IShapeGeneratorRegistry _shapeRegistry;
    private readonly IDocumentSerializer _documentSerializer;
    private readonly IDisplayService _displayService;
    private readonly IFileDialogService _fileDialogService;

    private string? _lastSavedFilePath;

    public MainViewModel(
        IBoardSessionService whiteboardSession,
        IShapeGeneratorRegistry shapeRegistry,
        IDocumentSerializer documentSerializer,
        IDisplayService displayService,
        IFileDialogService fileDialogService)
    {
        _whiteboardSession = whiteboardSession ?? throw new ArgumentNullException(nameof(whiteboardSession));
        _shapeRegistry = shapeRegistry ?? throw new ArgumentNullException(nameof(shapeRegistry));
        _documentSerializer = documentSerializer ?? throw new ArgumentNullException(nameof(documentSerializer));
        _displayService = displayService ?? throw new ArgumentNullException(nameof(displayService));
        _fileDialogService = fileDialogService ?? throw new ArgumentNullException(nameof(fileDialogService));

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
            new ColorPresetItem("红", ColorRgba.Red, "#DC2626"),
            new ColorPresetItem("黑", ColorRgba.Black, "#141414"),
            new ColorPresetItem("蓝", ColorRgba.Blue, "#2563EB"),
            new ColorPresetItem("绿", ColorRgba.Green, "#16A34A"),
            new ColorPresetItem("白", ColorRgba.White, "#FAFAFA"),
            new ColorPresetItem("黄", ColorRgba.Yellow, "#FACC15"),
            new ColorPresetItem("橙", ColorRgba.Orange, "#EA580C")
        ];

        ShapeOptions =
        [
            new ShapeOptionItem(ShapeKind.Line, "直线 / 横线"),
            new ShapeOptionItem(ShapeKind.DashedLine, "虚线"),
            new ShapeOptionItem(ShapeKind.Arrow, "箭头"),
            new ShapeOptionItem(ShapeKind.Rectangle, "矩形"),
            new ShapeOptionItem(ShapeKind.Ellipse, "椭圆 / 圆")
        ];

        Displays = [];
        RefreshDisplays(preferNonPrimaryOnFirstLoad: false);
        SyncSessionProperties();
    }

    public IReadOnlyList<ColorPresetItem> ColorPresets { get; }
    public IReadOnlyList<ShapeOptionItem> ShapeOptions { get; }
    public ObservableCollection<DisplayOptionItem> Displays { get; }

    public IBoardSessionService ActiveSession =>
        CanvasMode == CanvasMode.Whiteboard ? _whiteboardSession : _annotationSession;

    public IShapeGeneratorRegistry ShapeRegistry => _shapeRegistry;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWhiteboardMode))]
    [NotifyPropertyChangedFor(nameof(IsDesktopAnnotationMode))]
    [NotifyPropertyChangedFor(nameof(IsClickThroughActive))]
    [NotifyPropertyChangedFor(nameof(ActiveBackground))]
    private CanvasMode _canvasMode = CanvasMode.DesktopAnnotation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPointerTool))]
    [NotifyPropertyChangedFor(nameof(IsPenTool))]
    [NotifyPropertyChangedFor(nameof(IsHighlighterTool))]
    [NotifyPropertyChangedFor(nameof(IsEraserTool))]
    [NotifyPropertyChangedFor(nameof(IsShapeTool))]
    [NotifyPropertyChangedFor(nameof(IsClickThroughActive))]
    private ToolKind _activeTool = ToolKind.Pen;

    [ObservableProperty]
    private ShapeKind _activeShapeKind = ShapeKind.Line;

    [ObservableProperty]
    private ColorRgba _penColor = ColorRgba.Red;

    [ObservableProperty]
    private double _penThickness = 4.0;

    [ObservableProperty]
    private double _highlighterThickness = 24.0;

    [ObservableProperty]
    private bool _useStrokeEraser;

    [ObservableProperty]
    private bool _isToolbarCollapsed;

    [ObservableProperty]
    private DisplayOptionItem? _selectedDisplay;

    [ObservableProperty]
    private string _statusMessage = "就绪";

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

    public bool IsWhiteboardMode => CanvasMode == CanvasMode.Whiteboard;
    public bool IsDesktopAnnotationMode => CanvasMode == CanvasMode.DesktopAnnotation;
    public bool IsPointerTool => ActiveTool == ToolKind.Pointer;
    public bool IsPenTool => ActiveTool == ToolKind.Pen;
    public bool IsHighlighterTool => ActiveTool == ToolKind.Highlighter;
    public bool IsEraserTool => ActiveTool is ToolKind.PointEraser or ToolKind.StrokeEraser;
    public bool IsShapeTool => ActiveTool == ToolKind.Shape;
    public bool IsClickThroughActive => CanvasMode == CanvasMode.DesktopAnnotation && ActiveTool == ToolKind.Pointer;

    public BoardBackground ActiveBackground =>
        CanvasMode == CanvasMode.DesktopAnnotation
            ? BoardBackground.Transparent
            : _whiteboardSession.CurrentPage.Background;

    public string CurrentDisplayShortLabel => SelectedDisplay?.ShortLabel ?? "主屏";
    public string PageIndicatorText => $"{CurrentPageNumber} / {PageCount}";

    public event EventHandler? ActiveCanvasRefreshRequested;
    public event EventHandler<DisplayInfo>? TargetDisplayChanged;
    public event EventHandler<string>? ExportPngRequested;
    public event EventHandler? ExitRequested;

    public DrawingStyle GetCurrentDrawingStyle()
    {
        if (ActiveTool == ToolKind.Highlighter)
        {
            var c = PenColor;
            return new DrawingStyle(new ColorRgba(c.R, c.G, c.B, 115), HighlighterThickness, IsHighlighter: true);
        }

        return new DrawingStyle(PenColor, PenThickness, IsHighlighter: false);
    }

    partial void OnCanvasModeChanged(CanvasMode value)
    {
        if (value == CanvasMode.Whiteboard && ActiveTool == ToolKind.Pointer)
        {
            ActiveTool = ToolKind.Pen;
        }

        SyncSessionProperties();
        ActiveCanvasRefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnActiveToolChanged(ToolKind value)
    {
        if (value == ToolKind.Pointer && CanvasMode == CanvasMode.Whiteboard)
        {
            CanvasMode = CanvasMode.DesktopAnnotation;
        }

        ActiveCanvasRefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnPenColorChanged(ColorRgba value)
    {
        if (ActiveTool is ToolKind.Pointer or ToolKind.PointEraser or ToolKind.StrokeEraser)
        {
            ActiveTool = ToolKind.Pen;
        }

        ActiveCanvasRefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnPenThicknessChanged(double value) => ActiveCanvasRefreshRequested?.Invoke(this, EventArgs.Empty);
    partial void OnHighlighterThicknessChanged(double value) => ActiveCanvasRefreshRequested?.Invoke(this, EventArgs.Empty);
    partial void OnUseStrokeEraserChanged(bool value)
    {
        if (IsEraserTool)
        {
            ActiveTool = value ? ToolKind.StrokeEraser : ToolKind.PointEraser;
        }
    }

    partial void OnSelectedDisplayChanged(DisplayOptionItem? value)
    {
        OnPropertyChanged(nameof(CurrentDisplayShortLabel));
        if (value is not null)
        {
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
        if (IsWhiteboardMode)
        {
            SwitchToDesktopAnnotation();
        }
        else
        {
            SwitchToWhiteboard();
        }
    }

    [RelayCommand]
    private void SelectPointer()
    {
        CanvasMode = CanvasMode.DesktopAnnotation;
        ActiveTool = ToolKind.Pointer;
        StatusMessage = "鼠标穿透（可操作桌面/PPT）";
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
    private void SelectEraser()
    {
        ActiveTool = UseStrokeEraser ? ToolKind.StrokeEraser : ToolKind.PointEraser;
        StatusMessage = UseStrokeEraser ? "笔迹橡皮" : "点擦橡皮";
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
        if (background is BoardBackground.Blackboard or BoardBackground.ChalkGreen &&
            PenColor == ColorRgba.Black)
        {
            PenColor = ColorRgba.White;
        }
        else if (background == BoardBackground.White && PenColor == ColorRgba.White)
        {
            PenColor = ColorRgba.Black;
        }

        OnPropertyChanged(nameof(ActiveBackground));
        ActiveCanvasRefreshRequested?.Invoke(this, EventArgs.Empty);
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
        ActiveSession.ClearCurrentPage();
        StatusMessage = "已清屏（可撤销）";
    }

    [RelayCommand]
    private void AddWhiteboardPage()
    {
        if (!IsWhiteboardMode)
        {
            CanvasMode = CanvasMode.Whiteboard;
        }

        var currentBg = _whiteboardSession.CurrentPage.Background;
        var nextBg = currentBg == BoardBackground.Transparent ? BoardBackground.White : currentBg;
        _whiteboardSession.AddPage(nextBg);
        StatusMessage = $"已新建第 {CurrentPageNumber} 页";
    }

    [RelayCommand]
    private void PreviousPage()
    {
        if (IsWhiteboardMode && _whiteboardSession.PreviousPage())
        {
            StatusMessage = $"第 {CurrentPageNumber} / {PageCount} 页";
        }
    }

    [RelayCommand]
    private void NextPage()
    {
        if (IsWhiteboardMode && _whiteboardSession.NextPage())
        {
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
    private void ExitApp()
    {
        ExitRequested?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshDisplays(bool preferNonPrimaryOnFirstLoad)
    {
        var previousId = SelectedDisplay?.Info.Id;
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
        if (!string.IsNullOrWhiteSpace(previousId))
        {
            nextSelection = Displays.FirstOrDefault(x =>
                string.Equals(x.Info.Id, previousId, StringComparison.OrdinalIgnoreCase));
        }

        if (nextSelection is null && preferNonPrimaryOnFirstLoad)
        {
            nextSelection = Displays.FirstOrDefault(x => !x.Info.IsPrimary);
        }

        nextSelection ??= Displays.FirstOrDefault(x => x.Info.IsPrimary) ?? Displays.FirstOrDefault();

        if (nextSelection is not null)
        {
            SelectedDisplay = nextSelection;
            // Force re-attachment even if the same Display Id changed resolution/DPI.
            TargetDisplayChanged?.Invoke(this, nextSelection.Info);
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        SyncSessionProperties();
        if (ReferenceEquals(sender, ActiveSession))
        {
            ActiveCanvasRefreshRequested?.Invoke(this, EventArgs.Empty);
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
        OnPropertyChanged(nameof(ActiveBackground));
    }
}
