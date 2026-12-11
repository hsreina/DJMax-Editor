using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.Controls.Editor.Renderers.Events;
using DJMaxEditor.DJMax;

namespace DJMaxEditor.Controls.TimelineV2.Renderers
{
    public sealed class ItemRenderer : IDisposable
    {
        private const int MaxLabelImages = 256;
        private const int DenseBatchCapacity = 512;

        private readonly FallbackArtRenderer _fallback = new FallbackArtRenderer();
        private readonly GraphicsWrapper _themeWrapper = new GraphicsWrapper();
        private readonly SolidBrush _noteBrush = new SolidBrush(TimelineRenderTheme.Note);
        private readonly SolidBrush _automationBrush =
            new SolidBrush(TimelineRenderTheme.Automation);
        private readonly SolidBrush _labelBackground =
            new SolidBrush(Color.FromArgb(210, 17, 20, 25));
        private readonly SolidBrush _labelText =
            new SolidBrush(UI.StudioDesignSystem.Frost);
        private readonly Font _labelFont =
            UI.StudioDesignSystem.UtilityFont(6.5f);
        private readonly Dictionary<string, Bitmap> _labelImages =
            new Dictionary<string, Bitmap>();
        private readonly Rectangle[] _rectBatch = new Rectangle[DenseBatchCapacity];
        private Bitmap _measureBitmap;
        private Graphics _measureGraphics;
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _noteBrush.Dispose();
            _automationBrush.Dispose();
            _labelBackground.Dispose();
            _labelText.Dispose();
            _labelFont.Dispose();
            _measureGraphics?.Dispose();
            _measureGraphics = null;
            _measureBitmap?.Dispose();
            _measureBitmap = null;
            ClearLabelCache();
        }

        private void ClearLabelCache()
        {
            foreach (Bitmap bmp in _labelImages.Values)
            {
                bmp?.Dispose();
            }
            _labelImages.Clear();
        }

        public void Render(Graphics graphics, TimelineFrame frame)
        {
            var visibleItems = frame.VisibleItems;
            int itemCount = visibleItems.Count;
            if (itemCount == 0)
            {
                return;
            }

            int firstVisibleRow = frame.FirstVisibleRow;
            int canvasBottom = frame.CanvasBottom;
            int rowHeight = frame.Coordinates.RowHeight;
            int halfRow = rowHeight / 2;
            float noteScale = rowHeight / 28f;
            int glyphWidth = Math.Max(7, (int)Math.Round(7 * noteScale));
            int glyphHeight = Math.Max(12, (int)Math.Round(12 * noteScale));
            int halfGlyphWidth = glyphWidth / 2;
            int halfGlyphHeight = glyphHeight / 2;

            // Dense fast path (> 2500 visible items): theme art and labels are skipped anyway,
            // so batch runs of same-brush rectangles into FillRectangles calls (~500x fewer GDI+ calls).
            if (itemCount > 2500)
            {
                RenderDenseBatched(
                    graphics,
                    frame,
                    visibleItems,
                    firstVisibleRow,
                    canvasBottom,
                    halfRow,
                    glyphWidth,
                    glyphHeight,
                    halfGlyphWidth,
                    halfGlyphHeight);
                return;
            }

            int authenticSize = Math.Min(48, Math.Max(14, rowHeight - 4));
            for (int i = 0; i < itemCount; i++)
            {
                TimelineItem item = visibleItems[i];
                if (item.RowIndex < firstVisibleRow) continue;
                int y = frame.Coordinates.RowToY(item.RowIndex, firstVisibleRow);
                if (y >= canvasBottom) continue;

                if (item.IsUnknown)
                {
                    _fallback.Render(graphics, frame, item);
                    continue;
                }

                int startX = (int)frame.Viewport.ScreenXAtTick(item.StartTick);
                int endX = (int)frame.Viewport.ScreenXAtTick(item.EndTick);
                int centerY = y + halfRow;
                SolidBrush itemBrush = item.SourceEvent.EventType == EventType.Note
                    ? _noteBrush
                    : _automationBrush;
                int durationWidth = Math.Max(0, endX - startX);
                if (durationWidth > 1)
                {
                    graphics.FillRectangle(
                        itemBrush,
                        startX,
                        centerY - 2,
                        durationWidth,
                        4);
                }

                bool usedAuthenticTechnikaArt = RenderAuthenticTechnikaArt(
                    graphics,
                    frame,
                    item,
                    startX,
                    centerY);
                if (!usedAuthenticTechnikaArt)
                {
                    graphics.FillRectangle(
                        itemBrush,
                        startX - halfGlyphWidth,
                        centerY - halfGlyphHeight,
                        glyphWidth,
                        glyphHeight);
                    RenderThemeArt(graphics, frame, item, startX, centerY);
                }

                RenderCompactLabel(
                    graphics,
                    frame,
                    item,
                    startX,
                    centerY,
                    usedAuthenticTechnikaArt
                        ? (authenticSize / 2) + 2
                        : halfGlyphWidth + 2);
            }
        }

        private void RenderDenseBatched(
            Graphics graphics,
            TimelineFrame frame,
            IReadOnlyList<TimelineItem> visibleItems,
            int firstVisibleRow,
            int canvasBottom,
            int halfRow,
            int glyphWidth,
            int glyphHeight,
            int halfGlyphWidth,
            int halfGlyphHeight)
        {
            int batchCount = 0;
            SolidBrush activeBrush = null;
            var viewport = frame.Viewport;
            var coordinates = frame.Coordinates;

            for (int i = 0, count = visibleItems.Count; i < count; i++)
            {
                TimelineItem item = visibleItems[i];
                if (item.RowIndex < firstVisibleRow) continue;
                int y = coordinates.RowToY(item.RowIndex, firstVisibleRow);
                if (y >= canvasBottom) continue;

                if (item.IsUnknown)
                {
                    FlushBatch(graphics, activeBrush, ref batchCount);
                    _fallback.Render(graphics, frame, item);
                    continue;
                }

                SolidBrush itemBrush = item.SourceEvent.EventType == EventType.Note
                    ? _noteBrush
                    : _automationBrush;
                if (!ReferenceEquals(itemBrush, activeBrush))
                {
                    FlushBatch(graphics, activeBrush, ref batchCount);
                    activeBrush = itemBrush;
                }

                int startX = (int)viewport.ScreenXAtTick(item.StartTick);
                int endX = (int)viewport.ScreenXAtTick(item.EndTick);
                int centerY = y + halfRow;
                int durationWidth = endX - startX;
                if (durationWidth > 1)
                {
                    if (batchCount >= DenseBatchCapacity)
                    {
                        FlushBatch(graphics, activeBrush, ref batchCount);
                    }
                    _rectBatch[batchCount++] = new Rectangle(startX, centerY - 2, durationWidth, 4);
                }

                if (batchCount >= DenseBatchCapacity)
                {
                    FlushBatch(graphics, activeBrush, ref batchCount);
                }
                _rectBatch[batchCount++] = new Rectangle(
                    startX - halfGlyphWidth,
                    centerY - halfGlyphHeight,
                    glyphWidth,
                    glyphHeight);
            }

            FlushBatch(graphics, activeBrush, ref batchCount);
        }

        private void FlushBatch(Graphics graphics, SolidBrush brush, ref int count)
        {
            if (count <= 0 || brush == null)
            {
                count = 0;
                return;
            }

            if (count == DenseBatchCapacity)
            {
                graphics.FillRectangles(brush, _rectBatch);
            }
            else if (count == 1)
            {
                graphics.FillRectangle(brush, _rectBatch[0]);
            }
            else
            {
                var tail = new Rectangle[count];
                Array.Copy(_rectBatch, tail, count);
                graphics.FillRectangles(brush, tail);
            }
            count = 0;
        }

        private static bool RenderAuthenticTechnikaArt(
            Graphics graphics,
            TimelineFrame frame,
            TimelineItem item,
            int startX,
            int centerY)
        {
            if (frame.EventTheme == null ||
                frame.VisibleItems.Count > 2500 ||
                !string.Equals(
                    frame.EventTheme.GetName(),
                    "Technika",
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return TechnikaNoteArt.TryDraw(
                graphics,
                item.SourceEvent,
                startX,
                centerY,
                frame.Coordinates.RowHeight);
        }

        private void RenderThemeArt(
            Graphics graphics,
            TimelineFrame frame,
            TimelineItem item,
            int startX,
            int centerY)
        {
            if (frame.EventTheme == null || frame.VisibleItems.Count > 2500)
            {
                return;
            }

            GraphicsState state = graphics.Save();
            try
            {
                graphics.SetClip(new Rectangle(
                    frame.Coordinates.HeaderWidth,
                    frame.Coordinates.RulerHeight,
                    Math.Max(1, frame.Width - frame.Coordinates.HeaderWidth),
                    Math.Max(1, frame.CanvasBottom - frame.Coordinates.RulerHeight)));
                graphics.TranslateTransform(startX, centerY);
                float scale = 0.2f * (frame.Coordinates.RowHeight / 28f);
                graphics.ScaleTransform(scale, scale);
                _themeWrapper.UpdateGraphics(graphics);
                frame.EventTheme.RenderEventData(
                    _themeWrapper,
                    item.SourceEvent,
                    new Rectangle(-59, -22, 118, 45),
                    0,
                    0);
                _themeWrapper.UpdateGraphics(null);
            }
            finally
            {
                graphics.Restore(state);
            }
        }

        private void RenderCompactLabel(
            Graphics graphics,
            TimelineFrame frame,
            TimelineItem item,
            int startX,
            int centerY,
            int labelOffset)
        {
            if (frame.VisibleItems.Count > 2500)
            {
                return;
            }

            EventData source = item.SourceEvent;
            string label;
            switch (frame.EventDisplayMode)
            {
                case EventDisplayMode.Instrument:
                    label = "I" + (source.Instrument == null
                        ? "000"
                        : source.Instrument.InsNum.ToString("000"));
                    break;
                case EventDisplayMode.Duration:
                    label = "D" + source.Duration.ToString("000");
                    break;
                case EventDisplayMode.Pan:
                    label = "P" + source.Pan.ToString("000");
                    break;
                case EventDisplayMode.Velocity:
                    label = "V" + source.Vel.ToString("000");
                    break;
                default:
                    label = "A" + source.Attribute.ToString("000");
                    break;
            }

            Bitmap labelImage = GetLabelImage(label);
            graphics.DrawImageUnscaled(
                labelImage,
                startX + labelOffset,
                centerY - 7);
        }

        private Bitmap GetLabelImage(string label)
        {
            Bitmap image;
            if (_labelImages.TryGetValue(label, out image))
            {
                return image;
            }

            if (_labelImages.Count >= MaxLabelImages)
            {
                ClearLabelCache();
            }

            if (_measureGraphics == null)
            {
                _measureBitmap = new Bitmap(1, 1, PixelFormat.Format32bppPArgb);
                _measureGraphics = Graphics.FromImage(_measureBitmap);
            }
            int width = Math.Max(1, (int)Math.Ceiling(
                _measureGraphics.MeasureString(label, _labelFont).Width) + 4);

            image = new Bitmap(width, 14, PixelFormat.Format32bppPArgb);
            try
            {
                using (Graphics graphics = Graphics.FromImage(image))
                {
                    graphics.FillRectangle(_labelBackground, 0, 0, width, 14);
                    graphics.DrawString(label, _labelFont, _labelText, 2, 0);
                }
            }
            catch
            {
                image.Dispose();
                throw;
            }
            _labelImages.Add(label, image);
            return image;
        }
    }
}
