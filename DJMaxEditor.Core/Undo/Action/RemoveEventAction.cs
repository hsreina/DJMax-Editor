using DJMaxEditor.DJMax;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DJMaxEditor.Undo.Action 
{
    /// <summary>
    /// Action to remove an event from player data
    /// </summary>
    public class RemoveEventAction : UndoRedoAction 
    {
        public RemoveEventAction(PlayerData playerData, EventData[] eventsList) 
        {
            if (eventsList == null || eventsList.Length == 0 || playerData == null)
            {
                Cancel = true;
                return;
            }

            m_playerData = playerData;
            m_eventsList = eventsList;
        }

        public override void Undo() 
        {
            var playerDataTracks = m_playerData.Tracks;
            var byTrack = GroupByTrack(m_eventsList);
            foreach (var kv in byTrack)
            {
                playerDataTracks.GetTrackAtIndex(kv.Key)?.AddEvents(kv.Value);
            }
        }

        public override void Redo() 
        {
            var playerDataTracks = m_playerData.Tracks;
            var byTrack = GroupByTrack(m_eventsList);
            foreach (var kv in byTrack)
            {
                playerDataTracks.GetTrackAtIndex(kv.Key)?.RemoveEvents(kv.Value);
            }
        }

        private static Dictionary<uint, List<EventData>> GroupByTrack(EventData[] events)
        {
            var groups = new Dictionary<uint, List<EventData>>();
            for (int i = 0; i < events.Length; i++)
            {
                EventData ev = events[i];
                if (ev == null)
                {
                    continue;
                }
                if (!groups.TryGetValue(ev.TrackId, out var list))
                {
                    list = new List<EventData>();
                    groups[ev.TrackId] = list;
                }
                list.Add(ev);
            }
            return groups;
        }

        private readonly EventData[] m_eventsList;

        private readonly PlayerData m_playerData;
    }
}
