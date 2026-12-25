using InkFlow.Core.History;

namespace InkFlow.Core.Tests;

public class UndoRedoStackTests
{
    private sealed class RecordingCommand : IUndoableCommand
    {
        private readonly Action? _onExecute;
        private readonly Action? _onUndo;

        public RecordingCommand(string description, Action? onExecute = null, Action? onUndo = null)
        {
            Description = description;
            _onExecute = onExecute;
            _onUndo = onUndo;
        }

        public string Description { get; }
        public int ExecuteCalls { get; private set; }
        public int UndoCalls { get; private set; }

        public void Execute()
        {
            _onExecute?.Invoke();
            ExecuteCalls++;
        }

        public void Undo()
        {
            _onUndo?.Invoke();
            UndoCalls++;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    public void Constructor_InvalidMaxDepth_ThrowsArgumentOutOfRangeException(int maxDepth)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UndoRedoStack(maxDepth));
    }

    [Fact]
    public void InitialState_IsEmpty()
    {
        var stack = new UndoRedoStack();

        Assert.False(stack.CanUndo);
        Assert.False(stack.CanRedo);
        Assert.Equal(0, stack.UndoCount);
        Assert.Equal(0, stack.RedoCount);
        Assert.False(stack.Undo());
        Assert.False(stack.Redo());
    }

    [Fact]
    public void Execute_NullCommand_ThrowsArgumentNullException()
    {
        var stack = new UndoRedoStack();
        Assert.Throws<ArgumentNullException>(() => stack.Execute(null!));
    }

    [Fact]
    public void ExecuteUndoRedo_UpdatesCountsAndRaisesStateChanged()
    {
        var stack = new UndoRedoStack();
        var stateChangedCount = 0;
        stack.StateChanged += (_, _) => stateChangedCount++;

        var cmd = new RecordingCommand("Cmd1");
        stack.Execute(cmd);

        Assert.Equal(1, cmd.ExecuteCalls);
        Assert.Equal(0, cmd.UndoCalls);
        Assert.True(stack.CanUndo);
        Assert.False(stack.CanRedo);
        Assert.Equal(1, stack.UndoCount);
        Assert.Equal(0, stack.RedoCount);
        Assert.Equal(1, stateChangedCount);

        Assert.True(stack.Undo());
        Assert.Equal(1, cmd.UndoCalls);
        Assert.False(stack.CanUndo);
        Assert.True(stack.CanRedo);
        Assert.Equal(0, stack.UndoCount);
        Assert.Equal(1, stack.RedoCount);
        Assert.Equal(2, stateChangedCount);

        Assert.True(stack.Redo());
        Assert.Equal(2, cmd.ExecuteCalls);
        Assert.True(stack.CanUndo);
        Assert.False(stack.CanRedo);
        Assert.Equal(1, stack.UndoCount);
        Assert.Equal(0, stack.RedoCount);
        Assert.Equal(3, stateChangedCount);
    }

    [Fact]
    public void Execute_AfterUndo_ClearsRedoHistory()
    {
        var stack = new UndoRedoStack();
        var cmd1 = new RecordingCommand("Cmd1");
        var cmd2 = new RecordingCommand("Cmd2");

        stack.Execute(cmd1);
        Assert.True(stack.Undo());
        Assert.True(stack.CanRedo);

        stack.Execute(cmd2);
        Assert.False(stack.CanRedo);
        Assert.Equal(0, stack.RedoCount);
        Assert.Equal(1, stack.UndoCount);
        Assert.False(stack.Redo());
    }

    [Fact]
    public void Execute_ExceedingMaxDepth_EvictsOldestCommand()
    {
        var log = new List<string>();
        var stack = new UndoRedoStack(maxDepth: 3);

        for (var i = 1; i <= 5; i++)
        {
            var name = $"C{i}";
            stack.Execute(new RecordingCommand(name, onUndo: () => log.Add(name)));
        }

        Assert.Equal(3, stack.UndoCount);

        Assert.True(stack.Undo());
        Assert.True(stack.Undo());
        Assert.True(stack.Undo());
        Assert.False(stack.Undo());

        Assert.Equal(["C5", "C4", "C3"], log);
        Assert.Equal(0, stack.UndoCount);
        Assert.Equal(3, stack.RedoCount);
    }

    [Fact]
    public void Execute_WhenCommandThrows_LeavesStacksAndEventUntouched()
    {
        var stack = new UndoRedoStack();
        var cmd1 = new RecordingCommand("C1");
        var cmd2 = new RecordingCommand("C2");
        stack.Execute(cmd1);
        stack.Execute(cmd2);
        Assert.True(stack.Undo()); // C1 in undo, C2 in redo

        var stateChangedCount = 0;
        stack.StateChanged += (_, _) => stateChangedCount++;

        var failing = new RecordingCommand("Fail", onExecute: () => throw new InvalidOperationException("Boom"));

        Assert.Throws<InvalidOperationException>(() => stack.Execute(failing));
        Assert.Equal(1, stack.UndoCount);
        Assert.Equal(1, stack.RedoCount);
        Assert.True(stack.CanUndo);
        Assert.True(stack.CanRedo);
        Assert.Equal(0, stateChangedCount);
    }

    [Fact]
    public void Clear_ClearsBothStacksAndRaisesStateChangedOnlyWhenNonEmpty()
    {
        var stack = new UndoRedoStack();
        var stateChangedCount = 0;
        stack.StateChanged += (_, _) => stateChangedCount++;

        stack.Clear();
        Assert.Equal(0, stateChangedCount);

        stack.Execute(new RecordingCommand("C1"));
        stack.Execute(new RecordingCommand("C2"));
        stack.Undo();
        stateChangedCount = 0;

        stack.Clear();
        Assert.False(stack.CanUndo);
        Assert.False(stack.CanRedo);
        Assert.Equal(0, stack.UndoCount);
        Assert.Equal(0, stack.RedoCount);
        Assert.Equal(1, stateChangedCount);

        stack.Clear();
        Assert.Equal(1, stateChangedCount);
    }
}
