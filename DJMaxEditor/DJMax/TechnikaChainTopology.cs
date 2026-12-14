using System.Collections.Generic;

namespace DJMaxEditor.DJMax
{
    /// <summary>
    /// Legacy Technika .pt charts often leave chain waypoints tagged as ordinary Basic
    /// notes. Gameplay and the playfield preview promote those taps to chain nodes when
    /// they fall strictly inside a ChainHead→ChainNode span; the timeline uses the same
    /// rule so its polyline and glyphs match gameplay preview.
    /// </summary>
    internal static class TechnikaChainTopology
    {
        internal sealed class ChainSpan
        {
            public readonly List<ChainMember> Members = new List<ChainMember>(8);
        }

        internal struct ChainMember
        {
            public ChainMember(EventData evt, int lane)
            {
                Event = evt;
                Lane = lane;
            }

            public readonly EventData Event;
            public readonly int Lane;
        }

        public static HashSet<EventData> FindImplicitChainNodes(TracksList tracks)
        {
            var implicitNodes = new HashSet<EventData>();
            AnalyzeChains(tracks, null, implicitNodes);
            return implicitNodes;
        }

        internal static void AnalyzeChains(
            TracksList tracks,
            List<ChainSpan> spansOut,
            HashSet<EventData> implicitNodesOut)
        {
            if (tracks == null)
            {
                return;
            }

            var notes = new List<ChainMember>(64);
            foreach (TrackData track in tracks)
            {
                if (track == null || track.Idx > 3 || track.Events == null)
                {
                    continue;
                }

                foreach (EventData evt in track.Events)
                {
                    if (evt == null || evt.EventType != EventType.Note)
                    {
                        continue;
                    }

                    byte attr = evt.Attribute;
                    if (attr != (byte)EventAttribute.BasicNote &&
                        attr != (byte)EventAttribute.PressNote &&
                        attr != (byte)EventAttribute.PressNoteEnd)
                    {
                        continue;
                    }

                    // Duration > 6 on attribute 0 is a drag hold, never a chain waypoint.
                    if (attr == (byte)EventAttribute.BasicNote && evt.Duration > 6)
                    {
                        continue;
                    }

                    notes.Add(new ChainMember(evt, (int)track.Idx));
                }
            }

            if (notes.Count < 2)
            {
                return;
            }

            notes.Sort(CompareNotes);

            // Pass 1: find explicit PressNote (5) .. last PressNoteEnd (6) spans.
            var headIndices = new List<int>();
            var spanEndVirtualTicks = new List<int>();
            var spanExplicitVirtualTicks = new List<HashSet<int>>();
            int openSpan = -1;

            for (int i = 0; i < notes.Count; i++)
            {
                byte attr = notes[i].Event.Attribute;
                if (attr == (byte)EventAttribute.PressNote)
                {
                    headIndices.Add(i);
                    spanEndVirtualTicks.Add(notes[i].Event.VirtualTick);
                    spanExplicitVirtualTicks.Add(new HashSet<int>());
                    openSpan = headIndices.Count - 1;
                }
                else if (attr == (byte)EventAttribute.PressNoteEnd && openSpan >= 0)
                {
                    int vTick = notes[i].Event.VirtualTick;
                    if (vTick > spanEndVirtualTicks[openSpan])
                    {
                        spanEndVirtualTicks[openSpan] = vTick;
                    }
                    spanExplicitVirtualTicks[openSpan].Add(vTick);
                }
            }

            if (headIndices.Count == 0)
            {
                return;
            }

            // Pass 2: assemble ordered members per span, absorbing legacy Attribute 0 waypoints
            // strictly inside (headVirtualTick, spanEndVirtualTick] that do not share an explicit
            // node's virtual tick.
            for (int s = 0; s < headIndices.Count; s++)
            {
                int startIdx = headIndices[s];
                int limitIdx = s + 1 < headIndices.Count ? headIndices[s + 1] : notes.Count;
                int headTick = notes[startIdx].Event.VirtualTick;
                int endTick = spanEndVirtualTicks[s];
                if (endTick <= headTick)
                {
                    continue;
                }

                ChainSpan span = spansOut != null ? new ChainSpan() : null;
                if (span != null)
                {
                    span.Members.Add(notes[startIdx]);
                }

                HashSet<int> explicitTicks = spanExplicitVirtualTicks[s];
                for (int i = startIdx + 1; i < limitIdx; i++)
                {
                    ChainMember m = notes[i];
                    byte attr = m.Event.Attribute;
                    if (attr == (byte)EventAttribute.PressNoteEnd)
                    {
                        span?.Members.Add(m);
                    }
                    else if (attr == (byte)EventAttribute.BasicNote &&
                        m.Event.VirtualTick > headTick &&
                        m.Event.VirtualTick <= endTick &&
                        !explicitTicks.Contains(m.Event.VirtualTick))
                    {
                        implicitNodesOut?.Add(m.Event);
                        span?.Members.Add(m);
                    }
                }

                if (span != null && span.Members.Count >= 2)
                {
                    spansOut.Add(span);
                }
            }
        }

        private static int CompareNotes(ChainMember a, ChainMember b)
        {
            int tick = a.Event.VirtualTick.CompareTo(b.Event.VirtualTick);
            if (tick != 0)
            {
                return tick;
            }

            // At the same virtual tick, close a previous chain (PressNoteEnd) before starting
            // a new chain (PressNote), and evaluate BasicNote after explicit markers.
            int orderA = AttributeOrder(a.Event.Attribute);
            int orderB = AttributeOrder(b.Event.Attribute);
            if (orderA != orderB)
            {
                return orderA.CompareTo(orderB);
            }

            return a.Lane.CompareTo(b.Lane);
        }

        private static int AttributeOrder(byte attr)
        {
            if (attr == (byte)EventAttribute.PressNoteEnd) return 0;
            if (attr == (byte)EventAttribute.PressNote) return 1;
            return 2;
        }
    }
}
