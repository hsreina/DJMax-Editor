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
                TrackData[] snapshot = m_trackSnapshot;
                int max = 0;
                for (int i = 0; i < snapshot.Length; i++)
                {
                    int trackMax = snapshot[i].MaxTick;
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
                return (UInt16)m_trackSnapshot.Length;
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
            return ((IEnumerable<TrackData>)m_trackSnapshot).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return m_trackSnapshot.GetEnumerator();
        }

        #endregion // IEnumerable

        public void Clear()
        {
            lock (_sync)
            {
                for (int i = 0; i < m_trackData.Count; i++)
                {
                    m_trackData[i].EventAdded -= NoteAdded;
                    m_trackData[i].EventRemoved -= NoteRemoved;
                }
                m_trackData.Clear();
                m_trackSnapshot = Array.Empty<TrackData>();
                m_events = Array.Empty<EventData>();
                m_eventsDirty = false;
            }
        }

        public TrackData GetTrackAtIndex(UInt32 trackIndex)
        {
            TrackData[] snapshot = m_trackSnapshot;
            if (trackIndex < (UInt32)snapshot.Length)
            {
                return snapshot[(int)trackIndex];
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
            lock (_sync)
            {
                trackData.EventAdded += NoteAdded;
                trackData.EventRemoved += NoteRemoved;
                m_trackData.Add(trackData);
                m_trackSnapshot = m_trackData.ToArray();
                m_eventsDirty = true;
            }
        }

        internal void MarkEventsDirty()
        {
            lock (_sync)
            {
                m_eventsDirty = true;
            }
        }

        private readonly object _sync = new object();

        private readonly List<TrackData> m_trackData = new List<TrackData>();

        private volatile TrackData[] m_trackSnapshot = Array.Empty<TrackData>();

        private EventData[] m_events = Array.Empty<EventData>();

        private bool m_eventsDirty;

        private long m_verifiedTickVersion = -1;

        public EventData[] Events
        {
            get
            {
                lock (_sync)
                {
                    long tickVersion = EventData.TickMutationVersion;
                    if (m_eventsDirty)
                    {
                        m_events = m_trackSnapshot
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
                            m_events = m_trackSnapshot
                                .SelectMany(x => x.Events)
                                .OrderBy(x => x.VirtualTick)
                                .ToArray();
                        }
                        m_verifiedTickVersion = tickVersion;
                    }
                    return m_events;
                }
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
            lock (_sync)
            {
                m_eventsDirty = true;
            }
            TriggerEventAdded(null);
        }

        private void NoteRemoved(object sender, EventArgs e)
        {
            lock (_sync)
            {
                m_eventsDirty = true;
            }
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
