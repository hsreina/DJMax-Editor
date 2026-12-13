using System;
using System.Collections.Generic;
using System.Drawing;
using DJMaxEditor.DJMax;
using DJMaxEditor.Modes;
using DJMaxEditor.Preview;

namespace DJMaxEditor.Controls.Editor
{
    /// <summary>
    /// Visual role descriptor for one track row in the Horizontal Editor (badge label,
    /// left accent strip color, and default-theme note head/hold palette).
    /// </summary>
    public sealed class TrackRoleDescriptor
    {
        public TrackRoleDescriptor(
            string badge,
            Color accentColor,
            Color noteFillColor,
            Color noteHoldColor,
            bool isPlayableLane)
        {
            Badge = badge ?? string.Empty;
            AccentColor = accentColor;
            NoteFillColor = noteFillColor;
            NoteHoldColor = noteHoldColor;
            IsPlayableLane = isPlayableLane;
        }

        public string Badge { get; }
        public Color AccentColor { get; }
        public Color NoteFillColor { get; }
        public Color NoteHoldColor { get; }
        public bool IsPlayableLane { get; }
    }

    /// <summary>
    /// Precomputed per-track role & color lookup table for the active chart, supporting
    /// both VSRG (Respect V / Trilogy / EZ2ON) and Technika / Technika Q / TECHMANIA charts.
    /// </summary>
    public sealed class HorizontalTrackRoleMap
    {
        private static readonly TrackRoleDescriptor BgmDefault = new TrackRoleDescriptor(
            "BGM",
            Color.FromArgb(88, 108, 140),
            Color.FromArgb(78, 106, 146),
            Color.FromArgb(44, 62, 92),
            false);

        private static readonly TrackRoleDescriptor SystemDefault = new TrackRoleDescriptor(
            "SYS",
            Color.FromArgb(139, 92, 246),
            Color.FromArgb(124, 96, 224),
            Color.FromArgb(65, 48, 128),
            false);

        private readonly Dictionary<uint, TrackRoleDescriptor> _byTrack;

        private HorizontalTrackRoleMap(
            GameplayPreviewProfile profile,
            VsrgModeProfile vsrgProfile,
            Dictionary<uint, TrackRoleDescriptor> byTrack)
        {
            Profile = profile;
            VsrgProfile = vsrgProfile;
            _byTrack = byTrack;
        }

        public GameplayPreviewProfile Profile { get; }

        public VsrgModeProfile VsrgProfile { get; }

        public bool IsTechnikaChart => Profile == GameplayPreviewProfile.Technika;

        public bool IsCyclonChart => Profile == GameplayPreviewProfile.Cyclon;

        public bool IsVsrgChart => Profile == GameplayPreviewProfile.Vsrg;

        public TrackRoleDescriptor GetForTrack(uint trackIdx)
        {
            TrackRoleDescriptor role;
            if (_byTrack != null && _byTrack.TryGetValue(trackIdx, out role))
            {
                return role;
            }
            return BgmDefault;
        }

        public static HorizontalTrackRoleMap Build(PlayerData model)
        {
            var map = new Dictionary<uint, TrackRoleDescriptor>();
            if (model == null)
            {
                return new HorizontalTrackRoleMap(GameplayPreviewProfile.Generic, null, map);
            }

            GameplayPreviewProfile profile = GameplayPreviewProfileResolver.Suggest(model).Profile;
            if (profile == GameplayPreviewProfile.Technika)
            {
                foreach (TrackData track in model.Tracks)
                {
                    map[track.Idx] = ResolveTechnikaTrackRole(track.Idx);
                }
                return new HorizontalTrackRoleMap(profile, null, map);
            }

            if (profile == GameplayPreviewProfile.Cyclon)
            {
                foreach (TrackData track in model.Tracks)
                {
                    map[track.Idx] = ResolveCyclonTrackRole(track);
                }
                return new HorizontalTrackRoleMap(profile, null, map);
            }

            if (profile == GameplayPreviewProfile.Vsrg)
            {
                VsrgModeProfile vsrg = VsrgModeResolver.Resolve(model);
                foreach (TrackData track in model.Tracks)
                {
                    VsrgLaneSpec lane;
                    if (vsrg != null && vsrg.TryGetLaneByTrack(track.Idx, out lane))
                    {
                        map[track.Idx] = FromVsrgLane(lane);
                    }
                    else if (IsSystemOnlyTrack(track))
                    {
                        map[track.Idx] = SystemDefault;
                    }
                    else
                    {
                        map[track.Idx] = BgmDefault;
                    }
                }
                return new HorizontalTrackRoleMap(profile, vsrg, map);
            }

            foreach (TrackData track in model.Tracks)
            {
                if (IsSystemOnlyTrack(track))
                {
                    map[track.Idx] = SystemDefault;
                }
                else
                {
                    map[track.Idx] = new TrackRoleDescriptor(
                        "T" + track.Idx,
                        Color.FromArgb(96, 130, 178),
                        Color.FromArgb(96, 152, 224),
                        Color.FromArgb(46, 78, 122),
                        false);
                }
            }
            return new HorizontalTrackRoleMap(profile, null, map);
        }

        private static bool IsSystemOnlyTrack(TrackData track)
        {
            if (track == null) return false;
            bool hasControl = false;
            bool hasAny = false;
            foreach (EventData ev in track.Events)
            {
                hasAny = true;
                EventType type = ev.EventType;
                if (type == EventType.Note)
                {
                    return false;
                }
                if (type == EventType.Tempo || type == EventType.Beat || type == EventType.Volume)
                {
                    hasControl = true;
                }
            }
            if (!hasAny && track.Idx == 0)
            {
                return true;
            }
            return hasControl;
        }

        private static TrackRoleDescriptor ResolveTechnikaTrackRole(uint idx)
        {
            if (idx <= 3)
            {
                return new TrackRoleDescriptor(
                    "L" + (idx + 1),
                    Color.FromArgb(236, 72, 153),
                    Color.FromArgb(236, 72, 153),
                    Color.FromArgb(128, 36, 86),
                    true);
            }
            if (idx <= 7)
            {
                return new TrackRoleDescriptor(
                    "S" + (idx - 3),
                    Color.FromArgb(245, 158, 11),
                    Color.FromArgb(245, 158, 11),
                    Color.FromArgb(120, 72, 16),
                    true);
            }
            if (idx <= 11)
            {
                return new TrackRoleDescriptor(
                    "P2-" + (idx - 7),
                    Color.FromArgb(56, 189, 248),
                    Color.FromArgb(56, 189, 248),
                    Color.FromArgb(24, 92, 132),
                    true);
            }
            if (idx <= 15)
            {
                return new TrackRoleDescriptor(
                    "P2S" + (idx - 11),
                    Color.FromArgb(167, 139, 250),
                    Color.FromArgb(167, 139, 250),
                    Color.FromArgb(82, 62, 136),
                    true);
            }
            if (idx == 16) return BgmDefault;
            if (idx == 17)
            {
                return new TrackRoleDescriptor("BGA", Color.FromArgb(139, 92, 246), Color.FromArgb(139, 92, 246), Color.FromArgb(68, 46, 128), false);
            }
            if (idx == 18)
            {
                return new TrackRoleDescriptor("SPD", Color.FromArgb(20, 184, 166), Color.FromArgb(20, 184, 166), Color.FromArgb(16, 94, 88), false);
            }
            if (idx == 19)
            {
                return new TrackRoleDescriptor("OST", Color.FromArgb(100, 116, 139), Color.FromArgb(100, 116, 139), Color.FromArgb(52, 64, 82), false);
            }
            return new TrackRoleDescriptor("KS", Color.FromArgb(71, 85, 105), Color.FromArgb(78, 106, 146), Color.FromArgb(44, 62, 92), false);
        }

        private static TrackRoleDescriptor ResolveCyclonTrackRole(TrackData track)
        {
            uint idx = track.Idx;
            if (idx <= 5)
            {
                // Left hemisphere of the 12-spoke Cyclon wheel (11h..6h: -150°..0°)
                return new TrackRoleDescriptor(
                    "L" + (idx + 1),
                    Color.FromArgb(52, 211, 153),
                    Color.FromArgb(74, 222, 128),
                    Color.FromArgb(38, 166, 255),
                    true);
            }
            if (idx <= 11)
            {
                // Right hemisphere of the 12-spoke Cyclon wheel (5h..12h: +30°..+180°)
                return new TrackRoleDescriptor(
                    "R" + (idx - 5),
                    Color.FromArgb(251, 113, 133),
                    Color.FromArgb(250, 204, 21),
                    Color.FromArgb(38, 166, 255),
                    true);
            }
            if (idx == 31)
            {
                return BgmDefault;
            }
            if (IsSystemOnlyTrack(track))
            {
                return SystemDefault;
            }
            return new TrackRoleDescriptor("KS", Color.FromArgb(71, 85, 105), Color.FromArgb(78, 106, 146), Color.FromArgb(44, 62, 92), false);
        }

        private static TrackRoleDescriptor FromVsrgLane(VsrgLaneSpec lane)
        {
            string badge = FormatVsrgBadge(lane);
            Color accent;
            Color fill;
            Color hold;

            switch (lane.ColorSlot)
            {
                case VsrgLaneColorSlot.White:
                    accent = Color.FromArgb(212, 224, 242);
                    fill = Color.FromArgb(218, 228, 244);
                    hold = Color.FromArgb(68, 92, 124);
                    break;
                case VsrgLaneColorSlot.Blue:
                    accent = Color.FromArgb(56, 189, 248);
                    fill = Color.FromArgb(56, 189, 248);
                    hold = Color.FromArgb(26, 90, 132);
                    break;
                case VsrgLaneColorSlot.Yellow:
                    accent = Color.FromArgb(250, 204, 21);
                    fill = Color.FromArgb(245, 196, 44);
                    hold = Color.FromArgb(118, 92, 20);
                    break;
                case VsrgLaneColorSlot.RedFx:
                    accent = Color.FromArgb(245, 158, 11);
                    fill = Color.FromArgb(245, 158, 11);
                    hold = Color.FromArgb(124, 70, 16);
                    break;
                case VsrgLaneColorSlot.SideCyan:
                    accent = Color.FromArgb(34, 211, 238);
                    fill = Color.FromArgb(34, 211, 238);
                    hold = Color.FromArgb(20, 96, 112);
                    break;
                case VsrgLaneColorSlot.SideOrange:
                    accent = Color.FromArgb(251, 113, 133);
                    fill = Color.FromArgb(251, 113, 133);
                    hold = Color.FromArgb(126, 42, 62);
                    break;
                case VsrgLaneColorSlot.EzPink:
                    accent = Color.FromArgb(244, 114, 182);
                    fill = Color.FromArgb(244, 114, 182);
                    hold = Color.FromArgb(120, 40, 86);
                    break;
                case VsrgLaneColorSlot.EzGreen:
                    accent = Color.FromArgb(52, 211, 153);
                    fill = Color.FromArgb(52, 211, 153);
                    hold = Color.FromArgb(24, 102, 74);
                    break;
                default:
                    accent = Color.FromArgb(139, 194, 255);
                    fill = Color.FromArgb(139, 194, 255);
                    hold = Color.FromArgb(52, 88, 136);
                    break;
            }

            return new TrackRoleDescriptor(badge, accent, fill, hold, true);
        }

        private static string FormatVsrgBadge(VsrgLaneSpec lane)
        {
            string raw = (lane.Label ?? string.Empty).Trim();
            if (lane.Role == VsrgLaneRole.NormalKey || lane.Role == VsrgLaneRole.CenterKey)
            {
                int num;
                if (int.TryParse(raw, out num))
                {
                    return num + "K";
                }
                if (raw.Length > 0 && raw.Length <= 4)
                {
                    return raw.ToUpperInvariant();
                }
                return (lane.Index + 1) + "K";
            }

            if (lane.Role == VsrgLaneRole.FxTrigger)
            {
                return string.IsNullOrEmpty(raw) ? "FX" : raw.ToUpperInvariant();
            }

            if (lane.Role == VsrgLaneRole.SideTrack)
            {
                return string.IsNullOrEmpty(raw) ? "SIDE" : raw.ToUpperInvariant();
            }

            if (lane.Role == VsrgLaneRole.SideKey)
            {
                return string.IsNullOrEmpty(raw) ? "SK" : raw.ToUpperInvariant();
            }

            return string.IsNullOrEmpty(raw) ? "K" : raw.ToUpperInvariant();
        }
    }
}
