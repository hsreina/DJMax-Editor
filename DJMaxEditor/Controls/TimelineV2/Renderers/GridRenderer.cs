using System;
using System.Collections.Generic;
using System.Drawing;

namespace DJMaxEditor.Controls.TimelineV2.Renderers
{
    public sealed class GridRenderer : IDisposable
    {
        private readonly SolidBrush _canvasBrush = new SolidBrush(TimelineRenderTheme.Canvas);
        private readonly SolidBrush _canvasAltBrush = new SolidBrush(TimelineRenderTheme.CanvasAlternate);
        private readonly Pen _minorPen = new Pen(TimelineRenderTheme.GridMinor);
        private readonly Pen _majorPen = new Pen(TimelineRenderTheme.GridMajor);
        private readonly Pen _quantizePen = new Pen(Color.FromArgb(42, TimelineRenderTheme.GridMinor));
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _canvasBrush.Dispose();
            _canvasAltBrush.Dispose();
            _minorPen.Dispose();
            _majorPen.Dispose();
            _quantizePen.Dispose();
        }

        public void Render(Graphics graphics, TimelineFrame frame, IReadOnlyList<TimelineRulerMark> marks)
        {
            for (int rowIndex = frame.FirstVisibleRow; rowIndex < frame.Rows.Count; rowIndex++)
            {
                int y = frame.Coordinates.RowToY(rowIndex, frame.FirstVisibleRow);
                if (y >= frame.CanvasBottom) break;

                SolidBrush brush = rowIndex % 2 == 0 ? _canvasBrush : _canvasAltBrush;
                graphics.FillRectangle(
                    brush,
                    frame.Coordinates.HeaderWidth,
                    y,
                    frame.Width - frame.Coordinates.HeaderWidth,
                    frame.Coordinates.RowHeight);
                graphics.DrawLine(_minorPen, 0, y + frame.Coordinates.RowHeight - 1,
                    frame.Width, y + frame.Coordinates.RowHeight - 1);
            }

            RenderQuantizeLines(graphics, frame);

            foreach (TimelineRulerMark mark in marks)
            {
                int x = (int)frame.Viewport.ScreenXAtTick(mark.Tick);
                Pen pen = mark.Kind == TimelineRulerMarkKind.Measure ? _majorPen : _minorPen;
                graphics.DrawLine(pen, x, frame.Coordinates.RulerHeight, x, frame.CanvasBottom);
            }
        }

        private void RenderQuantizeLines(Graphics graphics, TimelineFrame frame)
        {
            if (frame.TicksPerMeasure <= 0 || frame.QuantizeDivision <= 0)
            {
                return;
            }

            double interval = (double)frame.TicksPerMeasure / frame.QuantizeDivision;
            if (interval <= 0 || interval * frame.Viewport.PixelsPerTick < 4)
            {
                return;
            }

            double firstTick = Math.Floor(
                frame.Viewport.VisibleTimeRange.StartTick / interval) * interval;
            for (double tick = firstTick;
                tick <= frame.Viewport.VisibleTimeRange.EndTick;
                tick += interval)
            {
                int x = (int)frame.Viewport.ScreenXAtTick(tick);
                graphics.DrawLine(
                    _quantizePen,
                    x,
                    frame.Coordinates.RulerHeight,
                    x,
                    frame.CanvasBottom);
            }
        }
    }
}
