using System;
using System.Collections.Generic;

namespace DJMaxEditor.DJMax
{
    /// <summary>
    /// Legacy Technika .pt charts tag every pre-close repeat tick as a head (attribute 10).
    /// Gameplay Preview demotes those intermediates to Repeat/RepeatHold members so only the
    /// real series start keeps the head glyph; the timeline uses this same topology helper.
    /// </summary>
    internal static class TechnikaRepeatTopology
    {
        internal struct RepeatSpan
        {
            public RepeatSpan(int headVirtualTick, int endVirtualTick)
            {
                HeadVirtualTick = headVirtualTick;
                EndVirtualTick = endVirtualTick;
            }

            public readonly int HeadVirtualTick;
            public readonly int EndVirtualTick;
        }

        /// <summary>
        /// Attribute-10 notes that sit inside an open series before its end marker (or before
        /// a same-lane non-repeat note closes it). Callers paint these as repeat tails.
        /// </summary>
        public static HashSet<EventData> FindIntermediateHeads(TracksList tracks)
        {
            var intermediates = new HashSet<EventData>();
            if (tracks == null)
            {
                return intermediates;
            }

            foreach (TrackData track in tracks)
            {
                if (track == null || track.Idx > 3 || track.Events == null)
                {
                    continue;
                }
                CollectTrackRepeatSpans(track, null, intermediates);
            }

            return intermediates;
        }

        internal static void CollectTrackRepeatSpans(
            TrackData track,
            List<RepeatSpan> spansOut,
            HashSet<EventData> intermediatesOut)
        {
            if (track == null || track.Events == null)
            {
                return;
            }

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
                        intermediatesOut?.Add(evt);
                        lastMemberX = Math.Max(lastMemberX, evt.VirtualTick);
                    }
                    else
                    {
                        if (open && lastMemberX > headX)
                        {
                            spansOut?.Add(new RepeatSpan(headX, lastMemberX));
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
                        spansOut?.Add(new RepeatSpan(headX, lastMemberX));
                    }
                    open = false;
                    endSeen = false;
                }
            }

            if (open && lastMemberX > headX)
            {
                spansOut?.Add(new RepeatSpan(headX, lastMemberX));
            }
        }
    }
}
