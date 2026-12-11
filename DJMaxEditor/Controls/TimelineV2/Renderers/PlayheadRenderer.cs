using System;
using System.Drawing;

namespace DJMaxEditor.Controls.TimelineV2.Renderers
{
    public sealed class PlayheadRenderer : IDisposable
    {
        private readonly Pen _pen = new Pen(TimelineRenderTheme.Playhead);
        private readonly SolidBrush _brush = new SolidBrush(TimelineRenderTheme.Playhead);
        private readonly Point[] _triangle = new Point[3];
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _pen.Dispose();
            _brush.Dispose();
        }

        public void Render(Graphics graphics, TimelineFrame frame)
        {
            int x = (int)Math.Round(frame.Viewport.ScreenXAtTick(frame.PlayheadPositionTick));
            graphics.DrawLine(_pen, x, 0, x, frame.CanvasBottom);
            _triangle[0] = new Point(x - 5, 0);
            _triangle[1] = new Point(x + 5, 0);
            _triangle[2] = new Point(x, 7);
            graphics.FillPolygon(_brush, _triangle);
        }
    }
}
