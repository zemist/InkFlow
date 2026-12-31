using InkFlow.Core.Editing;
using InkFlow.Core.Models;
using InkFlow.Core.Services;

namespace InkFlow.Core.Tests;

public class IncrementalStrokeEditingTests
{
    private static StrokeData CreateStroke(double x = 10, int pointCount = 8)
    {
        var points = new List<StrokePoint>(pointCount);
        for (var i = 0; i < pointCount; i++)
        {
            points.Add(new StrokePoint(x + i * 2.0, x + i * 1.5, 0.5f));
        }

        return new StrokeData(Guid.NewGuid(), points, DrawingStyle.DefaultPen);
    }

    [Fact]
    public void UpdateStrokes_UpdatesOnlyTargetStrokesInPlaceAndSupportsUndoRedo()
    {
        var session = new BoardSessionService();
        var s0 = CreateStroke(10);
        var s1 = CreateStroke(50);
        var s2 = CreateStroke(90);
        session.AddStrokes([s0, s1, s2]);

        var movedS1 = StrokeTransformService.Translate([s1], 25, -15, preserveIds: true)[0];
        var versionBefore = session.CurrentPage.StrokesVersion;

        session.UpdateStrokes([movedS1], "移动笔迹");

        Assert.Equal(3, session.CurrentPage.Strokes.Count);
        Assert.Same(s0, session.CurrentPage.Strokes[0]);
        Assert.Same(movedS1, session.CurrentPage.Strokes[1]);
        Assert.Same(s2, session.CurrentPage.Strokes[2]);
        Assert.True(session.CurrentPage.StrokesVersion > versionBefore);

        Assert.True(session.Undo());
        Assert.Same(s0, session.CurrentPage.Strokes[0]);
        Assert.Same(s1, session.CurrentPage.Strokes[1]);
        Assert.Same(s2, session.CurrentPage.Strokes[2]);

        Assert.True(session.Redo());
        Assert.Same(s0, session.CurrentPage.Strokes[0]);
        Assert.Same(movedS1, session.CurrentPage.Strokes[1]);
        Assert.Same(s2, session.CurrentPage.Strokes[2]);
    }

    [Fact]
    public void UpdateStrokes_NoMatchOrEmpty_IsNoOp()
    {
        var session = new BoardSessionService();
        var s0 = CreateStroke(10);
        session.AddStroke(s0);

        var events = 0;
        session.PageContentChanged += (_, _) => events++;

        session.UpdateStrokes([]);
        session.UpdateStrokes([CreateStroke(999)]);

        Assert.Equal(0, events);
        Assert.Single(session.CurrentPage.Strokes);
        Assert.Same(s0, session.CurrentPage.Strokes[0]);
    }

    [Fact]
    public void ApplyStrokeDelta_HandlesPointEraseSplitAndRestoresExactIndicesOnUndo()
    {
        var session = new BoardSessionService();
        var s0 = CreateStroke(0);
        var s1 = CreateStroke(20);
        var s2 = CreateStroke(40);
        var s3 = CreateStroke(60);
        session.AddStrokes([s0, s1, s2, s3]);

        var splitA = CreateStroke(21);
        var splitB = CreateStroke(29);

        session.ApplyStrokeDelta([s1.Id, s3.Id], [splitA, splitB], "擦除笔迹");

        Assert.Equal([s0.Id, s2.Id, splitA.Id, splitB.Id], session.CurrentPage.Strokes.Select(s => s.Id).ToArray());
        Assert.Same(s0, session.CurrentPage.Strokes[0]);
        Assert.Same(s2, session.CurrentPage.Strokes[1]);

        Assert.True(session.Undo());
        Assert.Equal([s0.Id, s1.Id, s2.Id, s3.Id], session.CurrentPage.Strokes.Select(s => s.Id).ToArray());
        Assert.Same(s1, session.CurrentPage.Strokes[1]);
        Assert.Same(s3, session.CurrentPage.Strokes[3]);

        Assert.True(session.Redo());
        Assert.Equal([s0.Id, s2.Id, splitA.Id, splitB.Id], session.CurrentPage.Strokes.Select(s => s.Id).ToArray());
    }

    [Fact]
    public void ApplyStrokeDelta_NoOp_DoesNotPushUndoOrRaiseEvents()
    {
        var session = new BoardSessionService();
        var s0 = CreateStroke(0);
        session.AddStroke(s0);

        var events = 0;
        session.PageContentChanged += (_, _) => events++;

        session.ApplyStrokeDelta([], []);
        session.ApplyStrokeDelta([Guid.NewGuid()], []);

        Assert.Equal(0, events);
        Assert.Single(session.CurrentPage.Strokes);
    }

    [Fact]
    public void BoardPageVersions_TrackStrokesAndImagesIndependently()
    {
        var session = new BoardSessionService();
        var page = session.CurrentPage;

        var initialStrokesVersion = page.StrokesVersion;
        var initialImagesVersion = page.ImagesVersion;

        session.SetCurrentPageBackground(BoardBackground.Blackboard);
        session.SetCurrentPagePaperPattern(BoardPaperPattern.Grid);
        Assert.Equal(initialStrokesVersion, page.StrokesVersion);
        Assert.Equal(initialImagesVersion, page.ImagesVersion);

        var image = new BoardImageItem(Guid.NewGuid(), "image/png", [1, 2, 3], 100, 100, 200, 150, 0);
        session.AddImage(image);
        Assert.Equal(initialStrokesVersion, page.StrokesVersion);
        Assert.True(page.ImagesVersion > initialImagesVersion);

        var imagesVersionAfterAdd = page.ImagesVersion;
        session.AddStroke(CreateStroke(10));
        Assert.True(page.StrokesVersion > initialStrokesVersion);
        Assert.Equal(imagesVersionAfterAdd, page.ImagesVersion);
    }
}
