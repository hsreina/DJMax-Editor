using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DJMaxEditor.Controls.Editor
{
    public class GraphicsWrapper
    {
        private Graphics m_graphics;

        /// <summary>
        /// Device-space mapping for the events pass. While active, every drawing
        /// call's coordinates are mapped from virtual units through this affine
        /// transform and issued with an identity world transform.
        ///
        /// Why: a DrawImage issued through a world transform (even a same-size
        /// cached sprite) goes down GDI+'s generic scaling pipeline - measured at
        /// ~25 us per call regardless of clip, versus ~1-2 us for a plain blit.
        /// On a dense chart that difference is the entire frame budget.
        /// </summary>
        private bool m_deviceSpace;

        private float m_m11, m_m12, m_m21, m_m22, m_dx, m_dy;
        private readonly PointF[] m_destPointsScratch = new PointF[3];

        public void BeginDeviceSpace(Matrix transform)
        {
            float[] e = transform.Elements;
            m_m11 = e[0];
            m_m12 = e[1];
            m_m21 = e[2];
            m_m22 = e[3];
            m_dx = e[4];
            m_dy = e[5];
            m_deviceSpace = true;
        }

        public void BeginDeviceSpace(float scaleX, float scaleY, float dx, float dy)
        {
            m_m11 = scaleX;
            m_m12 = 0f;
            m_m21 = 0f;
            m_m22 = scaleY;
            m_dx = dx;
            m_dy = dy;
            m_deviceSpace = true;
        }

        public void EndDeviceSpace()
        {
            m_deviceSpace = false;
        }

        public float DeviceScaleX => m_deviceSpace ? Math.Abs(m_m11) : 1f;

        private float MapX(float x, float y)
        {
            return m_m11 * x + m_m21 * y + m_dx;
        }

        private float MapY(float x, float y)
        {
            return m_m12 * x + m_m22 * y + m_dy;
        }

        public void UpdateGraphics(Graphics graphics)
        {
            m_graphics = graphics;
        }

        public void FillRectangle(Brush brush, RectangleF rect)
        {
            var graphics = m_graphics;
            if (graphics == null)
            {
                return;
            }
            if (m_deviceSpace)
            {
                float x = MapX(rect.X, rect.Y);
                float y = MapY(rect.X, rect.Y);
                graphics.FillRectangle(brush, x, y,
                    rect.Width * m_m11, rect.Height * m_m22);
                return;
            }
            graphics.FillRectangle(brush, rect);
        }

        public void DrawImage(Image image, Rectangle destRect, float srcX, float srcY, float srcWidth, float srcHeight, GraphicsUnit srcUnit, ImageAttributes imageAttrs)
        {
            var graphics = m_graphics;
            if (graphics == null || image == null)
            {
                return;
            }

            if (imageAttrs == null && srcUnit == GraphicsUnit.Pixel)
            {
                float scaleX;
                float scaleY;
                if (m_deviceSpace)
                {
                    scaleX = Math.Abs(m_m11);
                    scaleY = Math.Abs(m_m22);
                }
                else
                {
                    using (var transform = graphics.Transform)
                    {
                        float[] elements = transform.Elements;
                        scaleX = Math.Abs(elements[0]);
                        scaleY = Math.Abs(elements[3]);
                    }
                }

                int destW = (int)Math.Round(destRect.Width * scaleX);
                int destH = (int)Math.Round(destRect.Height * scaleY);

                // Fast path for 1D stretched hold/drag stems (e.g., 2px, 4px, or Cyclon's 6px vertical
                // strip stretched horizontally across arbitrary durations): cache ONE 1xH vertical slice
                // per zoom level instead of one bitmap per unique duration, eliminating cache
                // misses and thrashing completely.
                if (srcWidth >= 1f && srcWidth <= 8f && destW > 8 && destH > 0 &&
                    destH <= MaxCachedBitmapDimension &&
                    srcX >= 0f && srcY >= 0f && srcHeight >= 1f)
                {
                    Bitmap strip = GetOrBuildCachedBitmap(
                        image,
                        (int)Math.Round(srcX),
                        (int)Math.Round(srcY),
                        (int)Math.Round(srcWidth),
                        (int)Math.Round(srcHeight),
                        1,
                        destH);
                    if (strip != null)
                    {
                        ImageAttributes tileAttrs = GetTileFlipAttributes();
                        if (m_deviceSpace)
                        {
                            int x = (int)Math.Round(MapX(destRect.X, destRect.Y));
                            int y = (int)Math.Round(MapY(destRect.X, destRect.Y));
                            graphics.DrawImage(strip, new Rectangle(x, y, destW, destH),
                                0, 0, 1, destH, GraphicsUnit.Pixel, tileAttrs);
                        }
                        else
                        {
                            graphics.DrawImage(strip, destRect, 0, 0, 1, destH, GraphicsUnit.Pixel, tileAttrs);
                        }
                        DebugDrawImageCalls++;
                        return;
                    }
                }

                if (destW > 0 && destH > 0 &&
                    destW <= MaxCachedBitmapDimension && destH <= MaxCachedBitmapDimension &&
                    srcX >= 0f && srcY >= 0f && srcWidth >= 1f && srcHeight >= 1f)
                {
                    Bitmap scaled = GetOrBuildCachedBitmap(
                        image,
                        (int)Math.Round(srcX),
                        (int)Math.Round(srcY),
                        (int)Math.Round(srcWidth),
                        (int)Math.Round(srcHeight),
                        destW,
                        destH);
                    if (scaled != null)
                    {
                        if (m_deviceSpace)
                        {
                            int x = (int)Math.Round(MapX(destRect.X, destRect.Y));
                            int y = (int)Math.Round(MapY(destRect.X, destRect.Y));
                            graphics.DrawImageUnscaled(scaled, x, y);
                        }
                        else
                        {
                            graphics.DrawImage(scaled, destRect, 0, 0, scaled.Width, scaled.Height, GraphicsUnit.Pixel, null);
                        }
                        DebugDrawImageCalls++;
                        return;
                    }
                }
            }

            if (m_deviceSpace)
            {
                float x = MapX(destRect.X, destRect.Y);
                float y = MapY(destRect.X, destRect.Y);
                float w = destRect.Width * m_m11;
                float h = destRect.Height * m_m22;
                if (imageAttrs != null)
                {
                    m_destPointsScratch[0] = new PointF(x, y);
                    m_destPointsScratch[1] = new PointF(x + w, y);
                    m_destPointsScratch[2] = new PointF(x, y + h);
                    graphics.DrawImage(image, m_destPointsScratch,
                        new RectangleF(srcX, srcY, srcWidth, srcHeight), srcUnit, imageAttrs);
                }
                else
                {
                    graphics.DrawImage(image,
                        new RectangleF(x, y, w, h),
                        new RectangleF(srcX, srcY, srcWidth, srcHeight), srcUnit);
                }
                DebugUncachedDraws++;
            }
            else
            {
                graphics.DrawImage(image, destRect, srcX, srcY, srcWidth, srcHeight, srcUnit, imageAttrs);
                DebugUncachedDraws++;
            }
            DebugDrawImageCalls++;
        }

        /// <summary>Diagnostics: how many Graphics.DrawImage calls the current
        /// frame issued and how many of them bypassed the sprite cache (reset by
        /// the hosted benchmark).</summary>
        public static long DebugDrawImageCalls { get; set; }

        public static long DebugUncachedDraws { get; set; }

        // Per-instance 1-slot MRU cache avoids taking ScaledImageCache lock on consecutive
        // draws of the same note art (e.g., dense streams of Basic notes).
        private ScaledImageKey m_lastImageKey;
        private Bitmap m_lastImageBitmap;
        private int m_lastImageCacheGeneration;

        private Bitmap GetOrBuildCachedBitmap(
            Image image,
            int srcX,
            int srcY,
            int srcWidth,
            int srcHeight,
            int destWidth,
            int destHeight)
        {
            int imgW = image.Width;
            int imgH = image.Height;
            if (srcX < 0 || srcY < 0 || srcWidth <= 0 || srcHeight <= 0 ||
                srcX + srcWidth > imgW || srcY + srcHeight > imgH)
            {
                return null;
            }

            var key = new ScaledImageKey(image, srcX, srcY, srcWidth, srcHeight, destWidth, destHeight);
            if (m_lastImageBitmap != null &&
                m_lastImageCacheGeneration == s_scaledImageCacheGeneration &&
                m_lastImageKey.Equals(key))
            {
                return m_lastImageBitmap;
            }

            lock (ScaledImageCache)
            {
                Bitmap cached;
                if (ScaledImageCache.TryGetValue(key, out cached) && cached != null)
                {
                    m_lastImageKey = key;
                    m_lastImageBitmap = cached;
                    m_lastImageCacheGeneration = s_scaledImageCacheGeneration;
                    return cached;
                }

                DebugCacheMisses++;

                if (ScaledImageCache.Count >= MaxScaledImageCacheEntries)
                {
                    s_scaledImageCacheGeneration++;
                    foreach (Bitmap entry in ScaledImageCache.Values)
                    {
                        entry.Dispose();
                    }
                    ScaledImageCache.Clear();
                }

                cached = new Bitmap(destWidth, destHeight, PixelFormat.Format32bppPArgb);
                try
                {
                    using (var g = Graphics.FromImage(cached))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(image, new Rectangle(0, 0, destWidth, destHeight),
                            srcX, srcY, srcWidth, srcHeight, GraphicsUnit.Pixel, GetTileFlipAttributes());
                    }
                }
                catch
                {
                    cached.Dispose();
                    throw;
                }
                ScaledImageCache[key] = cached;
                m_lastImageKey = key;
                m_lastImageBitmap = cached;
                m_lastImageCacheGeneration = s_scaledImageCacheGeneration;
                return cached;
            }
        }

        private struct ScaledImageKey : IEquatable<ScaledImageKey>
        {
            private readonly Image m_image;
            private readonly int m_srcX;
            private readonly int m_srcY;
            private readonly int m_srcWidth;
            private readonly int m_srcHeight;
            private readonly int m_destWidth;
            private readonly int m_destHeight;

            public ScaledImageKey(
                Image image,
                int srcX,
                int srcY,
                int srcWidth,
                int srcHeight,
                int destWidth,
                int destHeight)
            {
                m_image = image;
                m_srcX = srcX;
                m_srcY = srcY;
                m_srcWidth = srcWidth;
                m_srcHeight = srcHeight;
                m_destWidth = destWidth;
                m_destHeight = destHeight;
            }

            public bool Equals(ScaledImageKey other)
            {
                return ReferenceEquals(m_image, other.m_image) &&
                    m_destWidth == other.m_destWidth &&
                    m_destHeight == other.m_destHeight &&
                    m_srcWidth == other.m_srcWidth &&
                    m_srcHeight == other.m_srcHeight &&
                    m_srcX == other.m_srcX &&
                    m_srcY == other.m_srcY;
            }

            public override bool Equals(object obj)
            {
                return obj is ScaledImageKey && Equals((ScaledImageKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = m_image.GetHashCode();
                    h = (h * 397) ^ m_destWidth;
                    h = (h * 397) ^ m_destHeight;
                    h = (h * 397) ^ m_srcWidth;
                    h = (h * 397) ^ m_srcHeight;
                    h = (h * 397) ^ m_srcX;
                    h = (h * 397) ^ m_srcY;
                    return h;
                }
            }
        }

        private static readonly Dictionary<ScaledImageKey, Bitmap> ScaledImageCache =
            new Dictionary<ScaledImageKey, Bitmap>();
        private static volatile int s_scaledImageCacheGeneration = 1;

        /// <summary>Diagnostics: how often the per-zoom sprite cache had to
        /// resample (should stay near zero after the first frames).</summary>
        public static long DebugCacheMisses { get; private set; }

        private const int MaxScaledImageCacheEntries = 256;
        private const int MaxCachedBitmapDimension = 1024;

        public static void ClearCache()
        {
            lock (ScaledImageCache)
            {
                s_scaledImageCacheGeneration++;
                foreach (Bitmap entry in ScaledImageCache.Values)
                {
                    entry?.Dispose();
                }
                ScaledImageCache.Clear();
            }
        }

        public void DrawRotatedImage(Image image, float centerX, float centerY, float width, float height, float angleDegrees)
        {
            var graphics = m_graphics;
            if (graphics == null || image == null || width <= 0f || height <= 0f)
            {
                return;
            }

            float drawCx = centerX;
            float drawCy = centerY;
            float drawW = width;
            float drawH = height;
            if (m_deviceSpace)
            {
                drawCx = MapX(centerX, centerY);
                drawCy = MapY(centerX, centerY);
                drawW = width * Math.Abs(m_m11);
                drawH = height * Math.Abs(m_m22);
            }
            if (drawW < 1f || drawH < 1f)
            {
                return;
            }

            GraphicsState state = graphics.Save();
            try
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.TranslateTransform(drawCx, drawCy);
                if (Math.Abs(angleDegrees) > 0.01f)
                {
                    graphics.RotateTransform(angleDegrees);
                }
                graphics.DrawImage(
                    image,
                    new RectangleF(-drawW * 0.5f, -drawH * 0.5f, drawW, drawH),
                    new RectangleF(0f, 0f, image.Width, image.Height),
                    GraphicsUnit.Pixel);
            }
            finally
            {
                graphics.Restore(state);
            }
        }

        [ThreadStatic]
        private static ImageAttributes t_tileFlipAttributes;

        private readonly PointF[] m_rotatedDestPoints = new PointF[3];

        private static ImageAttributes GetTileFlipAttributes()
        {
            ImageAttributes attrs = t_tileFlipAttributes;
            if (attrs == null)
            {
                attrs = new ImageAttributes();
                attrs.SetWrapMode(WrapMode.TileFlipXY);
                t_tileFlipAttributes = attrs;
            }
            return attrs;
        }

        public void DrawRotatedSegment(Image stripColumn, float ax, float ay, float bx, float by, float thickness)
        {
            var graphics = m_graphics;
            if (graphics == null || stripColumn == null || thickness <= 0f)
            {
                return;
            }

            float sx1 = m_deviceSpace ? MapX(ax, ay) : ax;
            float sy1 = m_deviceSpace ? MapY(ax, ay) : ay;
            float sx2 = m_deviceSpace ? MapX(bx, by) : bx;
            float sy2 = m_deviceSpace ? MapY(bx, by) : by;
            float scaleY = m_deviceSpace ? Math.Abs(m_m22) : 1f;
            float drawH = thickness * scaleY;
            float dx = sx2 - sx1;
            float dy = sy2 - sy1;
            float len = (float)Math.Sqrt((dx * dx) + (dy * dy));
            if (len < 0.5f || drawH < 1f)
            {
                return;
            }

            float angle = (float)(Math.Atan2(dy, dx) * (180.0 / Math.PI));
            GraphicsState state = graphics.Save();
            try
            {
                graphics.InterpolationMode = InterpolationMode.Bilinear;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.TranslateTransform(sx1, sy1);
                if (Math.Abs(angle) > 0.01f)
                {
                    graphics.RotateTransform(angle);
                }
                m_rotatedDestPoints[0] = new PointF(0f, -drawH * 0.5f);
                m_rotatedDestPoints[1] = new PointF(len, -drawH * 0.5f);
                m_rotatedDestPoints[2] = new PointF(0f, drawH * 0.5f);
                graphics.DrawImage(
                    stripColumn,
                    m_rotatedDestPoints,
                    new RectangleF(0f, 0f, stripColumn.Width, stripColumn.Height),
                    GraphicsUnit.Pixel,
                    GetTileFlipAttributes());
            }
            finally
            {
                graphics.Restore(state);
            }
        }

        public void DrawHorizontalBottomLine(Pen pen, int x1, int x2, int bottomY)
        {
            var graphics = m_graphics;
            if (graphics == null || pen == null || x2 <= x1)
            {
                return;
            }
            if (m_deviceSpace)
            {
                int px1 = (int)Math.Round(MapX(x1, bottomY));
                int px2 = (int)Math.Round(MapX(x2, bottomY));
                int py = (int)Math.Round(MapY(x1, bottomY)) - 1;
                if (px2 > px1)
                {
                    graphics.DrawLine(pen, px1, py, px2 - 1, py);
                }
                return;
            }
            graphics.DrawLine(pen, x1, bottomY - 1, x2 - 1, bottomY - 1);
        }

        public void DrawLine(Pen pen, float x1, float y1, float x2, float y2)
        {
            var graphics = m_graphics;
            if (graphics == null || pen == null)
            {
                return;
            }
            if (m_deviceSpace)
            {
                graphics.DrawLine(pen,
                    MapX(x1, y1), MapY(x1, y1),
                    MapX(x2, y2), MapY(x2, y2));
                return;
            }
            graphics.DrawLine(pen, x1, y1, x2, y2);
        }

        public void DrawRectangle(Pen pen, int x, int y, int width, int height)
        {
            var graphics = m_graphics;
            if (graphics == null)
            {
                return;
            }
            if (m_deviceSpace)
            {
                graphics.DrawRectangle(pen,
                    (int)Math.Round(MapX(x, y)),
                    (int)Math.Round(MapY(x, y)),
                    (int)Math.Round(width * m_m11),
                    (int)Math.Round(height * m_m22));
                return;
            }
            graphics.DrawRectangle(pen, x, y, width, height);
        }

        public void DrawRectangle(Pen pen, Rectangle rect)
        {
            DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
        }

        public void FillRectangle(Brush brush, Rectangle rect)
        {
            FillRectangle(brush, rect.X, rect.Y, rect.Width, rect.Height);
        }

        public void FillRectangle(Brush brush, int x, int y, int width, int height)
        {
            var graphics = m_graphics;
            if (graphics == null)
            {
                return;
            }
            if (m_deviceSpace)
            {
                if (width <= 0 || height <= 0)
                {
                    return;
                }
                int px1 = (int)Math.Round(MapX(x, y));
                int py1 = (int)Math.Round(MapY(x, y));
                int px2 = (int)Math.Round(MapX(x + width, y + height));
                int py2 = (int)Math.Round(MapY(x + width, y + height));
                int pw = px2 - px1;
                int ph = py2 - py1;
                if (pw <= 0 && m_m11 > 0f) pw = 1;
                if (ph <= 0 && m_m22 > 0f) ph = 1;
                if (pw > 0 && ph > 0)
                {
                    graphics.FillRectangle(brush, px1, py1, pw, ph);
                }
                return;
            }
            graphics.FillRectangle(brush, x, y, width, height);
        }

        public void DrawString(string s, Font font, Brush brush, float x, float y)
        {
            var graphics = m_graphics;
            if (graphics == null)
            {
                return;
            }
            if (m_deviceSpace)
            {
                graphics.DrawString(s, GetDeviceFont(font), brush, MapX(x, y), MapY(x, y));
                return;
            }
            graphics.DrawString(s, font, brush, x, y);
        }

        /// <summary>
        /// Renders a static label (such as a track-zone caption) into a cached
        /// premultiplied ARGB bitmap keyed by text, font, zoom-scaled size, and color,
        /// avoiding per-frame GDI+ text layout and glyph rasterization at 240 Hz.
        /// </summary>
        public void DrawCachedString(string s, Font font, Brush brush, float x, float y)
        {
            var graphics = m_graphics;
            if (graphics == null || string.IsNullOrEmpty(s) || font == null || brush == null)
            {
                return;
            }
            if (m_deviceSpace && brush is SolidBrush solidBrush)
            {
                Font deviceFont = GetDeviceFont(font);
                int sizeKey = (int)Math.Round(deviceFont.Size * 20f);
                var key = new CachedTextKey(s, font.Name, font.Style, font.Unit, sizeKey, solidBrush.Color.ToArgb());
                Bitmap cached = GetOrCreateCachedTextBitmap(key, s, deviceFont, solidBrush.Color);
                if (cached != null)
                {
                    InterpolationMode prevInterp = graphics.InterpolationMode;
                    graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    graphics.DrawImageUnscaled(cached, (int)Math.Round(MapX(x, y)), (int)Math.Round(MapY(x, y)));
                    graphics.InterpolationMode = prevInterp;
                    return;
                }
            }
            DrawString(s, font, brush, x, y);
        }

        private static Bitmap GetOrCreateCachedTextBitmap(CachedTextKey key, string text, Font deviceFont, Color color)
        {
            lock (CachedTextBitmaps)
            {
                Bitmap cached;
                if (CachedTextBitmaps.TryGetValue(key, out cached))
                {
                    return cached;
                }

                SizeF measured;
                using (var probe = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
                using (var pg = Graphics.FromImage(probe))
                {
                    pg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    measured = pg.MeasureString(text, deviceFont);
                }

                int w = Math.Max(1, (int)Math.Ceiling(measured.Width) + 2);
                int h = Math.Max(1, (int)Math.Ceiling(measured.Height) + 2);
                if (w > 1024 || h > 256)
                {
                    return null;
                }

                if (CachedTextBitmaps.Count >= MaxCachedTextBitmapEntries)
                {
                    foreach (Bitmap entry in CachedTextBitmaps.Values)
                    {
                        entry.Dispose();
                    }
                    CachedTextBitmaps.Clear();
                }

                var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (var bg = Graphics.FromImage(bmp))
                using (var br = new SolidBrush(color))
                {
                    bg.Clear(Color.Transparent);
                    bg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    bg.DrawString(text, deviceFont, br, 0f, 0f);
                }

                CachedTextBitmaps[key] = bmp;
                return bmp;
            }
        }

        public void DrawString(string s, Font font, Brush brush, float x, float y, StringFormat format)
        {
            var graphics = m_graphics;
            if (graphics == null)
            {
                return;
            }
            if (m_deviceSpace)
            {
                graphics.DrawString(s, GetDeviceFont(font), brush, MapX(x, y), MapY(x, y), format);
                return;
            }
            graphics.DrawString(s, font, brush, x, y, format);
        }

        /// <summary>
        /// A world transform scales glyphs; device-space drawing does not. Text
        /// drawn by the event themes keeps its on-screen size by pre-scaling the
        /// font through this cache (keyed by zoom, so playback keeps hitting one
        /// entry per font).
        /// </summary>
        private Font GetDeviceFont(Font font)
        {
            float size = font.Size * Math.Abs(m_m11);
            if (size <= 0f)
            {
                return font;
            }

            var key = new ScaledFontKey(font.Name, font.Style, font.Unit, (int)Math.Round(size * 20f));
            lock (ScaledFontCache)
            {
                Font cached;
                if (ScaledFontCache.TryGetValue(key, out cached))
                {
                    return cached;
                }

                if (ScaledFontCache.Count >= MaxScaledFontCacheEntries)
                {
                    foreach (Font entry in ScaledFontCache.Values)
                    {
                        entry.Dispose();
                    }
                    ScaledFontCache.Clear();
                }

                cached = new Font(font.Name, size, font.Style, font.Unit);
                ScaledFontCache[key] = cached;
                return cached;
            }
        }

        private struct ScaledFontKey : IEquatable<ScaledFontKey>
        {
            private readonly string m_name;
            private readonly FontStyle m_style;
            private readonly GraphicsUnit m_unit;
            private readonly int m_size;

            public ScaledFontKey(string name, FontStyle style, GraphicsUnit unit, int size)
            {
                m_name = name;
                m_style = style;
                m_unit = unit;
                m_size = size;
            }

            public bool Equals(ScaledFontKey other)
            {
                return m_name == other.m_name && m_style == other.m_style &&
                    m_unit == other.m_unit && m_size == other.m_size;
            }

            public override bool Equals(object obj)
            {
                return obj is ScaledFontKey && Equals((ScaledFontKey)obj);
            }

            public override int GetHashCode()
            {
                return (m_name != null ? m_name.GetHashCode() : 0) ^ ((int)m_style * 397) ^ ((int)m_unit * 31) ^ m_size;
            }
        }

        private static readonly Dictionary<ScaledFontKey, Font> ScaledFontCache =
            new Dictionary<ScaledFontKey, Font>();

        private const int MaxScaledFontCacheEntries = 128;

        private struct CachedTextKey : IEquatable<CachedTextKey>
        {
            private readonly string m_text;
            private readonly string m_name;
            private readonly FontStyle m_style;
            private readonly GraphicsUnit m_unit;
            private readonly int m_size;
            private readonly int m_colorArgb;

            public CachedTextKey(string text, string name, FontStyle style, GraphicsUnit unit, int size, int colorArgb)
            {
                m_text = text;
                m_name = name;
                m_style = style;
                m_unit = unit;
                m_size = size;
                m_colorArgb = colorArgb;
            }

            public bool Equals(CachedTextKey other)
            {
                return m_size == other.m_size &&
                    m_colorArgb == other.m_colorArgb &&
                    m_style == other.m_style &&
                    m_unit == other.m_unit &&
                    m_text == other.m_text &&
                    m_name == other.m_name;
            }

            public override bool Equals(object obj)
            {
                return obj is CachedTextKey && Equals((CachedTextKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = m_text != null ? m_text.GetHashCode() : 0;
                    h = (h * 397) ^ (m_name != null ? m_name.GetHashCode() : 0);
                    h = (h * 397) ^ ((int)m_style * 31);
                    h = (h * 397) ^ ((int)m_unit * 17);
                    h = (h * 397) ^ m_size;
                    h = (h * 397) ^ m_colorArgb;
                    return h;
                }
            }
        }

        private static readonly Dictionary<CachedTextKey, Bitmap> CachedTextBitmaps =
            new Dictionary<CachedTextKey, Bitmap>();

        private const int MaxCachedTextBitmapEntries = 128;
    }
}
