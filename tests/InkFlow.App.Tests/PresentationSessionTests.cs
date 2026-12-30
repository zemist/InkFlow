using InkFlow.Core.Models;
using InkFlow.Core.Services;
using static InkFlow.App.Tests.TestHelpers.PresentationFixture;

namespace InkFlow.App.Tests;

public class PresentationSessionTests
{
    [Fact]
    public void ShowFollowsAudienceThenRestoresPresenterWithoutSavingTemporaryScreen()
    {
        var preferences = new MemoryPreferences();
        var vm = CreateViewModel(preferences);
        var desktop = vm.ActiveSession;
        Assert.Equal(Presenter, vm.SelectedDisplay?.Info);
        vm.UpdatePresentation(Slide(9));
        Assert.True(vm.IsPresentationCanvas);
        Assert.Equal(Audience, vm.SelectedDisplay?.Info);
        Assert.Equal(ToolKind.Pen, vm.ActiveTool);
        Assert.NotSame(desktop, vm.ActiveSession);
        Assert.Equal(BoardBackground.Transparent, vm.ActiveSession.CurrentPage.Background);
        vm.PenThickness = 7;
        Assert.Equal(Presenter.Id, preferences.Current.LastDisplayId);

        vm.UpdatePresentation(null);
        Assert.False(vm.IsPresentationCanvas);
        Assert.Equal(ToolKind.Pointer, vm.ActiveTool);
        Assert.Equal(Presenter, vm.SelectedDisplay?.Info);
        Assert.Same(desktop, vm.ActiveSession);
    }

    [Fact]
    public void AnimationKeepsInkAndTool_RealSlideChangesKeepSeparateUndoHistories()
    {
        var vm = CreateViewModel();
        vm.UpdatePresentation(Slide(3));
        var first = vm.ActiveSession;
        var changes = 0;
        vm.PresentationPageChanging += (_, _) => changes++;
        first.AddStroke(new StrokeData(Guid.NewGuid(), [new StrokePoint(20, 30)], vm.GetCurrentDrawingStyle()));
        vm.ActiveTool = ToolKind.Highlighter;
        vm.RequestSlideStep(true);
        vm.UpdatePresentation(Slide(3));
        Assert.Same(first, vm.ActiveSession);
        Assert.Equal(0, changes);

        vm.UpdatePresentation(Slide(19));
        Assert.Equal(1, changes);
        Assert.False(vm.CanUndo);
        Assert.Empty(vm.ActiveSession.CurrentPage.Strokes);
        Assert.Equal(ToolKind.Highlighter, vm.ActiveTool);
        vm.UpdatePresentation(Slide(3) with { PageNumber = 4 });
        Assert.Same(first, vm.ActiveSession);
        Assert.True(vm.CanUndo);
        vm.ClearPageCommand.Execute(null);
        Assert.Empty(first.CurrentPage.Strokes);
        vm.UndoCommand.Execute(null);
        Assert.Single(first.CurrentPage.Strokes);
    }

    [Fact]
    public void WhiteboardStaysActiveWhileExternalSlideChangesAndRestoresOnExit()
    {
        var vm = CreateViewModel();
        vm.SwitchToWhiteboardCommand.Execute(null);
        vm.ActiveTool = ToolKind.Pan;
        var board = vm.ActiveSession;
        var steps = 0;
        vm.SlideStepRequested += (_, _) => steps++;
        vm.UpdatePresentation(Slide());
        var first = vm.ActiveSession;
        vm.ToggleCanvasModeCommand.Execute(null);
        Assert.Same(board, vm.ActiveSession);
        Assert.Equal("返回课件", vm.LeaveBoardLabel);
        vm.RequestSlideStep(true);
        Assert.Equal(0, steps);
        vm.UpdatePresentation(Slide(8));
        Assert.Same(board, vm.ActiveSession);
        vm.ToggleCanvasModeCommand.Execute(null);
        Assert.NotSame(first, vm.ActiveSession);
        Assert.NotSame(board, vm.ActiveSession);
        Assert.Equal(8, vm.PresentationSlide?.PageNumber);

        vm.UpdatePresentation(null);
        Assert.Same(board, vm.ActiveSession);
        Assert.Equal(ToolKind.Pan, vm.ActiveTool);
        Assert.Equal("退出白板", vm.LeaveBoardLabel);
    }

    [Fact]
    public void DifferentDocumentsAndNewShowsHaveCleanSessions()
    {
        var vm = CreateViewModel();
        vm.UpdatePresentation(Slide());
        var first = vm.ActiveSession;
        vm.UpdatePresentation(Slide() with { DocumentKey = @"D:\Other\A.pptx" });
        Assert.NotSame(first, vm.ActiveSession);
        vm.UpdatePresentation(null);
        vm.UpdatePresentation(Slide());
        Assert.NotSame(first, vm.ActiveSession);
        vm.UpdatePresentation(Slide() with { Bounds = Presenter.BoundsPx });
        Assert.Equal(Presenter, vm.SelectedDisplay?.Info);
    }

    [Fact]
    public void LessonKeyKeepsOptionalClassAndLastPositionSeparateFromSlideIdentity()
    {
        var session = new PresentationSession(new LessonKey("lesson", Guid.NewGuid()));
        var first = session.Visit(86, 1);
        session.Visit(108, 2);
        Assert.Same(first, session.Visit(86, 7));
        Assert.Equal(2, session.Slides.Count);
        Assert.Equal(7, session.CurrentPageNumber);
        Assert.Equal(86, session.CurrentSlideId);
        Assert.NotEqual(new LessonKey("lesson"), session.Lesson);
    }
}
