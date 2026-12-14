using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using WeifenLuo.WinFormsUI.Docking;

namespace DJMaxEditor.UI
{
    /// <summary>
    /// Shared visual language for the editor shell.  The timeline keeps its own
    /// renderer; this class makes the surrounding WinForms chrome feel like the
    /// same chart-authoring workstation.
    /// </summary>
    public static class StudioTheme
    {
        private static readonly ConditionalWeakTable<Control, object> NativeDarkHooks =
            new ConditionalWeakTable<Control, object>();
        private static readonly ConditionalWeakTable<ToolStripItem, BoundIconBox> BoundIcons =
            new ConditionalWeakTable<ToolStripItem, BoundIconBox>();

        private sealed class BoundIconBox
        {
            public StudioMenuIcon Icon;
        }

        private struct MenuIconCacheKey : IEquatable<MenuIconCacheKey>
        {
            public readonly StudioMenuIcon Icon;
            public readonly int Width;
            public readonly int Height;
            public readonly bool Enabled;

            public MenuIconCacheKey(StudioMenuIcon icon, int width, int height, bool enabled)
            {
                Icon = icon;
                Width = width;
                Height = height;
                Enabled = enabled;
            }

            public bool Equals(MenuIconCacheKey other)
            {
                return Icon == other.Icon &&
                    Width == other.Width &&
                    Height == other.Height &&
                    Enabled == other.Enabled;
            }

            public override bool Equals(object obj)
            {
                return obj is MenuIconCacheKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = (int)Icon;
                    hash = (hash * 397) ^ Width;
                    hash = (hash * 397) ^ Height;
                    hash = (hash * 397) ^ (Enabled ? 1 : 0);
                    return hash;
                }
            }
        }

        private static readonly object MenuIconCacheLock = new object();
        private static readonly Dictionary<MenuIconCacheKey, Bitmap> MenuIconBitmapCache =
            new Dictionary<MenuIconCacheKey, Bitmap>();
        private const int MaxCachedMenuIconBitmaps = 256;

        internal static Bitmap GetCachedMenuIconBitmap(StudioMenuIcon icon, int width, int height, bool enabled)
        {
            if (width <= 0 || height <= 0)
            {
                return null;
            }
            var key = new MenuIconCacheKey(icon, width, height, enabled);
            lock (MenuIconCacheLock)
            {
                Bitmap cached;
                if (MenuIconBitmapCache.TryGetValue(key, out cached))
                {
                    return cached;
                }
                if (MenuIconBitmapCache.Count >= MaxCachedMenuIconBitmaps)
                {
                    return null;
                }
                var bitmap = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                bitmap.MakeTransparent();
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    DrawMenuIcon(g, icon, new Rectangle(0, 0, width, height), enabled);
                }
                MenuIconBitmapCache[key] = bitmap;
                return bitmap;
            }
        }

        public static void BindMenuIcon(ToolStripItem item, StudioMenuIcon icon)
        {
            if (item == null)
            {
                return;
            }
            BoundIconBox box;
            if (BoundIcons.TryGetValue(item, out box))
            {
                box.Icon = icon;
            }
            else
            {
                BoundIcons.Add(item, new BoundIconBox { Icon = icon });
            }
        }

        internal static bool TryGetBoundMenuIcon(ToolStripItem item, out StudioMenuIcon icon)
        {
            BoundIconBox box;
            if (item != null && BoundIcons.TryGetValue(item, out box))
            {
                icon = box.Icon;
                return true;
            }
            icon = default(StudioMenuIcon);
            return false;
        }

        public static int GetControlDpi(Control control)
        {
            try
            {
                if (control != null && !control.IsDisposed && control.IsHandleCreated)
                {
                    int deviceDpi = control.DeviceDpi;
                    if (deviceDpi >= 72)
                    {
                        return deviceDpi;
                    }
                }

                // Query screen DPI directly via Win32 DC without forcing WinForms handle creation.
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                {
                    IntPtr hdc = GetDC(IntPtr.Zero);
                    if (hdc != IntPtr.Zero)
                    {
                        try
                        {
                            int dpiX = GetDeviceCaps(hdc, LOGPIXELSX);
                            if (dpiX >= 72)
                            {
                                return dpiX;
                            }
                        }
                        finally
                        {
                            ReleaseDC(IntPtr.Zero, hdc);
                        }
                    }
                }
            }
            catch
            {
            }
            return StudioDesignSystem.BaseDpi;
        }

        public static readonly Color ConsoleBlack = StudioDesignSystem.Void;
        public static readonly Color PanelGraphite = StudioDesignSystem.Deck;
        public static readonly Color RaisedSlate = StudioDesignSystem.Lift;
        public static readonly Color HoverSlate = StudioDesignSystem.Hover;
        public static readonly Color Border = StudioDesignSystem.Border;
        public static readonly Color TimingCyan = StudioDesignSystem.PulseCyan;
        public static readonly Color SelectionViolet = StudioDesignSystem.BeatViolet;
        public static readonly Color SignalAmber = StudioDesignSystem.SignalAmber;
        public static readonly Color FaultRed = StudioDesignSystem.FaultRed;
        public static readonly Color PrimaryText = StudioDesignSystem.Frost;
        public static readonly Color MutedText = StudioDesignSystem.Muted;
        public static readonly Color DeepSelection = StudioDesignSystem.Selected;

        public static Font BodyFont(float size = 9f)
        {
            return StudioDesignSystem.BodyFont(size);
        }

        public static Font StrongFont(float size = 9f)
        {
            return StudioDesignSystem.BodyFont(size, FontStyle.Bold);
        }

        public static Font MonoFont(float size = 9f)
        {
            return StudioDesignSystem.UtilityFont(size);
        }

        public static void ApplyMainShell(
            Form form,
            MenuStrip menu,
            ToolStrip commandBar,
            DockPanel dockPanel)
        {
            form.BackColor = ConsoleBlack;
            form.ForeColor = PrimaryText;
            form.Font = BodyFont();
            form.MinimumSize = new Size(1040, 680);

            int dpi = GetControlDpi(form);
            int menuIconPx = StudioDesignSystem.Scale(16, dpi);
            int commandIconPx = StudioDesignSystem.Scale(18, dpi);

            menu.AutoSize = false;
            menu.Height = StudioDesignSystem.Scale(32, dpi);
            menu.Padding = new Padding(8, 4, 8, 3);
            menu.ImageScalingSize = new Size(menuIconPx, menuIconPx);
            ApplyToolStrip(menu, false);

            commandBar.AutoSize = false;
            commandBar.Height = StudioDesignSystem.Scale(44, dpi);
            commandBar.Padding = new Padding(9, 5, 9, 5);
            commandBar.GripStyle = ToolStripGripStyle.Hidden;
            commandBar.ImageScalingSize = new Size(commandIconPx, commandIconPx);
            ApplyToolStrip(commandBar, true);

            dockPanel.DockBackColor = ConsoleBlack;
            dockPanel.BackColor = ConsoleBlack;
            dockPanel.Skin = CreateDockSkin();

            TryApplyDarkTitleBar(form);
            ApplyNativeDarkMode(form);
        }

        public static void ApplyToolStrip(ToolStrip strip, bool accentBottom)
        {
            strip.BackColor = PanelGraphite;
            strip.ForeColor = PrimaryText;
            strip.Font = BodyFont();
            strip.RenderMode = ToolStripRenderMode.Professional;
            strip.Renderer = new StudioToolStripRenderer(accentBottom);

            foreach (ToolStripItem item in strip.Items)
            {
                StyleToolStripItem(item);
            }
        }

        public static void ApplyToForm(Form form)
        {
            form.BackColor = PanelGraphite;
            form.ForeColor = PrimaryText;
            form.Font = BodyFont();
            TryApplyDarkTitleBar(form);
            ApplyToControlTree(form);
            ApplyNativeDarkMode(form);
        }

        public static void ApplyToControlTree(Control root)
        {
            foreach (Control control in root.Controls)
            {
                if (control is Controls.VerticalEditor.VerticalChartSurface)
                {
                    ((Controls.VerticalEditor.VerticalChartSurface)control).ApplyTheme();
                    continue;
                }
                if (control is DataGridView)
                {
                    ApplyDataGrid((DataGridView)control);
                }
                else if (control is PropertyGrid)
                {
                    ApplyPropertyGrid((PropertyGrid)control);
                }
                else if (control is RichTextBox)
                {
                    var richText = (RichTextBox)control;
                    richText.BackColor = ConsoleBlack;
                    richText.ForeColor = PrimaryText;
                    richText.Font = MonoFont(8.5f);
                    richText.BorderStyle = BorderStyle.None;
                }
                else if (control is StatusStrip)
                {
                    ApplyToolStrip((StatusStrip)control, false);
                }
                else if (control is ToolStrip)
                {
                    ApplyToolStrip((ToolStrip)control, false);
                }
                else
                {
                    control.BackColor = PanelGraphite;
                    control.ForeColor = PrimaryText;
                }

                ApplyToControlTree(control);
            }
        }

        public static void ApplyDataGrid(DataGridView grid)
        {
            grid.EnableHeadersVisualStyles = false;
            grid.BackgroundColor = ConsoleBlack;
            grid.GridColor = Border;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.RowHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.Font = BodyFont(8.5f);
            grid.RowTemplate.Height = Math.Max(grid.RowTemplate.Height, 30);

            grid.DefaultCellStyle.BackColor = PanelGraphite;
            grid.DefaultCellStyle.ForeColor = PrimaryText;
            grid.DefaultCellStyle.SelectionBackColor = DeepSelection;
            grid.DefaultCellStyle.SelectionForeColor = Color.White;
            grid.DefaultCellStyle.Padding = new Padding(6, 2, 6, 2);

            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(20, 26, 35);
            grid.AlternatingRowsDefaultCellStyle.ForeColor = PrimaryText;
            grid.AlternatingRowsDefaultCellStyle.SelectionBackColor = DeepSelection;
            grid.AlternatingRowsDefaultCellStyle.SelectionForeColor = Color.White;

            grid.ColumnHeadersDefaultCellStyle.BackColor = RaisedSlate;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = MutedText;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = RaisedSlate;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = PrimaryText;
            grid.ColumnHeadersDefaultCellStyle.Font = StrongFont(8f);

            grid.RowHeadersDefaultCellStyle.BackColor = PanelGraphite;
            grid.RowHeadersDefaultCellStyle.ForeColor = MutedText;

            if (grid.ContextMenuStrip != null)
            {
                ApplyToolStrip(grid.ContextMenuStrip, false);
            }
        }

        public static void ApplyPropertyGrid(PropertyGrid grid)
        {
            grid.BackColor = PanelGraphite;
            grid.ViewBackColor = PanelGraphite;
            grid.ViewForeColor = PrimaryText;
            grid.ViewBorderColor = Border;
            grid.LineColor = Border;
            grid.CategoryForeColor = TimingCyan;
            grid.CategorySplitterColor = Border;
            grid.CommandsBackColor = ConsoleBlack;
            grid.CommandsForeColor = PrimaryText;
            grid.CommandsBorderColor = Border;
            grid.HelpBackColor = ConsoleBlack;
            grid.HelpForeColor = MutedText;
            grid.HelpBorderColor = Border;
            grid.SelectedItemWithFocusBackColor = DeepSelection;
            grid.SelectedItemWithFocusForeColor = Color.White;
            grid.Font = BodyFont(8.5f);
        }

        public static DockPanelSkin CreateDockSkin()
        {
            var skin = new DockPanelSkin();

            var autoHide = new AutoHideStripSkin();
            autoHide.DockStripGradient = SolidDockGradient(ConsoleBlack);
            autoHide.TabGradient = SolidTabGradient(PanelGraphite, MutedText);
            autoHide.TextFont = BodyFont(8.5f);
            skin.AutoHideStripSkin = autoHide;

            var pane = new DockPaneStripSkin();
            pane.TextFont = BodyFont(8.5f);

            var documents = new DockPaneStripGradient();
            documents.DockStripGradient = SolidDockGradient(ConsoleBlack);
            documents.ActiveTabGradient = SolidTabGradient(RaisedSlate, PrimaryText);
            documents.InactiveTabGradient = SolidTabGradient(PanelGraphite, MutedText);
            pane.DocumentGradient = documents;

            var tools = new DockPaneStripToolWindowGradient();
            tools.DockStripGradient = SolidDockGradient(ConsoleBlack);
            tools.ActiveCaptionGradient = SolidTabGradient(RaisedSlate, TimingCyan);
            tools.InactiveCaptionGradient = SolidTabGradient(PanelGraphite, MutedText);
            tools.ActiveTabGradient = SolidTabGradient(RaisedSlate, PrimaryText);
            tools.InactiveTabGradient = SolidTabGradient(PanelGraphite, MutedText);
            pane.ToolWindowGradient = tools;

            skin.DockPaneStripSkin = pane;
            return skin;
        }

        public static Bitmap CreatePlayIcon(Color color)
        {
            var bitmap = NewIconBitmap();
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (Brush brush = new SolidBrush(color))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillPolygon(brush, new[]
                {
                    new PointF(6f, 3.5f),
                    new PointF(15f, 9f),
                    new PointF(6f, 14.5f)
                });
            }
            return bitmap;
        }

        public static Bitmap CreateStopIcon(Color color)
        {
            var bitmap = NewIconBitmap();
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (Brush brush = new SolidBrush(color))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillRectangle(brush, 5, 5, 9, 9);
            }
            return bitmap;
        }

        public static Bitmap CreatePauseIcon(Color color)
        {
            var bitmap = NewIconBitmap();
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (Brush brush = new SolidBrush(color))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillRectangle(brush, 5, 4, 3, 10);
                graphics.FillRectangle(brush, 11, 4, 3, 10);
            }
            return bitmap;
        }

        public static Bitmap CreateMenuIcon(StudioMenuIcon icon, int size = 16)
        {
            int px = Math.Max(12, size);
            var bitmap = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            bitmap.MakeTransparent();
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                DrawMenuIcon(g, icon, new Rectangle(0, 0, px, px), true);
            }
            return bitmap;
        }

        public static void DrawMenuIcon(Graphics g, StudioMenuIcon icon, Rectangle bounds, bool enabled = true)
        {
            if (g == null || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }

            GraphicsState saved = g.Save();
            try
            {
                int avail = Math.Min(bounds.Width, bounds.Height);
                bool native16 = avail >= 16 && avail <= 18;
                float scale = native16 ? 1f : (avail / 16f);
                int drawSpan = native16 ? 16 : avail;
                float ox = bounds.X + (bounds.Width - drawSpan) / 2f;
                float oy = bounds.Y + (bounds.Height - drawSpan) / 2f;

                Color primary = enabled ? PrimaryText : StudioDesignSystem.Disabled;
                Color secondary = enabled ? StudioDesignSystem.Silver : StudioDesignSystem.Disabled;
                Color accent = enabled ? TimingCyan : StudioDesignSystem.Disabled;
                Color tint = enabled
                    ? StudioDesignSystem.WithAlpha(TimingCyan, 52)
                    : StudioDesignSystem.WithAlpha(StudioDesignSystem.Disabled, 32);

                float sharpWidth = native16 ? 1f : (scale >= 1.85f ? (float)Math.Round(scale, MidpointRounding.AwayFromZero) : Math.Max(1f, scale * 0.9f));
                float smoothWidth = native16 ? 1.35f : Math.Max(1.25f, 1.35f * scale);

                // Helpers for exact pixel-aligned orthogonal strokes vs smooth anti-aliased strokes
                Action<Pen, float, float, float, float> sharpLine = (p, x1, y1, x2, y2) =>
                {
                    g.SmoothingMode = SmoothingMode.None;
                    g.PixelOffsetMode = PixelOffsetMode.None;
                    int sx1 = (int)Math.Round(ox + x1 * scale, MidpointRounding.AwayFromZero);
                    int sy1 = (int)Math.Round(oy + y1 * scale, MidpointRounding.AwayFromZero);
                    int sx2 = (int)Math.Round(ox + x2 * scale, MidpointRounding.AwayFromZero);
                    int sy2 = (int)Math.Round(oy + y2 * scale, MidpointRounding.AwayFromZero);
                    g.DrawLine(p, sx1, sy1, sx2, sy2);
                };
                Action<Pen, float, float, float, float> sharpRect = (p, x, y, w, h) =>
                {
                    g.SmoothingMode = SmoothingMode.None;
                    g.PixelOffsetMode = PixelOffsetMode.None;
                    int sx = (int)Math.Round(ox + x * scale, MidpointRounding.AwayFromZero);
                    int sy = (int)Math.Round(oy + y * scale, MidpointRounding.AwayFromZero);
                    int sw = Math.Max(1, (int)Math.Round(w * scale, MidpointRounding.AwayFromZero));
                    int sh = Math.Max(1, (int)Math.Round(h * scale, MidpointRounding.AwayFromZero));
                    g.DrawRectangle(p, sx, sy, sw, sh);
                };
                Action<Brush, float, float, float, float> sharpFillRect = (b, x, y, w, h) =>
                {
                    g.SmoothingMode = SmoothingMode.None;
                    g.PixelOffsetMode = PixelOffsetMode.None;
                    int sx = (int)Math.Round(ox + x * scale, MidpointRounding.AwayFromZero);
                    int sy = (int)Math.Round(oy + y * scale, MidpointRounding.AwayFromZero);
                    int sw = Math.Max(1, (int)Math.Round(w * scale, MidpointRounding.AwayFromZero));
                    int sh = Math.Max(1, (int)Math.Round(h * scale, MidpointRounding.AwayFromZero));
                    g.FillRectangle(b, sx, sy, sw, sh);
                };
                Func<float, float, PointF> pt = (x, y) => new PointF(ox + x * scale, oy + y * scale);

                using (var sharpPen = new Pen(primary, sharpWidth))
                using (var sharpMuted = new Pen(secondary, sharpWidth))
                using (var sharpAccent = new Pen(accent, sharpWidth))
                using (var smoothPen = new Pen(primary, smoothWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var smoothMuted = new Pen(secondary, Math.Max(1f, smoothWidth * 0.9f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var smoothAccent = new Pen(accent, smoothWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var frostBrush = new SolidBrush(primary))
                using (var cyanBrush = new SolidBrush(accent))
                using (var tintBrush = new SolidBrush(tint))
                {
                    switch (icon)
                    {
                        // ---- File ----
                        case StudioMenuIcon.Open:
                            sharpLine(sharpPen, 1, 3, 6, 3);
                            sharpLine(sharpPen, 8, 5, 14, 5);
                            sharpLine(sharpPen, 14, 5, 14, 13);
                            sharpLine(sharpPen, 1, 13, 14, 13);
                            sharpLine(sharpPen, 1, 3, 1, 13);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLine(smoothPen, pt(6.2f, 3.3f), pt(8f, 5.2f));
                            break;

                        case StudioMenuIcon.Save:
                            sharpRect(sharpPen, 2, 2, 11, 11);
                            sharpRect(sharpMuted, 4, 2, 6, 4);
                            sharpRect(sharpAccent, 4, 9, 7, 4);
                            break;

                        case StudioMenuIcon.SaveAs:
                            sharpLine(sharpPen, 2, 2, 12, 2);
                            sharpLine(sharpPen, 2, 2, 2, 13);
                            sharpLine(sharpPen, 2, 13, 8, 13);
                            sharpLine(sharpPen, 12, 2, 12, 8);
                            sharpRect(sharpMuted, 4, 2, 5, 4);
                            sharpLine(sharpAccent, 10, 12, 14, 12);
                            sharpLine(sharpAccent, 12, 10, 12, 14);
                            break;

                        case StudioMenuIcon.Exit:
                            sharpLine(sharpPen, 2, 2, 8, 2);
                            sharpLine(sharpPen, 2, 2, 2, 13);
                            sharpLine(sharpPen, 2, 13, 8, 13);
                            sharpLine(sharpAccent, 6, 8, 13, 8);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLines(smoothAccent, new[] { pt(10.8f, 5.2f), pt(13.8f, 8f), pt(10.8f, 10.8f) });
                            break;

                        // ---- Edit ----
                        case StudioMenuIcon.Undo:
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawArc(smoothPen, ox + 3.5f * scale, oy + 5.8f * scale, 9f * scale, 7f * scale, 250, 175);
                            g.DrawLines(smoothPen, new[] { pt(5.8f, 3.2f), pt(2.6f, 6.2f), pt(5.8f, 9.2f) });
                            break;

                        case StudioMenuIcon.Redo:
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawArc(smoothPen, ox + 3.5f * scale, oy + 5.8f * scale, 9f * scale, 7f * scale, 115, 175);
                            g.DrawLines(smoothPen, new[] { pt(10.2f, 3.2f), pt(13.4f, 6.2f), pt(10.2f, 9.2f) });
                            break;

                        case StudioMenuIcon.Find:
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawEllipse(smoothPen, ox + 2.2f * scale, oy + 2.2f * scale, 8.2f * scale, 8.2f * scale);
                            g.DrawLine(smoothAccent, pt(9.4f, 9.4f), pt(13.6f, 13.6f));
                            break;

                        // ---- Select ----
                        case StudioMenuIcon.SelectAll:
                            // Crisp dashed marquee frame on integer pixels
                            sharpLine(sharpMuted, 1, 1, 3, 1);
                            sharpLine(sharpMuted, 6, 1, 9, 1);
                            sharpLine(sharpMuted, 12, 1, 14, 1);
                            sharpLine(sharpMuted, 1, 14, 3, 14);
                            sharpLine(sharpMuted, 6, 14, 9, 14);
                            sharpLine(sharpMuted, 12, 14, 14, 14);
                            sharpLine(sharpMuted, 1, 1, 1, 3);
                            sharpLine(sharpMuted, 1, 6, 1, 9);
                            sharpLine(sharpMuted, 1, 12, 1, 14);
                            sharpLine(sharpMuted, 14, 1, 14, 3);
                            sharpLine(sharpMuted, 14, 6, 14, 9);
                            sharpLine(sharpMuted, 14, 12, 14, 14);
                            sharpFillRect(tintBrush, 5, 5, 6, 6);
                            sharpRect(sharpAccent, 5, 5, 5, 5);
                            break;

                        case StudioMenuIcon.Deselect:
                            sharpLine(sharpMuted, 1, 1, 4, 1);
                            sharpLine(sharpMuted, 7, 1, 10, 1);
                            sharpLine(sharpMuted, 1, 1, 1, 4);
                            sharpLine(sharpMuted, 1, 7, 1, 10);
                            sharpLine(sharpMuted, 1, 10, 4, 10);
                            sharpLine(sharpMuted, 10, 1, 10, 4);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLine(smoothAccent, pt(9.2f, 9.2f), pt(13.8f, 13.8f));
                            g.DrawLine(smoothAccent, pt(13.8f, 9.2f), pt(9.2f, 13.8f));
                            break;

                        case StudioMenuIcon.Inverse:
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.FillPolygon(tintBrush, new[] { pt(2.5f, 2.5f), pt(13.5f, 2.5f), pt(2.5f, 13.5f) });
                            sharpRect(sharpPen, 2, 2, 11, 11);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLine(smoothAccent, pt(13f, 2.5f), pt(2.5f, 13f));
                            break;

                        case StudioMenuIcon.Filter:
                            sharpLine(sharpPen, 2, 3, 13, 3);
                            sharpLine(sharpPen, 6, 8, 6, 13);
                            sharpLine(sharpPen, 9, 8, 9, 12);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLine(smoothPen, pt(2.3f, 3.3f), pt(6.2f, 8f));
                            g.DrawLine(smoothPen, pt(13.2f, 3.3f), pt(9.3f, 8f));
                            g.DrawLine(smoothPen, pt(6.2f, 13f), pt(9.3f, 12f));
                            break;

                        case StudioMenuIcon.FilterVolume:
                            sharpLine(sharpPen, 2, 6, 5, 6);
                            sharpLine(sharpPen, 2, 6, 2, 10);
                            sharpLine(sharpPen, 2, 10, 5, 10);
                            sharpLine(sharpPen, 8, 3, 8, 13);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLine(smoothPen, pt(5f, 6f), pt(8.2f, 3.2f));
                            g.DrawLine(smoothPen, pt(5f, 10f), pt(8.2f, 12.8f));
                            g.DrawArc(smoothAccent, ox + 8.5f * scale, oy + 5.2f * scale, 3.6f * scale, 5.6f * scale, -55, 110);
                            g.DrawArc(smoothAccent, ox + 10.5f * scale, oy + 3.2f * scale, 4f * scale, 9.6f * scale, -55, 110);
                            break;

                        case StudioMenuIcon.FilterTempo:
                            sharpLine(sharpPen, 2, 13, 13, 13);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLines(smoothPen, new[] { pt(2.5f, 13f), pt(8f, 2.2f), pt(13.5f, 13f) });
                            g.DrawLine(smoothAccent, pt(8f, 12.4f), pt(12.6f, 4.6f));
                            g.FillEllipse(cyanBrush, ox + 10.2f * scale, oy + 5.2f * scale, 2.6f * scale, 2.6f * scale);
                            break;

                        case StudioMenuIcon.FilterBeat:
                            sharpLine(sharpAccent, 1, 8, 4, 8);
                            sharpLine(sharpAccent, 12, 8, 14, 8);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLines(smoothAccent, new[]
                            {
                                pt(4f, 8f),
                                pt(6f, 2.8f),
                                pt(8.5f, 13.2f),
                                pt(10.6f, 5.8f),
                                pt(12f, 8f)
                            });
                            break;

                        case StudioMenuIcon.FilterVideo:
                            sharpRect(sharpPen, 1, 3, 13, 10);
                            sharpLine(sharpMuted, 1, 6, 14, 6);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawPolygon(smoothAccent, new[] { pt(6.5f, 7.6f), pt(10.8f, 9.6f), pt(6.5f, 11.6f) });
                            break;

                        // ---- Options ----
                        case StudioMenuIcon.FollowScroll:
                            sharpLine(sharpAccent, 3, 2, 3, 13);
                            sharpLine(sharpPen, 6, 8, 13, 8);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLines(smoothPen, new[] { pt(10.2f, 5f), pt(13.4f, 8f), pt(10.2f, 11f) });
                            break;

                        case StudioMenuIcon.Language:
                            sharpLine(sharpMuted, 2, 8, 13, 8);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawEllipse(smoothPen, ox + 2f * scale, oy + 2f * scale, 11.8f * scale, 11.8f * scale);
                            g.DrawEllipse(smoothAccent, ox + 5.3f * scale, oy + 2f * scale, 5.2f * scale, 11.8f * scale);
                            break;

                        case StudioMenuIcon.LangEn:
                            sharpRect(sharpMuted, 1, 3, 13, 10);
                            // Pixel-crisp "E"
                            sharpLine(sharpPen, 3, 5, 3, 10);
                            sharpLine(sharpPen, 3, 5, 6, 5);
                            sharpLine(sharpPen, 3, 8, 5, 8);
                            sharpLine(sharpPen, 3, 10, 6, 10);
                            // Pixel-crisp "N"
                            sharpLine(sharpPen, 9, 5, 9, 10);
                            sharpLine(sharpPen, 12, 5, 12, 10);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLine(smoothPen, pt(9.3f, 5.4f), pt(12.1f, 10.2f));
                            break;

                        case StudioMenuIcon.LangZh:
                            sharpRect(sharpMuted, 1, 3, 13, 10);
                            // Symmetrical pixel-crisp "中"
                            sharpRect(sharpPen, 4, 6, 7, 4);
                            sharpLine(sharpPen, 7.5f, 4, 7.5f, 11);
                            break;

                        // ---- Controls ----
                        case StudioMenuIcon.PlayPause:
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.FillPolygon(tintBrush, new[] { pt(4.2f, 2.8f), pt(13f, 8f), pt(4.2f, 13.2f) });
                            g.DrawPolygon(smoothAccent, new[] { pt(4.2f, 2.8f), pt(13f, 8f), pt(4.2f, 13.2f) });
                            break;

                        case StudioMenuIcon.Pause:
                            sharpFillRect(tintBrush, 3, 3, 4, 10);
                            sharpFillRect(tintBrush, 9, 3, 4, 10);
                            sharpRect(sharpAccent, 3, 3, 3, 9);
                            sharpRect(sharpAccent, 9, 3, 3, 9);
                            break;

                        case StudioMenuIcon.Stop:
                            sharpRect(sharpPen, 3, 3, 9, 9);
                            break;

                        // ---- Views & Row 2 Toolbar ----
                        case StudioMenuIcon.ResetZoom:
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawEllipse(smoothPen, ox + 2.2f * scale, oy + 2.2f * scale, 8.2f * scale, 8.2f * scale);
                            g.DrawLine(smoothPen, pt(9.4f, 9.4f), pt(13.6f, 13.6f));
                            sharpLine(sharpAccent, 6, 4, 6, 8);
                            break;

                        case StudioMenuIcon.SplitHorizontal:
                            sharpFillRect(tintBrush, 3, 3, 10, 5);
                            sharpRect(sharpPen, 2, 2, 11, 11);
                            sharpLine(sharpAccent, 2, 8, 13, 8);
                            break;

                        case StudioMenuIcon.DualView:
                            sharpFillRect(tintBrush, 3, 3, 5, 10);
                            sharpRect(sharpPen, 2, 2, 11, 11);
                            sharpLine(sharpAccent, 8, 2, 8, 13);
                            break;

                        case StudioMenuIcon.Quantize:
                            sharpLine(sharpMuted, 1, 12, 14, 12);
                            sharpLine(sharpAccent, 2, 3, 2, 12);
                            sharpLine(sharpPen, 6, 6, 6, 12);
                            sharpLine(sharpAccent, 10, 4, 10, 12);
                            sharpLine(sharpPen, 13, 6, 13, 12);
                            break;

                        case StudioMenuIcon.SkinTheme:
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.FillPolygon(tintBrush, new[] { pt(8f, 2.2f), pt(13.6f, 6f), pt(8f, 9.8f), pt(2.4f, 6f) });
                            g.DrawPolygon(smoothPen, new[] { pt(8f, 2.2f), pt(13.6f, 6f), pt(8f, 9.8f), pt(2.4f, 6f) });
                            g.DrawLines(smoothAccent, new[] { pt(2.8f, 9.6f), pt(8f, 13.2f), pt(13.2f, 9.6f) });
                            break;

                        case StudioMenuIcon.LaneGuide:
                            sharpRect(sharpPen, 2, 2, 11, 11);
                            sharpLine(sharpMuted, 5, 2, 5, 13);
                            sharpLine(sharpMuted, 9, 2, 9, 13);
                            sharpLine(sharpAccent, 2, 10, 13, 10);
                            break;

                        case StudioMenuIcon.DisplayMode:
                            sharpRect(sharpPen, 1, 3, 13, 10);
                            sharpLine(sharpAccent, 5, 6, 10, 6);
                            sharpLine(sharpAccent, 7.5f, 6, 7.5f, 10);
                            break;

                        // ---- Window ----
                        case StudioMenuIcon.Properties:
                            sharpLine(sharpMuted, 2, 4, 13, 4);
                            sharpLine(sharpMuted, 2, 8, 13, 8);
                            sharpLine(sharpMuted, 2, 12, 13, 12);
                            sharpFillRect(cyanBrush, 4, 3, 3, 3);
                            sharpFillRect(frostBrush, 9, 7, 3, 3);
                            sharpFillRect(cyanBrush, 6, 11, 3, 3);
                            break;

                        case StudioMenuIcon.OutputLog:
                            sharpRect(sharpPen, 1, 3, 13, 10);
                            sharpLine(sharpPen, 8, 10, 12, 10);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLines(smoothAccent, new[] { pt(4.2f, 6f), pt(6.6f, 8f), pt(4.2f, 10f) });
                            break;

                        case StudioMenuIcon.NotesPalette:
                            sharpLine(sharpPen, 6, 3, 6, 11);
                            sharpLine(sharpPen, 12, 2, 12, 10);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawLine(smoothAccent, pt(6.2f, 3.2f), pt(12.2f, 2.2f));
                            g.DrawEllipse(smoothPen, ox + 2.6f * scale, oy + 9.4f * scale, 3.6f * scale, 3.2f * scale);
                            g.DrawEllipse(smoothAccent, ox + 8.6f * scale, oy + 8.4f * scale, 3.6f * scale, 3.2f * scale);
                            break;

                        case StudioMenuIcon.SoundsList:
                            sharpLine(sharpMuted, 2, 6, 2, 10);
                            sharpLine(sharpPen, 5, 4, 5, 12);
                            sharpLine(sharpAccent, 8, 2, 8, 14);
                            sharpLine(sharpPen, 11, 4, 11, 12);
                            sharpLine(sharpMuted, 14, 6, 14, 10);
                            break;

                        case StudioMenuIcon.EventsTable:
                            sharpLine(sharpAccent, 2, 4, 4, 4);
                            sharpLine(sharpPen, 6, 4, 13, 4);
                            sharpLine(sharpAccent, 2, 8, 4, 8);
                            sharpLine(sharpPen, 6, 8, 13, 8);
                            sharpLine(sharpAccent, 2, 12, 4, 12);
                            sharpLine(sharpPen, 6, 12, 13, 12);
                            break;

                        case StudioMenuIcon.GameplayPreview:
                            sharpRect(sharpPen, 4, 1, 7, 13);
                            sharpLine(sharpMuted, 6, 1, 6, 11);
                            sharpLine(sharpMuted, 9, 1, 9, 11);
                            sharpLine(sharpAccent, 4, 11, 11, 11);
                            sharpFillRect(cyanBrush, 5, 4, 2, 2);
                            sharpFillRect(frostBrush, 8, 7, 2, 2);
                            break;

                        case StudioMenuIcon.BgaPreview:
                            sharpRect(sharpPen, 1, 2, 13, 9);
                            sharpLine(sharpMuted, 7, 11, 7, 13);
                            sharpLine(sharpMuted, 5, 13, 10, 13);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawPolygon(smoothAccent, new[] { pt(6.5f, 4.6f), pt(10.4f, 6.6f), pt(6.5f, 8.6f) });
                            break;

                        case StudioMenuIcon.AudioEngine:
                            sharpRect(sharpPen, 4, 4, 7, 7);
                            sharpLine(sharpMuted, 6, 1, 6, 4);
                            sharpLine(sharpMuted, 9, 1, 9, 4);
                            sharpLine(sharpMuted, 6, 11, 6, 14);
                            sharpLine(sharpMuted, 9, 11, 9, 14);
                            sharpLine(sharpMuted, 1, 6, 4, 6);
                            sharpLine(sharpMuted, 1, 9, 4, 9);
                            sharpLine(sharpMuted, 11, 6, 14, 6);
                            sharpLine(sharpMuted, 11, 9, 14, 9);
                            sharpFillRect(cyanBrush, 6, 6, 3, 3);
                            break;

                        // ---- Help ----
                        case StudioMenuIcon.About:
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawEllipse(smoothPen, ox + 2f * scale, oy + 2f * scale, 11.8f * scale, 11.8f * scale);
                            sharpFillRect(cyanBrush, 7, 5, 2, 2);
                            sharpLine(sharpAccent, 8, 8, 8, 11);
                            break;

                        case StudioMenuIcon.ChevronDown:
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            using (var chevronPen = new Pen(primary, Math.Max(1.45f, smoothWidth * 1.1f))
                            {
                                StartCap = LineCap.Round,
                                EndCap = LineCap.Round,
                                LineJoin = LineJoin.Round
                            })
                            {
                                g.DrawLines(chevronPen, new[] { pt(3.5f, 5.8f), pt(8f, 10.6f), pt(12.5f, 5.8f) });
                            }
                            break;
                    }
                }
            }
            finally
            {
                g.Restore(saved);
            }
        }

        public static void TryApplyDarkTitleBar(Form form)
        {
            if (form == null || !form.IsHandleCreated || Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                return;
            }

            try
            {
                int enabled = 1;
                DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int));
                DwmSetWindowAttribute(form.Handle, 19, ref enabled, sizeof(int));
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        public static void ApplyNativeDarkMode(Control root)
        {
            if (root == null || Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                return;
            }

            ApplyNativeDarkModeToControl(root);
            foreach (Control child in root.Controls)
            {
                ApplyNativeDarkMode(child);
            }
        }

        private static void ApplyNativeDarkModeToControl(Control control)
        {
            object marker;
            if (NativeDarkHooks.TryGetValue(control, out marker))
            {
                return;
            }
            NativeDarkHooks.Add(control, new object());

            EventHandler apply = delegate(object sender, EventArgs args)
            {
                var target = sender as Control;
                if (target == null)
                {
                    return;
                }

                try
                {
                    SetWindowTheme(target.Handle, "DarkMode_Explorer", null);
                }
                catch (DllNotFoundException)
                {
                }
                catch (EntryPointNotFoundException)
                {
                }
            };

            control.HandleCreated += apply;
            if (control.IsHandleCreated)
            {
                apply(control, EventArgs.Empty);
            }
        }

        public static void StyleDropDown(ToolStripDropDown dropDown)
        {
            if (dropDown == null)
            {
                return;
            }
            int dpi = GetControlDpi(dropDown);
            int iconPx = StudioDesignSystem.Scale(16, dpi);
            dropDown.BackColor = PanelGraphite;
            dropDown.ForeColor = PrimaryText;
            dropDown.Font = BodyFont();
            dropDown.ImageScalingSize = new Size(iconPx, iconPx);
            dropDown.Renderer = new StudioToolStripRenderer(false);
            foreach (ToolStripItem child in dropDown.Items)
            {
                StyleToolStripItem(child);
            }
        }

        private static void StyleToolStripItem(ToolStripItem item)
        {
            item.ForeColor = PrimaryText;
            item.Font = BodyFont();

            var menuItem = item as ToolStripMenuItem;
            if (menuItem != null && menuItem.HasDropDownItems)
            {
                StyleDropDown(menuItem.DropDown);
            }

            var dropDownButton = item as ToolStripDropDownButton;
            if (dropDownButton != null)
            {
                StyleDropDown(dropDownButton.DropDown);
            }
        }

        private static DockPanelGradient SolidDockGradient(Color color)
        {
            return new DockPanelGradient
            {
                StartColor = color,
                EndColor = color
            };
        }

        private static TabGradient SolidTabGradient(Color background, Color foreground)
        {
            return new TabGradient
            {
                StartColor = background,
                EndColor = background,
                TextColor = foreground,
                LinearGradientMode = LinearGradientMode.Horizontal
            };
        }

        private static Bitmap NewIconBitmap()
        {
            var bitmap = new Bitmap(18, 18);
            bitmap.MakeTransparent();
            return bitmap;
        }

        private const int LOGPIXELSX = 88;

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd,
            int attribute,
            ref int attributeValue,
            int attributeSize);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(
            IntPtr hwnd,
            string subAppName,
            string subIdList);
    }

    public sealed class StudioColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return StudioTheme.PanelGraphite; } }
        public override Color ImageMarginGradientBegin { get { return StudioTheme.ConsoleBlack; } }
        public override Color ImageMarginGradientMiddle { get { return StudioTheme.ConsoleBlack; } }
        public override Color ImageMarginGradientEnd { get { return StudioTheme.ConsoleBlack; } }
        public override Color MenuBorder { get { return StudioTheme.Border; } }
        public override Color MenuItemBorder { get { return StudioTheme.TimingCyan; } }
        public override Color MenuItemSelected { get { return StudioTheme.HoverSlate; } }
        public override Color MenuItemSelectedGradientBegin { get { return StudioTheme.HoverSlate; } }
        public override Color MenuItemSelectedGradientEnd { get { return StudioTheme.HoverSlate; } }
        public override Color MenuItemPressedGradientBegin { get { return StudioTheme.RaisedSlate; } }
        public override Color MenuItemPressedGradientMiddle { get { return StudioTheme.RaisedSlate; } }
        public override Color MenuItemPressedGradientEnd { get { return StudioTheme.RaisedSlate; } }
        public override Color ToolStripBorder { get { return StudioTheme.Border; } }
        public override Color ToolStripGradientBegin { get { return StudioTheme.PanelGraphite; } }
        public override Color ToolStripGradientMiddle { get { return StudioTheme.PanelGraphite; } }
        public override Color ToolStripGradientEnd { get { return StudioTheme.PanelGraphite; } }
        public override Color ButtonSelectedBorder { get { return StudioTheme.TimingCyan; } }
        public override Color ButtonSelectedGradientBegin { get { return StudioTheme.HoverSlate; } }
        public override Color ButtonSelectedGradientMiddle { get { return StudioTheme.HoverSlate; } }
        public override Color ButtonSelectedGradientEnd { get { return StudioTheme.HoverSlate; } }
        public override Color ButtonPressedBorder { get { return StudioTheme.SelectionViolet; } }
        public override Color ButtonPressedGradientBegin { get { return StudioTheme.RaisedSlate; } }
        public override Color ButtonPressedGradientMiddle { get { return StudioTheme.RaisedSlate; } }
        public override Color ButtonPressedGradientEnd { get { return StudioTheme.RaisedSlate; } }
        public override Color SeparatorDark { get { return StudioTheme.Border; } }
        public override Color SeparatorLight { get { return StudioTheme.PanelGraphite; } }
        public override Color CheckBackground { get { return StudioTheme.DeepSelection; } }
        public override Color CheckSelectedBackground { get { return StudioTheme.DeepSelection; } }
        public override Color CheckPressedBackground { get { return StudioTheme.DeepSelection; } }
    }

    public enum StudioMenuIcon
    {
        Open,
        Save,
        SaveAs,
        Exit,
        Undo,
        Redo,
        Find,
        SelectAll,
        Deselect,
        Inverse,
        Filter,
        FilterVolume,
        FilterTempo,
        FilterBeat,
        FilterVideo,
        FollowScroll,
        Language,
        LangEn,
        LangZh,
        PlayPause,
        Pause,
        Stop,
        ResetZoom,
        SplitHorizontal,
        DualView,
        Quantize,
        SkinTheme,
        LaneGuide,
        DisplayMode,
        Properties,
        OutputLog,
        NotesPalette,
        SoundsList,
        EventsTable,
        GameplayPreview,
        BgaPreview,
        AudioEngine,
        About,
        ChevronDown
    }

    public sealed class StudioToolStripRenderer : ToolStripProfessionalRenderer
    {
        private readonly bool _accentBottom;

        public StudioToolStripRenderer(bool accentBottom)
            : base(new StudioColorTable())
        {
            _accentBottom = accentBottom;
            RoundedEdges = false;
        }

        protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
        {
            StudioMenuIcon boundIcon;
            if (StudioTheme.TryGetBoundMenuIcon(e.Item, out boundIcon))
            {
                Rectangle rect = e.ImageRectangle;
                if (rect.Width > 0 && rect.Height > 0)
                {
                    Bitmap cached = StudioTheme.GetCachedMenuIconBitmap(boundIcon, rect.Width, rect.Height, e.Item.Enabled);
                    if (cached != null)
                    {
                        e.Graphics.DrawImageUnscaled(cached, rect.X, rect.Y);
                        return;
                    }
                    StudioTheme.DrawMenuIcon(e.Graphics, boundIcon, rect, e.Item.Enabled);
                }
                return;
            }
            base.OnRenderItemImage(e);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown)
            {
                if (!e.Item.Enabled)
                {
                    e.TextColor = StudioDesignSystem.Disabled;
                }
                else if (e.Item.Selected || e.Item.Pressed)
                {
                    e.TextColor = Color.White;
                }
                else
                {
                    e.TextColor = StudioTheme.PrimaryText;
                }
            }
            else if (e.Item.Enabled && e.TextColor.GetBrightness() < 0.35f)
            {
                e.TextColor = StudioTheme.PrimaryText;
            }

            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle rect = e.ImageRectangle;
            rect.Inflate(1, 1);
            using (var bg = new SolidBrush(StudioTheme.DeepSelection))
            using (var border = new Pen(StudioTheme.TimingCyan, 1f))
            {
                e.Graphics.FillRectangle(bg, rect);
                e.Graphics.DrawRectangle(border, rect.X, rect.Y, rect.Width - 1, rect.Height - 1);
            }

            // If the item has no custom image, draw a crisp high-contrast cyan checkmark.
            if (e.Item.Image == null)
            {
                SmoothingMode prev = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var checkPen = new Pen(StudioTheme.TimingCyan, 2f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                })
                {
                    int cx = rect.Left + rect.Width / 2;
                    int cy = rect.Top + rect.Height / 2;
                    e.Graphics.DrawLines(checkPen, new[]
                    {
                        new Point(cx - 4, cy),
                        new Point(cx - 1, cy + 3),
                        new Point(cx + 4, cy - 3)
                    });
                }
                e.Graphics.SmoothingMode = prev;
            }
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            if (!e.Item.Enabled)
            {
                e.ArrowColor = StudioDesignSystem.Disabled;
            }
            else if (e.Item.Selected || e.Item.Pressed)
            {
                e.ArrowColor = StudioTheme.TimingCyan;
            }
            else
            {
                e.ArrowColor = StudioDesignSystem.Silver;
            }
            base.OnRenderArrow(e);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown)
            {
                using (var pen = new Pen(StudioTheme.Border))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
                }
                return;
            }

            Color color = _accentBottom ? StudioTheme.TimingCyan : StudioTheme.Border;
            using (var pen = new Pen(color))
            {
                e.Graphics.DrawLine(pen, 0, e.ToolStrip.Height - 1, e.ToolStrip.Width, e.ToolStrip.Height - 1);
            }
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using (var pen = new Pen(StudioTheme.Border))
            {
                if (!e.Vertical)
                {
                    int y = e.Item.Height / 2;
                    int left = (e.ToolStrip is ToolStripDropDownMenu ddm && ddm.ShowImageMargin) ? 28 : 6;
                    int right = Math.Max(left + 4, e.Item.Width - 6);
                    e.Graphics.DrawLine(pen, left, y, right, y);
                }
                else
                {
                    int middle = e.Item.Width / 2;
                    e.Graphics.DrawLine(
                        pen,
                        middle,
                        e.Item.ContentRectangle.Top + 3,
                        middle,
                        e.Item.ContentRectangle.Bottom - 3);
                }
            }
        }
    }
}
