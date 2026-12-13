using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DJMaxEditor.DJMax
{
    public class TracksList : IEnumerable<TrackData>
    {
        public int MaxTick
        {
            get
            {
                int max = 0;
                for (int i = 0; i < m_trackData.Count; i++)
                {
                    int trackMax = m_trackData[i].MaxTick;
                    if (trackMax > max)
                    {
                        max = trackMax;
                    }
                }
                return max;
            }
        }

        public UInt16 Count
        {
            get
            {
                return (UInt16)m_trackData.Count;
            }
        }

        public event EventHandler EventAdded;

        public event EventHandler EventRemoved;

        public TracksList()
        {            
        }

        #region IEnumerable

        public IEnumerator<TrackData> GetEnumerator()
        {
            return m_trackData.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return m_trackData.GetEnumerator();
        }

        #endregion // IEnumerable

        public void Clear()
        {
            for (int i = 0; i < m_trackData.Count; i++)
            {
                m_trackData[i].EventAdded -= NoteAdded;
                m_trackData[i].EventRemoved -= NoteRemoved;
            }
            m_trackData.Clear();
            m_events = Array.Empty<EventData>();
            m_eventsDirty = false;
        }

        public TrackData GetTrackAtIndex(UInt32 trackIndex)
        {
            if (trackIndex < m_trackData.Count)
            {
                return m_trackData[(int)trackIndex];
            }

            return null;
        }

        public TrackData GetTrackForEvent(EventData eventData)
        {
            if (null == eventData)
            {
                return null;
            }
            return GetTrackAtIndex(eventData.TrackId);
        }

        public void AddTrack(TrackData trackData)
        {
            if (trackData == null)
            {
                return;
            }
            trackData.EventAdded += NoteAdded;
            trackData.EventRemoved += NoteRemoved;
            m_trackData.Add(trackData);
            m_eventsDirty = true;
        }

        internal void MarkEventsDirty()
        {
            m_eventsDirty = true;
        }

        private List<TrackData> m_trackData = new List<TrackData>();

        private EventData[] m_events = Array.Empty<EventData>();

        private bool m_eventsDirty;

        private long m_verifiedTickVersion = -1;

        public EventData[] Events
        {
            get
            {
                long tickVersion = EventData.TickMutationVersion;
                if (m_eventsDirty)
                {
                    m_events = m_trackData
                        .SelectMany(x => x.Events)
                        .OrderBy(x => x.VirtualTick)
                        .ToArray();
                    m_eventsDirty = false;
                    m_verifiedTickVersion = tickVersion;
                }
                else if (m_verifiedTickVersion != tickVersion)
                {
                    if (!IsOrderedByVirtualTick(m_events))
                    {
                        m_events = m_trackData
                            .SelectMany(x => x.Events)
                            .OrderBy(x => x.VirtualTick)
                            .ToArray();
                    }
                    m_verifiedTickVersion = tickVersion;
                }
                return m_events;
            }
        }

        private static bool IsOrderedByVirtualTick(EventData[] events)
        {
            for (int i = 1; i < events.Length; i++)
            {
                if (events[i - 1].VirtualTick > events[i].VirtualTick)
                {
                    return false;
                }
            }
            return true;
        }

        private void NoteAdded(object sender, EventArgs e)
        {
            m_eventsDirty = true;
            TriggerEventAdded(null);
        }

        private void NoteRemoved(object sender, EventArgs e)
        {
            m_eventsDirty = true;
            TriggerEventRemoved(null);
        }

        private void TriggerEventAdded(EventData eventData)
        {
            EventAdded?.Invoke(this, null);
        }

        private void TriggerEventRemoved(EventData eventData)
        {
            EventRemoved?.Invoke(this, null);
        }
    }
}
