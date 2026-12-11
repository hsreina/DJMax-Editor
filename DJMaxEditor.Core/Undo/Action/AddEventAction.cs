using DJMaxEditor.DJMax;
using System.Collections.Generic;

namespace DJMaxEditor.Undo.Action 
{
    /// <summary>
    /// Action to add an event to player data
    /// </summary>
    public class AddEventAction : UndoRedoAction 
    {
        public AddEventAction(PlayerData playerData, List<EventData> eventsList)
            : this(playerData, eventsList, null)
        {
        }

        internal AddEventAction(PlayerData playerData, List<EventData> eventsList, List<InstrumentData> addedInstruments)
        {
            if (eventsList == null || eventsList.Count == 0 || playerData == null)
            {
                Cancel = true;
                return;
            }

            m_playerData = playerData;
            m_eventsList = new List<EventData>(eventsList.Count);
            for (int i = 0; i < eventsList.Count; i++)
            {
                if (eventsList[i] != null)
                {
                    m_eventsList.Add(eventsList[i]);
                }
            }

            if (m_eventsList.Count == 0)
            {
                Cancel = true;
                return;
            }

            if (addedInstruments != null && addedInstruments.Count > 0)
            {
                m_addedInstruments = new List<InstrumentData>(addedInstruments);
            }
        }

        public override void Undo() 
        {
            var byTrack = GroupByTrack(m_eventsList);
            foreach (var kv in byTrack)
            {
                TrackData track = m_playerData.Tracks.GetTrackAtIndex(kv.Key);
                track?.RemoveEvents(kv.Value);
            }

            if (m_addedInstruments != null)
            {
                for (int i = m_addedInstruments.Count - 1; i >= 0; i--)
                {
                    m_playerData.Instruments.Remove(m_addedInstruments[i]);
                }
            }
        }

        public override void Redo() 
        {
            if (m_addedInstruments != null)
            {
                for (int i = 0; i < m_addedInstruments.Count; i++)
                {
                    if (!m_playerData.Instruments.Contains(m_addedInstruments[i]))
                    {
                        m_playerData.Instruments.Add(m_addedInstruments[i]);
                    }
                }
            }

            var byTrack = GroupByTrack(m_eventsList);
            foreach (var kv in byTrack)
            {
                TrackData track = m_playerData.Tracks.GetTrackAtIndex(kv.Key);
                track?.AddEvents(kv.Value);
            }
        }

        private static Dictionary<uint, List<EventData>> GroupByTrack(List<EventData> events)
        {
            var groups = new Dictionary<uint, List<EventData>>();
            for (int i = 0; i < events.Count; i++)
            {
                EventData ev = events[i];
                if (!groups.TryGetValue(ev.TrackId, out var list))
                {
                    list = new List<EventData>();
                    groups[ev.TrackId] = list;
                }
                list.Add(ev);
            }
            return groups;
        }

        private readonly List<EventData> m_eventsList;

        private readonly List<InstrumentData> m_addedInstruments;

        private readonly PlayerData m_playerData;
    }
}
