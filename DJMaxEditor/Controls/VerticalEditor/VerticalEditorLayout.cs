using System;
using System.Collections.Generic;
using System.Drawing;
using DJMaxEditor.DJMax;
using DJMaxEditor.Modes;

namespace DJMaxEditor.Controls.VerticalEditor
{
    /// <summary>
    /// Selects which playable track layer receives Draw / primary hit-testing when a chart
    /// contains overlapping VSRG lanes (Respect V 8B FX triggers or L/R Side Tracks).
    /// </summary>
    public enum VerticalEditLayer
    {
        Keys = 0,
        FxTriggers = 1,
        SideTracks = 2
    }

    public readonly struct VerticalAuxColumn
    {
        public VerticalAuxColumn(int index, uint trackIdx, string label, bool isTempoColumn)
        {
            Index = index;
            TrackIdx = trackIdx;
            Label = label ?? string.Empty;
            IsTempoColumn = isTempoColumn;
        }

        public int Index { get; }
        public uint TrackIdx { get; }
        public string Label { get; }
        public bool IsTempoColumn { get; }
    }

    /// <summary>
    /// Pure bottom-up coordinate system and column geometry for the vertical VSRG editor.
    /// Time flows upward from <see cref="BaselineY"/> (tick 0 at bottom), playable lanes sit
    /// on the left beside the measure ruler, and collapsible Tempo/BGM columns sit to the right.
    /// </summary>
    public sealed class VerticalEditorLayout
    {
        public const double DefaultPixelsPerVirtualTick = 0.22;
        public const double MinPixelsPerVirtualTick = 0.04;
        public const double MaxPixelsPerVirtualTick = 1.60;

        public const int RulerWidth = 56;
        public const int ColumnHeaderHeight = 26;
        public const int FooterHeight = 30;
        public const int MinimapWidth = 22;
        public const int DefaultKeyColumnWidth = 46;
        public const int DefaultAuxColumnWidth = 34;
        public const int ZoneGapWidth = 10;

        private float[] _keyColLeft = new float[9];
        private float[] _auxColLeft = new float[1];
        private double[] _weightsScratch = new double[16];
        private bool _layoutValid;
        private Rectangle _lastCanvasRect;
        private VsrgModeProfile _lastProfile;
        private IReadOnlyList<VerticalAuxColumn> _lastAuxColumns;
        private int _lastAuxCount;
        private bool _lastShowAux;
        private int _lastAuxScrollPx;

        public Rectangle CanvasRect { get; private set; }
        public float GridTop { get; private set; }
        public float BaselineY { get; private set; }
        public float GridHeight { get; private set; }
        public float PlayableLeft { get; private set; }
        public float PlayableRight { get; private set; }
        public float AuxLeft { get; private set; }
        public float AuxRight { get; private set; }
        public float MinimapLeft { get; private set; }

        public double OriginVirtualTick { get; set; }
        public double PixelsPerVirtualTick { get; set; } = DefaultPixelsPerVirtualTick;
        public int HorizontalAuxScrollPx { get; set; }
        public bool ShowAuxColumns { get; set; } = true;

        public VsrgModeProfile Profile { get; private set; }
        public IReadOnlyList<VerticalAuxColumn> AuxColumns { get; private set; } = Array.Empty<VerticalAuxColumn>();

        public float TotalAuxContentWidth => AuxColumns.Count * DefaultAuxColumnWidth;
        public float VisibleAuxWidth => Math.Max(0f, AuxRight - AuxLeft);
        public int MaxHorizontalAuxScrollPx => Math.Max(0, (int)Math.Ceiling(TotalAuxContentWidth - VisibleAuxWidth));

        public void Update(
            Rectangle canvasRect,
            VsrgModeProfile profile,
            IReadOnlyList<VerticalAuxColumn> auxColumns)
        {
            IReadOnlyList<VerticalAuxColumn> resolvedAux = auxColumns ?? Array.Empty<VerticalAuxColumn>();
            int resolvedAuxCount = resolvedAux.Count;
            if (_layoutValid &&
                canvasRect == _lastCanvasRect &&
                ReferenceEquals(profile, _lastProfile) &&
                ReferenceEquals(resolvedAux, _lastAuxColumns) &&
                resolvedAuxCount == _lastAuxCount &&
                ShowAuxColumns == _lastShowAux &&
                HorizontalAuxScrollPx == _lastAuxScrollPx)
            {
                return;
            }

            CanvasRect = canvasRect;
            Profile = profile;
            AuxColumns = resolvedAux;

            GridTop = canvasRect.Top + ColumnHeaderHeight;
            BaselineY = Math.Max(GridTop + 20f, canvasRect.Bottom - FooterHeight);
            GridHeight = Math.Max(20f, BaselineY - GridTop);
            MinimapLeft = Math.Max(canvasRect.Left + RulerWidth + 40f, canvasRect.Right - MinimapWidth);

            int visualCols = profile != null ? profile.VisualColumnCount : 4;
            if (_keyColLeft.Length < visualCols + 1)
            {
                _keyColLeft = new float[visualCols + 1];
            }

            if (_weightsScratch.Length < visualCols)
            {
                _weightsScratch = new double[visualCols];
            }
            double[] weights = _weightsScratch;
            for (int c = 0; c < visualCols; c++) weights[c] = 1.0;
            if (profile != null)
            {
                for (int i = 0; i < profile.Lanes.Count; i++)
                {
                    VsrgLaneSpec lane = profile.Lanes[i];
                    if (!lane.IsOverlay && lane.ColumnSpan == 1 && lane.ColumnStart >= 0 && lane.ColumnStart < visualCols)
                    {
                        weights[lane.ColumnStart] = lane.WidthWeight;
                    }
                }
            }

            double totalWeight = 0.0;
            for (int c = 0; c < visualCols; c++) totalWeight += weights[c];
            if (totalWeight <= 0.0) totalWeight = visualCols;

            float availableForLanes = Math.Max(120f, MinimapLeft - (canvasRect.Left + RulerWidth) - 8f);
            float colUnit = DefaultKeyColumnWidth;
            if (!ShowAuxColumns || AuxColumns.Count == 0)
            {
                // Center playable lanes generously when BGM columns are hidden.
                colUnit = Math.Max(36f, Math.Min(64f, availableForLanes / (float)totalWeight));
                float playableWidth = (float)(totalWeight * colUnit);
                PlayableLeft = canvasRect.Left + RulerWidth + Math.Max(0f, (availableForLanes - playableWidth) * 0.5f);
                PlayableRight = PlayableLeft + playableWidth;
                AuxLeft = PlayableRight;
                AuxRight = PlayableRight;
            }
            else
            {
                float maxPlayableWidth = Math.Max(160f, availableForLanes * 0.62f);
                float desiredPlayable = (float)(totalWeight * DefaultKeyColumnWidth);
                if (desiredPlayable > maxPlayableWidth)
                {
                    colUnit = Math.Max(28f, maxPlayableWidth / (float)totalWeight);
                }
                float playableWidth = (float)(totalWeight * colUnit);
                PlayableLeft = canvasRect.Left + RulerWidth + 4f;
                PlayableRight = PlayableLeft + playableWidth;
                AuxLeft = Math.Min(MinimapLeft, PlayableRight + ZoneGapWidth);
                AuxRight = Math.Max(AuxLeft, MinimapLeft - 4f);
            }

            float x = PlayableLeft;
            for (int c = 0; c < visualCols; c++)
            {
                _keyColLeft[c] = x;
                x += (float)(weights[c] * colUnit);
            }
            _keyColLeft[visualCols] = PlayableRight;

            int auxCount = AuxColumns.Count;
            if (_auxColLeft.Length < auxCount + 1)
            {
                _auxColLeft = new float[auxCount + 1];
            }
            HorizontalAuxScrollPx = Math.Max(0, Math.Min(MaxHorizontalAuxScrollPx, HorizontalAuxScrollPx));
            float ax = AuxLeft - HorizontalAuxScrollPx;
            for (int i = 0; i < auxCount; i++)
            {
                _auxColLeft[i] = ax + (i * DefaultAuxColumnWidth);
            }
            _auxColLeft[auxCount] = ax + (auxCount * DefaultAuxColumnWidth);
            _lastCanvasRect = canvasRect;
            _lastProfile = profile;
            _lastAuxColumns = resolvedAux;
            _lastAuxCount = resolvedAuxCount;
            _lastShowAux = ShowAuxColumns;
            _lastAuxScrollPx = HorizontalAuxScrollPx;
            _layoutValid = true;
        }

        public float TickToY(double virtualTick)
        {
            return (float)(BaselineY - ((virtualTick - OriginVirtualTick) * PixelsPerVirtualTick));
        }

        public double YToTick(double y)
        {
            return OriginVirtualTick + ((BaselineY - y) / Math.Max(1e-6, PixelsPerVirtualTick));
        }

        public double TopVisibleVirtualTick => YToTick(GridTop);

        public double BottomVisibleVirtualTick => YToTick(BaselineY);

        public float KeyColumnLeft(int col)
        {
            if (Profile == null) return PlayableLeft;
            int clamped = Math.Max(0, Math.Min(Profile.VisualColumnCount, col));
            return _keyColLeft[clamped];
        }

        public float KeyColumnRight(int col)
        {
            return KeyColumnLeft(col + 1);
        }

        public float AuxColumnLeft(int auxIndex)
        {
            int clamped = Math.Max(0, Math.Min(AuxColumns.Count, auxIndex));
            return _auxColLeft[clamped];
        }

        public float AuxColumnRight(int auxIndex)
        {
            return AuxColumnLeft(auxIndex + 1);
        }

        public int XToKeyColumn(float x)
        {
            if (Profile == null || x < PlayableLeft || x >= PlayableRight)
            {
                return -1;
            }
            int cols = Profile.VisualColumnCount;
            for (int c = 0; c < cols; c++)
            {
                if (x >= _keyColLeft[c] && x < _keyColLeft[c + 1])
                {
                    return c;
                }
            }
            return cols - 1;
        }

        public int XToAuxColumn(float x)
        {
            if (!ShowAuxColumns || AuxColumns.Count == 0 || x < AuxLeft || x >= AuxRight)
            {
                return -1;
            }
            int idx = (int)Math.Floor((x - AuxLeft + HorizontalAuxScrollPx) / DefaultAuxColumnWidth);
            if (idx < 0 || idx >= AuxColumns.Count)
            {
                return -1;
            }
            return idx;
        }

        public bool TryGetTrackBoundsX(uint trackIdx, out float x0, out float x1, out VsrgLaneSpec playableLane, out int auxIndex)
        {
            playableLane = null;
            auxIndex = -1;
            x0 = 0f;
            x1 = 0f;

            if (Profile != null && Profile.TryGetLaneByTrack(trackIdx, out VsrgLaneSpec lane))
            {
                playableLane = lane;
                x0 = KeyColumnLeft(lane.ColumnStart);
                x1 = KeyColumnLeft(lane.ColumnStart + lane.ColumnSpan);
                return x1 > x0;
            }

            if (ShowAuxColumns)
            {
                for (int i = 0; i < AuxColumns.Count; i++)
                {
                    if (AuxColumns[i].TrackIdx == trackIdx)
                    {
                        auxIndex = i;
                        x0 = AuxColumnLeft(i);
                        x1 = AuxColumnRight(i);
                        return x1 > x0;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Resolves which track index a click at horizontal coordinate <paramref name="x"/> targets
        /// for creating notes under the active <paramref name="editLayer"/>.
        /// </summary>
        public bool TryResolveTargetTrackAtX(
            float x,
            VerticalEditLayer editLayer,
            out uint trackIdx,
            out float x0,
            out float x1,
            out VsrgLaneSpec resolvedLane)
        {
            trackIdx = 0;
            x0 = 0f;
            x1 = 0f;
            resolvedLane = null;

            int keyCol = XToKeyColumn(x);
            if (keyCol >= 0 && Profile != null)
            {
                if (editLayer == VerticalEditLayer.FxTriggers)
                {
                    for (int i = 0; i < Profile.Lanes.Count; i++)
                    {
                        VsrgLaneSpec lane = Profile.Lanes[i];
                        if (lane.Role == VsrgLaneRole.FxTrigger &&
                            keyCol >= lane.ColumnStart &&
                            keyCol < lane.ColumnStart + lane.ColumnSpan)
                        {
                            trackIdx = lane.SourceTrackIdx;
                            x0 = KeyColumnLeft(lane.ColumnStart);
                            x1 = KeyColumnLeft(lane.ColumnStart + lane.ColumnSpan);
                            resolvedLane = lane;
                            return true;
                        }
                    }
                }
                else if (editLayer == VerticalEditLayer.SideTracks)
                {
                    for (int i = 0; i < Profile.Lanes.Count; i++)
                    {
                        VsrgLaneSpec lane = Profile.Lanes[i];
                        if (lane.Role == VsrgLaneRole.SideTrack &&
                            keyCol >= lane.ColumnStart &&
                            keyCol < lane.ColumnStart + lane.ColumnSpan)
                        {
                            trackIdx = lane.SourceTrackIdx;
                            x0 = KeyColumnLeft(lane.ColumnStart);
                            x1 = KeyColumnLeft(lane.ColumnStart + lane.ColumnSpan);
                            resolvedLane = lane;
                            return true;
                        }
                    }
                }

                // Default / fallback to primary linear key lane at this column.
                for (int i = 0; i < Profile.Lanes.Count; i++)
                {
                    VsrgLaneSpec lane = Profile.Lanes[i];
                    if (!lane.IsOverlay && lane.ColumnStart == keyCol)
                    {
                        trackIdx = lane.SourceTrackIdx;
                        x0 = KeyColumnLeft(lane.ColumnStart);
                        x1 = KeyColumnLeft(lane.ColumnStart + lane.ColumnSpan);
                        resolvedLane = lane;
                        return true;
                    }
                }
            }

            int auxCol = XToAuxColumn(x);
            if (auxCol >= 0 && !AuxColumns[auxCol].IsTempoColumn)
            {
                trackIdx = AuxColumns[auxCol].TrackIdx;
                x0 = AuxColumnLeft(auxCol);
                x1 = AuxColumnRight(auxCol);
                return true;
            }

            return false;
        }

        public static int SnapVirtualTick(double rawVirtualTick, int quantizeDivision, int virtualTicksPerMeasure)
        {
            if (rawVirtualTick <= 0.0) return 0;
            int measure = virtualTicksPerMeasure > 0 ? virtualTicksPerMeasure : 192 * EventData.VirtualTickSize;
            int div = Math.Max(1, quantizeDivision);
            double step = measure / (double)div;
            if (step < 1.0) step = 1.0;
            int snapped = (int)Math.Round(rawVirtualTick / step, MidpointRounding.AwayFromZero);
            return Math.Max(0, (int)Math.Round(snapped * step, MidpointRounding.AwayFromZero));
        }

        public static int QuantizeStepVirtualTicks(int quantizeDivision, int virtualTicksPerMeasure)
        {
            int measure = virtualTicksPerMeasure > 0 ? virtualTicksPerMeasure : 192 * EventData.VirtualTickSize;
            int div = Math.Max(1, quantizeDivision);
            return Math.Max(EventData.VirtualTickSize, (int)Math.Round(measure / (double)div, MidpointRounding.AwayFromZero));
        }
    }
}
