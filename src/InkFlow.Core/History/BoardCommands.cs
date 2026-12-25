using InkFlow.Core.Models;

namespace InkFlow.Core.History;

public sealed class AddStrokesCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private readonly IReadOnlyList<StrokeData> _strokes;
    private readonly List<Guid> _addedStrokeIds = [];

    public AddStrokesCommand(BoardPage page, IEnumerable<StrokeData> strokes, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(strokes);

        var snapshot = new List<StrokeData>();
        foreach (var stroke in strokes)
        {
            ArgumentNullException.ThrowIfNull(stroke);
            snapshot.Add(stroke);
        }

        _page = page;
        _strokes = snapshot;
        Description = description ?? "Add strokes";
    }

    public string Description { get; }

    public void Execute()
    {
        _addedStrokeIds.Clear();

        var existingIds = new HashSet<Guid>(_page.Strokes.Count);
        foreach (var existing in _page.Strokes)
        {
            existingIds.Add(existing.Id);
        }

        foreach (var stroke in _strokes)
        {
            if (existingIds.Add(stroke.Id))
            {
                _page.AddStroke(stroke);
                _addedStrokeIds.Add(stroke.Id);
            }
        }
    }

    public void Undo()
    {
        for (var i = _addedStrokeIds.Count - 1; i >= 0; i--)
        {
            _page.RemoveStroke(_addedStrokeIds[i]);
        }
    }
}

public sealed class RemoveStrokesCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private readonly HashSet<Guid> _targetIds;
    private readonly List<(int OriginalIndex, StrokeData Stroke)> _removedEntries = [];
    private bool _hasCaptured;

    public RemoveStrokesCommand(BoardPage page, IEnumerable<Guid> strokeIds, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(strokeIds);

        _page = page;
        _targetIds = [.. strokeIds];
        Description = description ?? "Remove strokes";
    }

    public string Description { get; }

    public void Execute()
    {
        if (!_hasCaptured)
        {
            _removedEntries.Clear();
            var strokes = _page.Strokes;
            for (var i = 0; i < strokes.Count; i++)
            {
                var stroke = strokes[i];
                if (_targetIds.Contains(stroke.Id))
                {
                    _removedEntries.Add((i, stroke));
                }
            }

            _hasCaptured = true;
        }

        foreach (var entry in _removedEntries)
        {
            _page.RemoveStroke(entry.Stroke.Id);
        }
    }

    public void Undo()
    {
        if (_removedEntries.Count == 0)
        {
            return;
        }

        var restored = new List<StrokeData>(_page.Strokes.Count + _removedEntries.Count);
        restored.AddRange(_page.Strokes);

        foreach (var (originalIndex, stroke) in _removedEntries)
        {
            var insertAt = Math.Clamp(originalIndex, 0, restored.Count);
            restored.Insert(insertAt, stroke);
        }

        _page.ReplaceAllStrokes(restored);
    }
}

public sealed class ReplacePageStrokesCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private readonly IReadOnlyList<StrokeData> _newStrokes;
    private IReadOnlyList<StrokeData> _previousStrokes;
    private bool _hasCapturedPrevious;

    public ReplacePageStrokesCommand(BoardPage page, IEnumerable<StrokeData> newStrokes, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(newStrokes);

        var snapshot = new List<StrokeData>();
        foreach (var stroke in newStrokes)
        {
            ArgumentNullException.ThrowIfNull(stroke);
            snapshot.Add(stroke);
        }

        _page = page;
        _newStrokes = snapshot;
        _previousStrokes = [.. page.Strokes];
        Description = description ?? "Replace page strokes";
    }

    public string Description { get; }

    public void Execute()
    {
        if (!_hasCapturedPrevious)
        {
            _previousStrokes = [.. _page.Strokes];
            _hasCapturedPrevious = true;
        }

        _page.ReplaceAllStrokes(_newStrokes);
    }

    public void Undo()
    {
        _page.ReplaceAllStrokes(_previousStrokes);
    }
}

public sealed class ClearPageCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private IReadOnlyList<StrokeData> _previousStrokes;
    private bool _hasCapturedPrevious;

    public ClearPageCommand(BoardPage page, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        _page = page;
        _previousStrokes = [.. page.Strokes];
        Description = description ?? "Clear page";
    }

    public string Description { get; }

    public void Execute()
    {
        if (!_hasCapturedPrevious)
        {
            _previousStrokes = [.. _page.Strokes];
            _hasCapturedPrevious = true;
        }

        _page.Clear();
    }

    public void Undo()
    {
        _page.ReplaceAllStrokes(_previousStrokes);
    }
}

public sealed class ChangeBackgroundCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private readonly BoardBackground _newBackground;
    private BoardBackground _previousBackground;
    private bool _hasCapturedPrevious;

    public ChangeBackgroundCommand(BoardPage page, BoardBackground newBackground, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        _page = page;
        _newBackground = newBackground;
        _previousBackground = page.Background;
        Description = description ?? $"Change background to {newBackground}";
    }

    public string Description { get; }

    public void Execute()
    {
        if (!_hasCapturedPrevious)
        {
            _previousBackground = _page.Background;
            _hasCapturedPrevious = true;
        }

        _page.Background = _newBackground;
    }

    public void Undo()
    {
        _page.Background = _previousBackground;
    }
}

public sealed class ChangePaperPatternCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private readonly BoardPaperPattern _newPattern;
    private BoardPaperPattern _previousPattern;
    private bool _hasCapturedPrevious;

    public ChangePaperPatternCommand(BoardPage page, BoardPaperPattern newPattern, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        _page = page;
        _newPattern = newPattern;
        _previousPattern = page.PaperPattern;
        Description = description ?? $"Change paper pattern to {newPattern}";
    }

    public string Description { get; }

    public void Execute()
    {
        if (!_hasCapturedPrevious)
        {
            _previousPattern = _page.PaperPattern;
            _hasCapturedPrevious = true;
        }

        _page.PaperPattern = _newPattern;
    }

    public void Undo()
    {
        _page.PaperPattern = _previousPattern;
    }
}
