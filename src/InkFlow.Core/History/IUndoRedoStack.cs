namespace InkFlow.Core.History;

public interface IUndoableCommand
{
    string Description { get; }
    void Execute();
    void Undo();
}

public interface IUndoRedoStack
{
    bool CanUndo { get; }
    bool CanRedo { get; }
    int UndoCount { get; }
    int RedoCount { get; }

    void Execute(IUndoableCommand command);
    bool Undo();
    bool Redo();
    void Clear();

    event EventHandler? StateChanged;
}
