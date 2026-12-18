using System;
using System.Collections.Generic;
using DJMaxEditor.DJMax;
using DJMaxEditor.Modes;

namespace DJMaxEditor.Preview
{
    /// <summary>
    /// Pre-projected VSRG note with precomputed native-tick and millisecond spans so
    /// high-refresh-rate playback paints via O(log N + visible) binary search with zero GC.
    /// </summary>
    internal readonly struct VsrgProjectedNote
    {
        public VsrgProjectedNote(
            EventData source,
            int laneIndex,
            int renderLayer,
            double startTick,
            double endTick,
            double startMs,
            double endMs,
            bool isLongNote)
        {
            Source = source;
            LaneIndex = laneIndex;
            RenderLayer = renderLayer;
            StartTick = startTick;
            EndTick = endTick;
            StartMs = startMs;
            EndMs = endMs;
            IsLongNote = isLongNote;
        }

        public EventData Source { get; }
        public int LaneIndex { get; }
        public int RenderLayer { get; }
        public double StartTick { get; }
        public double EndTick { get; }
        public double StartMs { get; }
        public double EndMs { get; }
        public bool IsLongNote { get; }
    }

    /// <summary>
    /// Immutable vertical-scrolling playfield projection built from a <see cref="PlayerData"/>
    /// chart and a resolved <see cref="VsrgModeProfile"/>.
    /// </summary>
    internal sealed class VsrgPlayfieldProjection
    {
        private VsrgPlayfieldProjection(
            VsrgModeProfile profile,
            TempoTimeMap timeMap,
            VsrgProjectedNote[] notes,
            double[] measureStartTicks,
            double maxDurationTicks,
            double maxDurationMs)
        {
            Profile = profile;
            TimeMap = timeMap;
            Notes = notes;
            MeasureStartTicks = measureStartTicks;
            MaxDurationTicks = maxDurationTicks;
            MaxDurationMs = maxDurationMs;
        }

        public VsrgModeProfile Profile { get; }
        public TempoTimeMap TimeMap { get; }
        public VsrgProjectedNote[] Notes { get; }
        public double[] MeasureStartTicks { get; }
        public double MaxDurationTicks { get; }
        public double MaxDurationMs { get; }

        public int NoteCount => Notes.Length;

        public static VsrgPlayfieldProjection Build(
            PlayerData model,
            VsrgGameStyle? styleOverride = null,
            int? keyCountOverride = null)
        {
            VsrgModeProfile profile = VsrgModeResolver.Resolve(model, styleOverride, keyCountOverride);
            TempoTimeMap timeMap = TempoTimeMap.Build(model);

            var list = new List<VsrgProjectedNote>(512);
            double maxDurTicks = 0.0;
            double maxDurMs = 0.0;
            double maxChartTick = 0.0;

            if (model != null && model.Tracks != null)
            {
                foreach (TrackData track in model.Tracks)
                {
                    if (track == null || track.Events == null)
                    {
                        continue;
                    }
                    VsrgLaneSpec lane;
                    if (!profile.TryGetLaneByTrack(track.Idx, out lane))
                    {
                        continue;
                    }

                    foreach (EventData ev in track.Events)
                    {
                        if (ev == null || ev.EventType != EventType.Note)
                        {
                            continue;
                        }

                        double startTick = ev.VirtualTick / (double)EventData.VirtualTickSize;
                        bool isLong = profile.IsLongNote(ev);
                        double durTicks = isLong ? ev.Duration : 0.0;
                        double endTick = startTick + durTicks;
                        double startMs = timeMap.TickToMs(startTick);
                        double endMs = isLong ? timeMap.TickToMs(endTick) : startMs;

                        if (durTicks > maxDurTicks) maxDurTicks = durTicks;
                        double durMs = endMs - startMs;
                        if (durMs > maxDurMs) maxDurMs = durMs;
                        if (endTick > maxChartTick) maxChartTick = endTick;

                        list.Add(new VsrgProjectedNote(
                            source: ev,
                            laneIndex: lane.Index,
                            renderLayer: lane.RenderLayer,
                            startTick: startTick,
                            endTick: endTick,
                            startMs: startMs,
                            endMs: endMs,
                            isLongNote: isLong));
                    }
                }
            }

            list.Sort((a, b) =>
            {
                int cmp = a.StartTick.CompareTo(b.StartTick);
                if (cmp != 0) return cmp;
                cmp = a.RenderLayer.CompareTo(b.RenderLayer);
                if (cmp != 0) return cmp;
                return a.LaneIndex.CompareTo(b.LaneIndex);
            });

            if (model != null && model.MaxTick > maxChartTick)
            {
                maxChartTick = model.MaxTick;
            }
            double[] measureTicks = BuildMeasureStartTicks(model, timeMap.NativeTicksPerMeasure, maxChartTick + 384.0);

            return new VsrgPlayfieldProjection(
                profile,
                timeMap,
                list.ToArray(),
                measureTicks,
                maxDurTicks,
                maxDurMs);
        }

        public int LowerBoundByTick(double minTick)
        {
            int low = 0;
            int high = Notes.Length;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (Notes[mid].StartTick < minTick)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }
            return low;
        }

        public int LowerBoundByMs(double minMs)
        {
            int low = 0;
            int high = Notes.Length;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (Notes[mid].StartMs < minMs)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }
            return low;
        }

        /// <summary>
        /// Counts how many notes have started at or before <paramref name="currentTick"/>
        /// (upper bound in O(log N)) for the preview's live combo HUD.
        /// </summary>
        public int CountPassedNotes(double currentTick)
        {
            int low = 0;
            int high = Notes.Length;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (Notes[mid].StartTick <= currentTick)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }
            return low;
        }

        private static double[] BuildMeasureStartTicks(PlayerData model, int defaultMeasureTicks, double maxTick)
        {
            double step = defaultMeasureTicks > 0 ? defaultMeasureTicks : 192.0;
            var ratios = model?.BmsMetadata?.MeasureLengthRatios;
            var starts = new List<double>(128);
            double cursor = 0.0;
            int measure = 0;
            const int maxMeasures = 4096;

            while (cursor <= maxTick + step && measure < maxMeasures)
            {
                starts.Add(cursor);
                double ratio = 1.0;
                if (ratios != null && ratios.TryGetValue(measure, out double custom) && custom > 0.0 && custom <= 16.0)
                {
                    ratio = custom;
                }
                cursor += step * ratio;
                measure++;
            }

            return starts.ToArray();
        }
    }
}
