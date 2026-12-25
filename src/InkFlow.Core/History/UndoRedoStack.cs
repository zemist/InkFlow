namespace InkFlow.Core.History;

public sealed class UndoRedoStack : IUndoRedoStack
{
    private readonly int _maxDepth;
    private readonly LinkedList<IUndoableCommand> _undo = new();
    private readonly Stack<IUndoableCommand> _redo = new();

    public UndoRedoStack(int maxDepth = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDepth);
        _maxDepth = maxDepth;
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    public event EventHandler? StateChanged;

    public void Execute(IUndoableCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        command.Execute();

        PushUndo(command);
        _redo.Clear();
        OnStateChanged();
    }

    public bool Undo()
    {
        if (_undo.Last is null)
        {
            return false;
        }

        var command = _undo.Last.Value;
        command.Undo();

        _undo.RemoveLast();
        _redo.Push(command);
        OnStateChanged();
        return true;
    }

    public bool Redo()
    {
        if (!_redo.TryPeek(out var command))
        {
            return false;
        }

        command.Execute();

        _redo.Pop();
        PushUndo(command);
        OnStateChanged();
        return true;
    }

    public void Clear()
    {
        if (_undo.Count == 0 && _redo.Count == 0)
        {
            return;
        }

        _undo.Clear();
        _redo.Clear();
        OnStateChanged();
    }

    private void PushUndo(IUndoableCommand command)
    {
        _undo.AddLast(command);
        while (_undo.Count > _maxDepth)
        {
            _undo.RemoveFirst();
        }
    }

    private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
}
