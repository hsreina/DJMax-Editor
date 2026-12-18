using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using DJMaxEditor.Files.Tech;
using DJMaxEditor.UI;

namespace DJMaxEditor.Preview
{
    /// <summary>
    /// The TECHNIKA playfield, drawn at the arcade's own proportions in GDI+. A port of
    /// the reference project's WPF TechnikaPlayfieldView: the screen is split into two
    /// halves (344 px above, 352 below), a scan sweeps the upper half left to right and
    /// the next the lower half right to left, and a note's horizontal position is its
    /// position in time within the current scan.
    ///
    /// <para>The reference splits chrome and field into two retained layers because WPF
    /// redraws whatever a layer holds; the GDI+ equivalent is a cached chrome bitmap - the
    /// backdrop, halves, rails, lane rules, divider and header plate change only with the
    /// size or the lane count, so painting them sixty times a second to move one scanline
    /// is cost the port does not pay either.</para>
    /// </summary>
    internal sealed class TechnikaPlayfieldRenderer : IDisposable
    {
        /// <summary>Opacity of a note that belongs to the next scan and has not been handed over yet.</summary>
        private const double PrepareOpacity = 0.6;

        /// <summary>Phase at which the next scan's notes go active and its scanline appears.</summary>
        private const double HandoverPhase = 0.875;

        private const int NoFamily = 0;
        private const int ChainFamily = 1;
        private const int RepeatFamily = 2;

        private const int NoRun = -1;
        private const int AnyLane = -1;

        /// <summary>Height of a countdown digit as a share of one half of the playfield.</summary>
        private const double CountdownHeightShare = 0.42;

        /// <summary>
        /// The arcade's chain-head art points the opposite way to its chain: <c>notepressstart</c>
        /// is a left-pointing arrow, so a head aimed along the run has the frame turned through
        /// half a turn before it is drawn. Measured off the sprite rather than chosen - see the
        /// reference project's TechnikaPlayfieldView.
        /// </summary>
        private const double HeadArtDegrees = 180.0;

        private readonly TechnikaPlayfieldTheme _theme = TechnikaPlayfieldTheme.Default;
        private TechnikaNoteSprites _sprites = TechnikaNoteSprites.Load();
        private TechnikaStageTheme _stageTheme;
        private string _stageThemeId = TechnikaStageThemeDescriptor.DefaultId;

        /// <summary>The id of the style currently driving <see cref="_sprites"/>, so a
        /// re-applied style is recognised and skipped instead of reloading every sheet.
        /// Null until the first <see cref="SetSpriteStyle"/>: the field initializer above
        /// already loaded the AUTO probe, which is what an unresolved style resolves to.</summary>
        private string _spriteStyleId;

        private Bitmap _chrome;
        private int _chromeWidth;
        private int _chromeHeight;
        private int _chromeLocalX;
        private int _chromeLocalY;
        private int _chromeViewportW;
        private int _chromeViewportH;
        private int _chromeLaneCount = -1;
        private bool _chromeShowBga;
        private string _chromeStageThemeId;
        private string _chromeSongTitle;
        private SolidBrush _backdropBrush;
        private Color _backdropBrushColor;

        // Pre-composited opaque BGA + transparent _chrome cache: rebuilt only when the BGA
        // video frame advances (30/60 Hz) so all 240Hz frames do a single SourceCopy blit.
        private Bitmap _bgaChromeComposite;
        private Image _bgaChromeFrameRef;
        private Bitmap _bgaChromeLayerRef;
        private int _bgaChromeVersion;

        // Per-viewport-scale pre-baked premultiplied ARGB sprite cache:
        // eliminates per-frame HighQualityBilinear resampling and ColorMatrix passes
        // on HUD digits, sidebars, groove bar, scanlines, notes, trails, and combo/MAX art.
        private readonly Dictionary<ScaledSpriteKey, Bitmap> _scaledSpriteCache =
            new Dictionary<ScaledSpriteKey, Bitmap>(256);
        private double _spriteCacheScale = -1.0;
        private string _spriteCacheStageThemeId;
        private string _spriteCacheSpriteStyleId;
        private const int MaxScaledSpriteCacheEntries = 768;

        private readonly SolidBrush _sidebarBgBrush = new SolidBrush(Color.FromArgb(255, 8, 12, 20));
        private readonly int[] _digitScratch = new int[12];
        private float _vpX;
        private float _vpY;
        private int _vpIntX;
        private int _vpIntY;

        private double[] _headAngles = new double[0];
        private int[] _runOf = new int[0];
        private OpenRun[] _openRuns = new OpenRun[8];
        private int _openRunCount;
        private int _runCount;
        private readonly List<int> _chainMembers = new List<int>(16);

        private Font _countdownFont;
        private double _countdownEm = -1.0;
        private Font _hudTitleFont;
        private Font _hudModeFont;
        private Font _hudLevelFont;
        private double _hudFontScale = -1.0;
        private string _songTitle = string.Empty;
        private readonly StringFormat _countdownFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };
        private readonly StringFormat _leftCenterFormat = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        private readonly ImageAttributes _opacityAttributes = CreateTileFlipAttributes();
        private readonly ImageAttributes _tileFlipAttributes = CreateTileFlipAttributes();
        private readonly ColorMatrix _opacityMatrix = new ColorMatrix();
        private readonly PointF[] _destPoints = new PointF[3];
        private sealed class ChainMemberComparer : IComparer<int>
        {
            public IReadOnlyList<ProjectedGameplayNote> Notes;

            public int Compare(int a, int b)
            {
                ProjectedGameplayNote na = Notes[a];
                ProjectedGameplayNote nb = Notes[b];
                bool aHead = IsRunHead(na.Kind);
                bool bHead = IsRunHead(nb.Kind);
                if (aHead != bHead)
                {
                    return aHead ? -1 : 1;
                }
                int pulse = na.Pulse.CompareTo(nb.Pulse);
                if (pulse != 0)
                {
                    return pulse;
                }
                return na.Lane.CompareTo(nb.Lane);
            }
        }

        private readonly ChainMemberComparer _chainComparer = new ChainMemberComparer();

        private bool _disposed;

        private static ImageAttributes CreateTileFlipAttributes()
        {
            var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            return attrs;
        }

        private TechnikaNoteFader _noteFader = TechnikaNoteFader.Off;
        private TechnikaLineEffector _lineEffector = TechnikaLineEffector.On;

        private GameplayPreviewProjection _projection;
        private GameplayPreviewFrame _frame;
        private TechnikaPlayfieldFit _fit;

        /// <summary>
        /// The note-series effector (fade in / fade out). Renderer state only: the arcade
        /// computes visibility from where the sweep is, which this renderer knows per note,
        /// so this never rebuilds the projection the way the scroll direction does.
        /// </summary>
        public TechnikaNoteFader NoteFader
        {
            get { return _noteFader; }
            set { _noteFader = value; }
        }

        /// <summary>
        /// The timeline-series effector (blink / blind). Flashing is driven from the frame's
        /// phase, so changing this only changes how the next paint draws the scanlines.
        /// </summary>
        public TechnikaLineEffector LineEffector
        {
            get { return _lineEffector; }
            set { _lineEffector = value; }
        }

        /// <summary>The style's name for the panel header (<c>T3 STAR #03</c>), or "ARCADE
        /// SPRITES" / "PACKAGED GLYPHS" for the probe-driven and packaged sources.</summary>
        public string SpriteSourceLabel
        {
            get { return _sprites.SourceLabel; }
        }

        public string StageThemeId
        {
            get { return _stageThemeId; }
        }

        public string StageThemeLabel
        {
            get { return _stageTheme != null ? _stageTheme.DisplayName : TechnikaStageThemeDescriptor.Default.DisplayName; }
        }

        public string SongTitle
        {
            get { return _songTitle; }
            set { _songTitle = value ?? string.Empty; }
        }

        public bool SetStageTheme(TechnikaStageThemeDescriptor descriptor)
        {
            string targetId = descriptor == null
                ? TechnikaStageThemeDescriptor.DefaultId
                : descriptor.Id;
            if (string.Equals(_stageThemeId, targetId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            TechnikaStageTheme next = TechnikaStageTheme.Load(descriptor);
            TechnikaStageTheme previous = _stageTheme;
            _stageTheme = next;
            _stageThemeId = next != null ? next.Id : TechnikaStageThemeDescriptor.DefaultId;
            if (previous != null)
            {
                previous.Dispose();
            }
            DisposeChrome();
            DisposeScaledSpriteCache();
            return true;
        }

        /// <summary>
        /// Switches the note set to a catalog style. Rebuilds the sprite cache when the style
        /// differs from the current one and reports whether it did, so the caller knows to
        /// repaint and refresh its source label. The replaced instance is dropped without
        /// disposal on purpose: its clone frames are owned per instance and collected with
        /// it, and the packaged sheets are shared cached bitmaps that must never be disposed.
        /// </summary>
        public bool SetSpriteStyle(TechnikaSpriteStyle style)
        {
            if (style == null || IsSameStyleId(style.Id))
            {
                return false;
            }
            return SetSpriteStyle(style, TechnikaNoteSprites.ForStyle(style));
        }

        /// <summary>Installs an already-built (and pre-warmed) sprite set, e.g. one decoded on
        /// a loader thread so the UI thread never pays the decode. The unchanged-id guard is
        /// the same as the style-only overload: re-selecting the current set is a no-op.</summary>
        public bool SetSpriteStyle(TechnikaSpriteStyle style, TechnikaNoteSprites sprites)
        {
            if (style == null || sprites == null || IsSameStyleId(style.Id))
            {
                return false;
            }
            TechnikaNoteSprites previous = _sprites;
            _spriteStyleId = style.Id;
            _sprites = sprites;
            if (previous != null && !object.ReferenceEquals(previous, sprites))
            {
                previous.Dispose();
            }
            DisposeScaledSpriteCache();
            return true;
        }

        private bool IsSameStyleId(string styleId)
        {
            return _spriteStyleId != null &&
                string.Equals(_spriteStyleId, styleId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Re-probes for a local sprite folder (an owner may have dropped one in after the
        /// editor started). Returns true when the resolved set changed, so the caller knows
        /// to repaint and refresh its source label. Only probe-driven instances refresh: a
        /// style with a pinned root reports no change, because its root is the point.
        /// </summary>
        public bool ReloadSprites()
        {
            bool changed = _sprites.RefreshLocalRoot();
            if (changed)
            {
                DisposeScaledSpriteCache();
            }
            return changed;
        }

        private double PulsesPerScan
        {
            get { return 240.0 * (_projection == null ? 4.0 : _projection.BeatsPerScan); }
        }

        /// <summary>
        /// Shine loops per scan - one per beat, so this equals the chart's beats per scan (4 on
        /// standard charts, 2 on half-scan charts). Frame animation runs off this musical phase,
        /// never a wall clock, so a stopped transport freezes the animation too.
        /// </summary>
        private double ShineLoopsPerScan
        {
            get { return _projection.BeatsPerScan; }
        }

        public bool HasPlayfield
        {
            get
            {
                return _projection != null &&
                    _projection.Profile == GameplayPreviewProfile.Technika;
            }
        }

        /// <summary>
        /// Computes the tight pixel rectangle inside <paramref name="viewport"/> occupied
        /// by the letterboxed Technika cabinet (excluding static letterbox margins), so
        /// playback frames only invalidate and blit the active playfield.
        /// </summary>
        public Rectangle GetActivePlayfieldRect(Rectangle viewport)
        {
            if (viewport.Width <= 0 || viewport.Height <= 0)
            {
                return Rectangle.Empty;
            }
            bool includeHeader = _stageTheme != null && _stageTheme.HasHeaderArt;
            TechnikaPlayfieldFit fit = TechnikaPlayfieldMetrics.Fit(viewport.Width, viewport.Height, includeHeader);
            if (!fit.IsUsable)
            {
                return Rectangle.Empty;
            }
            double contentTop = includeHeader ? 0.0 : TechnikaPlayfieldMetrics.PlayfieldTop;
            int localLeft = Math.Max(0, (int)Math.Floor(fit.X(0)));
            int localTop = Math.Max(0, (int)Math.Floor(fit.Y(contentTop)));
            int localRight = Math.Min(viewport.Width, (int)Math.Ceiling(fit.X(TechnikaPlayfieldMetrics.NativeWidth)));
            int localBottom = Math.Min(viewport.Height, (int)Math.Ceiling(fit.Y(TechnikaPlayfieldMetrics.NativeHeight)));
            int w = localRight - localLeft;
            int h = localBottom - localTop;
            if (w <= 0 || h <= 0)
            {
                return Rectangle.Empty;
            }
            return new Rectangle(viewport.X + localLeft, viewport.Y + localTop, w, h);
        }

        /// <summary>
        /// Paints one frame: cached chrome, then the per-tick field (scanlines, run links,
        /// notes, hit bursts, count-in) in that order, so a burst reads as light in front
        /// of the field and the count sits over everything.
        /// </summary>
        public void Paint(
            Graphics graphics,
            RectangleF viewport,
            GameplayPreviewProjection projection,
            GameplayPreviewFrame frame)
        {
            Paint(graphics, viewport, projection, frame, null, false);
        }

        /// <param name="bgaFrame">Decoded BGA frame, drawn under notes when <paramref name="showBga"/> is set.</param>
        public void Paint(
            Graphics graphics,
            RectangleF viewport,
            GameplayPreviewProjection projection,
            GameplayPreviewFrame frame,
            Image bgaFrame,
            bool showBga,
            int bgaFrameVersion = 0)
        {
            if (_disposed || _sprites == null)
            {
                return;
            }

            _projection = projection;
            _frame = frame;
            bool includeHeader = _stageTheme != null && _stageTheme.HasHeaderArt;
            _fit = TechnikaPlayfieldMetrics.Fit(viewport.Width, viewport.Height, includeHeader);

            if (!_fit.IsUsable)
            {
                return;
            }

            bool paintBga = showBga && bgaFrame != null;
            EnsureChrome(viewport, paintBga);
            EnsureSpriteCacheValid();

            // Keep graphics.Transform at identity by offsetting coordinates explicitly
            // by (_vpX, _vpY) instead of calling graphics.TranslateTransform. GDI+ routes
            // any DrawImage under a non-identity world transform down its slow resampling
            // path (~25 us/call) instead of its ~1-2 us identity premultiplied blit path.
            _vpX = viewport.X;
            _vpY = viewport.Y;
            _vpIntX = (int)Math.Round(viewport.X);
            _vpIntY = (int)Math.Round(viewport.Y);

            CompositingQuality prevComp = graphics.CompositingQuality;
            CompositingMode prevCompMode = graphics.CompositingMode;
            InterpolationMode prevInterp = graphics.InterpolationMode;
            SmoothingMode prevSmooth = graphics.SmoothingMode;
            graphics.CompositingQuality = CompositingQuality.HighSpeed;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.SmoothingMode = SmoothingMode.None;
            try
            {
                int chromeScreenX = _vpIntX + _chromeLocalX;
                int chromeScreenY = _vpIntY + _chromeLocalY;
                var chromeScreenRect = new Rectangle(chromeScreenX, chromeScreenY, _chromeWidth, _chromeHeight);

                // Fill static letterbox bars outside the playfield ONLY when the clip
                // region extends outside the active cabinet rectangle (full paint / resize / tests).
                RectangleF clipF = graphics.ClipBounds;
                if (clipF.Left < chromeScreenRect.Left || clipF.Top < chromeScreenRect.Top ||
                    clipF.Right > chromeScreenRect.Right || clipF.Bottom > chromeScreenRect.Bottom)
                {
                    FillLetterboxBackdrop(graphics, viewport, chromeScreenRect);
                }

                // BGA under the chrome: pre-composite BGA + transparent _chrome into an opaque
                // cached 32bppPArgb surface whenever the video frame advances, then SourceCopy blit
                // on all 240Hz frames (identical speed to BGA OFF).
                if (paintBga)
                {
                    BlitBgaWithChromeComposite(graphics, bgaFrame, bgaFrameVersion, chromeScreenX, chromeScreenY);
                }
                else
                {
                    // Opaque pre-baked cabinet chrome: SourceCopy bypasses per-pixel alpha blending.
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.DrawImageUnscaled(_chrome, chromeScreenX, chromeScreenY);
                    graphics.CompositingMode = CompositingMode.SourceOver;
                }

                if (projection == null || frame == null || !HasPlayfield)
                {
                    if (_stageTheme != null && _stageTheme.HasAnimatedSidebars)
                    {
                        DrawAnimatedSidebars(graphics, 0.0);
                    }
                    if (_stageTheme != null && _stageTheme.IsTechnika3Arcade)
                    {
                        DrawLiveStageHeader(graphics, 0, 0, false, 0.0);
                    }
                    return;
                }

                int comboCount;
                double lastHitAgeSeconds;
                ComputeLivePlaybackStats(out comboCount, out lastHitAgeSeconds);
                int score = comboCount * 300;
                bool feverActive = comboCount >= 25;

                if (_stageTheme != null && _stageTheme.HasAnimatedSidebars)
                {
                    DrawAnimatedSidebars(graphics, frame.CurrentScan * ShineLoopsPerScan);
                }
                if (_stageTheme != null && _stageTheme.IsTechnika3Arcade)
                {
                    DrawLiveCenterDivider(graphics, comboCount, feverActive, frame.CurrentScan);
                    DrawLiveStageHeader(graphics, comboCount, score, feverActive, frame.CurrentScan);
                }

                DrawScanlines(graphics);

                IReadOnlyList<ProjectedGameplayNote> notes = frame.Notes;

                // Links first, and not only so the lines pass under the heads: the walk that
                // finds the runs is also what tells a chain head which way its arrow points.
                DrawGroupLinks(graphics, notes);
                for (int i = 0; i < notes.Count; i++)
                {
                    DrawNote(graphics, notes[i], _headAngles[i]);
                }

                DrawHitEffects(graphics, notes);
                DrawLiveComboAndJudgement(graphics, comboCount, lastHitAgeSeconds, feverActive);
                DrawCountdown(graphics);
            }
            finally
            {
                graphics.SmoothingMode = prevSmooth;
                graphics.InterpolationMode = prevInterp;
                graphics.CompositingMode = prevCompMode;
                graphics.CompositingQuality = prevComp;
            }
        }

        private void FillLetterboxBackdrop(Graphics g, RectangleF viewport, Rectangle chromeRect)
        {
            Color backdropColor = _stageTheme != null ? _stageTheme.BackdropColor : _theme.Backdrop;
            if (_backdropBrush == null || _backdropBrushColor != backdropColor)
            {
                if (_backdropBrush != null) _backdropBrush.Dispose();
                _backdropBrushColor = backdropColor;
                _backdropBrush = new SolidBrush(backdropColor);
            }

            float vpLeft = viewport.Left;
            float vpTop = viewport.Top;
            float vpRight = viewport.Right;
            float vpBottom = viewport.Bottom;

            CompositingMode prev = g.CompositingMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            if (chromeRect.Top > vpTop)
            {
                g.FillRectangle(_backdropBrush, vpLeft, vpTop, viewport.Width, chromeRect.Top - vpTop);
            }
            if (chromeRect.Bottom < vpBottom)
            {
                g.FillRectangle(_backdropBrush, vpLeft, chromeRect.Bottom, viewport.Width, vpBottom - chromeRect.Bottom);
            }
            if (chromeRect.Left > vpLeft)
            {
                g.FillRectangle(_backdropBrush, vpLeft, chromeRect.Top, chromeRect.Left - vpLeft, chromeRect.Height);
            }
            if (chromeRect.Right < vpRight)
            {
                g.FillRectangle(_backdropBrush, chromeRect.Right, chromeRect.Top, vpRight - chromeRect.Right, chromeRect.Height);
            }
            g.CompositingMode = prev;
        }

        // -----------------------------------------------------------------------------------
        // Chrome
        // -----------------------------------------------------------------------------------

        private void EnsureChrome(RectangleF viewport, bool showBga)
        {
            int laneCount = _projection == null ? 0 : _projection.LaneCount;
            int vpW = Math.Max(1, (int)Math.Ceiling(viewport.Width));
            int vpH = Math.Max(1, (int)Math.Ceiling(viewport.Height));
            bool includeHeader = _stageTheme != null && _stageTheme.HasHeaderArt;
            double contentTop = includeHeader ? 0.0 : TechnikaPlayfieldMetrics.PlayfieldTop;

            int localLeft = Math.Max(0, (int)Math.Floor(_fit.X(0)));
            int localTop = Math.Max(0, (int)Math.Floor(_fit.Y(contentTop)));
            int localRight = Math.Min(vpW, (int)Math.Ceiling(_fit.X(TechnikaPlayfieldMetrics.NativeWidth)));
            int localBottom = Math.Min(vpH, (int)Math.Ceiling(_fit.Y(TechnikaPlayfieldMetrics.NativeHeight)));
            int width = Math.Max(1, localRight - localLeft);
            int height = Math.Max(1, localBottom - localTop);

            if (_chrome != null &&
                _chromeViewportW == vpW && _chromeViewportH == vpH &&
                _chromeWidth == width && _chromeHeight == height &&
                _chromeLocalX == localLeft && _chromeLocalY == localTop &&
                _chromeLaneCount == laneCount &&
                _chromeShowBga == showBga &&
                string.Equals(_chromeStageThemeId, _stageThemeId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_chromeSongTitle, _songTitle, StringComparison.Ordinal))
            {
                return;
            }

            DisposeChrome();
            _chrome = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            _chromeViewportW = vpW;
            _chromeViewportH = vpH;
            _chromeWidth = width;
            _chromeHeight = height;
            _chromeLocalX = localLeft;
            _chromeLocalY = localTop;
            _chromeLaneCount = laneCount;
            _chromeShowBga = showBga;
            _chromeStageThemeId = _stageThemeId;
            _chromeSongTitle = _songTitle;

            using (Graphics g = Graphics.FromImage(_chrome))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                g.TranslateTransform(-localLeft, -localTop);

                var local = new RectangleF(localLeft, localTop, width, height);
                Color backdropColor = _stageTheme != null ? _stageTheme.BackdropColor : _theme.Backdrop;
                using (var backdrop = new SolidBrush(backdropColor))
                {
                    g.FillRectangle(backdrop, local);
                }

                if (!HasPlayfield)
                {
                    return;
                }

                if (showBga)
                {
                    // Punch a transparent hole over the note field so the BGA layer
                    // underneath shows through; rails still draw on top.
                    RectangleF hole = NoteFieldBounds();
                    if (hole.Width >= 1f && hole.Height >= 1f)
                    {
                        var prev = g.CompositingMode;
                        g.CompositingMode = CompositingMode.SourceCopy;
                        using (var clear = new SolidBrush(Color.Transparent))
                        {
                            g.FillRectangle(clear, hole);
                        }
                        g.CompositingMode = prev;
                    }
                }

                DrawHalfChrome(g, true, laneCount, showBga);
                DrawHalfChrome(g, false, laneCount, showBga);
                // Arcade dual-scan cabinet: thin centre divider between the two halves.
                DrawDividerChrome(g);
                if (_stageTheme != null && _stageTheme.HasHeaderArt)
                {
                    DrawStageHeaderChrome(g, laneCount);
                }
            }
        }

        private RectangleF NoteFieldBounds()
        {
            float left = (float)_fit.X(TechnikaPlayfieldMetrics.SidebarWidth);
            float top = (float)_fit.Y(TechnikaPlayfieldMetrics.PlayfieldTop);
            float width = (float)_fit.Length(
                TechnikaPlayfieldMetrics.NativeWidth -
                (2.0 * TechnikaPlayfieldMetrics.SidebarWidth));
            float height = (float)_fit.Length(
                TechnikaPlayfieldMetrics.PlayfieldBottom -
                TechnikaPlayfieldMetrics.PlayfieldTop);
            if (width < 1f || height < 1f)
            {
                return RectangleF.Empty;
            }
            return new RectangleF(left, top, width, height);
        }

        private void BlitBgaWithChromeComposite(
            Graphics g,
            Image frame,
            int bgaFrameVersion,
            int chromeScreenX,
            int chromeScreenY)
        {
            if (frame == null || _chrome == null || _chromeWidth <= 0 || _chromeHeight <= 0)
            {
                return;
            }

            bool canReuse = bgaFrameVersion > 0 &&
                _bgaChromeComposite != null &&
                ReferenceEquals(_bgaChromeFrameRef, frame) &&
                ReferenceEquals(_bgaChromeLayerRef, _chrome) &&
                _bgaChromeVersion == bgaFrameVersion &&
                _bgaChromeComposite.Width == _chromeWidth &&
                _bgaChromeComposite.Height == _chromeHeight;

            if (!canReuse)
            {
                if (_bgaChromeComposite == null ||
                    _bgaChromeComposite.Width != _chromeWidth ||
                    _bgaChromeComposite.Height != _chromeHeight)
                {
                    _bgaChromeComposite?.Dispose();
                    _bgaChromeComposite = new Bitmap(_chromeWidth, _chromeHeight, PixelFormat.Format32bppPArgb);
                }

                Color backdropColor = _stageTheme != null ? _stageTheme.BackdropColor : _theme.Backdrop;
                using (Graphics cg = Graphics.FromImage(_bgaChromeComposite))
                {
                    cg.CompositingQuality = CompositingQuality.HighSpeed;
                    cg.SmoothingMode = SmoothingMode.None;
                    cg.Clear(backdropColor);

                    if (HasPlayfield)
                    {
                        RectangleF bounds = NoteFieldBounds();
                        bounds.Offset(-_chromeLocalX, -_chromeLocalY);
                        RectangleF dest = Cover(bounds, frame.Width, frame.Height);
                        if (bounds.Width >= 1f && bounds.Height >= 1f && dest.Width >= 1f && dest.Height >= 1f)
                        {
                            cg.SetClip(bounds);
                            cg.CompositingMode = CompositingMode.SourceCopy;
                            cg.InterpolationMode = InterpolationMode.Bilinear;
                            cg.DrawImage(frame, dest);
                            cg.ResetClip();
                            cg.CompositingMode = CompositingMode.SourceOver;
                        }
                    }

                    cg.InterpolationMode = InterpolationMode.NearestNeighbor;
                    cg.DrawImageUnscaled(_chrome, 0, 0);
                }

                _bgaChromeFrameRef = frame;
                _bgaChromeLayerRef = _chrome;
                _bgaChromeVersion = bgaFrameVersion;
            }

            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImageUnscaled(_bgaChromeComposite, chromeScreenX, chromeScreenY);
            g.CompositingMode = CompositingMode.SourceOver;
        }

        /// <summary>Uniform scale that fills <paramref name="bounds"/>, cropping overflow.</summary>
        private static RectangleF Cover(RectangleF bounds, int pixelWidth, int pixelHeight)
        {
            if (pixelWidth <= 0 || pixelHeight <= 0 || bounds.Width <= 0f || bounds.Height <= 0f)
            {
                return RectangleF.Empty;
            }

            float scale = Math.Max(bounds.Width / pixelWidth, bounds.Height / pixelHeight);
            float width = pixelWidth * scale;
            float height = pixelHeight * scale;
            return new RectangleF(
                bounds.X + ((bounds.Width - width) / 2f),
                bounds.Y + ((bounds.Height - height) / 2f),
                width,
                height);
        }

        private void DrawHalfChrome(Graphics g, bool isTopHalf, int laneCount, bool showBga)
        {
            double top = _fit.Y(TechnikaPlayfieldMetrics.HalfTop(isTopHalf));
            double height = _fit.Length(TechnikaPlayfieldMetrics.HalfHeight(isTopHalf));
            double left = _fit.X(0);
            double width = _fit.Length(TechnikaPlayfieldMetrics.NativeWidth);

            if (!showBga)
            {
                Color fieldColor = _stageTheme != null
                    ? (isTopHalf ? _stageTheme.FieldUpperColor : _stageTheme.FieldLowerColor)
                    : _theme.FieldFor(isTopHalf);
                using (var field = new SolidBrush(fieldColor))
                {
                    g.FillRectangle(field,
                        (float)left, (float)top, (float)width, (float)height);
                }
            }
            // When BGA is on the note field stays transparent so the video shows through;
            // side rails still frame the tracks.

            // Side rails: static fill only when no animated arcade sidebar strip is loaded.
            double rail = _fit.Length(TechnikaPlayfieldMetrics.SidebarWidth);
            if (rail >= 1 && (_stageTheme == null || !_stageTheme.HasAnimatedSidebars))
            {
                Color sidebarColor = _stageTheme != null
                    ? Color.FromArgb(255,
                        Math.Min(255, _stageTheme.BackdropColor.R + 10),
                        Math.Min(255, _stageTheme.BackdropColor.G + 12),
                        Math.Min(255, _stageTheme.BackdropColor.B + 16))
                    : _theme.SidebarFill;
                using (var sidebar = new SolidBrush(sidebarColor))
                {
                    g.FillRectangle(sidebar,
                        (float)left, (float)top, (float)rail, (float)height);
                    g.FillRectangle(sidebar,
                        (float)(left + width - rail), (float)top, (float)rail, (float)height);
                }
                if (_stageTheme != null)
                {
                    using (var accentPen = new Pen(Color.FromArgb(110, _stageTheme.AccentColor), 1.5f))
                    {
                        g.DrawLine(accentPen,
                            (float)(left + rail), (float)top,
                            (float)(left + rail), (float)(top + height));
                        g.DrawLine(accentPen,
                            (float)(left + width - rail), (float)top,
                            (float)(left + width - rail), (float)(top + height));
                    }
                }
            }

            if (laneCount < 1 || showBga)
            {
                // With BGA on, skip lane rules so they do not score the video.
                return;
            }

            // Subtle vertical 4-beat guide lines across the note field, matching the arcade grid.
            double fieldLeftX = _fit.X(TechnikaPlayfieldMetrics.SidebarWidth);
            double fieldRightX = _fit.X(TechnikaPlayfieldMetrics.NativeWidth - TechnikaPlayfieldMetrics.SidebarWidth);
            using (var beatPen = new Pen(Color.FromArgb(34, 150, 190, 240), 1f))
            {
                for (int beat = 0; beat <= 4; beat++)
                {
                    double frac = TechnikaPlayfieldMetrics.NoteMarginLeft +
                        ((TechnikaPlayfieldMetrics.NoteMarginRight - TechnikaPlayfieldMetrics.NoteMarginLeft) * (beat / 4.0));
                    float bx = (float)Snap(_fit.X(frac * TechnikaPlayfieldMetrics.NativeWidth));
                    g.DrawLine(beatPen, bx, (float)top, bx, (float)(top + height));
                }
            }

            // Lane separators. The stack occupies the middle 90% of the half, which is the
            // space the projector's lane centre runs over.
            double inset = TechnikaPlayfieldMetrics.LaneInset;
            for (int lane = 0; lane <= laneCount; lane++)
            {
                double localY = inset + ((1.0 - (2.0 * inset)) * lane / laneCount);
                double y = Snap(_fit.Y(TechnikaPlayfieldMetrics.HalfTop(isTopHalf) +
                    (localY * TechnikaPlayfieldMetrics.HalfHeight(isTopHalf))));
                g.DrawLine(_theme.LaneRule,
                    (float)fieldLeftX, (float)y, (float)fieldRightX, (float)y);
            }
        }

        private void DrawDividerChrome(Graphics g)
        {
            // Match the arcade: a thin black bar across the note field only (not the rails).
            double coreTop = _fit.Y(TechnikaPlayfieldMetrics.DividerCoreTop);
            double coreHeight = Math.Max(1.0,
                _fit.Length(TechnikaPlayfieldMetrics.DividerCoreHeight));
            double left = _fit.X(TechnikaPlayfieldMetrics.SidebarWidth);
            double width = _fit.Length(
                TechnikaPlayfieldMetrics.NativeWidth -
                (2.0 * TechnikaPlayfieldMetrics.SidebarWidth));

            Color dividerColor = _stageTheme != null ? _stageTheme.DividerColor : Color.Black;
            using (var core = new SolidBrush(dividerColor))
            {
                g.FillRectangle(core,
                    (float)left, (float)coreTop, (float)width, (float)coreHeight);
            }
            if (_stageTheme != null)
            {
                float midY = (float)(coreTop + coreHeight * 0.5);
                using (var accentLine = new Pen(Color.FromArgb(150, _stageTheme.AccentColor), 1f))
                {
                    g.DrawLine(accentLine, (float)left, midY, (float)(left + width), midY);
                }
            }
        }

        private void DrawStageHeaderChrome(Graphics g, int laneCount)
        {
            if (_stageTheme == null || _stageTheme.TopBg == null)
            {
                return;
            }
            var headerRect = new RectangleF(
                (float)_fit.X(0),
                (float)_fit.Y(0),
                (float)_fit.Length(TechnikaPlayfieldMetrics.NativeWidth),
                (float)_fit.Length(TechnikaPlayfieldMetrics.HeaderHeight));
            if (headerRect.Width < 2f || headerRect.Height < 2f)
            {
                return;
            }
            var prevInterp = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(_stageTheme.TopBg, headerRect);

            if (_stageTheme.IsTechnika3Arcade)
            {
                // Bake static title, mode label, and lane badge once into _chrome
                // instead of running 3x ClearType GDI+ DrawString on every playback frame.
                DrawStageHeaderStaticText(g, 0f, 0f, laneCount);
            }
            else
            {
                if (_stageTheme.EnergyBar != null)
                {
                    float barW = (float)_fit.Length(460.0);
                    float barH = (float)_fit.Length(Math.Max(16.0, Math.Min(34.0,
                        460.0 * (_stageTheme.EnergyBar.Height / (double)Math.Max(1, _stageTheme.EnergyBar.Width)))));
                    float barX = (float)_fit.X(42.0);
                    float barY = (float)_fit.Y((TechnikaPlayfieldMetrics.HeaderHeight - barH / _fit.Scale) * 0.5);
                    g.DrawImage(_stageTheme.EnergyBar, new RectangleF(barX, barY, barW, barH));
                }
                if (_stageTheme.FeverBg != null)
                {
                    float feverW = (float)_fit.Length(480.0);
                    float feverH = (float)_fit.Length(8.0);
                    float feverX = (float)_fit.X((TechnikaPlayfieldMetrics.NativeWidth - 480.0) * 0.5);
                    float feverY = (float)_fit.Y(TechnikaPlayfieldMetrics.HeaderHeight - 10.0);
                    g.DrawImage(_stageTheme.FeverBg, new RectangleF(feverX, feverY, feverW, feverH));
                    if (_stageTheme.FeverBar != null)
                    {
                        g.DrawImage(_stageTheme.FeverBar, new RectangleF(feverX, feverY + feverH * 0.25f, feverW * 0.65f, feverH * 0.5f));
                    }
                }
            }
            g.InterpolationMode = prevInterp;
        }

        private void DrawStageHeaderStaticText(Graphics g, float offsetX, float offsetY, int laneCount)
        {
            EnsureHudFonts();
            GraphicsState textState = g.Save();
            try
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                string titleText = string.IsNullOrWhiteSpace(_songTitle) ? "DJMAX TECHNIKA 3" : _songTitle;
                string modeText = string.IsNullOrWhiteSpace(_stageTheme.ModeLabel) ? "POP MIXING" : _stageTheme.ModeLabel;
                int lanes = laneCount > 0 ? laneCount : 4;
                using (var titleBrush = new SolidBrush(Color.FromArgb(245, 245, 250, 255)))
                using (var modeBrush = new SolidBrush(Color.FromArgb(220, _stageTheme.AccentColor)))
                using (var lvlBrush = new SolidBrush(Color.FromArgb(255, 255, 255, 255)))
                {
                    g.DrawString(modeText, _hudModeFont, modeBrush,
                        new RectangleF(offsetX + (float)_fit.X(88.0), offsetY + (float)_fit.Y(10.0), (float)_fit.Length(276.0), (float)_fit.Length(18.0)),
                        _leftCenterFormat);
                    g.DrawString(titleText, _hudTitleFont, titleBrush,
                        new RectangleF(offsetX + (float)_fit.X(88.0), offsetY + (float)_fit.Y(28.0), (float)_fit.Length(278.0), (float)_fit.Length(30.0)),
                        _leftCenterFormat);
                    g.DrawString(lanes + "L", _hudLevelFont, lvlBrush,
                        new RectangleF(offsetX + (float)_fit.X(376.0), offsetY + (float)_fit.Y(12.0), (float)_fit.Length(68.0), (float)_fit.Length(46.0)),
                        _countdownFormat);
                }
            }
            finally
            {
                g.Restore(textState);
            }
        }

        private void DrawAnimatedSidebars(Graphics g, double beatPhase)
        {
            Bitmap[] frames = _stageTheme.SidebarFrames;
            if (frames == null || frames.Length == 0)
            {
                return;
            }
            double wrapped = beatPhase - Math.Floor(beatPhase);
            int idx = Math.Max(0, Math.Min(frames.Length - 1, (int)(wrapped * frames.Length)));
            Bitmap railBmp = frames[idx];
            if (railBmp == null)
            {
                return;
            }

            float railW = (float)_fit.Length(TechnikaPlayfieldMetrics.SidebarWidth);
            if (railW < 1f) return;

            float leftX = (float)ScreenX(0);
            float rightX = (float)ScreenX(TechnikaPlayfieldMetrics.NativeWidth - TechnikaPlayfieldMetrics.SidebarWidth);
            float topY = (float)ScreenY(TechnikaPlayfieldMetrics.UpperFieldTop);
            float topH = (float)_fit.Length(TechnikaPlayfieldMetrics.UpperFieldHeight);
            float botY = (float)ScreenY(TechnikaPlayfieldMetrics.LowerFieldTop);
            float botH = (float)_fit.Length(TechnikaPlayfieldMetrics.LowerFieldHeight);

            g.FillRectangle(_sidebarBgBrush, leftX, topY, railW, topH + botH);
            g.FillRectangle(_sidebarBgBrush, rightX, topY, railW, topH + botH);

            int targetW = Math.Max(1, (int)Math.Round(railW));
            int targetTopH = Math.Max(1, (int)Math.Round(topH));
            int targetBotH = Math.Max(1, (int)Math.Round(botH));
            int lx = (int)Math.Round(leftX);
            int rx = (int)Math.Round(rightX);
            int ty = (int)Math.Round(topY);
            int by = (int)Math.Round(botY);

            Bitmap topRail = GetOrBakeScaledSprite(railBmp, targetW, targetTopH, 100, false);
            if (topRail != null)
            {
                g.DrawImageUnscaled(topRail, lx, ty);
                g.DrawImageUnscaled(topRail, rx, ty);
            }
            Bitmap botRail = targetBotH == targetTopH
                ? topRail
                : GetOrBakeScaledSprite(railBmp, targetW, targetBotH, 100, false);
            if (botRail != null)
            {
                g.DrawImageUnscaled(botRail, lx, by);
                g.DrawImageUnscaled(botRail, rx, by);
            }
        }

        private void DrawLiveCenterDivider(Graphics g, int comboCount, bool feverActive, double currentScan)
        {
            double left = ScreenX(TechnikaPlayfieldMetrics.SidebarWidth);
            double width = _fit.Length(TechnikaPlayfieldMetrics.NativeWidth - (2.0 * TechnikaPlayfieldMetrics.SidebarWidth));
            double midY = ScreenY(TechnikaPlayfieldMetrics.HalfBoundary);

            if (_stageTheme.FeverBg != null)
            {
                float railH = (float)Math.Max(2.0, _fit.Length(9.0));
                BlitCached(g, _stageTheme.FeverBg, (float)left, (float)(midY - railH * 0.5), (float)width, railH, 1.0, false);
            }

            if (_stageTheme.FeverBar != null && comboCount > 0)
            {
                double fillFraction = feverActive
                    ? 1.0
                    : Math.Min(1.0, comboCount / 25.0);
                double pulse = feverActive ? (0.78 + 0.22 * Math.Abs(Math.Sin(currentScan * Math.PI * 4.0))) : 0.9;
                float barH = (float)Math.Max(2.0, _fit.Length(feverActive ? 10.0 : 6.5));
                float fillW = (float)(width * fillFraction);
                float fillX = (float)(left + (width - fillW) * 0.5);
                BlitCached(g, _stageTheme.FeverBar, fillX, (float)(midY - barH * 0.5), fillW, barH, pulse, false);
            }
        }

        private void DrawLiveStageHeader(Graphics g, int comboCount, int score, bool feverActive, double currentScan)
        {
            if (_stageTheme == null || !_stageTheme.IsTechnika3Arcade)
            {
                return;
            }

            // Static header text is baked into _chrome when HasPlayfield is true;
            // only draw live fallback text if no playfield chrome was built.
            if (!HasPlayfield)
            {
                int lanes = _projection != null && _projection.LaneCount > 0 ? _projection.LaneCount : 4;
                DrawStageHeaderStaticText(g, _vpX, _vpY, lanes);
            }

            // 1. Animated 18-frame Groove Meter inside the metallic recess (x=467..904, y=18..46).
            Bitmap[] grooveFrames = _stageTheme.GrooveBarFrames;
            if (grooveFrames != null && grooveFrames.Length > 0)
            {
                double phase = (currentScan * 2.5) - Math.Floor(currentScan * 2.5);
                int fIdx = Math.Max(0, Math.Min(grooveFrames.Length - 1, (int)(phase * grooveFrames.Length)));
                Bitmap grooveBmp = grooveFrames[fIdx];
                if (grooveBmp != null)
                {
                    double fill = comboCount <= 0
                        ? 0.72
                        : Math.Min(1.0, 0.72 + Math.Min(0.28, comboCount * 0.008));
                    int gx = (int)Math.Round(ScreenX(467.0));
                    int gy = (int)Math.Round(ScreenY(18.0));
                    int gw = Math.Max(1, (int)Math.Round(_fit.Length(437.0)));
                    int gh = Math.Max(1, (int)Math.Round(_fit.Length(28.0)));
                    int clipW = Math.Max(1, Math.Min(gw, (int)Math.Round(gw * fill)));
                    Bitmap cachedGroove = GetOrBakeScaledSprite(grooveBmp, gw, gh, 100, false);
                    if (cachedGroove != null)
                    {
                        if (clipW >= gw)
                        {
                            g.DrawImageUnscaled(cachedGroove, gx, gy);
                        }
                        else
                        {
                            g.DrawImage(cachedGroove,
                                new Rectangle(gx, gy, clipW, gh),
                                0, 0, clipW, gh,
                                GraphicsUnit.Pixel);
                        }
                    }
                }
            }

            // 2. Live 7-digit orange SCORE and 4-digit blue MAX COMBO digits (zero string alloc).
            DrawHudNumberRightAligned(
                g,
                _stageTheme.ScoreHudDigits,
                score,
                7,
                1106.0,
                16.0,
                15.0,
                10.6);
            DrawHudNumberRightAligned(
                g,
                _stageTheme.ComboHudDigits,
                comboCount,
                4,
                1106.0,
                41.0,
                13.5,
                10.2);

            // 3. Right-hand FEVER button (x=1116..1269, y=11..55).
            float feverX = (float)ScreenX(1116.0);
            float feverY = (float)ScreenY(11.0);
            float feverW = (float)_fit.Length(153.0);
            float feverH = (float)_fit.Length(44.0);
            if (feverActive && _stageTheme.FeverButton != null)
            {
                double glow = 0.84 + 0.16 * Math.Abs(Math.Sin(currentScan * Math.PI * 4.0));
                BlitCached(g, _stageTheme.FeverButton, feverX, feverY, feverW, feverH, glow, false);
                if (_stageTheme.FeverTextOn != null)
                {
                    float tw = (float)_fit.Length(82.0);
                    float th = (float)_fit.Length(23.0);
                    BlitCached(g, _stageTheme.FeverTextOn,
                        feverX + (feverW - tw) * 0.5f, feverY + (feverH - th) * 0.5f, tw, th, 1.0, false);
                }
            }
            else if (_stageTheme.FeverTextOff != null)
            {
                float tw = (float)_fit.Length(116.0);
                float th = (float)_fit.Length(20.0);
                BlitCached(g, _stageTheme.FeverTextOff,
                    feverX + (feverW - tw) * 0.5f, feverY + (feverH - th) * 0.5f, tw, th, 0.85, false);
            }
        }

        private void DrawHudNumberRightAligned(
            Graphics g,
            Bitmap[] digits,
            int value,
            int minDigits,
            double rightNativeX,
            double topNativeY,
            double digitNativeH,
            double stepNativeX)
        {
            if (digits == null || digits.Length < 10)
            {
                return;
            }
            int remaining = value < 0 ? 0 : value;
            int count = 0;
            do
            {
                _digitScratch[count++] = remaining % 10;
                remaining /= 10;
            }
            while ((remaining > 0 || count < minDigits) && count < _digitScratch.Length);

            int drawY = (int)Math.Round(ScreenY(topNativeY));
            int targetH = Math.Max(1, (int)Math.Round(_fit.Length(digitNativeH)));
            double curRight = rightNativeX;
            for (int i = 0; i < count; i++)
            {
                int d = _digitScratch[i];
                Bitmap bmp = digits[d];
                if (bmp != null)
                {
                    double w = digitNativeH * (bmp.Width / (double)Math.Max(1, bmp.Height));
                    int targetW = Math.Max(1, (int)Math.Round(_fit.Length(w)));
                    int drawX = (int)Math.Round(ScreenX(curRight - w));
                    Bitmap cached = GetOrBakeScaledSprite(bmp, targetW, targetH, 100, false);
                    if (cached != null)
                    {
                        g.DrawImageUnscaled(cached, drawX, drawY);
                    }
                }
                curRight -= stepNativeX;
            }
        }

        private void EnsureHudFonts()
        {
            if (_hudTitleFont != null && Math.Abs(_fit.Scale - _hudFontScale) < 0.005)
            {
                return;
            }
            DisposeHudFonts();
            _hudFontScale = _fit.Scale;
            float titleSize = Math.Max(6f, (float)_fit.Length(19.0));
            float modeSize = Math.Max(5f, (float)_fit.Length(11.5));
            float lvlSize = Math.Max(7f, (float)_fit.Length(22.0));
            _hudTitleFont = new Font("Segoe UI", titleSize, FontStyle.Bold, GraphicsUnit.Pixel);
            _hudModeFont = new Font("Segoe UI", modeSize, FontStyle.Bold, GraphicsUnit.Pixel);
            _hudLevelFont = new Font("Segoe UI", lvlSize, FontStyle.Bold, GraphicsUnit.Pixel);
        }

        private void DisposeHudFonts()
        {
            if (_hudTitleFont != null) { _hudTitleFont.Dispose(); _hudTitleFont = null; }
            if (_hudModeFont != null) { _hudModeFont.Dispose(); _hudModeFont = null; }
            if (_hudLevelFont != null) { _hudLevelFont.Dispose(); _hudLevelFont = null; }
        }

        private void ComputeLivePlaybackStats(out int comboCount, out double lastHitAgeSeconds)
        {
            comboCount = 0;
            lastHitAgeSeconds = double.PositiveInfinity;
            if (_projection == null || _frame == null)
            {
                return;
            }
            IReadOnlyList<ProjectedGameplayNote> all = _projection.Notes;
            if (all == null || all.Count == 0)
            {
                return;
            }

            double currentPulse = _frame.CurrentScan * PulsesPerScan;
            // Binary search for the count of notes with Pulse <= currentPulse.
            int lo = 0;
            int hi = all.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (all[mid].Pulse <= currentPulse)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }
            comboCount = lo;
            if (lo > 0)
            {
                double deltaPulses = Math.Max(0.0, currentPulse - all[lo - 1].Pulse);
                double scanSec = _projection.ScanSeconds > 0.0 ? _projection.ScanSeconds : 2.0;
                lastHitAgeSeconds = (deltaPulses / PulsesPerScan) * scanSec;
            }
        }

        private void DrawLiveComboAndJudgement(
            Graphics g,
            int comboCount,
            double lastHitAgeSeconds,
            bool feverActive)
        {
            if (_stageTheme == null || comboCount <= 0 || double.IsInfinity(lastHitAgeSeconds) || lastHitAgeSeconds > 0.75)
            {
                return;
            }

            // Fade smoothly between 0.35s and 0.75s after the most recent hit.
            double opacity = lastHitAgeSeconds <= 0.35
                ? 0.90
                : Math.Max(0.0, 0.90 * (1.0 - ((lastHitAgeSeconds - 0.35) / 0.40)));
            if (opacity <= 0.02)
            {
                return;
            }

            // Crisp arcade hit-pop bounce: 1.18 -> 1.0 over the first 75ms (quantized to 4 steps for sprite cache hits).
            double pop = 1.0;
            if (lastHitAgeSeconds < 0.075)
            {
                double rawPop = 0.18 * (1.0 - (lastHitAgeSeconds / 0.075));
                pop = 1.0 + Math.Round(rawPop / 0.06) * 0.06;
            }

            double centerX = ScreenX(TechnikaPlayfieldMetrics.NativeWidth * 0.5);
            double dividerY = ScreenY(TechnikaPlayfieldMetrics.HalfBoundary);

            // 1. Iconic 100% Rainbow MAX (or golden Fever MAX) judgement just above the center divider.
            Bitmap judgeBmp = feverActive
                ? (_stageTheme.JudgeFeverMax ?? _stageTheme.JudgeMax)
                : (_stageTheme.JudgeMax ?? _stageTheme.JudgeFeverMax);
            if (judgeBmp != null)
            {
                double jH = _fit.Length(46.0) * pop;
                double jW = jH * (judgeBmp.Width / (double)Math.Max(1, judgeBmp.Height));
                double jY = dividerY - _fit.Length(36.0) - (jH * 0.5);
                BlitCached(g, judgeBmp, (float)(centerX - jW * 0.5), (float)jY, (float)jW, (float)jH, opacity, false);
            }

            // 2. Iconic pink-white-cyan Technika 3 combo digits just below the divider.
            if (_stageTheme.HasComboArt && comboCount >= 2)
            {
                int remaining = comboCount;
                int count = 0;
                while (remaining > 0 && count < _digitScratch.Length)
                {
                    _digitScratch[count++] = remaining % 10;
                    remaining /= 10;
                }
                double dH = _fit.Length(66.0) * pop;
                double spacing = _fit.Length(4.0);
                double totalW = 0.0;
                for (int i = count - 1; i >= 0; i--)
                {
                    Bitmap db = _stageTheme.ComboDigits[_digitScratch[i]];
                    if (db != null)
                    {
                        totalW += dH * (db.Width / (double)Math.Max(1, db.Height));
                        if (i < count - 1) totalW += spacing;
                    }
                }
                double curX = centerX - (totalW * 0.5);
                double dY = dividerY + _fit.Length(10.0);
                double digitOpacity = opacity * 0.92;
                for (int i = count - 1; i >= 0; i--)
                {
                    Bitmap db = _stageTheme.ComboDigits[_digitScratch[i]];
                    if (db == null) continue;
                    double dW = dH * (db.Width / (double)Math.Max(1, db.Height));
                    BlitCached(g, db, (float)curX, (float)dY, (float)dW, (float)dH, digitOpacity, false);
                    curX += dW + spacing;
                }
            }
        }

        // -----------------------------------------------------------------------------------
        // Scanlines
        // -----------------------------------------------------------------------------------

        private void DrawScanlines(Graphics g)
        {
            // Blind draws no sweep at all; Blink gates it on the musical phase. Both lines in
            // a handover share that phase, so they flash together rather than independently.
            if (_lineEffector == TechnikaLineEffector.Blind)
            {
                return;
            }
            bool visible = LineVisibleAt(_frame.CurrentPhase);
            if (!visible && _frame.CurrentPhase < HandoverPhase)
            {
                return;
            }

            bool currentIsTop = (_frame.CurrentIntScan & 1) == 1;
            if (visible)
            {
                DrawScanline(g, currentIsTop, _frame.CurrentPhase);
            }

            // During the handover the arcade shows both: the outgoing scan finishing its
            // sweep and the incoming one already parked at its start.
            if (_frame.CurrentPhase >= HandoverPhase &&
                LineVisibleAt(0.0))
            {
                DrawScanline(g, !currentIsTop, 0.0);
            }
        }

        private void DrawScanline(Graphics g, bool isTopHalf, double phase)
        {
            bool rightward = SweepRightward(isTopHalf);
            double left = TechnikaPlayfieldMetrics.NoteMarginLeft;
            double right = TechnikaPlayfieldMetrics.NoteMarginRight;
            double travel = (right - left) * phase;
            double normalizedX = rightward ? left + travel : right - travel;
            double edgeX = normalizedX * TechnikaPlayfieldMetrics.NativeWidth;

            bool useStageScanline = _stageTheme != null && _stageTheme.ScanlineForward != null;
            double scanW = TechnikaPlayfieldMetrics.ScanlineWidth;
            double leadOffset = TechnikaPlayfieldMetrics.ScanlineLeadingEdgeOffset;
            if (useStageScanline)
            {
                Image refImg = _stageTheme.ScanlineForward;
                double aspectW = TechnikaPlayfieldMetrics.ScanlineHeight *
                    (refImg.Width / (double)Math.Max(1, refImg.Height));
                scanW = Math.Max(92.0, Math.Min(TechnikaPlayfieldMetrics.ScanlineWidth, aspectW * 1.15));
                leadOffset = scanW * _stageTheme.ScanlineLeadingEdgeFraction;
            }

            // Place the quad so its bright edge lands on the hit point; the wash trails
            // behind, which is why the offset flips with the sweep direction.
            double quadLeft = rightward
                ? edgeX - leadOffset
                : edgeX - (scanW - leadOffset);

            var quad = new RectangleF(
                (float)ScreenX(quadLeft),
                (float)ScreenY(isTopHalf
                    ? TechnikaPlayfieldMetrics.ScanlineUpperTop
                    : TechnikaPlayfieldMetrics.ScanlineLowerTop),
                (float)_fit.Length(scanW),
                (float)_fit.Length(TechnikaPlayfieldMetrics.ScanlineHeight));

            double halfTop = ScreenY(TechnikaPlayfieldMetrics.HalfTop(isTopHalf));
            double halfHeight = _fit.Length(TechnikaPlayfieldMetrics.HalfHeight(isTopHalf));
            int clipLeft = (int)Math.Floor(ScreenX(0));
            int clipTop = (int)Math.Round(halfTop);
            int clipRight = (int)Math.Ceiling(ScreenX(TechnikaPlayfieldMetrics.NativeWidth));
            int clipBottom = (int)Math.Round(halfTop + halfHeight);
            var halfClip = new Rectangle(clipLeft, clipTop, Math.Max(1, clipRight - clipLeft), Math.Max(1, clipBottom - clipTop));

            // Clip analytically in integer pixels against the half rectangle so the
            // scanline blits 1:1 from pre-baked sprites without Graphics.Save/SetClip/Restore.
            if (useStageScanline)
            {
                Image wash = rightward ? _stageTheme.ScanlineForward : _stageTheme.ScanlineReverse;
                if (wash != null)
                {
                    BlitCachedClipped(g, wash, quad.X, quad.Y, quad.Width, quad.Height, halfClip, 0.96, false);
                }
                Bitmap[] shineFrames = _stageTheme.ScanlineShineFrames;
                if (shineFrames != null && shineFrames.Length > 0)
                {
                    double beatPhase = (_frame.CurrentScan * ShineLoopsPerScan);
                    double frac = beatPhase - Math.Floor(beatPhase);
                    int sfIdx = Math.Max(0, Math.Min(shineFrames.Length - 1, (int)(frac * shineFrames.Length)));
                    Bitmap sf = shineFrames[sfIdx];
                    if (sf != null)
                    {
                        double sw = _fit.Length(38.0);
                        double edgePx = ScreenX(edgeX);
                        BlitCachedClipped(g, sf, (float)(edgePx - sw * 0.5), quad.Y, (float)sw, quad.Height, halfClip, 0.85, false);
                    }
                }
                else
                {
                    Image shine = rightward ? _stageTheme.ScanlineShineForward : _stageTheme.ScanlineShineReverse;
                    if (shine != null)
                    {
                        double shineAlpha = 0.35 + 0.35 * Math.Abs(Math.Sin(_frame.CurrentScan * Math.PI * 2.0));
                        BlitCachedClipped(g, shine, quad.X, quad.Y, quad.Width, quad.Height, halfClip, shineAlpha, false);
                    }
                }
            }
            else
            {
                Image wash = rightward ? _theme.ScanlineForward : _theme.ScanlineReverse;
                if (wash != null)
                {
                    BlitCachedClipped(g, wash, quad.X, quad.Y, quad.Width, quad.Height, halfClip, 1.0, false);
                }
            }
            double edge = ScreenX(edgeX);
            g.DrawLine(_theme.ScanlineCore,
                (float)edge, (float)halfTop,
                (float)edge, (float)(halfTop + halfHeight));
        }

        // -----------------------------------------------------------------------------------
        // Notes
        // -----------------------------------------------------------------------------------

        private void DrawNote(
            Graphics g,
            ProjectedGameplayNote note,
            double angleDegrees)
        {
            if (note.State == GameplayPreviewNoteState.Inactive ||
                note.State == GameplayPreviewNoteState.Resolved)
            {
                return;
            }

            int laneCount = Math.Max(1, _projection.LaneCount);
            double size = Math.Max(4.0,
                _fit.Length(TechnikaPlayfieldMetrics.NoteFrameSize(laneCount)));
            double centerX = ScreenNoteX(note.X);
            double centerY = ScreenNoteY(note.Y, note.IsTopHalf);
            TechnikaNoteBrushes brushes = _theme.NoteFor(note.Kind);

            // The lane box is what a whole note frame fills, at either mode's pitch; a glyph
            // authored on a smaller canvas than that is smaller on purpose - see
            // TechnikaNoteSprites.ScaleOf. Reading a 3-line canvas in a 4-line set as "authored
            // larger" would draw a chain head 1.29x the note it leads.
            double headSize = Math.Max(4.0, size * _sprites.ScaleFor(note.Kind));

            bool prepare = note.State == GameplayPreviewNoteState.Prepare;
            // Active holds/repeat heads stay fully opaque: the arcade does not fade them
            // out while the gesture is still being held.
            bool keepSolid = note.State == GameplayPreviewNoteState.Active &&
                (GameplayPreviewNoteKinds.HasHoldTrail(note.Kind) ||
                    note.Kind == GameplayPreviewNoteKind.RepeatHead ||
                    note.Kind == GameplayPreviewNoteKind.RepeatHeadHold);
            double opacity = keepSolid
                ? 1.0
                : (prepare ? PrepareOpacity : 1.0) * FaderOpacityFor(note);
            if (opacity <= 0.01)
            {
                // Fully faded by the note effector: no head, trail or approach - the
                // arcade's Fade Out reads as empty field at the line, not as a stack of
                // zero-alpha art.
                return;
            }

            DrawTrail(g, note, size, brushes, opacity);

            // The head draws while its own scan is on screen. Holds and RepeatHeads stay
            // drawn for the whole Active window (tail / series end) so the head does not
            // vanish mid-gesture and leave only a washed-out trail.
            bool headVisible = note.ScanIndex == _frame.CurrentIntScan ||
                note.ScanIndex == _frame.CurrentIntScan + 1;
            if (!headVisible && keepSolid)
            {
                headVisible = true;
            }
            if (!headVisible)
            {
                return;
            }

            if (note.ApproachVisible)
            {
                DrawApproach(g, note, centerX, centerY, size);
            }

            TechnikaNoteSprite sprite = _sprites.For(note.Kind);
            if (sprite != null)
            {
                Image spriteFrame = sprite.Frame(_frame.CurrentScan * ShineLoopsPerScan);
                if (spriteFrame != null)
                {
                    int targetSize = Math.Max(1, (int)Math.Round(headSize));
                    int alphaBucket = QuantizeOpacity(opacity);
                    Bitmap cachedHead = GetOrBakeScaledSprite(spriteFrame, targetSize, targetSize, alphaBucket, false);
                    if (Math.Abs(angleDegrees) <= 0.01)
                    {
                        // Fast unrotated identity-transform blit (95%+ of notes).
                        if (cachedHead != null)
                        {
                            g.DrawImageUnscaled(
                                cachedHead,
                                (int)Math.Round(centerX - (targetSize * 0.5)),
                                (int)Math.Round(centerY - (targetSize * 0.5)));
                        }
                    }
                    else
                    {
                        GraphicsState state = g.Save();
                        try
                        {
                            g.InterpolationMode = InterpolationMode.Bilinear;
                            g.TranslateTransform((float)centerX, (float)centerY);
                            g.RotateTransform((float)angleDegrees);
                            if (cachedHead != null)
                            {
                                g.DrawImage(
                                    cachedHead,
                                    (float)(-targetSize * 0.5),
                                    (float)(-targetSize * 0.5),
                                    targetSize,
                                    targetSize);
                            }
                            else
                            {
                                var head = new RectangleF(
                                    (float)(-headSize / 2.0), (float)(-headSize / 2.0),
                                    (float)headSize, (float)headSize);
                                DrawImage(g, spriteFrame, head, opacity);
                            }
                        }
                        finally
                        {
                            g.Restore(state);
                        }
                    }
                }
                return;
            }

            // The static-art fallback draws the timeline's Techmania glyphs, whose chain head
            // is authored pointing along the run rather than against it: hand back the raw
            // bearing by undoing the art-direction offset the sprite path stores. Only a head
            // the run walk actually turned carries a nonzero angle - see DrawChainLink.
            double fallbackAngle = Math.Abs(angleDegrees) > 0.01
                ? angleDegrees + HeadArtDegrees
                : 0.0;
            SmoothingMode prevSm = g.SmoothingMode;
            InterpolationMode prevIm = g.InterpolationMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.Bilinear;
            try
            {
                if (!TechnikaNoteArt.TryDrawPlayfieldHead(
                    g,
                    ToTechnikaKind(note.Kind),
                    centerX,
                    centerY,
                    size,
                    opacity,
                    fallbackAngle))
                {
                    // Vector chrome stands in for art that is missing: a filled ellipse still
                    // says where the note is and what kind it is.
                    DrawGlow(g, brushes, centerX, centerY, size * 1.44, opacity * 0.9);
                    using (var body = new SolidBrush(WithAlpha(brushes.Fill, opacity)))
                    {
                        g.FillEllipse(body,
                            (float)(centerX - (size / 2.0)), (float)(centerY - (size / 2.0)),
                            (float)size, (float)size);
                    }
                    using (var edge = new Pen(WithAlpha(brushes.Edge.Color, opacity), 1f))
                    {
                        g.DrawEllipse(edge,
                            (float)(centerX - (size / 2.0)), (float)(centerY - (size / 2.0)),
                            (float)size, (float)size);
                    }
                }
            }
            finally
            {
                g.InterpolationMode = prevIm;
                g.SmoothingMode = prevSm;
            }
        }

        /// <summary>
        /// The arcade's approach glow. With the local ring strip present it is drawn as the
        /// crescent the sweep drags through the note, asked for by where the sweep actually
        /// is: played as a swell it would only ever show its first frames, parking stray
        /// arcs a third of a lane left of every approaching note. Without the strip a
        /// converging circle says the same thing at lower fidelity.
        /// </summary>
        private void DrawApproach(
            Graphics g,
            ProjectedGameplayNote note,
            double centerX,
            double centerY,
            double size)
        {
            TechnikaNoteSprite ring = _sprites.Ring;
            if (ring == null)
            {
                double opacity = 0.30 + (0.70 * note.ApproachProgress);
                double radius = size * (0.5 + (0.45 * (1.0 - note.ApproachProgress)));
                SmoothingMode prevSm = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                try
                {
                    using (var pen = new Pen(WithAlpha(_theme.ApproachRing.Color, opacity),
                        _theme.ApproachRing.Width))
                    {
                        g.DrawEllipse(pen,
                            (float)(centerX - radius), (float)(centerY - radius),
                            (float)(radius * 2.0), (float)(radius * 2.0));
                    }
                }
                finally
                {
                    g.SmoothingMode = prevSm;
                }
                return;
            }

            double scale = _sprites.ScaleOf(ring);
            double edge = size * scale;
            if (edge <= 0.0)
            {
                return;
            }

            // Native pixels rather than screen: the ratio is what matters and the arcade's
            // own numbers are the ones the sweep width was measured in.
            double scanTravel = (TechnikaPlayfieldMetrics.NoteMarginRight -
                TechnikaPlayfieldMetrics.NoteMarginLeft) *
                TechnikaPlayfieldMetrics.NativeWidth;
            double glowNative = TechnikaPlayfieldMetrics.NoteFrameSize(
                Math.Max(1, _projection.LaneCount)) * scale;
            if (glowNative <= 0.0 || scanTravel <= 0.0)
            {
                return;
            }

            double offset = note.ApproachScanDistance * scanTravel / glowNative;
            // The light enters from the edge the sweep comes from, so its sign follows the
            // sweep's direction rather than the half - an ACW/LL/RR field otherwise drags
            // the glow in from the wrong side.
            bool rightward = SweepRightward(note.IsTopHalf);
            Image frame = ring.Sweep(rightward ? offset : -offset);
            if (frame == null)
            {
                return;
            }

            int targetEdge = Math.Max(1, (int)Math.Round(edge));
            Bitmap cachedRing = GetOrBakeScaledSprite(frame, targetEdge, targetEdge, 100, !rightward);
            if (cachedRing != null)
            {
                g.DrawImageUnscaled(
                    cachedRing,
                    (int)Math.Round(centerX - (targetEdge * 0.5)),
                    (int)Math.Round(centerY - (targetEdge * 0.5)));
            }
        }

        /// <summary>
        /// The body a held note stretches behind its head, drawn per visible scan: a hold
        /// longer than a scan crosses the divider into the half where the sweep runs the
        /// other way, so each of the two drawn scans gets the intersection of the hold's
        /// span with that scan.
        ///
        /// <para>With the arcade sheets present each segment is a body run out of the family's
        /// cross-section sheet and, on the segment holding the tail, a cap closing the far end
        /// - laid out along +x from the segment's start and mirrored on the lower half, where
        /// the sweep runs the other way: the cap has a flat side and a round one, so drawing it
        /// unmirrored down there would point it back into the note. The animation phase is the
        /// musical clock, one loop per beat. While the sweep is inside a segment's span that
        /// segment is the one being held and it draws the lit "in" variants of its art.</para>
        /// </summary>
        private void DrawTrail(
            Graphics g,
            ProjectedGameplayNote note,
            double size,
            TechnikaNoteBrushes brushes,
            double opacity)
        {
            if (note.DurationPulse <= 0 ||
                !GameplayPreviewNoteKinds.HasHoldTrail(note.Kind))
            {
                return;
            }

            double pulsesPerScan = PulsesPerScan;
            double headFloatScan = note.Pulse / pulsesPerScan;
            double tailFloatScan = (note.Pulse + note.DurationPulse) / pulsesPerScan;
            double phase = _frame.CurrentScan * ShineLoopsPerScan;

            for (int scan = _frame.CurrentIntScan; scan <= _frame.CurrentIntScan + 1; scan++)
            {
                double start = Math.Max(headFloatScan, scan);
                double end = Math.Min(tailFloatScan, scan + 1);
                if (start >= end)
                {
                    continue;
                }
                DrawTrailSegment(g, note, size, brushes, opacity, phase, scan, start, end,
                    tailFloatScan <= scan + 1);
            }
        }

        /// <summary>
        /// One scan's worth of a hold's body: the span [<paramref name="start"/>,
        /// <paramref name="end"/>] in scan units, drawn in <paramref name="scan"/>'s half and
        /// lane. <paramref name="withCap"/> is true only for the segment holding the tail; a
        /// continuation segment runs body to the scan's edge and stops, because the cap belongs
        /// to the hold's end, not to the divider it crosses. The lit "in" art follows the sweep
        /// per segment rather than per note: while the line is inside this segment's span the
        /// player is holding this part of the body, and the segment in the other half waits its
        /// turn at rest.
        /// </summary>
        private void DrawTrailSegment(
            Graphics g,
            ProjectedGameplayNote note,
            double size,
            TechnikaNoteBrushes brushes,
            double opacity,
            double phase,
            int scan,
            double start,
            double end,
            bool withCap)
        {
            bool top = (scan & 1) == 1;
            bool rightward = SweepRightward(top);
            double left = TechnikaPlayfieldMetrics.NoteMarginLeft;
            double right = TechnikaPlayfieldMetrics.NoteMarginRight;
            double fromFraction = start - scan;
            double toFraction = end - scan;
            double fromX = rightward
                ? left + ((right - left) * fromFraction)
                : right - ((right - left) * fromFraction);
            double toX = rightward
                ? left + ((right - left) * toFraction)
                : right - ((right - left) * toFraction);

            int laneCount = Math.Max(1, _projection.LaneCount);
            double inset = TechnikaPlayfieldMetrics.LaneInset;
            double localY = inset + ((1.0 - (2.0 * inset)) * (note.Lane + 0.5) / laneCount);
            double normalizedY = top ? localY / 2.0 : 0.5 + (localY / 2.0);

            double fromPointX = ScreenNoteX(fromX);
            double toPointX = ScreenNoteX(toX);
            double pointY = ScreenNoteY(normalizedY, top);
            double length = Math.Abs(toPointX - fromPointX);
            if (length < 1)
            {
                return;
            }

            bool ongoing = note.State == GameplayPreviewNoteState.Active &&
                _frame.CurrentScan >= start && _frame.CurrentScan <= end;

            // LongHoldNote: arcade longholdgauge body + line_nor_end cap (neon tube, opaque
            // along length; soft alpha only on the authored top/bottom glow and end flare).
            TechnikaNoteSprite cap = _sprites.TrailCap(note.Kind, ongoing);
            if (cap == null)
            {
                // No cap in the packaged sheets - only the actively-held trail variants ship
                // nowhere - so a themed bar spans the segment at lower fidelity, which is what
                // the trail drew for every kind before. Active segments stay solid; waiting
                // halves stay a lighter preview so they do not read as a fade-out of the hold.
                double flat = size * 0.42;
                double trailAlpha = ongoing ? opacity : (0.55 * opacity);
                using (var trail = new SolidBrush(WithAlpha(brushes.Fill, trailAlpha)))
                {
                    g.FillRectangle(trail,
                        (float)Math.Min(fromPointX, toPointX),
                        (float)(pointY - (flat / 2.0)),
                        (float)length,
                        (float)flat);
                }
                return;
            }

            // Height against the tap the whole set is authored around, exactly as a head is: the
            // arcade draws attribute 0's body 76 px tall inside a 90 px lane box and attribute
            // 12's at the full 90, and that difference is visible.
            double height = size * _sprites.ScaleOf(cap);
            double aspect = cap.FrameSize > 0 ? cap.FrameWidth / cap.FrameSize : 1.0;
            // Drag (BasicNote) tips extend past the hold end — Trilogy draws longnoteline's
            // rounded nose at x+duration. Hold/repeat caps still close flush at the end.
            bool tipPastEnd = note.Kind == GameplayPreviewNoteKind.Drag;
            double capWidth = withCap
                ? (tipPastEnd ? height * aspect : Math.Min(length, height * aspect))
                : 0.0;

            // Laid out along +x from the segment's start and mirrored when the sweep runs the
            // other way: the cap has a flat side and a round one, so drawing it unmirrored on
            // the lower half would point it back into the note.
            //
            // Hold/repeat: body through the end, cap overlaid so the authored soft flare sits
            // on solid tube rather than an open cut. Drag: body only to the hold end, tip
            // starting there and extending past — longnoteline's right-edge alpha is the
            // rounded nose; parking that flare on the end made the tip look hollow.
            bool flipX = toPointX < fromPointX;
            double capJoinOffset = (!tipPastEnd && withCap && cap.FrameSize > 0)
                ? height * (10.0 / cap.FrameSize)
                : 0.0;
            double bodyLength = tipPastEnd
                ? length
                : (withCap ? Math.Max(0.0, length - capJoinOffset) : length);

            int stripH = Math.Max(1, (int)Math.Round(height));
            int topIntY = (int)Math.Round(pointY - (stripH * 0.5));
            int alphaBucket = QuantizeOpacity(opacity);

            int bodyStart = (int)Math.Round(fromPointX);
            int bodyJoin = flipX
                ? (int)Math.Round(fromPointX - bodyLength)
                : (int)Math.Round(fromPointX + bodyLength);

            if (bodyLength > 0.5)
            {
                TechnikaNoteSprite sheet = _sprites.TrailBody(note.Kind, ongoing);
                Image run = sheet == null ? cap.Stem(phase) : sheet.Frame(phase);
                Bitmap strip = GetOrBakeScaledSprite(run, 1, stripH, alphaBucket, false);
                if (strip != null)
                {
                    int bx = flipX ? bodyJoin : bodyStart;
                    int bw = Math.Max(1, Math.Abs(bodyJoin - bodyStart));
                    g.DrawImage(
                        strip,
                        new Rectangle(bx, topIntY, bw, stripH),
                        0, 0, 1, stripH,
                        GraphicsUnit.Pixel,
                        _tileFlipAttributes);
                }
            }
            if (withCap && capWidth > 0.5)
            {
                Image capImg = cap.Frame(phase);
                double capDrawW = tipPastEnd ? capWidth : height * aspect;
                int cw = Math.Max(1, (int)Math.Round(capDrawW));
                int cx = flipX ? bodyJoin - cw : bodyJoin;
                Bitmap cachedCap = GetOrBakeScaledSprite(capImg, cw, stripH, alphaBucket, flipX);
                if (cachedCap != null)
                {
                    g.DrawImageUnscaled(cachedCap, cx, topIntY);
                }
            }
        }

        // -----------------------------------------------------------------------------------
        // Hit bursts
        // -----------------------------------------------------------------------------------

        /// <summary>
        /// The burst the sweep leaves behind it on every note it has just passed. Nothing
        /// here reads the note's state - the clock is
        /// <see cref="ProjectedGameplayNote.ApproachScanDistance"/>, so the burst outlives
        /// the note, and silent when the chart has no tempo.
        /// </summary>
        private void DrawHitEffects(Graphics g, IReadOnlyList<ProjectedGameplayNote> notes)
        {
            double effectScans = TechnikaHitFlash.ScansFor(_projection.ScanSeconds);
            double previewScale = TechnikaHitEffectProfile.PreviewScale(
                Math.Max(1, _projection.LaneCount));
            if (effectScans <= 0.0 || previewScale <= 0.0)
            {
                return;
            }

            TechnikaNoteSprite bomb = _sprites.CoolBomb;
            for (int i = 0; i < notes.Count; i++)
            {
                DrawHitEffect(g, notes[i], bomb, effectScans, previewScale);
            }
        }

        private void DrawHitEffect(
            Graphics g,
            ProjectedGameplayNote note,
            TechnikaNoteSprite bomb,
            double effectScans,
            double previewScale)
        {
            TechnikaHitEffectProfile profile = TechnikaHitEffectProfile.For(note.Kind);
            double life = effectScans * profile.Life;
            if (life <= 0.0)
            {
                return;
            }

            TechnikaHitFlash flash = TechnikaHitFlash.At(note.ApproachScanDistance / life)
                .Scaled(previewScale * profile.Scale, profile.Opacity);
            if (!flash.IsVisible)
            {
                return;
            }

            double width = _fit.Length(flash.Width);
            double height = _fit.Length(flash.Height);
            if (width <= 0.0 || height <= 0.0)
            {
                return;
            }

            double centerX = ScreenNoteX(note.X);
            double centerY = ScreenNoteY(note.Y, note.IsTopHalf);
            TechnikaNoteBrushes brushes = _theme.NoteFor(note.Kind);

            // Kept to its own half: at the arcade's authored size the burst is taller than
            // the half it fires in, and a lane at the edge of a half still can be.
            double halfTop = ScreenY(TechnikaPlayfieldMetrics.HalfTop(note.IsTopHalf));
            double halfHeight = _fit.Length(
                TechnikaPlayfieldMetrics.HalfHeight(note.IsTopHalf));
            int clipLeft = (int)Math.Floor(ScreenX(0));
            int clipTop = (int)Math.Round(halfTop);
            int clipRight = (int)Math.Ceiling(ScreenX(TechnikaPlayfieldMetrics.NativeWidth));
            int clipBottom = (int)Math.Round(halfTop + halfHeight);
            var halfClip = new Rectangle(clipLeft, clipTop, Math.Max(1, clipRight - clipLeft), Math.Max(1, clipBottom - clipTop));

            Image frame = bomb == null ? null : bomb.Shot(flash.FrameProgress);
            if (frame == null)
            {
                var half = new RectangleF(
                    (float)ScreenX(0), (float)halfTop,
                    (float)_fit.Length(TechnikaPlayfieldMetrics.NativeWidth),
                    (float)halfHeight);
                GraphicsState state = g.Save();
                try
                {
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.SetClip(half);
                    DrawGlow(g, brushes, centerX, centerY, Math.Max(width, height),
                        flash.Opacity);
                }
                finally
                {
                    g.Restore(state);
                }
            }
            else
            {
                // Quantize burst size to 4px steps and alpha to 10% buckets in a dedicated
                // cache so transient burst animation never evicts core note/HUD sprites.
                int qW = Math.Max(4, ((int)Math.Round(width) + 2) & ~3);
                int qH = Math.Max(4, ((int)Math.Round(height) + 2) & ~3);
                int alphaBucket = QuantizeOpacity10(flash.Opacity);
                if (alphaBucket <= 0)
                {
                    return;
                }
                Bitmap cachedBurst = GetOrBakeHitBurstSprite(frame, qW, qH, alphaBucket);
                if (cachedBurst != null)
                {
                    int dx = (int)Math.Round(centerX - (qW * 0.5));
                    int dy = (int)Math.Round(centerY - (qH * 0.5));
                    BlitBitmapClipped(g, cachedBurst, dx, dy, halfClip);
                }
            }
        }

        // -----------------------------------------------------------------------------------
        // Run links
        // -----------------------------------------------------------------------------------

        /// <summary>
        /// The bar the arcade runs through a chain or a repeat run: several notes joined
        /// by one line, read off the run rather than any single note. Drawn before the
        /// heads, so the line passes under them as it does in the arcade.
        /// </summary>
        private void DrawGroupLinks(Graphics g, IReadOnlyList<ProjectedGameplayNote> notes)
        {
            PrepareHeadAngles(notes.Count);
            GroupRuns(notes);

            for (int run = 0; run < _runCount; run++)
            {
                DrawGroupLink(g, notes, run);
            }
        }

        private void GroupRuns(IReadOnlyList<ProjectedGameplayNote> notes)
        {
            if (_runOf.Length < notes.Count)
            {
                _runOf = new int[Math.Max(notes.Count, 64)];
            }
            _openRunCount = 0;
            _runCount = 0;

            for (int i = 0; i < notes.Count; i++)
            {
                _runOf[i] = NoRun;

                ProjectedGameplayNote note = notes[i];
                int family = LinkFamily(note.Kind);
                if (family == NoFamily)
                {
                    continue;
                }

                int lane = family == RepeatFamily ? note.Lane : AnyLane;
                int slot = IndexOfOpenRun(family, lane, note.IsTopHalf, note.ScanIndex);
                if (slot < 0 || IsRunHead(note.Kind))
                {
                    slot = StartRun(family, lane, note.IsTopHalf, note.ScanIndex);
                }

                _runOf[i] = _openRuns[slot].Run;
            }
        }

        private int StartRun(int family, int lane, bool isTopHalf, int scanIndex)
        {
            int slot = IndexOfOpenRun(family, lane, isTopHalf, scanIndex);
            if (slot < 0)
            {
                if (_openRunCount == _openRuns.Length)
                {
                    Array.Resize(ref _openRuns, _openRuns.Length * 2);
                }
                slot = _openRunCount++;
            }

            _openRuns[slot] = new OpenRun(family, lane, isTopHalf, scanIndex, _runCount++);
            return slot;
        }

        private int IndexOfOpenRun(int family, int lane, bool isTopHalf, int scanIndex)
        {
            for (int i = 0; i < _openRunCount; i++)
            {
                if (_openRuns[i].Matches(family, lane, isTopHalf, scanIndex))
                {
                    return i;
                }
            }
            return -1;
        }

        private struct OpenRun
        {
            public OpenRun(int family, int lane, bool isTopHalf, int scanIndex, int run)
            {
                _family = family;
                _lane = lane;
                _isTopHalf = isTopHalf;
                _scanIndex = scanIndex;
                Run = run;
            }

            private readonly int _family;
            private readonly int _lane;
            private readonly bool _isTopHalf;
            private readonly int _scanIndex;

            public readonly int Run;

            public bool Matches(int family, int lane, bool isTopHalf, int scanIndex)
            {
                return _family == family && _lane == lane &&
                    _isTopHalf == isTopHalf && _scanIndex == scanIndex;
            }
        }

        private void PrepareHeadAngles(int count)
        {
            if (_headAngles.Length < count)
            {
                _headAngles = new double[Math.Max(count, 64)];
            }
            for (int i = 0; i < count; i++)
            {
                _headAngles[i] = 0.0;
            }
        }

        private void DrawGroupLink(
            Graphics g,
            IReadOnlyList<ProjectedGameplayNote> notes,
            int run)
        {
            int first = -1;
            int last = -1;
            for (int i = 0; i < notes.Count; i++)
            {
                if (_runOf[i] != run || !IsDrawn(notes[i]))
                {
                    continue;
                }
                if (first < 0) { first = i; }
                last = i;
            }
            if (first < 0 || last == first)
            {
                return;
            }

            ProjectedGameplayNote from = notes[first];
            bool prepare = from.State == GameplayPreviewNoteState.Prepare;
            double opacity = (prepare ? PrepareOpacity : 1.0) * FaderOpacityFor(from);
            if (opacity <= 0.01)
            {
                return;
            }

            int laneCount = Math.Max(1, _projection.LaneCount);
            double size = Math.Max(4.0, _fit.Length(
                TechnikaPlayfieldMetrics.NoteFrameSize(laneCount)));

            if (LinkFamily(from.Kind) == ChainFamily)
            {
                DrawChainLink(g, notes, run, size, opacity);
            }
            else
            {
                // A repeat series lives in one lane, so its members are collinear and one
                // bar from the first to the last is the whole line.
                double ax = ScreenNoteX(from.X);
                double ay = ScreenNoteY(from.Y, from.IsTopHalf);
                double bx = ScreenNoteX(notes[last].X);
                double by = ScreenNoteY(notes[last].Y, notes[last].IsTopHalf);
                DrawRunBar(g, from.Kind, Math.Min(ax, bx), ay,
                    Math.Abs(bx - ax), 0.0, size, opacity);
            }
        }

        /// <summary>
        /// Whether a run line may join to this note: drawn, with its head's scan on
        /// screen, so a line never hangs off a head that has already been played.
        /// Still-Active hold / Repeat heads stay joinable off their home scan so the
        /// bar remains anchored until the gesture ends.
        /// </summary>
        private bool IsDrawn(ProjectedGameplayNote note)
        {
            if (note.State == GameplayPreviewNoteState.Inactive ||
                note.State == GameplayPreviewNoteState.Resolved)
            {
                return false;
            }
            if (note.ScanIndex == _frame.CurrentIntScan ||
                note.ScanIndex == _frame.CurrentIntScan + 1)
            {
                return true;
            }
            return note.State == GameplayPreviewNoteState.Active &&
                (GameplayPreviewNoteKinds.HasHoldTrail(note.Kind) ||
                    note.Kind == GameplayPreviewNoteKind.RepeatHead ||
                    note.Kind == GameplayPreviewNoteKind.RepeatHeadHold);
        }

        /// <summary>
        /// A chain, joined member to member - the projector's chain pass absorbs whatever
        /// taps fall inside the span, whichever lane they are in, so a chain is a path
        /// across lanes and its members are collinear only by accident - and its head
        /// turned to face the second member.
        /// </summary>
        private void DrawChainLink(
            Graphics g,
            IReadOnlyList<ProjectedGameplayNote> notes,
            int run,
            double size,
            double opacity)
        {
            // Path follows chart time: head first, then members by pulse (then lane).
            // Sorting by InsNum groups reused keysounds (eg-13/14/15…) and tangles the
            // zigzag — STOP Pop EX @22080 is the textbook case; DJMAX STUDIO is pulse order.
            _chainMembers.Clear();
            for (int i = 0; i < notes.Count; i++)
            {
                if (_runOf[i] == run && IsDrawn(notes[i]))
                {
                    _chainMembers.Add(i);
                }
            }
            if (_chainMembers.Count < 2)
            {
                return;
            }

            _chainComparer.Notes = notes;
            _chainMembers.Sort(_chainComparer);
            _chainComparer.Notes = null;

            int chainHead = _chainMembers[0];
            for (int m = 1; m < _chainMembers.Count; m++)
            {
                int previous = _chainMembers[m - 1];
                int next = _chainMembers[m];
                ProjectedGameplayNote from = notes[previous];
                ProjectedGameplayNote to = notes[next];
                double ax = ScreenNoteX(from.X);
                double ay = ScreenNoteY(from.Y, from.IsTopHalf);
                double bx = ScreenNoteX(to.X);
                double by = ScreenNoteY(to.Y, to.IsTopHalf);
                double length = Distance(ax, ay, bx, by);
                double degrees = Bearing(ax, ay, bx, by);
                DrawRunBar(g, from.Kind, ax, ay, length, degrees, size, opacity);

                // The arrow answers "where does this chain go", so it is aimed at the
                // member the head is actually joined to. The -180 is the art's own
                // authored direction - see HeadArtDegrees: notepressstart points left.
                if (previous == chainHead && IsRunHead(notes[chainHead].Kind))
                {
                    _headAngles[chainHead] = degrees - HeadArtDegrees;
                }
            }
        }

        /// <summary>
        /// One straight piece of a run's line: the art stretched from <paramref name="originX"/>
        /// along <paramref name="length"/>, turned by <paramref name="degrees"/> and centred on
        /// the line it joins. Both families draw through this - a repeat run passes its whole
        /// horizontal span, a chain passes each of its segments.
        ///
        /// <para>With the arcade sheets present the line is one column of the strip's current
        /// frame stretched down the whole run: both line strips are built as a cap and not as a
        /// tile, so the flat near end is the cross-section and the soft far end is where the art
        /// stops - tiling drew a run as a row of fading blobs. The strip's cut animates on the
        /// musical clock like every other piece. Without art a themed bar joins the same two
        /// points at lower fidelity: yellow for a chain, the family's 55% trail colour for a
        /// repeat.</para>
        /// </summary>
        private void DrawRunBar(
            Graphics g,
            GameplayPreviewNoteKind kind,
            double originX,
            double originY,
            double length,
            double degrees,
            double size,
            double opacity)
        {
            if (length < 1)
            {
                return;
            }

            TechnikaNoteSprite line = _sprites.Line(kind);

            // The line is authored against the tap the whole set is measured from - 76 px of
            // art for a 90 px note - so it is scaled the same way a head and a hold's body are.
            // Against the head it joins instead, which is what this did, a chain's line came out
            // 22% short: its head is a 116 px frame, so 76/116 rather than 76/90.
            double height = line == null ? size * 0.18 : size * _sprites.ScaleOf(line);
            if (Math.Abs(degrees) <= 0.01)
            {
                if (line == null)
                {
                    Color color = LinkFamily(kind) == ChainFamily
                        ? _theme.ChainRunLine
                        : _theme.NoteFor(kind).Trail.Color;
                    using (var bar = new SolidBrush(WithAlpha(color, opacity)))
                    {
                        g.FillRectangle(bar, (float)originX, (float)(originY - (height / 2.0)), (float)length, (float)height);
                    }
                }
                else
                {
                    int stripH = Math.Max(1, (int)Math.Round(height));
                    int alphaBucket = QuantizeOpacity(opacity);
                    Image stem = line.Stem(_frame.CurrentScan * ShineLoopsPerScan);
                    Bitmap cachedStrip = GetOrBakeScaledSprite(stem, 1, stripH, alphaBucket, false);
                    if (cachedStrip != null)
                    {
                        int bx = (int)Math.Round(originX);
                        int by = (int)Math.Round(originY - (stripH * 0.5));
                        int bw = Math.Max(1, (int)Math.Round(length));
                        g.DrawImage(
                            cachedStrip,
                            new Rectangle(bx, by, bw, stripH),
                            0, 0, 1, stripH,
                            GraphicsUnit.Pixel,
                            _tileFlipAttributes);
                    }
                }
                return;
            }

            GraphicsState state = g.Save();
            try
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform((float)originX, (float)originY);
                g.RotateTransform((float)degrees);
                if (line == null)
                {
                    Color color = LinkFamily(kind) == ChainFamily
                        ? _theme.ChainRunLine
                        : _theme.NoteFor(kind).Trail.Color;
                    using (var bar = new SolidBrush(WithAlpha(color, opacity)))
                    {
                        g.FillRectangle(bar, 0f, (float)(-height / 2.0), (float)length, (float)height);
                    }
                }
                else
                {
                    int stripH = Math.Max(1, (int)Math.Round(height));
                    int alphaBucket = QuantizeOpacity(opacity);
                    Image stem = line.Stem(_frame.CurrentScan * ShineLoopsPerScan);
                    Bitmap cachedStrip = GetOrBakeScaledSprite(stem, 1, stripH, alphaBucket, false);
                    if (cachedStrip != null)
                    {
                        DrawImage(g, cachedStrip,
                            new RectangleF(0f, (float)(-height / 2.0), (float)length, (float)height),
                            1.0);
                    }
                    else
                    {
                        DrawImage(g, stem,
                            new RectangleF(0f, (float)(-height / 2.0), (float)length, (float)height),
                            opacity);
                    }
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private static int LinkFamily(GameplayPreviewNoteKind kind)
        {
            switch (kind)
            {
                case GameplayPreviewNoteKind.ChainHead:
                case GameplayPreviewNoteKind.ChainNode:
                    return ChainFamily;
                case GameplayPreviewNoteKind.RepeatHead:
                case GameplayPreviewNoteKind.RepeatHeadHold:
                case GameplayPreviewNoteKind.Repeat:
                case GameplayPreviewNoteKind.RepeatHold:
                    return RepeatFamily;
                default:
                    return NoFamily;
            }
        }

        private static bool IsRunHead(GameplayPreviewNoteKind kind)
        {
            return kind == GameplayPreviewNoteKind.ChainHead ||
                kind == GameplayPreviewNoteKind.RepeatHead ||
                kind == GameplayPreviewNoteKind.RepeatHeadHold;
        }

        private static double Bearing(double fromX, double fromY, double toX, double toY)
        {
            return Math.Atan2(toY - fromY, toX - fromX) * 180.0 / Math.PI;
        }

        private static double Distance(double fromX, double fromY, double toX, double toY)
        {
            double dx = toX - fromX;
            double dy = toY - fromY;
            return Math.Sqrt((dx * dx) + (dy * dy));
        }

        // -----------------------------------------------------------------------------------
        // Count-in
        // -----------------------------------------------------------------------------------

        /// <summary>
        /// The count-in before the chart starts: 3, 2, 1, one to a beat, centred on the
        /// boundary between the halves. Measured in beats off the musical clock rather
        /// than seconds off a wall clock, so scrubbing back into the count-in shows it
        /// again, and silent from the first note onwards.
        /// </summary>
        private void DrawCountdown(Graphics g)
        {
            double firstScan;
            if (!FirstNoteScan(out firstScan))
            {
                return;
            }

            double beatsPerScan = _projection.BeatsPerScan;
            TechnikaCountIn count = TechnikaCountIn.At(
                (firstScan - _frame.CurrentScan) * beatsPerScan);
            if (!count.IsVisible)
            {
                return;
            }

            double em = _fit.Length(
                TechnikaPlayfieldMetrics.MeanHalfHeight * CountdownHeightShare);
            double centerX = ScreenX(TechnikaPlayfieldMetrics.NativeWidth / 2.0);
            double centerY = ScreenY(TechnikaPlayfieldMetrics.HalfBoundary);

            Bitmap countBmp = _stageTheme != null ? _stageTheme.CountdownFor(count.Number) : null;
            if (countBmp != null && countBmp.Width > 0 && countBmp.Height > 0)
            {
                double dh = Math.Max(16.0, em);
                double dw = dh * (countBmp.Width / (double)countBmp.Height);
                BlitCached(g, countBmp,
                    (float)(centerX - dw * 0.5),
                    (float)(centerY - dh * 0.5),
                    (float)dw,
                    (float)dh,
                    count.Opacity,
                    false);
                return;
            }

            EnsureCountdownFont(em);

            GraphicsState state = g.Save();
            try
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                using (var brush = new SolidBrush(
                    WithAlpha(Color.FromArgb(0xFF, 0xED, 0xEE, 0xF0), count.Opacity)))
                {
                    g.DrawString(count.Number.ToString(), _countdownFont, brush,
                        new RectangleF(
                            (float)(centerX - _fit.Length(200)),
                            (float)(centerY - em),
                            (float)_fit.Length(400),
                            (float)(em * 2)),
                        _countdownFormat);
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private bool FirstNoteScan(out double scan)
        {
            scan = 0.0;
            IReadOnlyList<ProjectedGameplayNote> all = _projection.Notes;
            if (all == null || all.Count == 0)
            {
                return false;
            }
            scan = all[0].Pulse / PulsesPerScan;
            return true;
        }

        private void EnsureCountdownFont(double em)
        {
            if (_countdownFont != null && Math.Abs(em - _countdownEm) < 0.5)
            {
                return;
            }
            if (_countdownFont != null)
            {
                _countdownFont.Dispose();
            }
            _countdownEm = em;
            _countdownFont = new Font("Segoe UI", (float)Math.Max(1.0, em),
                GraphicsUnit.Pixel);
        }

        // -----------------------------------------------------------------------------------
        // Effectors
        // -----------------------------------------------------------------------------------

        /// <summary>Which way the sweep travels over the named half under the bound
        /// projection's scroll-direction effector.</summary>
        private bool SweepRightward(bool isTopHalf)
        {
            TechnikaScrollDirection direction = _projection == null
                ? TechnikaScrollDirection.Clockwise
                : _projection.ScrollDirection;
            return GameplayPreviewProjector.TechnikaSweepRightward(isTopHalf, direction);
        }

        /// <summary>
        /// The fader's opacity for one note, read off how many scans ahead of the sweep its
        /// head sits (<see cref="ProjectedGameplayNote.ApproachScanDistance"/> negated).
        /// Fade In is invisible far ahead and solid at the line; Fade Out is the inverse.
        /// The level-1 variants complete the fade across most of a scan (0.9), level 2
        /// across about half one (0.45). Notes already behind the sweep (a hold's played
        /// body) are held solid under Fade In and gone under Fade Out, which is what
        /// applying the same ramp past its ends naturally answers.
        /// </summary>
        private double FaderOpacityFor(ProjectedGameplayNote note)
        {
            if (_noteFader == TechnikaNoteFader.Off)
            {
                return 1.0;
            }

            double ahead = -note.ApproachScanDistance;
            double window = _noteFader == TechnikaNoteFader.FadeIn2 ||
                _noteFader == TechnikaNoteFader.FadeOut2
                ? 0.45
                : 0.9;

            double alpha;
            if (_noteFader == TechnikaNoteFader.FadeIn ||
                _noteFader == TechnikaNoteFader.FadeIn2)
            {
                alpha = (window - ahead) / window;
            }
            else
            {
                alpha = ahead / window;
            }
            return Math.Max(0.0, Math.Min(1.0, alpha));
        }

        /// <summary>
        /// Whether the sweep is visible at a scan phase under Blink / Blind. A half-scan
        /// blink period gives Blink a 50% duty and Blink2 a 25% duty, matching the arcade
        /// timings; the incoming sweep during a handover shares the phase, so the two lines
        /// flash together.
        /// </summary>
        private bool LineVisibleAt(double phase)
        {
            if (_lineEffector == TechnikaLineEffector.Blind)
            {
                return false;
            }
            if (_lineEffector == TechnikaLineEffector.On)
            {
                return true;
            }

            const double Period = 0.5;
            double duty = _lineEffector == TechnikaLineEffector.Blink2 ? 0.125 : 0.25;
            double within = phase - Math.Floor(phase / Period) * Period;
            return within < duty;
        }

        // -----------------------------------------------------------------------------------
        // Helpers & Pre-baked Scaled Sprite Cache
        // -----------------------------------------------------------------------------------

        private double ScreenX(double nativeX)
        {
            return _vpX + _fit.X(nativeX);
        }

        private double ScreenY(double nativeY)
        {
            return _vpY + _fit.Y(nativeY);
        }

        private double ScreenNoteX(double normalizedX)
        {
            return _vpX + _fit.NoteX(normalizedX);
        }

        private double ScreenNoteY(double normalizedY, bool isTopHalf)
        {
            return _vpY + _fit.NoteY(normalizedY, isTopHalf);
        }

        private static int QuantizeOpacity(double opacity)
        {
            if (opacity >= 0.995) return 100;
            if (opacity <= 0.01) return 0;
            int bucket = (int)Math.Round(opacity * 20.0) * 5;
            return Math.Max(5, Math.Min(100, bucket));
        }

        private static int QuantizeOpacity10(double opacity)
        {
            if (opacity >= 0.98) return 100;
            if (opacity <= 0.02) return 0;
            int bucket = (int)Math.Round(opacity * 10.0) * 10;
            return Math.Max(10, Math.Min(100, bucket));
        }

        private readonly Dictionary<ScaledSpriteKey, Bitmap> _hitBurstCache =
            new Dictionary<ScaledSpriteKey, Bitmap>(64);
        private const int MaxHitBurstCacheEntries = 256;

        private struct ScaledSpriteKey : IEquatable<ScaledSpriteKey>
        {
            private readonly Image _source;
            private readonly int _width;
            private readonly int _height;
            private readonly int _alphaBucket;
            private readonly bool _flipX;

            public ScaledSpriteKey(Image source, int width, int height, int alphaBucket, bool flipX)
            {
                _source = source;
                _width = width;
                _height = height;
                _alphaBucket = alphaBucket;
                _flipX = flipX;
            }

            public bool Equals(ScaledSpriteKey other)
            {
                return ReferenceEquals(_source, other._source) &&
                    _width == other._width &&
                    _height == other._height &&
                    _alphaBucket == other._alphaBucket &&
                    _flipX == other._flipX;
            }

            public override bool Equals(object obj)
            {
                return obj is ScaledSpriteKey && Equals((ScaledSpriteKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = RuntimeHelpers.GetHashCode(_source);
                    h = (h * 397) ^ _width;
                    h = (h * 397) ^ _height;
                    h = (h * 397) ^ (_alphaBucket << 1 | (_flipX ? 1 : 0));
                    return h;
                }
            }
        }

        private void EnsureSpriteCacheValid()
        {
            if (Math.Abs(_fit.Scale - _spriteCacheScale) > 0.0005 ||
                !string.Equals(_spriteCacheStageThemeId, _stageThemeId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(_spriteCacheSpriteStyleId, _spriteStyleId, StringComparison.OrdinalIgnoreCase))
            {
                DisposeScaledSpriteCache();
                _spriteCacheScale = _fit.Scale;
                _spriteCacheStageThemeId = _stageThemeId;
                _spriteCacheSpriteStyleId = _spriteStyleId;
            }
        }

        private Bitmap GetOrBakeScaledSprite(Image source, int width, int height, int alphaBucket, bool flipX)
        {
            if (source == null || width <= 0 || height <= 0 || alphaBucket <= 0)
            {
                return null;
            }
            var key = new ScaledSpriteKey(source, width, height, alphaBucket, flipX);
            Bitmap cached;
            if (_scaledSpriteCache.TryGetValue(key, out cached))
            {
                return cached;
            }

            if (_scaledSpriteCache.Count >= MaxScaledSpriteCacheEntries)
            {
                foreach (Bitmap entry in _scaledSpriteCache.Values)
                {
                    entry.Dispose();
                }
                _scaledSpriteCache.Clear();
            }

            cached = BakeScaledSprite(source, width, height, alphaBucket, flipX);
            _scaledSpriteCache[key] = cached;
            return cached;
        }

        private Bitmap GetOrBakeHitBurstSprite(Image source, int width, int height, int alphaBucket)
        {
            if (source == null || width <= 0 || height <= 0 || alphaBucket <= 0)
            {
                return null;
            }
            var key = new ScaledSpriteKey(source, width, height, alphaBucket, false);
            Bitmap cached;
            if (_hitBurstCache.TryGetValue(key, out cached))
            {
                return cached;
            }

            if (_hitBurstCache.Count >= MaxHitBurstCacheEntries)
            {
                foreach (Bitmap entry in _hitBurstCache.Values)
                {
                    entry.Dispose();
                }
                _hitBurstCache.Clear();
            }

            cached = BakeScaledSprite(source, width, height, alphaBucket, false);
            _hitBurstCache[key] = cached;
            return cached;
        }

        private Bitmap BakeScaledSprite(Image source, int width, int height, int alphaBucket, bool flipX)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (Graphics bg = Graphics.FromImage(bmp))
            {
                bg.CompositingQuality = CompositingQuality.HighQuality;
                bg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                bg.PixelOffsetMode = PixelOffsetMode.Half;
                bg.Clear(Color.Transparent);

                _destPoints[0] = new PointF(flipX ? width : 0f, 0f);
                _destPoints[1] = new PointF(flipX ? 0f : width, 0f);
                _destPoints[2] = new PointF(flipX ? width : 0f, height);
                var srcRect = new RectangleF(0f, 0f, source.Width, source.Height);

                if (alphaBucket >= 100)
                {
                    bg.DrawImage(source, _destPoints, srcRect, GraphicsUnit.Pixel, _tileFlipAttributes);
                }
                else
                {
                    _opacityMatrix.Matrix33 = alphaBucket / 100f;
                    _opacityAttributes.SetColorMatrix(
                        _opacityMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    bg.DrawImage(source, _destPoints, srcRect, GraphicsUnit.Pixel, _opacityAttributes);
                }
            }
            return bmp;
        }

        private void BlitCached(
            Graphics g,
            Image source,
            float x,
            float y,
            float w,
            float h,
            double opacity,
            bool flipX)
        {
            if (source == null || w <= 0.5f || h <= 0.5f)
            {
                return;
            }
            int alphaBucket = QuantizeOpacity(opacity);
            if (alphaBucket <= 0)
            {
                return;
            }
            int targetW = Math.Max(1, (int)Math.Round(w));
            int targetH = Math.Max(1, (int)Math.Round(h));
            Bitmap cached = GetOrBakeScaledSprite(source, targetW, targetH, alphaBucket, flipX);
            if (cached != null)
            {
                g.DrawImageUnscaled(cached, (int)Math.Round(x), (int)Math.Round(y));
            }
        }

        private void BlitCachedClipped(
            Graphics g,
            Image source,
            float x,
            float y,
            float w,
            float h,
            Rectangle clipRect,
            double opacity,
            bool flipX)
        {
            if (source == null || w <= 0.5f || h <= 0.5f)
            {
                return;
            }
            int alphaBucket = QuantizeOpacity(opacity);
            if (alphaBucket <= 0)
            {
                return;
            }
            int targetW = Math.Max(1, (int)Math.Round(w));
            int targetH = Math.Max(1, (int)Math.Round(h));
            int dx = (int)Math.Round(x);
            int dy = (int)Math.Round(y);
            if (dx + targetW <= clipRect.Left || dx >= clipRect.Right ||
                dy + targetH <= clipRect.Top || dy >= clipRect.Bottom)
            {
                return;
            }
            Bitmap cached = GetOrBakeScaledSprite(source, targetW, targetH, alphaBucket, flipX);
            if (cached != null)
            {
                BlitBitmapClipped(g, cached, dx, dy, clipRect);
            }
        }

        private static void BlitBitmapClipped(Graphics g, Bitmap cached, int dx, int dy, Rectangle clipRect)
        {
            int cw = cached.Width;
            int ch = cached.Height;
            if (dx >= clipRect.Left && dy >= clipRect.Top &&
                dx + cw <= clipRect.Right && dy + ch <= clipRect.Bottom)
            {
                g.DrawImageUnscaled(cached, dx, dy);
                return;
            }

            int ix0 = Math.Max(dx, clipRect.Left);
            int iy0 = Math.Max(dy, clipRect.Top);
            int ix1 = Math.Min(dx + cw, clipRect.Right);
            int iy1 = Math.Min(dy + ch, clipRect.Bottom);
            int iw = ix1 - ix0;
            int ih = iy1 - iy0;
            if (iw <= 0 || ih <= 0)
            {
                return;
            }
            g.DrawImage(
                cached,
                new Rectangle(ix0, iy0, iw, ih),
                ix0 - dx,
                iy0 - dy,
                iw,
                ih,
                GraphicsUnit.Pixel);
        }

        private void DisposeScaledSpriteCache()
        {
            if (_scaledSpriteCache.Count > 0)
            {
                foreach (Bitmap entry in _scaledSpriteCache.Values)
                {
                    entry.Dispose();
                }
                _scaledSpriteCache.Clear();
            }
            if (_hitBurstCache.Count > 0)
            {
                foreach (Bitmap entry in _hitBurstCache.Values)
                {
                    entry.Dispose();
                }
                _hitBurstCache.Clear();
            }
            _spriteCacheScale = -1.0;
        }

        /// <summary>
        /// A sprite frame drawn into a destination rectangle, at full opacity or faded through a
        /// colour matrix - the same construction the theme's glow drawing uses, so a note in the
        /// next scan reads at 60% whether it is a bitmap or a vector fallback.
        /// </summary>
        private void DrawImage(
            Graphics g,
            Image image,
            RectangleF destination,
            double opacity)
        {
            if (image == null || destination.Width <= 0f || destination.Height <= 0f)
            {
                return;
            }
            _destPoints[0] = new PointF(destination.Left, destination.Top);
            _destPoints[1] = new PointF(destination.Right, destination.Top);
            _destPoints[2] = new PointF(destination.Left, destination.Bottom);
            var source = new RectangleF(0f, 0f, image.Width, image.Height);
            if (opacity >= 0.999)
            {
                g.DrawImage(image, _destPoints, source, GraphicsUnit.Pixel, _tileFlipAttributes);
                return;
            }
            _opacityMatrix.Matrix33 = (float)opacity;
            _opacityAttributes.SetColorMatrix(
                _opacityMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
            g.DrawImage(image, _destPoints, source, GraphicsUnit.Pixel, _opacityAttributes);
        }

        private void DrawGlow(
            Graphics g,
            TechnikaNoteBrushes brushes,
            double centerX,
            double centerY,
            double size,
            double opacity)
        {
            if (size <= 0.0 || opacity <= 0.01)
            {
                return;
            }
            var destination = new RectangleF(
                (float)(centerX - (size / 2.0)), (float)(centerY - (size / 2.0)),
                (float)size, (float)size);
            if (opacity >= 0.999)
            {
                g.DrawImage(brushes.Glow, destination);
                return;
            }
            _opacityMatrix.Matrix33 = (float)opacity;
            _opacityAttributes.SetColorMatrix(
                _opacityMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
            g.DrawImage(brushes.Glow, Rectangle.Round(destination),
                0f, 0f, (float)brushes.Glow.Width,
                (float)brushes.Glow.Height, GraphicsUnit.Pixel, _opacityAttributes);
        }

        private static Color WithAlpha(Color color, double opacity)
        {
            int alpha = (int)(color.A * Math.Max(0.0, Math.Min(1.0, opacity)));
            return Color.FromArgb(alpha, color.R, color.G, color.B);
        }

        private static double Snap(double value)
        {
            return Math.Round(value) + 0.5;
        }

        private static TechnikaNoteKind ToTechnikaKind(GameplayPreviewNoteKind kind)
        {
            switch (kind)
            {
                case GameplayPreviewNoteKind.Basic:
                    return TechnikaNoteKind.Basic;
                case GameplayPreviewNoteKind.Drag:
                    return TechnikaNoteKind.Drag;
                case GameplayPreviewNoteKind.ChainHead:
                    return TechnikaNoteKind.ChainHead;
                case GameplayPreviewNoteKind.ChainNode:
                    return TechnikaNoteKind.ChainNode;
                case GameplayPreviewNoteKind.RepeatHead:
                    return TechnikaNoteKind.RepeatHead;
                case GameplayPreviewNoteKind.RepeatHeadHold:
                    return TechnikaNoteKind.RepeatHeadHold;
                case GameplayPreviewNoteKind.Repeat:
                    return TechnikaNoteKind.Repeat;
                case GameplayPreviewNoteKind.RepeatHold:
                    return TechnikaNoteKind.RepeatHold;
                case GameplayPreviewNoteKind.Hold:
                    return TechnikaNoteKind.Hold;
                default:
                    return TechnikaNoteKind.Unknown;
            }
        }

        private void DisposeChrome()
        {
            if (_chrome != null)
            {
                _chrome.Dispose();
                _chrome = null;
            }
            if (_bgaChromeComposite != null)
            {
                _bgaChromeComposite.Dispose();
                _bgaChromeComposite = null;
            }
            _bgaChromeFrameRef = null;
            _bgaChromeLayerRef = null;
            _bgaChromeVersion = 0;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            DisposeChrome();
            DisposeScaledSpriteCache();
            _sidebarBgBrush.Dispose();
            if (_backdropBrush != null)
            {
                _backdropBrush.Dispose();
                _backdropBrush = null;
            }
            if (_countdownFont != null)
            {
                _countdownFont.Dispose();
                _countdownFont = null;
            }
            DisposeHudFonts();
            _countdownFormat.Dispose();
            _leftCenterFormat.Dispose();
            _opacityAttributes.Dispose();
            _tileFlipAttributes.Dispose();
            if (_sprites != null)
            {
                _sprites.Dispose();
                _sprites = null;
            }
            if (_stageTheme != null)
            {
                _stageTheme.Dispose();
                _stageTheme = null;
            }
        }
    }
}
