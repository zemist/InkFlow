using CommunityToolkit.Mvvm.Input;
using InkFlow.Core.Models;
using InkFlow.Core.Services;
using InkFlow.Platform.Presentations;

namespace InkFlow.App.ViewModels;

public sealed partial class MainViewModel
{
    private sealed record BeforeShow(CanvasMode Mode, ToolKind Tool, string? DisplayId);

    private BeforeShow? _beforeShow;
    private PresentationSession? _lesson;
    private IBoardSessionService? _slideBoard;
    private bool _changingShow;

    public WpsSlide? PresentationSlide { get; private set; }
    public bool IsPresentationCanvas => PresentationSlide is not null && IsDesktopAnnotationMode;
    public string LeaveBoardLabel => PresentationSlide is null ? "退出白板" : "返回课件";

    public event EventHandler? PresentationPageChanging;
    public event EventHandler<bool>? SlideStepRequested;
    public event EventHandler? PresentationExitRequested;

    [RelayCommand]
    private void EndPresentation()
    {
        if (IsPresentationCanvas)
        {
            PresentationExitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RequestSlideStep(bool forward)
    {
        if (IsPresentationCanvas)
        {
            SlideStepRequested?.Invoke(this, forward);
        }
    }

    partial void OnCanvasModeChanging(CanvasMode value)
    {
        if (!_changingShow && PresentationSlide is not null)
        {
            PresentationPageChanging?.Invoke(this, EventArgs.Empty);
        }
    }

    // Called on the UI thread only. A click may advance an animation without
    // changing slides; only the observed WPS state may select another board.
    public void UpdatePresentation(WpsSlide? slide)
    {
        var previous = PresentationSlide;
        if (previous == slide)
        {
            return;
        }

        var newShow = slide is not null &&
            (previous?.Window != slide.Window || previous.DocumentKey != slide.DocumentKey);
        var switchBoard = newShow || previous?.SlideId != slide?.SlideId;
        var visibleChange = newShow || slide is null || (switchBoard && IsDesktopAnnotationMode);
        if (visibleChange)
        {
            PresentationPageChanging?.Invoke(this, EventArgs.Empty);
        }

        _changingShow = true;
        try
        {
            if (switchBoard && _slideBoard is not null)
            {
                _slideBoard.PageContentChanged -= OnSessionChanged;
            }

            PresentationSlide = slide;
            if (slide is not null)
            {
                if (newShow)
                {
                    _beforeShow ??= new BeforeShow(CanvasMode, ActiveTool, SelectedDisplay?.Info.Id);
                    _lesson = new PresentationSession(new LessonKey(slide.DocumentKey));
                }

                _slideBoard = _lesson!.Visit(slide.SlideId, slide.PageNumber);
                if (switchBoard)
                {
                    _slideBoard.PageContentChanged += OnSessionChanged;
                }

                if (newShow || previous?.Bounds != slide.Bounds)
                {
                    FollowShowDisplay(slide);
                }

                if (newShow)
                {
                    CanvasMode = CanvasMode.DesktopAnnotation;
                    ActiveTool = ToolKind.Pen;
                    StatusMessage = "WPS 放映中 · 触控书写，鼠标翻页 · 批注仅保留到放映结束";
                }
            }
            else if (_beforeShow is { } saved)
            {
                _slideBoard = null;
                _lesson = null;
                _beforeShow = null;
                CanvasMode = saved.Mode;
                ActiveTool = saved.Tool;
                SelectedDisplay = Displays.FirstOrDefault(d => d.Info.Id == saved.DisplayId)
                    ?? Displays.FirstOrDefault(d => d.Info.IsPrimary) ?? Displays.FirstOrDefault();
                StatusMessage = "WPS 放映已结束";
            }

            if (visibleChange)
            {
                SyncSessionProperties();
                ActiveCanvasRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
            OnPropertyChanged(nameof(PresentationSlide));
            OnPropertyChanged(nameof(IsPresentationCanvas));
            OnPropertyChanged(nameof(LeaveBoardLabel));
        }
        finally
        {
            _changingShow = false;
        }
    }

    private void FollowShowDisplay(WpsSlide slide)
    {
        var rect = slide.Bounds;
        var target = Displays.FirstOrDefault(d => d.Info.BoundsPx.Contains(
            rect.Left + rect.Width / 2, rect.Top + rect.Height / 2));
        if (target is null)
        {
            return;
        }

        if (target == SelectedDisplay)
        {
            // A fullscreen window can cover an existing topmost canvas.
            TargetDisplayChanged?.Invoke(this, target.Info);
        }
        else
        {
            SelectedDisplay = target;
        }
    }
}
