using System;
using System.Collections.Generic;
using System.Drawing;
using DJMaxEditor.DJMax;

namespace DJMaxEditor.Controls.Editor.Renderers.Events
{
    /// <summary>
    /// Authentic BEATCRAFT CYCLON note renderer for the Horizontal Timeline and Notes Palette.
    /// Uses unpacked official HD sprites from <see cref="CyclonHdAssets"/> (<c>LocalAssets\Cyclon</c>)
    /// for all four CYCLON note families:
    /// - Normal (green orb, attr=0)
    /// - Long Hold (blue orb + cyan LongLine beam + EndTail cap, attr=0 dur&gt;6)
    /// - Dir / Flick Up &amp; Down (yellow chevron orb, attr=10 CCW / attr=11 CW)
    /// - Move / Slide Chain (red orb + cross-lane crimson rail + RerEnd end orb, attr=1..3 / 5..7)
    /// Falls back cleanly to crisp vector emblems when local assets are absent.
    /// </summary>
    internal class CyclonThemeRenderer : EventRenderer
    {
        private const int HeadSize = 96;
        private const int MoveEndSize = 84;
        private const int LongBeamHeight = 82;
        private const int LongTailCapWidth = 54;
        private const int MoveRailThickness = 32;

        // Cached Move-chain segments & terminal nodes rebuilt only when TracksList.Events changes.
        private EventData[] _cachedSeriesEventsRef;
        private readonly List<MoveChainSegment> _cachedMoveSegments = new List<MoveChainSegment>(32);
        private readonly HashSet<EventData> _terminalMoveNodes = new HashSet<EventData>();
        private readonly Dictionary<EventData, float> _moveNodeAngles = new Dictionary<EventData, float>();

        private static readonly Pen MoveRailGlowPen = new Pen(Color.FromArgb(120, 255, 48, 72), 24f);
        private static readonly Pen MoveRailCorePen = new Pen(Color.FromArgb(240, 255, 118, 128), 10f);
        private static readonly Pen MoveRailCenterPen = new Pen(Color.FromArgb(245, 255, 224, 224), 4f);

        private struct MoveChainMember
        {
            public MoveChainMember(EventData evt, int centerY)
            {
                Event = evt;
                CenterY = centerY;
            }

            public readonly EventData Event;
            public readonly int CenterY;
        }

        private struct MoveChainSegment
        {
            public MoveChainSegment(int ax, int ay, int bx, int by)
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

        public override string GetName()
        {
            return "Cyclon";
        }

        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player1Visible, "Left (11h-6h)", 0, 5);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "Right (5h-12h)", 6, 11);
        }

        public override IEnumerable<KeyValuePair<string, EventData>> GetTemplates()
        {
            return new List<KeyValuePair<string, EventData>>
            {
                CreateNoteFromEventData("Normal note", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = 0
                }),
                CreateNoteFromEventData("Long note", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = 0,
                    Duration = 24
                }),
                CreateNoteFromEventData("Dir Up (CCW)", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = 10
                }),
                CreateNoteFromEventData("Dir Down (CW)", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = 11
                }),
                CreateNoteFromEventData("Move Start (A)", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = 1
                }),
                CreateNoteFromEventData("Move + (A)", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = 2
                }),
                CreateNoteFromEventData("Move - (A)", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = 3
                }),
                CreateNoteFromEventData("Move Start (B)", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = 5
                }),
                CreateNoteFromEventData("Tempo", new EventData { EventType = EventType.Tempo }),
                CreateNoteFromEventData("Volume", new EventData { EventType = EventType.Volume }),
                CreateNoteFromEventData("Beat", new EventData { EventType = EventType.Beat }),
                CreateNoteFromEventData("BGM / Video", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.VideoStart
                })
            };
        }

        public override void RenderEventData(
            GraphicsWrapper g,
            EventData eventData,
            Rectangle eventRectangle,
            int centerX,
            int centerY)
        {
            switch (eventData.EventType)
            {
                case EventType.Note:
                    RenderNote(g, eventData, eventRectangle, centerX, centerY);
                    break;
                case EventType.Tempo:
                    DrawImage(g, DJMRessources.metronome, centerX - 45, centerY - 45, 90, 90);
                    break;
                case EventType.Volume:
                    DrawImage(g, DJMRessources.volume, centerX - 32, centerY - 32, 64, 64);
                    break;
                case EventType.Beat:
                    DrawImage(g, DJMRessources.beat, centerX - 45, centerY - 45, 90, 90);
                    break;
                default:
                    DrawImage(g, DJMRessources.unknowNote, eventRectangle.X, eventRectangle.Y, 90, 90);
                    break;
            }
        }

        public override void RenderNote(
            GraphicsWrapper g,
            EventData eventData,
            Rectangle eventRectangle,
            int centerX,
            int centerY)
        {
            CyclonHdAssets.EnsureLoaded();

            byte attr = eventData.Attribute;
            bool isPalettePreview =
                eventRectangle.X == 0 &&
                eventRectangle.Y == 0 &&
                eventRectangle.Width == 90 &&
                eventRectangle.Height == 90 &&
                centerX == 70 &&
                centerY == 70;

            if (attr == (byte)EventAttribute.VideoStart)
            {
                DrawImage(g, DJMRessources.videoStart, centerX - 45, centerY - 45, 90, 90);
                return;
            }

            int headSize = isPalettePreview ? 88 : HeadSize;
            int half = headSize / 2;

            // Dir / Flick notes (attr 10 = Up/CCW, attr 11 = Down/CW)
            if (attr == 10 || attr == 11)
            {
                Bitmap sprite = attr == 10 ? CyclonHdAssets.DirNote : CyclonHdAssets.DirNoteDown;
                if (sprite != null)
                {
                    DrawImageHd(g, sprite, centerX - half, centerY - half, headSize, headSize);
                }
                else
                {
                    DrawFallbackOrb(g, centerX, centerY, headSize, Color.FromArgb(250, 204, 21), attr == 10 ? "▲" : "▼");
                }
                return;
            }

            // Move / Slide chain notes (channel A: 1,2,3; channel B: 5,6,7)
            if (IsMoveAttr(attr))
            {
                bool isStart = attr == 1 || attr == 5;
                bool isTerminal = !isStart && _terminalMoveNodes.Contains(eventData);

                if (isTerminal)
                {
                    int endSize = isPalettePreview ? 78 : MoveEndSize;
                    int endHalf = endSize / 2;
                    Bitmap endSprite = CyclonHdAssets.RerEnd ?? CyclonHdAssets.RedNote;
                    if (endSprite != null)
                    {
                        DrawImageHd(g, endSprite, centerX - endHalf, centerY - endHalf, endSize, endSize);
                    }
                    else
                    {
                        DrawFallbackOrb(g, centerX, centerY, endSize, Color.FromArgb(239, 68, 68), "◎");
                    }
                    return;
                }

                Bitmap redSprite = isStart
                    ? (CyclonHdAssets.RedNote ?? CyclonHdAssets.RedNoteArrow)
                    : ((attr == 2 || attr == 6)
                        ? (CyclonHdAssets.RedNoteArrowFlipped ?? CyclonHdAssets.RedNoteFlipped ?? CyclonHdAssets.RedNote)
                        : (CyclonHdAssets.RedNoteArrow ?? CyclonHdAssets.RedNote));

                if (redSprite != null)
                {
                    if (_moveNodeAngles.TryGetValue(eventData, out float angle))
                    {
                        Bitmap oriented = CyclonHdAssets.RedNoteArrow ?? CyclonHdAssets.RedNote;
                        g.DrawRotatedImage(oriented, centerX, centerY, headSize, headSize, angle);
                    }
                    else
                    {
                        DrawImageHd(g, redSprite, centerX - half, centerY - half, headSize, headSize);
                    }
                }
                else
                {
                    DrawFallbackOrb(g, centerX, centerY, headSize, Color.FromArgb(239, 68, 68), isStart ? "▶" : "●");
                }
                return;
            }

            // Long Hold note (blue orb + cyan LongLine beam + EndTail cap)
            if (eventData.Duration > 6)
            {
                int beamLen = isPalettePreview ? 52 : Math.Max(0, (int)eventData.VirtualDuration);
                int beamH = isPalettePreview ? 62 : LongBeamHeight;
                int capW = isPalettePreview ? 28 : LongTailCapWidth;
                if (beamLen > 0)
                {
                    DrawLongBeam(g, centerX, centerY, beamLen, beamH, capW);
                }

                Bitmap longSprite = CyclonHdAssets.LongNote;
                if (longSprite != null)
                {
                    DrawImageHd(g, longSprite, centerX - half, centerY - half, headSize, headSize);
                }
                else
                {
                    DrawFallbackOrb(g, centerX, centerY, headSize, Color.FromArgb(38, 166, 255), null);
                }
                return;
            }

            // Normal tap note (green glowing orb)
            Bitmap normalSprite = CyclonHdAssets.NormalNote;
            if (normalSprite != null)
            {
                DrawImageHd(g, normalSprite, centerX - half, centerY - half, headSize, headSize);
            }
            else
            {
                DrawFallbackOrb(g, centerX, centerY, headSize, Color.FromArgb(74, 222, 128), null);
            }
        }

        /// <summary>
        /// Renders crimson cross-lane rails connecting BEATCRAFT CYCLON Move/Slide chains
        /// (channel A: attr 1 -> 2/3, channel B: attr 5 -> 6/7) underneath note heads.
        /// Mirrors real-cabinet <c>ScorePlayer.CheckMoveNote</c>.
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
            CyclonHdAssets.EnsureLoaded();

            int halfTrack = EventsRenderer.VirtualTrackheight / 2;
            Image railTex = CyclonHdAssets.MoveFrontLine;

            for (int i = 0; i < _cachedMoveSegments.Count; i++)
            {
                MoveChainSegment seg = _cachedMoveSegments[i];
                if (Math.Max(seg.Ax, seg.Bx) < bounds.Left ||
                    Math.Min(seg.Ax, seg.Bx) > bounds.Right ||
                    Math.Max(seg.Ay, seg.By) + halfTrack < bounds.Top ||
                    Math.Min(seg.Ay, seg.By) - halfTrack > bounds.Bottom)
                {
                    continue;
                }

                if (railTex != null)
                {
                    g.DrawRotatedSegment(railTex, seg.Ax, seg.Ay, seg.Bx, seg.By, MoveRailThickness);
                }
                else
                {
                    g.DrawLine(MoveRailGlowPen, seg.Ax, seg.Ay, seg.Bx, seg.By);
                    g.DrawLine(MoveRailCorePen, seg.Ax, seg.Ay, seg.Bx, seg.By);
                    g.DrawLine(MoveRailCenterPen, seg.Ax, seg.Ay, seg.Bx, seg.By);
                }
            }
        }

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
            _cachedMoveSegments.Clear();
            _terminalMoveNodes.Clear();
            _moveNodeAngles.Clear();

            var channelA = new List<MoveChainMember>(32);
            var channelB = new List<MoveChainMember>(32);

            foreach (TrackData track in tracks)
            {
                if (track == null || track.Events == null || track.Idx >= 12)
                {
                    continue;
                }

                int centerY = (int)track.Idx * EventsRenderer.VirtualTrackheight +
                    EventsRenderer.VirtualTrackheight / 2;

                foreach (EventData evt in track.Events)
                {
                    if (evt == null || evt.EventType != EventType.Note)
                    {
                        continue;
                    }
                    byte attr = evt.Attribute;
                    if (attr == 1 || attr == 2 || attr == 3)
                    {
                        channelA.Add(new MoveChainMember(evt, centerY));
                    }
                    else if (attr == 5 || attr == 6 || attr == 7)
                    {
                        channelB.Add(new MoveChainMember(evt, centerY));
                    }
                }
            }

            BuildMoveChains(channelA, startAttr: 1);
            BuildMoveChains(channelB, startAttr: 5);
        }

        private void BuildMoveChains(List<MoveChainMember> members, byte startAttr)
        {
            if (members.Count < 2)
            {
                return;
            }

            members.Sort(CompareMoveMembers);

            var currentChain = new List<MoveChainMember>(8);
            Action flushChain = () =>
            {
                if (currentChain.Count >= 2)
                {
                    for (int k = 0; k < currentChain.Count - 1; k++)
                    {
                        MoveChainMember a = currentChain[k];
                        MoveChainMember b = currentChain[k + 1];
                        int ax = a.Event.VirtualTick;
                        int bx = b.Event.VirtualTick;
                        _cachedMoveSegments.Add(new MoveChainSegment(ax, a.CenterY, bx, b.CenterY));

                        double dx = bx - ax;
                        double dy = b.CenterY - a.CenterY;
                        if (dx * dx + dy * dy > 1.0)
                        {
                            // RedNoteArrow chevron points right (0 deg), so atan2(dy, dx) aims it at the next node.
                            _moveNodeAngles[a.Event] = (float)(Math.Atan2(dy, dx) * (180.0 / Math.PI));
                        }
                    }
                    _terminalMoveNodes.Add(currentChain[currentChain.Count - 1].Event);
                }
                currentChain.Clear();
            };

            for (int i = 0; i < members.Count; i++)
            {
                MoveChainMember m = members[i];
                if (m.Event.Attribute == startAttr)
                {
                    flushChain();
                    currentChain.Add(m);
                }
                else if (currentChain.Count > 0)
                {
                    // Match real game ScorePlayer.CheckMoveNote: ignore simultaneous start tick.
                    if (m.Event.VirtualTick > currentChain[0].Event.VirtualTick)
                    {
                        currentChain.Add(m);
                    }
                }
            }
            flushChain();
        }

        private static int CompareMoveMembers(MoveChainMember a, MoveChainMember b)
        {
            int tick = a.Event.VirtualTick.CompareTo(b.Event.VirtualTick);
            if (tick != 0)
            {
                return tick;
            }
            // Place start attributes (1 / 5) before waypoints at identical tick.
            bool aStart = a.Event.Attribute == 1 || a.Event.Attribute == 5;
            bool bStart = b.Event.Attribute == 1 || b.Event.Attribute == 5;
            if (aStart != bStart)
            {
                return aStart ? -1 : 1;
            }
            return a.CenterY.CompareTo(b.CenterY);
        }

        private static void DrawImageHd(GraphicsWrapper g, Image image, int x, int y, int width, int height)
        {
            if (image == null || width <= 0 || height <= 0)
            {
                return;
            }
            g.DrawImage(
                image,
                new Rectangle(x, y, width, height),
                0, 0, image.Width, image.Height,
                GraphicsUnit.Pixel, null);
        }

        private static bool IsMoveAttr(byte attr)
        {
            return (attr >= 1 && attr <= 3) || (attr >= 5 && attr <= 7);
        }

        private void DrawLongBeam(GraphicsWrapper g, int x, int y, int length, int beamHeight, int capWidth)
        {
            int top = y - (beamHeight / 2);
            Bitmap longLine = CyclonHdAssets.LongLine;
            Bitmap endTail = CyclonHdAssets.EndTail;

            if (longLine != null)
            {
                g.DrawImage(
                    longLine,
                    new Rectangle(x, top, length, beamHeight),
                    0, 0, longLine.Width, longLine.Height,
                    GraphicsUnit.Pixel, null);
                if (endTail != null && capWidth > 0)
                {
                    g.DrawImage(
                        endTail,
                        new Rectangle(x + length, top, capWidth, beamHeight),
                        0, 0, endTail.Width, endTail.Height,
                        GraphicsUnit.Pixel, null);
                }
                return;
            }

            using (var outerBrush = new SolidBrush(Color.FromArgb(145, 24, 134, 245)))
            using (var coreBrush = new SolidBrush(Color.FromArgb(230, 175, 234, 255)))
            {
                g.FillRectangle(outerBrush, x, top + 12, length + capWidth / 2, beamHeight - 24);
                g.FillRectangle(coreBrush, x, y - 9, length + capWidth / 3, 18);
            }
        }

        private static void DrawFallbackOrb(GraphicsWrapper g, int centerX, int centerY, int size, Color color, string glyph)
        {
            int half = size / 2;
            int inner = (int)(size * 0.62f);
            int innerHalf = inner / 2;
            using (var outerBrush = new SolidBrush(Color.FromArgb(220, color)))
            using (var ringPen = new Pen(Color.FromArgb(245, 255, 255, 255), 4f))
            using (var coreBrush = new SolidBrush(Color.FromArgb(240, 255, 255, 255)))
            {
                g.FillRectangle(outerBrush, centerX - half + 8, centerY - half + 8, size - 16, size - 16);
                g.DrawRectangle(ringPen, centerX - innerHalf, centerY - innerHalf, inner, inner);
                if (!string.IsNullOrEmpty(glyph))
                {
                    g.DrawCachedString(glyph, InfoFont2, coreBrush, centerX - 16, centerY - 18);
                }
            }
        }
    }
}
