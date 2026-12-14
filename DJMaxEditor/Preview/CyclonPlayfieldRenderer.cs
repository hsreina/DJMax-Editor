using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using DJMaxEditor.Controls.Editor.Renderers;

namespace DJMaxEditor.Preview
{
    /// <summary>
    /// Authentic BEATCRAFT CYCLON circular 12-spoke real-cabinet playfield renderer
    /// (native 1280x768 arcade proportions, logarithmic 3D perspective radial travel,
    /// spinning groove rings, simultaneous chord lines, radial Long beams, Dir/Flick
    /// tangent guides, Move/Slide ring chains, CoolBomb hit bursts, and curved Life/Fever HUD).
    /// </summary>
    internal sealed class CyclonPlayfieldRenderer : IGameplayPlayfieldRenderer
    {
        private const float NativeWidth = 1280f;
        private const float NativeHeight = 768f;
        private const float NativeCenterX = 640f;
        private const float NativeCenterY = 384f;
        private const float NativeRingRadius = 318f;
        private const float NativeNoteSize = 104f;
        private const float NativeGrooveSize = 86f;
        private const float NativeLongBeamWidth = 46f;
        private const double HitBurstDurationMs = 260.0;
        private const double JudgementPopMs = 340.0;

        private CyclonPlayfieldProjection _projection;
        private int _speedIndex = CyclonPlayfieldProjection.DefaultSpeedIndex;
        private CyclonStageTheme _stageTheme = CyclonStageTheme.AutoFever;
        private CyclonNoteEffector _noteEffector = CyclonNoteEffector.Off;
        private bool _mirror;
        private string _songTitle = string.Empty;

        // Cached static stage chrome (rebuilt only on resize, ring color change, or BGA toggle)
        private Bitmap _chromeCache;
        private int _chromeW;
        private int _chromeH;
        private int _chromeRingVariant = -1;
        private bool _chromeTransparentBg;

        // Cached BGA + chrome composite (rebuilt only when bgaFrameVersion changes)
        private Bitmap _bgaComposite;
        private Image _bgaSourceRef;
        private int _bgaVersion;
        private int _bgaW;
        private int _bgaH;
        private int _bgaRingVariant = -1;

        // Reusable GDI+ resources
        private readonly SolidBrush _bgaDimBrush = new SolidBrush(Color.FromArgb(148, 4, 8, 18));
        private readonly SolidBrush _hudDimBrush = new SolidBrush(Color.FromArgb(160, 8, 12, 24));
        private readonly SolidBrush _titleBrush = new SolidBrush(Color.FromArgb(230, 232, 242, 255));
        private readonly SolidBrush _metaBrush = new SolidBrush(Color.FromArgb(185, 130, 200, 255));
        private readonly Pen _chordGlowPen = new Pen(Color.FromArgb(110, 120, 235, 255), 8f);
        private readonly Pen _chordCorePen = new Pen(Color.FromArgb(235, 235, 252, 255), 2.5f);
        private readonly Pen _moveArcGlowPen = new Pen(Color.FromArgb(120, 255, 42, 72), 18f);
        private readonly Pen _moveArcCorePen = new Pen(Color.FromArgb(235, 255, 118, 132), 6f);
        private readonly Pen _moveArcCenterPen = new Pen(Color.FromArgb(245, 255, 230, 232), 2.2f);
        private readonly ImageAttributes _alphaAttr = new ImageAttributes();
        private readonly ColorMatrix _alphaMatrix = new ColorMatrix();
        private readonly PointF[] _alphaDestPts = new PointF[3];
        private readonly StringFormat _hudRightFormat = new StringFormat
        {
            Alignment = StringAlignment.Far,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        private readonly StringFormat _digitCenterFormat = new StringFormat { Alignment = StringAlignment.Center };
        private readonly StringFormat _digitNearFormat = new StringFormat { Alignment = StringAlignment.Near };
        private readonly Dictionary<int, SolidBrush> _fallbackBrushCache = new Dictionary<int, SolidBrush>(32);
        private readonly Dictionary<long, Pen> _fallbackPenCache = new Dictionary<long, Pen>(32);
        private readonly Dictionary<ScaledSpriteKey, Bitmap> _scaledSpriteCache = new Dictionary<ScaledSpriteKey, Bitmap>(96);
        private const int MaxFallbackGdiEntries = 64;
        private const int MaxScaledSpriteEntries = 96;
        private long _cachedScore = -1;
        private string _cachedScoreStr = "0000000";
        private long _cachedMetaBpm = long.MinValue;
        private int _cachedMetaSpeedIdx = -1;
        private bool _cachedMetaMirror;
        private string _cachedMetaStr = string.Empty;
        private Font _titleFont;
        private Font _metaFont;
        private float _cachedFontScale = -1f;

        private struct ScaledSpriteKey : IEquatable<ScaledSpriteKey>
        {
            public readonly Bitmap Source;
            public readonly int Width;
            public readonly int Height;

            public ScaledSpriteKey(Bitmap source, int width, int height)
            {
                Source = source;
                Width = width;
                Height = height;
            }

            public bool Equals(ScaledSpriteKey other)
            {
                return ReferenceEquals(Source, other.Source) &&
                    Width == other.Width &&
                    Height == other.Height;
            }

            public override bool Equals(object obj)
            {
                return obj is ScaledSpriteKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Source);
                    hash = (hash * 397) ^ Width;
                    hash = (hash * 397) ^ Height;
                    return hash;
                }
            }
        }

        public CyclonPlayfieldProjection Projection => _projection;

        public int SpeedIndex
        {
            get => _speedIndex;
            set => _speedIndex = Math.Max(0, Math.Min(CyclonPlayfieldProjection.SpeedPresets.Length - 1, value));
        }

        public CyclonSpeedPreset ActiveSpeed => CyclonPlayfieldProjection.SpeedPresets[_speedIndex];

        public CyclonStageTheme StageTheme
        {
            get => _stageTheme;
            set => _stageTheme = value;
        }

        public CyclonNoteEffector NoteEffector
        {
            get => _noteEffector;
            set => _noteEffector = value;
        }

        public bool Mirror
        {
            get => _mirror;
            set => _mirror = value;
        }

        public string SongTitle
        {
            get => _songTitle;
            set => _songTitle = value ?? string.Empty;
        }

        public string StatusSummary
        {
            get
            {
                string speed = ActiveSpeed.Label;
                string ring = FormatStageThemeShort(_stageTheme);
                string mirror = _mirror ? "  |  MIRROR" : string.Empty;
                return "BEATCRAFT CYCLON  |  " + speed + "  |  " + ring + mirror;
            }
        }

        public void SetProjection(CyclonPlayfieldProjection projection)
        {
            _projection = projection;
        }

        /// <summary>
        /// Computes the letterboxed 1280x768 stage rectangle inside <paramref name="viewport"/>.
        /// </summary>
        internal static Rectangle ComputeStageRect(RectangleF viewport)
        {
            if (viewport.Width < 16f || viewport.Height < 16f)
            {
                return Rectangle.Empty;
            }
            float scale = Math.Min(viewport.Width / NativeWidth, viewport.Height / NativeHeight);
            int w = Math.Max(16, (int)Math.Round(NativeWidth * scale));
            int h = Math.Max(16, (int)Math.Round(NativeHeight * scale));
            int x = (int)Math.Round(viewport.X + (viewport.Width - w) * 0.5f);
            int y = (int)Math.Round(viewport.Y + (viewport.Height - h) * 0.5f);
            return new Rectangle(x, y, w, h);
        }

        public void Paint(in GameplayPreviewRenderContext context)
        {
            Graphics g = context.Graphics;
            if (g == null)
            {
                return;
            }

            Rectangle stage = ComputeStageRect(context.Viewport);
            if (stage.Width < 16 || stage.Height < 16)
            {
                return;
            }

            CyclonHdAssets.EnsureLoaded();
            float scale = stage.Width / NativeWidth;
            EnsureFonts(scale);

            double curMs = 0.0;
            double bpm = 120.0;
            int combo = 0;
            int feverMult = 1;
            float feverCharge = 0f;
            long score = 0;
            double lastHitAgeMs = 1e9;
            int hitCount = 0;

            if (_projection != null)
            {
                curMs = _projection.TimeMap.TickToMs(context.ExactNativeTick);
                bpm = _projection.TimeMap.BpmAtTick(context.ExactNativeTick);
                hitCount = _projection.UpperBoundHitByMs(curMs);
                combo = hitCount;
                if (hitCount > 0)
                {
                    lastHitAgeMs = curMs - _projection.HitEvents[hitCount - 1].TimeMs;
                }
                ComputeFeverAndScore(combo, out feverMult, out feverCharge, out score);
            }

            int ringVariant = ResolveRingVariant(_stageTheme, feverMult);
            bool useBga = context.ShowBga && context.BgaFrame != null;

            // 1. Draw cached static stage backdrop (or BGA + chrome composite).
            GraphicsState outerState = g.Save();
            g.SetClip(stage, CombineMode.Intersect);

            if (useBga)
            {
                DrawBgaAndChrome(g, stage, context.BgaFrame, context.BgaFrameVersion, ringVariant);
            }
            else
            {
                EnsureChromeCache(stage.Width, stage.Height, ringVariant, transparentBg: false);
                CompositingMode prevComp = g.CompositingMode;
                InterpolationMode prevInterp = g.InterpolationMode;
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImageUnscaled(_chromeCache, stage.X, stage.Y);
                g.InterpolationMode = prevInterp;
                g.CompositingMode = prevComp;
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.Bilinear;

            float cx = stage.X + NativeCenterX * scale;
            float cy = stage.Y + NativeCenterY * scale;
            float ringR = NativeRingRadius * scale;

            // 2. Dynamic curved Life & Fever fills + corner HUD readouts.
            DrawDynamicGauges(g, stage, scale, feverCharge, feverMult, curMs, bpm);
            DrawCornerHud(g, stage, scale, score, bpm);

            // 3. Center hub combo, judgement, and Fever badge (inside BackHole).
            DrawCenterHubHud(g, cx, cy, scale, combo, feverMult, lastHitAgeMs);

            // 4. Notes, chords, long beams, move chains, and hit bursts.
            if (_projection != null && _projection.NoteCount > 0)
            {
                double approachMs = ActiveSpeed.ApproachMs;
                DrawSimultaneousChords(g, cx, cy, ringR, scale, curMs, approachMs);
                DrawNotes(g, cx, cy, ringR, scale, curMs, approachMs);
                DrawHitBursts(g, cx, cy, ringR, scale, curMs, hitCount);
            }

            g.Restore(outerState);
        }

        private static void ComputeFeverAndScore(int combo, out int feverMult, out float feverCharge, out long score)
        {
            // Common.csv: PerfectAddFever = 3/100 (~34 hits per tier), x2..x5 Fever tiers, 4000 pts/Perfect.
            const int hitsPerTier = 34;
            if (combo <= 0)
            {
                feverMult = 1;
                feverCharge = 0f;
                score = 0;
                return;
            }

            int tier = combo / hitsPerTier;
            feverMult = Math.Min(5, 1 + tier);
            feverCharge = feverMult >= 5
                ? 1f
                : ((combo % hitsPerTier) / (float)hitsPerTier);

            long total = 0;
            int rem = combo;
            int mult = 1;
            while (rem > 0)
            {
                int chunk = mult < 5 ? Math.Min(rem, hitsPerTier) : rem;
                total += (long)chunk * 4000L * mult;
                rem -= chunk;
                if (mult < 5) mult++;
            }
            score = total;
        }

        private static int ResolveRingVariant(CyclonStageTheme theme, int feverMult)
        {
            switch (theme)
            {
                case CyclonStageTheme.ClassicBlue: return 0;
                case CyclonStageTheme.FeverGold: return 1;
                case CyclonStageTheme.ExtremeRed: return 2;
                default:
                    if (feverMult >= 5) return 2;
                    if (feverMult >= 2) return 1;
                    return 0;
            }
        }

        private void DrawBgaAndChrome(
            Graphics g,
            Rectangle stage,
            Bitmap bgaFrame,
            int bgaVersion,
            int ringVariant)
        {
            EnsureChromeCache(stage.Width, stage.Height, ringVariant, transparentBg: true);

            bool canReuse = bgaVersion > 0 &&
                _bgaComposite != null &&
                ReferenceEquals(_bgaSourceRef, bgaFrame) &&
                _bgaVersion == bgaVersion &&
                _bgaW == stage.Width &&
                _bgaH == stage.Height &&
                _bgaRingVariant == ringVariant;

            if (!canReuse)
            {
                if (_bgaComposite == null || _bgaComposite.Width != stage.Width || _bgaComposite.Height != stage.Height)
                {
                    _bgaComposite?.Dispose();
                    _bgaComposite = new Bitmap(stage.Width, stage.Height, PixelFormat.Format32bppPArgb);
                }

                using (Graphics cg = Graphics.FromImage(_bgaComposite))
                {
                    cg.CompositingQuality = CompositingQuality.HighSpeed;
                    cg.SmoothingMode = SmoothingMode.None;
                    cg.CompositingMode = CompositingMode.SourceCopy;
                    cg.InterpolationMode = InterpolationMode.Bilinear;

                    Rectangle local = new Rectangle(0, 0, stage.Width, stage.Height);
                    RectangleF dest = CoverRect(local, bgaFrame.Width, bgaFrame.Height);
                    if (dest.Width >= 1f && dest.Height >= 1f)
                    {
                        cg.DrawImage(bgaFrame, dest);
                    }
                    else
                    {
                        cg.Clear(Color.FromArgb(6, 10, 20));
                    }

                    cg.CompositingMode = CompositingMode.SourceOver;
                    cg.FillRectangle(_bgaDimBrush, local);
                    cg.InterpolationMode = InterpolationMode.NearestNeighbor;
                    cg.DrawImageUnscaled(_chromeCache, 0, 0);
                }

                _bgaSourceRef = bgaFrame;
                _bgaVersion = bgaVersion;
                _bgaW = stage.Width;
                _bgaH = stage.Height;
                _bgaRingVariant = ringVariant;
            }

            CompositingMode prevComp = g.CompositingMode;
            InterpolationMode prevInterp = g.InterpolationMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImageUnscaled(_bgaComposite, stage.X, stage.Y);
            g.InterpolationMode = prevInterp;
            g.CompositingMode = prevComp;
        }

        private void EnsureChromeCache(int width, int height, int ringVariant, bool transparentBg)
        {
            if (_chromeCache != null &&
                _chromeW == width &&
                _chromeH == height &&
                _chromeRingVariant == ringVariant &&
                _chromeTransparentBg == transparentBg)
            {
                return;
            }

            _chromeCache?.Dispose();
            _chromeCache = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            _chromeW = width;
            _chromeH = height;
            _chromeRingVariant = ringVariant;
            _chromeTransparentBg = transparentBg;

            float scale = width / NativeWidth;
            float cx = NativeCenterX * scale;
            float cy = NativeCenterY * scale;
            float ringR = NativeRingRadius * scale;

            using (Graphics g = Graphics.FromImage(_chromeCache))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                if (transparentBg)
                {
                    g.Clear(Color.Transparent);
                }
                else
                {
                    DrawStageBackdrop(g, width, height, cx, cy, ringR, ringVariant);
                }

                // BackHole dark turntable hub centered behind the glowing ring.
                Bitmap hole = CyclonHdAssets.BackHole;
                float holeSize = 564f * scale;
                if (hole != null)
                {
                    if (transparentBg)
                    {
                        DrawImageWithAlpha(g, hole, cx - holeSize * 0.5f, cy - holeSize * 0.5f, holeSize, holeSize, 0.84f);
                    }
                    else
                    {
                        g.DrawImage(hole, cx - holeSize * 0.5f, cy - holeSize * 0.5f, holeSize, holeSize);
                    }
                }
                else
                {
                    using (var hubBrush = new SolidBrush(Color.FromArgb(transparentBg ? 210 : 255, 10, 14, 24)))
                    using (var hubPen = new Pen(Color.FromArgb(140, 60, 120, 180), Math.Max(1.5f, 3f * scale)))
                    {
                        g.FillEllipse(hubBrush, cx - holeSize * 0.5f, cy - holeSize * 0.5f, holeSize, holeSize);
                        g.DrawEllipse(hubPen, cx - holeSize * 0.5f, cy - holeSize * 0.5f, holeSize, holeSize);
                    }
                }

                // Inner circular combo dial arc framing the hub.
                Bitmap comboArc = ringVariant == 2
                    ? (CyclonHdAssets.ComboArcRed ?? CyclonHdAssets.ComboArcGreen)
                    : CyclonHdAssets.ComboArcGreen;
                if (comboArc != null)
                {
                    float arcW = comboArc.Width * scale * 0.90f;
                    float arcH = comboArc.Height * scale * 0.90f;
                    DrawImageWithAlpha(g, comboArc, cx - arcW * 0.5f, cy - arcH * 0.5f + 16f * scale, arcW, arcH, 0.78f);
                }

                // 12 radial guide spokes + 12 subtle judgement receptor ticks on the ring.
                Color spokeAccent = ringVariant == 2
                    ? Color.FromArgb(255, 86, 102)
                    : (ringVariant == 1 ? Color.FromArgb(255, 204, 52) : Color.FromArgb(56, 210, 255));
                using (var primarySpokePen = new Pen(Color.FromArgb(46, spokeAccent), Math.Max(1f, 1.8f * scale)))
                using (var subSpokePen = new Pen(Color.FromArgb(22, 180, 210, 245), Math.Max(1f, 1.1f * scale)))
                using (var tickBrush = new SolidBrush(Color.FromArgb(150, 235, 248, 255)))
                using (var subTickBrush = new SolidBrush(Color.FromArgb(72, 190, 218, 245)))
                {
                    float innerR = ringR * 0.16f;
                    for (int t = 0; t < 12; t++)
                    {
                        CyclonPlayfieldProjection.AngleToScreenUnit(CyclonPlayfieldProjection.SpokeAnglesDeg[t], out float ux, out float uy);
                        bool primary = (t % 2) == 0;
                        g.DrawLine(
                            primary ? primarySpokePen : subSpokePen,
                            cx + ux * innerR, cy + uy * innerR,
                            cx + ux * ringR, cy + uy * ringR);

                        float dotR = (primary ? 5.2f : 3.4f) * scale;
                        g.FillEllipse(
                            primary ? tickBrush : subTickBrush,
                            cx + ux * ringR - dotR, cy + uy * ringR - dotR,
                            dotR * 2f, dotR * 2f);
                    }
                }

                // Official glowing judgement ring aligned accurately to ringR (318 * scale).
                Bitmap ring = ringVariant == 2
                    ? CyclonHdAssets.RingRed
                    : (ringVariant == 1 ? CyclonHdAssets.RingGold : CyclonHdAssets.RingBlue);
                if (ring != null)
                {
                    // RingBlue centerline ~0.44*W, RingGold ~0.445*W, RingRed ~0.385*W (includes outer crimson aura).
                    float diameter = ringVariant == 2
                        ? (ringR / 0.385f)
                        : (ringVariant == 1 ? (ringR / 0.445f) : (ringR / 0.44f));
                    g.DrawImage(ring, cx - diameter * 0.5f, cy - diameter * 0.5f, diameter, diameter);
                }
                else
                {
                    using (var glowPen = new Pen(Color.FromArgb(115, spokeAccent), Math.Max(4f, 24f * scale)))
                    using (var corePen = new Pen(Color.FromArgb(245, spokeAccent), Math.Max(2f, 8f * scale)))
                    {
                        g.DrawEllipse(glowPen, cx - ringR, cy - ringR, ringR * 2f, ringR * 2f);
                        g.DrawEllipse(corePen, cx - ringR, cy - ringR, ringR * 2f, ringR * 2f);
                    }
                }

                // Curved Left Life Gauge frame (level4: ControlLife/Back at x = -448, y = -4).
                float lifeX = cx - 448f * scale;
                float lifeY = cy + 4f * scale;
                if (CyclonHdAssets.LifeBack != null)
                {
                    float lw = CyclonHdAssets.LifeBack.Width * scale;
                    float lh = CyclonHdAssets.LifeBack.Height * scale;
                    g.DrawImage(CyclonHdAssets.LifeBack, lifeX - lw * 0.5f, lifeY - lh * 0.5f, lw, lh);
                }
                if (CyclonHdAssets.GaugeArcGreenOutline != null)
                {
                    float ow = CyclonHdAssets.GaugeArcGreenOutline.Width * scale;
                    float oh = CyclonHdAssets.GaugeArcGreenOutline.Height * scale;
                    DrawImageWithAlpha(g, CyclonHdAssets.GaugeArcGreenOutline, lifeX - ow * 0.5f, lifeY - oh * 0.5f, ow, oh, 0.55f);
                }

                // Curved Right Fever Gauge frame (level4: ControlFever/Back at x = +446, y = -1).
                float feverX = cx + 446f * scale;
                float feverY = cy + 1f * scale;
                if (CyclonHdAssets.FeverBack != null)
                {
                    float fw = CyclonHdAssets.FeverBack.Width * scale;
                    float fh = CyclonHdAssets.FeverBack.Height * scale;
                    g.DrawImage(CyclonHdAssets.FeverBack, feverX - fw * 0.5f, feverY - fh * 0.5f, fw, fh);
                }

                // Left Extreme ('E') & Right Fever ('F') circular cabinet indicators.
                Bitmap btnLeft = ringVariant == 2
                    ? (CyclonHdAssets.BtnExtremeGold ?? CyclonHdAssets.BtnExtremeBlue)
                    : CyclonHdAssets.BtnExtremeBlue;
                if (btnLeft != null)
                {
                    float bs = 112f * scale;
                    g.DrawImage(btnLeft, cx - 498f * scale - bs * 0.5f, cy + 224f * scale - bs * 0.5f, bs, bs);
                }
                Bitmap btnRight = ringVariant >= 1
                    ? (CyclonHdAssets.BtnFeverRed ?? CyclonHdAssets.BtnFeverBlue)
                    : CyclonHdAssets.BtnFeverBlue;
                if (btnRight != null)
                {
                    float bs = 112f * scale;
                    g.DrawImage(btnRight, cx + 498f * scale - bs * 0.5f, cy + 224f * scale - bs * 0.5f, bs, bs);
                }

                // Corner cabinet chrome: top-left SCORE label + bottom-left HAUS MIX label.
                if (CyclonHdAssets.LabelScore != null)
                {
                    float sw = CyclonHdAssets.LabelScore.Width * scale * 1.45f;
                    float sh = CyclonHdAssets.LabelScore.Height * scale * 1.45f;
                    g.DrawImage(CyclonHdAssets.LabelScore, 22f * scale, 16f * scale, sw, sh);
                }
                if (CyclonHdAssets.TextHausMix != null)
                {
                    float mw = CyclonHdAssets.TextHausMix.Width * scale * 1.35f;
                    float mh = CyclonHdAssets.TextHausMix.Height * scale * 1.35f;
                    DrawImageWithAlpha(g, CyclonHdAssets.TextHausMix, 22f * scale, height - mh - 18f * scale, mw, mh, 0.86f);
                }
            }
        }

        private static void DrawStageBackdrop(
            Graphics g,
            int width,
            int height,
            float cx,
            float cy,
            float ringR,
            int ringVariant)
        {
            Color bgCenter = ringVariant == 2
                ? Color.FromArgb(44, 10, 22)
                : (ringVariant == 1 ? Color.FromArgb(36, 26, 8) : Color.FromArgb(10, 24, 46));
            Color bgEdge = Color.FromArgb(5, 8, 16);

            using (var path = new GraphicsPath())
            {
                float rad = Math.Max(width, height) * 0.72f;
                path.AddEllipse(cx - rad, cy - rad, rad * 2f, rad * 2f);
                using (var pgb = new PathGradientBrush(path))
                {
                    pgb.CenterColor = bgCenter;
                    pgb.SurroundColors = new[] { bgEdge };
                    g.FillRectangle(pgb, 0, 0, width, height);
                }
            }

            // Subtle ambient outer ring halo.
            Color halo = ringVariant == 2
                ? Color.FromArgb(26, 255, 56, 78)
                : (ringVariant == 1 ? Color.FromArgb(26, 255, 200, 48) : Color.FromArgb(26, 36, 198, 255));
            using (var pen = new Pen(halo, Math.Max(6f, 44f * (width / NativeWidth))))
            {
                float r = ringR * 1.04f;
                g.DrawEllipse(pen, cx - r, cy - r, r * 2f, r * 2f);
            }
        }

        private void DrawDynamicGauges(
            Graphics g,
            Rectangle stage,
            float scale,
            float feverCharge,
            int feverMult,
            double curMs,
            double bpm)
        {
            float cx = stage.X + NativeCenterX * scale;
            float cy = stage.Y + NativeCenterY * scale;

            // Gentle beat pulse on gauges
            double beatPeriodMs = bpm > 1.0 ? (60000.0 / bpm) : 500.0;
            double beatPhase = ((curMs % beatPeriodMs) + beatPeriodMs) % beatPeriodMs / beatPeriodMs;
            float pulseAlpha = 0.84f + 0.16f * (float)(1.0 - beatPhase);

            // Left Life Fill (full in preview autoplay)
            Bitmap lifeFill = CyclonHdAssets.LifeFill;
            if (lifeFill != null)
            {
                float lw = lifeFill.Width * scale;
                float lh = lifeFill.Height * scale;
                float lx = cx - 448f * scale - lw * 0.5f;
                float ly = cy + 4f * scale - lh * 0.5f;
                DrawImageWithAlpha(g, lifeFill, lx, ly, lw, lh, pulseAlpha);
            }

            // Right Fever Fill clipped vertically from bottom to feverCharge
            Bitmap feverFill = CyclonHdAssets.FeverFill;
            if (feverFill != null)
            {
                float fillFraction = feverMult >= 2 ? Math.Max(0.25f, feverCharge) : feverCharge;
                if (fillFraction > 0.01f)
                {
                    float fw = feverFill.Width * scale;
                    float fh = feverFill.Height * scale;
                    float fx = cx + 446f * scale - fw * 0.5f;
                    float fy = cy + 1f * scale - fh * 0.5f;
                    float visibleH = fh * Math.Min(1f, fillFraction);

                    GraphicsState st = g.Save();
                    g.SetClip(new RectangleF(fx - 2f, fy + (fh - visibleH), fw + 4f, visibleH + 2f), CombineMode.Intersect);
                    DrawImageWithAlpha(g, feverFill, fx, fy, fw, fh, pulseAlpha);
                    g.Restore(st);
                }
            }
        }

        private void DrawCornerHud(Graphics g, Rectangle stage, float scale, long score, double bpm)
        {
            // Top-left score digits using authentic NumScore sprite strip (700x64 = 10 digits x 70x64).
            if (score != _cachedScore)
            {
                _cachedScore = score;
                _cachedScoreStr = score.ToString("D7");
            }
            float digitH = 30f * scale;
            DrawDigitStrip(g, CyclonHdAssets.NumScore, _cachedScoreStr, stage.X + 20f * scale, stage.Y + 46f * scale, digitH, 0.72f, alignCenter: false);

            // Top-right compact chart title + BPM / Speed badge.
            if (stage.Width >= 260)
            {
                string title = string.IsNullOrWhiteSpace(_songTitle) ? "BEATCRAFT CYCLON" : _songTitle;
                long roundedBpm = (long)Math.Round(bpm);
                if (roundedBpm != _cachedMetaBpm || _speedIndex != _cachedMetaSpeedIdx || _mirror != _cachedMetaMirror)
                {
                    _cachedMetaBpm = roundedBpm;
                    _cachedMetaSpeedIdx = _speedIndex;
                    _cachedMetaMirror = _mirror;
                    _cachedMetaStr = roundedBpm + " BPM  •  " + ActiveSpeed.Label + (_mirror ? "  •  MIRROR" : string.Empty);
                }
                float rx = stage.Right - 20f * scale;
                float maxW = Math.Max(80f, stage.Width * 0.34f);
                var titleRect = new RectangleF(rx - maxW, stage.Y + 14f * scale, maxW, 24f * scale);
                var metaRect = new RectangleF(rx - maxW, stage.Y + 38f * scale, maxW, 20f * scale);
                g.DrawString(title, _titleFont, _titleBrush, titleRect, _hudRightFormat);
                g.DrawString(_cachedMetaStr, _metaFont, _metaBrush, metaRect, _hudRightFormat);
            }
        }

        private void DrawCenterHubHud(
            Graphics g,
            float cx,
            float cy,
            float scale,
            int combo,
            int feverMult,
            double lastHitAgeMs)
        {
            if (combo <= 0)
            {
                return;
            }

            float pop = lastHitAgeMs < 110.0
                ? (1f + 0.16f * (float)(1.0 - lastHitAgeMs / 110.0))
                : 1f;

            // Fever multiplier badge (x2..x5) above judgement
            if (feverMult >= 2)
            {
                Bitmap fImg = feverMult == 2 ? CyclonHdAssets.FeverX2
                    : feverMult == 3 ? CyclonHdAssets.FeverX3
                    : feverMult == 4 ? CyclonHdAssets.FeverX4
                    : CyclonHdAssets.FeverX5;
                if (fImg != null)
                {
                    float fw = fImg.Width * scale * 0.72f * (0.95f + 0.05f * pop);
                    float fh = fImg.Height * scale * 0.72f * (0.95f + 0.05f * pop);
                    g.DrawImage(fImg, cx - fw * 0.5f, cy - 154f * scale - fh * 0.5f, fw, fh);
                }
            }

            // Judgement pop (SUPERB + 100%)
            if (lastHitAgeMs <= JudgementPopMs)
            {
                float alpha = lastHitAgeMs < 200.0
                    ? 1f
                    : Math.Max(0f, 1f - (float)((lastHitAgeMs - 200.0) / (JudgementPopMs - 200.0)));

                Bitmap acc = CyclonHdAssets.Acc100Big;
                if (acc != null)
                {
                    float aw = acc.Width * scale * 0.72f * pop;
                    float ah = acc.Height * scale * 0.72f * pop;
                    DrawImageWithAlpha(g, acc, cx - aw * 0.5f, cy - 86f * scale - ah * 0.5f, aw, ah, alpha);
                }

                Bitmap judge = CyclonHdAssets.JudgeSuperb ?? CyclonHdAssets.JudgePerfect;
                if (judge != null)
                {
                    float jw = judge.Width * scale * 1.45f * pop;
                    float jh = judge.Height * scale * 1.45f * pop;
                    DrawImageWithAlpha(g, judge, cx - jw * 0.5f, cy - 42f * scale - jh * 0.5f, jw, jh, alpha);
                }
            }

            // Center Combo digits (NumCombo 500x64 = 10 digits x 50x64) + COMBO label
            Bitmap comboLabel = CyclonHdAssets.LabelComboGreen ?? CyclonHdAssets.LabelComboCyan;
            if (comboLabel != null)
            {
                float lw = comboLabel.Width * scale * 1.55f;
                float lh = comboLabel.Height * scale * 1.55f;
                g.DrawImage(comboLabel, cx - lw * 0.5f, cy + 4f * scale, lw, lh);
            }

            string comboStr = combo.ToString();
            float comboDigitH = 62f * scale * pop;
            DrawDigitStrip(g, CyclonHdAssets.NumCombo, comboStr, cx, cy + 34f * scale, comboDigitH, 0.78f, alignCenter: true);
        }

        private void DrawSimultaneousChords(
            Graphics g,
            float cx,
            float cy,
            float ringR,
            float scale,
            double curMs,
            double approachMs)
        {
            CyclonChordGroup[] chords = _projection.Chords;
            if (chords == null || chords.Length == 0)
            {
                return;
            }

            // Binary search first chord with StartMs >= curMs.
            int lo = 0;
            int hi = chords.Length;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (chords[mid].StartMs < curMs) lo = mid + 1;
                else hi = mid;
            }

            _chordGlowPen.Width = Math.Max(2f, 9f * scale);
            _chordCorePen.Width = Math.Max(1f, 2.6f * scale);

            for (int i = lo; i < chords.Length; i++)
            {
                CyclonChordGroup chord = chords[i];
                double dt = chord.StartMs - curMs;
                if (dt > approachMs)
                {
                    break;
                }

                float fVal = (float)(dt / approachMs);
                CyclonPlayfieldProjection.EvaluatePerspective(fVal, out float logTime, out float rFrac, out float pScale);
                float alpha = ComputeNoteAlpha(fVal, logTime);
                if (alpha <= 0.04f || rFrac <= 0.05f)
                {
                    continue;
                }

                float r = ringR * rFrac;
                _chordGlowPen.Color = Color.FromArgb((int)(95 * alpha), 90, 230, 255);
                _chordCorePen.Color = Color.FromArgb((int)(220 * alpha), 236, 252, 255);

                int[] tracks = chord.Tracks;
                int count = tracks.Length;
                for (int k = 0; k < count - 1; k++)
                {
                    int tA = CyclonPlayfieldProjection.MapTrack(tracks[k], _mirror);
                    int tB = CyclonPlayfieldProjection.MapTrack(tracks[k + 1], _mirror);
                    CyclonPlayfieldProjection.AngleToScreenUnit(CyclonPlayfieldProjection.SpokeAnglesDeg[tA], out float ax, out float ay);
                    CyclonPlayfieldProjection.AngleToScreenUnit(CyclonPlayfieldProjection.SpokeAnglesDeg[tB], out float bx, out float by);
                    g.DrawLine(_chordGlowPen, cx + ax * r, cy + ay * r, cx + bx * r, cy + by * r);
                    g.DrawLine(_chordCorePen, cx + ax * r, cy + ay * r, cx + bx * r, cy + by * r);
                }
                if (count >= 3)
                {
                    // Close polygon for 3+ simultaneous chords (RenderMultiSameLine).
                    int tA = CyclonPlayfieldProjection.MapTrack(tracks[count - 1], _mirror);
                    int tB = CyclonPlayfieldProjection.MapTrack(tracks[0], _mirror);
                    CyclonPlayfieldProjection.AngleToScreenUnit(CyclonPlayfieldProjection.SpokeAnglesDeg[tA], out float ax, out float ay);
                    CyclonPlayfieldProjection.AngleToScreenUnit(CyclonPlayfieldProjection.SpokeAnglesDeg[tB], out float bx, out float by);
                    g.DrawLine(_chordGlowPen, cx + ax * r, cy + ay * r, cx + bx * r, cy + by * r);
                    g.DrawLine(_chordCorePen, cx + ax * r, cy + ay * r, cx + bx * r, cy + by * r);
                }
            }
        }

        private void DrawNotes(
            Graphics g,
            float cx,
            float cy,
            float ringR,
            float scale,
            double curMs,
            double approachMs)
        {
            CyclonProjectedNote[] notes = _projection.Notes;
            double searchStartMs = curMs - _projection.MaxDurationMs - 80.0;
            int startIdx = _projection.LowerBoundNoteByStartMs(searchStartMs);
            int endIdx = startIdx;
            while (endIdx < notes.Length && notes[endIdx].StartMs <= curMs + approachMs)
            {
                endIdx++;
            }

            // Draw far-to-near (reverse time order) so nearer/larger notes cleanly layer over emerging center notes.
            for (int i = endIdx - 1; i >= startIdx; i--)
            {
                CyclonProjectedNote note = notes[i];
                if (note.EndMs < curMs - 15.0)
                {
                    continue;
                }

                switch (note.Kind)
                {
                    case CyclonNoteKind.Long:
                        DrawLongNote(g, note, cx, cy, ringR, scale, curMs, approachMs);
                        break;
                    case CyclonNoteKind.Move:
                        DrawMoveNote(g, note, cx, cy, ringR, scale, curMs, approachMs);
                        break;
                    case CyclonNoteKind.DirUp:
                    case CyclonNoteKind.DirDown:
                        DrawDirNote(g, note, cx, cy, ringR, scale, curMs, approachMs);
                        break;
                    default:
                        DrawNormalNote(g, note, cx, cy, ringR, scale, curMs, approachMs);
                        break;
                }
            }
        }

        private void DrawNormalNote(
            Graphics g,
            CyclonProjectedNote note,
            float cx,
            float cy,
            float ringR,
            float scale,
            double curMs,
            double approachMs)
        {
            double dt = note.StartMs - curMs;
            if (dt < 0.0 || dt > approachMs) return;

            float fVal = (float)(dt / approachMs);
            CyclonPlayfieldProjection.EvaluatePerspective(fVal, out float logTime, out float rFrac, out float pScale);
            float alpha = ComputeNoteAlpha(fVal, logTime);
            if (alpha <= 0.02f) return;

            int track = CyclonPlayfieldProjection.MapTrack(note.Track, _mirror);
            CyclonPlayfieldProjection.AngleToScreenUnit(CyclonPlayfieldProjection.SpokeAnglesDeg[track], out float ux, out float uy);
            float x = cx + ux * (ringR * rFrac);
            float y = cy + uy * (ringR * rFrac);
            float size = NativeNoteSize * scale * Math.Max(0.18f, pScale);

            DrawNoteOrbAndGroove(
                g, x, y, size,
                CyclonHdAssets.NormalNote,
                CyclonHdAssets.NormalGroove,
                Color.FromArgb(74, 222, 128),
                logTime, pScale, alpha, rotationDeg: 0f);
        }

        private void DrawLongNote(
            Graphics g,
            CyclonProjectedNote note,
            float cx,
            float cy,
            float ringR,
            float scale,
            double curMs,
            double approachMs)
        {
            double headDt = note.StartMs - curMs;
            double tailDt = note.EndMs - curMs;
            if (tailDt < 0.0 || headDt > approachMs) return;

            bool isHeld = headDt <= 0.0;
            float headF = isHeld ? 0f : (float)(headDt / approachMs);
            float tailF = (float)Math.Min(1.0, Math.Max(0.0, tailDt / approachMs));

            CyclonPlayfieldProjection.EvaluatePerspective(headF, out float headLog, out float headRFrac, out float headPScale);
            CyclonPlayfieldProjection.EvaluatePerspective(tailF, out float tailLog, out float tailRFrac, out float tailPScale);

            float headAlpha = isHeld ? 1f : ComputeNoteAlpha(headF, headLog);
            if (headAlpha <= 0.02f) return;

            int track = CyclonPlayfieldProjection.MapTrack(note.Track, _mirror);
            double spokeDeg = CyclonPlayfieldProjection.SpokeAnglesDeg[track];
            CyclonPlayfieldProjection.AngleToScreenUnit(spokeDeg, out float ux, out float uy);

            float hx = cx + ux * (ringR * headRFrac);
            float hy = cy + uy * (ringR * headRFrac);
            float tx = cx + ux * (ringR * tailRFrac);
            float ty = cy + uy * (ringR * tailRFrac);

            // Draw radial cyan LongLine beam from tail to head + EndTail cap.
            float beamLen = (ringR * headRFrac) - (ringR * tailRFrac);
            if (beamLen > 2f)
            {
                float beamW = NativeLongBeamWidth * scale * Math.Max(0.25f, (headPScale + tailPScale) * 0.55f);
                float midX = (hx + tx) * 0.5f;
                float midY = (hy + ty) * 0.5f;
                float dirDeg = (float)(Math.Atan2(hy - ty, hx - tx) * (180.0 / Math.PI));

                Bitmap longLine = CyclonHdAssets.LongLine;
                Bitmap endTail = CyclonHdAssets.EndTail;

                GraphicsState st = g.Save();
                g.TranslateTransform(midX, midY);
                g.RotateTransform(dirDeg);
                if (longLine != null)
                {
                    DrawImageWithAlpha(g, longLine, -beamLen * 0.5f, -beamW * 0.5f, beamLen, beamW, headAlpha * 0.94f);
                }
                else
                {
                    g.DrawLine(
                        GetFallbackPen(Color.FromArgb(QuantizeAlpha((int)(200 * headAlpha)), 48, 180, 255), beamW * 0.55f),
                        -beamLen * 0.5f, 0f, beamLen * 0.5f, 0f);
                }
                g.Restore(st);

                // Draw EndTail cap pointing backward from tail toward center when tail has emerged.
                if (endTail != null && tailDt < approachMs && tailRFrac > 0.05f)
                {
                    float capW = Math.Min(beamW * 0.95f, 44f * scale * Math.Max(0.25f, tailPScale));
                    float capH = beamW * Math.Max(0.55f, tailPScale);
                    GraphicsState cst = g.Save();
                    g.TranslateTransform(tx, ty);
                    g.RotateTransform(dirDeg + 180f);
                    DrawImageWithAlpha(g, endTail, 0f, -capH * 0.5f, capW, capH, headAlpha * 0.90f);
                    g.Restore(cst);
                }
            }

            // Draw LongNote head + spinning LongNoteGroove (pulsing while actively held on ring).
            float holdPulse = isHeld ? (1.06f + 0.08f * (float)Math.Sin(curMs * 0.035)) : 1f;
            float size = NativeNoteSize * scale * Math.Max(0.18f, headPScale) * holdPulse;
            DrawNoteOrbAndGroove(
                g, hx, hy, size,
                CyclonHdAssets.LongNote,
                CyclonHdAssets.LongNoteGroove,
                Color.FromArgb(38, 166, 255),
                headLog, headPScale, headAlpha, rotationDeg: 0f);

            // Continuous cyan hold burst while held on the ring.
            if (isHeld)
            {
                Bitmap flash = ((int)(curMs / 55.0) & 1) == 0
                    ? CyclonHdAssets.FlashCyan1
                    : (CyclonHdAssets.FlashCyan2 ?? CyclonHdAssets.FlashCyan1);
                if (flash != null)
                {
                    float fs = 128f * scale * holdPulse;
                    DrawImageWithAlpha(g, flash, hx - fs * 0.5f, hy - fs * 0.5f, fs, fs, 0.82f);
                }
            }
        }

        private void DrawDirNote(
            Graphics g,
            CyclonProjectedNote note,
            float cx,
            float cy,
            float ringR,
            float scale,
            double curMs,
            double approachMs)
        {
            double dt = note.StartMs - curMs;
            if (dt < 0.0 || dt > approachMs) return;

            float fVal = (float)(dt / approachMs);
            CyclonPlayfieldProjection.EvaluatePerspective(fVal, out float logTime, out float rFrac, out float pScale);
            float alpha = ComputeNoteAlpha(fVal, logTime);
            if (alpha <= 0.02f) return;

            int track = CyclonPlayfieldProjection.MapTrack(note.Track, _mirror);
            double spokeDeg = CyclonPlayfieldProjection.SpokeAnglesDeg[track];
            CyclonPlayfieldProjection.AngleToScreenUnit(spokeDeg, out float ux, out float uy);
            float x = cx + ux * (ringR * rFrac);
            float y = cy + uy * (ringR * rFrac);
            float size = NativeNoteSize * scale * Math.Max(0.18f, pScale);

            // Effective Dir direction flips under Mirror (DirUp = CCW/increasing track, DirDown = CW/decreasing track).
            bool isCcw = note.Kind == CyclonNoteKind.DirUp;
            if (_mirror) isCcw = !isCcw;

            // Compute exact screen tangent angle along ring at spokeDeg:
            // Screen unit vector is (sin θ, cos θ); d/dθ = (cos θ, -sin θ) -> CCW tangent in screen coords!
            double rad = spokeDeg * (Math.PI / 180.0);
            double tanX = isCcw ? Math.Cos(rad) : -Math.Cos(rad);
            double tanY = isCcw ? -Math.Sin(rad) : Math.Sin(rad);
            float tangentDeg = (float)(Math.Atan2(tanY, tanX) * (180.0 / Math.PI));

            // Animated DirGuide chevron sliding slightly along the tangent when note is approaching (< 0.7).
            if (fVal < 0.72f && CyclonHdAssets.DirGuide != null)
            {
                float guideCycle = (float)((curMs % 320.0) / 320.0);
                float guideOffset = (size * 0.56f) + (guideCycle * 26f * scale * pScale);
                float gx = x + (float)tanX * guideOffset;
                float gy = y + (float)tanY * guideOffset;
                float gw = 54f * scale * Math.Max(0.32f, pScale);
                float gh = gw * (CyclonHdAssets.DirGuide.Height / (float)CyclonHdAssets.DirGuide.Width);
                float guideAlpha = alpha * (1f - guideCycle * 0.55f) * 0.92f;
                DrawRotatedImageWithAlpha(g, CyclonHdAssets.DirGuide, gx, gy, gw, gh, tangentDeg, guideAlpha);
            }

            // DirNote chevron points right (0 deg), so rotating by tangentDeg aligns it with exact flick direction!
            DrawNoteOrbAndGroove(
                g, x, y, size,
                CyclonHdAssets.DirNote,
                CyclonHdAssets.DirGroove ?? CyclonHdAssets.NormalGroove,
                Color.FromArgb(250, 204, 21),
                logTime, pScale, alpha, rotationDeg: tangentDeg);
        }

        private void DrawMoveNote(
            Graphics g,
            CyclonProjectedNote note,
            float cx,
            float cy,
            float ringR,
            float scale,
            double curMs,
            double approachMs)
        {
            double headDt = note.StartMs - curMs;
            double endDt = note.EndMs - curMs;
            if (endDt < 0.0 || headDt > approachMs) return;

            bool isSliding = headDt <= 0.0;
            CyclonMoveWaypoint[] wps = note.MoveWaypoints;

            // 1. Draw glowing crimson guide arc along the judgement ring connecting Move waypoints + RerEnd marker.
            if (wps != null && wps.Length >= 2)
            {
                float pathAlpha = isSliding
                    ? 0.96f
                    : Math.Max(0.18f, Math.Min(0.90f, 1f - (float)(headDt / approachMs)));
                DrawMoveRingPath(g, note, wps, cx, cy, ringR, scale, curMs, isSliding, pathAlpha);
            }

            // 2. Draw the red Move orb (approaching radially before StartMs, or gliding smoothly on the ring during [StartMs, EndMs]).
            if (!isSliding)
            {
                float fVal = (float)(headDt / approachMs);
                CyclonPlayfieldProjection.EvaluatePerspective(fVal, out float logTime, out float rFrac, out float pScale);
                float alpha = ComputeNoteAlpha(fVal, logTime);
                if (alpha <= 0.02f) return;

                int track = CyclonPlayfieldProjection.MapTrack(note.Track, _mirror);
                double spokeDeg = CyclonPlayfieldProjection.SpokeAnglesDeg[track];
                CyclonPlayfieldProjection.AngleToScreenUnit(spokeDeg, out float ux, out float uy);
                float x = cx + ux * (ringR * rFrac);
                float y = cy + uy * (ringR * rFrac);
                float size = NativeNoteSize * scale * Math.Max(0.18f, pScale);

                float rotDeg = 0f;
                if (wps != null && wps.Length >= 2)
                {
                    bool ccw = CyclonPlayfieldProjection.ComputeMoveAngleDelta(wps[0].Track, wps[1].Track, wps[1].Attr, _mirror) >= 0.0;
                    double rad = spokeDeg * (Math.PI / 180.0);
                    double tx = ccw ? Math.Cos(rad) : -Math.Cos(rad);
                    double ty = ccw ? -Math.Sin(rad) : Math.Sin(rad);
                    rotDeg = (float)(Math.Atan2(ty, tx) * (180.0 / Math.PI));
                }

                DrawNoteOrbAndGroove(
                    g, x, y, size,
                    CyclonHdAssets.RedNoteArrow ?? CyclonHdAssets.RedNote,
                    CyclonHdAssets.RedGroove,
                    Color.FromArgb(244, 63, 94),
                    logTime, pScale, alpha, rotationDeg: rotDeg);
            }
            else
            {
                double curDeg = CyclonPlayfieldProjection.EvaluateMoveAngleDeg(note, curMs, _mirror, out bool movingCcw);
                CyclonPlayfieldProjection.AngleToScreenUnit(curDeg, out float ux, out float uy);
                float x = cx + ux * ringR;
                float y = cy + uy * ringR;

                double rad = curDeg * (Math.PI / 180.0);
                double tx = movingCcw ? Math.Cos(rad) : -Math.Cos(rad);
                double ty = movingCcw ? -Math.Sin(rad) : Math.Sin(rad);
                float rotDeg = (float)(Math.Atan2(ty, tx) * (180.0 / Math.PI));

                float slidePulse = 1.05f + 0.07f * (float)Math.Sin(curMs * 0.04);
                float size = NativeNoteSize * scale * slidePulse;

                DrawNoteOrbAndGroove(
                    g, x, y, size,
                    CyclonHdAssets.RedNoteArrow ?? CyclonHdAssets.RedNote,
                    CyclonHdAssets.RedGroove,
                    Color.FromArgb(244, 63, 94),
                    0f, 1f, 1f, rotationDeg: rotDeg);

                // Glowing spark riding along the sliding red note.
                Bitmap flash = ((int)(curMs / 50.0) & 1) == 0
                    ? CyclonHdAssets.FlashGreen1
                    : (CyclonHdAssets.FlashGreen2 ?? CyclonHdAssets.FlashGreen1);
                if (flash != null)
                {
                    float fs = 112f * scale * slidePulse;
                    DrawImageWithAlpha(g, flash, x - fs * 0.5f, y - fs * 0.5f, fs, fs, 0.72f);
                }
            }
        }

        private void DrawMoveRingPath(
            Graphics g,
            CyclonProjectedNote note,
            CyclonMoveWaypoint[] wps,
            float cx,
            float cy,
            float ringR,
            float scale,
            double curMs,
            bool isSliding,
            float alpha)
        {
            _moveArcGlowPen.Width = Math.Max(4f, 18f * scale);
            _moveArcCorePen.Width = Math.Max(2f, 6.5f * scale);
            _moveArcCenterPen.Width = Math.Max(1f, 2.2f * scale);
            _moveArcGlowPen.Color = Color.FromArgb((int)(115 * alpha), 255, 36, 68);
            _moveArcCorePen.Color = Color.FromArgb((int)(235 * alpha), 255, 114, 130);
            _moveArcCenterPen.Color = Color.FromArgb((int)(245 * alpha), 255, 228, 230);

            for (int seg = 0; seg < wps.Length - 1; seg++)
            {
                CyclonMoveWaypoint a = wps[seg];
                CyclonMoveWaypoint b = wps[seg + 1];
                if (isSliding && curMs >= b.TimeMs)
                {
                    continue;
                }

                double startDeg = CyclonPlayfieldProjection.SpokeAnglesDeg[CyclonPlayfieldProjection.MapTrack(a.Track, _mirror)];
                double deltaDeg = CyclonPlayfieldProjection.ComputeMoveAngleDelta(a.Track, b.Track, b.Attr, _mirror);

                double segT0 = 0.0;
                if (isSliding && curMs > a.TimeMs && b.TimeMs > a.TimeMs)
                {
                    segT0 = Math.Max(0.0, Math.Min(1.0, (curMs - a.TimeMs) / (b.TimeMs - a.TimeMs)));
                }

                double drawStartDeg = startDeg + (deltaDeg * segT0);
                double drawSpanDeg = deltaDeg * (1.0 - segT0);
                if (Math.Abs(drawSpanDeg) < 0.5)
                {
                    continue;
                }

                // Sample smooth polyline along the judgement ring arc.
                int steps = Math.Max(4, (int)Math.Ceiling(Math.Abs(drawSpanDeg) / 7.5));
                var pts = new PointF[steps + 1];
                for (int s = 0; s <= steps; s++)
                {
                    double deg = drawStartDeg + (drawSpanDeg * s / steps);
                    CyclonPlayfieldProjection.AngleToScreenUnit(deg, out float ux, out float uy);
                    pts[s] = new PointF(cx + ux * ringR, cy + uy * ringR);
                }

                g.DrawLines(_moveArcGlowPen, pts);
                g.DrawLines(_moveArcCorePen, pts);
                g.DrawLines(_moveArcCenterPen, pts);

                // Intermediate MovePoint nodes on ring waypoints.
                if (seg > 0 && CyclonHdAssets.MovePoint != null)
                {
                    CyclonPlayfieldProjection.AngleToScreenUnit(startDeg, out float ux, out float uy);
                    float ptSize = 18f * scale;
                    DrawImageWithAlpha(g, CyclonHdAssets.MovePoint, cx + ux * ringR - ptSize * 0.5f, cy + uy * ringR - ptSize * 0.5f, ptSize, ptSize, alpha);
                }
            }

            // RerEnd target orb at the final waypoint on the judgement ring.
            CyclonMoveWaypoint endWp = wps[wps.Length - 1];
            double endDeg = CyclonPlayfieldProjection.SpokeAnglesDeg[CyclonPlayfieldProjection.MapTrack(endWp.Track, _mirror)];
            CyclonPlayfieldProjection.AngleToScreenUnit(endDeg, out float ex, out float ey);
            float endSize = 72f * scale;
            Bitmap rerEnd = CyclonHdAssets.RerEnd;
            if (rerEnd != null)
            {
                DrawImageWithAlpha(g, rerEnd, cx + ex * ringR - endSize * 0.5f, cy + ey * ringR - endSize * 0.5f, endSize, endSize, alpha * 0.92f);
            }
            else
            {
                Pen pen = GetFallbackPen(Color.FromArgb(QuantizeAlpha((int)(220 * alpha)), 255, 92, 108), Math.Max(2f, 4f * scale));
                g.DrawEllipse(pen, cx + ex * ringR - endSize * 0.4f, cy + ey * ringR - endSize * 0.4f, endSize * 0.8f, endSize * 0.8f);
            }
        }

        private void DrawHitBursts(
            Graphics g,
            float cx,
            float cy,
            float ringR,
            float scale,
            double curMs,
            int hitCount)
        {
            CyclonHitEvent[] hits = _projection.HitEvents;
            if (hits == null || hitCount <= 0)
            {
                return;
            }

            for (int i = hitCount - 1; i >= 0; i--)
            {
                CyclonHitEvent h = hits[i];
                double age = curMs - h.TimeMs;
                if (age < 0.0) continue;
                if (age > HitBurstDurationMs) break;

                float t = (float)(age / HitBurstDurationMs);
                float alpha = (1f - t) * (1f - t * 0.35f);
                float burstSize = (118f + 64f * t) * scale;

                int track = CyclonPlayfieldProjection.MapTrack(h.Track, _mirror);
                CyclonPlayfieldProjection.AngleToScreenUnit(CyclonPlayfieldProjection.SpokeAnglesDeg[track], out float ux, out float uy);
                float x = cx + ux * ringR;
                float y = cy + uy * ringR;

                bool cyanBurst = h.Kind == CyclonNoteKind.Long || h.Kind == CyclonNoteKind.DirUp || h.Kind == CyclonNoteKind.DirDown;
                Bitmap flash = cyanBurst
                    ? (t < 0.45f ? CyclonHdAssets.FlashCyan1 : (CyclonHdAssets.FlashCyan2 ?? CyclonHdAssets.FlashCyan1))
                    : (t < 0.45f ? CyclonHdAssets.FlashGreen1 : (CyclonHdAssets.FlashGreen2 ?? CyclonHdAssets.FlashGreen1));

                if (flash != null)
                {
                    DrawImageWithAlpha(g, flash, x - burstSize * 0.5f, y - burstSize * 0.5f, burstSize, burstSize, alpha);
                }
                else
                {
                    Color burstColor = cyanBurst ? Color.FromArgb(80, 220, 255) : Color.FromArgb(120, 255, 160);
                    Pen pen = GetFallbackPen(Color.FromArgb(QuantizeAlpha((int)(220 * alpha)), burstColor), Math.Max(2f, 6f * scale));
                    float r = burstSize * 0.38f;
                    g.DrawEllipse(pen, x - r, y - r, r * 2f, r * 2f);
                }
            }
        }

        private void DrawNoteOrbAndGroove(
            Graphics g,
            float x,
            float y,
            float size,
            Bitmap noteSprite,
            Bitmap grooveSprite,
            Color fallbackColor,
            float logTime,
            float pScale,
            float alpha,
            float rotationDeg)
        {
            // Spinning pulsing groove ring matching NormalNoteScript / LongNoteScript / DirNoteScript IL:
            // grooveScale = 0.5 + 0.5 * ((|logTime| % 0.25) / 0.25), grooveAngle = logTime * 1440 deg.
            if (grooveSprite != null && size >= 12f)
            {
                float groovePhase = (Math.Abs(logTime) % 0.25f) / 0.25f;
                float groovePulse = 0.58f + (0.42f * groovePhase);
                float grooveSize = (size * (NativeGrooveSize / NativeNoteSize)) * groovePulse;
                float grooveAngle = (logTime * 1440f) % 360f;
                DrawRotatedImageWithAlpha(g, grooveSprite, x, y, grooveSize, grooveSize, grooveAngle, alpha * 0.88f);
            }

            if (noteSprite != null)
            {
                if (Math.Abs(rotationDeg) > 0.2f)
                {
                    DrawRotatedImageWithAlpha(g, noteSprite, x, y, size, size, rotationDeg, alpha);
                }
                else if (alpha >= 0.99f)
                {
                    DrawScaledBitmapOpaque(g, noteSprite, x - size * 0.5f, y - size * 0.5f, size, size);
                }
                else
                {
                    DrawImageWithAlpha(g, noteSprite, x - size * 0.5f, y - size * 0.5f, size, size, alpha);
                }
            }
            else
            {
                float r = size * 0.44f;
                SolidBrush fill = GetFallbackBrush(Color.FromArgb(QuantizeAlpha((int)(230 * alpha)), fallbackColor));
                Pen ring = GetFallbackPen(Color.FromArgb(QuantizeAlpha((int)(245 * alpha)), Color.White), Math.Max(1.5f, size * 0.08f));
                g.FillEllipse(fill, x - r, y - r, r * 2f, r * 2f);
                g.DrawEllipse(ring, x - r * 0.72f, y - r * 0.72f, r * 1.44f, r * 1.44f);
            }
        }

        private float ComputeNoteAlpha(float fVal, float logTime)
        {
            // Authentic DepthNoteColor brightness fade near center spawn.
            float depthAlpha = Math.Max(0.18f, Math.Min(1f, 1.05f - logTime * 0.78f));

            switch (_noteEffector)
            {
                case CyclonNoteEffector.FadeIn:
                    // Hidden near center, smoothly fades in between fVal = 0.55 and 0.15.
                    if (fVal >= 0.55f) return 0f;
                    if (fVal > 0.15f) depthAlpha *= (0.55f - fVal) / 0.40f;
                    break;
                case CyclonNoteEffector.FadeOut:
                    // Visible near center, fades out before hitting the ring (between fVal = 0.50 and 0.12).
                    if (fVal <= 0.12f) return 0f;
                    if (fVal < 0.50f) depthAlpha *= (fVal - 0.12f) / 0.38f;
                    break;
                case CyclonNoteEffector.Blink:
                    // Common.csv BLINK = 12 cycles along approach.
                    double wave = 0.5 + 0.5 * Math.Cos(fVal * Math.PI * 12.0);
                    depthAlpha *= (float)(0.12 + 0.88 * wave);
                    break;
            }

            return Math.Max(0f, Math.Min(1f, depthAlpha));
        }

        private void DrawDigitStrip(
            Graphics g,
            Bitmap strip,
            string digits,
            float x,
            float y,
            float digitHeight,
            float advanceRatio,
            bool alignCenter)
        {
            if (string.IsNullOrEmpty(digits) || digitHeight < 4f)
            {
                return;
            }

            if (strip == null)
            {
                g.DrawString(digits, _titleFont, _titleBrush, x, y, alignCenter ? _digitCenterFormat : _digitNearFormat);
                return;
            }

            int cellW = strip.Width / 10;
            int cellH = strip.Height;
            if (cellW <= 0 || cellH <= 0) return;

            float drawW = digitHeight * (cellW / (float)cellH);
            float step = drawW * advanceRatio;
            float totalW = drawW + Math.Max(0, digits.Length - 1) * step;
            float curX = alignCenter ? (x - totalW * 0.5f) : x;

            for (int i = 0; i < digits.Length; i++)
            {
                int d = digits[i] - '0';
                if (d < 0 || d > 9) continue;
                g.DrawImage(
                    strip,
                    new RectangleF(curX, y, drawW, digitHeight),
                    new RectangleF(d * cellW, 0, cellW, cellH),
                    GraphicsUnit.Pixel);
                curX += step;
            }
        }

        private static int QuantizeAlpha(int alpha)
        {
            int clamped = Math.Max(0, Math.Min(255, alpha));
            return Math.Min(255, (clamped + 4) & ~7);
        }

        private SolidBrush GetFallbackBrush(Color color)
        {
            int key = color.ToArgb();
            SolidBrush brush;
            if (_fallbackBrushCache.TryGetValue(key, out brush))
            {
                return brush;
            }
            if (_fallbackBrushCache.Count >= MaxFallbackGdiEntries)
            {
                foreach (SolidBrush b in _fallbackBrushCache.Values) b.Dispose();
                _fallbackBrushCache.Clear();
            }
            brush = new SolidBrush(color);
            _fallbackBrushCache[key] = brush;
            return brush;
        }

        private Pen GetFallbackPen(Color color, float width)
        {
            int widthQuarter = Math.Max(1, (int)Math.Round(width * 4f));
            long key = ((long)(uint)color.ToArgb() << 16) | (uint)(widthQuarter & 0xFFFF);
            Pen pen;
            if (_fallbackPenCache.TryGetValue(key, out pen))
            {
                return pen;
            }
            if (_fallbackPenCache.Count >= MaxFallbackGdiEntries)
            {
                foreach (Pen p in _fallbackPenCache.Values) p.Dispose();
                _fallbackPenCache.Clear();
            }
            pen = new Pen(color, widthQuarter / 4f);
            _fallbackPenCache[key] = pen;
            return pen;
        }

        private Bitmap GetOrCreateScaledSprite(Bitmap img, int targetW, int targetH)
        {
            if (img == null || targetW <= 0 || targetH <= 0 || targetW > 512 || targetH > 512)
            {
                return null;
            }
            // Bucket dimensions to 2px increments so approaching notes hit the cache frequently.
            int bw = Math.Max(2, (targetW + 1) & ~1);
            int bh = Math.Max(2, (targetH + 1) & ~1);
            var key = new ScaledSpriteKey(img, bw, bh);
            Bitmap cached;
            if (_scaledSpriteCache.TryGetValue(key, out cached))
            {
                return cached;
            }
            if (_scaledSpriteCache.Count >= MaxScaledSpriteEntries)
            {
                foreach (Bitmap b in _scaledSpriteCache.Values) b.Dispose();
                _scaledSpriteCache.Clear();
            }
            var scaled = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
            using (Graphics sg = Graphics.FromImage(scaled))
            {
                sg.CompositingMode = CompositingMode.SourceCopy;
                sg.InterpolationMode = InterpolationMode.Bilinear;
                sg.PixelOffsetMode = PixelOffsetMode.Half;
                sg.DrawImage(img, 0, 0, bw, bh);
            }
            _scaledSpriteCache[key] = scaled;
            return scaled;
        }

        private void DrawScaledBitmapOpaque(Graphics g, Bitmap img, float x, float y, float w, float h)
        {
            int tw = (int)Math.Round(w);
            int th = (int)Math.Round(h);
            Bitmap scaled = GetOrCreateScaledSprite(img, tw, th);
            if (scaled != null)
            {
                g.DrawImageUnscaled(scaled, (int)Math.Round(x), (int)Math.Round(y));
            }
            else
            {
                g.DrawImage(img, x, y, w, h);
            }
        }

        private void DrawImageWithAlpha(
            Graphics g,
            Bitmap img,
            float x,
            float y,
            float w,
            float h,
            float alpha)
        {
            if (img == null || w < 1f || h < 1f || alpha <= 0.01f) return;
            if (alpha >= 0.995f)
            {
                DrawScaledBitmapOpaque(g, img, x, y, w, h);
                return;
            }

            _alphaMatrix.Matrix33 = alpha;
            _alphaAttr.SetColorMatrix(_alphaMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
            _alphaDestPts[0] = new PointF(x, y);
            _alphaDestPts[1] = new PointF(x + w, y);
            _alphaDestPts[2] = new PointF(x, y + h);
            g.DrawImage(img, _alphaDestPts, new RectangleF(0, 0, img.Width, img.Height), GraphicsUnit.Pixel, _alphaAttr);
        }

        private void DrawRotatedImageWithAlpha(
            Graphics g,
            Bitmap img,
            float cx,
            float cy,
            float w,
            float h,
            float angleDeg,
            float alpha)
        {
            if (img == null || w < 1f || h < 1f || alpha <= 0.01f) return;
            GraphicsState st = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(angleDeg);
            DrawImageWithAlpha(g, img, -w * 0.5f, -h * 0.5f, w, h, alpha);
            g.Restore(st);
        }

        private static RectangleF CoverRect(Rectangle bounds, int srcW, int srcH)
        {
            if (srcW <= 0 || srcH <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return RectangleF.Empty;
            }
            float s = Math.Max(bounds.Width / (float)srcW, bounds.Height / (float)srcH);
            float w = srcW * s;
            float h = srcH * s;
            return new RectangleF(bounds.X + (bounds.Width - w) * 0.5f, bounds.Y + (bounds.Height - h) * 0.5f, w, h);
        }

        private void EnsureFonts(float scale)
        {
            float clamped = Math.Max(0.32f, Math.Min(1.6f, scale));
            if (_titleFont != null && Math.Abs(_cachedFontScale - clamped) < 0.04f)
            {
                return;
            }
            _titleFont?.Dispose();
            _metaFont?.Dispose();
            _titleFont = new Font("Segoe UI", Math.Max(7.5f, 14f * clamped), FontStyle.Bold);
            _metaFont = new Font("Segoe UI", Math.Max(6.5f, 10.5f * clamped), FontStyle.Regular);
            _cachedFontScale = clamped;
        }

        private static string FormatStageThemeShort(CyclonStageTheme theme)
        {
            switch (theme)
            {
                case CyclonStageTheme.ClassicBlue: return "CLASSIC BLUE";
                case CyclonStageTheme.FeverGold: return "FEVER GOLD";
                case CyclonStageTheme.ExtremeRed: return "EXTREME RED";
                default: return "AUTO FEVER";
            }
        }

        public void Dispose()
        {
            _chromeCache?.Dispose();
            _chromeCache = null;
            _bgaComposite?.Dispose();
            _bgaComposite = null;
            _bgaDimBrush.Dispose();
            _hudDimBrush.Dispose();
            _titleBrush.Dispose();
            _metaBrush.Dispose();
            _chordGlowPen.Dispose();
            _chordCorePen.Dispose();
            _moveArcGlowPen.Dispose();
            _moveArcCorePen.Dispose();
            _moveArcCenterPen.Dispose();
            _alphaAttr.Dispose();
            _hudRightFormat.Dispose();
            _digitCenterFormat.Dispose();
            _digitNearFormat.Dispose();
            foreach (SolidBrush b in _fallbackBrushCache.Values) b.Dispose();
            _fallbackBrushCache.Clear();
            foreach (Pen p in _fallbackPenCache.Values) p.Dispose();
            _fallbackPenCache.Clear();
            foreach (Bitmap bmp in _scaledSpriteCache.Values) bmp.Dispose();
            _scaledSpriteCache.Clear();
            _titleFont?.Dispose();
            _metaFont?.Dispose();
        }
    }
}
