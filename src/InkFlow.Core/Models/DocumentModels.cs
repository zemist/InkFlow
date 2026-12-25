namespace InkFlow.Core.Models;

public sealed class BoardPage
{
    private readonly List<StrokeData> _strokes;

    public BoardPage(
        Guid id,
        BoardBackground background = BoardBackground.White,
        IEnumerable<StrokeData>? strokes = null,
        BoardPaperPattern paperPattern = BoardPaperPattern.None)
    {
        Id = id == Guid.Empty ? Guid.NewGuid() : id;
        Background = background;
        PaperPattern = paperPattern;
        _strokes = strokes is null ? [] : [.. strokes];
    }

    public Guid Id { get; }
    public BoardBackground Background { get; set; }
    public BoardPaperPattern PaperPattern { get; set; }
    public IReadOnlyList<StrokeData> Strokes => _strokes;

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

    public void Clear() => _strokes.Clear();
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
