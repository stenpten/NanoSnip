using System.Windows;
using System.Windows.Media;

namespace NanoSnip.Models;

internal interface IEditCommand
{
    void Execute();
    void Undo();
    bool HasChange { get; }
}

internal sealed class AddAnnotationCommand(IList<AnnotationItem> items, AnnotationItem item) : IEditCommand
{
    public void Execute()
    {
        item.FinishStroke();
        items.Add(item);
    }
    public bool HasChange => true;
    public void Undo() => items.RemoveAt(items.Count - 1);
}

internal sealed class RemoveAnnotationCommand(IList<AnnotationItem> items, AnnotationItem item) : IEditCommand
{
    private readonly int _index = items.IndexOf(item);
    public void Execute() => items.RemoveAt(_index);
    public bool HasChange => true;
    public void Undo() => items.Insert(_index, item);
}

internal sealed class MoveAnnotationCommand(AnnotationItem item, Vector before, Vector after) : IEditCommand
{
    public bool HasChange => before != after;
    public void Execute() => item.MoveTo(after);
    public void Undo() => item.MoveTo(before);
}

internal readonly record struct TextStyle(string Text, Color Color, double FontSize);
internal sealed class EditTextCommand(AnnotationItem item, TextStyle after) : IEditCommand
{
    private readonly TextStyle _before = item.TextState;
    public bool HasChange => _before != after;
    public void Execute() => item.TextState = after;
    public void Undo() => item.TextState = _before;
}

internal sealed class EditHistory
{
    private readonly Stack<IEditCommand> _undo = new(), _redo = new();
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Execute(IEditCommand command)
    {
        if (!command.HasChange) return;
        command.Execute();
        _undo.Push(command);
        _redo.Clear();
    }

    public void Undo()
    {
        if (!CanUndo) return;
        var command = _undo.Pop();
        command.Undo();
        _redo.Push(command);
    }

    public void Redo()
    {
        if (!CanRedo) return;
        var command = _redo.Pop();
        command.Execute();
        _undo.Push(command);
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
