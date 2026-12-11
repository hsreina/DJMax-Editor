using System;
using System.Collections.Generic;
using System.Drawing;

namespace DJMaxEditor.Controls.TimelineV2.Renderers
{
    public sealed class RulerRenderer : IDisposable
    {
        private readonly SolidBrush _rulerBrush = new SolidBrush(TimelineRenderTheme.Ruler);
        private readonly SolidBrush _textBrush = new SolidBrush(TimelineRenderTheme.Text);
        private readonly SolidBrush _mutedBrush = new SolidBrush(TimelineRenderTheme.MutedText);
        private readonly Pen _majorPen = new Pen(TimelineRenderTheme.GridMajor);
        private readonly Pen _minorPen = new Pen(TimelineRenderTheme.GridMinor);
        private readonly Font _font = UI.StudioDesignSystem.UtilityFont(8f);
        private readonly StringFormat _statusFormat = new StringFormat
        {
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter
        };
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _rulerBrush.Dispose();
            _textBrush.Dispose();
            _mutedBrush.Dispose();
            _majorPen.Dispose();
            _minorPen.Dispose();
            _font.Dispose();
            _statusFormat.Dispose();
        }

        public void Render(Graphics graphics, TimelineFrame frame, IReadOnlyList<TimelineRulerMark> marks)
        {
            graphics.FillRectangle(_rulerBrush, 0, 0, frame.Width, frame.Coordinates.RulerHeight);

            foreach (TimelineRulerMark mark in marks)
            {
                int x = (int)frame.Viewport.ScreenXAtTick(mark.Tick);
                int height = mark.Kind == TimelineRulerMarkKind.Measure ? 14 : 8;
                Pen pen = mark.Kind == TimelineRulerMarkKind.Measure ? _majorPen : _minorPen;
                graphics.DrawLine(pen, x, frame.Coordinates.RulerHeight - height,
                    x, frame.Coordinates.RulerHeight);

                if (!string.IsNullOrEmpty(mark.Label))
                {
                    graphics.DrawString(mark.Label, _font,
                        mark.Kind == TimelineRulerMarkKind.RawTick ? _mutedBrush : _textBrush,
                        x + 3, 4);
                }
            }

            graphics.DrawString(
                frame.StatusText,
                _font,
                _mutedBrush,
                new RectangleF(8, 22, frame.Coordinates.HeaderWidth - 16, 16),
                _statusFormat);
        }
    }
}
