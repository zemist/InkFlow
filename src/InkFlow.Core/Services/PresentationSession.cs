using InkFlow.Core.Models;

namespace InkFlow.Core.Services;

// A lesson is independent of any window handle or WPS instance. ClassId is
// optional so a future per-class store can use this same document identity.
public sealed record LessonKey(string DocumentKey, Guid? ClassId = null);

public sealed class PresentationSession(LessonKey lesson)
{
    private readonly Dictionary<int, IBoardSessionService> _slides = [];

    public LessonKey Lesson { get; } = lesson;
    public int? CurrentSlideId { get; private set; }
    public int CurrentPageNumber { get; private set; }
    public IReadOnlyDictionary<int, IBoardSessionService> Slides => _slides;

    public IBoardSessionService Visit(int slideId, int pageNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageNumber);

        // A page number is a display position, not the identity of a slide.
        if (!_slides.TryGetValue(slideId, out var board))
        {
            var page = new BoardPage(Guid.NewGuid(), BoardBackground.Transparent);
            board = new BoardSessionService(new InkDocument([page]));
            _slides.Add(slideId, board);
        }

        CurrentSlideId = slideId;
        CurrentPageNumber = pageNumber;
        return board;
    }
}
