using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DJMaxEditor.Video
{
    /// <summary>
    /// WinForms BGA viewport: delegates frame decoding and bitmap ownership to
    /// <see cref="BgaPlayer"/> and draws letterboxed and centred.
    /// </summary>
    public sealed class BgaPreviewControl : Control
    {
        private readonly BgaPlayer _player = new BgaPlayer();

        public BgaPreviewControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw,
                true);
            BackColor = Color.Black;
            Dock = DockStyle.Fill;
        }

        public IBgaSource Source
        {
            get { return _player.Source; }
            set
            {
                if (IsDisposed || ReferenceEquals(_player.Source, value))
                {
                    return;
                }
                _player.Source = value;
                Invalidate();
            }
        }

        public string StatusText
        {
            get { return _player.StatusText; }
        }

        public bool TryOpen(string path, out string error)
        {
            if (IsDisposed)
            {
                error = "BGA preview control has been disposed.";
                return false;
            }

            bool opened = _player.TryOpen(path, out error);
            Invalidate();
            return opened;
        }

        public void Seek(TimeSpan position)
        {
            if (IsDisposed)
            {
                return;
            }

            if (_player.SeekChanged(position))
            {
                Invalidate();
            }
        }

        public void Clear()
        {
            _player.Clear();
            if (!IsDisposed)
            {
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Color.Black);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            Bitmap bitmap = _player.CurrentBitmap;
            if (bitmap == null)
            {
                return;
            }

            RectangleF target = Letterbox(
                new RectangleF(0, 0, ClientSize.Width, ClientSize.Height),
                bitmap.Width, bitmap.Height);
            if (target.Width < 1f || target.Height < 1f)
            {
                return;
            }

            g.DrawImage(bitmap, target);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _player.Dispose();
            }
            base.Dispose(disposing);
        }

        public static RectangleF Letterbox(RectangleF bounds, int pixelWidth, int pixelHeight)
        {
            if (pixelWidth <= 0 || pixelHeight <= 0 || bounds.Width <= 0f || bounds.Height <= 0f)
            {
                return RectangleF.Empty;
            }

            float scale = Math.Min(bounds.Width / pixelWidth, bounds.Height / pixelHeight);
            float width = pixelWidth * scale;
            float height = pixelHeight * scale;

            return new RectangleF(
                bounds.X + ((bounds.Width - width) / 2f),
                bounds.Y + ((bounds.Height - height) / 2f),
                width,
                height);
        }
    }
}
