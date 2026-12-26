using InkFlow.Core.Models;
using InkFlow.Core.Services;

namespace InkFlow.Core.Tests;

public class BoardSessionServiceTests
{
    private static StrokeData CreateStroke(double x = 10)
        => new(
            Guid.NewGuid(),
            [new StrokePoint(x, x), new StrokePoint(x + 20, x + 5)],
            DrawingStyle.DefaultPen);

    [Fact]
    public void Constructor_InvalidUndoDepth_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoardSessionService(undoDepth: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoardSessionService(undoDepth: -5));
    }

    [Fact]
    public void Constructor_DefaultInitializesSingleWhitePage()
    {
        var session = new BoardSessionService();

        Assert.Equal(1, session.PageCount);
        Assert.Equal(0, session.CurrentPageIndex);
        Assert.Equal(BoardBackground.White, session.CurrentPage.Background);
        Assert.False(session.CanUndo);
        Assert.False(session.CanRedo);
        Assert.False(session.Undo());
        Assert.False(session.Redo());
    }

    [Fact]
    public void EditingOperations_NoOps_DoNotPushUndoOrRaiseEvents()
    {
        var session = new BoardSessionService();
        var contentEvents = 0;
        session.PageContentChanged += (_, _) => contentEvents++;

        session.AddStrokes([]);
        session.RemoveStrokes([]);
        session.RemoveStrokes([Guid.NewGuid()]);
        session.ClearCurrentPage();
        session.SetCurrentPageBackground(BoardBackground.White);

        Assert.False(session.CanUndo);
        Assert.Equal(0, contentEvents);
    }

    [Fact]
    public void AddRemoveReplaceClearBackground_AllSupportUndoRedoAndEvents()
    {
        var session = new BoardSessionService();
        var contentEvents = 0;
        session.PageContentChanged += (_, _) => contentEvents++;

        Assert.Throws<ArgumentNullException>(() => session.AddStroke(null!));

        var s1 = CreateStroke(1);
        var s2 = CreateStroke(2);
        var s3 = CreateStroke(3);

        session.AddStroke(s1);
        session.AddStrokes([s2, s3]);
        Assert.Equal(3, session.CurrentPage.Strokes.Count);
        Assert.True(session.CanUndo);
        Assert.Equal(2, contentEvents);

        session.RemoveStrokes([s2.Id, Guid.NewGuid()]);
        Assert.Equal([s1.Id, s3.Id], session.CurrentPage.Strokes.Select(s => s.Id).ToArray());

        Assert.True(session.Undo()); // restores s2
        Assert.Equal([s1.Id, s2.Id, s3.Id], session.CurrentPage.Strokes.Select(s => s.Id).ToArray());

        session.SetCurrentPageBackground(BoardBackground.Blackboard);
        Assert.Equal(BoardBackground.Blackboard, session.CurrentPage.Background);
        Assert.True(session.Undo());
        Assert.Equal(BoardBackground.White, session.CurrentPage.Background);
        Assert.True(session.Redo());
        Assert.Equal(BoardBackground.Blackboard, session.CurrentPage.Background);

        session.ClearCurrentPage();
        Assert.Empty(session.CurrentPage.Strokes);
        Assert.Empty(session.CurrentPage.Images);
        Assert.True(session.Undo()); // undo clear
        Assert.Equal(3, session.CurrentPage.Strokes.Count);

        var img = new BoardImageItem(Guid.NewGuid(), "image/png", [1, 2, 3, 4], 200, 150, 300, 200, 10);
        session.AddImage(img);
        Assert.Single(session.CurrentPage.Images);
        session.ClearCurrentPage();
        Assert.Empty(session.CurrentPage.Strokes);
        Assert.Empty(session.CurrentPage.Images);
        Assert.True(session.Undo());
        Assert.Equal(3, session.CurrentPage.Strokes.Count);
        Assert.Single(session.CurrentPage.Images);

        var replacement = CreateStroke(100);
        session.ReplaceCurrentPageStrokes([replacement]);
        Assert.Equal([replacement.Id], session.CurrentPage.Strokes.Select(s => s.Id).ToArray());
        Assert.True(session.Undo());
        Assert.Equal(3, session.CurrentPage.Strokes.Count);
    }

    [Fact]
    public void NavigationAndPerPageUndoIsolation_WorkIndependentlyAcrossPages()
    {
        var session = new BoardSessionService();
        var navEvents = 0;
        var contentEvents = 0;
        session.NavigationChanged += (_, _) => navEvents++;
        session.PageContentChanged += (_, _) => contentEvents++;

        var page0Stroke = CreateStroke(10);
        session.AddStroke(page0Stroke);

        var page1 = session.AddPage(BoardBackground.ChalkGreen);
        Assert.Equal(2, session.PageCount);
        Assert.Equal(1, session.CurrentPageIndex);
        Assert.Same(page1, session.CurrentPage);
        Assert.Equal(BoardBackground.ChalkGreen, session.CurrentPage.Background);
        Assert.False(session.CanUndo); // Page 1 has a fresh empty stack!
        Assert.Equal(1, navEvents);

        var page1Stroke = CreateStroke(50);
        session.AddStroke(page1Stroke);
        session.SetCurrentPageBackground(BoardBackground.Blackboard);
        Assert.True(session.CanUndo);

        // Boundary navigation checks
        Assert.False(session.NextPage());
        Assert.False(session.GoToPage(1));
        Assert.False(session.GoToPage(-1));
        Assert.False(session.GoToPage(2));
        Assert.Equal(1, navEvents);

        // Switch to page 0 and undo only page 0
        Assert.True(session.PreviousPage());
        Assert.Equal(0, session.CurrentPageIndex);
        Assert.True(session.CanUndo);
        Assert.True(session.Undo());
        Assert.Empty(session.CurrentPage.Strokes);
        Assert.False(session.CanUndo);

        // Page 1 must remain completely untouched
        Assert.True(session.NextPage());
        Assert.Equal(1, session.CurrentPageIndex);
        Assert.Equal(BoardBackground.Blackboard, session.CurrentPage.Background);
        Assert.Single(session.CurrentPage.Strokes);
        Assert.Equal(page1Stroke.Id, session.CurrentPage.Strokes[0].Id);
        Assert.True(session.CanUndo);

        Assert.True(session.Undo()); // undo background on page 1
        Assert.Equal(BoardBackground.ChalkGreen, session.CurrentPage.Background);
        Assert.Single(session.CurrentPage.Strokes);

        Assert.True(session.Undo()); // undo stroke on page 1
        Assert.Empty(session.CurrentPage.Strokes);
        Assert.False(session.Undo());

        // Redo on page 1 does not affect page 0
        Assert.True(session.Redo());
        Assert.Single(session.CurrentPage.Strokes);
        Assert.True(session.GoToPage(0));
        Assert.Empty(session.CurrentPage.Strokes);
        Assert.True(session.CanRedo); // Page 0 still has its own redo!
    }

    [Fact]
    public void LoadDocument_ResetsStacksAndDefensivelyNormalizesExternallyMutatedDocument()
    {
        var session = new BoardSessionService();
        session.AddStroke(CreateStroke());
        Assert.True(session.CanUndo);

        var navEvents = 0;
        var contentEvents = 0;
        session.NavigationChanged += (_, _) => navEvents++;
        session.PageContentChanged += (_, _) => contentEvents++;

        Assert.Throws<ArgumentNullException>(() => session.LoadDocument(null!));

        // 1. Externally cleared Pages + out-of-range ActivePageIndex
        var emptyMutatedDoc = new InkDocument();
        emptyMutatedDoc.Pages.Clear();
        emptyMutatedDoc.ActivePageIndex = 99;

        session.LoadDocument(emptyMutatedDoc);
        Assert.Equal(1, session.PageCount);
        Assert.Equal(0, session.CurrentPageIndex);
        Assert.False(session.CanUndo);
        Assert.False(session.CanRedo);
        Assert.Equal(1, navEvents);
        Assert.Equal(1, contentEvents);

        // 2. Duplicate page IDs + negative ActivePageIndex
        var sharedId = Guid.NewGuid();
        var duplicateIdDoc = new InkDocument(
            [
                new BoardPage(sharedId, BoardBackground.White),
                new BoardPage(sharedId, BoardBackground.Blackboard)
            ],
            activePageIndex: 1);
        duplicateIdDoc.ActivePageIndex = -3;

        session.LoadDocument(duplicateIdDoc);
        Assert.Equal(2, session.PageCount);
        Assert.Equal(0, session.CurrentPageIndex);
        Assert.False(session.CanUndo);
    }
}
