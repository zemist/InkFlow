using InkFlow.Core.History;
using InkFlow.Core.Models;

namespace InkFlow.Core.Tests;

public class BoardCommandsTests
{
    private static StrokeData CreateStroke(Guid? id = null, double offset = 0)
        => new(
            id ?? Guid.NewGuid(),
            [new StrokePoint(offset, offset), new StrokePoint(offset + 10, offset + 10)],
            DrawingStyle.DefaultPen);

    [Fact]
    public void AddStrokesCommand_ValidatesArguments()
    {
        var page = new BoardPage(Guid.NewGuid());
        var stroke = CreateStroke();

        Assert.Throws<ArgumentNullException>(() => new AddStrokesCommand(null!, [stroke]));
        Assert.Throws<ArgumentNullException>(() => new AddStrokesCommand(page, null!));
        Assert.ThrowsAny<ArgumentException>(() => new AddStrokesCommand(page, [stroke, null!]));
    }

    [Fact]
    public void AddStrokesCommand_ExecuteUndoRedo_WorksAndPreservesPreExistingDuplicateIdOnUndo()
    {
        var duplicateId = Guid.NewGuid();
        var existingStroke = new StrokeData(
            duplicateId,
            [new StrokePoint(1, 2)],
            new DrawingStyle(ColorRgba.Blue, 5.0));
        var page = new BoardPage(Guid.NewGuid(), BoardBackground.White, [existingStroke]);

        var duplicateAttempt = new StrokeData(
            duplicateId,
            [new StrokePoint(99, 99)],
            DrawingStyle.DefaultPen);
        var addedStroke = CreateStroke();

        var cmd = new AddStrokesCommand(page, [duplicateAttempt, addedStroke], "Add two");
        Assert.Equal("Add two", cmd.Description);

        cmd.Execute();
        Assert.Equal(2, page.Strokes.Count);
        Assert.Same(existingStroke, page.Strokes[0]);
        Assert.Equal(addedStroke.Id, page.Strokes[1].Id);

        cmd.Undo();
        var remaining = Assert.Single(page.Strokes);
        Assert.Same(existingStroke, remaining);

        cmd.Execute();
        Assert.Equal(2, page.Strokes.Count);
        Assert.Equal(addedStroke.Id, page.Strokes[1].Id);
    }

    [Fact]
    public void RemoveStrokesCommand_ValidatesArguments()
    {
        var page = new BoardPage(Guid.NewGuid());
        Assert.Throws<ArgumentNullException>(() => new RemoveStrokesCommand(null!, [Guid.NewGuid()]));
        Assert.Throws<ArgumentNullException>(() => new RemoveStrokesCommand(page, null!));
    }

    [Fact]
    public void RemoveStrokesCommand_ExecuteAndUndo_RestoresExactZOrder()
    {
        var s0 = CreateStroke(offset: 0);
        var s1 = CreateStroke(offset: 1);
        var s2 = CreateStroke(offset: 2);
        var s3 = CreateStroke(offset: 3);
        var s4 = CreateStroke(offset: 4);
        var page = new BoardPage(Guid.NewGuid(), BoardBackground.White, [s0, s1, s2, s3, s4]);

        // Pass target IDs in reverse Z-order plus an unknown ID
        var cmd = new RemoveStrokesCommand(page, [s3.Id, s1.Id, Guid.NewGuid()]);

        cmd.Execute();
        Assert.Equal([s0.Id, s2.Id, s4.Id], page.Strokes.Select(s => s.Id).ToArray());

        cmd.Undo();
        Assert.Equal([s0.Id, s1.Id, s2.Id, s3.Id, s4.Id], page.Strokes.Select(s => s.Id).ToArray());

        cmd.Execute();
        Assert.Equal([s0.Id, s2.Id, s4.Id], page.Strokes.Select(s => s.Id).ToArray());
    }

    [Fact]
    public void ReplacePageStrokesCommand_ExecuteAndUndo_SnapshotsAndRestores()
    {
        var old1 = CreateStroke(offset: 1);
        var old2 = CreateStroke(offset: 2);
        var new1 = CreateStroke(offset: 10);
        var page = new BoardPage(Guid.NewGuid(), BoardBackground.White, [old1, old2]);

        var sourceList = new List<StrokeData> { new1 };
        var cmd = new ReplacePageStrokesCommand(page, sourceList);
        sourceList.Clear(); // Caller mutates original list; command must have its own snapshot

        cmd.Execute();
        Assert.Equal([new1.Id], page.Strokes.Select(s => s.Id).ToArray());

        cmd.Undo();
        Assert.Equal([old1.Id, old2.Id], page.Strokes.Select(s => s.Id).ToArray());

        cmd.Execute();
        Assert.Equal([new1.Id], page.Strokes.Select(s => s.Id).ToArray());
    }

    [Fact]
    public void ClearPageCommand_ExecuteAndUndo_ClearsAndRestoresAllStrokesAndImages()
    {
        var s1 = CreateStroke(offset: 1);
        var s2 = CreateStroke(offset: 2);
        var img1 = new BoardImageItem(Guid.NewGuid(), "image/jpeg", [1, 2, 3], 100, 120, 200, 150, 15);
        var page = new BoardPage(Guid.NewGuid(), BoardBackground.Blackboard, [s1, s2], images: [img1]);

        var cmd = new ClearPageCommand(page);
        Assert.False(string.IsNullOrWhiteSpace(cmd.Description));

        cmd.Execute();
        Assert.Empty(page.Strokes);
        Assert.Empty(page.Images);

        cmd.Undo();
        Assert.Equal([s1.Id, s2.Id], page.Strokes.Select(s => s.Id).ToArray());
        var restoredImg = Assert.Single(page.Images);
        Assert.Equal(img1.Id, restoredImg.Id);

        cmd.Execute();
        Assert.Empty(page.Strokes);
        Assert.Empty(page.Images);
    }

    [Fact]
    public void ChangeBackgroundCommand_ExecuteAndUndo_SwitchesBackground()
    {
        var page = new BoardPage(Guid.NewGuid(), BoardBackground.White);
        var cmd = new ChangeBackgroundCommand(page, BoardBackground.ChalkGreen);

        cmd.Execute();
        Assert.Equal(BoardBackground.ChalkGreen, page.Background);

        cmd.Undo();
        Assert.Equal(BoardBackground.White, page.Background);

        cmd.Execute();
        Assert.Equal(BoardBackground.ChalkGreen, page.Background);
    }
}
