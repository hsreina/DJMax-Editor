using System;
using System.Collections.Generic;
using DJMaxEditor.DJMax;

namespace DJMaxEditor.Modes
{
    /// <summary>
    /// Immutable piecewise-linear tempo segment mapping native chart ticks (48 ticks/beat)
    /// to wall-clock milliseconds, matching <c>Player.SetTempo</c>, <c>BgaClockMap</c>, and
    /// chart stop gimmicks (BMS <c>#STOP</c> / EZFF <c>StopTime</c>).
    /// </summary>
    public readonly struct TempoSegment
    {
        public TempoSegment(
            double startNativeTick,
            double startMs,
            double bpm,
            double msPerNativeTick)
            : this(startNativeTick, startMs, startMs, bpm, msPerNativeTick)
        {
        }

        public TempoSegment(
            double startNativeTick,
            double entryMs,
            double startMs,
            double bpm,
            double msPerNativeTick)
        {
            StartNativeTick = startNativeTick;
            EntryMs = entryMs;
            StartMs = startMs;
            Bpm = bpm;
            MsPerNativeTick = msPerNativeTick;
        }

        public double StartNativeTick { get; }

        /// <summary>Wall-clock time upon arriving at <see cref="StartNativeTick"/> (before any stop at this tick).</summary>
        public double EntryMs { get; }

        /// <summary>Wall-clock time upon departing <see cref="StartNativeTick"/> (after any stop at this tick).</summary>
        public double StartMs { get; }

        public double StopDurationMs => Math.Max(0.0, StartMs - EntryMs);

        public double Bpm { get; }

        public double MsPerNativeTick { get; }
    }

    /// <summary>
    /// Resolved wall-clock stop interval where the chart clock freezes at <see cref="NativeTick"/>
    /// from <see cref="StartMs"/> to <see cref="EndMs"/>.
    /// </summary>
    public readonly struct StopSegment
    {
        public StopSegment(double nativeTick, double startMs, double durationMs)
        {
            NativeTick = nativeTick;
            StartMs = startMs;
            DurationMs = durationMs;
        }

        public double NativeTick { get; }
        public double StartMs { get; }
        public double DurationMs { get; }
        public double EndMs => StartMs + DurationMs;
    }

    /// <summary>
    /// Authoritative chart tick &lt;-&gt; millisecond clock map built from <see cref="PlayerData"/>
    /// tempo events and optional <see cref="PlayerData.Stops"/>. Shared across VSRG preview
    /// (X-Mod / C-Mod scroll, hit timing, key beams), audio waveform alignment, and vertical
    /// chart editing surfaces without any desktop UI dependency.
    /// </summary>
    public sealed class TempoTimeMap
    {
        public const double NativeTicksPerBeat = 48.0;
        public const double DefaultBpm = 120.0;

        private readonly TempoSegment[] _segments;
        private readonly StopSegment[] _stops;

        private TempoTimeMap(TempoSegment[] segments, StopSegment[] stops, int nativeTicksPerMeasure)
        {
            _segments = segments;
            _stops = stops ?? Array.Empty<StopSegment>();
            NativeTicksPerMeasure = nativeTicksPerMeasure > 0 ? nativeTicksPerMeasure : 192;
        }

        public int NativeTicksPerMeasure { get; }

        public int SegmentCount => _segments.Length;

        public IReadOnlyList<TempoSegment> Segments => _segments;

        public IReadOnlyList<StopSegment> Stops => _stops;

        public bool HasStops => _stops.Length > 0;

        public double InitialBpm => _segments[0].Bpm;

        public static TempoTimeMap Build(PlayerData model)
        {
            double initialBpm = (model != null && model.Tempo > 0f && !float.IsNaN(model.Tempo) && !float.IsInfinity(model.Tempo))
                ? model.Tempo
                : DefaultBpm;
            int tpm = (model != null && model.TickPerMinute > 0) ? model.TickPerMinute : 192;

            var tempoByTick = new SortedDictionary<int, double>();
            EventData[] events = model?.Tracks?.Events;
            if (events != null && events.Length > 0)
            {
                for (int i = 0; i < events.Length; i++)
                {
                    EventData ev = events[i];
                    if (ev != null && ev.EventType == EventType.Tempo && ev.Tempo > 0f &&
                        !float.IsNaN(ev.Tempo) && !float.IsInfinity(ev.Tempo))
                    {
                        int vtick = Math.Max(0, ev.VirtualTick);
                        tempoByTick[vtick] = ev.Tempo;
                    }
                }
            }

            var stopsByTick = new SortedDictionary<int, List<ChartStopEvent>>();
            if (model?.Stops != null && model.Stops.Count > 0)
            {
                for (int i = 0; i < model.Stops.Count; i++)
                {
                    ChartStopEvent stop = model.Stops[i];
                    if (stop == null || !stop.HasPositiveDuration)
                    {
                        continue;
                    }
                    int vtick = Math.Max(0, stop.VirtualTick);
                    List<ChartStopEvent> bucket;
                    if (!stopsByTick.TryGetValue(vtick, out bucket))
                    {
                        bucket = new List<ChartStopEvent>(1);
                        stopsByTick[vtick] = bucket;
                    }
                    bucket.Add(stop);
                }
            }

            var allVticks = new SortedSet<int>();
            foreach (int vt in tempoByTick.Keys) allVticks.Add(vt);
            foreach (int vt in stopsByTick.Keys) allVticks.Add(vt);

            double curBpm = initialBpm;
            double curMsPerTick = MsPerNativeTick(curBpm);
            double curTick = 0.0;
            double curMs = 0.0;

            var segments = new List<TempoSegment>(allVticks.Count + 1);
            var resolvedStops = new List<StopSegment>(stopsByTick.Count);

            // Handle tick 0 (if a tempo change and/or stop sits directly on tick 0).
            if (tempoByTick.TryGetValue(0, out double bpmAtZero))
            {
                curBpm = bpmAtZero;
                curMsPerTick = MsPerNativeTick(curBpm);
            }

            double zeroStopMs = ResolveStopBucketMs(stopsByTick, 0, curBpm);
            if (zeroStopMs > 0.0)
            {
                resolvedStops.Add(new StopSegment(0.0, 0.0, zeroStopMs));
                segments.Add(new TempoSegment(0.0, 0.0, zeroStopMs, curBpm, curMsPerTick));
                curMs = zeroStopMs;
            }
            else
            {
                segments.Add(new TempoSegment(0.0, 0.0, 0.0, curBpm, curMsPerTick));
            }

            foreach (int vtick in allVticks)
            {
                if (vtick <= 0) continue;

                double tick = vtick / (double)EventData.VirtualTickSize;
                double entryMs = curMs + ((tick - curTick) * curMsPerTick);

                if (tempoByTick.TryGetValue(vtick, out double newBpm))
                {
                    curBpm = newBpm;
                    curMsPerTick = MsPerNativeTick(curBpm);
                }

                double stopMs = ResolveStopBucketMs(stopsByTick, vtick, curBpm);
                double departMs = entryMs + stopMs;
                if (stopMs > 0.0)
                {
                    resolvedStops.Add(new StopSegment(tick, entryMs, stopMs));
                }

                segments.Add(new TempoSegment(tick, entryMs, departMs, curBpm, curMsPerTick));
                curTick = tick;
                curMs = departMs;
            }

            return new TempoTimeMap(segments.ToArray(), resolvedStops.ToArray(), tpm);
        }

        private static double ResolveStopBucketMs(
            SortedDictionary<int, List<ChartStopEvent>> stopsByTick,
            int vtick,
            double bpm)
        {
            if (!stopsByTick.TryGetValue(vtick, out List<ChartStopEvent> bucket))
            {
                return 0.0;
            }

            double total = 0.0;
            for (int i = 0; i < bucket.Count; i++)
            {
                double ms = bucket[i].ResolveDurationMs(bpm);
                if (ms > 0.0 && !double.IsNaN(ms) && !double.IsInfinity(ms))
                {
                    total += ms;
                }
            }
            return total;
        }

        public double TickToMs(double nativeTick)
        {
            if (nativeTick < 0.0)
            {
                return nativeTick * _segments[0].MsPerNativeTick;
            }

            int idx = FindSegmentByTick(nativeTick);
            TempoSegment seg = _segments[idx];
            double delta = nativeTick - seg.StartNativeTick;
            if (delta <= 1e-9)
            {
                // Events sitting exactly at a stop tick trigger on arrival (EntryMs),
                // before the freeze begins.
                return seg.EntryMs;
            }
            return seg.StartMs + (delta * seg.MsPerNativeTick);
        }

        public double MsToTick(double ms)
        {
            if (ms <= 0.0)
            {
                return ms / _segments[0].MsPerNativeTick;
            }

            int idx = FindSegmentByMs(ms);
            TempoSegment seg = _segments[idx];
            if (ms <= seg.StartMs)
            {
                // Wall-clock is inside [EntryMs, StartMs]: clock stays frozen at StartNativeTick.
                return seg.StartNativeTick;
            }
            return seg.StartNativeTick + ((ms - seg.StartMs) / seg.MsPerNativeTick);
        }

        public double BpmAtTick(double nativeTick)
        {
            if (nativeTick <= 0.0)
            {
                return _segments[0].Bpm;
            }
            return _segments[FindSegmentByTick(nativeTick)].Bpm;
        }

        private int FindSegmentByTick(double nativeTick)
        {
            int low = 0;
            int high = _segments.Length - 1;
            while (low < high)
            {
                int mid = (low + high + 1) >> 1;
                if (_segments[mid].StartNativeTick <= nativeTick)
                {
                    low = mid;
                }
                else
                {
                    high = mid - 1;
                }
            }
            return low;
        }

        private int FindSegmentByMs(double ms)
        {
            int low = 0;
            int high = _segments.Length - 1;
            while (low < high)
            {
                int mid = (low + high + 1) >> 1;
                if (_segments[mid].EntryMs <= ms)
                {
                    low = mid;
                }
                else
                {
                    high = mid - 1;
                }
            }
            return low;
        }

        private static double MsPerNativeTick(double bpm)
        {
            return 60000.0 / (Math.Max(1.0, bpm) * NativeTicksPerBeat);
        }
    }
}
