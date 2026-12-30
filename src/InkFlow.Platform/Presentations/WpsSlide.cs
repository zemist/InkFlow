using InkFlow.Platform.Displays;

namespace InkFlow.Platform.Presentations;

// A value snapshot only. No COM object crosses the automation thread boundary.
public sealed record WpsSlide(
    nint Window,
    string DocumentKey,
    int SlideId,
    int PageNumber,
    int PageCount,
    RectPx Bounds);
