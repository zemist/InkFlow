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

        foreach (var stroke in _strokes)
        {
            if (!_page.ContainsStroke(stroke.Id))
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

public sealed class UpdateStrokesCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private readonly IReadOnlyList<StrokeData> _requestedUpdates;
    private readonly List<StrokeData> _before = [];
    private readonly List<StrokeData> _after = [];
    private bool _hasCaptured;

    public UpdateStrokesCommand(BoardPage page, IEnumerable<StrokeData> updatedStrokes, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(updatedStrokes);

        var snapshot = new List<StrokeData>();
        foreach (var stroke in updatedStrokes)
        {
            ArgumentNullException.ThrowIfNull(stroke);
            snapshot.Add(stroke);
        }

        _page = page;
        _requestedUpdates = snapshot;
        Description = description ?? "Update strokes";
    }

    public string Description { get; }

    public void Execute()
    {
        if (!_hasCaptured)
        {
            _before.Clear();
            _after.Clear();

            var updatesById = new Dictionary<Guid, StrokeData>(_requestedUpdates.Count);
            foreach (var stroke in _requestedUpdates)
            {
                updatesById[stroke.Id] = stroke;
            }

            foreach (var existing in _page.Strokes)
            {
                if (updatesById.TryGetValue(existing.Id, out var updated))
                {
                    _before.Add(existing);
                    _after.Add(updated);
                }
            }

            _hasCaptured = true;
        }

        foreach (var stroke in _after)
        {
            _page.UpdateStroke(stroke);
        }
    }

    public void Undo()
    {
        foreach (var stroke in _before)
        {
            _page.UpdateStroke(stroke);
        }
    }
}

public sealed class EditStrokesDeltaCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private readonly HashSet<Guid> _removedIds;
    private readonly IReadOnlyList<StrokeData> _addedStrokes;
    private readonly List<(int OriginalIndex, StrokeData Stroke)> _removedEntries = [];
    private readonly List<Guid> _actuallyAddedIds = [];
    private bool _hasCaptured;

    public EditStrokesDeltaCommand(
        BoardPage page,
        IEnumerable<Guid> removedStrokeIds,
        IEnumerable<StrokeData> addedStrokes,
        string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(removedStrokeIds);
        ArgumentNullException.ThrowIfNull(addedStrokes);

        var addedSnapshot = new List<StrokeData>();
        foreach (var stroke in addedStrokes)
        {
            ArgumentNullException.ThrowIfNull(stroke);
            addedSnapshot.Add(stroke);
        }

        _page = page;
        _removedIds = [.. removedStrokeIds];
        _addedStrokes = addedSnapshot;
        Description = description ?? "Edit strokes";
    }

    public string Description { get; }

    public void Execute()
    {
        if (!_hasCaptured)
        {
            _removedEntries.Clear();
            if (_removedIds.Count > 0)
            {
                var strokes = _page.Strokes;
                for (var i = 0; i < strokes.Count; i++)
                {
                    if (_removedIds.Contains(strokes[i].Id))
                    {
                        _removedEntries.Add((i, strokes[i]));
                    }
                }
            }

            _hasCaptured = true;
        }

        for (var i = _removedEntries.Count - 1; i >= 0; i--)
        {
            _page.RemoveStroke(_removedEntries[i].Stroke.Id);
        }

        _actuallyAddedIds.Clear();
        foreach (var stroke in _addedStrokes)
        {
            if (!_page.ContainsStroke(stroke.Id))
            {
                _page.AddStroke(stroke);
                _actuallyAddedIds.Add(stroke.Id);
            }
        }
    }

    public void Undo()
    {
        for (var i = _actuallyAddedIds.Count - 1; i >= 0; i--)
        {
            _page.RemoveStroke(_actuallyAddedIds[i]);
        }

        foreach (var (originalIndex, stroke) in _removedEntries)
        {
            _page.InsertStroke(originalIndex, stroke);
        }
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

public sealed class AddImageCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private readonly BoardImageItem _image;
    private bool _wasAdded;

    public AddImageCommand(BoardPage page, BoardImageItem image, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(image);

        _page = page;
        _image = image;
        Description = description ?? "Add image";
    }

    public string Description { get; }

    public void Execute()
    {
        _wasAdded = false;
        foreach (var existing in _page.Images)
        {
            if (existing.Id == _image.Id)
            {
                return;
            }
        }

        _page.AddImage(_image);
        _wasAdded = true;
    }

    public void Undo()
    {
        if (_wasAdded)
        {
            _page.RemoveImage(_image.Id);
        }
    }
}

public sealed class RemoveImageCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private readonly Guid _imageId;
    private int _originalIndex = -1;
    private BoardImageItem? _removedImage;
    private bool _hasCaptured;

    public RemoveImageCommand(BoardPage page, Guid imageId, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        _page = page;
        _imageId = imageId;
        Description = description ?? "Remove image";
    }

    public string Description { get; }

    public void Execute()
    {
        if (!_hasCaptured)
        {
            var images = _page.Images;
            for (var i = 0; i < images.Count; i++)
            {
                if (images[i].Id == _imageId)
                {
                    _originalIndex = i;
                    _removedImage = images[i];
                    break;
                }
            }

            _hasCaptured = true;
        }

        if (_removedImage is not null)
        {
            _page.RemoveImage(_removedImage.Id);
        }
    }

    public void Undo()
    {
        if (_removedImage is null)
        {
            return;
        }

        foreach (var existing in _page.Images)
        {
            if (existing.Id == _removedImage.Id)
            {
                return;
            }
        }

        var restored = new List<BoardImageItem>(_page.Images.Count + 1);
        restored.AddRange(_page.Images);
        var insertAt = Math.Clamp(_originalIndex, 0, restored.Count);
        restored.Insert(insertAt, _removedImage);
        _page.ReplaceAllImages(restored);
    }
}

public sealed class UpdateImageTransformCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private readonly Guid _imageId;
    private readonly double _centerX;
    private readonly double _centerY;
    private readonly double _width;
    private readonly double _height;
    private readonly double _rotationDegrees;
    private BoardImageItem? _before;
    private BoardImageItem? _after;
    private bool _hasCaptured;

    public UpdateImageTransformCommand(
        BoardPage page,
        Guid imageId,
        double centerX,
        double centerY,
        double width,
        double height,
        double rotationDegrees,
        string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        _page = page;
        _imageId = imageId;
        _centerX = centerX;
        _centerY = centerY;
        _width = width;
        _height = height;
        _rotationDegrees = rotationDegrees;
        Description = description ?? "Transform image";
    }

    public string Description { get; }

    public void Execute()
    {
        if (!_hasCaptured)
        {
            foreach (var image in _page.Images)
            {
                if (image.Id == _imageId)
                {
                    _before = image;
                    _after = image with
                    {
                        CenterX = _centerX,
                        CenterY = _centerY,
                        Width = _width,
                        Height = _height,
                        RotationDegrees = _rotationDegrees
                    };
                    break;
                }
            }

            _hasCaptured = true;
        }

        if (_after is not null)
        {
            _page.UpdateImage(_after);
        }
    }

    public void Undo()
    {
        if (_before is not null)
        {
            _page.UpdateImage(_before);
        }
    }
}

public sealed class ClearPageCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private IReadOnlyList<StrokeData> _previousStrokes;
    private IReadOnlyList<BoardImageItem> _previousImages;
    private bool _hasCapturedPrevious;

    public ClearPageCommand(BoardPage page, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        _page = page;
        _previousStrokes = [.. page.Strokes];
        _previousImages = [.. page.Images];
        Description = description ?? "Clear page";
    }

    public string Description { get; }

    public void Execute()
    {
        if (!_hasCapturedPrevious)
        {
            _previousStrokes = [.. _page.Strokes];
            _previousImages = [.. _page.Images];
            _hasCapturedPrevious = true;
        }

        _page.Clear();
    }

    public void Undo()
    {
        _page.ReplaceAllStrokes(_previousStrokes);
        _page.ReplaceAllImages(_previousImages);
    }
}

public sealed class ClearStrokesCommand : IUndoableCommand
{
    private readonly BoardPage _page;
    private IReadOnlyList<StrokeData> _previousStrokes;
    private bool _hasCapturedPrevious;

    public ClearStrokesCommand(BoardPage page, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        _page = page;
        _previousStrokes = [.. page.Strokes];
        Description = description ?? "Clear strokes";
    }

    public string Description { get; }

    public void Execute()
    {
        if (!_hasCapturedPrevious)
        {
            _previousStrokes = [.. _page.Strokes];
            _hasCapturedPrevious = true;
        }

        _page.ReplaceAllStrokes([]);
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
