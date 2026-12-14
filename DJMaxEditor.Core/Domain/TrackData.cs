using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DJMaxEditor.DJMax
{
    /// <summary>
    /// Tracks informations
    /// </summary>
    public class TrackData
    {
        /// <summary>
        /// The displayed track name
        /// </summary>
        public string DisplayedTrackName { get; set; }

        /// <summary>
        /// Actual volume on the track (not saved in the *.pt)
        /// </summary>
        public float Volume
        {
            get { return m_volume; }
            set { m_volume = value; }
        }

        /// <summary>
        /// List of event Events, ordered by tick.
        ///
        /// The renderers and writers enumerate every track repeatedly (the paint
        /// loop hits all of them on every frame), so this hands out an immutable
        /// cached snapshot instead of a lazy OrderBy. Access is synchronized so
        /// the background playback sequencer can read safely while the UI thread
        /// edits the chart.
        /// </summary>
        public IEnumerable<EventData> Events
        {
            get
            {
                lock (_sync)
                {
                    List<EventData> ordered = m_orderedEvents;
                    long tickVersion = EventData.TickMutationVersion;
                    if (m_orderDirty)
                    {
                        ordered = m_events.OrderBy(x => x.VirtualTick).ToList();
                        m_orderedEvents = ordered;
                        m_orderDirty = false;
                        m_verifiedTickVersion = tickVersion;
                        RecomputeMaxEventVirtualDurationLocked(ordered, EventData.DurationMutationVersion);
                    }
                    else if (m_verifiedTickVersion != tickVersion)
                    {
                        if (!IsOrderedByVirtualTick(ordered))
                        {
                            ordered = m_events.OrderBy(x => x.VirtualTick).ToList();
                            m_orderedEvents = ordered;
                        }
                        m_verifiedTickVersion = tickVersion;
                    }
                    return ordered;
                }
            }
            private set
            {
                lock (_sync)
                {
                    m_orderedEvents = (value as List<EventData>) ?? new List<EventData>();
                    m_orderDirty = false;
                    m_verifiedTickVersion = EventData.TickMutationVersion;
                    RecomputeMaxEventVirtualDurationLocked(m_orderedEvents, EventData.DurationMutationVersion);
                }
            }
        }

        /// <summary>
        /// Maximum VirtualDuration across all events in this track (cached against
        /// EventData.DurationMutationVersion) so renderers can binary-search visible events
        /// without missing long hold notes that start left of the viewport.
        /// </summary>
        public int MaxEventVirtualDuration
        {
            get
            {
                lock (_sync)
                {
                    long durVersion = EventData.DurationMutationVersion;
                    if (m_maxDurationDirty || m_verifiedDurationVersion != durVersion)
                    {
                        RecomputeMaxEventVirtualDurationLocked(m_events, durVersion);
                    }
                    return m_maxEventVirtualDuration;
                }
            }
        }

        /// <summary>
        /// Track index
        /// </summary>
        public uint Idx { get; set; }

        /// <summary>
        /// Maximum end tick across all events in this track, including long-note durations
        /// (<c>VirtualTick + VirtualDuration</c> for <see cref="EventType.Note"/>). Cached against
        /// tick and duration mutation versions so playback reads are O(1) while in-place edits
        /// self-heal immediately.
        /// </summary>
        public int MaxTick
        {
            get
            {
                lock (_sync)
                {
                    long tickVersion = EventData.TickMutationVersion;
                    long durVersion = EventData.DurationMutationVersion;
                    if (m_maxTickDirty ||
                        m_verifiedMaxTickVersion != tickVersion ||
                        m_verifiedMaxTickDurationVersion != durVersion)
                    {
                        RecomputeMaxTickLocked(tickVersion, durVersion);
                    }
                    return _maxTick;
                }
            }
        }

        /// <summary>
        /// Initialize trackData with an index
        /// </summary>
        /// <param name="idx"></param>
        public TrackData(uint idx)
        {
            // actually fixed limit for all tracks
            //Events = new List<EventData>();
            m_events = new List<EventData>();
            Events = new List<EventData>();

            Idx = idx;

            Volume = 1;

            DisplayedTrackName = "Track " + idx;
        }

        /// <summary>
        /// The track name
        /// </summary>
        public string TrackName
        {
            get
            {
                return m_trackName;
            }
            set
            {

                if (String.IsNullOrEmpty(value))
                {
                    DisplayedTrackName = String.Format("Track {0}", Idx);
                }
                else
                {
                    DisplayedTrackName = String.Format("Track {0} - {1}", Idx, value);
                }

                m_trackName = value;
            }
        }

        public event EventHandler EventAdded;

        public event EventHandler EventRemoved;

        /// <summary>
        /// Add an event to the TrackData
        /// </summary>
        /// <param name="eventData"></param>
        public void AddEvent(EventData eventData)
        {
            if (eventData == null)
            {
                return;
            }

            lock (_sync)
            {
                eventData.TrackId = Idx;
                m_events.Add(eventData);
                UpdateOrderedListLocked();
            }
            TriggerEventAdded(eventData);
        }

        /// <summary>Add many events with one sort/notification. Used by large text chart imports.</summary>
        public void AddEvents(IEnumerable<EventData> eventData)
        {
            if (eventData == null) return;
            var additions = eventData.Where(x => x != null).ToList();
            if (additions.Count == 0) return;
            lock (_sync)
            {
                foreach (var item in additions)
                {
                    item.TrackId = Idx;
                }
                m_events.AddRange(additions);
                UpdateOrderedListLocked();
            }
            TriggerEventAdded(null);
        }

        /// <summary>
        /// Remove an event from the TrackData
        /// </summary>
        /// <param name="eventData"></param>
        public void RemoveEvent(EventData eventData)
        {
            if (eventData == null)
            {
                return;
            }
            lock (_sync)
            {
                if (!m_events.Remove(eventData))
                {
                    return;
                }
                UpdateOrderedListLocked();
            }
            TriggerEventRemoved(eventData);
        }

        /// <summary>Remove many events with one sort/notification.</summary>
        public void RemoveEvents(IEnumerable<EventData> eventData)
        {
            if (eventData == null)
            {
                return;
            }

            var toRemove = new HashSet<EventData>();
            foreach (var item in eventData)
            {
                if (item != null)
                {
                    toRemove.Add(item);
                }
            }
            if (toRemove.Count == 0)
            {
                return;
            }

            lock (_sync)
            {
                if (m_events.Count == 0)
                {
                    return;
                }
                int removed = m_events.RemoveAll(toRemove.Contains);
                if (removed == 0)
                {
                    return;
                }
                UpdateOrderedListLocked();
            }
            TriggerEventRemoved(null);
        }

        internal void NotifyEventsModified()
        {
            lock (_sync)
            {
                UpdateOrderedListLocked();
            }
        }

        private readonly object _sync = new object();

        private volatile float m_volume = 1f;

        private string m_trackName = null;

        private List<EventData> m_events;

        private List<EventData> m_orderedEvents = new List<EventData>();

        private bool m_orderDirty;

        private long m_verifiedTickVersion = -1;

        private int m_maxEventVirtualDuration;

        private bool m_maxDurationDirty = true;

        private long m_verifiedDurationVersion = -1;

        private bool m_maxTickDirty = true;

        private long m_verifiedMaxTickVersion = -1;

        private long m_verifiedMaxTickDurationVersion = -1;

        private int _maxTick = 0;

        private void RecomputeMaxEventVirtualDurationLocked(List<EventData> list, long durVersion)
        {
            int maxDur = 0;
            for (int i = 0; i < list.Count; i++)
            {
                int vd = list[i].VirtualDuration;
                if (vd > maxDur)
                {
                    maxDur = vd;
                }
            }
            m_maxEventVirtualDuration = maxDur;
            m_maxDurationDirty = false;
            m_verifiedDurationVersion = durVersion;
        }

        private static bool IsOrderedByVirtualTick(List<EventData> ordered)
        {
            for (int i = 1; i < ordered.Count; i++)
            {
                if (ordered[i - 1].VirtualTick > ordered[i].VirtualTick)
                {
                    return false;
                }
            }
            return true;
        }

        private void TriggerEventAdded(EventData eventData)
        {
            EventAdded?.Invoke(this, null);
        }

        private void TriggerEventRemoved(EventData eventData)
        {
            EventRemoved?.Invoke(this, null);
        }

        private void UpdateOrderedListLocked()
        {
            // Defer the re-sort to the next enumeration; add/remove bursts during
            // imports would otherwise sort once per event.
            m_orderDirty = true;
            m_maxDurationDirty = true;
            m_maxTickDirty = true;
        }

        private void RecomputeMaxTickLocked(long tickVersion, long durVersion)
        {
            int max = 0;
            for (int i = 0; i < m_events.Count; i++)
            {
                int end = EventEndTick(m_events[i]);
                if (end > max)
                {
                    max = end;
                }
            }
            _maxTick = max;
            m_maxTickDirty = false;
            m_verifiedMaxTickVersion = tickVersion;
            m_verifiedMaxTickDurationVersion = durVersion;
        }

        private static int EventEndTick(EventData ev)
        {
            if (ev == null)
            {
                return 0;
            }
            if (ev.EventType == EventType.Note && ev.VirtualDuration > 0)
            {
                long endVirtual = (long)ev.VirtualTick + ev.VirtualDuration;
                if (endVirtual <= 0)
                {
                    return 0;
                }
                long endTick = (endVirtual + EventData.VirtualTickSize - 1) / EventData.VirtualTickSize;
                return endTick > PlayerData.MaxSafeTick ? PlayerData.MaxSafeTick : (int)endTick;
            }
            return Math.Max(0, ev.Tick);
        }
    }
}
