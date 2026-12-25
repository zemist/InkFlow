using InkFlow.Core.History;
using InkFlow.Core.Models;

namespace InkFlow.Core.Services;

public sealed class BoardSessionService : IBoardSessionService
{
    private readonly int _undoDepth;
    private readonly Dictionary<Guid, IUndoRedoStack> _stacksByPageId = [];
    private InkDocument _document;

    public BoardSessionService(InkDocument? initialDocument = null, int undoDepth = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(undoDepth);

        _undoDepth = undoDepth;
        _document = initialDocument ?? new InkDocument();
        NormalizeAndInitializeStacks(_document);
    }

    public InkDocument Document => _document;
    public BoardPage CurrentPage => _document.Pages[_document.ActivePageIndex];
    public int CurrentPageIndex => _document.ActivePageIndex;
    public int PageCount => _document.Pages.Count;
    public bool CanUndo => GetCurrentStack().CanUndo;
    public bool CanRedo => GetCurrentStack().CanRedo;

    public event EventHandler? PageContentChanged;
    public event EventHandler? NavigationChanged;

    public void AddStroke(StrokeData stroke)
    {
        ArgumentNullException.ThrowIfNull(stroke);
        AddStrokes([stroke], "Add stroke");
    }

    public void AddStrokes(IReadOnlyList<StrokeData> strokes, string description = "Add strokes")
    {
        ArgumentNullException.ThrowIfNull(strokes);
        if (strokes.Count == 0)
        {
            return;
        }

        var command = new AddStrokesCommand(CurrentPage, strokes, description);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    public void RemoveStrokes(IReadOnlyCollection<Guid> strokeIds, string description = "Remove strokes")
    {
        ArgumentNullException.ThrowIfNull(strokeIds);
        if (strokeIds.Count == 0)
        {
            return;
        }

        var targetIds = strokeIds as IReadOnlySet<Guid> ?? new HashSet<Guid>(strokeIds);
        var hasMatch = false;
        foreach (var stroke in CurrentPage.Strokes)
        {
            if (targetIds.Contains(stroke.Id))
            {
                hasMatch = true;
                break;
            }
        }

        if (!hasMatch)
        {
            return;
        }

        var command = new RemoveStrokesCommand(CurrentPage, targetIds, description);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    public void ReplaceCurrentPageStrokes(IReadOnlyList<StrokeData> newStrokes, string description = "Edit strokes")
    {
        ArgumentNullException.ThrowIfNull(newStrokes);

        var command = new ReplacePageStrokesCommand(CurrentPage, newStrokes, description);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    public void ClearCurrentPage()
    {
        if (CurrentPage.Strokes.Count == 0)
        {
            return;
        }

        var command = new ClearPageCommand(CurrentPage);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    public void SetCurrentPageBackground(BoardBackground background)
    {
        if (CurrentPage.Background == background)
        {
            return;
        }

        var command = new ChangeBackgroundCommand(CurrentPage, background);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    public void SetCurrentPagePaperPattern(BoardPaperPattern pattern)
    {
        if (CurrentPage.PaperPattern == pattern)
        {
            return;
        }

        var command = new ChangePaperPatternCommand(CurrentPage, pattern);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    public BoardPage AddPage(
        BoardBackground background = BoardBackground.White,
        BoardPaperPattern paperPattern = BoardPaperPattern.None)
    {
        var page = new BoardPage(Guid.NewGuid(), background, paperPattern: paperPattern);
        _document.Pages.Add(page);
        _stacksByPageId[page.Id] = new UndoRedoStack(_undoDepth);
        _document.ActivePageIndex = _document.Pages.Count - 1;
        _document.UpdatedAtUtc = DateTimeOffset.UtcNow;

        OnNavigationChanged();
        OnPageContentChanged();
        return page;
    }

    public bool DeletePage(int index)
    {
        if (index < 0 || index >= PageCount)
        {
            return false;
        }

        if (PageCount == 1)
        {
            ClearCurrentPage();
            return true;
        }

        var removed = _document.Pages[index];
        _document.Pages.RemoveAt(index);
        _stacksByPageId.Remove(removed.Id);

        if (_document.ActivePageIndex >= _document.Pages.Count)
        {
            _document.ActivePageIndex = _document.Pages.Count - 1;
        }
        else if (index < _document.ActivePageIndex)
        {
            _document.ActivePageIndex--;
        }

        _document.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OnNavigationChanged();
        OnPageContentChanged();
        return true;
    }

    public bool GoToPage(int index)
    {
        if (index < 0 || index >= PageCount || index == CurrentPageIndex)
        {
            return false;
        }

        _document.ActivePageIndex = index;
        OnNavigationChanged();
        OnPageContentChanged();
        return true;
    }

    public bool NextPage() => GoToPage(CurrentPageIndex + 1);

    public bool PreviousPage() => GoToPage(CurrentPageIndex - 1);

    public bool Undo()
    {
        if (!GetCurrentStack().Undo())
        {
            return false;
        }

        TouchAndNotifyContentChanged();
        return true;
    }

    public bool Redo()
    {
        if (!GetCurrentStack().Redo())
        {
            return false;
        }

        TouchAndNotifyContentChanged();
        return true;
    }

    public void LoadDocument(InkDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        _document = document;
        NormalizeAndInitializeStacks(_document);

        OnNavigationChanged();
        OnPageContentChanged();
    }

    private void NormalizeAndInitializeStacks(InkDocument document)
    {
        _stacksByPageId.Clear();

        if (document.Pages.Count == 0)
        {
            document.Pages.Add(new BoardPage(Guid.NewGuid(), BoardBackground.White));
        }

        document.ActivePageIndex = Math.Clamp(document.ActivePageIndex, 0, document.Pages.Count - 1);

        foreach (var page in document.Pages)
        {
            ArgumentNullException.ThrowIfNull(page);
            _stacksByPageId[page.Id] = new UndoRedoStack(_undoDepth);
        }
    }

    private IUndoRedoStack GetCurrentStack()
    {
        var pageId = CurrentPage.Id;
        if (!_stacksByPageId.TryGetValue(pageId, out var stack))
        {
            stack = new UndoRedoStack(_undoDepth);
            _stacksByPageId[pageId] = stack;
        }

        return stack;
    }

    private void TouchAndNotifyContentChanged()
    {
        _document.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OnPageContentChanged();
    }

    private void OnPageContentChanged() => PageContentChanged?.Invoke(this, EventArgs.Empty);

    private void OnNavigationChanged() => NavigationChanged?.Invoke(this, EventArgs.Empty);
}
