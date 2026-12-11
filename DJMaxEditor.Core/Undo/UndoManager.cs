using System.Collections.Generic;
using DJMaxEditor.Undo.Action;
using DJMaxEditor.libs;

namespace DJMaxEditor 
{    
    /// <summary>
    /// Undo redo manager
    /// </summary>
    public class UndoManager : Singleton<UndoManager> 
    {
        /// <summary>
        /// Event called when an actions is done in UndoManager
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="action"></param>
        public delegate void OnUndoRedoDelegate(object sender, UndoManager.Action action);

        /// <summary>
        /// OnUndoRedo event
        /// </summary>
        public event OnUndoRedoDelegate OnUndoRedo;

        /// <summary>
        /// possible actions sent to the event
        /// </summary>
        public enum Action { 
            None, Exec, Undo, Redo
        }

        /// <summary>
        /// Maximum number of entries retained in the undo stack.
        /// </summary>
        public const int DefaultMaxHistory = 500;

        /// <summary>
        /// Check if undo can be done
        /// </summary>
        /// <returns></returns>
        public bool CanUndo => m_undoActions.Count > 0;

        /// <summary>
        /// Check if redo can be node
        /// </summary>
        /// <returns></returns>
        public bool CanRedo => m_redoActions.Count > 0;

        public int MaxHistory
        {
            get => m_maxHistory;
            set
            {
                m_maxHistory = value > 0 ? value : DefaultMaxHistory;
                TrimUndoHistory();
            }
        }

        public UndoManager()
        {
            m_undoActions = new LinkedList<UndoRedoAction>();
            m_redoActions = new Stack<UndoRedoAction>();
        }

        /// <summary>
        /// Clear all undo and redo history.
        /// </summary>
        public void Clear()
        {
            if (m_undoActions.Count == 0 && m_redoActions.Count == 0)
            {
                return;
            }

            m_undoActions.Clear();
            m_redoActions.Clear();
            OnUndoRedo?.Invoke(this, UndoManager.Action.None);
        }

        /// <summary>
        /// Execute a new action and add/merge it in the Undo stack
        /// </summary>
        /// <param name="action"></param>
        public void ExecAction(UndoRedoAction action) 
        {
            if (action == null || action.Cancel)
            {
                return;
            }

            // Execute the redo action
            action.Redo();

            // Retrieve the last action in the list, and check if we can merge actions
            if (m_undoActions.Count > 0 && m_undoActions.Last.Value.CanMerge(action))
            {
                m_undoActions.Last.Value.Merge(action);
            }
            else
            {
                m_undoActions.AddLast(action);
                TrimUndoHistory();
            }

            if (CanRedo)
            {
                m_redoActions.Clear();
            }

            OnUndoRedo?.Invoke(this, UndoManager.Action.Exec);
        }

        /// <summary>
        /// If possible, Perform an undo action
        /// </summary>
        public void Undo() 
        {
            if (CanUndo)
            {
                UndoRedoAction last = m_undoActions.Last.Value;
                last.Undo();

                m_undoActions.RemoveLast();
                m_redoActions.Push(last);

                OnUndoRedo?.Invoke(this, UndoManager.Action.Undo);
            }        
        }

        /// <summary>
        /// If possible, perform a redo action
        /// </summary>
        public void Redo() 
        {
            if (CanRedo)
            {
                UndoRedoAction next = m_redoActions.Peek();
                next.Redo();

                m_undoActions.AddLast(m_redoActions.Pop());
                TrimUndoHistory();

                OnUndoRedo?.Invoke(this, UndoManager.Action.Redo);
            }
        }

        private void TrimUndoHistory()
        {
            while (m_undoActions.Count > m_maxHistory)
            {
                m_undoActions.RemoveFirst();
            }
        }

        private int m_maxHistory = DefaultMaxHistory;

        /// <summary>
        /// List of undo actions
        /// </summary>
        private readonly LinkedList<UndoRedoAction> m_undoActions;

        /// <summary>
        /// List of redo actions
        /// </summary>
        private readonly Stack<UndoRedoAction> m_redoActions;
    }
}
