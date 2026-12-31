using InkFlow.Core.Models;

namespace InkFlow.Core.Services;

public interface IBoardSessionService
{
    InkDocument Document { get; }
    BoardPage CurrentPage { get; }
    int CurrentPageIndex { get; }
    int PageCount { get; }
    bool CanUndo { get; }
    bool CanRedo { get; }

    void AddStroke(StrokeData stroke);
    void AddStrokes(IReadOnlyList<StrokeData> strokes, string description = "Add strokes");
    void RemoveStrokes(IReadOnlyCollection<Guid> strokeIds, string description = "Remove strokes");
    void UpdateStrokes(IReadOnlyList<StrokeData> updatedStrokes, string description = "Edit strokes");
    void ApplyStrokeDelta(
        IReadOnlyCollection<Guid> removedStrokeIds,
        IReadOnlyList<StrokeData> addedStrokes,
        string description = "Edit strokes");
    void ReplaceCurrentPageStrokes(IReadOnlyList<StrokeData> newStrokes, string description = "Edit strokes");
    void AddImage(BoardImageItem image, string description = "Add image");
    void UpdateImageTransform(
        Guid imageId,
        double centerX,
        double centerY,
        double width,
        double height,
        double rotationDegrees,
        string description = "Transform image");
    void RemoveImage(Guid imageId, string description = "Remove image");
    void ClearCurrentPage();
    void ClearCurrentPageStrokes();
    void SetCurrentPageBackground(BoardBackground background);
    void SetCurrentPagePaperPattern(BoardPaperPattern pattern);

    BoardPage AddPage(BoardBackground background = BoardBackground.White, BoardPaperPattern paperPattern = BoardPaperPattern.None);
    bool DeletePage(int index);
    bool GoToPage(int index);
    bool NextPage();
    bool PreviousPage();

    bool Undo();
    bool Redo();
    void LoadDocument(InkDocument document);

    event EventHandler? PageContentChanged;
    event EventHandler? NavigationChanged;
}

public interface IDocumentSerializer
{
    string Serialize(InkDocument document);
    InkDocument Deserialize(string json);
}
