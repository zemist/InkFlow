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
        _images = images is null ? [] : [.. images];
    }

    public Guid Id { get; }
    public BoardBackground Background { get; set; }
    public BoardPaperPattern PaperPattern { get; set; }
    public IReadOnlyList<StrokeData> Strokes => _strokes;
    public IReadOnlyList<BoardImageItem> Images => _images;

    public void AddStroke(StrokeData stroke)
    {
        ArgumentNullException.ThrowIfNull(stroke);
        _strokes.Add(stroke);
    }

    public bool RemoveStroke(Guid strokeId)
    {
        var idx = _strokes.FindIndex(s => s.Id == strokeId);
        if (idx < 0)
        {
            return false;
        }

        _strokes.RemoveAt(idx);
        return true;
    }

    public void ReplaceAllStrokes(IEnumerable<StrokeData> strokes)
    {
        ArgumentNullException.ThrowIfNull(strokes);
        _strokes.Clear();
        _strokes.AddRange(strokes);
    }

    public void AddImage(BoardImageItem image)
    {
        ArgumentNullException.ThrowIfNull(image);
        _images.Add(image);
    }

    public bool RemoveImage(Guid imageId)
    {
        var idx = _images.FindIndex(i => i.Id == imageId);
        if (idx < 0)
        {
            return false;
        }

        _images.RemoveAt(idx);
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
    }

    public void Clear()
    {
        _strokes.Clear();
        _images.Clear();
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
