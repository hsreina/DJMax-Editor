using System;
using System.Collections.Generic;

namespace DJMaxEditor.DJMax
{
    public class Player
    {
        private const float DefaultTempo = 120.0f;

        #region public definitions

        /// <summary>
        /// Event triggered when an EventData event occur
        /// </summary>
        public OnEventDelegate OnEvent { get; set; }

        /// <summary>
        /// Event triggered when play status changed
        /// </summary>
        public OnStatusChangeDelegate OnStatusChange { get; set; }

        public delegate void OnEventDelegate(EventData eventData, uint track, EventType eventType, byte pan = 0);

        public delegate void OnStatusChangeDelegate(object sender);

        public bool IsReady { get { lock (_sync) { return m_playerData != null; } } }

        public bool IsPaused { get { lock (_sync) { return m_isPaused; } } }

        public bool IsStopped { get { lock (_sync) { return m_isStopped; } } }

        public bool IsPlaying { get { lock (_sync) { return !m_isPaused && !m_isStopped; } } }

        public Player()
        {
            m_timer = new CustomTimer();
            Reset();
        }

        public void LoadPlayerData(PlayerData playerData)
        {
            lock (_sync)
            {
                m_playerData = playerData;
                ResetLocked();
            }
            TriggerStatusChange();
        }

        // Reset the player
        public void Reset()
        {
            lock (_sync)
            {
                ResetLocked();
            }
            TriggerStatusChange();
        }

        private void ResetLocked()
        {
            m_curEventIdx = 0;
            m_curTick = 0;
            m_lastDrainedTick = -1;
            m_curMsTime = 0.0;
            m_leftMsTime = 0.0;
            m_stopRemainingMs = 0.0;
            m_lastTriggeredStopTick = -1;
            m_cachedEvents = null;
            SetTempoLocked(SanitizeTempo(m_playerData?.Tempo ?? DefaultTempo));
            m_isStopped = true;
            m_isPaused = false;
        }

        // Play from tick (keysound check / play-from-spot). Events strictly before
        // the target are applied silently - tempo and volume catch up, notes do not
        // fire - so seeking mid-chart does not dump every keysound up to that point.
        public void Play(int tick)
        {
            List<PendingEvent> pending = null;
            lock (_sync)
            {
                if (m_playerData == null)
                {
                    return;
                }

                m_timer.Reset();
                ResetMsTime();

                m_curEventIdx = 0;
                m_cachedEvents = null;
                m_curTick = Math.Max(0, tick);
                m_lastDrainedTick = m_curTick - 1;
                m_stopRemainingMs = 0.0;
                m_lastTriggeredStopTick = m_curTick - 1;
                SetTempoLocked(SanitizeTempo(m_playerData?.Tempo ?? DefaultTempo));
                // Integrates wall-clock ms across tempo changes and stops while skipping notes.
                m_curMsTime = CatchUpToCurrentTick(ref pending);

                m_isPaused = false;
                m_isStopped = false;
            }
            DispatchPendingEvents(pending);
            TriggerStatusChange();
        }

        // Pause the player
        public void Pause()
        {
            bool changed = false;
            lock (_sync)
            {
                if (m_playerData == null || m_isPaused || m_isStopped)
                {
                    return;
                }

                m_isPaused = true;
                changed = true;
            }
            if (changed)
            {
                TriggerStatusChange();
            }
        }

        // Resume the player
        public void Resume()
        {
            bool changed = false;
            lock (_sync)
            {
                if (m_playerData == null || !m_isPaused || m_isStopped)
                {
                    return;
                }

                // Preserve sub-tick remainder in m_leftMsTime so pausing does not drift timing.
                m_beforeMsTime = m_timer.GetMsTimePrecise();

                m_isPaused = false;
                changed = true;
            }
            if (changed)
            {
                TriggerStatusChange();
            }
        }

        // Update player timer
        public void Update()
        {
            List<PendingEvent> pending = null;
            bool reachedEnd = false;
            lock (_sync)
            {
                if (m_playerData == null || m_isPaused || m_isStopped)
                {
                    return;
                }

                int maxTick = m_playerData.MaxTick;
                double curMs = m_timer.GetMsTimePrecise();
                double msInterval = m_timer.GetTimeIntervaluePrecise(curMs, m_beforeMsTime);
                m_beforeMsTime = curMs;
                m_leftMsTime += msInterval;
                m_curMsTime += msInterval;

                // Advance across mid-frame tempo changes and chart stops (BMS #STOP / EZFF StopTime)
                // so a single frame spanning a gimmick integrates both before and after accurately.
                int guardIterations = 0;
                while (guardIterations++ < 64)
                {
                    // 1. Drain any stop sitting right on m_curTick before advancing further.
                    if (m_stopRemainingMs <= 0.0 && m_lastTriggeredStopTick < m_curTick)
                    {
                        double stopAtCurrentMs = ResolveStopMsAtTickLocked(m_curTick);
                        if (stopAtCurrentMs > 0.0)
                        {
                            DrainEvents(playNotes: true, upToTick: Math.Min(m_curTick, maxTick), ref pending);
                            if (m_isStopped || m_isPaused)
                            {
                                break;
                            }
                            // Re-resolve using the tempo active after events at m_curTick drained.
                            m_stopRemainingMs = ResolveStopMsAtTickLocked(m_curTick);
                            m_lastTriggeredStopTick = m_curTick;
                        }
                    }

                    // 2. If currently frozen inside a stop, consume elapsed ms without advancing ticks.
                    if (m_stopRemainingMs > 0.0)
                    {
                        double consumed = Math.Min(m_leftMsTime, m_stopRemainingMs);
                        m_stopRemainingMs -= consumed;
                        m_leftMsTime -= consumed;
                        if (m_stopRemainingMs > 1e-6)
                        {
                            break;
                        }
                        m_stopRemainingMs = 0.0;
                    }

                    if (m_leftMsTime < m_period || m_period <= 0.0)
                    {
                        break;
                    }

                    double rawTicks = m_leftMsTime / m_period;
                    if (double.IsNaN(rawTicks) || rawTicks <= 0.0)
                    {
                        break;
                    }
                    long ticksAvailable = (double.IsInfinity(rawTicks) || rawTicks >= int.MaxValue)
                        ? int.MaxValue
                        : (long)rawTicks;
                    if (ticksAvailable <= 0)
                    {
                        break;
                    }

                    long targetTickLong = Math.Min((long)int.MaxValue, (long)m_curTick + ticksAvailable);
                    int cappedTarget = (int)Math.Min(targetTickLong, maxTick);
                    int nextTempoTick = FindNextTempoTick(m_curTick, cappedTarget);
                    int nextStopTick = FindNextStopTickLocked(m_curTick, cappedTarget);

                    int nextBoundaryTick = -1;
                    if (nextTempoTick > m_curTick && nextTempoTick <= targetTickLong)
                    {
                        nextBoundaryTick = nextTempoTick;
                    }
                    if (nextStopTick > m_curTick && nextStopTick <= targetTickLong &&
                        (nextBoundaryTick < 0 || nextStopTick < nextBoundaryTick))
                    {
                        nextBoundaryTick = nextStopTick;
                    }

                    if (nextBoundaryTick > m_curTick)
                    {
                        long delta = nextBoundaryTick - m_curTick;
                        m_curTick = nextBoundaryTick;
                        m_leftMsTime -= delta * m_period;
                        if (m_leftMsTime < 0.0)
                        {
                            m_leftMsTime = 0.0;
                        }
                        DrainEvents(playNotes: true, upToTick: m_curTick, ref pending);
                        if (m_isStopped || m_isPaused)
                        {
                            break;
                        }
                        if (nextStopTick == nextBoundaryTick && m_lastTriggeredStopTick < nextBoundaryTick)
                        {
                            double stopMs = ResolveStopMsAtTickLocked(nextBoundaryTick);
                            if (stopMs > 0.0)
                            {
                                m_stopRemainingMs = stopMs;
                                m_lastTriggeredStopTick = nextBoundaryTick;
                            }
                        }
                        continue;
                    }

                    long advance = Math.Min(ticksAvailable, (long)int.MaxValue - m_curTick);
                    m_curTick += (int)advance;
                    m_leftMsTime -= advance * m_period;
                    if (m_leftMsTime < 0.0)
                    {
                        m_leftMsTime = 0.0;
                    }
                    break;
                }

                // Always drain events up to the chart end before transitioning to Stopped so
                // notes sitting on tick 0 or exactly on MaxTick fire, and never drain after
                // Reset() (which would re-trigger tick 0 notes at end-of-chart).
                if (!m_isStopped && !m_isPaused)
                {
                    int drainLimit = Math.Min(m_curTick, maxTick);
                    DrainEvents(playNotes: true, upToTick: drainLimit, ref pending);
                    if (!m_isStopped && !m_isPaused && m_curTick > maxTick)
                    {
                        reachedEnd = true;
                    }
                }
            }

            DispatchPendingEvents(pending);

            if (reachedEnd)
            {
                bool notifyReset = false;
                lock (_sync)
                {
                    if (!m_isStopped && !m_isPaused && m_playerData != null && m_curTick > m_playerData.MaxTick)
                    {
                        ResetLocked();
                        notifyReset = true;
                    }
                }
                if (notifyReset)
                {
                    TriggerStatusChange();
                }
            }
        }

        // Set the player tempo (rejects zero, negative, NaN, and Infinity)
        public void SetTempo(float tempo)
        {
            lock (_sync)
            {
                SetTempoLocked(tempo);
            }
        }

        private void SetTempoLocked(float tempo)
        {
            if (float.IsNaN(tempo) || float.IsInfinity(tempo) || tempo <= 0.0f)
            {
                return;
            }

            m_period = 60000.0 / ((double)tempo * 48.0);
            m_curTempo = tempo;
        }

        // Retrieve the current tick
        public int GetCurrentTick()
        {
            lock (_sync)
            {
                return m_curTick;
            }
        }

        /// <summary>
        /// The playhead position including the sub-tick remainder the sequencer already
        /// carries plus bounded live sub-millisecond interpolation between 1 ms sequencer
        /// ticks so high-refresh displays (144/240 Hz) glide smoothly without stepping.
        /// </summary>
        public double GetCurrentTickExact()
        {
            lock (_sync)
            {
                if (m_stopRemainingMs > 1e-6)
                {
                    return m_curTick;
                }
                double leftMs = m_leftMsTime;
                if (!m_isPaused && !m_isStopped && m_period > 0.0)
                {
                    double liveDelta = m_timer.GetTimeIntervaluePrecise(
                        m_timer.GetMsTimePrecise(),
                        m_beforeMsTime);
                    if (liveDelta > 0.0)
                    {
                        leftMs += Math.Min(liveDelta, 8.0);
                    }
                }
                double fraction = m_period > 0.0 ? leftMs / m_period : 0.0;
                if (fraction <= 0.0)
                {
                    return m_curTick;
                }
                if (fraction >= 1.0)
                {
                    return (!m_isPaused && !m_isStopped)
                        ? m_curTick + Math.Min(fraction, 2.0)
                        : m_curTick;
                }
                return m_curTick + fraction;
            }
        }

        // Retrieve the current ms time
        public long GetCurrentMsTime()
        {
            lock (_sync)
            {
                return (long)m_curMsTime;
            }
        }

        #endregion // public definitions

        #region private definitions

        private readonly object _sync = new object();

        private bool m_isPaused;

        private bool m_isStopped = true;

        private int m_curTick;

        private int m_lastDrainedTick = -1;

        private long m_curEventIdx;

        private EventData[] m_cachedEvents;

        private double m_beforeMsTime;

        private double m_leftMsTime;

        private double m_stopRemainingMs;

        private int m_lastTriggeredStopTick = -1;

        private double m_period;

        private double m_curMsTime;

        private float m_curTempo;

        private PlayerData m_playerData;

        private CustomTimer m_timer;

        private static float SanitizeTempo(float tempo)
        {
            if (float.IsNaN(tempo) || float.IsInfinity(tempo) || tempo <= 0.0f)
            {
                return DefaultTempo;
            }
            return tempo;
        }

        private void TriggerStatusChange()
        {
            OnStatusChange?.Invoke(this);
        }

        // Reset the ms timer
        private void ResetMsTime()
        {
            m_beforeMsTime = m_timer.GetMsTimePrecise();
            m_leftMsTime = 0.0;
        }

        private int FindNextStopTickLocked(int afterTick, int maxTickInclusive)
        {
            var stops = m_playerData?.Stops;
            if (stops == null || stops.Count == 0 || afterTick >= maxTickInclusive)
            {
                return -1;
            }

            int best = -1;
            for (int i = 0; i < stops.Count; i++)
            {
                ChartStopEvent stop = stops[i];
                if (stop == null || !stop.HasPositiveDuration)
                {
                    continue;
                }
                int t = stop.Tick;
                if (t > afterTick && t <= maxTickInclusive && t > m_lastTriggeredStopTick)
                {
                    if (best < 0 || t < best)
                    {
                        best = t;
                    }
                }
            }
            return best;
        }

        private double ResolveStopMsAtTickLocked(int tick)
        {
            var stops = m_playerData?.Stops;
            if (stops == null || stops.Count == 0)
            {
                return 0.0;
            }

            double totalMs = 0.0;
            for (int i = 0; i < stops.Count; i++)
            {
                ChartStopEvent stop = stops[i];
                if (stop != null && stop.HasPositiveDuration && stop.Tick == tick)
                {
                    double ms = stop.ResolveDurationMs(m_curTempo);
                    if (ms > 0.0 && !double.IsNaN(ms) && !double.IsInfinity(ms))
                    {
                        totalMs += ms;
                    }
                }
            }
            return totalMs;
        }

        private int FindNextTempoTick(int afterTick, int maxTickInclusive)
        {
            var events = m_playerData?.Tracks?.Events;
            if (events == null || events.Length == 0 || afterTick >= maxTickInclusive)
            {
                return -1;
            }

            SyncEventCursor(events);
            for (long i = m_curEventIdx; i < events.Length; i++)
            {
                var ev = events[(int)i];
                if (ev == null)
                {
                    continue;
                }
                if (ev.Tick > maxTickInclusive)
                {
                    break;
                }
                if (ev.Tick > afterTick &&
                    ev.EventType == EventType.Tempo &&
                    ev.Tempo > 0.0f &&
                    !float.IsNaN(ev.Tempo) &&
                    !float.IsInfinity(ev.Tempo))
                {
                    return ev.Tick;
                }
            }
            return -1;
        }

        private void SyncEventCursor(EventData[] events)
        {
            if (ReferenceEquals(events, m_cachedEvents))
            {
                return;
            }

            m_cachedEvents = events;
            // Reposition cursor after an edit rebuilt Tracks.Events so we never skip
            // upcoming events or re-fire ticks already drained.
            int minTick = m_lastDrainedTick + 1;
            int low = 0;
            int high = events.Length;
            while (low < high)
            {
                int mid = low + ((high - low) / 2);
                EventData ev = events[mid];
                if (ev == null || ev.Tick < minTick)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }
            m_curEventIdx = low;
        }

        private struct PendingEvent
        {
            public EventData Event;
            public uint TrackIndex;
            public EventType Type;
            public byte Pan;
        }

        private void DispatchPendingEvents(List<PendingEvent> pending)
        {
            if (pending == null || pending.Count == 0)
            {
                return;
            }

            OnEventDelegate handler = OnEvent;
            if (handler == null)
            {
                return;
            }

            for (int i = 0; i < pending.Count; i++)
            {
                PendingEvent item = pending[i];
                handler(item.Event, item.TrackIndex, item.Type, item.Pan);
                if (IsStopped || IsPaused)
                {
                    return;
                }
            }
        }

        /// <summary>
        /// Advances the event cursor up to <see cref="m_curTick"/> without firing notes.
        /// Returns the integrated song time in ms at the seek point (tempo-aware).
        /// </summary>
        private long CatchUpToCurrentTick(ref List<PendingEvent> pending)
        {
            if (m_playerData == null || m_playerData.Tracks == null)
            {
                Logs.Write("PlayerData is null");
                return 0;
            }

            var events = m_playerData.Tracks.Events;
            if (events == null)
            {
                return 0;
            }

            m_cachedEvents = events;
            double elapsedMs = 0.0;
            int lastTick = 0;

            while (m_curEventIdx < events.Length)
            {
                var scoreEvent = events[(int)m_curEventIdx];
                if (scoreEvent == null)
                {
                    m_curEventIdx++;
                    continue;
                }
                // Stop BEFORE events at m_curTick so notes sitting right on the start/seek
                // tick (including tick 0) fire normally on the first Update() instead of
                // being silently skipped.
                if (scoreEvent.Tick >= m_curTick)
                {
                    break;
                }

                switch (scoreEvent.EventType)
                {
                    case EventType.Note:
                        // Notes strictly before m_curTick are restored by the shell with a
                        // sample offset (BGM / long pads).
                        break;
                    case EventType.Tempo:
                        elapsedMs += (scoreEvent.Tick - lastTick) * m_period;
                        lastTick = scoreEvent.Tick;
                        if (scoreEvent.Tempo > 0.0f && !float.IsNaN(scoreEvent.Tempo) && !float.IsInfinity(scoreEvent.Tempo))
                        {
                            SetTempoLocked(scoreEvent.Tempo);
                        }
                        break;
                    case EventType.Volume:
                        HandlePlayEvent(scoreEvent.TrackId, scoreEvent, 0, ref pending);
                        break;
                }

                m_curEventIdx++;
            }

            elapsedMs += (m_curTick - lastTick) * m_period;

            // Include durations of any stops strictly before m_curTick using the exact
            // tempo active at each stop tick so audio seek offsets & BGA stay aligned.
            if (m_playerData.Stops != null && m_playerData.Stops.Count > 0 && m_curTick > 0)
            {
                var timeMap = DJMaxEditor.Modes.TempoTimeMap.Build(m_playerData);
                elapsedMs = timeMap.TickToMs(m_curTick);
            }

            // Pre-apply any tempo event sitting exactly at m_curTick without advancing
            // m_curEventIdx, so the very first Update() step uses the right period
            // while Note/Volume events at m_curTick still drain normally.
            for (long peek = m_curEventIdx; peek < events.Length; peek++)
            {
                var scoreEvent = events[(int)peek];
                if (scoreEvent == null || scoreEvent.Tick > m_curTick)
                {
                    break;
                }
                if (scoreEvent.EventType == EventType.Tempo &&
                    scoreEvent.Tempo > 0.0f &&
                    !float.IsNaN(scoreEvent.Tempo) &&
                    !float.IsInfinity(scoreEvent.Tempo))
                {
                    SetTempoLocked(scoreEvent.Tempo);
                }
            }

            if (double.IsNaN(elapsedMs) || double.IsInfinity(elapsedMs) || elapsedMs < 0.0)
            {
                return 0;
            }
            return elapsedMs >= long.MaxValue ? long.MaxValue : (long)elapsedMs;
        }

        private void DrainEvents(bool playNotes, int upToTick, ref List<PendingEvent> pending)
        {
            if (m_playerData == null || m_playerData.Tracks == null || m_isStopped || m_isPaused)
            {
                return;
            }

            var events = m_playerData.Tracks.Events;
            if (events == null)
            {
                return;
            }

            SyncEventCursor(events);

            while (m_curEventIdx < events.Length)
            {
                if (m_isStopped || m_isPaused)
                {
                    return;
                }

                var scoreEvent = events[(int)m_curEventIdx];
                if (scoreEvent == null)
                {
                    m_curEventIdx++;
                    continue;
                }

                if (scoreEvent.Tick > upToTick)
                {
                    break;
                }

                if (playNotes ||
                    scoreEvent.EventType == EventType.Tempo ||
                    scoreEvent.EventType == EventType.Volume)
                {
                    HandlePlayEvent(scoreEvent.TrackId, scoreEvent, upToTick - scoreEvent.Tick, ref pending);
                }

                m_curEventIdx++;
            }

            if (upToTick > m_lastDrainedTick)
            {
                m_lastDrainedTick = upToTick;
            }
        }

        private void HandlePlayEvent(uint trackIndex, EventData eventData, int elapsedTick, ref List<PendingEvent> pending)
        {
            switch (eventData.EventType)
            {
                case EventType.Note:
                    if (pending == null) pending = new List<PendingEvent>(8);
                    pending.Add(new PendingEvent
                    {
                        Event = eventData,
                        TrackIndex = trackIndex,
                        Type = EventType.Note,
                        Pan = eventData.Pan
                    });
                    break;
                case EventType.Tempo:
                    if (eventData.Tempo > 0.0f && !float.IsNaN(eventData.Tempo) && !float.IsInfinity(eventData.Tempo))
                    {
                        SetTempoLocked(eventData.Tempo);
                    }
                    break;
                case EventType.Volume:
                    if (pending == null) pending = new List<PendingEvent>(8);
                    pending.Add(new PendingEvent
                    {
                        Event = eventData,
                        TrackIndex = trackIndex,
                        Type = EventType.Volume,
                        Pan = 0
                    });
                    break;
            }
        }

        #endregion // private definitions
    }
}
