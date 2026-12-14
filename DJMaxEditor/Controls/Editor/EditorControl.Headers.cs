using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.Controls.Editor.Renderers;
using DJMaxEditor.DJMax;
using DJMaxEditor.UI;

namespace DJMaxEditor
{
    public sealed partial class EditorControl
    {
        public const int TrackHeaderWidth = 152;
        public const int RulerHeight = 26;
        private const int ScrollBarThickness = 12;

        private const int MuteButtonRightOffset = 44;
        private const int SoloButtonRightOffset = 23;
        private const int MixerButtonSize = 18;

        private sealed class BufferedHeaderPanel : Control
        {
            public BufferedHeaderPanel()
            {
                SetStyle(
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
                SetStyle(ControlStyles.Selectable, false);
                Margin = Padding.Empty;
                Dock = DockStyle.Fill;
                BackColor = StudioDesignSystem.Deck;
            }
        }

        private BufferedHeaderPanel _cornerPanel;
        private BufferedHeaderPanel _rulerPanel;
        private BufferedHeaderPanel _trackHeaderPanel;
        private Panel _topRightCorner;
        private Panel _bottomLeftCorner;
        private Panel _bottomRightCorner;

        private HorizontalTrackRoleMap _roleMap;
        private bool _rulerScrubbing;
        private int _hoverTrackIndex = -1;
        private bool _hoverMute;
        private bool _hoverSolo;
        private bool _hoverCornerMute;
        private bool _hoverCornerSolo;

        private Font _headerBadgeFont;
        private Font _headerNameFont;
        private Font _headerSubFont;
        private Font _rulerBarFont;
        private Font _rulerTagFont;
        private StringFormat _centerFormat;
        private StringFormat _leftEllipsisFormat;
        private ToolTip _headerToolTip;

        // Cached GDI+ pens/brushes to avoid per-frame allocations in Ruler/Header/Corner paints.
        private Pen _headerBorderPen;
        private Pen _rulerMajorPen;
        private Pen _rulerHeadStemPen;
        private Pen _rulerTempoBorderPen;
        private Pen _rulerStopBorderPen;
        private SolidBrush _rulerBarBrush;
        private SolidBrush _rulerHeadBrush;
        private SolidBrush _rulerTempoBgBrush;
        private SolidBrush _rulerTempoFgBrush;
        private SolidBrush _rulerStopBgBrush;
        private SolidBrush _rulerStopFgBrush;
        private SolidBrush _headerEvenBrush;
        private SolidBrush _headerOddBrush;
        private SolidBrush _headerSilencedBrush;
        private SolidBrush _headerNameBrush;
        private SolidBrush _headerMutedBrush;
        private readonly Dictionary<int, SolidBrush> _headerColorBrushCache = new Dictionary<int, SolidBrush>();
        private readonly Dictionary<int, Pen> _headerColorPenCache = new Dictionary<int, Pen>();
        private readonly PointF[] _rulerPlayheadTri = new PointF[3];

        // Cached sorted tempo tags keyed by Tracks.Events reference (O(log N + K) lookup per frame).
        private EventData[] _cachedRulerEventsRef;
        private readonly List<RulerTempoEntry> _cachedRulerTempos = new List<RulerTempoEntry>();
        private static readonly string[] s_measureNumberCache = BuildMeasureNumberCache(2048);

        private struct RulerTempoEntry
        {
            public readonly int VirtualTick;
            public readonly string Label;
            public readonly float TagWidth;

            public RulerTempoEntry(int virtualTick, string label)
            {
                VirtualTick = virtualTick;
                Label = label;
                TagWidth = Math.Max(28f, label.Length * 6.5f + 8f);
            }
        }

        private static string[] BuildMeasureNumberCache(int count)
        {
            var arr = new string[count];
            for (int i = 0; i < count; i++)
            {
                arr[i] = (i + 1).ToString("D3", CultureInfo.InvariantCulture);
            }
            return arr;
        }

        private static string FormatMeasureNumber(int zeroBasedMeasure)
        {
            if (zeroBasedMeasure >= 0 && zeroBasedMeasure < s_measureNumberCache.Length)
            {
                return s_measureNumberCache[zeroBasedMeasure];
            }
            return (zeroBasedMeasure + 1).ToString("D3", CultureInfo.InvariantCulture);
        }

        private void InitializeStudioHeaders()
        {
            _headerBadgeFont = StudioDesignSystem.UtilityFont(7.75f);
            _headerNameFont = StudioDesignSystem.BodyFont(8.5f, FontStyle.Regular);
            _headerSubFont = StudioDesignSystem.UtilityFont(7.5f);
            _rulerBarFont = StudioDesignSystem.UtilityFont(7.75f, FontStyle.Bold);
            _rulerTagFont = StudioDesignSystem.UtilityFont(7.25f, FontStyle.Bold);
            _centerFormat = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            };
            _leftEllipsisFormat = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            };
            _headerToolTip = new ToolTip();

            _headerBorderPen = new Pen(StudioDesignSystem.Border);
            _rulerMajorPen = new Pen(StudioDesignSystem.WithAlpha(StudioDesignSystem.PulseCyan, 140));
            _rulerHeadStemPen = new Pen(Color.FromArgb(255, 255, 58, 72), 1.5f);
            _rulerTempoBorderPen = new Pen(Color.FromArgb(255, 167, 139, 250));
            _rulerStopBorderPen = new Pen(StudioDesignSystem.SignalAmber);
            _rulerBarBrush = new SolidBrush(StudioDesignSystem.Silver);
            _rulerHeadBrush = new SolidBrush(Color.FromArgb(255, 255, 58, 72));
            _rulerTempoBgBrush = new SolidBrush(Color.FromArgb(215, 76, 46, 138));
            _rulerTempoFgBrush = new SolidBrush(Color.FromArgb(245, 236, 255));
            _rulerStopBgBrush = new SolidBrush(Color.FromArgb(220, 146, 86, 16));
            _rulerStopFgBrush = new SolidBrush(Color.FromArgb(255, 248, 224));
            _headerEvenBrush = new SolidBrush(StudioDesignSystem.Deck);
            _headerOddBrush = new SolidBrush(Color.FromArgb(20, 27, 40));
            _headerSilencedBrush = new SolidBrush(Color.FromArgb(13, 17, 26));
            _headerNameBrush = new SolidBrush(StudioDesignSystem.Frost);
            _headerMutedBrush = new SolidBrush(StudioDesignSystem.Muted);

            _cornerPanel = new BufferedHeaderPanel { BackColor = StudioDesignSystem.Lift };
            _cornerPanel.Paint += CornerPanel_Paint;
            _cornerPanel.MouseMove += CornerPanel_MouseMove;
            _cornerPanel.MouseLeave += CornerPanel_MouseLeave;
            _cornerPanel.MouseDown += CornerPanel_MouseDown;

            _rulerPanel = new BufferedHeaderPanel { BackColor = StudioDesignSystem.Deck, Cursor = Cursors.Hand };
            _rulerPanel.Paint += RulerPanel_Paint;
            _rulerPanel.MouseDown += RulerPanel_MouseDown;
            _rulerPanel.MouseMove += RulerPanel_MouseMove;
            _rulerPanel.MouseUp += RulerPanel_MouseUp;
            _rulerPanel.MouseCaptureChanged += (s, ev) =>
            {
                if (_rulerScrubbing && !_rulerPanel.Capture)
                {
                    _rulerScrubbing = false;
                }
            };
            _rulerPanel.MouseWheel += DrawingArea_MouseWheel;

            _trackHeaderPanel = new BufferedHeaderPanel { BackColor = StudioDesignSystem.Deck };
            _trackHeaderPanel.Paint += TrackHeaderPanel_Paint;
            _trackHeaderPanel.MouseMove += TrackHeaderPanel_MouseMove;
            _trackHeaderPanel.MouseLeave += TrackHeaderPanel_MouseLeave;
            _trackHeaderPanel.MouseDown += TrackHeaderPanel_MouseDown;
            _trackHeaderPanel.DoubleClick += TrackHeaderPanel_DoubleClick;
            _trackHeaderPanel.MouseWheel += DrawingArea_MouseWheel;

            _topRightCorner = new Panel { BackColor = StudioDesignSystem.Deck, Dock = DockStyle.Fill, Margin = Padding.Empty };
            _bottomLeftCorner = new Panel { BackColor = StudioDesignSystem.Void, Dock = DockStyle.Fill, Margin = Padding.Empty };
            _bottomRightCorner = new Panel { BackColor = StudioDesignSystem.Void, Dock = DockStyle.Fill, Margin = Padding.Empty };

            tableLayoutPanel1.Controls.Add(_cornerPanel, 0, 0);
            tableLayoutPanel1.Controls.Add(_rulerPanel, 1, 0);
            tableLayoutPanel1.Controls.Add(_topRightCorner, 2, 0);
            tableLayoutPanel1.Controls.Add(_trackHeaderPanel, 0, 1);
            tableLayoutPanel1.Controls.Add(_bottomLeftCorner, 0, 2);
            tableLayoutPanel1.Controls.Add(_bottomRightCorner, 2, 2);

            StudioLocale.LanguageChanged += OnHeaderLocaleChanged;
        }

        private void DisposeStudioHeaders()
        {
            StudioLocale.LanguageChanged -= OnHeaderLocaleChanged;
            // Header/ruler fonts are owned by StudioDesignSystem's shared font cache.
            _centerFormat?.Dispose();
            _leftEllipsisFormat?.Dispose();
            _headerToolTip?.Dispose();
            _headerBorderPen?.Dispose();
            _rulerMajorPen?.Dispose();
            _rulerHeadStemPen?.Dispose();
            _rulerTempoBorderPen?.Dispose();
            _rulerStopBorderPen?.Dispose();
            _rulerBarBrush?.Dispose();
            _rulerHeadBrush?.Dispose();
            _rulerTempoBgBrush?.Dispose();
            _rulerTempoFgBrush?.Dispose();
            _rulerStopBgBrush?.Dispose();
            _rulerStopFgBrush?.Dispose();
            _headerEvenBrush?.Dispose();
            _headerOddBrush?.Dispose();
            _headerSilencedBrush?.Dispose();
            _headerNameBrush?.Dispose();
            _headerMutedBrush?.Dispose();
            foreach (var brush in _headerColorBrushCache.Values)
            {
                brush?.Dispose();
            }
            _headerColorBrushCache.Clear();
            foreach (var pen in _headerColorPenCache.Values)
            {
                pen?.Dispose();
            }
            _headerColorPenCache.Clear();
        }

        private SolidBrush GetHeaderBrush(Color color)
        {
            int key = color.ToArgb();
            SolidBrush brush;
            if (!_headerColorBrushCache.TryGetValue(key, out brush))
            {
                brush = new SolidBrush(color);
                _headerColorBrushCache[key] = brush;
            }
            return brush;
        }

        private Pen GetHeaderPen(Color color)
        {
            int key = color.ToArgb();
            Pen pen;
            if (!_headerColorPenCache.TryGetValue(key, out pen))
            {
                pen = new Pen(color);
                _headerColorPenCache[key] = pen;
            }
            return pen;
        }

        private void OnHeaderLocaleChanged(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                if (!IsHandleCreated) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (!IsDisposed) InvalidateHeaders();
                    }));
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                return;
            }
            InvalidateHeaders();
        }

        private void InvalidateHeaders()
        {
            _cornerPanel?.Invalidate();
            _rulerPanel?.Invalidate();
            _trackHeaderPanel?.Invalidate();
        }

        private void InvalidateRuler()
        {
            _rulerPanel?.Invalidate();
        }

        private void InvalidateRulerPlayheadStrip(float oldScreenX, float newScreenX)
        {
            if (_rulerPanel == null || _rulerPanel.Width <= 0 || _rulerPanel.Height <= 0)
            {
                return;
            }
            const float pad = 9f;
            float left = Math.Min(oldScreenX, newScreenX) - pad;
            float right = Math.Max(oldScreenX, newScreenX) + pad;
            if (right < 0f || left > _rulerPanel.Width)
            {
                return;
            }
            int x = Math.Max(0, (int)Math.Floor(left));
            int x2 = Math.Min(_rulerPanel.Width, (int)Math.Ceiling(right));
            if (x2 > x)
            {
                _rulerPanel.Invalidate(new Rectangle(x, 0, x2 - x, _rulerPanel.Height));
            }
        }

        private void TrackMixer_Changed(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                if (!IsHandleCreated) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed) return;
                        _cornerPanel?.Invalidate();
                        _trackHeaderPanel?.Invalidate();
                        DrawingArea?.Invalidate();
                    }));
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                return;
            }
            _cornerPanel?.Invalidate();
            _trackHeaderPanel?.Invalidate();
            DrawingArea?.Invalidate();
        }

        private Rectangle GetCornerMuteRect()
        {
            int panelW = _cornerPanel != null && _cornerPanel.Width > 0 ? _cornerPanel.Width : TrackHeaderWidth;
            int panelH = _cornerPanel != null && _cornerPanel.Height > 0 ? _cornerPanel.Height : RulerHeight;
            int y = Math.Max(1, (panelH - MixerButtonSize) / 2);
            return new Rectangle(panelW - MuteButtonRightOffset, y, MixerButtonSize, MixerButtonSize);
        }

        private Rectangle GetCornerSoloRect()
        {
            int panelW = _cornerPanel != null && _cornerPanel.Width > 0 ? _cornerPanel.Width : TrackHeaderWidth;
            int panelH = _cornerPanel != null && _cornerPanel.Height > 0 ? _cornerPanel.Height : RulerHeight;
            int y = Math.Max(1, (panelH - MixerButtonSize) / 2);
            return new Rectangle(panelW - SoloButtonRightOffset, y, MixerButtonSize, MixerButtonSize);
        }

        private void CornerPanel_Paint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            int w = _cornerPanel.Width;
            int h = _cornerPanel.Height;
            g.Clear(StudioDesignSystem.Lift);

            g.DrawLine(_headerBorderPen, 0, h - 1, w, h - 1);
            g.DrawLine(_headerBorderPen, w - 1, 0, w - 1, h);

            string title = StudioLocale.T("TRACKS", "轨道");
            TextRenderer.DrawText(
                g,
                title,
                _headerNameFont,
                new Rectangle(10, 0, Math.Max(1, w - 58), h),
                StudioDesignSystem.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            TrackAudioMixer mixer = _playerData?.TrackMixer;
            bool anyMute = mixer != null && mixer.HasAnyMute;
            bool anySolo = mixer != null && mixer.HasAnySolo;

            DrawMixerChip(g, GetCornerMuteRect(), "M", anyMute, _hoverCornerMute,
                Color.FromArgb(235, 138, 42), Color.FromArgb(14, 18, 28));
            DrawMixerChip(g, GetCornerSoloRect(), "S", anySolo, _hoverCornerSolo,
                StudioDesignSystem.PulseCyan, Color.FromArgb(10, 18, 28));
        }

        private void CornerPanel_MouseMove(object sender, MouseEventArgs e)
        {
            bool hm = GetCornerMuteRect().Contains(e.Location);
            bool hs = GetCornerSoloRect().Contains(e.Location);
            if (hm != _hoverCornerMute || hs != _hoverCornerSolo)
            {
                _hoverCornerMute = hm;
                _hoverCornerSolo = hs;
                _cornerPanel.Cursor = (hm || hs) ? Cursors.Hand : Cursors.Default;
                if (hm)
                {
                    _headerToolTip.SetToolTip(_cornerPanel, StudioLocale.T("Clear all muted tracks", "清除全部静音轨"));
                }
                else if (hs)
                {
                    _headerToolTip.SetToolTip(_cornerPanel, StudioLocale.T("Clear all soloed tracks", "清除全部独奏轨"));
                }
                else
                {
                    _headerToolTip.SetToolTip(_cornerPanel, string.Empty);
                }
                _cornerPanel.Invalidate();
            }
        }

        private void CornerPanel_MouseLeave(object sender, EventArgs e)
        {
            if (_hoverCornerMute || _hoverCornerSolo)
            {
                _hoverCornerMute = false;
                _hoverCornerSolo = false;
                _cornerPanel.Cursor = Cursors.Default;
                _cornerPanel.Invalidate();
            }
        }

        private void CornerPanel_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || _playerData == null) return;
            TrackAudioMixer mixer = _playerData.TrackMixer;
            if (GetCornerMuteRect().Contains(e.Location) && mixer.HasAnyMute)
            {
                mixer.ClearMutes();
            }
            else if (GetCornerSoloRect().Contains(e.Location) && mixer.HasAnySolo)
            {
                mixer.ClearSolos();
            }
        }

        private void RulerPanel_Paint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            int w = _rulerPanel.Width;
            int h = _rulerPanel.Height;
            Rectangle clip = e.ClipRectangle.IsEmpty
                ? new Rectangle(0, 0, w, h)
                : e.ClipRectangle;
            g.FillRectangle(_headerEvenBrush, clip);
            g.DrawLine(_headerBorderPen, clip.Left, h - 1, clip.Right, h - 1);

            if (!_ready || _playerData == null) return;

            int measureVirtual = Math.Max(1, EventData.VirtualTickSize * Math.Max(1, (int)_playerData.TickPerMinute));
            int beatVirtual = Math.Max(1, measureVirtual / 4);
            float zoom = _zoom;
            double originX = EffectiveOriginVirtualX;
            double clipLeftVirtual = originX + (clip.Left - 48f) / zoom;
            double clipRightVirtual = originX + (clip.Right + 16f) / zoom;

            int firstMeasure = Math.Max(0, (int)Math.Floor(Math.Max(0.0, clipLeftVirtual) / measureVirtual));
            int lastMeasure = Math.Max(firstMeasure, (int)Math.Ceiling(Math.Max(0.0, clipRightVirtual) / measureVirtual));
            float measurePx = measureVirtual * zoom;
            int labelStep = measurePx >= 56f ? 1 : (measurePx >= 28f ? 2 : 4);

            float clipL = clip.Left - 48f;
            float clipR = clip.Right + 4f;
            for (int m = firstMeasure; m <= lastMeasure; m++)
            {
                int vTick = m * measureVirtual;
                float x = (float)((vTick - originX) * zoom);
                if (x >= clipL && x <= clipR)
                {
                    if (x >= clip.Left - 2 && x <= clip.Right + 2)
                    {
                        g.DrawLine(_rulerMajorPen, x, 2, x, h - 1);
                    }
                    if (m % labelStep == 0)
                    {
                        g.DrawString(FormatMeasureNumber(m), _rulerBarFont, _rulerBarBrush, x + 3f, 2f);
                    }
                }

                if (measurePx >= 48f)
                {
                    for (int b = 1; b < 4; b++)
                    {
                        float bx = (float)((vTick + b * beatVirtual - originX) * zoom);
                        if (bx >= clip.Left - 1 && bx <= clip.Right + 1)
                        {
                            g.DrawLine(_headerBorderPen, bx, h - 6, bx, h - 1);
                        }
                    }
                }
            }

            // Tempo (BPM) & STOP tags along ruler (O(log N + K) cached lookup)
            int visibleLeftVirtual = (int)Math.Floor(originX + (clip.Left - 80f) / zoom);
            int visibleRightVirtual = (int)Math.Ceiling(originX + (clip.Right + 16f) / zoom);
            DrawRulerTempoAndStopTags(g, h, originX, visibleLeftVirtual, visibleRightVirtual, zoom);

            // Playhead marker triangle
            float playX = (float)((_smoothVirtualTick - originX) * zoom);
            if (playX >= clip.Left - 8f && playX <= clip.Right + 8f)
            {
                SmoothingMode prev = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                _rulerPlayheadTri[0] = new PointF(playX - 5.5f, h - 11f);
                _rulerPlayheadTri[1] = new PointF(playX + 5.5f, h - 11f);
                _rulerPlayheadTri[2] = new PointF(playX, h - 1f);
                g.DrawLine(_rulerHeadStemPen, playX, 0, playX, h - 10f);
                g.FillPolygon(_rulerHeadBrush, _rulerPlayheadTri);
                g.SmoothingMode = prev;
            }
        }

        private void EnsureRulerTempoCache()
        {
            if (_playerData == null)
            {
                _cachedRulerEventsRef = null;
                _cachedRulerTempos.Clear();
                return;
            }

            EventData[] currentEvents = _playerData.Tracks.Events;
            if (ReferenceEquals(currentEvents, _cachedRulerEventsRef))
            {
                return;
            }

            _cachedRulerEventsRef = currentEvents;
            _cachedRulerTempos.Clear();

            for (int i = 0; i < currentEvents.Length; i++)
            {
                EventData ev = currentEvents[i];
                if (ev.EventType == EventType.Tempo && ev.Tempo > 0)
                {
                    string text = ev.Tempo.ToString("0.#", CultureInfo.InvariantCulture);
                    _cachedRulerTempos.Add(new RulerTempoEntry(ev.VirtualTick, text));
                }
            }
        }

        private static int FindFirstTempoAtOrAfter(List<RulerTempoEntry> list, int minVirtualTick)
        {
            int lo = 0;
            int hi = list.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (list[mid].VirtualTick < minVirtualTick)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }
            return lo;
        }

        private void DrawRulerTempoAndStopTags(Graphics g, int height, double originX, int visibleLeftVirtual, int visibleRightVirtual, float zoom)
        {
            if (_playerData == null) return;

            EnsureRulerTempoCache();

            float lastTagRight = -10000f;
            if (_cachedRulerTempos.Count > 0)
            {
                int start = FindFirstTempoAtOrAfter(_cachedRulerTempos, visibleLeftVirtual);
                for (int i = start; i < _cachedRulerTempos.Count; i++)
                {
                    RulerTempoEntry entry = _cachedRulerTempos[i];
                    if (entry.VirtualTick > visibleRightVirtual)
                    {
                        break;
                    }
                    float x = (float)((entry.VirtualTick - originX) * zoom);
                    if (x < lastTagRight + 2f) continue;
                    var rect = new RectangleF(x + 1f, height - 13f, entry.TagWidth, 11f);
                    g.FillRectangle(_rulerTempoBgBrush, rect);
                    g.DrawRectangle(_rulerTempoBorderPen, rect.X, rect.Y, rect.Width, rect.Height);
                    g.DrawString(entry.Label, _rulerTagFont, _rulerTempoFgBrush, rect, _centerFormat);
                    lastTagRight = rect.Right;
                }
            }

            IList<ChartStopEvent> stops = _playerData.Stops;
            if (stops != null && stops.Count > 0)
            {
                for (int i = 0; i < stops.Count; i++)
                {
                    int vx = stops[i].VirtualTick;
                    if (vx < visibleLeftVirtual || vx > visibleRightVirtual) continue;
                    float x = (float)((vx - originX) * zoom);
                    var rect = new RectangleF(x + 1f, 2f, 32f, 11f);
                    g.FillRectangle(_rulerStopBgBrush, rect);
                    g.DrawRectangle(_rulerStopBorderPen, rect.X, rect.Y, rect.Width, rect.Height);
                    g.DrawString("STOP", _rulerTagFont, _rulerStopFgBrush, rect, _centerFormat);
                }
            }
        }

        private void RulerPanel_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !_ready || _playerData == null) return;
            _rulerScrubbing = true;
            _rulerPanel.Capture = true;
            SeekPlayheadFromRulerX(e.X, (Control.ModifierKeys & Keys.Shift) == Keys.Shift);
        }

        private void RulerPanel_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_rulerScrubbing || !_ready || _playerData == null) return;
            SeekPlayheadFromRulerX(e.X, (Control.ModifierKeys & Keys.Shift) == Keys.Shift);
        }

        private void RulerPanel_MouseUp(object sender, MouseEventArgs e)
        {
            if (_rulerScrubbing)
            {
                _rulerScrubbing = false;
                _rulerPanel.Capture = false;
            }
        }

        private void SeekPlayheadFromRulerX(int screenX, bool freeSeek)
        {
            int virtualX = Math.Max(0, (int)(screenX / _zoom) + _viewablePixels.X);
            int seekTick = (!freeSeek && _selectMode != null)
                ? Math.Max(0, _selectMode.EvaluateBlock(virtualX, true))
                : virtualX;

            SetPlayheadPosition(seekTick);
            if (_playerData != null)
            {
                _playerData.CurrentTick = seekTick / EventData.VirtualTickSize;
            }
            PlayheadSeekRequested?.Invoke(this, seekTick);
            DrawingArea.Invalidate();
            _rulerPanel.Invalidate();
        }

        private void TrackHeaderPanel_Paint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            int w = _trackHeaderPanel.Width;
            int h = _trackHeaderPanel.Height;
            g.Clear(StudioDesignSystem.Void);

            if (!_ready || _playerData == null)
            {
                g.DrawLine(_headerBorderPen, w - 1, 0, w - 1, h);
                return;
            }

            int upperHeight = UpperPaneHeight;
            if (_splitView)
            {
                PaintTrackHeaderPane(g, 0, upperHeight, 0, UpperViewY, w);
                PaintTrackHeaderPane(g, upperHeight, h - upperHeight, LowerPaneVirtualTop, LowerViewY, w);
                g.ResetClip();
                g.FillRectangle(_dividerBrush, 0, upperHeight - 1, w, 3);
            }
            else
            {
                PaintTrackHeaderPane(g, 0, h, 0, LowerViewY, w);
            }

            g.ResetClip();
            g.DrawLine(_headerBorderPen, w - 1, 0, w - 1, h);
        }

        private void PaintTrackHeaderPane(Graphics g, int screenTop, int screenHeight, int virtualTop, int viewY, int width)
        {
            if (screenHeight <= 0 || _playerData == null) return;
            var paneRect = new Rectangle(0, screenTop, width, screenHeight);
            GraphicsState state = g.Save();
            try
            {
                g.SetClip(paneRect);
                int boundsY = virtualTop + viewY;
                float zoom = _zoom;
                int laneVirtualH = TracksRenderer.VirtualTrackheight;
                float rowHeightPx = laneVirtualH * zoom;
                TrackAudioMixer mixer = _playerData.TrackMixer;

                foreach (TrackData track in _playerData.Tracks)
                {
                    int trackIdx = (int)track.Idx;
                    int trackVirtualTop = trackIdx * laneVirtualH;
                    float rowY = (trackVirtualTop - boundsY) * zoom + screenTop;
                    if (rowY + rowHeightPx < screenTop || rowY > screenTop + screenHeight)
                    {
                        continue;
                    }

                    var rowRect = new Rectangle(0, (int)Math.Floor(rowY), width - 1, Math.Max(1, (int)Math.Ceiling(rowHeightPx)));
                    bool isMuted = mixer.IsMuted(track.Idx);
                    bool isSoloed = mixer.IsSoloed(track.Idx);
                    bool isAudible = mixer.IsAudible(track.Idx);

                    g.FillRectangle(!isAudible ? _headerSilencedBrush : ((trackIdx & 1) == 1 ? _headerOddBrush : _headerEvenBrush), rowRect);
                    g.DrawLine(_headerBorderPen, 0, rowRect.Bottom - 1, width - 1, rowRect.Bottom - 1);

                    TrackRoleDescriptor role = _roleMap != null ? _roleMap.GetForTrack(track.Idx) : null;
                    Color accent = role != null ? role.AccentColor : StudioDesignSystem.Muted;
                    if (!isAudible)
                    {
                        accent = Color.FromArgb(75, accent.R, accent.G, accent.B);
                    }

                    // Left 3px role accent bar
                    g.FillRectangle(GetHeaderBrush(accent), 0, rowRect.Top, 3, rowRect.Height);

                    bool twoLine = rowRect.Height >= 40;
                    int topLineY = twoLine ? rowRect.Top + 6 : rowRect.Top + Math.Max(1, (rowRect.Height - MixerButtonSize) / 2);

                    // Role badge pill (e.g. 1K, 2K, FX-L, L1, BGM)
                    string badgeText = role != null ? role.Badge : ("T" + trackIdx);
                    int badgeW = Math.Min(42, Math.Max(28, badgeText.Length * 7 + 10));
                    var badgeRect = new Rectangle(7, topLineY, badgeW, MixerButtonSize);
                    Color badgeBg = role != null && role.IsPlayableLane && isAudible
                        ? StudioDesignSystem.WithAlpha(accent, 42)
                        : StudioDesignSystem.Lift;
                    Color badgeFg = isAudible ? accent : StudioDesignSystem.Muted;
                    g.FillRectangle(GetHeaderBrush(badgeBg), badgeRect);
                    g.DrawRectangle(GetHeaderPen(StudioDesignSystem.WithAlpha(badgeFg, 150)), badgeRect.X, badgeRect.Y, badgeRect.Width - 1, badgeRect.Height - 1);
                    g.DrawString(badgeText, _headerBadgeFont, GetHeaderBrush(badgeFg), badgeRect, _centerFormat);

                    // M & S toggle chips
                    Rectangle muteRect = GetTrackMuteRect(rowRect);
                    Rectangle soloRect = GetTrackSoloRect(rowRect);
                    bool hoverM = _hoverTrackIndex == trackIdx && _hoverMute;
                    bool hoverS = _hoverTrackIndex == trackIdx && _hoverSolo;

                    DrawMixerChip(g, muteRect, "M", isMuted, hoverM,
                        Color.FromArgb(235, 138, 42), Color.FromArgb(14, 18, 28));
                    DrawMixerChip(g, soloRect, "S", isSoloed, hoverS,
                        StudioDesignSystem.PulseCyan, Color.FromArgb(10, 18, 28));

                    // Track index + name
                    string displayName = string.IsNullOrWhiteSpace(track.TrackName)
                        ? ("Track " + track.Idx)
                        : track.TrackName;
                    Brush fg = isAudible ? _headerNameBrush : _headerMutedBrush;
                    if (twoLine)
                    {
                        // Subtle track index next to badge
                        var idxRect = new RectangleF(badgeRect.Right + 5, topLineY, muteRect.Left - badgeRect.Right - 8, MixerButtonSize);
                        if (idxRect.Width > 18)
                        {
                            g.DrawString("#" + track.Idx, _headerSubFont, _headerMutedBrush, idxRect, _leftEllipsisFormat);
                        }

                        var nameRect = new RectangleF(8, topLineY + MixerButtonSize + 4, width - 16, Math.Max(14, rowRect.Height - (MixerButtonSize + 12)));
                        g.DrawString(displayName, _headerNameFont, fg, nameRect, _leftEllipsisFormat);
                    }
                    else
                    {
                        var nameRect = new RectangleF(badgeRect.Right + 5, rowRect.Top, Math.Max(10, muteRect.Left - badgeRect.Right - 8), rowRect.Height);
                        g.DrawString(displayName, _headerNameFont, fg, nameRect, _leftEllipsisFormat);
                    }
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private static Rectangle GetTrackMuteRect(Rectangle rowRect)
        {
            int y = rowRect.Height >= 40
                ? rowRect.Top + 6
                : rowRect.Top + Math.Max(1, (rowRect.Height - MixerButtonSize) / 2);
            return new Rectangle(rowRect.Right - MuteButtonRightOffset + 1, y, MixerButtonSize, MixerButtonSize);
        }

        private static Rectangle GetTrackSoloRect(Rectangle rowRect)
        {
            int y = rowRect.Height >= 40
                ? rowRect.Top + 6
                : rowRect.Top + Math.Max(1, (rowRect.Height - MixerButtonSize) / 2);
            return new Rectangle(rowRect.Right - SoloButtonRightOffset + 1, y, MixerButtonSize, MixerButtonSize);
        }

        private void DrawMixerChip(Graphics g, Rectangle rect, string glyph, bool active, bool hovered, Color activeFill, Color activeText)
        {
            Color fill = active
                ? activeFill
                : (hovered ? Color.FromArgb(42, 56, 78) : StudioDesignSystem.Void);
            Color border = active
                ? activeFill
                : (hovered ? StudioDesignSystem.Silver : StudioDesignSystem.Border);
            Color text = active
                ? activeText
                : (hovered ? StudioDesignSystem.Frost : StudioDesignSystem.Muted);

            g.FillRectangle(GetHeaderBrush(fill), rect);
            g.DrawRectangle(GetHeaderPen(border), rect.X, rect.Y, rect.Width - 1, rect.Height - 1);
            g.DrawString(glyph, _headerBadgeFont, GetHeaderBrush(text), rect, _centerFormat);
        }

        /// <summary>
        /// Hit-tests a point in TrackHeaderPanel coordinates to resolve track index and
        /// whether the click landed on the Mute (M) or Solo (S) toggle button.
        /// </summary>
        public bool TryHitTestTrackHeaderButton(Point headerPoint, out int trackIndex, out bool isMute, out bool isSolo)
        {
            trackIndex = -1;
            isMute = false;
            isSolo = false;

            int headerW = _trackHeaderPanel != null && _trackHeaderPanel.Width > 0 ? _trackHeaderPanel.Width : TrackHeaderWidth;
            if (!_ready || _playerData == null || headerPoint.X < 0 || headerPoint.X > headerW)
            {
                return false;
            }

            int screenTop;
            int boundsY;
            if (_splitView && headerPoint.Y < UpperPaneHeight)
            {
                screenTop = 0;
                boundsY = UpperViewY;
            }
            else if (_splitView)
            {
                screenTop = UpperPaneHeight;
                boundsY = LowerPaneVirtualTop + LowerViewY;
            }
            else
            {
                screenTop = 0;
                boundsY = LowerViewY;
            }

            int virtualY = (int)((headerPoint.Y - screenTop) / _zoom) + boundsY;
            if (virtualY < 0) return false;
            int laneVirtualH = TracksRenderer.VirtualTrackheight;
            int idx = virtualY / laneVirtualH;
            if (idx < 0 || idx >= _playerData.Tracks.Count) return false;

            float rowY = (idx * laneVirtualH - boundsY) * _zoom + screenTop;
            float rowHeightPx = laneVirtualH * _zoom;
            var rowRect = new Rectangle(0, (int)Math.Floor(rowY), headerW - 1, Math.Max(1, (int)Math.Ceiling(rowHeightPx)));

            trackIndex = idx;
            isMute = GetTrackMuteRect(rowRect).Contains(headerPoint);
            isSolo = GetTrackSoloRect(rowRect).Contains(headerPoint);
            return true;
        }

        private void TrackHeaderPanel_MouseMove(object sender, MouseEventArgs e)
        {
            int idx;
            bool hm;
            bool hs;
            if (!TryHitTestTrackHeaderButton(e.Location, out idx, out hm, out hs))
            {
                idx = -1;
                hm = false;
                hs = false;
            }

            if (idx != _hoverTrackIndex || hm != _hoverMute || hs != _hoverSolo)
            {
                _hoverTrackIndex = idx;
                _hoverMute = hm;
                _hoverSolo = hs;
                _trackHeaderPanel.Cursor = (hm || hs) ? Cursors.Hand : Cursors.Default;
                _trackHeaderPanel.Invalidate();
            }
        }

        private void TrackHeaderPanel_MouseLeave(object sender, EventArgs e)
        {
            if (_hoverTrackIndex != -1 || _hoverMute || _hoverSolo)
            {
                _hoverTrackIndex = -1;
                _hoverMute = false;
                _hoverSolo = false;
                _trackHeaderPanel.Cursor = Cursors.Default;
                _trackHeaderPanel.Invalidate();
            }
        }

        private void TrackHeaderPanel_MouseDown(object sender, MouseEventArgs e)
        {
            if (_playerData == null) return;

            int idx;
            bool hitMute;
            bool hitSolo;
            if (!TryHitTestTrackHeaderButton(e.Location, out idx, out hitMute, out hitSolo))
            {
                return;
            }

            TrackData track = _playerData.Tracks.GetTrackAtIndex((uint)idx);
            if (track == null) return;
            if (e.Button == MouseButtons.Left)
            {
                if (hitMute)
                {
                    _playerData.TrackMixer.ToggleMute(track.Idx);
                    return;
                }
                if (hitSolo)
                {
                    _playerData.TrackMixer.ToggleSolo(track.Idx);
                    return;
                }
            }
            else if (e.Button == MouseButtons.Right && CanMutateDocument)
            {
                BeginInlineTrackRename(track, e.Location);
            }
        }

        private void TrackHeaderPanel_DoubleClick(object sender, EventArgs e)
        {
            if (_playerData == null || !CanMutateDocument) return;
            Point pt = _trackHeaderPanel.PointToClient(Cursor.Position);
            int idx;
            bool hitMute;
            bool hitSolo;
            if (TryHitTestTrackHeaderButton(pt, out idx, out hitMute, out hitSolo) && !hitMute && !hitSolo)
            {
                BeginInlineTrackRename(_playerData.Tracks.GetTrackAtIndex((uint)idx), pt);
            }
        }

        private void BeginInlineTrackRename(TrackData track, Point headerPoint)
        {
            if (track == null || !CanMutateDocument) return;
            _mSelectedTrack = track;
            _mTextBox.Text = track.TrackName;
            _mTextBox.BackColor = StudioDesignSystem.Lift;
            _mTextBox.ForeColor = StudioDesignSystem.Frost;
            _mTextBox.BorderStyle = BorderStyle.FixedSingle;
            _mTextBox.Left = 6;
            _mTextBox.Top = Math.Max(RulerHeight, Math.Min(Height - 28, RulerHeight + headerPoint.Y - 10));
            _mTextBox.Width = TrackHeaderWidth - 14;
            _mTextBox.BringToFront();
            _mTextBox.Visible = true;
            _mTextBox.Focus();
            _mTextBox.SelectAll();
        }
    }
}
