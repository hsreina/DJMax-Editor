using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using DJMaxEditor.DJMax;
using DJMaxEditor.Editor;
using DJMaxEditor.Modes;
using DJMaxEditor.Preview;
using DJMaxEditor.UI;

namespace DJMaxEditor.Controls.VerticalEditor
{
    /// <summary>
    /// Snapshot of interactive editing overlays (ghost draw cursor, live LN creation preview,
    /// box selection rectangle, hover target, playhead) drawn over the vertical chart grid.
    /// </summary>
    internal sealed class VerticalRenderOverlayState
    {
        public bool HasGhostNote;
        public float GhostX0;
        public float GhostX1;
        public int GhostStartVirtualTick;
        public int GhostVirtualDuration;
        public VsrgLaneColorSlot GhostColorSlot;
        public bool GhostIsOverlay;

        public bool HasSelectionBox;
        public RectangleF SelectionBoxRect;

        public EventData HoveredEvent;
        public bool HoverIsResizeEdge;

        public double PlayheadVirtualTick;
        public bool IsPlaybackActive;
        public int QuantizeDivision = 8;
        public int VirtualTicksPerMeasure = 192 * EventData.VirtualTickSize;
        public VerticalEditLayer ActiveLayer = VerticalEditLayer.Keys;
        public double MaxChartVirtualTick = 192 * EventData.VirtualTickSize * 16;
        public int[] MinimapDensity;
        public int MinimapDensityVersion;
        public bool ShowWaveform;
        public VerticalWaveformSnapshot Waveform;
    }

    /// <summary>
    /// High-refresh-rate GDI+ renderer for the bottom-up vertical VSRG chart editor.
    /// Uses pre-baked opaque 32bppPArgb static chrome/deck caches, an incremental-scroll
    /// pinned-memory waveform underlay buffer, and pre-baked note/label/BGM sprite caches
    /// to sustain 240Hz playback with minimal CPU overhead.
    /// </summary>
    internal sealed class VerticalChartRenderer : IDisposable
    {
        private const float NoteBarHeight = 12f;
        private const float AuxNoteHeight = 9f;
        private const int MaxSpriteCacheEntries = 64;
        private const int MaxLabelCacheEntries = 512;

        // Premultiplied ARGB constants matching the original waveform underlay layering.
        private static readonly int WaveCenterLinePx = PackPArgb(30, 96, 210, 240);
        private static readonly int WaveOuterPx = PackPArgb(42, 54, 196, 232);
        private static readonly int WaveOuterCenterPx = CompositeOverPArgb(WaveCenterLinePx, 42, 54, 196, 232);
        private static readonly int WaveCorePx = CompositeOverPArgb(WaveOuterPx, 74, 118, 236, 255);
        private static readonly int WaveCoreCenterPx = CompositeOverPArgb(WaveOuterCenterPx, 74, 118, 236, 255);

        private readonly Font _headerFont = new Font("Segoe UI Semibold", 8.25f, FontStyle.Bold);
        private readonly Font _measureFont = new Font("Consolas", 8f, FontStyle.Bold);
        private readonly Font _tempoFont = new Font("Consolas", 7.5f, FontStyle.Bold);
        private readonly Font _noteLabelFont = new Font("Consolas", 7f, FontStyle.Regular);
        private readonly StringFormat _centerFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        private readonly StringFormat _rightFormat = new StringFormat
        {
            Alignment = StringAlignment.Far,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };

        // Reusable GDI+ drawing tools (zero per-frame allocations).
        private readonly SolidBrush _fillBrush = new SolidBrush(Color.White);
        private readonly SolidBrush _highlightBrush = new SolidBrush(Color.White);
        private readonly SolidBrush _textBrush = new SolidBrush(Color.White);
        private readonly SolidBrush _tempoAuxBrush = new SolidBrush(Color.FromArgb(220, 168, 118, 255));
        private readonly SolidBrush _marqueeFillBrush = new SolidBrush(Color.FromArgb(42, 78, 224, 255));
        private readonly SolidBrush _minimapThumbFillBrush = new SolidBrush(Color.FromArgb(65, 220, 238, 255));
        private readonly SolidBrush _measureLabelBrush = new SolidBrush(Color.FromArgb(215, 210, 224, 242));
        private readonly SolidBrush _tempoTagBgBrush = new SolidBrush(Color.FromArgb(215, 112, 68, 205));
        private readonly SolidBrush _tempoTagTextBrush = new SolidBrush(Color.White);

        private readonly Pen _strokePen = new Pen(Color.White, 1f);
        private readonly Pen _topSpecPen = new Pen(Color.FromArgb(235, 255, 255, 255), 1f);
        private readonly Pen _darkBorderPen = new Pen(Color.FromArgb(200, 10, 14, 24), 1f);
        private readonly Pen _selBorderPen = new Pen(Color.FromArgb(255, 76, 236, 255), 2f);
        private readonly Pen _hoverBorderPen = new Pen(Color.White, 1.2f);
        private readonly Pen _selWhitePen = new Pen(Color.White, 1.5f);
        private readonly Pen _marqueeBorderPen = new Pen(Color.FromArgb(215, 96, 228, 255), 1.25f);
        private readonly Pen _measurePen = new Pen(Color.FromArgb(145, 200, 218, 244), 1.3f);
        private readonly Pen _beatPen = new Pen(Color.FromArgb(72, 135, 165, 210), 1f);
        private readonly Pen _eighthPen = new Pen(Color.FromArgb(42, 92, 175, 240), 1f);
        private readonly Pen _tripletPen = new Pen(Color.FromArgb(46, 172, 118, 255), 1f);
        private readonly Pen _sixteenthPen = new Pen(Color.FromArgb(38, 232, 175, 86), 1f);
        private readonly Pen _finePen = new Pen(Color.FromArgb(26, 135, 150, 175), 1f);
        private readonly Pen _playheadActiveHaloPen = new Pen(Color.FromArgb(72, 76, 236, 255), 6f);
        private readonly Pen _playheadActiveLinePen = new Pen(Color.FromArgb(255, 76, 236, 255), 2f);
        private readonly Pen _playheadPausedHaloPen = new Pen(Color.FromArgb(72, 255, 92, 118), 6f);
        private readonly Pen _playheadPausedLinePen = new Pen(Color.FromArgb(255, 255, 92, 118), 2f);
        private readonly Pen _minimapThumbBorderPen = new Pen(Color.FromArgb(200, 120, 225, 255), 1.2f);
        private readonly Pen _minimapPlayheadPen = new Pen(Color.FromArgb(255, 255, 92, 118), 1.6f);

        private readonly List<EventData> _layer0 = new List<EventData>(32);
        private readonly List<EventData> _layer1 = new List<EventData>(256);
        private readonly List<EventData> _layer2 = new List<EventData>(32);
        private readonly List<KeyValuePair<EventData, int>> _auxNotes = new List<KeyValuePair<EventData, int>>(256);
        private readonly List<EventData> _tempoEvents = new List<EventData>(32);
        private readonly Dictionary<uint, int> _auxTrackToCol = new Dictionary<uint, int>(32);
        private IReadOnlyList<VerticalAuxColumn> _cachedAuxListRef;
        private int _cachedAuxListCount = -1;
        private int _cachedAuxSignature;

        private readonly ColorMatrix _opacityMatrix = new ColorMatrix();
        private readonly ImageAttributes _opacityAttributes = CreateTileFlipAttributes();
        private readonly ImageAttributes _tileFlipAttributes = CreateTileFlipAttributes();

        // Static opaque surface caches (blitted via CompositingMode.SourceCopy).
        private Bitmap _deckCache;
        private DeckCacheKey _deckCacheKey;
        private Bitmap _headerCache;
        private HeaderCacheKey _headerCacheKey;
        private Bitmap _footerCache;
        private FooterCacheKey _footerCacheKey;
        private Bitmap _minimapBaseCache;
        private MinimapCacheKey _minimapCacheKey;

        // Incremental-scroll pinned 32bppPArgb waveform underlay buffer.
        private int[] _wavePixels;
        private GCHandle _wavePixelsHandle;
        private Bitmap _waveBitmap;
        private int _waveW;
        private int _waveH;
        private int _waveYStart;
        private float _waveBaselineY;
        private VerticalWaveformSnapshot _waveSnapRef;
        private double _wavePixelsPerTick;
        private long _waveOriginRow;
        private bool _waveCacheValid;

        // Pre-baked sprite & label caches (32bppPArgb, blitted with NearestNeighbor).
        private readonly Dictionary<SkinnedHeadKey, Bitmap> _skinnedHeadCache = new Dictionary<SkinnedHeadKey, Bitmap>(16);
        private readonly Dictionary<SkinnedLongKey, CachedLongSlices> _skinnedLongCache = new Dictionary<SkinnedLongKey, CachedLongSlices>(16);
        private readonly Dictionary<SkinnedOverlayKey, Bitmap> _skinnedOverlayCache = new Dictionary<SkinnedOverlayKey, Bitmap>(8);
        private readonly Dictionary<VectorHeadKey, Bitmap> _vectorHeadCache = new Dictionary<VectorHeadKey, Bitmap>(32);
        private readonly Dictionary<KeysoundPillKey, Bitmap> _keysoundPillCache = new Dictionary<KeysoundPillKey, Bitmap>(128);
        private readonly Dictionary<int, Bitmap> _measureLabelCache = new Dictionary<int, Bitmap>(128);
        private readonly Dictionary<int, Bitmap> _tempoTagCache = new Dictionary<int, Bitmap>(32);
        private Bitmap _auxNoteTile;
        private Bitmap _auxSelNoteTile;
        private int _auxTileW;
        private int _auxTileH;

        private RespectVNoteSkin _noteSkin;
        private bool _disposed;

        private static ImageAttributes CreateTileFlipAttributes()
        {
            var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            return attrs;
        }

        internal RespectVNoteSkin NoteSkin
        {
            get { return _noteSkin; }
            set
            {
                if (object.ReferenceEquals(_noteSkin, value)) return;
                _noteSkin = value;
                ClearSkinCaches();
            }
        }

        public void Render(
            Graphics g,
            VerticalEditorLayout layout,
            EditorDocumentContext document,
            IReadOnlyList<EventData> visibleEvents,
            VerticalRenderOverlayState overlay)
        {
            if (g == null || layout == null || layout.CanvasRect.Width <= 10 || layout.CanvasRect.Height <= 10)
            {
                return;
            }

            Rectangle rect = layout.CanvasRect;
            VsrgModeProfile profile = layout.Profile;
            VsrgGameStyle style = profile != null ? profile.GameStyle : VsrgGameStyle.DjmaxRespectV;
            int auxSig = GetCachedAuxSignature(layout.AuxColumns);

            // Axis-aligned rects + pre-baked 1:1 32bppPArgb sprites: NearestNeighbor + HighSpeed
            // produces razor-sharp edges and avoids expensive per-frame GDI+ resampling.
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.CompositingQuality = CompositingQuality.HighSpeed;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // 1. Static background + decks (Ruler gutter, Playable gear deck, Aux/BGM deck) via SourceCopy.
            DrawDecksCached(g, layout, profile, style, auxSig);

            // 2. Clipped scrollable time grid & events.
            RectangleF gridClip = new RectangleF(
                rect.Left,
                layout.GridTop,
                Math.Max(1f, layout.MinimapLeft - rect.Left),
                layout.GridHeight);

            GraphicsState clipState = g.Save();
            try
            {
                g.SetClip(gridClip);
                DrawWaveformUnderlay(g, layout, overlay);
                DrawMeasureAndSnapGrid(g, layout, document, overlay);
                PartitionVisibleEvents(layout, visibleEvents, auxSig);

                // Playable lanes (respecting authentic 8B FX / Side depth order):
                // Layer 0 SideTracks -> Layer 2 FX LN bodies -> Layer 1 Main/Side Keys -> Layer 2 FX Heads.
                RectangleF playableClip = new RectangleF(
                    layout.PlayableLeft - 1f,
                    layout.GridTop,
                    Math.Max(1f, layout.PlayableRight - layout.PlayableLeft + 2f),
                    layout.GridHeight);
                GraphicsState playClip = g.Save();
                try
                {
                    g.SetClip(playableClip, CombineMode.Intersect);
                    DrawPlayableEvents(g, layout, document, profile, style, overlay, _layer0, fxBodiesOnly: false, fxHeadsOnly: false);
                    DrawPlayableEvents(g, layout, document, profile, style, overlay, _layer2, fxBodiesOnly: true, fxHeadsOnly: false);
                    DrawPlayableEvents(g, layout, document, profile, style, overlay, _layer1, fxBodiesOnly: false, fxHeadsOnly: false);
                    DrawPlayableEvents(g, layout, document, profile, style, overlay, _layer2, fxBodiesOnly: false, fxHeadsOnly: true);
                }
                finally
                {
                    g.Restore(playClip);
                }

                // Auxiliary Tempo & BGM columns.
                if (layout.ShowAuxColumns && layout.VisibleAuxWidth > 4f)
                {
                    RectangleF auxClip = new RectangleF(
                        layout.AuxLeft,
                        layout.GridTop,
                        layout.VisibleAuxWidth,
                        layout.GridHeight);
                    GraphicsState auxState = g.Save();
                    try
                    {
                        g.SetClip(auxClip, CombineMode.Intersect);
                        DrawAuxEvents(g, layout, document, overlay);
                    }
                    finally
                    {
                        g.Restore(auxState);
                    }
                }

                // Tempo tags and Stop markers in ruler gutter & grid.
                DrawRulerTempoTags(g, layout);
                DrawStopMarkers(g, layout, document);

                // Ghost draw / live LN creation preview.
                if (overlay.HasGhostNote)
                {
                    DrawGhostNote(g, layout, style, overlay);
                }

                // Horizontal playhead across ruler + playable + aux zones.
                DrawPlayhead(g, layout, overlay);

                // Box selection marquee.
                if (overlay.HasSelectionBox &&
                    overlay.SelectionBoxRect.Width > 1f &&
                    overlay.SelectionBoxRect.Height > 1f)
                {
                    g.FillRectangle(_marqueeFillBrush, overlay.SelectionBoxRect);
                    g.DrawRectangle(_marqueeBorderPen, overlay.SelectionBoxRect.X, overlay.SelectionBoxRect.Y,
                        overlay.SelectionBoxRect.Width, overlay.SelectionBoxRect.Height);
                }
            }
            finally
            {
                g.Restore(clipState);
            }

            // 3. Static top headers, bottom receptor footer, and right density minimap (cached).
            DrawHeadersCached(g, layout, profile, style, overlay.ActiveLayer, auxSig);
            DrawFooterCached(g, layout, profile, style);
            DrawMinimapCached(g, layout, overlay);
        }

        private static void BlitOpaque(Graphics g, Bitmap bmp, int x, int y)
        {
            CompositingMode prev = g.CompositingMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImageUnscaled(bmp, x, y);
            g.CompositingMode = prev;
        }

        private void DrawDecksCached(
            Graphics g,
            VerticalEditorLayout layout,
            VsrgModeProfile profile,
            VsrgGameStyle style,
            int auxSig)
        {
            Rectangle rect = layout.CanvasRect;
            int gridTopInt = (int)Math.Floor(layout.GridTop);
            int gridH = Math.Max(1, (int)Math.Ceiling(layout.BaselineY) - gridTopInt);
            var key = new DeckCacheKey(
                rect.Width,
                gridH,
                profile,
                style,
                layout.ShowAuxColumns,
                layout.HorizontalAuxScrollPx,
                layout.AuxColumns.Count,
                auxSig,
                (int)Math.Round(layout.PlayableLeft - rect.Left),
                (int)Math.Round(layout.PlayableRight - rect.Left),
                (int)Math.Round(layout.AuxLeft - rect.Left),
                (int)Math.Round(layout.AuxRight - rect.Left),
                (int)Math.Round(layout.MinimapLeft - rect.Left));

            if (_deckCache == null || !_deckCacheKey.Equals(key))
            {
                _deckCache?.Dispose();
                _deckCache = new Bitmap(rect.Width, gridH, PixelFormat.Format32bppPArgb);
                _deckCacheKey = key;

                using (Graphics dg = Graphics.FromImage(_deckCache))
                {
                    dg.SmoothingMode = SmoothingMode.None;
                    dg.PixelOffsetMode = PixelOffsetMode.Default;
                    dg.Clear(StudioDesignSystem.Void);
                    dg.TranslateTransform(-rect.Left, -gridTopInt);
                    DrawDecksInto(dg, layout, profile, style);
                }
            }

            BlitOpaque(g, _deckCache, rect.Left, gridTopInt);
        }

        private static void DrawDecksInto(
            Graphics g,
            VerticalEditorLayout layout,
            VsrgModeProfile profile,
            VsrgGameStyle style)
        {
            Rectangle rect = layout.CanvasRect;
            float top = layout.GridTop;
            float h = layout.GridHeight;

            // Ruler gutter background.
            using (var rulerBg = new SolidBrush(Color.FromArgb(255, 16, 20, 30)))
            using (var borderPen = new Pen(Color.FromArgb(255, 36, 46, 66), 1f))
            {
                g.FillRectangle(rulerBg, rect.Left, top, VerticalEditorLayout.RulerWidth, h);
                g.DrawLine(borderPen, rect.Left + VerticalEditorLayout.RulerWidth, top,
                    rect.Left + VerticalEditorLayout.RulerWidth, layout.BaselineY);
            }

            // Playable lanes deck.
            float pw = layout.PlayableRight - layout.PlayableLeft;
            if (pw > 2f && profile != null)
            {
                using (var gearBg = new SolidBrush(Color.FromArgb(255, 11, 15, 24)))
                using (var altTint = new SolidBrush(Color.FromArgb(16, 110, 165, 255)))
                using (var centerTint = new SolidBrush(style == VsrgGameStyle.Ez2OnReboot
                    ? Color.FromArgb(20, 48, 232, 118)
                    : Color.FromArgb(22, 255, 200, 56)))
                using (var sideTint = new SolidBrush(Color.FromArgb(22, 255, 68, 154)))
                using (var divPen = new Pen(Color.FromArgb(65, 86, 112, 154), 1f))
                using (var splitPen = new Pen(style == VsrgGameStyle.DjmaxTrilogy
                    ? Color.FromArgb(150, 228, 185, 92)
                    : (style == VsrgGameStyle.Ez2OnReboot
                        ? Color.FromArgb(145, 255, 82, 132)
                        : Color.FromArgb(145, 82, 198, 255)), 1.5f))
                using (var railPen = new Pen(style == VsrgGameStyle.DjmaxTrilogy
                    ? Color.FromArgb(215, 212, 168, 76)
                    : Color.FromArgb(215, 62, 198, 255), 1.8f))
                {
                    g.FillRectangle(gearBg, layout.PlayableLeft, top, pw, h);

                    int cols = profile.VisualColumnCount;
                    for (int c = 0; c < cols; c++)
                    {
                        float x0 = layout.KeyColumnLeft(c);
                        float w = layout.KeyColumnRight(c) - x0;
                        VsrgLaneSpec lane = FindPrimaryLane(profile, c);
                        if (lane != null && lane.Role == VsrgLaneRole.SideKey)
                        {
                            g.FillRectangle(sideTint, x0, top, w, h);
                        }
                        else if (lane != null && lane.Role == VsrgLaneRole.CenterKey)
                        {
                            g.FillRectangle(centerTint, x0, top, w, h);
                        }
                        else if ((c & 1) == 1)
                        {
                            g.FillRectangle(altTint, x0, top, w, h);
                        }
                    }

                    for (int c = 1; c < cols; c++)
                    {
                        float x = layout.KeyColumnLeft(c);
                        g.DrawLine(profile.SplitAfterColumn == c ? splitPen : divPen, x, top, x, layout.BaselineY);
                    }

                    g.DrawLine(railPen, layout.PlayableLeft, top, layout.PlayableLeft, layout.BaselineY);
                    g.DrawLine(railPen, layout.PlayableRight, top, layout.PlayableRight, layout.BaselineY);
                }
            }

            // Auxiliary / BGM columns deck.
            if (layout.ShowAuxColumns && layout.VisibleAuxWidth > 4f)
            {
                using (var auxBg = new SolidBrush(Color.FromArgb(255, 13, 17, 26)))
                using (var auxAlt = new SolidBrush(Color.FromArgb(12, 160, 180, 215)))
                using (var tempoBg = new SolidBrush(Color.FromArgb(24, 165, 120, 255)))
                using (var divPen = new Pen(Color.FromArgb(46, 80, 100, 134), 1f))
                {
                    g.FillRectangle(auxBg, layout.AuxLeft, top, layout.VisibleAuxWidth, h);

                    GraphicsState st = g.Save();
                    g.SetClip(new RectangleF(layout.AuxLeft, top, layout.VisibleAuxWidth, h));
                    for (int i = 0; i < layout.AuxColumns.Count; i++)
                    {
                        float x0 = layout.AuxColumnLeft(i);
                        float x1 = layout.AuxColumnRight(i);
                        if (x1 < layout.AuxLeft || x0 > layout.AuxRight) continue;
                        if (layout.AuxColumns[i].IsTempoColumn)
                        {
                            g.FillRectangle(tempoBg, x0, top, x1 - x0, h);
                        }
                        else if ((i & 1) == 1)
                        {
                            g.FillRectangle(auxAlt, x0, top, x1 - x0, h);
                        }
                        g.DrawLine(divPen, x1, top, x1, layout.BaselineY);
                    }
                    g.Restore(st);
                }
            }
        }

        private void DrawWaveformUnderlay(
            Graphics g,
            VerticalEditorLayout layout,
            VerticalRenderOverlayState overlay)
        {
            if (overlay == null || !overlay.ShowWaveform || overlay.Waveform == null || !overlay.Waveform.HasAudio)
            {
                return;
            }

            float pw = layout.PlayableRight - layout.PlayableLeft;
            if (pw < 24f || layout.GridHeight < 16f)
            {
                return;
            }

            int w = Math.Max(24, (int)Math.Ceiling(pw));
            int yStart = (int)Math.Ceiling(layout.GridTop);
            int yEnd = (int)Math.Floor(layout.BaselineY);
            int visibleH = yEnd - yStart;
            if (visibleH < 4) return;
            int cacheH = visibleH + 2; // +2 rows so fractional sub-pixel shift never exposes top/bottom gap

            VerticalWaveformSnapshot wf = overlay.Waveform;
            double ppt = Math.Max(1e-6, layout.PixelsPerVirtualTick);
            double originPx = layout.OriginVirtualTick * ppt;
            long baseRow = (long)Math.Floor(originPx);
            double subPx = originPx - baseRow;

            bool needsResize = _waveBitmap == null || _waveW != w || _waveH != cacheH;
            if (needsResize)
            {
                AllocateWaveBuffer(w, cacheH);
            }

            bool fullRebuild = !_waveCacheValid ||
                needsResize ||
                !object.ReferenceEquals(_waveSnapRef, wf) ||
                Math.Abs(_wavePixelsPerTick - ppt) > 1e-9 ||
                _waveYStart != yStart ||
                Math.Abs(_waveBaselineY - layout.BaselineY) > 0.01f;

            if (fullRebuild)
            {
                _waveSnapRef = wf;
                _wavePixelsPerTick = ppt;
                _waveYStart = yStart;
                _waveBaselineY = layout.BaselineY;
                _waveOriginRow = baseRow;
                RasterizeWaveRange(0, cacheH, wf, ppt, baseRow, yStart - 1, layout.BaselineY);
                _waveCacheValid = true;
            }
            else
            {
                long delta = baseRow - _waveOriginRow;
                if (delta != 0)
                {
                    if (Math.Abs(delta) >= cacheH)
                    {
                        _waveOriginRow = baseRow;
                        RasterizeWaveRange(0, cacheH, wf, ppt, baseRow, yStart - 1, layout.BaselineY);
                    }
                    else if (delta > 0)
                    {
                        // Playback advances forward: existing rows shift DOWN by delta, rasterize top delta rows.
                        int shift = (int)delta;
                        Array.Copy(_wavePixels, 0, _wavePixels, shift * w, (cacheH - shift) * w);
                        _waveOriginRow = baseRow;
                        RasterizeWaveRange(0, shift, wf, ppt, baseRow, yStart - 1, layout.BaselineY);
                    }
                    else
                    {
                        // Scrolling backward: existing rows shift UP by -delta, rasterize bottom -delta rows.
                        int shift = (int)(-delta);
                        Array.Copy(_wavePixels, shift * w, _wavePixels, 0, (cacheH - shift) * w);
                        _waveOriginRow = baseRow;
                        RasterizeWaveRange(cacheH - shift, cacheH, wf, ppt, baseRow, yStart - 1, layout.BaselineY);
                    }
                }
            }

            int dstX = (int)Math.Floor(layout.PlayableLeft);
            int dstY = yStart - 1 + (int)Math.Round(subPx);
            g.DrawImageUnscaled(_waveBitmap, dstX, dstY);
        }

        private IReadOnlyList<VerticalAuxColumn> _cachedAuxColsRef;
        private int _cachedAuxColsCount = -1;
        private int _cachedAuxSig;

        private int[] _cachedDensityRef;
        private int _cachedDensityVersion = int.MinValue;
        private int _cachedDensityHash;

        private IDictionary<int, double> _cachedMeasureRatiosRef;
        private int _cachedMeasureRatiosCount = -1;
        private int _cachedDefaultMeasure = -1;
        private readonly List<double> _cachedMeasureStarts = new List<double>(256);

        private void AllocateWaveBuffer(int w, int h)
        {
            ReleaseWaveBuffer(true);
            _waveW = w;
            _waveH = h;
            _wavePixels = new int[w * h];
            _wavePixelsHandle = GCHandle.Alloc(_wavePixels, GCHandleType.Pinned);
            try
            {
                _waveBitmap = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _wavePixelsHandle.AddrOfPinnedObject());
            }
            catch
            {
                if (_wavePixelsHandle.IsAllocated)
                {
                    _wavePixelsHandle.Free();
                }
                _wavePixels = null;
                _waveW = 0;
                _waveH = 0;
                throw;
            }
            _waveCacheValid = false;
        }

        private void ReleaseWaveBuffer(bool disposing = true)
        {
            if (disposing && _waveBitmap != null)
            {
                _waveBitmap.Dispose();
                _waveBitmap = null;
            }
            else if (!disposing)
            {
                _waveBitmap = null;
            }
            if (_wavePixelsHandle.IsAllocated)
            {
                _wavePixelsHandle.Free();
            }
            _wavePixels = null;
            _waveW = 0;
            _waveH = 0;
            _waveCacheValid = false;
        }

        ~VerticalChartRenderer()
        {
            ReleaseWaveBuffer(false);
        }

        private void RasterizeWaveRange(
            int rowStart,
            int rowEnd,
            VerticalWaveformSnapshot wf,
            double ppt,
            long baseRow,
            int yOrigin,
            float baselineY)
        {
            TempoTimeMap timeMap = wf.TimeMap;
            int w = _waveW;
            int[] pixels = _wavePixels;
            int cx = w >> 1;
            float maxHalfW = w * 0.44f;
            double invPpt = 1.0 / ppt;
            double invVtick = 1.0 / EventData.VirtualTickSize;
            double baseTick = baseRow * invPpt;

            for (int r = rowStart; r < rowEnd; r++)
            {
                int rowOff = r * w;
                Array.Clear(pixels, rowOff, w);
                pixels[rowOff + cx] = WaveCenterLinePx;

                int y = yOrigin + r;
                double vtickTop = baseTick + ((baselineY - y) * invPpt);
                double vtickBot = baseTick + ((baselineY - (y + 1)) * invPpt);
                if (vtickTop < 0.0 && vtickBot < 0.0) continue;

                double msBot = timeMap.TickToMs(Math.Max(0.0, vtickBot) * invVtick);
                double msTop = timeMap.TickToMs(Math.Max(0.0, vtickTop) * invVtick);
                float peak = wf.SampleRangePeak(msBot, msTop);
                if (peak <= 0.006f) continue;

                int halfW = (int)(peak * maxHalfW);
                if (halfW < 1) continue;

                int x0 = cx - halfW;
                int x1 = cx + halfW;
                if (x0 < 0) x0 = 0;
                if (x1 >= w) x1 = w - 1;

                int innerW = (int)(halfW * 0.52f);
                if (innerW >= 1)
                {
                    int ix0 = cx - innerW;
                    int ix1 = cx + innerW;
                    if (ix0 < x0) ix0 = x0;
                    if (ix1 > x1) ix1 = x1;

                    int outerPx = WaveOuterPx;
                    int corePx = WaveCorePx;
                    for (int x = x0; x < ix0; x++) pixels[rowOff + x] = outerPx;
                    for (int x = ix0; x <= ix1; x++) pixels[rowOff + x] = corePx;
                    for (int x = ix1 + 1; x <= x1; x++) pixels[rowOff + x] = outerPx;
                    pixels[rowOff + cx] = WaveCoreCenterPx;
                }
                else
                {
                    int outerPx = WaveOuterPx;
                    for (int x = x0; x <= x1; x++) pixels[rowOff + x] = outerPx;
                    pixels[rowOff + cx] = WaveOuterCenterPx;
                }
            }
        }

        private void DrawMeasureAndSnapGrid(
            Graphics g,
            VerticalEditorLayout layout,
            EditorDocumentContext document,
            VerticalRenderOverlayState overlay)
        {
            double bottomTick = Math.Max(0.0, layout.BottomVisibleVirtualTick);
            double topTick = Math.Max(bottomTick + 1.0, layout.TopVisibleVirtualTick);
            int defaultMeasure = overlay.VirtualTicksPerMeasure > 0
                ? overlay.VirtualTicksPerMeasure
                : 192 * EventData.VirtualTickSize;
            int snapDiv = Math.Max(1, overlay.QuantizeDivision);
            var ratios = document?.Model?.BmsMetadata?.MeasureLengthRatios;

            float lineRight = (layout.ShowAuxColumns && layout.VisibleAuxWidth > 4f)
                ? layout.AuxRight
                : layout.PlayableRight;
            float lineLeft = layout.PlayableLeft;
            int labelLeft = layout.CanvasRect.Left + 2;

            double measureStart = 0.0;
            int measureIndex = 0;

            if (ratios == null || ratios.Count == 0)
            {
                measureIndex = Math.Max(0, (int)Math.Floor(bottomTick / defaultMeasure));
                measureStart = measureIndex * (double)defaultMeasure;
            }
            else
            {
                EnsureMeasureStartCache(ratios, defaultMeasure, topTick + defaultMeasure);
                measureIndex = FindFirstMeasureIndexAtOrBefore(_cachedMeasureStarts, bottomTick);
                measureStart = measureIndex < _cachedMeasureStarts.Count
                    ? _cachedMeasureStarts[measureIndex]
                    : 0.0;
            }

            int safety = 0;
            while (measureStart <= topTick + defaultMeasure && safety++ < 4096)
            {
                double ratio = 1.0;
                if (ratios != null && ratios.TryGetValue(measureIndex, out double custom) && custom > 0.0 && custom <= 16.0)
                {
                    ratio = custom;
                }
                double measureLen = defaultMeasure * ratio;
                double measureEnd = measureStart + measureLen;

                if (measureEnd >= bottomTick - measureLen)
                {
                    float my = layout.TickToY(measureStart);
                    if (my >= layout.GridTop - 10f && my <= layout.BaselineY + 4f)
                    {
                        g.DrawLine(_measurePen, lineLeft, my, lineRight, my);
                        Bitmap measureBmp = GetOrCreateMeasureLabel(measureIndex);
                        g.DrawImageUnscaled(measureBmp, labelLeft, (int)Math.Round(my - 9f));
                    }

                    // Subdivisions inside this measure (skip when lines are closer than 5 px).
                    double stepTicks = defaultMeasure / (double)snapDiv;
                    double stepPx = stepTicks * layout.PixelsPerVirtualTick;
                    int effectiveDiv = snapDiv;
                    while (stepPx < 5.0 && effectiveDiv > 4)
                    {
                        effectiveDiv = Math.Max(4, effectiveDiv / 2);
                        stepTicks = defaultMeasure / (double)effectiveDiv;
                        stepPx = stepTicks * layout.PixelsPerVirtualTick;
                    }

                    if (stepPx >= 4.0)
                    {
                        int maxSteps = (int)Math.Ceiling(measureLen / Math.Max(1.0, stepTicks));
                        for (int s = 1; s < maxSteps; s++)
                        {
                            double tick = measureStart + s * stepTicks;
                            if (tick >= measureEnd - 0.5) break;
                            float y = layout.TickToY(tick);
                            if (y < layout.GridTop || y > layout.BaselineY) continue;

                            Pen p = PickSubdivisionPen(s, effectiveDiv);
                            g.DrawLine(p, lineLeft, y, lineRight, y);
                        }
                    }
                }

                measureStart = measureEnd;
                measureIndex++;
            }
        }

        private Pen PickSubdivisionPen(int stepIndex, int division)
        {
            if (division % 4 == 0 && (stepIndex * 4) % division == 0) return _beatPen;
            if (division % 8 == 0 && (stepIndex * 8) % division == 0) return _eighthPen;
            if (division % 3 == 0 && (stepIndex * 3) % division != 0 && (stepIndex * 12) % division == 0) return _tripletPen;
            if (division % 12 == 0 && (stepIndex * 12) % division == 0) return _tripletPen;
            if (division % 16 == 0 && (stepIndex * 16) % division == 0) return _sixteenthPen;
            return _finePen;
        }

        private Bitmap GetOrCreateMeasureLabel(int measureIndex)
        {
            Bitmap bmp;
            if (_measureLabelCache.TryGetValue(measureIndex, out bmp))
            {
                return bmp;
            }
            if (_measureLabelCache.Count >= MaxLabelCacheEntries)
            {
                DisposeBitmapDictionary(_measureLabelCache);
            }
            int w = Math.Max(16, (int)(VerticalEditorLayout.RulerWidth - 8f));
            const int h = 16;
            bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics lg = Graphics.FromImage(bmp))
            {
                lg.Clear(Color.Transparent);
                lg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                lg.DrawString(
                    measureIndex.ToString("000", CultureInfo.InvariantCulture),
                    _measureFont,
                    _measureLabelBrush,
                    new RectangleF(0f, 0f, w, h),
                    _rightFormat);
            }
            _measureLabelCache[measureIndex] = bmp;
            return bmp;
        }

        private void EnsureAuxLookup(IReadOnlyList<VerticalAuxColumn> auxColumns, int auxSig)
        {
            if (object.ReferenceEquals(_cachedAuxListRef, auxColumns) &&
                _cachedAuxListCount == auxColumns.Count &&
                _cachedAuxSignature == auxSig)
            {
                return;
            }
            _cachedAuxListRef = auxColumns;
            _cachedAuxListCount = auxColumns.Count;
            _cachedAuxSignature = auxSig;
            _auxTrackToCol.Clear();
            for (int a = 0; a < auxColumns.Count; a++)
            {
                if (!auxColumns[a].IsTempoColumn && !_auxTrackToCol.ContainsKey(auxColumns[a].TrackIdx))
                {
                    _auxTrackToCol[auxColumns[a].TrackIdx] = a;
                }
            }
        }

        private void PartitionVisibleEvents(VerticalEditorLayout layout, IReadOnlyList<EventData> visibleEvents, int auxSig)
        {
            _layer0.Clear();
            _layer1.Clear();
            _layer2.Clear();
            _auxNotes.Clear();
            _tempoEvents.Clear();

            if (visibleEvents == null || visibleEvents.Count == 0) return;

            VsrgModeProfile profile = layout.Profile;
            bool showAux = layout.ShowAuxColumns && layout.AuxColumns.Count > 0;
            if (showAux)
            {
                EnsureAuxLookup(layout.AuxColumns, auxSig);
            }

            for (int i = 0; i < visibleEvents.Count; i++)
            {
                EventData ev = visibleEvents[i];
                if (ev == null) continue;

                if (ev.EventType == EventType.Tempo)
                {
                    _tempoEvents.Add(ev);
                    continue;
                }
                if (ev.EventType != EventType.Note)
                {
                    continue;
                }

                if (profile != null && profile.TryGetLaneByTrack(ev.TrackId, out VsrgLaneSpec lane))
                {
                    if (lane.RenderLayer == 0) _layer0.Add(ev);
                    else if (lane.RenderLayer == 2) _layer2.Add(ev);
                    else _layer1.Add(ev);
                }
                else if (showAux && _auxTrackToCol.TryGetValue(ev.TrackId, out int auxCol))
                {
                    _auxNotes.Add(new KeyValuePair<EventData, int>(ev, auxCol));
                }
            }
        }

        private void DrawPlayableEvents(
            Graphics g,
            VerticalEditorLayout layout,
            EditorDocumentContext document,
            VsrgModeProfile profile,
            VsrgGameStyle style,
            VerticalRenderOverlayState overlay,
            List<EventData> events,
            bool fxBodiesOnly,
            bool fxHeadsOnly)
        {
            if (profile == null || events.Count == 0) return;

            bool hasSelection = document != null && document.Selection.Count > 0;
            EventData hoveredEvent = overlay.HoveredEvent;

            for (int i = 0; i < events.Count; i++)
            {
                EventData ev = events[i];
                VsrgLaneSpec lane;
                if (!profile.TryGetLaneByTrack(ev.TrackId, out lane)) continue;

                float x0 = layout.KeyColumnLeft(lane.ColumnStart);
                float x1 = layout.KeyColumnLeft(lane.ColumnStart + lane.ColumnSpan);
                float w = x1 - x0;
                if (w <= 2f) continue;

                bool isLong = profile.IsLongNote(ev);
                float headY = layout.TickToY(ev.VirtualTick);
                float tailY = isLong ? layout.TickToY(ev.VirtualTick + ev.VirtualDuration) : headY;
                bool selected = hasSelection && document.Selection.Contains(ev);
                bool hovered = object.ReferenceEquals(hoveredEvent, ev);

                Color primary = PrimaryColorFor(style, lane.ColorSlot);
                Color highlight = HighlightColorFor(style, lane.ColorSlot);

                if (lane.Role == VsrgLaneRole.SideTrack)
                {
                    DrawSideEvent(g, x0, w, headY, tailY, primary, highlight, selected, hovered, lane.ColumnStart == 0);
                }
                else if (lane.Role == VsrgLaneRole.FxTrigger)
                {
                    DrawFxEvent(g, x0, w, headY, tailY, isLong, primary, highlight, selected, hovered, fxBodiesOnly, fxHeadsOnly, lane.ColumnStart == 0);
                }
                else
                {
                    DrawKeyEvent(g, x0, w, headY, tailY, isLong, ev, primary, highlight, selected, hovered, style, profile.VisualColumnCount, lane.ColumnStart);
                }
            }
        }

        private void DrawSideEvent(
            Graphics g,
            float x0,
            float w,
            float headY,
            float tailY,
            Color primary,
            Color highlight,
            bool selected,
            bool hovered,
            bool isLeft)
        {
            float rx = x0 + 2f;
            float rw = Math.Max(4f, w - 4f);
            float top = Math.Min(headY - NoteBarHeight * 0.5f, tailY);
            float bottom = headY;
            float h = Math.Max(NoteBarHeight * 0.75f, bottom - top);

            _fillBrush.Color = Color.FromArgb(selected ? 115 : 64, primary);
            g.FillRectangle(_fillBrush, rx, top, rw, h);
            _strokePen.Color = selected ? Color.White : Color.FromArgb(hovered ? 245 : 195, highlight);
            _strokePen.Width = selected ? 2f : 1.5f;
            g.DrawRectangle(_strokePen, rx, top, rw, h);

            Bitmap sideSprite = _noteSkin != null ? (isLeft ? _noteSkin.SideLeft : _noteSkin.SideRight) : null;
            if (sideSprite != null)
            {
                float capH = Math.Max(8f, Math.Min(18f, rw * (sideSprite.Height / (float)Math.Max(1, sideSprite.Width))));
                int iw = Math.Max(4, (int)Math.Round(rw));
                int ih = Math.Max(4, (int)Math.Round(capH));
                Bitmap cached = GetOrCreateSkinnedOverlay(sideSprite, iw, ih, 245);
                g.DrawImageUnscaled(cached, (int)Math.Round(rx), (int)Math.Round(headY - ih));
            }
            else
            {
                _highlightBrush.Color = Color.FromArgb(225, highlight);
                g.FillRectangle(_highlightBrush, rx, headY - 3f, rw, 6f);
            }
        }

        private void DrawFxEvent(
            Graphics g,
            float x0,
            float w,
            float headY,
            float tailY,
            bool isLong,
            Color primary,
            Color highlight,
            bool selected,
            bool hovered,
            bool bodiesOnly,
            bool headsOnly,
            bool isLeft)
        {
            float rx = x0 + 2.5f;
            float rw = Math.Max(6f, w - 5f);

            if (!headsOnly && isLong)
            {
                float bodyH = headY - tailY;
                if (bodyH > 1f)
                {
                    _fillBrush.Color = Color.FromArgb(selected ? 102 : 56, primary);
                    g.FillRectangle(_fillBrush, rx + 3f, tailY, Math.Max(2f, rw - 6f), bodyH);
                    _strokePen.Color = selected ? Color.White : Color.FromArgb(195, highlight);
                    _strokePen.Width = 1.6f;
                    g.DrawLine(_strokePen, rx + 3f, tailY, rx + 3f, headY);
                    g.DrawLine(_strokePen, rx + rw - 3f, tailY, rx + rw - 3f, headY);
                    g.DrawLine(_strokePen, rx + 3f, tailY, rx + rw - 3f, tailY);
                }
            }

            if (bodiesOnly) return;

            Bitmap fxSprite = _noteSkin != null ? (isLeft ? _noteSkin.FxLeft : _noteSkin.FxRight) : null;
            if (fxSprite != null)
            {
                float barH = Math.Max(NoteBarHeight * 0.9f, Math.Min(22f, rw * (fxSprite.Height / (float)Math.Max(1, fxSprite.Width))));
                int iw = Math.Max(6, (int)Math.Round(rw));
                int ih = Math.Max(6, (int)Math.Round(barH));
                int ix = (int)Math.Round(rx);
                int iy = (int)Math.Round(headY - ih);
                Bitmap cached = GetOrCreateSkinnedOverlay(fxSprite, iw, ih, 245);
                g.DrawImageUnscaled(cached, ix, iy);
                if (selected || hovered)
                {
                    _strokePen.Color = selected ? Color.White : highlight;
                    _strokePen.Width = selected ? 2f : 1.2f;
                    g.DrawRectangle(_strokePen, ix, iy, iw, ih);
                }
                return;
            }

            float vBarH = NoteBarHeight * 0.85f;
            float vBy = headY - vBarH;
            _fillBrush.Color = Color.FromArgb(205, primary);
            g.FillRectangle(_fillBrush, rx, vBy, rw, vBarH);
            _highlightBrush.Color = Color.FromArgb(225, highlight);
            g.FillRectangle(_highlightBrush, rx, vBy, rw, Math.Max(2f, vBarH * 0.35f));
            _strokePen.Color = selected ? Color.White : (hovered ? highlight : Color.FromArgb(235, 255, 225, 225));
            _strokePen.Width = selected ? 2f : 1.2f;
            g.DrawRectangle(_strokePen, rx, vBy, rw, vBarH);
        }

        private void DrawKeyEvent(
            Graphics g,
            float x0,
            float w,
            float headY,
            float tailY,
            bool isLong,
            EventData ev,
            Color primary,
            Color highlight,
            bool selected,
            bool hovered,
            VsrgGameStyle style,
            int visualColumnCount,
            int columnIndex)
        {
            float padX = style == VsrgGameStyle.Ez2OnReboot ? 2f : 3f;
            float rx = x0 + padX;
            float rw = Math.Max(4f, w - padX * 2f);
            int irx = (int)Math.Round(rx);
            int irw = Math.Max(4, (int)Math.Round(rw));

            RespectVNoteSpriteEntry singleEntry = null;
            RespectVNoteSpriteEntry longEntry = null;
            bool useSkin = _noteSkin != null &&
                _noteSkin.TryGetTrackSprites(visualColumnCount, columnIndex, out singleEntry, out longEntry) &&
                singleEntry != null && singleEntry.Bitmap != null;

            if (useSkin)
            {
                float aspectH = singleEntry.W > 0.1f ? rw * (singleEntry.H / singleEntry.W) : NoteBarHeight;
                float drawH = Math.Max(NoteBarHeight, Math.Min(Math.Max(NoteBarHeight + 6f, rw * 0.48f), aspectH));
                int idrawH = Math.Max((int)NoteBarHeight, (int)Math.Round(drawH));
                int ihy = (int)Math.Round(headY - idrawH);

                if (isLong)
                {
                    float bodyBottom = headY - idrawH * 0.25f;
                    float bodyH = bodyBottom - tailY;
                    if (bodyH > 1f)
                    {
                        if (longEntry != null && longEntry.Bitmap != null)
                        {
                            DrawCachedVerticalNineSlice(
                                g,
                                longEntry.Bitmap,
                                irx,
                                (int)Math.Round(tailY),
                                irw,
                                Math.Max(1, (int)Math.Round(bodyH)),
                                longEntry.BorderTop,
                                longEntry.BorderBottom);
                        }
                        else
                        {
                            float bodyPad = Math.Max(2f, rw * 0.12f);
                            _fillBrush.Color = Color.FromArgb(selected ? 205 : 155, primary);
                            g.FillRectangle(_fillBrush, rx + bodyPad, tailY, Math.Max(2f, rw - bodyPad * 2f), bodyH);
                        }
                        if (selected)
                        {
                            _strokePen.Color = Color.FromArgb(220, 76, 236, 255);
                            _strokePen.Width = 1.5f;
                            g.DrawRectangle(_strokePen, irx + 1, tailY, Math.Max(2, irw - 2), bodyH);
                        }
                    }

                    // Crisp top resize cap bar for accurate LN end dragging.
                    _highlightBrush.Color = selected ? Color.FromArgb(255, 96, 238, 255) : Color.FromArgb(230, highlight);
                    g.FillRectangle(_highlightBrush, irx + 1, tailY - 2f, Math.Max(2, irw - 2), 4f);
                }

                Bitmap headBmp = GetOrCreateSkinnedHead(singleEntry.Bitmap, irw, idrawH);
                g.DrawImageUnscaled(headBmp, irx, ihy);

                if (selected)
                {
                    _fillBrush.Color = Color.FromArgb(52, 76, 236, 255);
                    g.FillRectangle(_fillBrush, irx, ihy, irw, idrawH);
                    g.DrawRectangle(_selBorderPen, irx, ihy, irw, idrawH);
                }
                else if (hovered)
                {
                    g.DrawRectangle(_hoverBorderPen, irx, ihy, irw, idrawH);
                }

                // Draw keysound ID with a pre-baked dark pill sprite (zero per-frame DrawString).
                if (irw >= 30 && ev.Instrument != null && ev.Instrument.InsNum > 0)
                {
                    int maxPillW = Math.Max(18, irw - 4);
                    int pillH = Math.Min(idrawH - 2, 11);
                    if (pillH >= 7)
                    {
                        Bitmap pillBmp = GetOrCreateKeysoundPill(ev.Instrument.InsNum, darkPill: true, maxPillW, pillH);
                        int pillX = irx + ((irw - pillBmp.Width) >> 1);
                        int pillY = ihy + ((idrawH - pillBmp.Height) >> 1);
                        g.DrawImageUnscaled(pillBmp, pillX, pillY);
                    }
                }
                return;
            }

            int barH = (int)NoteBarHeight;

            if (isLong)
            {
                float bodyPad = Math.Max(2f, rw * 0.12f);
                float bx = rx + bodyPad;
                float bw = Math.Max(2f, rw - bodyPad * 2f);
                float bodyH = headY - tailY;
                if (bodyH > 1f)
                {
                    _fillBrush.Color = Color.FromArgb(selected ? 205 : 152, primary);
                    g.FillRectangle(_fillBrush, bx, tailY, bw, bodyH);
                    _highlightBrush.Color = Color.FromArgb(selected ? 140 : 90, highlight);
                    float cw = Math.Max(1f, bw * 0.4f);
                    g.FillRectangle(_highlightBrush, bx + (bw - cw) * 0.5f, tailY, cw, bodyH);
                    _strokePen.Color = selected ? Color.White : Color.FromArgb(215, highlight);
                    _strokePen.Width = selected ? 1.5f : 1f;
                    g.DrawLine(_strokePen, bx, tailY, bx, headY);
                    g.DrawLine(_strokePen, bx + bw, tailY, bx + bw, headY);
                }

                // Top resize cap bar.
                _highlightBrush.Color = selected ? Color.FromArgb(255, 96, 238, 255) : Color.FromArgb(230, highlight);
                g.FillRectangle(_highlightBrush, bx - 1f, tailY - 2.5f, bw + 2f, 5f);
            }

            // Head bar aligned with bottom edge right on the exact event tick (headY), blitted via SourceCopy.
            int ivHy = (int)Math.Round(headY - barH);
            byte borderState = selected ? (byte)2 : (hovered ? (byte)1 : (byte)0);
            Bitmap vecHead = GetOrCreateVectorHead(primary, highlight, irw, barH, borderState);
            BlitOpaque(g, vecHead, irx, ivHy);

            // Draw keysound ID subtly using pre-baked label sprite when lane is spacious enough.
            if (irw >= 32 && ev.Instrument != null && ev.Instrument.InsNum > 0)
            {
                Bitmap idBmp = GetOrCreateKeysoundPill(ev.Instrument.InsNum, darkPill: false, irw, barH);
                int ix = irx + ((irw - idBmp.Width) >> 1);
                int iy = ivHy + ((barH - idBmp.Height) >> 1);
                g.DrawImageUnscaled(idBmp, ix, iy);
            }
        }

        private Bitmap GetOrCreateSkinnedHead(Bitmap src, int w, int h)
        {
            var key = new SkinnedHeadKey(src, w, h);
            Bitmap cached;
            if (_skinnedHeadCache.TryGetValue(key, out cached))
            {
                return cached;
            }
            if (_skinnedHeadCache.Count >= MaxSpriteCacheEntries)
            {
                DisposeBitmapDictionary(_skinnedHeadCache);
            }
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics sg = Graphics.FromImage(bmp))
            {
                sg.Clear(Color.Transparent);
                sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var pts = new[] { new PointF(0f, 0f), new PointF(w, 0f), new PointF(0f, h) };
                sg.DrawImage(src, pts, new RectangleF(0f, 0f, src.Width, src.Height), GraphicsUnit.Pixel, _tileFlipAttributes);
            }
            _skinnedHeadCache[key] = bmp;
            return bmp;
        }

        private Bitmap GetOrCreateSkinnedOverlay(Bitmap src, int w, int h, byte alphaByte)
        {
            var key = new SkinnedOverlayKey(src, w, h, alphaByte);
            Bitmap cached;
            if (_skinnedOverlayCache.TryGetValue(key, out cached))
            {
                return cached;
            }
            if (_skinnedOverlayCache.Count >= MaxSpriteCacheEntries)
            {
                DisposeBitmapDictionary(_skinnedOverlayCache);
            }
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics sg = Graphics.FromImage(bmp))
            {
                sg.Clear(Color.Transparent);
                sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var pts = new[] { new PointF(0f, 0f), new PointF(w, 0f), new PointF(0f, h) };
                _opacityMatrix.Matrix33 = alphaByte / 255f;
                _opacityAttributes.SetColorMatrix(_opacityMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                sg.DrawImage(src, pts, new RectangleF(0f, 0f, src.Width, src.Height), GraphicsUnit.Pixel, _opacityAttributes);
            }
            _skinnedOverlayCache[key] = bmp;
            return bmp;
        }

        private void DrawCachedVerticalNineSlice(
            Graphics g,
            Bitmap bmp,
            int x,
            int y,
            int w,
            int h,
            float borderTopPx,
            float borderBottomPx)
        {
            if (bmp == null || w <= 1 || h <= 1) return;

            CachedLongSlices slices = GetOrCreateSkinnedLong(bmp, w, borderTopPx, borderBottomPx);
            int dstTop = Math.Min((int)(h * 0.4f), slices.CapTopHeight);
            int dstBot = Math.Min((int)(h * 0.4f), slices.CapBottomHeight);
            int dstMid = Math.Max(0, h - dstTop - dstBot);

            PixelOffsetMode prevOffset = g.PixelOffsetMode;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            try
            {
                if (dstTop > 0 && slices.TopCap != null)
                {
                    if (dstTop == slices.TopCap.Height)
                    {
                        g.DrawImageUnscaled(slices.TopCap, x, y);
                    }
                    else
                    {
                        g.DrawImage(
                            slices.TopCap,
                            new Rectangle(x, y, w, dstTop),
                            0, 0, slices.TopCap.Width, slices.TopCap.Height,
                            GraphicsUnit.Pixel,
                            _tileFlipAttributes);
                    }
                }
                if (dstMid > 0 && slices.MidStrip != null)
                {
                    g.DrawImage(
                        slices.MidStrip,
                        new Rectangle(x, y + dstTop, w, dstMid),
                        0, 0, slices.MidStrip.Width, slices.MidStrip.Height,
                        GraphicsUnit.Pixel,
                        _tileFlipAttributes);
                }
                if (dstBot > 0 && slices.BottomCap != null)
                {
                    int botY = y + dstTop + dstMid;
                    if (dstBot == slices.BottomCap.Height)
                    {
                        g.DrawImageUnscaled(slices.BottomCap, x, botY);
                    }
                    else
                    {
                        g.DrawImage(
                            slices.BottomCap,
                            new Rectangle(x, botY, w, dstBot),
                            0, 0, slices.BottomCap.Width, slices.BottomCap.Height,
                            GraphicsUnit.Pixel,
                            _tileFlipAttributes);
                    }
                }
            }
            finally
            {
                g.PixelOffsetMode = prevOffset;
            }
        }

        private CachedLongSlices GetOrCreateSkinnedLong(Bitmap src, int w, float borderTopPx, float borderBottomPx)
        {
            var key = new SkinnedLongKey(src, w);
            CachedLongSlices cached;
            if (_skinnedLongCache.TryGetValue(key, out cached))
            {
                return cached;
            }
            if (_skinnedLongCache.Count >= MaxSpriteCacheEntries)
            {
                DisposeLongCache();
            }

            float srcW = src.Width;
            float srcH = src.Height;
            float bt = Math.Max(0f, Math.Min(srcH * 0.4f, borderTopPx));
            float bb = Math.Max(0f, Math.Min(srcH * 0.4f, borderBottomPx));
            if (bt < 1f && bb < 1f)
            {
                bt = srcH * 0.18f;
                bb = srcH * 0.18f;
            }
            float srcMidH = Math.Max(1f, srcH - bt - bb);
            float scaleX = w / Math.Max(1f, srcW);
            int capTopH = bt > 0.5f ? Math.Max(1, (int)Math.Round(bt * scaleX)) : 0;
            int capBotH = bb > 0.5f ? Math.Max(1, (int)Math.Round(bb * scaleX)) : 0;
            int midH = Math.Max(1, Math.Min(64, (int)Math.Round(srcMidH)));

            Bitmap topBmp = capTopH > 0 ? BakeSlice(src, new RectangleF(0f, 0f, srcW, bt), w, capTopH) : null;
            Bitmap midBmp = BakeSlice(src, new RectangleF(0f, bt, srcW, srcMidH), w, midH);
            Bitmap botBmp = capBotH > 0 ? BakeSlice(src, new RectangleF(0f, srcH - bb, srcW, bb), w, capBotH) : null;

            cached = new CachedLongSlices(topBmp, midBmp, botBmp, capTopH, capBotH);
            _skinnedLongCache[key] = cached;
            return cached;
        }

        private Bitmap BakeSlice(Bitmap src, RectangleF srcRect, int dstW, int dstH)
        {
            var bmp = new Bitmap(dstW, dstH, PixelFormat.Format32bppPArgb);
            using (Graphics sg = Graphics.FromImage(bmp))
            {
                sg.Clear(Color.Transparent);
                sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var pts = new[] { new PointF(0f, 0f), new PointF(dstW, 0f), new PointF(0f, dstH) };
                sg.DrawImage(src, pts, srcRect, GraphicsUnit.Pixel, _tileFlipAttributes);
            }
            return bmp;
        }

        private Bitmap GetOrCreateVectorHead(Color primary, Color highlight, int w, int h, byte borderState)
        {
            var key = new VectorHeadKey(primary.ToArgb(), highlight.ToArgb(), w, h, borderState);
            Bitmap cached;
            if (_vectorHeadCache.TryGetValue(key, out cached))
            {
                return cached;
            }
            if (_vectorHeadCache.Count >= MaxSpriteCacheEntries)
            {
                DisposeBitmapDictionary(_vectorHeadCache);
            }

            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics vg = Graphics.FromImage(bmp))
            using (var priBrush = new SolidBrush(primary))
            using (var hiBrush = new SolidBrush(highlight))
            {
                vg.SmoothingMode = SmoothingMode.None;
                vg.FillRectangle(priBrush, 0, 0, w, h);
                if (w > 2)
                {
                    vg.FillRectangle(hiBrush, 1, 1, w - 2, Math.Min(3, h - 1));
                    vg.DrawLine(_topSpecPen, 1, 1, w - 1, 1);
                }
                Pen outline = borderState == 2 ? _selBorderPen : (borderState == 1 ? _hoverBorderPen : _darkBorderPen);
                vg.DrawRectangle(outline, 0, 0, w - 1, h - 1);
            }
            _vectorHeadCache[key] = bmp;
            return bmp;
        }

        private Bitmap GetOrCreateKeysoundPill(ushort insNum, bool darkPill, int maxWidth, int height)
        {
            int widthCap = Math.Min(64, maxWidth);
            var key = new KeysoundPillKey(insNum, darkPill, widthCap, height);
            Bitmap cached;
            if (_keysoundPillCache.TryGetValue(key, out cached))
            {
                return cached;
            }
            if (_keysoundPillCache.Count >= MaxLabelCacheEntries)
            {
                DisposeBitmapDictionary(_keysoundPillCache);
            }

            string idText = insNum.ToString(CultureInfo.InvariantCulture);
            int pillW = darkPill
                ? Math.Min(widthCap, Math.Max(18, (int)Math.Ceiling(idText.Length * 6.5f + 6f)))
                : Math.Min(widthCap, Math.Max(18, (int)Math.Ceiling(idText.Length * 6.5f + 4f)));
            int pillH = Math.Max(7, height);

            var bmp = new Bitmap(pillW, pillH, PixelFormat.Format32bppPArgb);
            using (Graphics pg = Graphics.FromImage(bmp))
            {
                pg.Clear(Color.Transparent);
                pg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                if (darkPill)
                {
                    using (var bg = new SolidBrush(Color.FromArgb(165, 8, 12, 20)))
                    using (var fg = new SolidBrush(Color.FromArgb(245, 240, 248, 255)))
                    {
                        pg.FillRectangle(bg, 0, 0, pillW, pillH);
                        pg.DrawString(idText, _noteLabelFont, fg, new RectangleF(0f, 0f, pillW, pillH), _centerFormat);
                    }
                }
                else
                {
                    using (var fg = new SolidBrush(Color.FromArgb(210, 14, 18, 28)))
                    {
                        pg.DrawString(idText, _noteLabelFont, fg, new RectangleF(0f, 0f, pillW, pillH), _centerFormat);
                    }
                }
            }
            _keysoundPillCache[key] = bmp;
            return bmp;
        }

        private void EnsureAuxNoteTiles(int w, int h)
        {
            if (_auxNoteTile != null && _auxSelNoteTile != null && _auxTileW == w && _auxTileH == h)
            {
                return;
            }
            _auxNoteTile?.Dispose();
            _auxSelNoteTile?.Dispose();
            _auxTileW = w;
            _auxTileH = h;

            // Pre-composite against aux deck base (13, 17, 26) so BGM tiles are 100% opaque SourceCopy blits.
            _auxNoteTile = BakeAuxTile(w, h, Color.FromArgb(190, 92, 134, 182));
            _auxSelNoteTile = BakeAuxTile(w, h, Color.FromArgb(240, 82, 224, 255));
        }

        private static Bitmap BakeAuxTile(int w, int h, Color fillColor)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics ag = Graphics.FromImage(bmp))
            using (var fill = new SolidBrush(fillColor))
            using (var border = new Pen(Color.FromArgb(200, 16, 22, 34), 1f))
            {
                ag.SmoothingMode = SmoothingMode.None;
                ag.Clear(Color.FromArgb(255, 13, 17, 26));
                ag.FillRectangle(fill, 0, 0, w, h);
                ag.DrawRectangle(border, 0, 0, w - 1, h - 1);
            }
            return bmp;
        }

        private void DrawAuxEvents(
            Graphics g,
            VerticalEditorLayout layout,
            EditorDocumentContext document,
            VerticalRenderOverlayState overlay)
        {
            bool hasSelection = document != null && document.Selection.Count > 0;

            // Tempo markers in Tempo column (aux index 0 if IsTempoColumn).
            int tempoColIdx = -1;
            for (int i = 0; i < layout.AuxColumns.Count; i++)
            {
                if (layout.AuxColumns[i].IsTempoColumn)
                {
                    tempoColIdx = i;
                    break;
                }
            }

            if (tempoColIdx >= 0 && _tempoEvents.Count > 0)
            {
                float tx0 = layout.AuxColumnLeft(tempoColIdx) + 2f;
                float tw = Math.Max(4f, (layout.AuxColumnRight(tempoColIdx) - layout.AuxColumnLeft(tempoColIdx)) - 4f);
                for (int i = 0; i < _tempoEvents.Count; i++)
                {
                    EventData ev = _tempoEvents[i];
                    float y = layout.TickToY(ev.VirtualTick);
                    var r = new RectangleF(tx0, y - AuxNoteHeight, tw, AuxNoteHeight);
                    g.FillRectangle(_tempoAuxBrush, r);
                    if (hasSelection && document.Selection.Contains(ev))
                    {
                        g.DrawRectangle(_selWhitePen, r.X, r.Y, r.Width, r.Height);
                    }
                }
            }

            // BGM / keysound events via pre-baked opaque SourceCopy tiles.
            if (_auxNotes.Count == 0) return;

            int tileW = Math.Max(4, (int)Math.Round(VerticalEditorLayout.DefaultAuxColumnWidth - 4f));
            int tileH = (int)AuxNoteHeight;
            EnsureAuxNoteTiles(tileW, tileH);

            float auxLeft = layout.AuxLeft;
            float auxRight = layout.AuxRight;
            CompositingMode prevComp = g.CompositingMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            try
            {
                for (int i = 0; i < _auxNotes.Count; i++)
                {
                    EventData ev = _auxNotes[i].Key;
                    int col = _auxNotes[i].Value;
                    float x0 = layout.AuxColumnLeft(col) + 2f;
                    if (x0 + tileW < auxLeft || x0 > auxRight) continue;

                    int iy = (int)Math.Round(layout.TickToY(ev.VirtualTick) - tileH);
                    bool selected = hasSelection && document.Selection.Contains(ev);
                    g.DrawImageUnscaled(selected ? _auxSelNoteTile : _auxNoteTile, (int)Math.Round(x0), iy);
                }
            }
            finally
            {
                g.CompositingMode = prevComp;
            }
        }

        private void DrawRulerTempoTags(Graphics g, VerticalEditorLayout layout)
        {
            if (_tempoEvents.Count == 0) return;

            int rx = layout.CanvasRect.Left + 3;
            for (int i = 0; i < _tempoEvents.Count; i++)
            {
                EventData ev = _tempoEvents[i];
                float y = layout.TickToY(ev.VirtualTick);
                if (y < layout.GridTop || y > layout.BaselineY) continue;
                int bpmTenths = (int)Math.Round(ev.Tempo * 10.0);
                Bitmap tagBmp = GetOrCreateTempoTag(bpmTenths, ev.Tempo);
                g.DrawImageUnscaled(tagBmp, rx, (int)Math.Round(y - 13f));
            }
        }

        private Bitmap GetOrCreateTempoTag(int bpmTenths, float tempo)
        {
            Bitmap cached;
            if (_tempoTagCache.TryGetValue(bpmTenths, out cached))
            {
                return cached;
            }
            if (_tempoTagCache.Count >= 128)
            {
                DisposeBitmapDictionary(_tempoTagCache);
            }

            int w = Math.Max(16, (int)(VerticalEditorLayout.RulerWidth - 6f));
            const int h = 13;
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics tg = Graphics.FromImage(bmp))
            {
                tg.Clear(Color.Transparent);
                tg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                tg.FillRectangle(_tempoTagBgBrush, 0, 0, w, h);
                tg.DrawString(
                    tempo.ToString("0.#", CultureInfo.InvariantCulture),
                    _tempoFont,
                    _tempoTagTextBrush,
                    new RectangleF(0f, 0f, w, h),
                    _centerFormat);
            }
            _tempoTagCache[bpmTenths] = bmp;
            return bmp;
        }

        private void DrawStopMarkers(Graphics g, VerticalEditorLayout layout, EditorDocumentContext document)
        {
            var stops = document?.Model?.Stops;
            if (stops == null || stops.Count == 0) return;

            float lineRight = (layout.ShowAuxColumns && layout.VisibleAuxWidth > 4f)
                ? layout.AuxRight
                : layout.PlayableRight;

            _strokePen.Color = Color.FromArgb(205, 255, 168, 48);
            _strokePen.Width = 1.5f;
            _strokePen.DashStyle = DashStyle.Dash;
            try
            {
                for (int i = 0; i < stops.Count; i++)
                {
                    ChartStopEvent stop = stops[i];
                    if (stop == null || !stop.HasPositiveDuration) continue;
                    float y = layout.TickToY(stop.VirtualTick);
                    if (y < layout.GridTop - 14f || y > layout.BaselineY + 14f) continue;

                    g.DrawLine(_strokePen, layout.PlayableLeft, y, lineRight, y);

                    var badgeRect = new RectangleF(layout.CanvasRect.Left + 3f, y - 13f, VerticalEditorLayout.RulerWidth - 6f, 13f);
                    _fillBrush.Color = Color.FromArgb(228, 214, 114, 24);
                    g.FillRectangle(_fillBrush, badgeRect);

                    string label = stop.DurationSecondsOverride > 0.0
                        ? ("S " + stop.DurationSecondsOverride.ToString("0.##", CultureInfo.InvariantCulture) + "s")
                        : ("S " + (stop.DurationNativeTicks / 48.0).ToString("0.##", CultureInfo.InvariantCulture) + "b");
                    _textBrush.Color = Color.FromArgb(255, 16, 18, 26);
                    g.DrawString(label, _tempoFont, _textBrush, badgeRect, _centerFormat);
                }
            }
            finally
            {
                _strokePen.DashStyle = DashStyle.Solid;
                _strokePen.Width = 1f;
            }
        }

        private static void DrawGhostNote(
            Graphics g,
            VerticalEditorLayout layout,
            VsrgGameStyle style,
            VerticalRenderOverlayState overlay)
        {
            float rx = overlay.GhostX0 + 2f;
            float rw = Math.Max(4f, (overlay.GhostX1 - overlay.GhostX0) - 4f);
            float headY = layout.TickToY(overlay.GhostStartVirtualTick);
            Color c = PrimaryColorFor(style, overlay.GhostColorSlot);

            if (overlay.GhostVirtualDuration > 6 * EventData.VirtualTickSize)
            {
                float tailY = layout.TickToY(overlay.GhostStartVirtualTick + overlay.GhostVirtualDuration);
                using (var body = new SolidBrush(Color.FromArgb(95, c)))
                using (var pen = new Pen(Color.FromArgb(190, 255, 255, 255), 1.2f))
                {
                    g.FillRectangle(body, rx + 2f, tailY, Math.Max(2f, rw - 4f), Math.Max(1f, headY - tailY));
                    g.DrawRectangle(pen, rx + 2f, tailY, Math.Max(2f, rw - 4f), Math.Max(1f, headY - tailY));
                }
            }

            var headRect = new RectangleF(rx, headY - NoteBarHeight, rw, NoteBarHeight);
            using (var fill = new SolidBrush(Color.FromArgb(135, c)))
            using (var pen = new Pen(Color.FromArgb(220, 255, 255, 255), 1.3f))
            {
                pen.DashStyle = DashStyle.Dash;
                g.FillRectangle(fill, headRect);
                g.DrawRectangle(pen, headRect.X, headRect.Y, headRect.Width, headRect.Height);
            }
        }

        private void DrawPlayhead(Graphics g, VerticalEditorLayout layout, VerticalRenderOverlayState overlay)
        {
            float y = layout.TickToY(overlay.PlayheadVirtualTick);
            if (y < layout.GridTop - 4f || y > layout.BaselineY + 4f)
            {
                return;
            }

            float right = (layout.ShowAuxColumns && layout.VisibleAuxWidth > 4f)
                ? layout.AuxRight
                : layout.PlayableRight;
            Pen halo = overlay.IsPlaybackActive ? _playheadActiveHaloPen : _playheadPausedHaloPen;
            Pen line = overlay.IsPlaybackActive ? _playheadActiveLinePen : _playheadPausedLinePen;
            g.DrawLine(halo, layout.CanvasRect.Left, y, right, y);
            g.DrawLine(line, layout.CanvasRect.Left, y, right, y);
        }

        private void DrawHeadersCached(
            Graphics g,
            VerticalEditorLayout layout,
            VsrgModeProfile profile,
            VsrgGameStyle style,
            VerticalEditLayer activeLayer,
            int auxSig)
        {
            Rectangle rect = layout.CanvasRect;
            int headerH = Math.Max(1, (int)Math.Ceiling((double)VerticalEditorLayout.ColumnHeaderHeight) + 1);
            var key = new HeaderCacheKey(
                rect.Width,
                headerH,
                profile,
                style,
                activeLayer,
                layout.ShowAuxColumns,
                layout.HorizontalAuxScrollPx,
                layout.AuxColumns.Count,
                auxSig,
                (int)Math.Round(layout.PlayableLeft - rect.Left),
                (int)Math.Round(layout.PlayableRight - rect.Left),
                (int)Math.Round(layout.AuxLeft - rect.Left),
                (int)Math.Round(layout.AuxRight - rect.Left));

            if (_headerCache == null || !_headerCacheKey.Equals(key))
            {
                _headerCache?.Dispose();
                _headerCache = new Bitmap(rect.Width, headerH, PixelFormat.Format32bppPArgb);
                _headerCacheKey = key;

                using (Graphics hg = Graphics.FromImage(_headerCache))
                {
                    hg.SmoothingMode = SmoothingMode.None;
                    hg.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    hg.Clear(StudioDesignSystem.Deck);
                    hg.TranslateTransform(-rect.Left, -rect.Top);
                    DrawHeadersInto(hg, layout, profile, style, activeLayer);
                }
            }

            BlitOpaque(g, _headerCache, rect.Left, rect.Top);
        }

        private void DrawHeadersInto(
            Graphics g,
            VerticalEditorLayout layout,
            VsrgModeProfile profile,
            VsrgGameStyle style,
            VerticalEditLayer activeLayer)
        {
            Rectangle rect = layout.CanvasRect;
            float h = VerticalEditorLayout.ColumnHeaderHeight;

            using (var bg = new SolidBrush(StudioDesignSystem.Deck))
            using (var sep = new Pen(StudioDesignSystem.Border, 1f))
            using (var txt = new SolidBrush(StudioDesignSystem.Frost))
            using (var muted = new SolidBrush(StudioDesignSystem.Muted))
            {
                g.FillRectangle(bg, rect.Left, rect.Top, rect.Width, h);
                g.DrawLine(sep, rect.Left, layout.GridTop, rect.Right, layout.GridTop);
                g.DrawString("BAR", _headerFont, muted,
                    new RectangleF(rect.Left, rect.Top, VerticalEditorLayout.RulerWidth, h), _centerFormat);

                if (profile != null)
                {
                    int cols = profile.VisualColumnCount;
                    for (int c = 0; c < cols; c++)
                    {
                        float x0 = layout.KeyColumnLeft(c);
                        float w = layout.KeyColumnRight(c) - x0;
                        VsrgLaneSpec lane = FindPrimaryLane(profile, c);
                        Color accent = lane != null ? PrimaryColorFor(style, lane.ColorSlot) : StudioDesignSystem.Frost;
                        string label = lane != null ? lane.Label : (c + 1).ToString(CultureInfo.InvariantCulture);

                        using (var accentBrush = new SolidBrush(accent))
                        {
                            g.FillRectangle(accentBrush, x0 + 2f, layout.GridTop - 3f, Math.Max(2f, w - 4f), 3f);
                        }
                        g.DrawString(label, _headerFont, txt, new RectangleF(x0, rect.Top, w, h - 3f), _centerFormat);
                    }

                    // Subtle overlay layer indicator strip on header when editing FX or Side layer.
                    if (activeLayer != VerticalEditLayer.Keys)
                    {
                        Color layerCol = activeLayer == VerticalEditLayer.FxTriggers
                            ? Color.FromArgb(215, 255, 62, 98)
                            : Color.FromArgb(215, 36, 214, 255);
                        using (var lp = new Pen(layerCol, 2f))
                        {
                            g.DrawLine(lp, layout.PlayableLeft, rect.Top + 1f, layout.PlayableRight, rect.Top + 1f);
                        }
                    }
                }

                if (layout.ShowAuxColumns && layout.VisibleAuxWidth > 4f)
                {
                    GraphicsState st = g.Save();
                    g.SetClip(new RectangleF(layout.AuxLeft, rect.Top, layout.VisibleAuxWidth, h));
                    for (int i = 0; i < layout.AuxColumns.Count; i++)
                    {
                        float x0 = layout.AuxColumnLeft(i);
                        float w = layout.AuxColumnRight(i) - x0;
                        if (x0 + w < layout.AuxLeft || x0 > layout.AuxRight) continue;
                        g.DrawString(layout.AuxColumns[i].Label, _tempoFont, muted,
                            new RectangleF(x0, rect.Top, w, h), _centerFormat);
                    }
                    g.Restore(st);
                }
            }
        }

        private void DrawFooterCached(
            Graphics g,
            VerticalEditorLayout layout,
            VsrgModeProfile profile,
            VsrgGameStyle style)
        {
            Rectangle rect = layout.CanvasRect;
            int topInt = (int)Math.Floor(layout.BaselineY);
            int h = Math.Max(1, rect.Bottom - topInt);
            var key = new FooterCacheKey(
                rect.Width,
                h,
                profile,
                style,
                (int)Math.Round(layout.PlayableLeft - rect.Left),
                (int)Math.Round(layout.PlayableRight - rect.Left));

            if (_footerCache == null || !_footerCacheKey.Equals(key))
            {
                _footerCache?.Dispose();
                _footerCache = new Bitmap(rect.Width, h, PixelFormat.Format32bppPArgb);
                _footerCacheKey = key;

                using (Graphics fg = Graphics.FromImage(_footerCache))
                {
                    fg.SmoothingMode = SmoothingMode.None;
                    fg.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    fg.Clear(Color.FromArgb(255, 16, 20, 30));
                    fg.TranslateTransform(-rect.Left, -topInt);
                    DrawFooterInto(fg, layout, profile, style);
                }
            }

            BlitOpaque(g, _footerCache, rect.Left, topInt);
        }

        private void DrawFooterInto(
            Graphics g,
            VerticalEditorLayout layout,
            VsrgModeProfile profile,
            VsrgGameStyle style)
        {
            Rectangle rect = layout.CanvasRect;
            float top = layout.BaselineY;
            float h = Math.Max(1f, rect.Bottom - top);

            using (var bg = new SolidBrush(Color.FromArgb(255, 16, 20, 30)))
            using (var judgePen = new Pen(style == VsrgGameStyle.Ez2OnReboot
                ? Color.FromArgb(255, 255, 58, 108)
                : (style == VsrgGameStyle.DjmaxTrilogy
                    ? Color.FromArgb(255, 255, 206, 86)
                    : Color.FromArgb(255, 78, 224, 255)), 2.2f))
            {
                g.FillRectangle(bg, rect.Left, top, rect.Width, h);
                g.DrawLine(judgePen, layout.PlayableLeft, top + 1f, layout.PlayableRight, top + 1f);

                if (profile != null && h >= 12f)
                {
                    int cols = profile.VisualColumnCount;
                    for (int c = 0; c < cols; c++)
                    {
                        float x0 = layout.KeyColumnLeft(c) + 2f;
                        float w = Math.Max(4f, (layout.KeyColumnRight(c) - layout.KeyColumnLeft(c)) - 4f);
                        VsrgLaneSpec lane = FindPrimaryLane(profile, c);
                        Color col = lane != null ? PrimaryColorFor(style, lane.ColorSlot) : Color.White;
                        using (var capFill = new SolidBrush(Color.FromArgb(52, col)))
                        using (var capBorder = new Pen(Color.FromArgb(145, col), 1f))
                        using (var txtBrush = new SolidBrush(Color.FromArgb(200, 230, 240, 250)))
                        {
                            var capRect = new RectangleF(x0, top + 4f, w, Math.Max(8f, h - 8f));
                            g.FillRectangle(capFill, capRect);
                            g.DrawRectangle(capBorder, capRect.X, capRect.Y, capRect.Width, capRect.Height);
                            if (lane != null)
                            {
                                g.DrawString(lane.Label, _headerFont, txtBrush, capRect, _centerFormat);
                            }
                        }
                    }
                }
            }
        }

        private void DrawMinimapCached(
            Graphics g,
            VerticalEditorLayout layout,
            VerticalRenderOverlayState overlay)
        {
            int leftInt = (int)Math.Floor(layout.MinimapLeft);
            int w = Math.Max(4, layout.CanvasRect.Right - leftInt);
            int topInt = (int)Math.Floor(layout.GridTop);
            int h = Math.Max(1, (int)Math.Ceiling(layout.BaselineY) - topInt);
            double maxTick = Math.Max(1.0, overlay.MaxChartVirtualTick);

            int[] density = overlay.MinimapDensity;
            int densityHash = GetCachedDensityHash(density, overlay.MinimapDensityVersion);
            var key = new MinimapCacheKey(w, h, overlay.MinimapDensityVersion, densityHash);

            if (_minimapBaseCache == null || !_minimapCacheKey.Equals(key))
            {
                _minimapBaseCache?.Dispose();
                _minimapBaseCache = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                _minimapCacheKey = key;

                using (Graphics mg = Graphics.FromImage(_minimapBaseCache))
                using (var border = new Pen(Color.FromArgb(255, 38, 48, 68), 1f))
                {
                    mg.SmoothingMode = SmoothingMode.None;
                    mg.Clear(Color.FromArgb(255, 14, 18, 27));
                    mg.DrawLine(border, 0, 0, 0, h);

                    if (density != null && density.Length > 0)
                    {
                        int peak = 1;
                        for (int i = 0; i < density.Length; i++)
                        {
                            if (density[i] > peak) peak = density[i];
                        }
                        float bucketH = Math.Max(1f, h / (float)density.Length);
                        using (var br = new SolidBrush(Color.FromArgb(120, 78, 210, 255)))
                        {
                            for (int i = 0; i < density.Length; i++)
                            {
                                if (density[i] <= 0) continue;
                                float ratio = density[i] / (float)peak;
                                float barW = Math.Max(2f, (w - 4f) * ratio);
                                float y = h - ((i + 1) * bucketH);
                                br.Color = Color.FromArgb((int)(85 + 150 * ratio), 78, 210, 255);
                                mg.FillRectangle(br, 2f, y, barW, Math.Max(1f, bucketH));
                            }
                        }
                    }
                }
            }

            BlitOpaque(g, _minimapBaseCache, leftInt, topInt);

            // Dynamic viewport thumb rectangle.
            float left = layout.MinimapLeft;
            float fw = Math.Max(4f, layout.CanvasRect.Right - left);
            float top = layout.GridTop;
            float fh = layout.GridHeight;
            double visBottom = Math.Max(0.0, Math.Min(maxTick, layout.BottomVisibleVirtualTick));
            double visTop = Math.Max(visBottom, Math.Min(maxTick, layout.TopVisibleVirtualTick));
            float thumbBottom = (float)(layout.BaselineY - (visBottom / maxTick) * fh);
            float thumbTop = (float)(layout.BaselineY - (visTop / maxTick) * fh);
            float thumbH = Math.Max(12f, thumbBottom - thumbTop);
            if (thumbTop + thumbH > layout.BaselineY) thumbTop = layout.BaselineY - thumbH;
            if (thumbTop < top) thumbTop = top;

            g.FillRectangle(_minimapThumbFillBrush, left + 1f, thumbTop, fw - 2f, thumbH);
            g.DrawRectangle(_minimapThumbBorderPen, left + 1f, thumbTop, fw - 2f, thumbH);

            // Playhead tick marker in minimap.
            float playY = (float)(layout.BaselineY - (Math.Max(0.0, Math.Min(maxTick, overlay.PlayheadVirtualTick)) / maxTick) * fh);
            g.DrawLine(_minimapPlayheadPen, left + 1f, playY, left + fw - 1f, playY);
        }

        private int GetCachedAuxSignature(IReadOnlyList<VerticalAuxColumn> cols)
        {
            int count = cols != null ? cols.Count : 0;
            if (ReferenceEquals(cols, _cachedAuxColsRef) && count == _cachedAuxColsCount)
            {
                return _cachedAuxSig;
            }
            _cachedAuxColsRef = cols;
            _cachedAuxColsCount = count;
            _cachedAuxSig = ComputeAuxSignature(cols);
            return _cachedAuxSig;
        }

        private int GetCachedDensityHash(int[] density, int version)
        {
            if (ReferenceEquals(density, _cachedDensityRef) && version == _cachedDensityVersion)
            {
                return _cachedDensityHash;
            }
            _cachedDensityRef = density;
            _cachedDensityVersion = version;
            _cachedDensityHash = ComputeDensityHash(density);
            return _cachedDensityHash;
        }

        private void EnsureMeasureStartCache(IDictionary<int, double> ratios, int defaultMeasure, double requiredTick)
        {
            if (!ReferenceEquals(ratios, _cachedMeasureRatiosRef) ||
                ratios.Count != _cachedMeasureRatiosCount ||
                defaultMeasure != _cachedDefaultMeasure)
            {
                _cachedMeasureRatiosRef = ratios;
                _cachedMeasureRatiosCount = ratios.Count;
                _cachedDefaultMeasure = defaultMeasure;
                _cachedMeasureStarts.Clear();
                _cachedMeasureStarts.Add(0.0);
            }

            if (_cachedMeasureStarts.Count == 0)
            {
                _cachedMeasureStarts.Add(0.0);
            }

            int idx = _cachedMeasureStarts.Count - 1;
            double cur = _cachedMeasureStarts[idx];
            while (cur < requiredTick && _cachedMeasureStarts.Count < 65536)
            {
                double ratio = 1.0;
                if (ratios.TryGetValue(idx, out double custom) && custom > 0.0 && custom <= 16.0)
                {
                    ratio = custom;
                }
                cur += defaultMeasure * ratio;
                idx++;
                _cachedMeasureStarts.Add(cur);
            }
        }

        private static int FindFirstMeasureIndexAtOrBefore(List<double> starts, double targetTick)
        {
            if (starts.Count <= 1 || targetTick <= 0.0) return 0;
            int lo = 0;
            int hi = starts.Count - 1;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo + 1) >> 1);
                if (starts[mid] <= targetTick)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return Math.Max(0, lo - 1);
        }

        private static int ComputeAuxSignature(IReadOnlyList<VerticalAuxColumn> cols)
        {
            if (cols == null || cols.Count == 0) return 0;
            unchecked
            {
                int hash = 17;
                for (int i = 0; i < cols.Count; i++)
                {
                    VerticalAuxColumn c = cols[i];
                    hash = hash * 31 + (int)c.TrackIdx;
                    hash = hash * 31 + (c.IsTempoColumn ? 1 : 0);
                    hash = hash * 31 + (c.Label != null ? c.Label.GetHashCode() : 0);
                }
                return hash;
            }
        }

        private static int ComputeDensityHash(int[] density)
        {
            if (density == null || density.Length == 0) return 0;
            unchecked
            {
                int hash = 23;
                for (int i = 0; i < density.Length; i++)
                {
                    hash = hash * 31 + density[i];
                }
                return hash;
            }
        }

        private static int PackPArgb(int a, int r, int g, int b)
        {
            int pr = (r * a + 127) / 255;
            int pg = (g * a + 127) / 255;
            int pb = (b * a + 127) / 255;
            return (a << 24) | (pr << 16) | (pg << 8) | pb;
        }

        private static int CompositeOverPArgb(int dstPArgb, int srcA, int srcR, int srcG, int srcB)
        {
            int da = (dstPArgb >> 24) & 0xFF;
            int dr = (dstPArgb >> 16) & 0xFF;
            int dg = (dstPArgb >> 8) & 0xFF;
            int db = dstPArgb & 0xFF;
            int sr = (srcR * srcA + 127) / 255;
            int sg = (srcG * srcA + 127) / 255;
            int sb = (srcB * srcA + 127) / 255;
            int inv = 255 - srcA;
            int oa = srcA + (da * inv + 127) / 255;
            int or_ = sr + (dr * inv + 127) / 255;
            int og = sg + (dg * inv + 127) / 255;
            int ob = sb + (db * inv + 127) / 255;
            return (oa << 24) | (or_ << 16) | (og << 8) | ob;
        }

        private static VsrgLaneSpec FindPrimaryLane(VsrgModeProfile profile, int col)
        {
            for (int i = 0; i < profile.Lanes.Count; i++)
            {
                VsrgLaneSpec lane = profile.Lanes[i];
                if (!lane.IsOverlay && lane.ColumnStart == col)
                {
                    return lane;
                }
            }
            return null;
        }

        internal static Color PrimaryColorFor(VsrgGameStyle style, VsrgLaneColorSlot slot)
        {
            switch (slot)
            {
                case VsrgLaneColorSlot.Blue:
                    return style == VsrgGameStyle.DjmaxTrilogy
                        ? Color.FromArgb(255, 46, 128, 255)
                        : (style == VsrgGameStyle.Ez2OnReboot
                            ? Color.FromArgb(255, 36, 198, 255)
                            : Color.FromArgb(255, 48, 166, 255));
                case VsrgLaneColorSlot.Yellow:
                    return Color.FromArgb(255, 255, 192, 42);
                case VsrgLaneColorSlot.RedFx:
                    return Color.FromArgb(255, 255, 52, 86);
                case VsrgLaneColorSlot.SideCyan:
                    return Color.FromArgb(255, 32, 214, 255);
                case VsrgLaneColorSlot.SideOrange:
                    return Color.FromArgb(255, 255, 142, 46);
                case VsrgLaneColorSlot.EzPink:
                    return Color.FromArgb(255, 255, 62, 152);
                case VsrgLaneColorSlot.EzGreen:
                    return Color.FromArgb(255, 42, 232, 118);
                default:
                    return Color.FromArgb(255, 224, 232, 244);
            }
        }

        internal static Color HighlightColorFor(VsrgGameStyle style, VsrgLaneColorSlot slot)
        {
            switch (slot)
            {
                case VsrgLaneColorSlot.Blue: return Color.FromArgb(255, 175, 235, 255);
                case VsrgLaneColorSlot.Yellow: return Color.FromArgb(255, 255, 242, 168);
                case VsrgLaneColorSlot.RedFx: return Color.FromArgb(255, 255, 172, 186);
                case VsrgLaneColorSlot.SideCyan: return Color.FromArgb(255, 175, 246, 255);
                case VsrgLaneColorSlot.SideOrange: return Color.FromArgb(255, 255, 220, 165);
                case VsrgLaneColorSlot.EzPink: return Color.FromArgb(255, 255, 194, 226);
                case VsrgLaneColorSlot.EzGreen: return Color.FromArgb(255, 188, 255, 214);
                default: return Color.White;
            }
        }

        private void ClearSkinCaches()
        {
            DisposeBitmapDictionary(_skinnedHeadCache);
            DisposeBitmapDictionary(_skinnedOverlayCache);
            DisposeLongCache();
        }

        private static void DisposeBitmapDictionary<TKey>(Dictionary<TKey, Bitmap> dict)
        {
            foreach (Bitmap bmp in dict.Values)
            {
                bmp?.Dispose();
            }
            dict.Clear();
        }

        private void DisposeLongCache()
        {
            foreach (CachedLongSlices slices in _skinnedLongCache.Values)
            {
                slices.Dispose();
            }
            _skinnedLongCache.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _deckCache?.Dispose();
            _deckCache = null;
            _headerCache?.Dispose();
            _headerCache = null;
            _footerCache?.Dispose();
            _footerCache = null;
            _minimapBaseCache?.Dispose();
            _minimapBaseCache = null;
            _auxNoteTile?.Dispose();
            _auxNoteTile = null;
            _auxSelNoteTile?.Dispose();
            _auxSelNoteTile = null;

            ReleaseWaveBuffer();
            ClearSkinCaches();
            DisposeBitmapDictionary(_vectorHeadCache);
            DisposeBitmapDictionary(_keysoundPillCache);
            DisposeBitmapDictionary(_measureLabelCache);
            DisposeBitmapDictionary(_tempoTagCache);

            _headerFont.Dispose();
            _measureFont.Dispose();
            _tempoFont.Dispose();
            _noteLabelFont.Dispose();
            _centerFormat.Dispose();
            _rightFormat.Dispose();

            _fillBrush.Dispose();
            _highlightBrush.Dispose();
            _textBrush.Dispose();
            _tempoAuxBrush.Dispose();
            _marqueeFillBrush.Dispose();
            _minimapThumbFillBrush.Dispose();
            _measureLabelBrush.Dispose();
            _tempoTagBgBrush.Dispose();
            _tempoTagTextBrush.Dispose();

            _strokePen.Dispose();
            _topSpecPen.Dispose();
            _darkBorderPen.Dispose();
            _selBorderPen.Dispose();
            _hoverBorderPen.Dispose();
            _selWhitePen.Dispose();
            _marqueeBorderPen.Dispose();
            _measurePen.Dispose();
            _beatPen.Dispose();
            _eighthPen.Dispose();
            _tripletPen.Dispose();
            _sixteenthPen.Dispose();
            _finePen.Dispose();
            _playheadActiveHaloPen.Dispose();
            _playheadActiveLinePen.Dispose();
            _playheadPausedHaloPen.Dispose();
            _playheadPausedLinePen.Dispose();
            _minimapThumbBorderPen.Dispose();
            _minimapPlayheadPen.Dispose();

            _opacityAttributes.Dispose();
            _tileFlipAttributes.Dispose();
            GC.SuppressFinalize(this);
        }

        // -------------------------------------------------------------------------------
        // Cache key structs (zero-allocation value equality)
        // -------------------------------------------------------------------------------

        private readonly struct DeckCacheKey : IEquatable<DeckCacheKey>
        {
            private readonly int _w, _h, _auxScroll, _auxCount, _auxSig;
            private readonly int _pLeft, _pRight, _aLeft, _aRight, _mLeft;
            private readonly VsrgModeProfile _profile;
            private readonly VsrgGameStyle _style;
            private readonly bool _showAux;

            public DeckCacheKey(int w, int h, VsrgModeProfile profile, VsrgGameStyle style, bool showAux,
                int auxScroll, int auxCount, int auxSig, int pLeft, int pRight, int aLeft, int aRight, int mLeft)
            {
                _w = w; _h = h; _profile = profile; _style = style; _showAux = showAux;
                _auxScroll = auxScroll; _auxCount = auxCount; _auxSig = auxSig;
                _pLeft = pLeft; _pRight = pRight; _aLeft = aLeft; _aRight = aRight; _mLeft = mLeft;
            }

            public bool Equals(DeckCacheKey o) =>
                _w == o._w && _h == o._h && object.ReferenceEquals(_profile, o._profile) &&
                _style == o._style && _showAux == o._showAux && _auxScroll == o._auxScroll &&
                _auxCount == o._auxCount && _auxSig == o._auxSig && _pLeft == o._pLeft &&
                _pRight == o._pRight && _aLeft == o._aLeft && _aRight == o._aRight && _mLeft == o._mLeft;
        }

        private readonly struct HeaderCacheKey : IEquatable<HeaderCacheKey>
        {
            private readonly int _w, _h, _auxScroll, _auxCount, _auxSig;
            private readonly int _pLeft, _pRight, _aLeft, _aRight;
            private readonly VsrgModeProfile _profile;
            private readonly VsrgGameStyle _style;
            private readonly VerticalEditLayer _layer;
            private readonly bool _showAux;

            public HeaderCacheKey(int w, int h, VsrgModeProfile profile, VsrgGameStyle style, VerticalEditLayer layer,
                bool showAux, int auxScroll, int auxCount, int auxSig, int pLeft, int pRight, int aLeft, int aRight)
            {
                _w = w; _h = h; _profile = profile; _style = style; _layer = layer; _showAux = showAux;
                _auxScroll = auxScroll; _auxCount = auxCount; _auxSig = auxSig;
                _pLeft = pLeft; _pRight = pRight; _aLeft = aLeft; _aRight = aRight;
            }

            public bool Equals(HeaderCacheKey o) =>
                _w == o._w && _h == o._h && object.ReferenceEquals(_profile, o._profile) &&
                _style == o._style && _layer == o._layer && _showAux == o._showAux &&
                _auxScroll == o._auxScroll && _auxCount == o._auxCount && _auxSig == o._auxSig &&
                _pLeft == o._pLeft && _pRight == o._pRight && _aLeft == o._aLeft && _aRight == o._aRight;
        }

        private readonly struct FooterCacheKey : IEquatable<FooterCacheKey>
        {
            private readonly int _w, _h, _pLeft, _pRight;
            private readonly VsrgModeProfile _profile;
            private readonly VsrgGameStyle _style;

            public FooterCacheKey(int w, int h, VsrgModeProfile profile, VsrgGameStyle style, int pLeft, int pRight)
            {
                _w = w; _h = h; _profile = profile; _style = style; _pLeft = pLeft; _pRight = pRight;
            }

            public bool Equals(FooterCacheKey o) =>
                _w == o._w && _h == o._h && object.ReferenceEquals(_profile, o._profile) &&
                _style == o._style && _pLeft == o._pLeft && _pRight == o._pRight;
        }

        private readonly struct MinimapCacheKey : IEquatable<MinimapCacheKey>
        {
            private readonly int _w, _h, _version, _hash;

            public MinimapCacheKey(int w, int h, int version, int hash)
            {
                _w = w; _h = h; _version = version; _hash = hash;
            }

            public bool Equals(MinimapCacheKey o) =>
                _w == o._w && _h == o._h && _version == o._version && _hash == o._hash;
        }

        private readonly struct SkinnedHeadKey : IEquatable<SkinnedHeadKey>
        {
            private readonly Bitmap _src;
            private readonly int _w, _h;

            public SkinnedHeadKey(Bitmap src, int w, int h) { _src = src; _w = w; _h = h; }
            public bool Equals(SkinnedHeadKey o) => object.ReferenceEquals(_src, o._src) && _w == o._w && _h == o._h;
            public override bool Equals(object obj) => obj is SkinnedHeadKey other && Equals(other);
            public override int GetHashCode() => unchecked(((System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_src) * 397) ^ _w) * 397 ^ _h);
        }

        private readonly struct SkinnedLongKey : IEquatable<SkinnedLongKey>
        {
            private readonly Bitmap _src;
            private readonly int _w;

            public SkinnedLongKey(Bitmap src, int w) { _src = src; _w = w; }
            public bool Equals(SkinnedLongKey o) => object.ReferenceEquals(_src, o._src) && _w == o._w;
            public override bool Equals(object obj) => obj is SkinnedLongKey other && Equals(other);
            public override int GetHashCode() => unchecked((System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_src) * 397) ^ _w);
        }

        private readonly struct SkinnedOverlayKey : IEquatable<SkinnedOverlayKey>
        {
            private readonly Bitmap _src;
            private readonly int _w, _h;
            private readonly byte _alpha;

            public SkinnedOverlayKey(Bitmap src, int w, int h, byte alpha) { _src = src; _w = w; _h = h; _alpha = alpha; }
            public bool Equals(SkinnedOverlayKey o) => object.ReferenceEquals(_src, o._src) && _w == o._w && _h == o._h && _alpha == o._alpha;
            public override bool Equals(object obj) => obj is SkinnedOverlayKey other && Equals(other);
            public override int GetHashCode() => unchecked((((System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_src) * 397) ^ _w) * 397 ^ _h) * 31 ^ _alpha);
        }

        private readonly struct VectorHeadKey : IEquatable<VectorHeadKey>
        {
            private readonly int _pri, _hi, _w, _h;
            private readonly byte _state;

            public VectorHeadKey(int pri, int hi, int w, int h, byte state) { _pri = pri; _hi = hi; _w = w; _h = h; _state = state; }
            public bool Equals(VectorHeadKey o) => _pri == o._pri && _hi == o._hi && _w == o._w && _h == o._h && _state == o._state;
            public override bool Equals(object obj) => obj is VectorHeadKey other && Equals(other);
            public override int GetHashCode() => unchecked(((((_pri * 397) ^ _hi) * 397 ^ _w) * 397 ^ _h) * 31 ^ _state);
        }

        private readonly struct KeysoundPillKey : IEquatable<KeysoundPillKey>
        {
            private readonly ushort _insNum;
            private readonly bool _darkPill;
            private readonly int _maxW, _h;

            public KeysoundPillKey(ushort insNum, bool darkPill, int maxW, int h)
            {
                _insNum = insNum; _darkPill = darkPill; _maxW = maxW; _h = h;
            }

            public bool Equals(KeysoundPillKey o) => _insNum == o._insNum && _darkPill == o._darkPill && _maxW == o._maxW && _h == o._h;
            public override bool Equals(object obj) => obj is KeysoundPillKey other && Equals(other);
            public override int GetHashCode() => unchecked(((((_insNum * 397) ^ (_darkPill ? 1 : 0)) * 397) ^ _maxW) * 397 ^ _h);
        }

        private sealed class CachedLongSlices : IDisposable
        {
            public readonly Bitmap TopCap;
            public readonly Bitmap MidStrip;
            public readonly Bitmap BottomCap;
            public readonly int CapTopHeight;
            public readonly int CapBottomHeight;

            public CachedLongSlices(Bitmap topCap, Bitmap midStrip, Bitmap bottomCap, int capTopH, int capBotH)
            {
                TopCap = topCap;
                MidStrip = midStrip;
                BottomCap = bottomCap;
                CapTopHeight = capTopH;
                CapBottomHeight = capBotH;
            }

            public void Dispose()
            {
                TopCap?.Dispose();
                MidStrip?.Dispose();
                BottomCap?.Dispose();
            }
        }
    }
}
