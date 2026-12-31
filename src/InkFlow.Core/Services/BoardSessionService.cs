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
        foreach (var id in targetIds)
        {
            if (CurrentPage.ContainsStroke(id))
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

    public void UpdateStrokes(IReadOnlyList<StrokeData> updatedStrokes, string description = "Edit strokes")
    {
        ArgumentNullException.ThrowIfNull(updatedStrokes);
        if (updatedStrokes.Count == 0)
        {
            return;
        }

        var hasMatch = false;
        foreach (var stroke in updatedStrokes)
        {
            ArgumentNullException.ThrowIfNull(stroke);
            if (CurrentPage.ContainsStroke(stroke.Id))
            {
                hasMatch = true;
                break;
            }
        }

        if (!hasMatch)
        {
            return;
        }

        var command = new UpdateStrokesCommand(CurrentPage, updatedStrokes, description);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    public void ApplyStrokeDelta(
        IReadOnlyCollection<Guid> removedStrokeIds,
        IReadOnlyList<StrokeData> addedStrokes,
        string description = "Edit strokes")
    {
        ArgumentNullException.ThrowIfNull(removedStrokeIds);
        ArgumentNullException.ThrowIfNull(addedStrokes);

        var hasRemoved = false;
        foreach (var id in removedStrokeIds)
        {
            if (CurrentPage.ContainsStroke(id))
            {
                hasRemoved = true;
                break;
            }
        }

        var hasAdded = false;
        foreach (var stroke in addedStrokes)
        {
            ArgumentNullException.ThrowIfNull(stroke);
            if (!CurrentPage.ContainsStroke(stroke.Id) || removedStrokeIds.Contains(stroke.Id))
            {
                hasAdded = true;
                break;
            }
        }

        if (!hasRemoved && !hasAdded)
        {
            return;
        }

        var command = new EditStrokesDeltaCommand(CurrentPage, removedStrokeIds, addedStrokes, description);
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

    public void AddImage(BoardImageItem image, string description = "Add image")
    {
        ArgumentNullException.ThrowIfNull(image);

        if (image.Id == Guid.Empty)
        {
            throw new ArgumentException("Image Id must not be empty.", nameof(image));
        }

        if (string.IsNullOrWhiteSpace(image.MediaType))
        {
            throw new ArgumentException("Image MediaType must not be null or whitespace.", nameof(image));
        }

        if (image.ImageBytes is not { Length: > 0 })
        {
            throw new ArgumentException("ImageBytes must not be empty.", nameof(image));
        }

        ValidateImageTransform(image.CenterX, image.CenterY, image.Width, image.Height, image.RotationDegrees, nameof(image));

        foreach (var existing in CurrentPage.Images)
        {
            if (existing.Id == image.Id)
            {
                return;
            }
        }

        var command = new AddImageCommand(CurrentPage, image, description);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    public void UpdateImageTransform(
        Guid imageId,
        double centerX,
        double centerY,
        double width,
        double height,
        double rotationDegrees,
        string description = "Transform image")
    {
        ValidateImageTransform(centerX, centerY, width, height, rotationDegrees, null);

        BoardImageItem? existing = null;
        foreach (var image in CurrentPage.Images)
        {
            if (image.Id == imageId)
            {
                existing = image;
                break;
            }
        }

        if (existing is null)
        {
            return;
        }

        if (existing.CenterX == centerX &&
            existing.CenterY == centerY &&
            existing.Width == width &&
            existing.Height == height &&
            existing.RotationDegrees == rotationDegrees)
        {
            return;
        }

        var command = new UpdateImageTransformCommand(
            CurrentPage,
            imageId,
            centerX,
            centerY,
            width,
            height,
            rotationDegrees,
            description);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    public void RemoveImage(Guid imageId, string description = "Remove image")
    {
        var exists = false;
        foreach (var image in CurrentPage.Images)
        {
            if (image.Id == imageId)
            {
                exists = true;
                break;
            }
        }

        if (!exists)
        {
            return;
        }

        var command = new RemoveImageCommand(CurrentPage, imageId, description);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    public void ClearCurrentPage()
    {
        if (CurrentPage.Strokes.Count == 0 && CurrentPage.Images.Count == 0)
        {
            return;
        }

        var command = new ClearPageCommand(CurrentPage);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    public void ClearCurrentPageStrokes()
    {
        if (CurrentPage.Strokes.Count == 0)
        {
            return;
        }

        var command = new ClearStrokesCommand(CurrentPage);
        GetCurrentStack().Execute(command);
        TouchAndNotifyContentChanged();
    }

    private static void ValidateImageTransform(
        double centerX,
        double centerY,
        double width,
        double height,
        double rotationDegrees,
        string? paramOverride)
    {
        if (!double.IsFinite(centerX))
        {
            throw new ArgumentOutOfRangeException(paramOverride ?? nameof(centerX), "CenterX must be a finite number.");
        }

        if (!double.IsFinite(centerY))
        {
            throw new ArgumentOutOfRangeException(paramOverride ?? nameof(centerY), "CenterY must be a finite number.");
        }

        if (!double.IsFinite(width) || width <= 0)
        {
            throw new ArgumentOutOfRangeException(paramOverride ?? nameof(width), "Width must be finite and greater than zero.");
        }

        if (!double.IsFinite(height) || height <= 0)
        {
            throw new ArgumentOutOfRangeException(paramOverride ?? nameof(height), "Height must be finite and greater than zero.");
        }

        if (!double.IsFinite(rotationDegrees))
        {
            throw new ArgumentOutOfRangeException(paramOverride ?? nameof(rotationDegrees), "RotationDegrees must be a finite number.");
        }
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
