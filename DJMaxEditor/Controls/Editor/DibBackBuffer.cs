using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DJMaxEditor.Controls.Editor
{
    /// <summary>
    /// Reusable 32bpp top-down PArgb DIB section backed by a memory DC and a wrapped
    /// GDI+ Bitmap/Graphics pair. Rasterizing into contiguous RAM avoids the per-call
    /// screen-DDB readbacks that WinForms OptimizedDoubleBuffer incurs on every
    /// DrawImageUnscaled, and presents the dirty region in one tear-free Win32 BitBlt.
    /// </summary>
    internal sealed class DibBackBuffer : IDisposable
    {
        private const int BI_RGB = 0;
        private const uint DIB_RGB_COLORS = 0;
        private const int SRCCOPY = 0x00CC0020;

        private IntPtr _memDc;
        private IntPtr _hBitmap;
        private IntPtr _oldBitmap;
        private IntPtr _bits;
        private Bitmap _bitmap;
        private Graphics _graphics;
        private int _width;
        private int _height;
        private bool _disposed;

        public int Width => _width;
        public int Height => _height;
        public Graphics Graphics => _graphics;

        public bool EnsureSize(int width, int height)
        {
            if (_disposed || width <= 0 || height <= 0)
            {
                return false;
            }
            if (_graphics != null && _width == width && _height == height)
            {
                return true;
            }

            ReleaseBuffers(true);

            IntPtr screenDc = GetDC(IntPtr.Zero);
            try
            {
                _memDc = CreateCompatibleDC(screenDc);
                if (_memDc == IntPtr.Zero)
                {
                    return false;
                }

                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                        biWidth = width,
                        biHeight = -height, // top-down DIB to match GDI+ scanline order
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = BI_RGB
                    }
                };

                _hBitmap = CreateDIBSection(
                    _memDc,
                    ref bmi,
                    DIB_RGB_COLORS,
                    out _bits,
                    IntPtr.Zero,
                    0);
                if (_hBitmap == IntPtr.Zero || _bits == IntPtr.Zero)
                {
                    ReleaseBuffers(true);
                    return false;
                }

                _oldBitmap = SelectObject(_memDc, _hBitmap);
                _bitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, _bits);
                _graphics = Graphics.FromImage(_bitmap);
                _width = width;
                _height = height;
                return true;
            }
            catch
            {
                ReleaseBuffers(true);
                return false;
            }
            finally
            {
                if (screenDc != IntPtr.Zero)
                {
                    ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        public void CopyFrom(DibBackBuffer source, Rectangle clipRect, bool flushSource = true)
        {
            if (_disposed || source == null || source._disposed ||
                _graphics == null || _memDc == IntPtr.Zero ||
                source._graphics == null || source._memDc == IntPtr.Zero)
            {
                return;
            }

            int x = Math.Max(0, clipRect.X);
            int y = Math.Max(0, clipRect.Y);
            int right = Math.Min(Math.Min(_width, source._width), clipRect.Right);
            int bottom = Math.Min(Math.Min(_height, source._height), clipRect.Bottom);
            int w = right - x;
            int h = bottom - y;
            if (w <= 0 || h <= 0)
            {
                return;
            }

            if (flushSource)
            {
                source._graphics.Flush(FlushIntention.Sync);
            }
            BitBlt(_memDc, x, y, w, h, source._memDc, x, y, SRCCOPY);
        }

        /// <summary>
        /// Shifts the cached pixels horizontally by <paramref name="deltaX"/> pixels
        /// (positive shifts content left as the viewport scrolls right) and returns the
        /// newly exposed vertical strip that must be repainted.
        /// </summary>
        public Rectangle ScrollHorizontal(int deltaX)
        {
            if (_disposed || _graphics == null || _memDc == IntPtr.Zero || deltaX == 0)
            {
                return Rectangle.Empty;
            }

            int absDelta = Math.Abs(deltaX);
            if (absDelta >= _width)
            {
                return new Rectangle(0, 0, _width, _height);
            }

            _graphics.Flush(FlushIntention.Sync);
            int copyWidth = _width - absDelta;
            if (deltaX > 0)
            {
                BitBlt(_memDc, 0, 0, copyWidth, _height, _memDc, absDelta, 0, SRCCOPY);
                return new Rectangle(copyWidth, 0, absDelta, _height);
            }
            else
            {
                BitBlt(_memDc, absDelta, 0, copyWidth, _height, _memDc, 0, 0, SRCCOPY);
                return new Rectangle(0, 0, absDelta, _height);
            }
        }

        /// <summary>
        /// Shifts the cached pixels vertically by <paramref name="deltaY"/> pixels
        /// (positive shifts content up as the viewport scrolls down) and returns the
        /// newly exposed horizontal band that must be repainted.
        /// </summary>
        public Rectangle ScrollVertical(int deltaY)
        {
            if (_disposed || _graphics == null || _memDc == IntPtr.Zero || deltaY == 0)
            {
                return Rectangle.Empty;
            }

            int absDelta = Math.Abs(deltaY);
            if (absDelta >= _height)
            {
                return new Rectangle(0, 0, _width, _height);
            }

            _graphics.Flush(FlushIntention.Sync);
            int copyHeight = _height - absDelta;
            if (deltaY > 0)
            {
                BitBlt(_memDc, 0, 0, _width, copyHeight, _memDc, 0, absDelta, SRCCOPY);
                return new Rectangle(0, copyHeight, _width, absDelta);
            }
            else
            {
                BitBlt(_memDc, 0, absDelta, _width, copyHeight, _memDc, 0, 0, SRCCOPY);
                return new Rectangle(0, 0, _width, absDelta);
            }
        }

        public void Present(Graphics destination, Rectangle clipRect)
        {
            if (_disposed || destination == null || _graphics == null || _memDc == IntPtr.Zero)
            {
                return;
            }

            int x = Math.Max(0, clipRect.X);
            int y = Math.Max(0, clipRect.Y);
            int right = Math.Min(_width, clipRect.Right);
            int bottom = Math.Min(_height, clipRect.Bottom);
            int w = right - x;
            int h = bottom - y;
            if (w <= 0 || h <= 0)
            {
                return;
            }

            // Ensure GDI+ finishes writing into the DIB section memory before GDI BitBlt reads it.
            _graphics.Flush(FlushIntention.Sync);

            IntPtr destHdc = destination.GetHdc();
            try
            {
                BitBlt(destHdc, x, y, w, h, _memDc, x, y, SRCCOPY);
            }
            finally
            {
                destination.ReleaseHdc(destHdc);
            }
        }

        ~DibBackBuffer()
        {
            if (!_disposed)
            {
                _disposed = true;
                ReleaseBuffers(false);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            ReleaseBuffers(true);
            GC.SuppressFinalize(this);
        }

        private void ReleaseBuffers(bool disposing)
        {
            if (disposing)
            {
                if (_graphics != null)
                {
                    _graphics.Dispose();
                    _graphics = null;
                }
                if (_bitmap != null)
                {
                    _bitmap.Dispose();
                    _bitmap = null;
                }
            }
            else
            {
                _graphics = null;
                _bitmap = null;
            }
            if (_memDc != IntPtr.Zero)
            {
                if (_oldBitmap != IntPtr.Zero)
                {
                    SelectObject(_memDc, _oldBitmap);
                    _oldBitmap = IntPtr.Zero;
                }
                if (_hBitmap != IntPtr.Zero)
                {
                    DeleteObject(_hBitmap);
                    _hBitmap = IntPtr.Zero;
                }
                DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }
            else if (_hBitmap != IntPtr.Zero)
            {
                DeleteObject(_hBitmap);
                _hBitmap = IntPtr.Zero;
            }
            _bits = IntPtr.Zero;
            _width = 0;
            _height = 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(
            IntPtr hdc,
            ref BITMAPINFO pbmi,
            uint usage,
            out IntPtr ppvBits,
            IntPtr hSection,
            uint offset);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(
            IntPtr hdcDest,
            int nXDest,
            int nYDest,
            int nWidth,
            int nHeight,
            IntPtr hdcSrc,
            int nXSrc,
            int nYSrc,
            int dwRop);
    }
}
