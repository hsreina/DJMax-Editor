using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using DJMaxEditor.Controls.Editor;

namespace DJMaxEditor.Controls.TimelineV2.Renderers
{
    public sealed class TimelineRenderer : IDisposable
    {
        private readonly GridRenderer _grid = new GridRenderer();
        private readonly RulerRenderer _ruler = new RulerRenderer();
        private readonly ItemRenderer _items = new ItemRenderer();
        private readonly PlayheadRenderer _playhead = new PlayheadRenderer();
        private readonly MinimapRenderer _minimap = new MinimapRenderer();
        private readonly GraphicsWrapper _zoneWrapper = new GraphicsWrapper();
        private readonly SolidBrush _headerBackground = new SolidBrush(TimelineRenderTheme.Header);
        private readonly Pen _headerBorder = new Pen(TimelineRenderTheme.HeaderBorder);
        private readonly SolidBrush _headerText = new SolidBrush(TimelineRenderTheme.Text);
        private readonly Font _headerFont = UI.StudioDesignSystem.BodyFont(8f);
        private readonly SolidBrush _readOnlyBackground = new SolidBrush(Color.FromArgb(235, TimelineRenderTheme.ReadOnly));
        private readonly SolidBrush _readOnlyText = new SolidBrush(UI.StudioDesignSystem.Frost);
        private readonly Font _readOnlyFont = UI.StudioDesignSystem.BodyFont(8f, FontStyle.Bold);
        private Bitmap _staticFrame;
        private StaticFrameKey _staticFrameKey;
        private object _lastVisibleItemsRef;
        private bool _hasStaticFrame;

        public int StaticFrameRebuildCount { get; private set; }

        public void Render(Graphics graphics, TimelineFrame frame)
        {
            graphics.CompositingQuality = CompositingQuality.HighSpeed;
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.None;

            bool fastHit = _hasStaticFrame &&
                frame.StaticContentVersion != 0 &&
                ReferenceEquals(frame.VisibleItems, _lastVisibleItemsRef) &&
                _staticFrameKey.MatchesFast(frame);

            if (!fastHit)
            {
                StaticFrameKey key = StaticFrameKey.Create(frame);
                if (!_hasStaticFrame || !_staticFrameKey.Equals(key))
                {
                    RebuildStaticFrame(frame, key);
                }
            }

            graphics.DrawImageUnscaled(_staticFrame, 0, 0);
            _playhead.Render(graphics, frame);
        }

        public void Dispose()
        {
            if (_staticFrame != null)
            {
                _staticFrame.Dispose();
                _staticFrame = null;
            }
            _grid.Dispose();
            _ruler.Dispose();
            _items.Dispose();
            _playhead.Dispose();
            _headerBackground.Dispose();
            _headerBorder.Dispose();
            _headerText.Dispose();
            _headerFont.Dispose();
            _readOnlyBackground.Dispose();
            _readOnlyText.Dispose();
            _readOnlyFont.Dispose();
            _lastVisibleItemsRef = null;
            _hasStaticFrame = false;
        }

        private void RebuildStaticFrame(
            TimelineFrame frame,
            StaticFrameKey key)
        {
            if (_staticFrame == null ||
                _staticFrame.Width != frame.Width ||
                _staticFrame.Height != frame.Height)
            {
                if (_staticFrame != null)
                    _staticFrame.Dispose();
                _staticFrame = new Bitmap(
                    frame.Width,
                    frame.Height,
                    PixelFormat.Format32bppPArgb);
            }

            using (Graphics graphics = Graphics.FromImage(_staticFrame))
            {
                RenderStatic(graphics, frame);
            }
            _staticFrameKey = key;
            _lastVisibleItemsRef = frame.VisibleItems;
            _hasStaticFrame = true;
            StaticFrameRebuildCount++;
        }

        private void RenderStatic(Graphics graphics, TimelineFrame frame)
        {
            graphics.CompositingQuality = CompositingQuality.HighSpeed;
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.None;
            graphics.Clear(TimelineRenderTheme.Canvas);

            var marks = TimelineRulerCalculator.Build(
                frame.Viewport.VisibleTimeRange,
                frame.TicksPerMeasure,
                frame.BeatsPerMeasure,
                frame.Viewport.PixelsPerTick);

            _grid.Render(graphics, frame, marks);
            RenderZones(graphics, frame);
            RenderHeaders(graphics, frame);
            _ruler.Render(graphics, frame, marks);
            _items.Render(graphics, frame);
            RenderReadOnlyState(graphics, frame);
            _minimap.Render(graphics, frame);
        }

        private void RenderZones(Graphics graphics, TimelineFrame frame)
        {
            if (frame.ZoneTheme == null) return;

            GraphicsState state = graphics.Save();
            try
            {
                var bounds = new Rectangle(
                    frame.Coordinates.HeaderWidth,
                    frame.Coordinates.RulerHeight,
                    Math.Max(1, frame.Width - frame.Coordinates.HeaderWidth),
                    Math.Max(1, frame.CanvasBottom - frame.Coordinates.RulerHeight));
                graphics.SetClip(bounds);
                _zoneWrapper.UpdateGraphics(graphics);

                for (int rowIndex = frame.FirstVisibleRow;
                    rowIndex < frame.Rows.Count;
                    rowIndex++)
                {
                    int y = frame.Coordinates.RowToY(rowIndex, frame.FirstVisibleRow);
                    if (y >= frame.CanvasBottom) break;
                    frame.ZoneTheme.DrawZones(
                        _zoneWrapper,
                        rowIndex,
                        frame.Coordinates.HeaderWidth,
                        y,
                        frame.Width - frame.Coordinates.HeaderWidth,
                        frame.Coordinates.RowHeight,
                        bounds);
                }
                _zoneWrapper.UpdateGraphics(null);
            }
            finally
            {
                graphics.Restore(state);
            }
        }

        private void RenderHeaders(Graphics graphics, TimelineFrame frame)
        {
            graphics.FillRectangle(
                _headerBackground,
                0,
                frame.Coordinates.RulerHeight,
                frame.Coordinates.HeaderWidth,
                frame.CanvasBottom - frame.Coordinates.RulerHeight);
            graphics.DrawLine(
                _headerBorder,
                frame.Coordinates.HeaderWidth - 1,
                0,
                frame.Coordinates.HeaderWidth - 1,
                frame.CanvasBottom);

            for (int rowIndex = frame.FirstVisibleRow; rowIndex < frame.Rows.Count; rowIndex++)
            {
                int y = frame.Coordinates.RowToY(rowIndex, frame.FirstVisibleRow);
                if (y >= frame.CanvasBottom) break;
                graphics.DrawString(frame.Rows[rowIndex].Name, _headerFont, _headerText, 8, y + 7);
                graphics.DrawLine(_headerBorder, 0, y + frame.Coordinates.RowHeight - 1,
                    frame.Coordinates.HeaderWidth, y + frame.Coordinates.RowHeight - 1);
            }
        }

        private void RenderReadOnlyState(Graphics graphics, TimelineFrame frame)
        {
            if (!frame.IsReadOnly) return;

            var size = graphics.MeasureString(frame.LockLabel, _readOnlyFont);
            var rectangle = new RectangleF(
                frame.Width - size.Width - 22,
                6,
                size.Width + 14,
                size.Height + 4);
            graphics.FillRectangle(_readOnlyBackground, rectangle);
            graphics.DrawString(frame.LockLabel, _readOnlyFont, _readOnlyText, rectangle.X + 7, rectangle.Y + 2);
        }

        private struct StaticFrameKey : IEquatable<StaticFrameKey>
        {
            private int _width;
            private int _height;
            private int _firstVisibleRow;
            private int _rowHeight;
            private int _headerWidth;
            private int _rulerHeight;
            private long _originTickBits;
            private long _pixelsPerTickBits;
            private int _ticksPerMeasure;
            private int _beatsPerMeasure;
            private int _quantizeDivision;
            private int _eventThemeId;
            private int _zoneThemeId;
            private int _eventDisplayMode;
            private int _isReadOnly;
            private long _staticContentVersion;
            private int _contentHash;

            internal bool MatchesFast(TimelineFrame frame)
            {
                return _staticContentVersion != 0 &&
                    _staticContentVersion == frame.StaticContentVersion &&
                    _width == frame.Width &&
                    _height == frame.Height &&
                    _firstVisibleRow == frame.FirstVisibleRow &&
                    _rowHeight == frame.Coordinates.RowHeight &&
                    _headerWidth == frame.Coordinates.HeaderWidth &&
                    _rulerHeight == frame.Coordinates.RulerHeight &&
                    _originTickBits == BitConverter.DoubleToInt64Bits(frame.Viewport.OriginTick) &&
                    _pixelsPerTickBits == BitConverter.DoubleToInt64Bits(frame.Viewport.PixelsPerTick) &&
                    _ticksPerMeasure == frame.TicksPerMeasure &&
                    _beatsPerMeasure == frame.BeatsPerMeasure &&
                    _quantizeDivision == frame.QuantizeDivision &&
                    _eventThemeId == ReferenceId(frame.EventTheme) &&
                    _zoneThemeId == ReferenceId(frame.ZoneTheme) &&
                    _eventDisplayMode == (int)frame.EventDisplayMode &&
                    _isReadOnly == (frame.IsReadOnly ? 1 : 0);
            }

            internal static StaticFrameKey Create(TimelineFrame frame)
            {
                return new StaticFrameKey
                {
                    _width = frame.Width,
                    _height = frame.Height,
                    _firstVisibleRow = frame.FirstVisibleRow,
                    _rowHeight = frame.Coordinates.RowHeight,
                    _headerWidth = frame.Coordinates.HeaderWidth,
                    _rulerHeight = frame.Coordinates.RulerHeight,
                    _originTickBits =
                        BitConverter.DoubleToInt64Bits(frame.Viewport.OriginTick),
                    _pixelsPerTickBits =
                        BitConverter.DoubleToInt64Bits(frame.Viewport.PixelsPerTick),
                    _ticksPerMeasure = frame.TicksPerMeasure,
                    _beatsPerMeasure = frame.BeatsPerMeasure,
                    _quantizeDivision = frame.QuantizeDivision,
                    _eventThemeId = ReferenceId(frame.EventTheme),
                    _zoneThemeId = ReferenceId(frame.ZoneTheme),
                    _eventDisplayMode = (int)frame.EventDisplayMode,
                    _isReadOnly = frame.IsReadOnly ? 1 : 0,
                    _staticContentVersion = frame.StaticContentVersion,
                    _contentHash = frame.StaticContentVersion != 0 ? 0 : ComputeContentHash(frame)
                };
            }

            public bool Equals(StaticFrameKey other)
            {
                return _width == other._width &&
                    _height == other._height &&
                    _firstVisibleRow == other._firstVisibleRow &&
                    _rowHeight == other._rowHeight &&
                    _headerWidth == other._headerWidth &&
                    _rulerHeight == other._rulerHeight &&
                    _originTickBits == other._originTickBits &&
                    _pixelsPerTickBits == other._pixelsPerTickBits &&
                    _ticksPerMeasure == other._ticksPerMeasure &&
                    _beatsPerMeasure == other._beatsPerMeasure &&
                    _quantizeDivision == other._quantizeDivision &&
                    _eventThemeId == other._eventThemeId &&
                    _zoneThemeId == other._zoneThemeId &&
                    _eventDisplayMode == other._eventDisplayMode &&
                    _isReadOnly == other._isReadOnly &&
                    _staticContentVersion == other._staticContentVersion &&
                    _contentHash == other._contentHash;
            }

            public override bool Equals(object obj)
            {
                return obj is StaticFrameKey && Equals((StaticFrameKey)obj);
            }

            public override int GetHashCode()
            {
                return _contentHash;
            }

            private static int ComputeContentHash(TimelineFrame frame)
            {
                unchecked
                {
                    int hash = 17;
                    hash = Combine(hash, StringHash(frame.LockLabel));
                    hash = Combine(hash, StringHash(frame.StatusText));
                    hash = Combine(hash, ReferenceId(frame.MinimapDensity));
                    hash = Combine(hash, frame.VisibleItems.Count);

                    foreach (TimelineItem item in frame.VisibleItems)
                    {
                        hash = Combine(hash, item.RowIndex);
                        hash = Combine(hash, item.StartTick);
                        hash = Combine(hash, item.EndTick);
                        hash = Combine(hash, item.IsUnknown ? 1 : 0);
                        var source = item.SourceEvent;
                        if (source == null)
                            continue;
                        hash = Combine(hash, (int)source.EventType);
                        hash = Combine(hash, (int)source.TrackId);
                        hash = Combine(hash, source.VirtualTick);
                        hash = Combine(hash, source.VirtualDuration);
                        hash = Combine(hash, source.Attribute);
                        hash = Combine(hash, source.Pan);
                        hash = Combine(hash, source.Vel);
                        hash = Combine(
                            hash,
                            source.Instrument == null
                                ? -1
                                : source.Instrument.InsNum);
                    }

                    int lastRow = Math.Min(
                        frame.Rows.Count,
                        frame.FirstVisibleRow +
                            Math.Max(
                                1,
                                (frame.CanvasBottom -
                                    frame.Coordinates.RulerHeight) /
                                frame.Coordinates.RowHeight + 1));
                    for (int index = frame.FirstVisibleRow;
                        index < lastRow;
                        index++)
                    {
                        hash = Combine(
                            hash,
                            StringHash(frame.Rows[index].Name));
                    }

                    return hash;
                }
            }

            private static int Combine(int hash, int value)
            {
                unchecked
                {
                    return (hash * 31) + value;
                }
            }

            private static int ReferenceId(object value)
            {
                return value == null ? 0 : RuntimeHelpers.GetHashCode(value);
            }

            private static int StringHash(string value)
            {
                return value == null
                    ? 0
                    : StringComparer.Ordinal.GetHashCode(value);
            }
        }
    }
}
