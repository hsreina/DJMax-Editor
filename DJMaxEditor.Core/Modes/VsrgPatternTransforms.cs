using System;
using System.Collections.Generic;
using System.Linq;
using DJMaxEditor.DJMax;
using DJMaxEditor.Undo.Action;

namespace DJMaxEditor.Modes
{
    /// <summary>
    /// Output batch produced by a VSRG pattern transform, ready to be committed atomically
    /// through <see cref="Editor.ChartEditController.TransformEventsExplicit"/>.
    /// </summary>
    public sealed class VsrgTransformBatch
    {
        public static readonly VsrgTransformBatch Empty =
            new VsrgTransformBatch(Array.Empty<MoveEventsAction.EventMove>(), Array.Empty<ResizeEventsAction.EventResize>());

        public VsrgTransformBatch(
            IReadOnlyList<MoveEventsAction.EventMove> moves,
            IReadOnlyList<ResizeEventsAction.EventResize> resizes)
        {
            Moves = moves ?? Array.Empty<MoveEventsAction.EventMove>();
            Resizes = resizes ?? Array.Empty<ResizeEventsAction.EventResize>();
        }

        public IReadOnlyList<MoveEventsAction.EventMove> Moves { get; }

        public IReadOnlyList<ResizeEventsAction.EventResize> Resizes { get; }

        public bool HasChanges => Moves.Count > 0 || Resizes.Count > 0;
    }

    /// <summary>
    /// Summary metrics for a VSRG chart (or selection): note breakdown, song length, average NPS,
    /// peak 1-second NPS window, and stop count.
    /// </summary>
    public readonly struct VsrgChartStats
    {
        public VsrgChartStats(
            int playableNotes,
            int tapNotes,
            int longNotes,
            int fxNotes,
            int sideNotes,
            int bgmNotes,
            int stopCount,
            double durationSeconds,
            double averageNps,
            double peakNps)
        {
            PlayableNotes = playableNotes;
            TapNotes = tapNotes;
            LongNotes = longNotes;
            FxNotes = fxNotes;
            SideNotes = sideNotes;
            BgmNotes = bgmNotes;
            StopCount = stopCount;
            DurationSeconds = durationSeconds;
            AverageNps = averageNps;
            PeakNps = peakNps;
        }

        public int PlayableNotes { get; }
        public int TapNotes { get; }
        public int LongNotes { get; }
        public int FxNotes { get; }
        public int SideNotes { get; }
        public int BgmNotes { get; }
        public int StopCount { get; }
        public double DurationSeconds { get; }
        public double AverageNps { get; }
        public double PeakNps { get; }
    }

    /// <summary>
    /// Pure, desktop-free VSRG chart pattern transformation algorithms (lane rotation,
    /// half-field mirror, lane permutation shuffle, grid quantization, time stretch/compress,
    /// Tap &lt;-&gt; LN conversion, LN overlap trimmer, and chart density statistics).
    /// All transforms work uniformly across contiguous Respect V / Trilogy / EZFF tracks
    /// and non-contiguous EZ2ON 8K BMS track mappings.
    /// </summary>
    public static class VsrgPatternTransforms
    {
        public const ushort DefaultTapVirtualDuration = 6 * EventData.VirtualTickSize;

        public static VsrgTransformBatch BuildRotateLanes(
            IEnumerable<EventData> events,
            VsrgModeProfile profile,
            int step)
        {
            if (events == null || profile == null || step == 0) return VsrgTransformBatch.Empty;

            List<VsrgLaneSpec> primary = CollectOrderedPrimaryLanes(profile);
            if (primary.Count < 2) return VsrgTransformBatch.Empty;

            int count = primary.Count;
            int shift = ((step % count) + count) % count;
            if (shift == 0) return VsrgTransformBatch.Empty;

            var trackMap = new Dictionary<uint, uint>(count);
            for (int i = 0; i < count; i++)
            {
                trackMap[primary[i].SourceTrackIdx] = primary[(i + shift) % count].SourceTrackIdx;
            }

            return BuildTrackRemapBatch(events, trackMap);
        }

        public static VsrgTransformBatch BuildMirror(
            IEnumerable<EventData> events,
            VsrgModeProfile profile)
        {
            if (events == null || profile == null) return VsrgTransformBatch.Empty;

            int totalCols = profile.VisualColumnCount;
            if (totalCols < 2) return VsrgTransformBatch.Empty;

            var moves = new List<MoveEventsAction.EventMove>();
            foreach (EventData ev in events)
            {
                if (ev == null || ev.EventType != EventType.Note) continue;
                if (!profile.TryGetLaneByTrack(ev.TrackId, out VsrgLaneSpec srcLane)) continue;

                int mirroredCol = totalCols - srcLane.ColumnStart - srcLane.ColumnSpan;
                VsrgLaneSpec dstLane = FindLaneMatching(profile, srcLane.Role, mirroredCol, srcLane.ColumnSpan);
                if (dstLane == null || dstLane.SourceTrackIdx == ev.TrackId) continue;

                moves.Add(new MoveEventsAction.EventMove(
                    ev, ev.TrackId, ev.VirtualTick, dstLane.SourceTrackIdx, ev.VirtualTick));
            }

            return moves.Count > 0
                ? new VsrgTransformBatch(moves, Array.Empty<ResizeEventsAction.EventResize>())
                : VsrgTransformBatch.Empty;
        }

        private static VsrgLaneSpec FindLaneMatching(VsrgModeProfile profile, VsrgLaneRole role, int colStart, int colSpan)
        {
            for (int i = 0; i < profile.Lanes.Count; i++)
            {
                VsrgLaneSpec lane = profile.Lanes[i];
                if (lane.ColumnStart == colStart && lane.ColumnSpan == colSpan &&
                    (lane.Role == role || (!lane.IsOverlay && role != VsrgLaneRole.FxTrigger && role != VsrgLaneRole.SideTrack)))
                {
                    return lane;
                }
            }
            return null;
        }

        public static VsrgTransformBatch BuildMirrorHalf(
            IEnumerable<EventData> events,
            VsrgModeProfile profile,
            bool rightHalf)
        {
            if (events == null || profile == null) return VsrgTransformBatch.Empty;

            List<VsrgLaneSpec> primary = CollectOrderedPrimaryLanes(profile);
            if (primary.Count < 4) return VsrgTransformBatch.Empty;

            int split = profile.SplitAfterColumn > 0 && profile.SplitAfterColumn < primary.Count
                ? profile.SplitAfterColumn
                : primary.Count / 2;

            int start = rightHalf ? split : 0;
            int end = rightHalf ? primary.Count : split;
            int span = end - start;
            if (span < 2) return VsrgTransformBatch.Empty;

            var trackMap = new Dictionary<uint, uint>(span);
            for (int i = 0; i < span; i++)
            {
                trackMap[primary[start + i].SourceTrackIdx] = primary[end - 1 - i].SourceTrackIdx;
            }

            return BuildTrackRemapBatch(events, trackMap);
        }

        public static VsrgTransformBatch BuildShuffleLanes(
            IEnumerable<EventData> events,
            VsrgModeProfile profile,
            int seed)
        {
            if (events == null || profile == null) return VsrgTransformBatch.Empty;

            List<VsrgLaneSpec> primary = CollectOrderedPrimaryLanes(profile);
            if (primary.Count < 2) return VsrgTransformBatch.Empty;

            var shuffled = new List<VsrgLaneSpec>(primary);
            var rng = new Random(seed);
            for (int i = shuffled.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                VsrgLaneSpec tmp = shuffled[i];
                shuffled[i] = shuffled[j];
                shuffled[j] = tmp;
            }

            // Guarantee a non-identity permutation so the user always sees a shuffle effect.
            bool identical = true;
            for (int i = 0; i < primary.Count; i++)
            {
                if (primary[i].SourceTrackIdx != shuffled[i].SourceTrackIdx)
                {
                    identical = false;
                    break;
                }
            }
            if (identical)
            {
                VsrgLaneSpec tmp = shuffled[0];
                shuffled[0] = shuffled[shuffled.Count - 1];
                shuffled[shuffled.Count - 1] = tmp;
            }

            var trackMap = new Dictionary<uint, uint>(primary.Count);
            for (int i = 0; i < primary.Count; i++)
            {
                trackMap[primary[i].SourceTrackIdx] = shuffled[i].SourceTrackIdx;
            }

            return BuildTrackRemapBatch(events, trackMap);
        }

        public static VsrgTransformBatch BuildQuantize(
            IEnumerable<EventData> events,
            VsrgModeProfile profile,
            int quantizeDivision,
            int virtualTicksPerMeasure)
        {
            if (events == null || profile == null) return VsrgTransformBatch.Empty;

            int measure = virtualTicksPerMeasure > 0 ? virtualTicksPerMeasure : 192 * EventData.VirtualTickSize;
            int div = Math.Max(1, quantizeDivision);
            double step = Math.Max(1.0, measure / (double)div);
            int minLnVirtual = Math.Min(ushort.MaxValue,
                Math.Max(profile.LongNoteMinDurationNativeTicks * EventData.VirtualTickSize, (int)Math.Min(ushort.MaxValue, Math.Round(step))));

            var moves = new List<MoveEventsAction.EventMove>();
            var resizes = new List<ResizeEventsAction.EventResize>();

            foreach (EventData ev in events)
            {
                if (ev == null) continue;
                double snappedStartDouble = Math.Round(Math.Round(ev.VirtualTick / step) * step);
                int snappedStart = (double.IsNaN(snappedStartDouble) || double.IsInfinity(snappedStartDouble))
                    ? Math.Max(0, ev.VirtualTick)
                    : (int)Math.Max(0.0, Math.Min(int.MaxValue, snappedStartDouble));
                if (snappedStart != ev.VirtualTick)
                {
                    moves.Add(new MoveEventsAction.EventMove(ev, ev.TrackId, ev.VirtualTick, ev.TrackId, snappedStart));
                }

                if (ev.EventType == EventType.Note && profile.IsLongNote(ev))
                {
                    long origEnd = (long)ev.VirtualTick + ev.VirtualDuration;
                    double snappedEndDouble = Math.Round(Math.Round(origEnd / step) * step);
                    long snappedEnd = (double.IsNaN(snappedEndDouble) || double.IsInfinity(snappedEndDouble))
                        ? origEnd
                        : (long)Math.Max((double)snappedStart + minLnVirtual, Math.Min(int.MaxValue, snappedEndDouble));
                    long deltaDur = snappedEnd - snappedStart;
                    ushort newDur = (ushort)Math.Max(minLnVirtual, Math.Min(ushort.MaxValue, deltaDur));
                    if (newDur != ev.VirtualDuration)
                    {
                        resizes.Add(new ResizeEventsAction.EventResize(ev, ev.VirtualDuration, newDur));
                    }
                }
            }

            return new VsrgTransformBatch(moves, resizes);
        }

        public static VsrgTransformBatch BuildTimeStretch(
            IEnumerable<EventData> events,
            VsrgModeProfile profile,
            double scaleFactor)
        {
            if (events == null || profile == null ||
                double.IsNaN(scaleFactor) || double.IsInfinity(scaleFactor) ||
                scaleFactor <= 0.0 || Math.Abs(scaleFactor - 1.0) < 1e-6)
            {
                return VsrgTransformBatch.Empty;
            }

            var list = new List<EventData>();
            int anchorTick = int.MaxValue;
            foreach (EventData ev in events)
            {
                if (ev == null) continue;
                list.Add(ev);
                if (ev.VirtualTick < anchorTick) anchorTick = ev.VirtualTick;
            }
            if (list.Count == 0) return VsrgTransformBatch.Empty;

            int minLnVirtual = profile.LongNoteMinDurationNativeTicks * EventData.VirtualTickSize;
            var moves = new List<MoveEventsAction.EventMove>(list.Count);
            var resizes = new List<ResizeEventsAction.EventResize>();

            for (int i = 0; i < list.Count; i++)
            {
                EventData ev = list[i];
                double rawScaledTick = anchorTick + Math.Round((ev.VirtualTick - anchorTick) * scaleFactor);
                if (double.IsNaN(rawScaledTick) || double.IsInfinity(rawScaledTick) || rawScaledTick > int.MaxValue)
                {
                    return VsrgTransformBatch.Empty;
                }
                int scaledTick = rawScaledTick < 0.0 ? 0 : (int)rawScaledTick;

                if (scaledTick != ev.VirtualTick)
                {
                    moves.Add(new MoveEventsAction.EventMove(ev, ev.TrackId, ev.VirtualTick, ev.TrackId, scaledTick));
                }

                if (ev.EventType == EventType.Note && profile.IsLongNote(ev))
                {
                    double rawScaledDur = Math.Round(ev.VirtualDuration * scaleFactor);
                    ushort clampedDur = (double.IsNaN(rawScaledDur) || double.IsInfinity(rawScaledDur) || rawScaledDur >= ushort.MaxValue)
                        ? ushort.MaxValue
                        : (ushort)Math.Max(minLnVirtual, Math.Min(ushort.MaxValue, (long)rawScaledDur));
                    if (clampedDur != ev.VirtualDuration)
                    {
                        resizes.Add(new ResizeEventsAction.EventResize(ev, ev.VirtualDuration, clampedDur));
                    }
                }
            }

            return new VsrgTransformBatch(moves, resizes);
        }

        public static VsrgTransformBatch BuildConvertToTap(
            IEnumerable<EventData> events,
            VsrgModeProfile profile)
        {
            if (events == null || profile == null) return VsrgTransformBatch.Empty;

            var resizes = new List<ResizeEventsAction.EventResize>();
            foreach (EventData ev in events)
            {
                if (ev == null || ev.EventType != EventType.Note) continue;
                if (profile.IsLongNote(ev) && ev.VirtualDuration != DefaultTapVirtualDuration)
                {
                    resizes.Add(new ResizeEventsAction.EventResize(ev, ev.VirtualDuration, DefaultTapVirtualDuration));
                }
            }

            return new VsrgTransformBatch(Array.Empty<MoveEventsAction.EventMove>(), resizes);
        }

        public static VsrgTransformBatch BuildConvertToLongNote(
            IEnumerable<EventData> events,
            VsrgModeProfile profile,
            int targetVirtualDuration,
            int gapVirtualTicks)
        {
            if (events == null || profile == null) return VsrgTransformBatch.Empty;

            int minLn = profile.LongNoteMinDurationNativeTicks * EventData.VirtualTickSize;
            int desired = Math.Max(minLn, Math.Min(ushort.MaxValue, targetVirtualDuration));
            int gap = Math.Max(0, gapVirtualTicks);

            // Group notes by track so we clamp before the next note in the same lane.
            var byTrack = GroupNotesByTrack(events);
            var resizes = new List<ResizeEventsAction.EventResize>();

            foreach (var kv in byTrack)
            {
                List<EventData> laneNotes = kv.Value;
                for (int i = 0; i < laneNotes.Count; i++)
                {
                    EventData ev = laneNotes[i];
                    if (profile.IsLongNote(ev)) continue;

                    int maxDur = desired;
                    if (i + 1 < laneNotes.Count)
                    {
                        int room = laneNotes[i + 1].VirtualTick - ev.VirtualTick - gap;
                        if (room < minLn) continue;
                        if (room < maxDur) maxDur = room;
                    }

                    ushort newDur = (ushort)Math.Max(minLn, Math.Min(ushort.MaxValue, maxDur));
                    if (newDur != ev.VirtualDuration)
                    {
                        resizes.Add(new ResizeEventsAction.EventResize(ev, ev.VirtualDuration, newDur));
                    }
                }
            }

            return new VsrgTransformBatch(Array.Empty<MoveEventsAction.EventMove>(), resizes);
        }

        public static VsrgTransformBatch BuildTrimLongNoteOverlaps(
            IEnumerable<EventData> events,
            VsrgModeProfile profile,
            int gapVirtualTicks)
        {
            if (events == null || profile == null) return VsrgTransformBatch.Empty;

            int minLn = profile.LongNoteMinDurationNativeTicks * EventData.VirtualTickSize;
            int gap = Math.Max(0, gapVirtualTicks);
            var byTrack = GroupNotesByTrack(events);
            var resizes = new List<ResizeEventsAction.EventResize>();

            foreach (var kv in byTrack)
            {
                List<EventData> laneNotes = kv.Value;
                for (int i = 0; i < laneNotes.Count - 1; i++)
                {
                    EventData ev = laneNotes[i];
                    if (!profile.IsLongNote(ev)) continue;

                    EventData next = laneNotes[i + 1];
                    long maxEnd = (long)next.VirtualTick - gap;
                    long curEnd = (long)ev.VirtualTick + ev.VirtualDuration;
                    if (curEnd <= maxEnd) continue;

                    long allowed = maxEnd - ev.VirtualTick;
                    ushort newDur = allowed >= minLn
                        ? (ushort)Math.Min(ushort.MaxValue, allowed)
                        : DefaultTapVirtualDuration;
                    if (newDur != ev.VirtualDuration)
                    {
                        resizes.Add(new ResizeEventsAction.EventResize(ev, ev.VirtualDuration, newDur));
                    }
                }
            }

            return new VsrgTransformBatch(Array.Empty<MoveEventsAction.EventMove>(), resizes);
        }

        public static VsrgChartStats ComputeStats(
            PlayerData model,
            VsrgModeProfile profile,
            IEnumerable<EventData> subset = null)
        {
            if (model == null || profile == null)
            {
                return new VsrgChartStats();
            }

            TempoTimeMap timeMap = TempoTimeMap.Build(model);
            var source = subset ?? (IEnumerable<EventData>)(model.Tracks?.Events ?? Array.Empty<EventData>());

            int playable = 0;
            int taps = 0;
            int longs = 0;
            int fx = 0;
            int side = 0;
            int bgm = 0;
            var hitTimesMs = new List<double>(512);

            foreach (EventData ev in source)
            {
                if (ev == null || ev.EventType != EventType.Note) continue;
                if (profile.TryGetLaneByTrack(ev.TrackId, out VsrgLaneSpec lane))
                {
                    playable++;
                    if (profile.IsLongNote(ev)) longs++;
                    else taps++;

                    if (lane.Role == VsrgLaneRole.FxTrigger) fx++;
                    else if (lane.Role == VsrgLaneRole.SideTrack || lane.Role == VsrgLaneRole.SideKey) side++;

                    hitTimesMs.Add(timeMap.TickToMs(ev.VirtualTick / (double)EventData.VirtualTickSize));
                }
                else
                {
                    bgm++;
                }
            }

            hitTimesMs.Sort();
            double durationSec = 0.0;
            double avgNps = 0.0;
            double peakNps = 0.0;

            if (hitTimesMs.Count > 0)
            {
                double spanMs = hitTimesMs[hitTimesMs.Count - 1] - hitTimesMs[0];
                durationSec = Math.Max(0.0, spanMs / 1000.0);
                avgNps = spanMs >= 250.0 ? (hitTimesMs.Count / (spanMs / 1000.0)) : hitTimesMs.Count;

                // Sliding 1000 ms window for exact Peak NPS.
                int left = 0;
                int maxInWindow = 0;
                for (int right = 0; right < hitTimesMs.Count; right++)
                {
                    while (hitTimesMs[right] - hitTimesMs[left] > 1000.0)
                    {
                        left++;
                    }
                    int count = right - left + 1;
                    if (count > maxInWindow) maxInWindow = count;
                }
                peakNps = maxInWindow;
            }

            int stops = model.Stops != null ? model.Stops.Count : 0;
            return new VsrgChartStats(playable, taps, longs, fx, side, bgm, stops, durationSec, avgNps, peakNps);
        }

        private static List<VsrgLaneSpec> CollectOrderedPrimaryLanes(VsrgModeProfile profile)
        {
            var primary = new List<VsrgLaneSpec>(profile.VisualColumnCount);
            for (int i = 0; i < profile.Lanes.Count; i++)
            {
                VsrgLaneSpec lane = profile.Lanes[i];
                if (!lane.IsOverlay)
                {
                    primary.Add(lane);
                }
            }
            primary.Sort((a, b) => a.ColumnStart.CompareTo(b.ColumnStart));
            return primary;
        }

        private static VsrgTransformBatch BuildTrackRemapBatch(
            IEnumerable<EventData> events,
            Dictionary<uint, uint> trackMap)
        {
            var moves = new List<MoveEventsAction.EventMove>();
            foreach (EventData ev in events)
            {
                if (ev == null || ev.EventType != EventType.Note) continue;
                uint destTrack;
                if (trackMap.TryGetValue(ev.TrackId, out destTrack) && destTrack != ev.TrackId)
                {
                    moves.Add(new MoveEventsAction.EventMove(ev, ev.TrackId, ev.VirtualTick, destTrack, ev.VirtualTick));
                }
            }
            return new VsrgTransformBatch(moves, Array.Empty<ResizeEventsAction.EventResize>());
        }

        private static Dictionary<uint, List<EventData>> GroupNotesByTrack(IEnumerable<EventData> events)
        {
            var byTrack = new Dictionary<uint, List<EventData>>();
            foreach (EventData ev in events)
            {
                if (ev == null || ev.EventType != EventType.Note) continue;
                List<EventData> list;
                if (!byTrack.TryGetValue(ev.TrackId, out list))
                {
                    list = new List<EventData>();
                    byTrack[ev.TrackId] = list;
                }
                list.Add(ev);
            }
            foreach (var list in byTrack.Values)
            {
                list.Sort((a, b) => a.VirtualTick.CompareTo(b.VirtualTick));
            }
            return byTrack;
        }
    }
}
