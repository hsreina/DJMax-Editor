using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DJMaxEditor.UI
{
    /// <summary>
    /// Dark-themed custom scrollbar matching the Studio palette, replacing bright
    /// native WinForms scrollbars on high-contrast editor surfaces.
    /// </summary>
    public sealed class StudioScrollBar : Control
    {
        private Orientation _orientation = Orientation.Vertical;
        private int _minimum;
        private int _maximum = 100;
        private int _largeChange = 16;
        private int _smallChange = 16;
        private int _value;
        private bool _hoverThumb;
        private bool _dragging;
        private int _dragStartMouse;
        private int _dragStartValue;
        private long _lastPaintTicks;
        private readonly Pen _borderPen = new Pen(StudioDesignSystem.Border);
        private readonly SolidBrush _thumbNormalBrush = new SolidBrush(Color.FromArgb(44, 61, 88));
        private readonly SolidBrush _thumbHoverBrush = new SolidBrush(Color.FromArgb(66, 92, 130));
        private readonly SolidBrush _thumbDragBrush = new SolidBrush(StudioDesignSystem.PulseCyan);

        public event EventHandler ValueChanged;

        internal bool IsDragging => _dragging;

        internal double MillisecondsSinceLastPaint =>
            _lastPaintTicks == 0
                ? double.MaxValue
                : (Stopwatch.GetTimestamp() - _lastPaintTicks) * 1000.0 / Stopwatch.Frequency;

        internal void FlushIfStarved(double thresholdMs = 6.0)
        {
            if (!IsDisposed && IsHandleCreated && MillisecondsSinceLastPaint >= thresholdMs)
            {
                Update();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _borderPen.Dispose();
                _thumbNormalBrush.Dispose();
                _thumbHoverBrush.Dispose();
                _thumbDragBrush.Dispose();
            }
            base.Dispose(disposing);
        }

        public StudioScrollBar()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw,
                true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = StudioDesignSystem.Void;
            Cursor = Cursors.Default;
        }

        public Orientation Orientation
        {
            get { return _orientation; }
            set
            {
                if (_orientation == value) return;
                _orientation = value;
                Invalidate();
            }
        }

        public int Minimum
        {
            get { return _minimum; }
            set
            {
                if (_minimum == value) return;
                _minimum = value;
                if (_maximum < _minimum) _maximum = _minimum;
                SetValueCore(_value, false);
                Invalidate();
            }
        }

        public int Maximum
        {
            get { return _maximum; }
            set
            {
                int clamped = Math.Max(_minimum, value);
                if (_maximum == clamped) return;
                _maximum = clamped;
                SetValueCore(_value, false);
                Invalidate();
            }
        }

        public int LargeChange
        {
            get { return _largeChange; }
            set
            {
                int clamped = Math.Max(1, value);
                if (_largeChange == clamped) return;
                _largeChange = clamped;
                Invalidate();
            }
        }

        public int SmallChange
        {
            get { return _smallChange; }
            set { _smallChange = Math.Max(1, value); }
        }

        public int Value
        {
            get { return _value; }
            set { SetValueCore(value, true); }
        }

        private int MaxScrollableValue
        {
            get { return Math.Max(_minimum, _maximum - _largeChange); }
        }

        private void SetValueCore(int value, bool raiseEvent)
        {
            int clamped = Math.Max(_minimum, Math.Min(_maximum, value));
            if (_value == clamped) return;
            Rectangle prevThumb = GetThumbBounds();
            _value = clamped;
            Rectangle nextThumb = GetThumbBounds();
            if (prevThumb != nextThumb)
            {
                Invalidate();
            }
            if (raiseEvent)
            {
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private Rectangle GetThumbBounds()
        {
            int pad = 2;
            int trackLength = (_orientation == Orientation.Vertical ? Height : Width) - pad * 2;
            if (trackLength <= 8)
            {
                return Rectangle.Empty;
            }

            int totalSpan = Math.Max(1, _maximum - _minimum);
            int maxScroll = MaxScrollableValue - _minimum;
            if (maxScroll <= 0 || !Enabled)
            {
                return Rectangle.Empty;
            }

            double thumbRatio = Math.Min(1.0, Math.Max(0.05, (double)_largeChange / totalSpan));
            int thumbLength = Math.Max(22, Math.Min(trackLength, (int)Math.Round(trackLength * thumbRatio)));
            int travel = Math.Max(1, trackLength - thumbLength);
            double progress = Math.Min(1.0, Math.Max(0.0, (double)(_value - _minimum) / maxScroll));
            int offset = pad + (int)Math.Round(progress * travel);

            if (_orientation == Orientation.Vertical)
            {
                int w = Math.Max(4, Width - pad * 2);
                return new Rectangle(pad, offset, w, thumbLength);
            }
            else
            {
                int h = Math.Max(4, Height - pad * 2);
                return new Rectangle(offset, pad, thumbLength, h);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            _lastPaintTicks = Stopwatch.GetTimestamp();
            Graphics g = e.Graphics;
            g.Clear(StudioDesignSystem.Void);

            // Subtle inner divider separating scrollbar from canvas
            if (_orientation == Orientation.Vertical)
            {
                g.DrawLine(_borderPen, 0, 0, 0, Height);
            }
            else
            {
                g.DrawLine(_borderPen, 0, 0, Width, 0);
            }

            Rectangle thumb = GetThumbBounds();
            if (!thumb.IsEmpty)
            {
                SolidBrush thumbBrush = _dragging
                    ? _thumbDragBrush
                    : (_hoverThumb ? _thumbHoverBrush : _thumbNormalBrush);

                SmoothingMode prev = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                try
                {
                    int radius = Math.Min(thumb.Width, thumb.Height) / 2;
                    using (GraphicsPath path = CreateRoundedRect(thumb, Math.Max(2, radius)))
                    {
                        g.FillPath(thumbBrush, path);
                    }
                }
                finally
                {
                    g.SmoothingMode = prev;
                }
            }

            base.OnPaint(e);
        }

        private static GraphicsPath CreateRoundedRect(Rectangle rect, int radius)
        {
            int d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
            var path = new GraphicsPath();
            if (d <= 1)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;

            Rectangle thumb = GetThumbBounds();
            if (thumb.IsEmpty) return;

            if (thumb.Contains(e.Location))
            {
                _dragging = true;
                _dragStartMouse = _orientation == Orientation.Vertical ? e.Y : e.X;
                _dragStartValue = _value;
                Capture = true;
                Invalidate();
                return;
            }

            // Click on track: jump toward click position (smooth center-to-click)
            int pad = 2;
            int trackLength = (_orientation == Orientation.Vertical ? Height : Width) - pad * 2;
            int thumbLength = _orientation == Orientation.Vertical ? thumb.Height : thumb.Width;
            int travel = Math.Max(1, trackLength - thumbLength);
            int mouseCoord = (_orientation == Orientation.Vertical ? e.Y : e.X) - pad - thumbLength / 2;
            double ratio = Math.Min(1.0, Math.Max(0.0, (double)mouseCoord / travel));
            int target = _minimum + (int)Math.Round(ratio * (MaxScrollableValue - _minimum));
            SetValueCore(Math.Min(MaxScrollableValue, target), true);

            _dragging = true;
            _dragStartMouse = _orientation == Orientation.Vertical ? e.Y : e.X;
            _dragStartValue = _value;
            Capture = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                Rectangle thumb = GetThumbBounds();
                int pad = 2;
                int trackLength = (_orientation == Orientation.Vertical ? Height : Width) - pad * 2;
                int thumbLength = thumb.IsEmpty ? 22 : (_orientation == Orientation.Vertical ? thumb.Height : thumb.Width);
                int travel = Math.Max(1, trackLength - thumbLength);
                int deltaPx = (_orientation == Orientation.Vertical ? e.Y : e.X) - _dragStartMouse;
                int maxScroll = MaxScrollableValue - _minimum;
                int nextValue = _dragStartValue + (int)Math.Round((double)deltaPx * maxScroll / travel);
                nextValue = Math.Max(_minimum, Math.Min(MaxScrollableValue, nextValue));
                SetValueCore(nextValue, true);
                FlushIfStarved(6.0);
                return;
            }

            bool nowHover = GetThumbBounds().Contains(e.Location);
            if (nowHover != _hoverThumb)
            {
                _hoverThumb = nowHover;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                _hoverThumb = GetThumbBounds().Contains(e.Location);
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_dragging && _hoverThumb)
            {
                _hoverThumb = false;
                Invalidate();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (_dragging && !Capture)
            {
                _dragging = false;
                Invalidate();
            }
        }
    }
}
