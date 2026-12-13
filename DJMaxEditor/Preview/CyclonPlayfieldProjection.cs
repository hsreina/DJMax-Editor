using System;
using System.Collections.Generic;
using DJMaxEditor.DJMax;
using DJMaxEditor.Modes;

namespace DJMaxEditor.Preview
{
    public enum CyclonNoteKind
    {
        Normal,
        Long,
        DirUp,
        DirDown,
        Move
    }

    public enum CyclonStageTheme
    {
        AutoFever = 0,
        ClassicBlue = 1,
        FeverGold = 2,
        ExtremeRed = 3
    }

    public enum CyclonNoteEffector
    {
        Off = 0,
        FadeIn = 1,
        FadeOut = 2,
        Blink = 3
    }

    /// <summary>
    /// One speed step from BEATCRAFT CYCLON's official <c>Data\Script\Common.csv</c> SpeedArray.
    /// </summary>
    internal readonly struct CyclonSpeedPreset
    {
        public CyclonSpeedPreset(string label, double approachMs)
        {
            Label = label;
            ApproachMs = approachMs;
        }

        public string Label { get; }
        public double ApproachMs { get; }
    }

    /// <summary>
    /// Waypoint inside a BEATCRAFT CYCLON Move/Slide note chain (channel A: attr 1->2/3,
    /// channel B: attr 5->6/7).
    /// </summary>
    internal readonly struct CyclonMoveWaypoint
    {
        public CyclonMoveWaypoint(double tick, double timeMs, int track, byte attr)
        {
            Tick = tick;
            TimeMs = timeMs;
            Track = track;
            Attr = attr;
        }

        public double Tick { get; }
        public double TimeMs { get; }
        public int Track { get; }
        public byte Attr { get; }
    }

    /// <summary>
    /// Pre-projected BEATCRAFT CYCLON gameplay note (tracks 0..11) with precomputed millisecond
    /// timestamps, Move-chain waypoints, and simultaneous-chord metadata for zero-GC rendering.
    /// </summary>
    internal sealed class CyclonProjectedNote
    {
        public CyclonProjectedNote(
            int track,
            double startTick,
            double endTick,
            double startMs,
            double endMs,
            CyclonNoteKind kind,
            byte rawAttr,
            CyclonMoveWaypoint[] moveWaypoints)
        {
            Track = track;
            StartTick = startTick;
            EndTick = endTick;
            StartMs = startMs;
            EndMs = endMs;
            Kind = kind;
            RawAttr = rawAttr;
            MoveWaypoints = moveWaypoints;
        }

        public int Track { get; }
        public double StartTick { get; }
        public double EndTick { get; }
        public double StartMs { get; }
        public double EndMs { get; }
        public CyclonNoteKind Kind { get; }
        public byte RawAttr { get; }
        public CyclonMoveWaypoint[] MoveWaypoints { get; }
    }

    /// <summary>
    /// Two or more notes arriving on the exact same tick, connected by Cyclon's luminous
    /// simultaneous chord line (<c>ScorePlayer.CheckSameLine</c>).
    /// </summary>
    internal readonly struct CyclonChordGroup
    {
        public CyclonChordGroup(double startMs, int[] tracks)
        {
            StartMs = startMs;
            Tracks = tracks;
        }

        public double StartMs { get; }
        public int[] Tracks { get; }
    }

    /// <summary>
    /// Real-cabinet hit event on the judgement ring, sorted by <see cref="TimeMs"/> for O(log N)
    /// combo, score, Fever gauge, and CoolBomb burst lookup at any playhead position.
    /// </summary>
    internal readonly struct CyclonHitEvent
    {
        public CyclonHitEvent(double timeMs, int track, CyclonNoteKind kind, bool isHoldRelease)
        {
            TimeMs = timeMs;
            Track = track;
            Kind = kind;
            IsHoldRelease = isHoldRelease;
        }

        public double TimeMs { get; }
        public int Track { get; }
        public CyclonNoteKind Kind { get; }
        public bool IsHoldRelease { get; }
    }

    /// <summary>
    /// Immutable pre-projected BEATCRAFT CYCLON 12-spoke wheel chart.
    /// Implements exact real-cabinet spoke geometry (<c>GameData.MAXGUIDE</c>),
    /// logarithmic radial curve (<c>GameData.GetLogTime</c>), Move-chain linking
    /// (<c>ScorePlayer.CheckMoveNote</c>), and chord detection (<c>ScorePlayer.CheckSameLine</c>).
    /// </summary>
    internal sealed class CyclonPlayfieldProjection
    {
        /// <summary>
        /// Exact 12-spoke Z angles in degrees from <c>GameData.MAXGUIDE[0..11]</c>.
        /// Track 0 = -150° (11 o'clock), advancing counter-clockwise by +30° per track
        /// through Track 5 = 0° (6 o'clock) up to Track 11 = +180° (12 o'clock).
        /// </summary>
        public static readonly double[] SpokeAnglesDeg =
        {
            -150.0, -120.0, -90.0, -60.0, -30.0, 0.0,
             30.0,   60.0,   90.0, 120.0, 150.0, 180.0
        };

        /// <summary>
        /// Exact official BEATCRAFT CYCLON speed table from <c>Data\Script\Common.csv</c>.
        /// </summary>
        public static readonly CyclonSpeedPreset[] SpeedPresets =
        {
            new CyclonSpeedPreset("x0.5", 2800.0),
            new CyclonSpeedPreset("x1.0", 2000.0),
            new CyclonSpeedPreset("x1.5", 1750.0),
            new CyclonSpeedPreset("x2.0", 1500.0),
            new CyclonSpeedPreset("x2.5", 1300.0),
            new CyclonSpeedPreset("x3.0", 1100.0),
            new CyclonSpeedPreset("x3.5", 1025.0),
            new CyclonSpeedPreset("x4.0", 950.0),
            new CyclonSpeedPreset("x5.0", 750.0),
            new CyclonSpeedPreset("x6.0", 650.0),
            new CyclonSpeedPreset("x7.0", 550.0),
            new CyclonSpeedPreset("x10.0", 450.0),
        };

        public const int DefaultSpeedIndex = 4; // x2.5 (1300 ms)

        private CyclonPlayfieldProjection(
            TempoTimeMap timeMap,
            CyclonProjectedNote[] notes,
            CyclonChordGroup[] chords,
            CyclonHitEvent[] hitEvents,
            double maxDurationMs,
            double maxChartTick)
        {
            TimeMap = timeMap;
            Notes = notes;
            Chords = chords;
            HitEvents = hitEvents;
            MaxDurationMs = maxDurationMs;
            MaxChartTick = maxChartTick;
        }

        public TempoTimeMap TimeMap { get; }
        public CyclonProjectedNote[] Notes { get; }
        public CyclonChordGroup[] Chords { get; }
        public CyclonHitEvent[] HitEvents { get; }
        public double MaxDurationMs { get; }
        public double MaxChartTick { get; }
        public int NoteCount => Notes.Length;

        /// <summary>
        /// Exact port of BEATCRAFT CYCLON's <c>GameData.GetLogTime(float fValue)</c>.
        /// Maps normalized time-to-hit (<c>1.0</c> = spawn at center, <c>0.0</c> = hit on ring)
        /// into logarithmic depth <c>[0, 1]</c>.
        /// </summary>
        public static float GetLogTime(float fValue)
        {
            if (fValue < 0f && fValue > -0.4f)
            {
                fValue *= (1f + fValue);
            }
            float abs = Math.Abs(fValue);
            float clamped = 10f - (abs * 10f);
            if (clamped < 1f) clamped = 1f;
            else if (clamped > 10f) clamped = 10f;
            float logVal = 1f - (float)Math.Log10(clamped);
            return fValue < 0f ? -logVal : logVal;
        }

        /// <summary>
        /// Combines <see cref="GetLogTime"/> with the real Unity scene's 3D perspective camera
        /// (<c>Camera.z = -10</c>, <c>note.z = logTime * 80</c>) to yield the exact projected
        /// radial fraction <c>[0, 1]</c> and perspective sprite scale <c>(0, 1]</c>.
        /// </summary>
        public static void EvaluatePerspective(
            float normalizedTimeToHit,
            out float logTime,
            out float radiusFraction,
            out float perspectiveScale)
        {
            logTime = GetLogTime(normalizedTimeToHit);
            float posLog = logTime > 0f ? logTime : 0f;
            const float cameraDist = 10f;
            const float depthScale = 80f;
            perspectiveScale = cameraDist / (cameraDist + (depthScale * posLog));
            radiusFraction = (1f - posLog) * perspectiveScale;
            if (logTime < 0f)
            {
                // Slight outward overshoot if a note passes the ring unhit.
                radiusFraction = 1f + (-logTime * 0.25f);
                perspectiveScale = 1f + (-logTime * 0.12f);
            }
        }

        /// <summary>
        /// Unit direction vector on screen (GDI+ Y-down) for a spoke angle in degrees.
        /// Matches Unity <c>Quaternion.Euler(0, 0, angleDeg) * (0, -1, 0)</c> flipped to Y-down.
        /// </summary>
        public static void AngleToScreenUnit(double angleDeg, out float ux, out float uy)
        {
            double rad = angleDeg * (Math.PI / 180.0);
            ux = (float)Math.Sin(rad);
            uy = (float)Math.Cos(rad);
        }

        /// <summary>
        /// Horizontal mirror across the 12-6 o'clock vertical axis (Left hemisphere &lt;-&gt; Right hemisphere).
        /// Track 5 (6h) and Track 11 (12h) stay fixed; Track 0 (11h) &lt;-&gt; Track 10 (1h), etc.
        /// </summary>
        public static int MapTrack(int track, bool mirror)
        {
            int t = ((track % 12) + 12) % 12;
            return mirror ? ((10 - t + 12) % 12) : t;
        }

        /// <summary>
        /// Computes signed angular step in degrees from <paramref name="fromTrack"/> to
        /// <paramref name="toTrack"/> honoring Cyclon's Move direction attribute
        /// (attr 2/6 = counter-clockwise / increasing angle; attr 3/7 = clockwise / decreasing angle).
        /// </summary>
        public static double ComputeMoveAngleDelta(int fromTrack, int toTrack, byte targetAttr, bool mirror)
        {
            int aTrack = MapTrack(fromTrack, mirror);
            int bTrack = MapTrack(toTrack, mirror);
            if (aTrack == bTrack)
            {
                return 0.0;
            }

            double aDeg = SpokeAnglesDeg[aTrack];
            double bDeg = SpokeAnglesDeg[bTrack];

            bool ccw = targetAttr == 2 || targetAttr == 6;
            if (mirror)
            {
                ccw = !ccw;
            }

            if (ccw)
            {
                double delta = ((bDeg - aDeg) % 360.0 + 360.0) % 360.0;
                return delta > 0.0 ? delta : 360.0;
            }
            else
            {
                double delta = ((aDeg - bDeg) % 360.0 + 360.0) % 360.0;
                return delta > 0.0 ? -delta : -360.0;
            }
        }

        /// <summary>
        /// Evaluates the screen-space ring angle (in degrees) of a Move note at <paramref name="curMs"/>
        /// while gliding along its waypoint chain between <c>StartMs</c> and <c>EndMs</c>.
        /// </summary>
        public static double EvaluateMoveAngleDeg(
            CyclonProjectedNote note,
            double curMs,
            bool mirror,
            out bool movingCcw)
        {
            movingCcw = true;
            CyclonMoveWaypoint[] wps = note.MoveWaypoints;
            if (wps == null || wps.Length == 0)
            {
                return SpokeAnglesDeg[MapTrack(note.Track, mirror)];
            }

            if (wps.Length == 1 || curMs <= wps[0].TimeMs)
            {
                if (wps.Length >= 2)
                {
                    movingCcw = ComputeMoveAngleDelta(wps[0].Track, wps[1].Track, wps[1].Attr, mirror) >= 0.0;
                }
                return SpokeAnglesDeg[MapTrack(wps[0].Track, mirror)];
            }

            for (int i = 0; i < wps.Length - 1; i++)
            {
                CyclonMoveWaypoint a = wps[i];
                CyclonMoveWaypoint b = wps[i + 1];
                if (curMs <= b.TimeMs || i == wps.Length - 2)
                {
                    double span = b.TimeMs - a.TimeMs;
                    double t = span > 1e-6 ? (curMs - a.TimeMs) / span : 1.0;
                    if (t < 0.0) t = 0.0;
                    else if (t > 1.0) t = 1.0;
                    double delta = ComputeMoveAngleDelta(a.Track, b.Track, b.Attr, mirror);
                    movingCcw = delta >= 0.0;
                    return SpokeAnglesDeg[MapTrack(a.Track, mirror)] + (delta * t);
                }
            }

            return SpokeAnglesDeg[MapTrack(wps[wps.Length - 1].Track, mirror)];
        }

        public static CyclonPlayfieldProjection Build(PlayerData model)
        {
            TempoTimeMap timeMap = TempoTimeMap.Build(model);
            var notes = new List<CyclonProjectedNote>(512);
            var moveChannelA = new List<RawMoveEvent>(64);
            var moveChannelB = new List<RawMoveEvent>(64);
            double maxDurationMs = 0.0;
            double maxChartTick = 0.0;

            if (model != null && model.Tracks != null)
            {
                foreach (TrackData track in model.Tracks)
                {
                    if (track == null || track.Events == null || track.Idx >= 12)
                    {
                        continue;
                    }

                    int trackIdx = (int)track.Idx;
                    foreach (EventData ev in track.Events)
                    {
                        if (ev == null || ev.EventType != EventType.Note)
                        {
                            continue;
                        }

                        byte attr = ev.Attribute;
                        if (attr == (byte)EventAttribute.VideoStart)
                        {
                            continue;
                        }

                        double startTick = ev.VirtualTick / (double)EventData.VirtualTickSize;
                        double startMs = timeMap.TickToMs(startTick);

                        if (attr == 1 || attr == 2 || attr == 3)
                        {
                            moveChannelA.Add(new RawMoveEvent(trackIdx, startTick, startMs, attr));
                            if (startTick > maxChartTick) maxChartTick = startTick;
                            continue;
                        }
                        if (attr == 5 || attr == 6 || attr == 7)
                        {
                            moveChannelB.Add(new RawMoveEvent(trackIdx, startTick, startMs, attr));
                            if (startTick > maxChartTick) maxChartTick = startTick;
                            continue;
                        }

                        CyclonNoteKind kind;
                        double endTick = startTick;
                        double endMs = startMs;

                        if (attr == 10)
                        {
                            kind = CyclonNoteKind.DirUp;
                        }
                        else if (attr == 11)
                        {
                            kind = CyclonNoteKind.DirDown;
                        }
                        else if (ev.Duration > 6)
                        {
                            kind = CyclonNoteKind.Long;
                            endTick = startTick + ev.Duration;
                            endMs = timeMap.TickToMs(endTick);
                            double durMs = endMs - startMs;
                            if (durMs > maxDurationMs) maxDurationMs = durMs;
                        }
                        else
                        {
                            kind = CyclonNoteKind.Normal;
                        }

                        if (endTick > maxChartTick) maxChartTick = endTick;
                        notes.Add(new CyclonProjectedNote(
                            trackIdx, startTick, endTick, startMs, endMs, kind, attr, null));
                    }
                }
            }

            AppendMoveChains(moveChannelA, startAttr: 1, notes, ref maxDurationMs);
            AppendMoveChains(moveChannelB, startAttr: 5, notes, ref maxDurationMs);

            notes.Sort((a, b) =>
            {
                int cmp = a.StartMs.CompareTo(b.StartMs);
                return cmp != 0 ? cmp : a.Track.CompareTo(b.Track);
            });

            // Build simultaneous chord groups (ScorePlayer.CheckSameLine: 2+ notes sharing tick).
            var chords = new List<CyclonChordGroup>(128);
            int idx = 0;
            while (idx < notes.Count)
            {
                int j = idx + 1;
                double baseTick = notes[idx].StartTick;
                while (j < notes.Count && Math.Abs(notes[j].StartTick - baseTick) < 0.01)
                {
                    j++;
                }
                int count = j - idx;
                if (count >= 2)
                {
                    var chordTracks = new List<int>(count);
                    for (int k = idx; k < j; k++)
                    {
                        int tr = notes[k].Track;
                        if (!chordTracks.Contains(tr))
                        {
                            chordTracks.Add(tr);
                        }
                    }
                    if (chordTracks.Count >= 2)
                    {
                        chordTracks.Sort();
                        chords.Add(new CyclonChordGroup(notes[idx].StartMs, chordTracks.ToArray()));
                    }
                }
                idx = j;
            }

            // Build hit events timeline for O(log N) combo, score, Fever & burst playback.
            var hitEvents = new List<CyclonHitEvent>(notes.Count + 64);
            for (int i = 0; i < notes.Count; i++)
            {
                CyclonProjectedNote n = notes[i];
                hitEvents.Add(new CyclonHitEvent(n.StartMs, n.Track, n.Kind, false));
                if (n.Kind == CyclonNoteKind.Long && n.EndMs > n.StartMs + 1.0)
                {
                    hitEvents.Add(new CyclonHitEvent(n.EndMs, n.Track, n.Kind, true));
                }
                else if (n.Kind == CyclonNoteKind.Move && n.MoveWaypoints != null && n.MoveWaypoints.Length > 1)
                {
                    for (int w = 1; w < n.MoveWaypoints.Length; w++)
                    {
                        CyclonMoveWaypoint wp = n.MoveWaypoints[w];
                        hitEvents.Add(new CyclonHitEvent(wp.TimeMs, wp.Track, CyclonNoteKind.Move, w == n.MoveWaypoints.Length - 1));
                    }
                }
            }
            hitEvents.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));

            return new CyclonPlayfieldProjection(
                timeMap,
                notes.ToArray(),
                chords.ToArray(),
                hitEvents.ToArray(),
                maxDurationMs,
                maxChartTick);
        }

        public int LowerBoundNoteByStartMs(double targetMs)
        {
            int lo = 0;
            int hi = Notes.Length;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (Notes[mid].StartMs < targetMs) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        public int UpperBoundHitByMs(double targetMs)
        {
            int lo = 0;
            int hi = HitEvents.Length;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (HitEvents[mid].TimeMs <= targetMs) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private struct RawMoveEvent
        {
            public RawMoveEvent(int track, double tick, double timeMs, byte attr)
            {
                Track = track;
                Tick = tick;
                TimeMs = timeMs;
                Attr = attr;
            }

            public readonly int Track;
            public readonly double Tick;
            public readonly double TimeMs;
            public readonly byte Attr;
        }

        private static void AppendMoveChains(
            List<RawMoveEvent> rawEvents,
            byte startAttr,
            List<CyclonProjectedNote> output,
            ref double maxDurationMs)
        {
            if (rawEvents.Count == 0)
            {
                return;
            }

            rawEvents.Sort((a, b) =>
            {
                int cmp = a.Tick.CompareTo(b.Tick);
                if (cmp != 0) return cmp;
                bool aStart = a.Attr == startAttr;
                bool bStart = b.Attr == startAttr;
                if (aStart != bStart) return aStart ? -1 : 1;
                return a.Track.CompareTo(b.Track);
            });

            double localMaxDur = maxDurationMs;
            var activeChain = new List<CyclonMoveWaypoint>(8);

            Action flush = () =>
            {
                if (activeChain.Count == 0) return;
                CyclonMoveWaypoint first = activeChain[0];
                CyclonMoveWaypoint last = activeChain[activeChain.Count - 1];
                double durMs = last.TimeMs - first.TimeMs;
                if (durMs > localMaxDur) localMaxDur = durMs;
                output.Add(new CyclonProjectedNote(
                    first.Track,
                    first.Tick,
                    last.Tick,
                    first.TimeMs,
                    last.TimeMs,
                    CyclonNoteKind.Move,
                    first.Attr,
                    activeChain.ToArray()));
                activeChain.Clear();
            };

            for (int i = 0; i < rawEvents.Count; i++)
            {
                RawMoveEvent ev = rawEvents[i];
                if (ev.Attr == startAttr)
                {
                    flush();
                    activeChain.Add(new CyclonMoveWaypoint(ev.Tick, ev.TimeMs, ev.Track, ev.Attr));
                }
                else if (activeChain.Count > 0)
                {
                    if (ev.Tick > activeChain[0].Tick + 0.001)
                    {
                        activeChain.Add(new CyclonMoveWaypoint(ev.Tick, ev.TimeMs, ev.Track, ev.Attr));
                    }
                }
                else
                {
                    // Orphan move waypoint without a preceding start -> display as single red note.
                    output.Add(new CyclonProjectedNote(
                        ev.Track, ev.Tick, ev.Tick, ev.TimeMs, ev.TimeMs,
                        CyclonNoteKind.Move, ev.Attr,
                        new[] { new CyclonMoveWaypoint(ev.Tick, ev.TimeMs, ev.Track, ev.Attr) }));
                }
            }
            flush();
            maxDurationMs = localMaxDur;
        }
    }
}
