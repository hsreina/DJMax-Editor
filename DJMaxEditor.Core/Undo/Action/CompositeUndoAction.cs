using System.Collections.Generic;

namespace DJMaxEditor.Undo.Action
{
    /// <summary>
    /// Executes an ordered sequence of <see cref="UndoRedoAction"/> steps as one atomic
    /// undo/redo history entry (forward on <see cref="Redo"/>, reverse on <see cref="Undo"/>).
    /// </summary>
    public sealed class CompositeUndoAction : UndoRedoAction
    {
        private readonly List<UndoRedoAction> _actions;

        public CompositeUndoAction(IEnumerable<UndoRedoAction> actions)
        {
            _actions = new List<UndoRedoAction>();
            if (actions != null)
            {
                foreach (UndoRedoAction action in actions)
                {
                    if (action != null && !action.Cancel)
                    {
                        _actions.Add(action);
                    }
                }
            }
            Cancel = _actions.Count == 0;
        }

        public override void Redo()
        {
            for (int i = 0; i < _actions.Count; i++)
            {
                _actions[i].Redo();
            }
        }

        public override void Undo()
        {
            for (int i = _actions.Count - 1; i >= 0; i--)
            {
                _actions[i].Undo();
            }
        }
    }
}
