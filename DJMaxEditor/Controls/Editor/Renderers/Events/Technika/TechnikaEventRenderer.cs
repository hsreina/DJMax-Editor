using DJMaxEditor.DJMax;
using System;
using System.Collections.Generic;
using System.Drawing;

namespace DJMaxEditor.Controls.Editor.Renderers.Events
{
    internal class TechnikaThemeRenderer : EventRenderer
    {
        // Authentic DJMAX Technika 3 proportions inside the 120-unit editor lane:
        // All 5 main circular heads share identical 116x116 outer ring diameter in T3,
        // drawn uniformly at 96x96 here. RepeatTail (90x90) scales 1:1 to 96x96, and
        // 76px elements (PressEnd orb, Drag body, Repeat rail, Press beam) scale by 76/90 (~81px).
        private const int HeadSize = 96;
        private const int RepeatTailSize = 96;
        private const int PressEndSize = 81;
        private const int DragBodyHeight = 81;
        private const int RepeatLineHeight = 81;
        private const int PressLineHeight = 81;
        private const int HoldTubeHeight = 96;
        // In T3's line_nor_end (26x90) and long_note_end (25x90), columns 0..8 are tube body,
        // columns 9..10 are the bright end cap bar, and columns 11..end are soft outer glow.
        private const double HoldCapJoinColumn = 10.0;
        private const int DragStemSourceWidth = 2;
        private const int DragTipSourceWidth = 27;
        private const int RepeatLineStemSourceWidth = 2;
        // Technika 3's notepressstart.png arrow points left; subtracting 180 deg aligns it
        // with the bearing angle toward the next chain waypoint.
        private const double PressHeadArtDegrees = 180.0;

        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player1Visible, "P1 Visible", 0, 3);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, Brushes.Red, "P1 notes special", 4, 7);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "P2 Visible", 8, 11);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, Brushes.Azure, "P2 notes special", 12, 15);
        }

        public override string GetName()
        {
            return "Technika";
        }

        public override IEnumerable<KeyValuePair<string, EventData>> GetTemplates()
        {
            var list = new List<KeyValuePair<string, EventData>>();

            list.Add(this.CreateNoteFromEventData(
                "Basic note",
                new EventData()
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.BasicNote,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Basic note long",
                new EventData()
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.BasicNote,
                    Duration = 9,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Repeat note",
                new EventData()
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.RepeatNote,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Repeat note end",
                new EventData()
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.RepeatNoteEnd,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Long hold note",
                new EventData()
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.LongHoldNote,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Press note",
                new EventData()
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.PressNote,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Press note end",
                new EventData()
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.PressNoteEnd,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Tempo",
                new EventData()
                {
                    EventType = EventType.Tempo,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Volume",
                new EventData()
                {
                    EventType = EventType.Volume,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Beat",
                new EventData()
                {
                    EventType = EventType.Beat,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Video start",
                new EventData()
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.VideoStart,
                }
            ));

            return list;
        }

        public override void RenderEventData(GraphicsWrapper g, EventData eventData, Rectangle eventRectangle, int centerX, int centerY)
        {
            switch (eventData.EventType)
            {
                case EventType.Note:
                    RenderNote(g, eventData, eventRectangle, centerX, centerY);
                    break;
                case EventType.Tempo:
                    DrawImage(g, DJMRessources.metronome, centerX - (90 / 2), centerY - (90 / 2), 90, 90);
                    break;
                case EventType.Volume:
                    DrawImage(g, DJMRessources.volume, centerX - (64 / 2), centerY - (64 / 2), 64, 64);
                    break;
                case EventType.Beat:
                    DrawImage(g, DJMRessources.beat, centerX - (90 / 2), centerY - (90 / 2), 90, 90);
                    break;
                default:
                    g.DrawImage(DJMRessources.unknowNote, eventRectangle, 0, 0, 90, 90, GraphicsUnit.Pixel, null);
                    break;
            }
        }

        public override void RenderNote(GraphicsWrapper g, EventData eventData, Rectangle eventRectangle, int centerX, int centerY)
        {
            int x = centerX;
            int y = centerY;

            if (eventData.Attribute == (byte)EventAttribute.BasicNote)
            {
                if (eventData.Duration > 6)
                {
                    DrawDragBody(g, TechnikaHdAssets.DragBody, x, y, eventData.VirtualDuration, DragBodyHeight);
                    DrawImageHd(g, TechnikaHdAssets.LongHead, x - (HeadSize / 2), y - (HeadSize / 2), HeadSize, HeadSize);
                }
                else if (_implicitChainNodes.Contains(eventData))
                {
                    // Legacy .pt chain waypoint stored with Attribute 0 inside a PressNote..PressNoteEnd span.
                    DrawImageHd(g, TechnikaHdAssets.PressEnd, x - (PressEndSize / 2), y - (PressEndSize / 2), PressEndSize, PressEndSize);
                }
                else
                {
                    DrawImageHd(g, TechnikaHdAssets.Basic, x - (HeadSize / 2), y - (HeadSize / 2), HeadSize, HeadSize);
                }
            }
            else if (eventData.Attribute == (byte)EventAttribute.PressNote)
            {
                Image pressHead = TechnikaHdAssets.PressHead ?? TechnikaHdAssets.LongHead;
                if (_pressHeadAngles.TryGetValue(eventData, out float angle))
                {
                    g.DrawRotatedImage(pressHead, x, y, HeadSize, HeadSize, angle);
                }
                else
                {
                    DrawImageHd(g, pressHead, x - (HeadSize / 2), y - (HeadSize / 2), HeadSize, HeadSize);
                }
            }
            else if (eventData.Attribute == (byte)EventAttribute.PressNoteEnd)
            {
                DrawImageHd(g, TechnikaHdAssets.PressEnd, x - (PressEndSize / 2), y - (PressEndSize / 2), PressEndSize, PressEndSize);
            }
            else if (eventData.Attribute == (byte)EventAttribute.RepeatNote)
            {
                if (eventData.Duration > 6)
                {
                    DrawNeonHold(g, TechnikaHdAssets.RepeatHoldLine, TechnikaHdAssets.RepeatHoldEnd, x, y, eventData.VirtualDuration, HoldTubeHeight);
                }

                // Legacy .pt intermediate repeat notes carry Attribute 10 until the final RepeatNoteEnd (11);
                // in-game they render as the purple diamond (repeattail), not a second circular head.
                if (_intermediateRepeatNotes.Contains(eventData))
                {
                    DrawImageHd(g, TechnikaHdAssets.RepeatTail, x - (RepeatTailSize / 2), y - (RepeatTailSize / 2), RepeatTailSize, RepeatTailSize);
                }
                else
                {
                    DrawImageHd(g, TechnikaHdAssets.RepeatHead, x - (HeadSize / 2), y - (HeadSize / 2), HeadSize, HeadSize);
                }
            }
            else if (eventData.Attribute == (byte)EventAttribute.RepeatNoteEnd)
            {
                if (eventData.Duration > 6)
                {
                    DrawNeonHold(g, TechnikaHdAssets.RepeatHoldLine, TechnikaHdAssets.RepeatHoldEnd, x, y, eventData.VirtualDuration, HoldTubeHeight);
                }
                DrawImageHd(g, TechnikaHdAssets.RepeatTail, x - (RepeatTailSize / 2), y - (RepeatTailSize / 2), RepeatTailSize, RepeatTailSize);
            }
            else if (eventData.Attribute == (byte)EventAttribute.LongHoldNote)
            {
                DrawNeonHold(g, TechnikaHdAssets.HoldGauge, TechnikaHdAssets.HoldEnd, x, y, eventData.VirtualDuration, HoldTubeHeight);
                DrawImageHd(g, TechnikaHdAssets.HoldHead, x - (HeadSize / 2), y - (HeadSize / 2), HeadSize, HeadSize);
            }
            else if (eventData.Attribute == (byte)EventAttribute.VideoStart)
            {
                DrawImage(g, DJMRessources.videoStart, x - (90 / 2), y - (90 / 2), 90, 90);
            }
            else
            {
                DrawImage(g, DJMRessources.unknowNote, x - (90 / 2), y - (90 / 2), 90, 90);
            }
        }

        private static void DrawImageHd(GraphicsWrapper g, Image image, int x, int y, int width, int height)
        {
            if (image == null)
            {
                return;
            }
            g.DrawImage(
                image,
                new Rectangle(x, y, width, height),
                0,
                0,
                image.Width,
                image.Height,
                GraphicsUnit.Pixel,
                null);
        }

        private static void DrawDragBody(GraphicsWrapper g, Image body, int x, int y, int duration, int height)
        {
            if (body == null || duration <= 0)
            {
                return;
            }
            int half = height / 2;
            int srcH = body.Height;
            int stemW = Math.Min(DragStemSourceWidth, body.Width);
            int tipSrcW = Math.Min(DragTipSourceWidth, body.Width);
            int tipDestW = Math.Max(1, (int)Math.Round(height * (tipSrcW / (double)Math.Max(1, srcH))));

            g.DrawImage(
                body,
                new Rectangle(x, y - half, duration, height),
                0,
                0,
                stemW,
                srcH,
                GraphicsUnit.Pixel,
                null);
            g.DrawImage(
                body,
                new Rectangle(x + duration, y - half, tipDestW, height),
                0,
                0,
                tipSrcW,
                srcH,
                GraphicsUnit.Pixel,
                null);
        }

        /// <summary>
        /// Renders a Technika 3 neon hold tube (blue Long Hold or purple Repeat Hold) by
        /// stretching the 1px vertical gauge cross-section up to the cap's bright end-bar
        /// column so the tube and rounded end-cap meet cleanly with zero overlap bleed.
        /// </summary>
        private static void DrawNeonHold(GraphicsWrapper g, Image gauge, Image cap, int x, int y, int duration, int height)
        {
            if (duration <= 0)
            {
                return;
            }

            int half = height / 2;
            if (gauge == null)
            {
                DrawSolidTrail(g, HoldTrailFallbackBrush, x, y, duration, height);
                return;
            }

            if (cap == null || cap.Width <= 0 || cap.Height <= 0)
            {
                g.DrawImage(
                    gauge,
                    new Rectangle(x, y - half, duration, height),
                    0,
                    0,
                    gauge.Width,
                    gauge.Height,
                    GraphicsUnit.Pixel,
                    null);
                return;
            }

            double scale = height / (double)cap.Height;
            int capDestW = Math.Max(1, (int)Math.Round(cap.Width * scale));
            int capJoinOffset = Math.Max(1, (int)Math.Round(HoldCapJoinColumn * scale));

            if (duration > capJoinOffset)
            {
                int bodyW = duration - capJoinOffset;
                g.DrawImage(
                    gauge,
                    new Rectangle(x, y - half, bodyW, height),
                    0,
                    0,
                    gauge.Width,
                    gauge.Height,
                    GraphicsUnit.Pixel,
                    null);
                g.DrawImage(
                    cap,
                    new Rectangle(x + bodyW, y - half, capDestW, height),
                    0,
                    0,
                    cap.Width,
                    cap.Height,
                    GraphicsUnit.Pixel,
                    null);
            }
            else
            {
                // Very short hold: place cap so its bright end bar still aligns at x + duration.
                int srcStart = Math.Max(0, (int)Math.Floor(HoldCapJoinColumn - (duration / scale)));
                int srcW = Math.Max(1, cap.Width - srcStart);
                int destW = Math.Max(1, (int)Math.Round(srcW * scale));
                g.DrawImage(
                    cap,
                    new Rectangle(x, y - half, destW, height),
                    srcStart,
                    0,
                    srcW,
                    cap.Height,
                    GraphicsUnit.Pixel,
                    null);
            }
        }

        private static void DrawRepeatConnector(GraphicsWrapper g, int headX, int endX, int centerY)
        {
            int length = endX - headX;
            if (length <= 0)
            {
                return;
            }

            Image line = TechnikaHdAssets.RepeatLine;
            if (line == null || line.Width <= 0 || line.Height <= 0)
            {
                DrawSolidTrail(g, RepeatTrailFallbackBrush, headX, centerY, length, 90);
                return;
            }

            int half = RepeatLineHeight / 2;
            int stemW = Math.Min(RepeatLineStemSourceWidth, line.Width);
            g.DrawImage(
                line,
                new Rectangle(headX, centerY - half, length, RepeatLineHeight),
                0,
                0,
                stemW,
                line.Height,
                GraphicsUnit.Pixel,
                null);
        }

        private static readonly Brush HoldTrailFallbackBrush =
            new SolidBrush(Color.FromArgb(140, 45, 100, 235));

        private static readonly Brush RepeatTrailFallbackBrush =
            new SolidBrush(Color.FromArgb(140, 155, 65, 225));

        private static readonly Pen PressTrailFallbackPen =
            new Pen(Color.FromArgb(200, 245, 195, 45), 14f);

        private static void DrawSolidTrail(GraphicsWrapper g, Brush brush, int x, int y, int duration, int height)
        {
            if (duration <= 0)
            {
                return;
            }
            int lineHeight = height / 3;
            g.FillRectangle(brush, x, y - lineHeight / 2, duration, lineHeight);
        }

        private struct RepeatSeriesSpan
        {
            public RepeatSeriesSpan(int headX, int endX, int centerY)
            {
                HeadX = headX;
                EndX = endX;
                CenterY = centerY;
            }

            public readonly int HeadX;
            public readonly int EndX;
            public readonly int CenterY;
        }

        private struct PressChainSegment
        {
            public PressChainSegment(int ax, int ay, int bx, int by)
            {
                Ax = ax;
                Ay = ay;
                Bx = bx;
                By = by;
            }

            public readonly int Ax;
            public readonly int Ay;
            public readonly int Bx;
            public readonly int By;
        }

        private EventData[] _cachedSeriesEventsRef;
        private readonly List<RepeatSeriesSpan> _cachedRepeatSpans = new List<RepeatSeriesSpan>();
        private readonly List<PressChainSegment> _cachedPressSegments = new List<PressChainSegment>();
        private readonly HashSet<EventData> _intermediateRepeatNotes = new HashSet<EventData>();
        private readonly HashSet<EventData> _implicitChainNodes = new HashSet<EventData>();
        private readonly Dictionary<EventData, float> _pressHeadAngles = new Dictionary<EventData, float>();

        // Exposed internally for regression tests verifying chart-wide fixups.
        internal bool IsIntermediateRepeatNote(EventData evt) => evt != null && _intermediateRepeatNotes.Contains(evt);
        internal bool IsImplicitChainNode(EventData evt) => evt != null && _implicitChainNodes.Contains(evt);
        internal bool TryGetPressHeadAngle(EventData evt, out float angle) => _pressHeadAngles.TryGetValue(evt, out angle);
        internal int CachedRepeatSpanCount => _cachedRepeatSpans.Count;
        internal int CachedPressSegmentCount => _cachedPressSegments.Count;

        internal void EnsureSeriesCache(TracksList tracks)
        {
            if (tracks == null)
            {
                return;
            }

            EventData[] currentEvents = tracks.Events;
            if (ReferenceEquals(currentEvents, _cachedSeriesEventsRef))
            {
                return;
            }

            _cachedSeriesEventsRef = currentEvents;
            _cachedRepeatSpans.Clear();
            _cachedPressSegments.Clear();
            _intermediateRepeatNotes.Clear();
            _implicitChainNodes.Clear();
            _pressHeadAngles.Clear();

            var chainCandidates = new List<PressChainMember>(64);

            foreach (TrackData track in tracks)
            {
                if (track == null || track.Events == null)
                {
                    continue;
                }

                int centerY = (int)track.Idx * EventsRenderer.VirtualTrackheight +
                    EventsRenderer.VirtualTrackheight / 2;

                CollectRepeatSpans(track, centerY, _cachedRepeatSpans, _intermediateRepeatNotes);

                if (track.Idx <= 3)
                {
                    foreach (EventData evt in track.Events)
                    {
                        if (evt == null || evt.EventType != EventType.Note)
                        {
                            continue;
                        }
                        byte attr = evt.Attribute;
                        if (attr == (byte)EventAttribute.PressNote ||
                            attr == (byte)EventAttribute.PressNoteEnd ||
                            (attr == (byte)EventAttribute.BasicNote && evt.Duration <= 6))
                        {
                            chainCandidates.Add(new PressChainMember(evt, centerY));
                        }
                    }
                }
            }

            BuildPressChains(chainCandidates);
        }

        private void BuildPressChains(List<PressChainMember> candidates)
        {
            if (candidates.Count < 2)
            {
                return;
            }

            candidates.Sort(ComparePressChainMembers);

            // Pass 1: find explicit PressNote (5) .. last PressNoteEnd (6) spans.
            var headIndices = new List<int>();
            var spanEndTicks = new List<int>();
            var spanExplicitNodeTicks = new List<HashSet<int>>();
            int openSpan = -1;

            for (int i = 0; i < candidates.Count; i++)
            {
                byte attr = candidates[i].Event.Attribute;
                if (attr == (byte)EventAttribute.PressNote)
                {
                    headIndices.Add(i);
                    spanEndTicks.Add(candidates[i].Event.VirtualTick);
                    spanExplicitNodeTicks.Add(new HashSet<int>());
                    openSpan = headIndices.Count - 1;
                }
                else if (attr == (byte)EventAttribute.PressNoteEnd && openSpan >= 0)
                {
                    int tick = candidates[i].Event.VirtualTick;
                    if (tick > spanEndTicks[openSpan])
                    {
                        spanEndTicks[openSpan] = tick;
                    }
                    spanExplicitNodeTicks[openSpan].Add(tick);
                }
            }

            if (headIndices.Count == 0)
            {
                return;
            }

            // Pass 2: assemble ordered members per span, absorbing legacy Attribute 0 waypoints
            // strictly inside (headTick, spanEndTick] that do not share an explicit node's tick.
            var spanMembers = new List<PressChainMember>(16);
            for (int s = 0; s < headIndices.Count; s++)
            {
                int startIdx = headIndices[s];
                int limitIdx = s + 1 < headIndices.Count ? headIndices[s + 1] : candidates.Count;
                int headTick = candidates[startIdx].Event.VirtualTick;
                int endTick = spanEndTicks[s];
                if (endTick <= headTick)
                {
                    continue;
                }

                spanMembers.Clear();
                spanMembers.Add(candidates[startIdx]);
                HashSet<int> explicitTicks = spanExplicitNodeTicks[s];

                for (int i = startIdx + 1; i < limitIdx; i++)
                {
                    PressChainMember m = candidates[i];
                    byte attr = m.Event.Attribute;
                    if (attr == (byte)EventAttribute.PressNoteEnd)
                    {
                        spanMembers.Add(m);
                    }
                    else if (attr == (byte)EventAttribute.BasicNote &&
                        m.Event.VirtualTick > headTick &&
                        m.Event.VirtualTick <= endTick &&
                        !explicitTicks.Contains(m.Event.VirtualTick))
                    {
                        _implicitChainNodes.Add(m.Event);
                        spanMembers.Add(m);
                    }
                }

                if (spanMembers.Count < 2)
                {
                    continue;
                }

                for (int m = 1; m < spanMembers.Count; m++)
                {
                    PressChainMember a = spanMembers[m - 1];
                    PressChainMember b = spanMembers[m];
                    _cachedPressSegments.Add(new PressChainSegment(
                        a.Event.VirtualTick, a.CenterY,
                        b.Event.VirtualTick, b.CenterY));
                }

                // Aim the chain head arrow directly at its first connected waypoint.
                PressChainMember head = spanMembers[0];
                PressChainMember firstNext = spanMembers[1];
                double dx = firstNext.Event.VirtualTick - head.Event.VirtualTick;
                double dy = firstNext.CenterY - head.CenterY;
                if (Math.Abs(dx) > 0.001 || Math.Abs(dy) > 0.001)
                {
                    float degrees = (float)((Math.Atan2(dy, dx) * (180.0 / Math.PI)) - PressHeadArtDegrees);
                    _pressHeadAngles[head.Event] = degrees;
                }
            }
        }

        private static void CollectRepeatSpans(
            TrackData track,
            int centerY,
            List<RepeatSeriesSpan> output,
            HashSet<EventData> intermediateRepeats)
        {
            const byte headAttr = (byte)EventAttribute.RepeatNote;
            const byte endAttr = (byte)EventAttribute.RepeatNoteEnd;
            bool open = false;
            bool endSeen = false;
            int headX = 0;
            int lastMemberX = 0;

            foreach (EventData evt in track.Events)
            {
                if (evt == null || evt.EventType != EventType.Note)
                {
                    continue;
                }

                byte attr = evt.Attribute;
                if (attr == headAttr)
                {
                    if (open && !endSeen)
                    {
                        // Intermediate repeat hit in a legacy .pt series: renders as RepeatTail diamond.
                        intermediateRepeats.Add(evt);
                        lastMemberX = Math.Max(lastMemberX, evt.VirtualTick);
                    }
                    else
                    {
                        if (open && lastMemberX > headX)
                        {
                            output.Add(new RepeatSeriesSpan(headX, lastMemberX, centerY));
                        }
                        open = true;
                        endSeen = false;
                        headX = evt.VirtualTick;
                        lastMemberX = evt.VirtualTick;
                    }
                }
                else if (attr == endAttr)
                {
                    if (open)
                    {
                        endSeen = true;
                        lastMemberX = Math.Max(lastMemberX, evt.VirtualTick);
                    }
                }
                else if (open)
                {
                    if (lastMemberX > headX)
                    {
                        output.Add(new RepeatSeriesSpan(headX, lastMemberX, centerY));
                    }
                    open = false;
                    endSeen = false;
                }
            }

            if (open && lastMemberX > headX)
            {
                output.Add(new RepeatSeriesSpan(headX, lastMemberX, centerY));
            }
        }

        /// <summary>
        /// Draws same-track Repeat connector rails (noterepeatline) and cross-lane
        /// Press/Chain golden beams (notepressline) underneath note heads.
        /// </summary>
        public void RenderSeriesLinks(
            GraphicsWrapper g,
            TracksList tracks,
            Rectangle bounds)
        {
            if (g == null || tracks == null)
            {
                return;
            }

            EnsureSeriesCache(tracks);

            int halfTrack = EventsRenderer.VirtualTrackheight / 2;
            for (int i = 0; i < _cachedRepeatSpans.Count; i++)
            {
                RepeatSeriesSpan span = _cachedRepeatSpans[i];
                if (span.CenterY + halfTrack < bounds.Top || span.CenterY - halfTrack > bounds.Bottom ||
                    span.HeadX > bounds.Right || span.EndX < bounds.Left)
                {
                    continue;
                }
                DrawRepeatConnector(g, span.HeadX, span.EndX, span.CenterY);
            }

            Image pressLine = TechnikaHdAssets.PressLine;
            for (int i = 0; i < _cachedPressSegments.Count; i++)
            {
                PressChainSegment seg = _cachedPressSegments[i];
                if (Math.Max(seg.Ax, seg.Bx) < bounds.Left ||
                    Math.Min(seg.Ax, seg.Bx) > bounds.Right ||
                    Math.Max(seg.Ay, seg.By) + halfTrack < bounds.Top ||
                    Math.Min(seg.Ay, seg.By) - halfTrack > bounds.Bottom)
                {
                    continue;
                }
                if (pressLine != null)
                {
                    g.DrawRotatedSegment(pressLine, seg.Ax, seg.Ay, seg.Bx, seg.By, PressLineHeight);
                }
                else
                {
                    g.DrawLine(PressTrailFallbackPen, seg.Ax, seg.Ay, seg.Bx, seg.By);
                }
            }
        }

        private static int ComparePressChainMembers(PressChainMember a, PressChainMember b)
        {
            int tick = a.Event.VirtualTick.CompareTo(b.Event.VirtualTick);
            if (tick != 0)
            {
                return tick;
            }
            return a.CenterY.CompareTo(b.CenterY);
        }

        private struct PressChainMember
        {
            public PressChainMember(EventData evt, int centerY)
            {
                Event = evt;
                CenterY = centerY;
            }

            public readonly EventData Event;
            public readonly int CenterY;
        }
    }

    /// <summary>
    /// Named Technika note skin renderer for the top toolbar Skin picker, backed by a concrete
    /// <see cref="Preview.TechnikaSpriteStyle"/> directory (such as the 13 official Technika 3
    /// skins under <c>LocalAssets\Technika3\note\pop\0..12</c>). Inherits all Technika repeat
    /// rails, press/chain beams, and note templates from <see cref="TechnikaThemeRenderer"/>.
    /// </summary>
    internal sealed class TechnikaSpriteEventRenderer : TechnikaThemeRenderer
    {
        private readonly Preview.TechnikaSpriteStyle _style;
        private readonly string _displayName;

        public TechnikaSpriteEventRenderer(Preview.TechnikaSpriteStyle style)
        {
            _style = style ?? throw new ArgumentNullException(nameof(style));
            string label = !string.IsNullOrWhiteSpace(style.SkinName)
                ? style.SkinName
                : style.DisplayName;
            _displayName = label.StartsWith("Technika:", StringComparison.OrdinalIgnoreCase)
                ? label
                : "Technika: " + label;
        }

        public Preview.TechnikaSpriteStyle Style => _style;

        public string StyleId => _style.Id;

        public string NoteRoot => _style.NoteRoot;

        public int SetNumber => _style.SetNumber;

        public override string GetName()
        {
            return _displayName;
        }
    }
}
