using System;
using System.Collections.Generic;
using System.Linq;
using DJMaxEditor.DJMax;
using DJMaxEditor.Files.FormatDetection;

namespace DJMaxEditor.Modes
{
    public enum VsrgGameStyle
    {
        DjmaxRespectV = 0,
        DjmaxTrilogy = 1,
        Ez2OnReboot = 2
    }

    public enum VsrgLaneRole
    {
        NormalKey = 0,
        CenterKey = 1,
        FxTrigger = 2,
        SideTrack = 3,
        SideKey = 4
    }

    public enum VsrgLaneColorSlot
    {
        White = 0,
        Blue = 1,
        Yellow = 2,
        RedFx = 3,
        SideCyan = 4,
        SideOrange = 5,
        EzPink = 6,
        EzGreen = 7
    }

    public enum VsrgScrollMode
    {
        XModBpm = 0,
        CModConstant = 1
    }

    public enum VsrgLaneCoverMode
    {
        Off = 0,
        Sudden20 = 1,
        Sudden35 = 2,
        Hidden25 = 3
    }

    /// <summary>
    /// Declarative specification of one playable VSRG lane (normal key, 5B center key,
    /// EZ2ON 8K side key, Respect V 8B 3-lane FX overlay, or Respect V half-field Side Track).
    /// </summary>
    public sealed class VsrgLaneSpec
    {
        public VsrgLaneSpec(
            int index,
            uint sourceTrackIdx,
            string sourceBmsChannel,
            string label,
            VsrgLaneRole role,
            VsrgLaneColorSlot colorSlot,
            int columnStart,
            int columnSpan,
            double widthWeight,
            bool isOverlay,
            int renderLayer)
        {
            Index = index;
            SourceTrackIdx = sourceTrackIdx;
            SourceBmsChannel = sourceBmsChannel;
            Label = label ?? string.Empty;
            Role = role;
            ColorSlot = colorSlot;
            ColumnStart = columnStart;
            ColumnSpan = Math.Max(1, columnSpan);
            WidthWeight = widthWeight > 0.0 ? widthWeight : 1.0;
            IsOverlay = isOverlay;
            RenderLayer = renderLayer;
        }

        public int Index { get; }
        public uint SourceTrackIdx { get; }
        public string SourceBmsChannel { get; }
        public string Label { get; }
        public VsrgLaneRole Role { get; }
        public VsrgLaneColorSlot ColorSlot { get; }
        public int ColumnStart { get; }
        public int ColumnSpan { get; }
        public double WidthWeight { get; }
        public bool IsOverlay { get; }
        public int RenderLayer { get; }
    }

    /// <summary>
    /// Complete lane layout and timing semantics for a vertical scrolling rhythm game chart
    /// (DJMax Respect V, DJMax Trilogy, EZ2ON REBOOT: R). Shared as the single source of truth
    /// between Gameplay Preview and future vertical chart editing surfaces.
    /// </summary>
    public sealed class VsrgModeProfile
    {
        private readonly Dictionary<uint, VsrgLaneSpec> _lanesByTrack;

        public VsrgModeProfile(
            VsrgGameStyle gameStyle,
            int keyCount,
            int visualColumnCount,
            int longNoteMinDurationNativeTicks,
            int splitAfterColumn,
            IReadOnlyList<VsrgLaneSpec> lanes)
        {
            GameStyle = gameStyle;
            KeyCount = Math.Max(1, keyCount);
            VisualColumnCount = Math.Max(1, visualColumnCount);
            LongNoteMinDurationNativeTicks = Math.Max(1, longNoteMinDurationNativeTicks);
            SplitAfterColumn = splitAfterColumn;
            Lanes = lanes ?? Array.Empty<VsrgLaneSpec>();

            _lanesByTrack = new Dictionary<uint, VsrgLaneSpec>(Lanes.Count);
            bool hasSide = false;
            bool hasFx = false;
            for (int i = 0; i < Lanes.Count; i++)
            {
                VsrgLaneSpec lane = Lanes[i];
                if (!_lanesByTrack.ContainsKey(lane.SourceTrackIdx))
                {
                    _lanesByTrack[lane.SourceTrackIdx] = lane;
                }
                if (lane.Role == VsrgLaneRole.SideTrack) hasSide = true;
                if (lane.Role == VsrgLaneRole.FxTrigger) hasFx = true;
            }
            HasSideTracks = hasSide;
            HasFxTriggers = hasFx;
            DisplayName = FormatDisplayName(gameStyle, KeyCount, hasSide, hasFx);
        }

        public VsrgGameStyle GameStyle { get; }
        public int KeyCount { get; }
        public int VisualColumnCount { get; }
        public int LongNoteMinDurationNativeTicks { get; }
        public int SplitAfterColumn { get; }
        public IReadOnlyList<VsrgLaneSpec> Lanes { get; }
        public bool HasSideTracks { get; }
        public bool HasFxTriggers { get; }
        public string DisplayName { get; }

        public bool TryGetLaneByTrack(uint trackIdx, out VsrgLaneSpec lane)
        {
            return _lanesByTrack.TryGetValue(trackIdx, out lane);
        }

        public bool IsLongNote(EventData evt)
        {
            return evt != null && evt.Duration >= LongNoteMinDurationNativeTicks;
        }

        private static string FormatDisplayName(
            VsrgGameStyle style,
            int keyCount,
            bool hasSide,
            bool hasFx)
        {
            switch (style)
            {
                case VsrgGameStyle.DjmaxRespectV:
                {
                    string suffix = hasSide ? " +SIDE" : string.Empty;
                    return "RESPECT V " + keyCount + "B" + suffix;
                }
                case VsrgGameStyle.DjmaxTrilogy:
                    return "TRILOGY " + keyCount + "K";
                case VsrgGameStyle.Ez2OnReboot:
                    return "EZ2ON " + keyCount + "K";
                default:
                    return "VSRG " + keyCount + "K";
            }
        }
    }

    /// <summary>
    /// Inspects a <see cref="PlayerData"/> chart and resolves its canonical
    /// <see cref="VsrgModeProfile"/> across DJMax Respect V (.bytes), DJMax Trilogy (.pt),
    /// and EZ2ON REBOOT: R (.bms).
    /// </summary>
    public static class VsrgModeResolver
    {
        // Native Technika note attributes (Press/Chain, Repeat, LongHold).
        private static bool IsTechnikaSpecialAttribute(byte attr)
        {
            return attr == (byte)EventAttribute.PressNote ||
                attr == (byte)EventAttribute.PressNoteEnd ||
                attr == (byte)EventAttribute.RepeatNote ||
                attr == (byte)EventAttribute.RepeatNoteEnd ||
                attr == (byte)EventAttribute.LongHoldNote;
        }

        // Physical left-to-right BMS channel orders matching EZ2ON REBOOT: R & classic 7K+1 BMS.
        private static readonly string[] BmsEightKeyOrder = { "16", "11", "12", "13", "14", "15", "18", "19" };
        private static readonly string[] BmsStandardOrder = { "11", "12", "13", "14", "15", "18", "19", "16" };

        /// <summary>
        /// True when a <see cref="ChartFormat.TrailerRespectV"/> (.bytes) chart uses DJMax
        /// Respect V's vertical 4B/5B/6B/8B track layout (Track 0 tempo-only, playable keys
        /// on Tracks 3..8 / 10..11, optional Side Tracks on 2 &amp; 9, zero Technika attributes),
        /// as opposed to Technika Q .bytes charts (Tracks 0..3 with Technika attributes).
        /// </summary>
        public static bool IsRespectVVsrgChart(PlayerData model)
        {
            if (model == null || model.SourceFormat != ChartFormat.TrailerRespectV || model.Tracks == null)
            {
                return false;
            }
            if (HasTechnikaTrackNames(model))
            {
                return false;
            }

            int track0Notes = 0;
            int respectKeyNotes = 0;
            int upperRespectNotes = 0;

            foreach (TrackData track in model.Tracks)
            {
                if (track == null || track.Events == null)
                {
                    continue;
                }
                if (track.Idx > 19)
                {
                    continue;
                }

                foreach (EventData ev in track.Events)
                {
                    if (ev == null || ev.EventType != EventType.Note)
                    {
                        continue;
                    }
                    if (track.Idx <= 3 && IsTechnikaSpecialAttribute(ev.Attribute))
                    {
                        return false;
                    }
                    if (track.Idx == 0)
                    {
                        track0Notes++;
                    }
                    else if ((track.Idx >= 3 && track.Idx <= 8) || track.Idx == 10 || track.Idx == 11)
                    {
                        respectKeyNotes++;
                        if (track.Idx >= 4)
                        {
                            upperRespectNotes++;
                        }
                    }
                }
            }

            return track0Notes == 0 && (upperRespectNotes > 0 || respectKeyNotes >= 4);
        }

        /// <summary>
        /// True when a PTFF (.pt) chart uses DJMax Trilogy's vertical key layout (no playable notes
        /// on Tracks 0..2, no Technika special attributes, and notes present on Tracks 4..11).
        /// </summary>
        public static bool IsTrilogyPtffChart(PlayerData model)
        {
            if (model == null || model.Tracks == null)
            {
                return false;
            }
            if (model.SourceFormat != ChartFormat.PtffDecrypted &&
                model.SourceFormat != ChartFormat.PtffEncryptedTechnika)
            {
                return false;
            }

            bool hasTrack0To2Notes = false;
            bool hasTrack4To11Notes = false;
            foreach (TrackData track in model.Tracks)
            {
                if (track == null || track.Events == null || track.Idx > 15) continue;
                foreach (EventData ev in track.Events)
                {
                    if (ev == null || ev.EventType != EventType.Note) continue;
                    if (IsTechnikaSpecialAttribute(ev.Attribute))
                    {
                        return false;
                    }
                    if (track.Idx <= 2) hasTrack0To2Notes = true;
                    if (track.Idx >= 4 && track.Idx <= 11) hasTrack4To11Notes = true;
                }
            }
            return !hasTrack0To2Notes && hasTrack4To11Notes;
        }

        /// <summary>
        /// Detects the key count (4K..8K) of a DJMax Trilogy PTFF chart based on occupied
        /// Tracks 3..8 and FX Tracks 10..11 (7K = 3..7 + FX, 8K = 3..8 + FX).
        /// </summary>
        public static int DetectTrilogyKeyCount(PlayerData model)
        {
            if (model == null || model.Tracks == null)
            {
                return 4;
            }

            var noteTracks = new HashSet<uint>();
            foreach (TrackData track in model.Tracks)
            {
                if (track != null && track.Idx <= 15 && HasAnyNote(track))
                {
                    noteTracks.Add(track.Idx);
                }
            }

            bool hasFx = noteTracks.Contains(10) || noteTracks.Contains(11);
            if (hasFx)
            {
                return noteTracks.Contains(8) ? 8 : 7;
            }
            if (noteTracks.Contains(8)) return 6;
            if (noteTracks.Contains(7)) return 5;
            return 4;
        }

        /// <summary>
        /// Detects the playable lane count (2, 3, or 4) of a Technika / Technika Q chart from
        /// note presence across Tracks 0..3. Returns 0 when fewer than two playable lanes are populated.
        /// </summary>
        public static int DetectTechnikaLineCount(PlayerData model)
        {
            if (model == null || model.Tracks == null)
            {
                return 0;
            }

            bool t0 = false;
            bool t1 = false;
            bool t2 = false;
            bool t3 = false;
            foreach (TrackData track in model.Tracks)
            {
                if (track == null || track.Idx > 3 || !HasAnyNote(track)) continue;
                switch (track.Idx)
                {
                    case 0: t0 = true; break;
                    case 1: t1 = true; break;
                    case 2: t2 = true; break;
                    case 3: t3 = true; break;
                }
            }

            if (t3 && (t0 || t1 || t2)) return 4;
            if (t2 && (t0 || t1)) return 3;
            if (t1 && t0) return 2;
            return 0;
        }

        /// <summary>
        /// True when a chart carries Technika-specific note attributes or classic Technika Q
        /// track names ("(1P)Line 1", etc.).
        /// </summary>
        public static bool HasTechnikaSignals(PlayerData model)
        {
            if (model == null || model.Tracks == null)
            {
                return false;
            }
            if (HasTechnikaTrackNames(model))
            {
                return true;
            }
            foreach (TrackData track in model.Tracks)
            {
                if (track == null || track.Events == null || track.Idx > 3) continue;
                foreach (EventData ev in track.Events)
                {
                    if (ev != null && ev.EventType == EventType.Note && IsTechnikaSpecialAttribute(ev.Attribute))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool HasTechnikaTrackNames(PlayerData model)
        {
            if (model == null || model.Tracks == null)
            {
                return false;
            }
            foreach (TrackData track in model.Tracks)
            {
                if (track == null || string.IsNullOrEmpty(track.TrackName)) continue;
                if (track.TrackName.IndexOf("(1P)Line", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    track.TrackName.IndexOf("(2P)Line", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// True when a parsed classic BMS chart carries explicit playable lane channel metadata
        /// (as produced by <c>BmsChartSerializer.Parse</c>, including EZ2ON REBOOT: R exports).
        /// </summary>
        public static bool IsBmsVsrgChart(PlayerData model)
        {
            if (model == null || model.SourceFormat != ChartFormat.BmsClassic || model.BmsMetadata == null)
            {
                return false;
            }

            foreach (string ch in model.BmsMetadata.TrackChannels.Values)
            {
                if (!string.IsNullOrEmpty(ch) && ch != "01" && ch != "08")
                {
                    return true;
                }
            }
            return false;
        }

        public static VsrgGameStyle DefaultGameStyleFor(PlayerData model)
        {
            if (model == null)
            {
                return VsrgGameStyle.DjmaxRespectV;
            }
            if (model.SourceFormat == ChartFormat.BmsClassic ||
                model.SourceFormat == ChartFormat.Ez2OnEzff)
            {
                return VsrgGameStyle.Ez2OnReboot;
            }
            if (model.SourceFormat == ChartFormat.TrailerRespectV)
            {
                return VsrgGameStyle.DjmaxRespectV;
            }
            if (model.SourceFormat == ChartFormat.PtffDecrypted ||
                model.SourceFormat == ChartFormat.PtffEncryptedTechnika)
            {
                return VsrgGameStyle.DjmaxTrilogy;
            }
            return VsrgGameStyle.DjmaxRespectV;
        }

        public static VsrgModeProfile Resolve(
            PlayerData model,
            VsrgGameStyle? styleOverride = null,
            int? keyCountOverride = null)
        {
            VsrgGameStyle style = styleOverride ?? DefaultGameStyleFor(model);

            if (model != null && model.SourceFormat == ChartFormat.BmsClassic && model.BmsMetadata != null)
            {
                return ResolveBmsProfile(model, style, keyCountOverride);
            }

            if (model != null && model.SourceFormat == ChartFormat.Ez2OnEzff)
            {
                return ResolveEzffProfile(model, style, keyCountOverride);
            }

            if (model != null && UsesRespectTrackOffsets(model))
            {
                return ResolveRespectOffsetProfile(model, style, keyCountOverride);
            }

            return ResolveSequentialTrackProfile(model, style, keyCountOverride);
        }

        private static bool UsesRespectTrackOffsets(PlayerData model)
        {
            if (model == null || model.Tracks == null)
            {
                return false;
            }
            if (IsRespectVVsrgChart(model))
            {
                return true;
            }

            // Trilogy / Respect .pt files also place Tempo on Track 0 and playable keys on 3..11.
            bool track0HasNotes = false;
            bool tracks3To11HaveNotes = false;
            foreach (TrackData track in model.Tracks)
            {
                if (track == null || track.Events == null) continue;
                bool hasNote = HasAnyNote(track);
                if (!hasNote) continue;
                if (track.Idx == 0) track0HasNotes = true;
                else if (track.Idx >= 3 && track.Idx <= 11) tracks3To11HaveNotes = true;
            }
            return !track0HasNotes && tracks3To11HaveNotes;
        }

        private static VsrgModeProfile ResolveBmsProfile(
            PlayerData model,
            VsrgGameStyle style,
            int? keyCountOverride)
        {
            var channelToTrack = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in model.BmsMetadata.TrackChannels)
            {
                if (string.IsNullOrEmpty(pair.Value) || pair.Value == "01" || pair.Value == "08")
                {
                    continue;
                }
                string ch = pair.Value.ToUpperInvariant();
                if (!channelToTrack.ContainsKey(ch))
                {
                    channelToTrack[ch] = pair.Key;
                }
            }

            bool hasLeftSide16 = channelToTrack.ContainsKey("16");
            bool hasRightSide19 = channelToTrack.ContainsKey("19");
            string[] order = (hasLeftSide16 && (hasRightSide19 || channelToTrack.Count >= 6))
                ? BmsEightKeyOrder
                : BmsStandardOrder;

            var ordered = new List<KeyValuePair<string, uint>>(8);
            for (int i = 0; i < order.Length; i++)
            {
                uint tid;
                if (channelToTrack.TryGetValue(order[i], out tid))
                {
                    ordered.Add(new KeyValuePair<string, uint>(order[i], tid));
                }
            }
            // Append any non-standard extra playable channels deterministically.
            foreach (var pair in channelToTrack.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!ordered.Any(x => string.Equals(x.Key, pair.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    ordered.Add(pair);
                }
            }

            int detectedKeys = ordered.Count > 0 ? ordered.Count : 4;
            int keyCount = keyCountOverride.HasValue
                ? Math.Max(4, Math.Min(8, keyCountOverride.Value))
                : Math.Max(4, Math.Min(8, detectedKeys));

            // Honor explicit keyCountOverride cleanly; when unset, show all ordered lanes (up to 16 for DP).
            int visualCols = keyCountOverride.HasValue
                ? keyCount
                : Math.Max(keyCount, ordered.Count);
            bool eightKeySideLayout = visualCols == 8 &&
                ordered.Count >= 2 &&
                string.Equals(ordered[0].Key, "16", StringComparison.OrdinalIgnoreCase);

            var usedTrackIds = new HashSet<uint>();
            int mappedCount = Math.Min(ordered.Count, visualCols);
            for (int i = 0; i < mappedCount; i++)
            {
                usedTrackIds.Add(ordered[i].Value);
            }
            uint nextPlaceholderTrack = 0;

            var lanes = new List<VsrgLaneSpec>(visualCols);
            for (int i = 0; i < visualCols; i++)
            {
                string ch;
                uint tid;
                if (i < mappedCount)
                {
                    ch = ordered[i].Key;
                    tid = ordered[i].Value;
                }
                else
                {
                    ch = null;
                    while (usedTrackIds.Contains(nextPlaceholderTrack)) nextPlaceholderTrack++;
                    tid = nextPlaceholderTrack++;
                    usedTrackIds.Add(tid);
                }
                VsrgLaneRole role = VsrgLaneRole.NormalKey;
                string label = (i + 1).ToString();
                double widthWeight = 1.0;

                if (eightKeySideLayout && i == 0)
                {
                    role = VsrgLaneRole.SideKey;
                    label = "L";
                    widthWeight = 1.12;
                }
                else if (eightKeySideLayout && i == visualCols - 1)
                {
                    role = VsrgLaneRole.SideKey;
                    label = "R";
                    widthWeight = 1.12;
                }
                else if (eightKeySideLayout)
                {
                    label = i.ToString();
                }
                else if (visualCols == 5 && i == 2)
                {
                    role = VsrgLaneRole.CenterKey;
                }

                VsrgLaneColorSlot color = ColorForLinearLane(style, visualCols, i, role);
                lanes.Add(new VsrgLaneSpec(
                    index: i,
                    sourceTrackIdx: tid,
                    sourceBmsChannel: ch,
                    label: label,
                    role: role,
                    colorSlot: color,
                    columnStart: i,
                    columnSpan: 1,
                    widthWeight: widthWeight,
                    isOverlay: false,
                    renderLayer: 1));
            }

            int splitAfter = ComputeSplitColumn(visualCols, eightKeySideLayout);
            return new VsrgModeProfile(
                gameStyle: style,
                keyCount: visualCols,
                visualColumnCount: visualCols,
                longNoteMinDurationNativeTicks: 7,
                splitAfterColumn: splitAfter,
                lanes: lanes);
        }

        /// <summary>
        /// Resolves EZ2ON native EZFF (.ez) track layout: Track 0 is control (Tempo/Beat/Stop),
        /// Tracks 3..3+K-1 are playable lanes (4K=3..6, 5K=3..7, 6K=3..8, 8K=3..10 with Track 3
        /// as Left Side and Track 10 as Right Side), and Tracks 22..63 are BGM.
        /// </summary>
        private static VsrgModeProfile ResolveEzffProfile(
            PlayerData model,
            VsrgGameStyle style,
            int? keyCountOverride)
        {
            int highestLane = 0;
            if (model != null && model.Tracks != null)
            {
                foreach (TrackData track in model.Tracks)
                {
                    if (track != null && track.Idx >= 3 && track.Idx <= 21 && HasAnyNote(track))
                    {
                        int laneNum = (int)(track.Idx - 3) + 1;
                        if (laneNum > highestLane) highestLane = laneNum;
                    }
                }
            }

            int detectedKeys;
            if (highestLane <= 0 && model?.EzffMetadata != null && model.EzffMetadata.DetectedKeyCount >= 4)
            {
                detectedKeys = model.EzffMetadata.DetectedKeyCount;
            }
            else if (highestLane <= 4) detectedKeys = 4;
            else if (highestLane == 5) detectedKeys = 5;
            else if (highestLane == 6) detectedKeys = 6;
            else detectedKeys = 8;

            int keyCount = keyCountOverride.HasValue
                ? Math.Max(4, Math.Min(8, keyCountOverride.Value))
                : Math.Max(4, Math.Min(8, detectedKeys));

            bool eightKeySideLayout = keyCount == 8;
            var lanes = new List<VsrgLaneSpec>(keyCount);
            for (int i = 0; i < keyCount; i++)
            {
                uint tid = (uint)(3 + i);
                VsrgLaneRole role = VsrgLaneRole.NormalKey;
                string label = (i + 1).ToString();
                double widthWeight = 1.0;

                if (eightKeySideLayout && i == 0)
                {
                    role = VsrgLaneRole.SideKey;
                    label = "L";
                    widthWeight = 1.12;
                }
                else if (eightKeySideLayout && i == keyCount - 1)
                {
                    role = VsrgLaneRole.SideKey;
                    label = "R";
                    widthWeight = 1.12;
                }
                else if (eightKeySideLayout)
                {
                    label = i.ToString();
                }
                else if (keyCount == 5 && i == 2)
                {
                    role = VsrgLaneRole.CenterKey;
                }

                VsrgLaneColorSlot color = ColorForLinearLane(style, keyCount, i, role);
                lanes.Add(new VsrgLaneSpec(
                    index: i,
                    sourceTrackIdx: tid,
                    sourceBmsChannel: null,
                    label: label,
                    role: role,
                    colorSlot: color,
                    columnStart: i,
                    columnSpan: 1,
                    widthWeight: widthWeight,
                    isOverlay: false,
                    renderLayer: 1));
            }

            int splitAfter = ComputeSplitColumn(keyCount, eightKeySideLayout);
            return new VsrgModeProfile(
                gameStyle: style,
                keyCount: keyCount,
                visualColumnCount: keyCount,
                longNoteMinDurationNativeTicks: 7,
                splitAfterColumn: splitAfter,
                lanes: lanes);
        }

        private static VsrgModeProfile ResolveRespectOffsetProfile(
            PlayerData model,
            VsrgGameStyle style,
            int? keyCountOverride)
        {
            var noteTracks = new HashSet<uint>();
            foreach (TrackData track in model.Tracks)
            {
                if (track != null && track.Idx <= 19 && HasAnyNote(track))
                {
                    noteTracks.Add(track.Idx);
                }
            }

            bool hasFx10 = noteTracks.Contains(10);
            bool hasFx11 = noteTracks.Contains(11);
            bool hasSideLeft = noteTracks.Contains(2);
            bool hasSideRight = noteTracks.Contains(9);

            int detectedKeys;
            if (hasFx10 || hasFx11)
            {
                detectedKeys = (style == VsrgGameStyle.DjmaxTrilogy && !noteTracks.Contains(8)) ? 7 : 8;
            }
            else if (noteTracks.Contains(8))
            {
                detectedKeys = 6;
            }
            else if (noteTracks.Contains(7))
            {
                detectedKeys = 5;
            }
            else
            {
                detectedKeys = 4;
            }

            int keyCount = keyCountOverride.HasValue
                ? Math.Max(4, Math.Min(8, keyCountOverride.Value))
                : detectedKeys;

            bool useEightButtonOverlay = keyCount == 8 && style == VsrgGameStyle.DjmaxRespectV;
            int mainKeyCols = useEightButtonOverlay ? 6 : keyCount;
            var lanes = new List<VsrgLaneSpec>(12);
            int laneIndex = 0;

            // Layer 0: Respect V Side Tracks (Track 2 = Left half, Track 9 = Right half).
            if (hasSideLeft || hasSideRight)
            {
                int leftSpan = mainKeyCols / 2;
                int rightStart = mainKeyCols - leftSpan;
                if (hasSideLeft)
                {
                    lanes.Add(new VsrgLaneSpec(
                        index: laneIndex++,
                        sourceTrackIdx: 2,
                        sourceBmsChannel: null,
                        label: "SIDE L",
                        role: VsrgLaneRole.SideTrack,
                        colorSlot: VsrgLaneColorSlot.SideCyan,
                        columnStart: 0,
                        columnSpan: leftSpan,
                        widthWeight: 1.0,
                        isOverlay: true,
                        renderLayer: 0));
                }
                if (hasSideRight)
                {
                    lanes.Add(new VsrgLaneSpec(
                        index: laneIndex++,
                        sourceTrackIdx: 9,
                        sourceBmsChannel: null,
                        label: "SIDE R",
                        role: VsrgLaneRole.SideTrack,
                        colorSlot: VsrgLaneColorSlot.SideOrange,
                        columnStart: rightStart,
                        columnSpan: leftSpan,
                        widthWeight: 1.0,
                        isOverlay: true,
                        renderLayer: 0));
                }
            }

            if (keyCount == 7)
            {
                // DJMax Trilogy 7K places Left Red (T10) at column 0, keys T3..T7 at 1..5,
                // and Right Red (T11) at column 6 in a 7-column linear layout.
                uint[] sevenTracks = { 10, 3, 4, 5, 6, 7, 11 };
                for (int col = 0; col < 7; col++)
                {
                    VsrgLaneRole role = (col == 0 || col == 6) ? VsrgLaneRole.SideKey : VsrgLaneRole.NormalKey;
                    string label = col == 0 ? "L" : (col == 6 ? "R" : col.ToString());
                    lanes.Add(new VsrgLaneSpec(
                        index: laneIndex++,
                        sourceTrackIdx: sevenTracks[col],
                        sourceBmsChannel: null,
                        label: label,
                        role: role,
                        colorSlot: ColorForLinearLane(style, 7, col, role),
                        columnStart: col,
                        columnSpan: 1,
                        widthWeight: 1.0,
                        isOverlay: false,
                        renderLayer: 1));
                }
                return new VsrgModeProfile(
                    gameStyle: style,
                    keyCount: 7,
                    visualColumnCount: 7,
                    longNoteMinDurationNativeTicks: 7,
                    splitAfterColumn: -1,
                    lanes: lanes);
            }

            if (keyCount == 8 && style != VsrgGameStyle.DjmaxRespectV)
            {
                // DJMax Trilogy 8K and EZ2ON 8K render Left Red/Side (T10) at column 0, keys T3..T8 at 1..6,
                // and Right Red/Side (T11) at column 7 so all 8 lanes are visible side-by-side.
                uint[] sideTracks = { 10, 3, 4, 5, 6, 7, 8, 11 };
                double sideWeight = style == VsrgGameStyle.Ez2OnReboot ? 1.12 : 1.0;
                for (int col = 0; col < 8; col++)
                {
                    VsrgLaneRole role = (col == 0 || col == 7) ? VsrgLaneRole.SideKey : VsrgLaneRole.NormalKey;
                    string label = col == 0 ? "L" : (col == 7 ? "R" : col.ToString());
                    double weight = (col == 0 || col == 7) ? sideWeight : 1.0;
                    lanes.Add(new VsrgLaneSpec(
                        index: laneIndex++,
                        sourceTrackIdx: sideTracks[col],
                        sourceBmsChannel: null,
                        label: label,
                        role: role,
                        colorSlot: ColorForLinearLane(style, 8, col, role),
                        columnStart: col,
                        columnSpan: 1,
                        widthWeight: weight,
                        isOverlay: false,
                        renderLayer: 1));
                }
                return new VsrgModeProfile(
                    gameStyle: style,
                    keyCount: 8,
                    visualColumnCount: 8,
                    longNoteMinDurationNativeTicks: 7,
                    splitAfterColumn: 4,
                    lanes: lanes);
            }

            // Layer 1: Main keys on Tracks 3 .. 3 + mainKeyCols - 1.
            for (int col = 0; col < mainKeyCols; col++)
            {
                VsrgLaneRole role = (mainKeyCols == 5 && col == 2)
                    ? VsrgLaneRole.CenterKey
                    : VsrgLaneRole.NormalKey;
                VsrgLaneColorSlot color = ColorForLinearLane(style, mainKeyCols, col, role);
                lanes.Add(new VsrgLaneSpec(
                    index: laneIndex++,
                    sourceTrackIdx: (uint)(3 + col),
                    sourceBmsChannel: null,
                    label: (col + 1).ToString(),
                    role: role,
                    colorSlot: color,
                    columnStart: col,
                    columnSpan: 1,
                    widthWeight: 1.0,
                    isOverlay: false,
                    renderLayer: 1));
            }

            // Layer 2: Respect V 8B FX triggers (Track 10 = Left 3 lanes, Track 11 = Right 3 lanes).
            if (useEightButtonOverlay)
            {
                lanes.Add(new VsrgLaneSpec(
                    index: laneIndex++,
                    sourceTrackIdx: 10,
                    sourceBmsChannel: null,
                    label: "FX L",
                    role: VsrgLaneRole.FxTrigger,
                    colorSlot: VsrgLaneColorSlot.RedFx,
                    columnStart: 0,
                    columnSpan: 3,
                    widthWeight: 1.0,
                    isOverlay: true,
                    renderLayer: 2));
                lanes.Add(new VsrgLaneSpec(
                    index: laneIndex++,
                    sourceTrackIdx: 11,
                    sourceBmsChannel: null,
                    label: "FX R",
                    role: VsrgLaneRole.FxTrigger,
                    colorSlot: VsrgLaneColorSlot.RedFx,
                    columnStart: 3,
                    columnSpan: 3,
                    widthWeight: 1.0,
                    isOverlay: true,
                    renderLayer: 2));
            }

            int splitAfter = ComputeSplitColumn(mainKeyCols, false);
            return new VsrgModeProfile(
                gameStyle: style,
                keyCount: keyCount,
                visualColumnCount: mainKeyCols,
                longNoteMinDurationNativeTicks: 7,
                splitAfterColumn: splitAfter,
                lanes: lanes);
        }

        private static VsrgModeProfile ResolveSequentialTrackProfile(
            PlayerData model,
            VsrgGameStyle style,
            int? keyCountOverride)
        {
            var noteTrackIds = new List<uint>();
            if (model != null && model.Tracks != null)
            {
                foreach (TrackData track in model.Tracks)
                {
                    if (track != null && track.Idx < 16 && HasAnyNote(track))
                    {
                        noteTrackIds.Add(track.Idx);
                    }
                }
            }

            int keyCount = keyCountOverride.HasValue
                ? Math.Max(4, Math.Min(8, keyCountOverride.Value))
                : Math.Max(4, Math.Min(8, noteTrackIds.Count == 0 ? 4 : noteTrackIds.Count));

            var usedTrackIds = new HashSet<uint>();
            int initialCount = Math.Min(keyCount, noteTrackIds.Count);
            for (int i = 0; i < initialCount; i++)
            {
                usedTrackIds.Add(noteTrackIds[i]);
            }
            uint nextFreeTrack = 0;

            var lanes = new List<VsrgLaneSpec>(keyCount);
            for (int col = 0; col < keyCount; col++)
            {
                uint tid;
                if (col < noteTrackIds.Count)
                {
                    tid = noteTrackIds[col];
                }
                else
                {
                    while (usedTrackIds.Contains(nextFreeTrack)) nextFreeTrack++;
                    tid = nextFreeTrack++;
                    usedTrackIds.Add(tid);
                }
                VsrgLaneRole role = (keyCount == 5 && col == 2)
                    ? VsrgLaneRole.CenterKey
                    : VsrgLaneRole.NormalKey;
                lanes.Add(new VsrgLaneSpec(
                    index: col,
                    sourceTrackIdx: tid,
                    sourceBmsChannel: null,
                    label: (col + 1).ToString(),
                    role: role,
                    colorSlot: ColorForLinearLane(style, keyCount, col, role),
                    columnStart: col,
                    columnSpan: 1,
                    widthWeight: 1.0,
                    isOverlay: false,
                    renderLayer: 1));
            }

            return new VsrgModeProfile(
                gameStyle: style,
                keyCount: keyCount,
                visualColumnCount: keyCount,
                longNoteMinDurationNativeTicks: 7,
                splitAfterColumn: ComputeSplitColumn(keyCount, false),
                lanes: lanes);
        }

        private static int ComputeSplitColumn(int visualCols, bool eightKeySideLayout)
        {
            if (eightKeySideLayout) return 4; // L | 1 2 3 | 4 5 6 | R
            if (visualCols == 4) return 2;
            if (visualCols == 6) return 3;
            if (visualCols == 8) return 4;
            return -1;
        }

        private static VsrgLaneColorSlot ColorForLinearLane(
            VsrgGameStyle style,
            int visualCols,
            int col,
            VsrgLaneRole role)
        {
            if (role == VsrgLaneRole.SideKey)
            {
                return style == VsrgGameStyle.Ez2OnReboot
                    ? VsrgLaneColorSlot.EzPink
                    : VsrgLaneColorSlot.RedFx;
            }
            if (role == VsrgLaneRole.CenterKey)
            {
                return style == VsrgGameStyle.Ez2OnReboot
                    ? VsrgLaneColorSlot.EzGreen
                    : VsrgLaneColorSlot.Yellow;
            }

            switch (visualCols)
            {
                case 4:
                    // White - Blue - Blue - White
                    return (col == 1 || col == 2) ? VsrgLaneColorSlot.Blue : VsrgLaneColorSlot.White;
                case 5:
                    // White - Blue - Center - Blue - White
                    if (col == 2) return style == VsrgGameStyle.Ez2OnReboot ? VsrgLaneColorSlot.EzGreen : VsrgLaneColorSlot.Yellow;
                    return (col == 1 || col == 3) ? VsrgLaneColorSlot.Blue : VsrgLaneColorSlot.White;
                case 6:
                    // White - Blue - White | White - Blue - White
                    return (col == 1 || col == 4) ? VsrgLaneColorSlot.Blue : VsrgLaneColorSlot.White;
                case 7:
                    if (style == VsrgGameStyle.DjmaxTrilogy)
                    {
                        // Trilogy 7K: L(Red) | White - Blue - White - Blue - White | R(Red)
                        return (col == 2 || col == 4) ? VsrgLaneColorSlot.Blue : VsrgLaneColorSlot.White;
                    }
                    // BMS 7K: White - Blue - White - Center - White - Blue - White
                    if (col == 3) return style == VsrgGameStyle.Ez2OnReboot ? VsrgLaneColorSlot.EzGreen : VsrgLaneColorSlot.Yellow;
                    return (col == 1 || col == 5) ? VsrgLaneColorSlot.Blue : VsrgLaneColorSlot.White;
                case 8:
                    // EZ2ON 8K / Trilogy 8K: L | W B W | W B W | R
                    return (col == 2 || col == 5) ? VsrgLaneColorSlot.Blue : VsrgLaneColorSlot.White;
                default:
                    return (col % 2 == 1) ? VsrgLaneColorSlot.Blue : VsrgLaneColorSlot.White;
            }
        }

        private static bool HasAnyNote(TrackData track)
        {
            if (track?.Events == null) return false;
            foreach (EventData ev in track.Events)
            {
                if (ev != null && ev.EventType == EventType.Note)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
