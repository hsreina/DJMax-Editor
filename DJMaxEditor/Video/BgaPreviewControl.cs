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
        private int _pendingAsyncInvalidate;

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
            _player.AsyncFrameReady += OnAsyncFrameReady;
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

            int capW = Math.Max(320, ClientSize.Width);
            int capH = Math.Max(240, ClientSize.Height);
            if (_player.SeekChanged(position, capW, capH))
            {
                Invalidate();
            }
        }

        public void SeekAsync(TimeSpan position)
        {
            if (IsDisposed)
            {
                return;
            }

            int capW = Math.Max(320, ClientSize.Width);
            int capH = Math.Max(240, ClientSize.Height);
            if (_player.RequestSeekAsync(position, capW, capH))
            {
                Invalidate();
            }
        }

        private void OnAsyncFrameReady()
        {
            if (IsDisposed || Disposing || !IsHandleCreated)
            {
                return;
            }
            if (System.Threading.Interlocked.Exchange(ref _pendingAsyncInvalidate, 1) != 0)
            {
                return;
            }
            try
            {
                BeginInvoke(new Action(() =>
                {
                    System.Threading.Interlocked.Exchange(ref _pendingAsyncInvalidate, 0);
                    if (!IsDisposed && _player.ConsumePendingFrame())
                    {
                        Invalidate();
                    }
                }));
            }
            catch (ObjectDisposedException)
            {
                System.Threading.Interlocked.Exchange(ref _pendingAsyncInvalidate, 0);
            }
            catch (InvalidOperationException)
            {
                System.Threading.Interlocked.Exchange(ref _pendingAsyncInvalidate, 0);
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
            _player.ConsumePendingFrame();
            Graphics g = e.Graphics;
            g.Clear(Color.Black);
            g.CompositingQuality = CompositingQuality.HighSpeed;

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

            CompositingMode prevComp = g.CompositingMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            int dstW = (int)Math.Round(target.Width);
            int dstH = (int)Math.Round(target.Height);
            if (Math.Abs(dstW - bitmap.Width) <= 1 && Math.Abs(dstH - bitmap.Height) <= 1)
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImageUnscaled(bitmap, (int)Math.Round(target.X), (int)Math.Round(target.Y));
            }
            else
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(bitmap, target);
            }
            g.CompositingMode = prevComp;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _player.AsyncFrameReady -= OnAsyncFrameReady;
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
