using DJMaxEditor.DJMax;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DJMaxEditor.Undo.Action
{
    public sealed class RenameTrackAction : UndoRedoAction
    {
        public RenameTrackAction(TrackData trackData, string newTrackName)
        {
            if (trackData == null)
            {
                Cancel = true;
                return;
            }

            m_trackData = trackData;
            m_oldTrackName = trackData.TrackName;
            m_newTrackName = newTrackName;
        }

        public override bool CanMerge(UndoRedoAction action)
        {
            var other = action as RenameTrackAction;
            return other != null && ReferenceEquals(other.m_trackData, m_trackData);
        }

        public override void Merge(UndoRedoAction action)
        {
            var other = action as RenameTrackAction;
            if (other == null)
            {
                return;
            }

            m_newTrackName = other.m_newTrackName;
            m_trackData.TrackName = m_newTrackName;
        }

        public override void Redo()
        {
            m_trackData.TrackName = m_newTrackName;
        }

        public override void Undo()
        {
            m_trackData.TrackName = m_oldTrackName;
        }

        private readonly TrackData m_trackData;

        private string m_newTrackName;

        private readonly string m_oldTrackName;
    }
}
