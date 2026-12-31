namespace InkFlow.Core.Models;

public sealed record BoardImageItem(
    Guid Id,
    string MediaType,
    byte[] ImageBytes,
    double CenterX,
    double CenterY,
    double Width,
    double Height,
    double RotationDegrees = 0.0);

public sealed class BoardPage
{
    private readonly List<StrokeData> _strokes;
    private readonly Dictionary<Guid, int> _strokeIdCounts;
    private readonly List<BoardImageItem> _images;

    public BoardPage(
        Guid id,
        BoardBackground background = BoardBackground.White,
        IEnumerable<StrokeData>? strokes = null,
        BoardPaperPattern paperPattern = BoardPaperPattern.None,
        IEnumerable<BoardImageItem>? images = null)
    {
        Id = id == Guid.Empty ? Guid.NewGuid() : id;
        Background = background;
        PaperPattern = paperPattern;
        _strokes = strokes is null ? [] : [.. strokes];
        _strokeIdCounts = new Dictionary<Guid, int>(_strokes.Count);
        foreach (var stroke in _strokes)
        {
            IncrementStrokeIdCount(stroke.Id);
        }

        _images = images is null ? [] : [.. images];
    }

    public Guid Id { get; }
    public BoardBackground Background { get; set; }
    public BoardPaperPattern PaperPattern { get; set; }
    public IReadOnlyList<StrokeData> Strokes => _strokes;
    public IReadOnlyList<BoardImageItem> Images => _images;
    public long StrokesVersion { get; private set; }
    public long ImagesVersion { get; private set; }

    public bool ContainsStroke(Guid strokeId) => _strokeIdCounts.ContainsKey(strokeId);

    public void AddStroke(StrokeData stroke)
    {
        ArgumentNullException.ThrowIfNull(stroke);
        _strokes.Add(stroke);
        IncrementStrokeIdCount(stroke.Id);
        StrokesVersion++;
    }

    public void InsertStroke(int index, StrokeData stroke)
    {
        ArgumentNullException.ThrowIfNull(stroke);
        var clamped = Math.Clamp(index, 0, _strokes.Count);
        _strokes.Insert(clamped, stroke);
        IncrementStrokeIdCount(stroke.Id);
        StrokesVersion++;
    }

    public bool RemoveStroke(Guid strokeId)
    {
        if (!_strokeIdCounts.ContainsKey(strokeId))
        {
            return false;
        }

        var idx = _strokes.FindIndex(s => s.Id == strokeId);
        if (idx < 0)
        {
            _strokeIdCounts.Remove(strokeId);
            return false;
        }

        _strokes.RemoveAt(idx);
        DecrementStrokeIdCount(strokeId);
        StrokesVersion++;
        return true;
    }

    public bool UpdateStroke(StrokeData updatedStroke)
    {
        ArgumentNullException.ThrowIfNull(updatedStroke);
        if (!_strokeIdCounts.ContainsKey(updatedStroke.Id))
        {
            return false;
        }

        var idx = _strokes.FindIndex(s => s.Id == updatedStroke.Id);
        if (idx < 0)
        {
            return false;
        }

        _strokes[idx] = updatedStroke;
        StrokesVersion++;
        return true;
    }

    public void ReplaceAllStrokes(IEnumerable<StrokeData> strokes)
    {
        ArgumentNullException.ThrowIfNull(strokes);
        var snapshot = ReferenceEquals(strokes, _strokes) ? [.. _strokes] : new List<StrokeData>(strokes);
        _strokes.Clear();
        _strokeIdCounts.Clear();
        foreach (var stroke in snapshot)
        {
            ArgumentNullException.ThrowIfNull(stroke);
            _strokes.Add(stroke);
            IncrementStrokeIdCount(stroke.Id);
        }

        StrokesVersion++;
    }

    public void AddImage(BoardImageItem image)
    {
        ArgumentNullException.ThrowIfNull(image);
        _images.Add(image);
        ImagesVersion++;
    }

    public bool RemoveImage(Guid imageId)
    {
        var idx = _images.FindIndex(i => i.Id == imageId);
        if (idx < 0)
        {
            return false;
        }

        _images.RemoveAt(idx);
        ImagesVersion++;
        return true;
    }

    public bool UpdateImage(BoardImageItem updatedImage)
    {
        ArgumentNullException.ThrowIfNull(updatedImage);
        var idx = _images.FindIndex(i => i.Id == updatedImage.Id);
        if (idx < 0)
        {
            return false;
        }

        _images[idx] = updatedImage;
        ImagesVersion++;
        return true;
    }

    public void ReplaceAllImages(IEnumerable<BoardImageItem> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        var snapshot = new List<BoardImageItem>();
        foreach (var item in images)
        {
            ArgumentNullException.ThrowIfNull(item);
            snapshot.Add(item);
        }

        _images.Clear();
        _images.AddRange(snapshot);
        ImagesVersion++;
    }

    public void Clear()
    {
        if (_strokes.Count > 0)
        {
            _strokes.Clear();
            _strokeIdCounts.Clear();
            StrokesVersion++;
        }

        if (_images.Count > 0)
        {
            _images.Clear();
            ImagesVersion++;
        }
    }

    private void IncrementStrokeIdCount(Guid id)
    {
        _strokeIdCounts[id] = _strokeIdCounts.TryGetValue(id, out var count) ? count + 1 : 1;
    }

    private void DecrementStrokeIdCount(Guid id)
    {
        if (!_strokeIdCounts.TryGetValue(id, out var count))
        {
            return;
        }

        if (count <= 1)
        {
            _strokeIdCounts.Remove(id);
        }
        else
        {
            _strokeIdCounts[id] = count - 1;
        }
    }
}

public sealed class InkDocument
{
    public const int CurrentSchemaVersion = 1;

    public InkDocument(
        IEnumerable<BoardPage>? pages = null,
        int activePageIndex = 0,
        int schemaVersion = CurrentSchemaVersion,
        DateTimeOffset? updatedAtUtc = null)
    {
        SchemaVersion = schemaVersion;
        Pages = pages is null ? [new BoardPage(Guid.NewGuid(), BoardBackground.White)] : [.. pages];
        if (Pages.Count == 0)
        {
            Pages.Add(new BoardPage(Guid.NewGuid(), BoardBackground.White));
        }

        ActivePageIndex = Math.Clamp(activePageIndex, 0, Pages.Count - 1);
        UpdatedAtUtc = updatedAtUtc ?? DateTimeOffset.UtcNow;
    }

    public int SchemaVersion { get; }
    public List<BoardPage> Pages { get; }
    public int ActivePageIndex { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
