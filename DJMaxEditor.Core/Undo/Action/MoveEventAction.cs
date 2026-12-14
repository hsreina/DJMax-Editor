using DJMaxEditor.DJMax;
using System.Collections.Generic;

namespace DJMaxEditor.Undo.Action 
{
    /// <summary>
    /// Action for move eventData
    /// </summary>
    public class MoveEventAction : UndoRedoAction 
    {
        public MoveEventAction(PlayerData playerData, List<EventData> eventsList, int trackDelta, int positionDelta) 
        {
            if (playerData == null || eventsList == null || eventsList.Count == 0 ||
                (trackDelta == 0 && positionDelta == 0))
            {
                Cancel = true;
                return;
            }

            m_playerData = playerData;
            m_eventsList = new List<EventData>(eventsList.Count);
            var seen = new HashSet<EventData>();
            for (int i = 0; i < eventsList.Count; i++)
            {
                EventData candidate = eventsList[i];
                if (candidate != null && seen.Add(candidate))
                {
                    m_eventsList.Add(candidate);
                }
            }

            if (m_eventsList.Count == 0 || !CanMoveEvents(trackDelta, positionDelta))
            {
                Cancel = true;
                return;
            }

            m_trackDelta = trackDelta;
            m_positionDelta = positionDelta;
        }

        public override bool CanMerge(UndoRedoAction action) 
        {
            return SameItems(action);
        }

        public override void Merge(UndoRedoAction action) 
        {
            var oveEventAction = action as MoveEventAction;
            if (oveEventAction == null)
            {
                return;
            }
            m_trackDelta += oveEventAction.m_trackDelta;
            m_positionDelta += oveEventAction.m_positionDelta;
        }

        public override void Undo() 
        {
            MoveEvents(-m_trackDelta, -m_positionDelta);
        }

        public override void Redo() 
        {
            MoveEvents(m_trackDelta, m_positionDelta);
        }

        /// <summary>
        /// List of events to work with
        /// </summary>
        private readonly List<EventData> m_eventsList;

        /// <summary>
        /// Instance of PlayerData
        /// </summary>
        private readonly PlayerData m_playerData;

        private int m_trackDelta;

        private int m_positionDelta;

        private bool AreListsEqual(List<EventData> a, List<EventData> b) 
        {
            if (a == null || b == null)
            {
                return false;
            }

            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0, l = a.Count; i < l; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }

            return true;
        }

        private bool SameItems(UndoRedoAction action) 
        {
            return action is MoveEventAction && AreListsEqual((action as MoveEventAction).m_eventsList, m_eventsList);
        }

        private bool CanMoveEvents(int trackDelta, int posDelta)
        {
            if (m_playerData == null || m_playerData.Tracks == null || m_eventsList == null)
            {
                return false;
            }

            var playerDatatracks = m_playerData.Tracks;
            int trackCount = playerDatatracks.Count;

            for (int i = 0; i < m_eventsList.Count; i++)
            {
                EventData eventData = m_eventsList[i];
                if (eventData == null)
                {
                    return false;
                }

                if (posDelta != 0)
                {
                    long nextTick = (long)eventData.VirtualTick + posDelta;
                    if (nextTick < 0 || nextTick > int.MaxValue)
                    {
                        return false;
                    }
                }

                if (trackDelta != 0)
                {
                    long nextTrack = (long)eventData.TrackId + trackDelta;
                    if (nextTrack < 0 || nextTrack >= trackCount)
                    {
                        return false;
                    }

                    if (playerDatatracks.GetTrackAtIndex(eventData.TrackId) == null ||
                        playerDatatracks.GetTrackAtIndex((uint)nextTrack) == null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private void MoveEvents(int trackDelta, int posDelta) 
        {
            if (!CanMoveEvents(trackDelta, posDelta))
            {
                return;
            }

            var playerDatatracks = m_playerData.Tracks;
            if (trackDelta == 0)
            {
                for (int i = 0; i < m_eventsList.Count; i++)
                {
                    EventData eventData = m_eventsList[i];
                    eventData.VirtualTick = (int)((long)eventData.VirtualTick + posDelta);
                }

                for (int i = 0; i < m_eventsList.Count; i++)
                {
                    playerDatatracks.GetTrackAtIndex(m_eventsList[i].TrackId)?.NotifyEventsModified();
                }
                playerDatatracks.MarkEventsDirty();
                return;
            }

            var removals = new Dictionary<uint, List<EventData>>();
            var additions = new Dictionary<uint, List<EventData>>();
            for (int i = 0; i < m_eventsList.Count; i++)
            {
                EventData eventData = m_eventsList[i];
                uint oldTrackId = eventData.TrackId;
                uint newTrackId = (uint)((long)oldTrackId + trackDelta);

                if (!removals.TryGetValue(oldTrackId, out var removeList))
                {
                    removeList = new List<EventData>();
                    removals[oldTrackId] = removeList;
                }
                removeList.Add(eventData);

                if (!additions.TryGetValue(newTrackId, out var addList))
                {
                    addList = new List<EventData>();
                    additions[newTrackId] = addList;
                }
                addList.Add(eventData);
            }

            foreach (var kv in removals)
            {
                playerDatatracks.GetTrackAtIndex(kv.Key)?.RemoveEvents(kv.Value);
            }

            if (posDelta != 0)
            {
                for (int i = 0; i < m_eventsList.Count; i++)
                {
                    m_eventsList[i].VirtualTick = (int)((long)m_eventsList[i].VirtualTick + posDelta);
                }
            }

            foreach (var kv in additions)
            {
                playerDatatracks.GetTrackAtIndex(kv.Key)?.AddEvents(kv.Value);
            }
        }
    }
}
