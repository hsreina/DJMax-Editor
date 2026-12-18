using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DJMaxEditor.Modes;

namespace DJMaxEditor.Preview
{
    /// <summary>
    /// High-refresh-rate vertical scrolling rhythm game (VSRG) playfield visualizer supporting
    /// DJMax Respect V (4B/5B/6B/8B + 8B FX triggers + L/R Side Tracks), DJMax Trilogy (4K–8K),
    /// and EZ2ON REBOOT: R (4K/5K/6K/8K).
    /// </summary>
    internal sealed class VsrgPlayfieldRenderer : IGameplayPlayfieldRenderer
    {
        private const double HitBeamDecayMs = 165.0;
        private const double HitBurstDecayMs = 130.0;
        private const double JudgeLineRatio = 0.855;
        private const double MinHiSpeed = 1.0;
        private const double MaxHiSpeed = 9.0;

        private VsrgPlayfieldProjection _projection;
        private double _hiSpeed = 3.5;
        private VsrgScrollMode _scrollMode = VsrgScrollMode.XModBpm;
        private VsrgLaneCoverMode _laneCover = VsrgLaneCoverMode.Off;
        private bool _mirror;

        private readonly Font _hudBadgeFont = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);
        private readonly Font _hudMetaFont = new Font("Consolas", 8.5f, FontStyle.Regular);
        private readonly Font _measureFont = new Font("Consolas", 7.5f, FontStyle.Regular);
        private readonly Font _keyLabelFont = new Font("Segoe UI Semibold", 8f, FontStyle.Bold);
        private readonly Font _comboFont = new Font("Segoe UI", 16f, FontStyle.Bold);
        private readonly StringFormat _nearFormat = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        private readonly StringFormat _centerFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };
        private readonly StringFormat _rightFormat = new StringFormat
        {
            Alignment = StringAlignment.Far,
            LineAlignment = StringAlignment.Center
        };

        // Reused per-paint scratch buffers (zero GC allocation on the 240Hz playback path).
        private readonly List<int> _visibleLayer0 = new List<int>(64);
        private readonly List<int> _visibleLayer1 = new List<int>(256);
        private readonly List<int> _visibleLayer2 = new List<int>(64);
        private double[] _colBeamStrength = new double[8];
        private double[] _colBurstStrength = new double[8];
        private double[] _colBurstAgeMs = new double[8];
        private bool[] _colBurstHolding = new bool[8];
        private Color[] _colBeamColor = new Color[8];
        private double _leftSideGlow;
        private double _rightSideGlow;
        private double _msSinceLastHit = double.MaxValue;
        private float[] _colLeft = new float[9];
        private readonly RespectVSkinBundle _skins = new RespectVSkinBundle();
        private readonly ColorMatrix _opacityMatrix = new ColorMatrix();
        private readonly ImageAttributes _opacityAttributes = CreateTileFlipAttributes();
        private readonly ColorMatrix _tintMatrix = new ColorMatrix();
        private readonly ImageAttributes _tintAttributes = CreateTileFlipAttributes();
        private readonly ImageAttributes _tileFlipAttributes = CreateTileFlipAttributes();
        private readonly PointF[] _destPoints = new PointF[3];
        private bool _disposed;

        // Pre-composited static Gear layer caches: baking 40-180 Unity layers once per
        // gear/mode/viewport keeps heavy skins (Arcaea, Cytus, Boom, S19, VL3) at 200+ fps.
        private sealed class CachedSpriteRect : IDisposable
        {
            public Bitmap Bitmap;
            public int LocalX;
            public int LocalY;

            public void Dispose()
            {
                if (Bitmap != null)
                {
                    Bitmap.Dispose();
                    Bitmap = null;
                }
            }
        }

        private Bitmap _gearUnderlayCache;
        private bool _gearUnderlayOpaque;
        private Bitmap _gearOverlayCache;
        private CachedSpriteRect[] _gearOverlayStrips;
        private CachedSpriteRect _gearJudgeLineCache;
        private CachedSpriteRect[] _gearKeyBeamCache;
        private CachedSpriteRect[] _gearHitOverlayCache;
        private string _gearCacheId;
        private int _gearCacheKeyCount = -1;
        private int _gearCacheCols = -1;
        private int _gearCacheSplitCol = -1;
        private int _gearCacheVpW;
        private int _gearCacheVpH;
        private float _gearCacheScale = -1f;
        private float _gearCachePlayTop = -1f;
        private float _gearCacheJudgeY = -1f;

        // Pre-baked vector gear backdrop & receptor deck caches (zero per-frame shell/receptor redraw).
        private Bitmap _vectorShellCache;
        private Bitmap _vectorReceptorCache;
        private Bitmap[] _vectorActiveKeyLabels;
        private int _vectorCacheGearW;
        private int _vectorCacheGearH;
        private int _vectorCachePlayTopLocal;
        private int _vectorCacheJudgeYLocal;
        private int _vectorCacheReceptorH;
        private int _vectorCacheReceptorTopLocal;
        private VsrgGameStyle _vectorCacheStyle;
        private int _vectorCacheKeyCount = -1;
        private int _vectorCacheCols = -1;
        private int _vectorCacheSplitCol = -1;
        private bool _vectorCacheMirror;
        private bool _vectorCacheOpaque;

        // Pre-baked HUD header bar & vector combo digits (zero per-frame DrawString on hot path).
        private Bitmap _hudHeaderCache;
        private string _hudHeaderBadgeText;
        private string _hudHeaderBpmText;
        private int _hudHeaderW;
        private int _hudHeaderH;
        private Color _hudHeaderAccent;
        private bool _hudHeaderSkinned;
        private Bitmap[] _vectorComboDigits;
        private Color _vectorComboDigitsColor;

        private struct VectorNoteKey : IEquatable<VectorNoteKey>
        {
            public readonly int PrimaryArgb;
            public readonly int HighlightArgb;
            public readonly int Width;
            public readonly int Height;

            public VectorNoteKey(int primaryArgb, int highlightArgb, int width, int height)
            {
                PrimaryArgb = primaryArgb;
                HighlightArgb = highlightArgb;
                Width = width;
                Height = height;
            }

            public bool Equals(VectorNoteKey other)
            {
                return PrimaryArgb == other.PrimaryArgb &&
                    HighlightArgb == other.HighlightArgb &&
                    Width == other.Width &&
                    Height == other.Height;
            }

            public override bool Equals(object obj)
            {
                return obj is VectorNoteKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = PrimaryArgb;
                    h = (h * 397) ^ HighlightArgb;
                    h = (h * 397) ^ Width;
                    h = (h * 397) ^ Height;
                    return h;
                }
            }
        }

        private struct VectorBeamKey : IEquatable<VectorBeamKey>
        {
            public readonly int TintArgb;
            public readonly int Width;
            public readonly int Height;
            public readonly int AlphaBucket;

            public VectorBeamKey(int tintArgb, int width, int height, int alphaBucket)
            {
                TintArgb = tintArgb;
                Width = width;
                Height = height;
                AlphaBucket = alphaBucket;
            }

            public bool Equals(VectorBeamKey other)
            {
                return TintArgb == other.TintArgb &&
                    Width == other.Width &&
                    Height == other.Height &&
                    AlphaBucket == other.AlphaBucket;
            }

            public override bool Equals(object obj)
            {
                return obj is VectorBeamKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = TintArgb;
                    h = (h * 397) ^ Width;
                    h = (h * 397) ^ Height;
                    h = (h * 397) ^ AlphaBucket;
                    return h;
                }
            }
        }

        private struct VectorBurstKey : IEquatable<VectorBurstKey>
        {
            public readonly int TintArgb;
            public readonly int ColWidth;
            public readonly int Step;

            public VectorBurstKey(int tintArgb, int colWidth, int step)
            {
                TintArgb = tintArgb;
                ColWidth = colWidth;
                Step = step;
            }

            public bool Equals(VectorBurstKey other)
            {
                return TintArgb == other.TintArgb &&
                    ColWidth == other.ColWidth &&
                    Step == other.Step;
            }

            public override bool Equals(object obj)
            {
                return obj is VectorBurstKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = TintArgb;
                    h = (h * 397) ^ ColWidth;
                    h = (h * 397) ^ Step;
                    return h;
                }
            }
        }

        private struct NineSliceStripKey : IEquatable<NineSliceStripKey>
        {
            public readonly Bitmap Source;
            public readonly int TargetWidth;

            public NineSliceStripKey(Bitmap source, int targetWidth)
            {
                Source = source;
                TargetWidth = targetWidth;
            }

            public bool Equals(NineSliceStripKey other)
            {
                return ReferenceEquals(Source, other.Source) && TargetWidth == other.TargetWidth;
            }

            public override bool Equals(object obj)
            {
                return obj is NineSliceStripKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Source) * 397) ^ TargetWidth;
                }
            }
        }

        private sealed class CachedNineSliceStrips : IDisposable
        {
            public Bitmap Top;
            public Bitmap Mid;
            public Bitmap Bottom;

            public void Dispose()
            {
                Top?.Dispose();
                Top = null;
                Mid?.Dispose();
                Mid = null;
                Bottom?.Dispose();
                Bottom = null;
            }
        }

        // Pre-baked vector notes, beams, hit bursts, measure labels, and reusable brushes/pens.
        private readonly Dictionary<VectorNoteKey, Bitmap> _vectorNoteCache = new Dictionary<VectorNoteKey, Bitmap>(64);
        private readonly Dictionary<VectorBeamKey, Bitmap> _vectorBeamCache = new Dictionary<VectorBeamKey, Bitmap>(64);
        private readonly Dictionary<VectorBurstKey, Bitmap> _vectorBurstCache = new Dictionary<VectorBurstKey, Bitmap>(64);
        private readonly Dictionary<NineSliceStripKey, CachedNineSliceStrips> _nineSliceStripCache = new Dictionary<NineSliceStripKey, CachedNineSliceStrips>(32);
        private readonly Dictionary<int, Bitmap> _measureLabelCache = new Dictionary<int, Bitmap>(128);
        private readonly Dictionary<int, SolidBrush> _solidBrushCache = new Dictionary<int, SolidBrush>(64);
        private readonly Dictionary<long, Pen> _penCache = new Dictionary<long, Pen>(64);
        private double[] _colWeightsScratch = new double[16];
        private bool[] _colAssignedScratch = new bool[16];
        private const int MaxVectorNoteCacheEntries = 64;
        private const int MaxVectorBeamCacheEntries = 96;
        private const int MaxVectorBurstCacheEntries = 96;
        private const int MaxNineSliceStripCacheEntries = 64;
        private const int MaxMeasureLabelCacheEntries = 256;
        private const int MaxBrushPenCacheEntries = 96;

        // Pre-scaled Coolbomb frame cache (avoids downscaling 425x425 frames 6x per paint).
        private Bitmap[] _coolbombCacheFrames;
        private string _coolbombCacheId;
        private int _coolbombCacheW;
        private int _coolbombCacheH;

        // Pre-scaled single-note sprite cache per column (avoids per-note resample on 240Hz playback).
        private Bitmap[] _noteSingleCache;
        private string _noteCacheId;
        private int _noteCacheCols = -1;

        // Pre-baked HUD / FX / Side / alpha-keybeam sprite cache (eliminates per-frame ColorMatrix & scaling).
        private readonly Dictionary<VsrgCachedSpriteKey, Bitmap> _hudSpriteCache =
            new Dictionary<VsrgCachedSpriteKey, Bitmap>(128);
        private int _hudSpriteCacheVpW;
        private int _hudSpriteCacheVpH;
        private object _hudCacheGearRef;
        private object _hudCacheNoteRef;
        private object _hudCacheComboRef;
        private object _hudCacheJudgeRef;
        private const int MaxHudSpriteCacheEntries = 384;

        // Cached per-renderer brushes/pens & BPM measurement (zero alloc on hot 240Hz path).
        private readonly SolidBrush _outerMeasureBrush = new SolidBrush(Color.FromArgb(165, 160, 180, 206));
        private readonly SolidBrush _skinnedHeaderBrush = new SolidBrush(Color.FromArgb(195, 10, 14, 24));
        private readonly SolidBrush _hudMetaBrush = new SolidBrush(Color.FromArgb(225, 232, 244));
        private readonly SolidBrush _comboShadowBrush = new SolidBrush(Color.FromArgb(140, 0, 0, 0));
        private readonly SolidBrush _laneCoverBrush = new SolidBrush(Color.FromArgb(242, 11, 14, 22));
        private Color _cachedAccentColor;
        private SolidBrush _cachedAccentBrush;
        private SolidBrush _cachedComboBrush;
        private Pen _cachedSkinnedSepPen;

        private int _cachedBpmDeci = int.MinValue;
        private int _cachedHiSpeedDeci = int.MinValue;
        private bool _cachedBpmCompact;
        private int _cachedBpmGearW = -1;
        private string _cachedBpmText = string.Empty;
        private float _cachedBpmMetaW;
        private readonly int[] _comboDigitScratch = new int[10];

        // Pre-composited opaque BGA + gear-underlay backdrop cache: rebuilt only when the BGA
        // video frame timestamp/version advances (30/60 Hz) instead of resampling + alpha-blending
        // the full viewport 240 times per second.
        private Bitmap _bgaBackdropComposite;
        private Bitmap _bgaCompositeSourceRef;
        private Bitmap _bgaCompositeUnderlayRef;
        private int _bgaCompositeVersion;
        private int _bgaCompositeVpW;
        private int _bgaCompositeVpH;
        private int _bgaCompositeGearX;
        private int _bgaCompositeGearY;
        private int _bgaCompositeDimAlpha;
        private bool _bgaCompositeIsSkinned;
        private SolidBrush _bgaDimBrush;
        private int _bgaDimBrushAlpha = -1;

        private static readonly string[] s_measureLabels = CreateMeasureLabels();

        private static string[] CreateMeasureLabels()
        {
            var labels = new string[1000];
            for (int i = 0; i < labels.Length; i++)
            {
                labels[i] = i.ToString("000", CultureInfo.InvariantCulture);
            }
            return labels;
        }

        private struct VsrgCachedSpriteKey : IEquatable<VsrgCachedSpriteKey>
        {
            private readonly Bitmap _source;
            private readonly int _width;
            private readonly int _height;
            private readonly int _alphaBucket;

            public VsrgCachedSpriteKey(Bitmap source, int width, int height, int alphaBucket)
            {
                _source = source;
                _width = width;
                _height = height;
                _alphaBucket = alphaBucket;
            }

            public bool Equals(VsrgCachedSpriteKey other)
            {
                return ReferenceEquals(_source, other._source) &&
                    _width == other._width &&
                    _height == other._height &&
                    _alphaBucket == other._alphaBucket;
            }

            public override bool Equals(object obj)
            {
                return obj is VsrgCachedSpriteKey && Equals((VsrgCachedSpriteKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = RuntimeHelpers.GetHashCode(_source);
                    h = (h * 397) ^ _width;
                    h = (h * 397) ^ _height;
                    h = (h * 397) ^ _alphaBucket;
                    return h;
                }
            }
        }

        private static ImageAttributes CreateTileFlipAttributes()
        {
            var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            return attrs;
        }

        public RespectVSkinBundle Skins => _skins;

        public VsrgPlayfieldProjection Projection => _projection;

        public double HiSpeed
        {
            get { return _hiSpeed; }
            set { _hiSpeed = Math.Max(MinHiSpeed, Math.Min(MaxHiSpeed, value)); }
        }

        public VsrgScrollMode ScrollMode
        {
            get { return _scrollMode; }
            set { _scrollMode = value; }
        }

        public VsrgLaneCoverMode LaneCover
        {
            get { return _laneCover; }
            set { _laneCover = value; }
        }

        public bool Mirror
        {
            get { return _mirror; }
            set { _mirror = value; }
        }

        public string StatusSummary
        {
            get
            {
                if (_projection == null)
                {
                    return "VSRG";
                }
                string scrollTag = _scrollMode == VsrgScrollMode.XModBpm ? "X-MOD" : "C-MOD";
                string skinTag = _skins.Gear != null ? "  |  " + _skins.Gear.DisplayName : string.Empty;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}  |  {1:0.0}x {2}{3}{4}",
                    _projection.Profile.DisplayName,
                    _hiSpeed,
                    scrollTag,
                    _mirror ? "  |  MIRROR" : string.Empty,
                    skinTag);
            }
        }

        public void SetProjection(VsrgPlayfieldProjection projection)
        {
            _projection = projection;
        }

        public void Paint(in GameplayPreviewRenderContext context)
        {
            Graphics g = context.Graphics;
            RectangleF vp = context.Viewport;
            if (g == null || vp.Width <= 20f || vp.Height <= 20f)
            {
                return;
            }

            if (_projection == null)
            {
                return;
            }

            int vpW = (int)Math.Ceiling(vp.Width);
            int vpH = (int)Math.Ceiling(vp.Height);
            if (_hudSpriteCacheVpW != vpW ||
                _hudSpriteCacheVpH != vpH ||
                !ReferenceEquals(_hudCacheGearRef, _skins.Gear) ||
                !ReferenceEquals(_hudCacheNoteRef, _skins.Note) ||
                !ReferenceEquals(_hudCacheComboRef, _skins.Combo) ||
                !ReferenceEquals(_hudCacheJudgeRef, _skins.Judgement))
            {
                DisposeHudSpriteCache();
                _hudSpriteCacheVpW = vpW;
                _hudSpriteCacheVpH = vpH;
                _hudCacheGearRef = _skins.Gear;
                _hudCacheNoteRef = _skins.Note;
                _hudCacheComboRef = _skins.Combo;
                _hudCacheJudgeRef = _skins.Judgement;
            }

            VsrgModeProfile profile = _projection.Profile;
            VsrgVisualPalette palette = VsrgVisualPalette.For(profile.GameStyle);

            bool hasBga = context.ShowBga && context.BgaFrame != null;

            // 1. Compute centered gear rectangle (using official Unity 2D layout when a Gear skin is active).
            RespectVGearSkin gearSkin = _skins.Gear;
            RespectVGearModeLayout gearMode = gearSkin != null
                ? gearSkin.GetModeLayout(profile.KeyCount, profile.VisualColumnCount)
                : null;
            float unityScale = 1f;
            float gearCenterX = vp.Left + vp.Width * 0.5f;
            float gearCenterY = vp.Top + vp.Height * 0.5f;
            RectangleF gear;
            float headerH;
            float playTop;
            float judgeY;
            float travelH;
            float receptorH;

            if (gearSkin != null)
            {
                float marginY = 4f;
                float availH = Math.Max(40f, vp.Height - marginY * 2f);
                float availW = Math.Max(80f, vp.Width - 12f);
                float laneWUnity = gearSkin.LaneWidth;
                float halfOuter = Math.Max(
                    laneWUnity * 0.5f + 12f,
                    Math.Max(Math.Abs(gearSkin.OuterMinX), Math.Abs(gearSkin.OuterMaxX)));
                float outerSpan = Math.Max(laneWUnity + 24f, halfOuter * 2f);
                unityScale = Math.Min(availH / 1080f, availW / outerSpan);
                float laneW = laneWUnity * unityScale;
                float gearH = 1080f * unityScale;
                gearCenterX = vp.Left + vp.Width * 0.5f;
                gearCenterY = vp.Top + marginY + availH * 0.5f;
                gear = new RectangleF(gearCenterX - laneW * 0.5f, gearCenterY - gearH * 0.5f, laneW, gearH);
                headerH = Math.Min(26f, Math.Max(18f, gear.Height * 0.042f));
                playTop = gear.Top + headerH;
                judgeY = gearCenterY - gearSkin.JudgmentY * unityScale;
                judgeY = Math.Max(playTop + 32f, Math.Min(gear.Bottom - 24f, judgeY));
                travelH = Math.Max(24f, judgeY - playTop);
                receptorH = Math.Max(14f, gear.Bottom - judgeY - 4f);
            }
            else
            {
                gear = ComputeGearRect(vp, profile);
                if (gear.Width <= 20f || gear.Height <= 40f)
                {
                    return;
                }
                headerH = Math.Min(28f, Math.Max(20f, gear.Height * 0.06f));
                playTop = gear.Top + headerH;
                judgeY = playTop + (gear.Bottom - playTop) * (float)JudgeLineRatio;
                travelH = Math.Max(24f, judgeY - playTop);
                receptorH = Math.Max(14f, gear.Bottom - judgeY - 4f);
            }

            if (gear.Width <= 20f || gear.Height <= 40f)
            {
                return;
            }

            ComputeColumnEdges(gear, profile);

            double currentTick = Math.Max(0.0, context.ExactNativeTick);
            double currentMs = _projection.TimeMap.TickToMs(currentTick);
            double currentBpm = _projection.TimeMap.BpmAtTick(currentTick);

            // Scroll mapping parameters:
            // - X-Mod (authentic Respect V / Trilogy / EZ2ON): spacing is beat-proportional;
            //   BPM changes accelerate/decelerate visual velocity in real time.
            // - C-Mod: spacing is millisecond-proportional (constant visual speed).
            double pixelsPerBeat = travelH * 0.14 * _hiSpeed;
            double pixelsPerTick = pixelsPerBeat / TempoTimeMap.NativeTicksPerBeat;
            double visibleWindowMs = 2100.0 / _hiSpeed;
            double pixelsPerMs = travelH / visibleWindowMs;

            // Gather visible notes & compute live key-beam / hit-burst intensities.
            CollectVisibleNotesAndEffects(
                profile,
                currentTick,
                currentMs,
                travelH,
                pixelsPerTick,
                pixelsPerMs);

            int combo = _projection.CountPassedNotes(currentTick);
            if (combo > 0 && combo <= _projection.Notes.Length)
            {
                double dt = currentMs - _projection.Notes[combo - 1].StartMs;
                if (dt >= 0.0 && dt < _msSinceLastHit)
                {
                    _msSinceLastHit = dt;
                }
            }

            // 3. Draw gear shell / official Gear under-note layers.
            InterpolationMode prevInterp = g.InterpolationMode;
            CompositingQuality prevComp = g.CompositingQuality;
            g.CompositingQuality = CompositingQuality.HighSpeed;
            g.InterpolationMode = InterpolationMode.Bilinear;
            try
            {
                if (gearSkin != null)
                {
                    EnsureGearLayerCaches(vp, gear, playTop, judgeY, gearSkin, gearMode, gearCenterX, gearCenterY, unityScale, profile, palette, opaqueBackdrop: !hasBga);
                    if (hasBga)
                    {
                        BlitBgaWithUnderlayComposite(g, vp, context.BgaFrame, context.BgaFrameVersion, _gearUnderlayCache, 0, 0, palette.BgaDimAlpha, isSkinned: true);
                    }
                    else
                    {
                        BlitCachedViewportBitmap(g, _gearUnderlayCache, vp, sourceCopy: _gearUnderlayOpaque);
                    }
                }
                else
                {
                    EnsureVectorGearCaches(gear, playTop, judgeY, receptorH, profile, palette, opaqueBackdrop: !hasBga);
                    if (hasBga)
                    {
                        int localGearX = (int)Math.Round(gear.Left - vp.Left);
                        int localGearY = (int)Math.Round(gear.Top - vp.Top);
                        BlitBgaWithUnderlayComposite(g, vp, context.BgaFrame, context.BgaFrameVersion, _vectorShellCache, localGearX, localGearY, palette.BgaDimAlpha, isSkinned: false);
                    }
                    else
                    {
                        BlitVectorGearShell(g, gear, sourceCopy: _vectorCacheOpaque);
                    }
                }

                GraphicsState clipState = g.Save();
                try
                {
                    g.SetClip(new RectangleF(gear.Left, playTop, gear.Width, gear.Bottom - playTop));

                    DrawGridLines(g, gear, playTop, judgeY, currentTick, currentMs, pixelsPerTick, pixelsPerMs, palette);
                    DrawSideRailGlows(g, gear, playTop, judgeY, palette);
                    if (gearSkin != null && gearMode != null)
                    {
                        DrawSkinnedKeyBeams(g, vp, gear, playTop, judgeY, profile, gearMode, gearCenterX, gearCenterY, unityScale);
                    }
                    else
                    {
                        DrawKeyBeams(g, gear, playTop, judgeY, profile);
                    }

                    if (gearSkin != null)
                    {
                        DrawSkinnedJudgmentLine(g, vp, gear, judgeY, gearSkin, gearMode, gearCenterX, gearCenterY, unityScale, palette);
                    }

                    // 4. Layered notes matching arcade depth order:
                    //    SideTracks (0) -> 8B FX LN bodies (under keys) -> Main/Side keys (1) -> 8B FX head bars (on top).
                    float baseNoteH = Math.Max(6f, Math.Min(20f, travelH * 0.028f));
                    DrawNoteLayer(g, _visibleLayer0, profile, palette, currentTick, currentMs, playTop, judgeY, pixelsPerTick, pixelsPerMs, baseNoteH, fxBodiesOnly: false, fxHeadsOnly: false);
                    DrawNoteLayer(g, _visibleLayer2, profile, palette, currentTick, currentMs, playTop, judgeY, pixelsPerTick, pixelsPerMs, baseNoteH, fxBodiesOnly: true, fxHeadsOnly: false);
                    DrawNoteLayer(g, _visibleLayer1, profile, palette, currentTick, currentMs, playTop, judgeY, pixelsPerTick, pixelsPerMs, baseNoteH, fxBodiesOnly: false, fxHeadsOnly: false);
                    DrawNoteLayer(g, _visibleLayer2, profile, palette, currentTick, currentMs, playTop, judgeY, pixelsPerTick, pixelsPerMs, baseNoteH, fxBodiesOnly: false, fxHeadsOnly: true);

                    if (gearSkin == null)
                    {
                        // 5. Vector judgment line and receptor bar.
                        DrawReceptorsAndJudgeLine(g, gear, judgeY, receptorH, profile, palette);
                    }

                    // 6. Optional SUDDEN+ / HIDDEN+ lane cover curtain.
                    DrawLaneCover(g, gear, playTop, judgeY, palette);
                }
                finally
                {
                    g.Restore(clipState);
                }

                // 6b. Official Gear foreground chrome, side pillars, and lit key buttons.
                if (gearSkin != null)
                {
                    DrawSkinnedGearOverlay(g, vp, gearSkin, gearMode, gearCenterX, gearCenterY, unityScale, profile);
                }

                // 6b-2. Measure labels in the outer-left margin (outside the lane deck so they never collide with COMBO).
                DrawOuterMeasureLabels(g, vp, gear, playTop, judgeY, currentTick, currentMs, pixelsPerTick, pixelsPerMs);

                // 6c. Hit bursts (Coolbomb animation or vector burst) over the judgment line & gear deck.
                DrawHitBursts(g, judgeY, profile, currentMs);

                // 7. Outer chrome border + compact arcade HUD header, combo & judgement readout.
                DrawGearFrameAndHud(g, gear, headerH, playTop, judgeY, profile, palette, combo, currentBpm, gearSkin != null);
            }
            finally
            {
                g.InterpolationMode = prevInterp;
                g.CompositingQuality = prevComp;
            }
        }

        private RectangleF ComputeGearRect(RectangleF vp, VsrgModeProfile profile)
        {
            float marginY = 4f;
            float gearH = Math.Max(40f, vp.Height - marginY * 2f);
            float colWidthTarget = Math.Max(22f, Math.Min(54f, gearH * 0.088f));
            float desiredW = (float)(TotalWeight(profile) * colWidthTarget);
            float maxW = Math.Max(80f, vp.Width - 16f);
            float gearW = Math.Min(maxW, Math.Max(Math.Min(maxW, 180f), desiredW));
            float left = vp.Left + (vp.Width - gearW) * 0.5f;
            return new RectangleF(left, vp.Top + marginY, gearW, gearH);
        }

        private void ComputeColumnEdges(RectangleF gear, VsrgModeProfile profile)
        {
            int cols = profile.VisualColumnCount;
            if (_colLeft.Length < cols + 1)
            {
                _colLeft = new float[cols + 1];
            }

            if (_colWeightsScratch.Length < cols)
            {
                _colWeightsScratch = new double[cols];
            }
            double[] weights = _colWeightsScratch;
            for (int c = 0; c < cols; c++) weights[c] = 1.0;

            for (int i = 0; i < profile.Lanes.Count; i++)
            {
                VsrgLaneSpec lane = profile.Lanes[i];
                if (!lane.IsOverlay && lane.ColumnSpan == 1 && lane.ColumnStart >= 0 && lane.ColumnStart < cols)
                {
                    int displayCol = MapDisplayColumn(lane.ColumnStart, 1, cols);
                    weights[displayCol] = lane.WidthWeight;
                }
            }

            double total = 0.0;
            for (int c = 0; c < cols; c++) total += weights[c];
            if (total <= 0.0) total = cols;

            float x = gear.Left;
            for (int c = 0; c < cols; c++)
            {
                _colLeft[c] = x;
                x += (float)(gear.Width * (weights[c] / total));
            }
            _colLeft[cols] = gear.Right;
        }

        private double TotalWeight(VsrgModeProfile profile)
        {
            int cols = profile.VisualColumnCount;
            double total = 0.0;
            if (_colAssignedScratch.Length < cols)
            {
                _colAssignedScratch = new bool[cols];
            }
            bool[] assigned = _colAssignedScratch;
            Array.Clear(assigned, 0, cols);
            for (int i = 0; i < profile.Lanes.Count; i++)
            {
                VsrgLaneSpec lane = profile.Lanes[i];
                if (!lane.IsOverlay && lane.ColumnSpan == 1 && lane.ColumnStart >= 0 && lane.ColumnStart < cols)
                {
                    total += lane.WidthWeight;
                    assigned[lane.ColumnStart] = true;
                }
            }
            for (int c = 0; c < cols; c++)
            {
                if (!assigned[c]) total += 1.0;
            }
            return total;
        }

        private int MapDisplayColumn(int colStart, int colSpan, int totalCols)
        {
            if (!_mirror)
            {
                return Math.Max(0, Math.Min(totalCols - colSpan, colStart));
            }
            return Math.Max(0, Math.Min(totalCols - colSpan, totalCols - colStart - colSpan));
        }

        private void CollectVisibleNotesAndEffects(
            VsrgModeProfile profile,
            double currentTick,
            double currentMs,
            float travelH,
            double pixelsPerTick,
            double pixelsPerMs)
        {
            _visibleLayer0.Clear();
            _visibleLayer1.Clear();
            _visibleLayer2.Clear();

            int cols = profile.VisualColumnCount;
            if (_colBeamStrength.Length < cols)
            {
                _colBeamStrength = new double[cols];
                _colBurstStrength = new double[cols];
                _colBurstAgeMs = new double[cols];
                _colBurstHolding = new bool[cols];
                _colBeamColor = new Color[cols];
            }
            for (int c = 0; c < cols; c++)
            {
                _colBeamStrength[c] = 0.0;
                _colBurstStrength[c] = 0.0;
                _colBurstAgeMs[c] = -1.0;
                _colBurstHolding[c] = false;
                _colBeamColor[c] = Color.Transparent;
            }
            _leftSideGlow = 0.0;
            _rightSideGlow = 0.0;
            _msSinceLastHit = double.MaxValue;

            double coolbombWindowMs = _skins.Coolbomb != null ? _skins.Coolbomb.DurationMs : HitBurstDecayMs;
            double effectDecayMs = Math.Max(HitBeamDecayMs, coolbombWindowMs);

            VsrgProjectedNote[] notes = _projection.Notes;
            if (notes.Length == 0)
            {
                return;
            }

            VsrgVisualPalette palette = VsrgVisualPalette.For(profile.GameStyle);

            int startIdx;
            double maxVisibleTick;
            double maxVisibleMs;
            if (_scrollMode == VsrgScrollMode.XModBpm)
            {
                double visibleTicksAhead = (travelH / Math.Max(1e-6, pixelsPerTick)) + 48.0;
                double pastMarginTicks = (effectDecayMs / 250.0) * 48.0 + 96.0;
                double minStartTick = currentTick - _projection.MaxDurationTicks - pastMarginTicks;
                maxVisibleTick = currentTick + visibleTicksAhead;
                maxVisibleMs = double.MaxValue;
                startIdx = _projection.LowerBoundByTick(minStartTick);
            }
            else
            {
                double visibleMsAhead = (travelH / Math.Max(1e-6, pixelsPerMs)) + 160.0;
                double minStartMs = currentMs - _projection.MaxDurationMs - effectDecayMs - 60.0;
                maxVisibleMs = currentMs + visibleMsAhead;
                maxVisibleTick = double.MaxValue;
                startIdx = _projection.LowerBoundByMs(minStartMs);
            }

            for (int i = startIdx; i < notes.Length; i++)
            {
                VsrgProjectedNote note = notes[i];
                if (_scrollMode == VsrgScrollMode.XModBpm)
                {
                    if (note.StartTick > maxVisibleTick) break;
                }
                else
                {
                    if (note.StartMs > maxVisibleMs) break;
                }

                bool stillOnField = note.IsLongNote
                    ? (note.EndTick >= currentTick - 2.0)
                    : (note.StartTick >= currentTick - 1.0);

                if (stillOnField)
                {
                    if (note.RenderLayer == 0) _visibleLayer0.Add(i);
                    else if (note.RenderLayer == 2) _visibleLayer2.Add(i);
                    else _visibleLayer1.Add(i);
                }

                // Key beam & hit burst activation when note is passing or just passed the judge line.
                double msSinceStart = currentMs - note.StartMs;
                if (msSinceStart < -8.0)
                {
                    continue;
                }

                bool isHolding = note.IsLongNote && currentMs >= note.StartMs && currentMs <= note.EndMs;
                double msSinceEnd = note.IsLongNote ? (currentMs - note.EndMs) : msSinceStart;
                if (isHolding)
                {
                    _msSinceLastHit = 0.0;
                }
                else if (msSinceStart >= 0.0 && msSinceStart < _msSinceLastHit)
                {
                    _msSinceLastHit = msSinceStart;
                }

                if (!isHolding && msSinceEnd > effectDecayMs && msSinceStart > coolbombWindowMs)
                {
                    continue;
                }

                VsrgLaneSpec lane = profile.Lanes[note.LaneIndex];
                double beam = isHolding
                    ? 0.92
                    : Math.Max(0.0, 1.0 - (Math.Max(0.0, msSinceEnd) / HitBeamDecayMs));
                double burst = isHolding
                    ? (0.72 + 0.25 * Math.Sin(currentMs * 0.045))
                    : (msSinceStart >= 0.0 && msSinceStart <= HitBurstDecayMs
                        ? 1.0 - (msSinceStart / HitBurstDecayMs)
                        : 0.0);

                if (lane.Role == VsrgLaneRole.SideTrack)
                {
                    int displayStart = MapDisplayColumn(lane.ColumnStart, lane.ColumnSpan, cols);
                    if (displayStart == 0) _leftSideGlow = Math.Max(_leftSideGlow, beam);
                    else _rightSideGlow = Math.Max(_rightSideGlow, beam);
                }
                else
                {
                    int displayStart = MapDisplayColumn(lane.ColumnStart, lane.ColumnSpan, cols);
                    Color noteColor = palette.PrimaryColor(lane.ColorSlot);
                    for (int c = displayStart; c < displayStart + lane.ColumnSpan && c < cols; c++)
                    {
                        if (beam > _colBeamStrength[c])
                        {
                            _colBeamStrength[c] = beam;
                            _colBeamColor[c] = noteColor;
                        }
                        if (burst > _colBurstStrength[c])
                        {
                            _colBurstStrength[c] = burst;
                        }
                        if (isHolding)
                        {
                            _colBurstHolding[c] = true;
                        }
                        else if (msSinceStart >= 0.0 && msSinceStart <= coolbombWindowMs)
                        {
                            if (_colBurstAgeMs[c] < 0.0 || msSinceStart < _colBurstAgeMs[c])
                            {
                                _colBurstAgeMs[c] = msSinceStart;
                            }
                        }
                    }
                }
            }
        }

        private float YForPosition(
            double noteTick,
            double noteMs,
            double currentTick,
            double currentMs,
            float judgeY,
            double pixelsPerTick,
            double pixelsPerMs)
        {
            if (_scrollMode == VsrgScrollMode.XModBpm)
            {
                return (float)(judgeY - ((noteTick - currentTick) * pixelsPerTick));
            }
            return (float)(judgeY - ((noteMs - currentMs) * pixelsPerMs));
        }

        private void EnsureVectorGearCaches(
            RectangleF gear,
            float playTop,
            float judgeY,
            float receptorH,
            VsrgModeProfile profile,
            VsrgVisualPalette palette,
            bool opaqueBackdrop)
        {
            int gearW = Math.Max(1, (int)Math.Ceiling(gear.Width));
            int gearH = Math.Max(1, (int)Math.Ceiling(gear.Height));
            int playTopLocal = (int)Math.Round(playTop - gear.Top);
            int judgeYLocal = (int)Math.Round(judgeY - gear.Top);
            int receptorHInt = Math.Max(1, (int)Math.Round(receptorH));
            int cols = profile.VisualColumnCount;

            if (_vectorShellCache != null &&
                _vectorReceptorCache != null &&
                _vectorCacheGearW == gearW &&
                _vectorCacheGearH == gearH &&
                _vectorCachePlayTopLocal == playTopLocal &&
                _vectorCacheJudgeYLocal == judgeYLocal &&
                _vectorCacheReceptorH == receptorHInt &&
                _vectorCacheStyle == profile.GameStyle &&
                _vectorCacheKeyCount == profile.KeyCount &&
                _vectorCacheCols == cols &&
                _vectorCacheSplitCol == profile.SplitAfterColumn &&
                _vectorCacheMirror == _mirror &&
                _vectorCacheOpaque == opaqueBackdrop)
            {
                return;
            }

            DisposeVectorGearShellCaches();
            _vectorCacheGearW = gearW;
            _vectorCacheGearH = gearH;
            _vectorCachePlayTopLocal = playTopLocal;
            _vectorCacheJudgeYLocal = judgeYLocal;
            _vectorCacheReceptorH = receptorHInt;
            _vectorCacheStyle = profile.GameStyle;
            _vectorCacheKeyCount = profile.KeyCount;
            _vectorCacheCols = cols;
            _vectorCacheSplitCol = profile.SplitAfterColumn;
            _vectorCacheMirror = _mirror;
            _vectorCacheOpaque = opaqueBackdrop;

            // 1. Static vector gear shell (background + lane tints + dividers).
            _vectorShellCache = new Bitmap(gearW, gearH, PixelFormat.Format32bppPArgb);
            using (Graphics sg = Graphics.FromImage(_vectorShellCache))
            {
                sg.SmoothingMode = SmoothingMode.None;
                sg.Clear(opaqueBackdrop ? DJMaxEditor.UI.StudioDesignSystem.Void : Color.Transparent);
                sg.FillRectangle(palette.GearBackgroundBrush, 0f, 0f, gear.Width, gear.Height);

                for (int c = 0; c < cols; c++)
                {
                    float x0 = _colLeft[c] - gear.Left;
                    float w = _colLeft[c + 1] - _colLeft[c];
                    VsrgLaneSpec colLane = FindPrimaryLaneAtDisplayColumn(profile, c);
                    if (colLane != null && colLane.Role == VsrgLaneRole.SideKey)
                    {
                        sg.FillRectangle(palette.SideKeyLaneTintBrush, x0, playTopLocal, w, judgeYLocal - playTopLocal);
                    }
                    else if (colLane != null && colLane.Role == VsrgLaneRole.CenterKey)
                    {
                        sg.FillRectangle(palette.CenterLaneTintBrush, x0, playTopLocal, w, judgeYLocal - playTopLocal);
                    }
                    else if ((c & 1) == 1)
                    {
                        sg.FillRectangle(palette.LaneAlternateTintBrush, x0, playTopLocal, w, judgeYLocal - playTopLocal);
                    }
                }

                for (int c = 1; c < cols; c++)
                {
                    float x = _colLeft[c] - gear.Left;
                    Pen p = (profile.SplitAfterColumn == c) ? palette.CenterSplitDividerPen : palette.LaneDividerPen;
                    sg.DrawLine(p, x, playTopLocal, x, gear.Height);
                }
            }

            // 2. Static receptor deck + inactive key caps + 3-layer judgment line glow.
            int recTopLocal = Math.Max(0, judgeYLocal - 5);
            int recH = Math.Max(1, gearH - recTopLocal);
            _vectorCacheReceptorTopLocal = recTopLocal;
            float localJudgeY = (judgeY - gear.Top) - recTopLocal;

            _vectorReceptorCache = new Bitmap(gearW, recH, PixelFormat.Format32bppPArgb);
            _vectorActiveKeyLabels = new Bitmap[cols];
            using (Graphics rg = Graphics.FromImage(_vectorReceptorCache))
            {
                rg.SmoothingMode = SmoothingMode.None;
                rg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                rg.Clear(Color.Transparent);

                using (var deckBrush = new SolidBrush(palette.ReceptorDeck))
                {
                    rg.FillRectangle(deckBrush, 0f, localJudgeY, gear.Width, recH - localJudgeY);
                }

                float capTop = localJudgeY + 3f;
                float capH = Math.Max(10f, Math.Min(32f, receptorH - 3f));
                for (int c = 0; c < cols; c++)
                {
                    float x0 = (_colLeft[c] - gear.Left) + 2f;
                    float w = Math.Max(4f, (_colLeft[c + 1] - _colLeft[c]) - 4f);
                    VsrgLaneSpec lane = FindPrimaryLaneAtDisplayColumn(profile, c);
                    Color baseCol = lane != null ? palette.PrimaryColor(lane.ColorSlot) : Color.White;

                    using (var capBrush = new SolidBrush(Color.FromArgb(45, baseCol)))
                    using (var borderPen = new Pen(Color.FromArgb(120, baseCol), 1.2f))
                    {
                        rg.FillRectangle(capBrush, x0, capTop, w, capH);
                        rg.DrawRectangle(borderPen, x0, capTop, w, capH);
                    }

                    if (lane != null && capH >= 14f && w >= 16f && !string.IsNullOrEmpty(lane.Label))
                    {
                        using (var txtBrush = new SolidBrush(Color.FromArgb(170, 235, 242, 252)))
                        {
                            rg.DrawString(lane.Label, _keyLabelFont, txtBrush, new RectangleF(x0, capTop, w, capH), _centerFormat);
                        }

                        // Pre-bake active bright key label sprite so lit keys need zero DrawString.
                        int lw = Math.Max(8, (int)Math.Ceiling(w));
                        int lh = Math.Max(12, (int)Math.Ceiling(capH));
                        var lblBmp = new Bitmap(lw, lh, PixelFormat.Format32bppPArgb);
                        using (Graphics lg = Graphics.FromImage(lblBmp))
                        using (var brightBrush = new SolidBrush(Color.FromArgb(255, 235, 242, 252)))
                        {
                            lg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                            lg.Clear(Color.Transparent);
                            lg.DrawString(lane.Label, _keyLabelFont, brightBrush, new RectangleF(0, 0, lw, lh), _centerFormat);
                        }
                        _vectorActiveKeyLabels[c] = lblBmp;
                    }
                }

                using (var haloPen = new Pen(Color.FromArgb(85, palette.JudgeLineColor), 6f))
                using (var linePen = new Pen(palette.JudgeLineColor, 2.2f))
                using (var corePen = new Pen(Color.FromArgb(225, 255, 255, 255), 1f))
                {
                    rg.DrawLine(haloPen, 0f, localJudgeY, gear.Width, localJudgeY);
                    rg.DrawLine(linePen, 0f, localJudgeY, gear.Width, localJudgeY);
                    rg.DrawLine(corePen, 0f, localJudgeY, gear.Width, localJudgeY);
                }
            }
        }

        private void BlitVectorGearShell(Graphics g, RectangleF gear, bool sourceCopy)
        {
            if (_vectorShellCache == null) return;
            InterpolationMode prev = g.InterpolationMode;
            CompositingMode prevComp = g.CompositingMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            if (sourceCopy)
            {
                g.CompositingMode = CompositingMode.SourceCopy;
            }
            g.DrawImageUnscaled(_vectorShellCache, (int)Math.Round(gear.Left), (int)Math.Round(gear.Top));
            g.CompositingMode = prevComp;
            g.InterpolationMode = prev;
        }

        private SolidBrush GetCachedSolidBrush(Color color)
        {
            int key = color.ToArgb();
            SolidBrush br;
            if (_solidBrushCache.TryGetValue(key, out br)) return br;
            if (_solidBrushCache.Count >= MaxBrushPenCacheEntries)
            {
                foreach (SolidBrush b in _solidBrushCache.Values) b.Dispose();
                _solidBrushCache.Clear();
            }
            br = new SolidBrush(color);
            _solidBrushCache[key] = br;
            return br;
        }

        private Pen GetCachedPen(Color color, float width)
        {
            int widthDeci = Math.Max(1, (int)Math.Round(width * 10f));
            long key = ((long)(uint)color.ToArgb() << 16) | (uint)(widthDeci & 0xFFFF);
            Pen p;
            if (_penCache.TryGetValue(key, out p)) return p;
            if (_penCache.Count >= MaxBrushPenCacheEntries)
            {
                foreach (Pen pen in _penCache.Values) pen.Dispose();
                _penCache.Clear();
            }
            p = new Pen(color, width);
            _penCache[key] = p;
            return p;
        }

        private Bitmap GetOrBakeVectorNoteHead(Color primary, Color highlight, int w, int h)
        {
            var key = new VectorNoteKey(primary.ToArgb(), highlight.ToArgb(), w, h);
            Bitmap cached;
            if (_vectorNoteCache.TryGetValue(key, out cached))
            {
                return cached;
            }
            if (_vectorNoteCache.Count >= MaxVectorNoteCacheEntries)
            {
                foreach (Bitmap b in _vectorNoteCache.Values) b.Dispose();
                _vectorNoteCache.Clear();
            }
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics ng = Graphics.FromImage(bmp))
            {
                ng.SmoothingMode = SmoothingMode.None;
                ng.Clear(Color.Transparent);
                var rect = new RectangleF(0f, 0f, w, h);
                using (var fill = new LinearGradientBrush(rect, highlight, primary, LinearGradientMode.Vertical))
                using (var topPen = new Pen(Color.FromArgb(235, 255, 255, 255), 1.2f))
                using (var borderPen = new Pen(Color.FromArgb(190, 12, 16, 26), 1f))
                {
                    ng.FillRectangle(fill, rect);
                    ng.DrawLine(topPen, 1f, 1f, Math.Max(1f, w - 1f), 1f);
                    ng.DrawRectangle(borderPen, 0f, 0f, Math.Max(1f, w - 1f), Math.Max(1f, h - 1f));
                }
            }
            _vectorNoteCache[key] = bmp;
            return bmp;
        }

        private Bitmap GetOrBakeVectorBeam(Color tint, int w, int h, int alphaBucket)
        {
            var key = new VectorBeamKey(tint.ToArgb(), w, h, alphaBucket);
            Bitmap cached;
            if (_vectorBeamCache.TryGetValue(key, out cached))
            {
                return cached;
            }
            if (_vectorBeamCache.Count >= MaxVectorBeamCacheEntries)
            {
                foreach (Bitmap b in _vectorBeamCache.Values) b.Dispose();
                _vectorBeamCache.Clear();
            }
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics bg = Graphics.FromImage(bmp))
            {
                bg.SmoothingMode = SmoothingMode.None;
                bg.Clear(Color.Transparent);
                var rect = new RectangleF(0f, 0f, w, h);
                int maxAlpha = Math.Max(1, Math.Min(255, (int)Math.Round(115.0 * (alphaBucket / 100.0))));
                using (var br = new LinearGradientBrush(rect, Color.FromArgb(0, tint), Color.FromArgb(maxAlpha, tint), LinearGradientMode.Vertical))
                {
                    bg.FillRectangle(br, rect);
                }
            }
            _vectorBeamCache[key] = bmp;
            return bmp;
        }

        private Bitmap GetOrBakeVectorBurst(Color tint, int colW, int step)
        {
            var key = new VectorBurstKey(tint.ToArgb(), colW, step);
            Bitmap cached;
            if (_vectorBurstCache.TryGetValue(key, out cached))
            {
                return cached;
            }
            if (_vectorBurstCache.Count >= MaxVectorBurstCacheEntries)
            {
                foreach (Bitmap b in _vectorBurstCache.Values) b.Dispose();
                _vectorBurstCache.Clear();
            }
            double burst = step / 8.0;
            float r = (float)(colW * (0.35 + 0.35 * (1.0 - burst)));
            int bw = Math.Max(8, (int)Math.Ceiling(r * 2f) + 6);
            int bh = Math.Max(8, (int)Math.Ceiling(r * 1.3f) + 6);
            float cx = bw * 0.5f;
            float cy = bh * 0.5f;
            var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
            using (Graphics eg = Graphics.FromImage(bmp))
            using (var glowBrush = new SolidBrush(Color.FromArgb((int)(140 * burst), tint)))
            using (var ringPen = new Pen(Color.FromArgb((int)(235 * burst), 255, 255, 255), 1.8f))
            {
                eg.SmoothingMode = SmoothingMode.AntiAlias;
                eg.Clear(Color.Transparent);
                eg.FillEllipse(glowBrush, cx - r, cy - r * 0.65f, r * 2f, r * 1.3f);
                eg.DrawEllipse(ringPen, cx - r * 0.85f, cy - r * 0.52f, r * 1.7f, r * 1.04f);
            }
            _vectorBurstCache[key] = bmp;
            return bmp;
        }

        private Bitmap GetOrBakeMeasureLabel(int measureIndex, string label)
        {
            Bitmap cached;
            if (_measureLabelCache.TryGetValue(measureIndex, out cached))
            {
                return cached;
            }
            if (_measureLabelCache.Count >= MaxMeasureLabelCacheEntries)
            {
                foreach (Bitmap b in _measureLabelCache.Values) b.Dispose();
                _measureLabelCache.Clear();
            }
            const int w = 34;
            const int h = 14;
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics lg = Graphics.FromImage(bmp))
            {
                lg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                lg.Clear(Color.Transparent);
                lg.DrawString(label, _measureFont, _outerMeasureBrush, new RectangleF(0f, 0f, w, h), _rightFormat);
            }
            _measureLabelCache[measureIndex] = bmp;
            return bmp;
        }

        private Bitmap EnsureHudHeaderCache(
            int width,
            int height,
            string badgeText,
            string bpmText,
            float metaW,
            Color accent,
            bool hasSkinnedGear,
            VsrgVisualPalette palette)
        {
            if (_hudHeaderCache != null &&
                _hudHeaderW == width &&
                _hudHeaderH == height &&
                _hudHeaderAccent == accent &&
                _hudHeaderSkinned == hasSkinnedGear &&
                string.Equals(_hudHeaderBadgeText, badgeText, StringComparison.Ordinal) &&
                string.Equals(_hudHeaderBpmText, bpmText, StringComparison.Ordinal))
            {
                return _hudHeaderCache;
            }

            if (_hudHeaderCache != null) { _hudHeaderCache.Dispose(); _hudHeaderCache = null; }
            _hudHeaderW = width;
            _hudHeaderH = height;
            _hudHeaderAccent = accent;
            _hudHeaderSkinned = hasSkinnedGear;
            _hudHeaderBadgeText = badgeText;
            _hudHeaderBpmText = bpmText;

            _hudHeaderCache = new Bitmap(width, height + 1, PixelFormat.Format32bppPArgb);
            using (Graphics hg = Graphics.FromImage(_hudHeaderCache))
            {
                hg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                hg.Clear(Color.Transparent);
                hg.FillRectangle(hasSkinnedGear ? _skinnedHeaderBrush : palette.HeaderFillBrush, 0f, 0f, width, height);
                hg.DrawLine(hasSkinnedGear ? _cachedSkinnedSepPen : palette.GearFrameAccentPen12, 0f, height, width, height);

                float badgeW = Math.Max(24f, width - metaW - 10f);
                hg.DrawString(badgeText, _hudBadgeFont, _cachedAccentBrush, new RectangleF(6f, 0f, badgeW, height), _nearFormat);
                hg.DrawString(bpmText, _hudMetaFont, _hudMetaBrush, new RectangleF(width - metaW - 4f, 0f, metaW, height), _rightFormat);
            }
            return _hudHeaderCache;
        }

        private void DrawVectorCombo(Graphics g, RectangleF gear, float comboY, int combo, Color accent)
        {
            if (_vectorComboDigits == null || _vectorComboDigitsColor != accent)
            {
                DisposeVectorComboDigits();
                _vectorComboDigitsColor = accent;
                _vectorComboDigits = new Bitmap[10];
                for (int d = 0; d < 10; d++)
                {
                    string s = d.ToString(CultureInfo.InvariantCulture);
                    SizeF sz;
                    using (var measureBmp = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
                    using (Graphics mg = Graphics.FromImage(measureBmp))
                    {
                        sz = mg.MeasureString(s, _comboFont, 64, StringFormat.GenericTypographic);
                    }
                    int dw = Math.Max(10, (int)Math.Ceiling(sz.Width) + 3);
                    int dh = Math.Max(20, (int)Math.Ceiling(sz.Height) + 2);
                    var digitBmp = new Bitmap(dw, dh, PixelFormat.Format32bppPArgb);
                    using (Graphics dg = Graphics.FromImage(digitBmp))
                    {
                        dg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        dg.Clear(Color.Transparent);
                        dg.DrawString(s, _comboFont, _comboShadowBrush, 2f, 2f, StringFormat.GenericTypographic);
                        dg.DrawString(s, _comboFont, _cachedComboBrush, 1f, 1f, StringFormat.GenericTypographic);
                    }
                    _vectorComboDigits[d] = digitBmp;
                }
            }

            int remaining = combo;
            int count = 0;
            while (remaining > 0 && count < _comboDigitScratch.Length)
            {
                _comboDigitScratch[count++] = remaining % 10;
                remaining /= 10;
            }
            if (count == 0) return;

            int totalW = 0;
            int maxH = 0;
            for (int i = count - 1; i >= 0; i--)
            {
                Bitmap db = _vectorComboDigits[_comboDigitScratch[i]];
                totalW += db.Width - 1;
                if (db.Height > maxH) maxH = db.Height;
            }
            int x = (int)Math.Round(gear.Left + (gear.Width - totalW) * 0.5f);
            int y = (int)Math.Round(comboY + (28f - maxH) * 0.5f);
            InterpolationMode prev = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            for (int i = count - 1; i >= 0; i--)
            {
                Bitmap db = _vectorComboDigits[_comboDigitScratch[i]];
                g.DrawImageUnscaled(db, x, y);
                x += db.Width - 1;
            }
            g.InterpolationMode = prev;
        }

        private static CachedSpriteRect[] ExtractNonEmptyOverlayStrips(
            Bitmap overlay,
            RectangleF localGear,
            float localPlayTop,
            float localJudgeY)
        {
            if (overlay == null || overlay.Width <= 0 || overlay.Height <= 0) return null;
            int w = overlay.Width;
            int h = overlay.Height;
            BitmapData data = overlay.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            int rawStride = data.Stride;
            int stride = Math.Abs(rawStride);
            byte[] pixels = new byte[stride * h];
            try
            {
                if (rawStride >= 0)
                {
                    Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                }
                else
                {
                    long scan0 = data.Scan0.ToInt64();
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(new IntPtr(scan0 + (long)y * rawStride), pixels, y * stride, stride);
                    }
                }
            }
            finally
            {
                overlay.UnlockBits(data);
            }

            // Compute hole bounds inside the note lane deck where OverNoteLayers are normally empty.
            int holeLeft = Math.Max(0, Math.Min(w, (int)Math.Ceiling(localGear.Left) + 4));
            int holeRight = Math.Max(holeLeft, Math.Min(w, (int)Math.Floor(localGear.Right) - 4));
            int holeTop = Math.Max(0, Math.Min(h, (int)Math.Ceiling(localPlayTop) + 4));
            int holeBottom = Math.Max(holeTop, Math.Min(h, (int)Math.Floor(localJudgeY) - 8));

            bool holeIsEmpty = (holeRight - holeLeft) > 32 && (holeBottom - holeTop) > 64;
            if (holeIsEmpty)
            {
                for (int y = holeTop; y < holeBottom && holeIsEmpty; y++)
                {
                    int row = y * stride;
                    for (int x = holeLeft; x < holeRight; x++)
                    {
                        if (pixels[row + x * 4 + 3] != 0)
                        {
                            holeIsEmpty = false;
                            break;
                        }
                    }
                }
            }

            var strips = new List<CachedSpriteRect>(4);
            if (holeIsEmpty)
            {
                // Partition into 4 non-overlapping perimeter regions: top, bottom, left, right.
                AddTightCroppedStrip(overlay, pixels, stride, 0, 0, w, holeTop, strips);
                AddTightCroppedStrip(overlay, pixels, stride, 0, holeBottom, w, h, strips);
                AddTightCroppedStrip(overlay, pixels, stride, 0, holeTop, holeLeft, holeBottom, strips);
                AddTightCroppedStrip(overlay, pixels, stride, holeRight, holeTop, w, holeBottom, strips);
            }
            else
            {
                AddTightCroppedStrip(overlay, pixels, stride, 0, 0, w, h, strips);
            }
            return strips.ToArray();
        }

        private static void AddTightCroppedStrip(
            Bitmap source,
            byte[] pixels,
            int stride,
            int rx0,
            int ry0,
            int rx1,
            int ry1,
            List<CachedSpriteRect> output)
        {
            if (rx1 <= rx0 || ry1 <= ry0) return;
            int minX = rx1, minY = ry1, maxX = rx0 - 1, maxY = ry0 - 1;
            for (int y = ry0; y < ry1; y++)
            {
                int row = y * stride;
                for (int x = rx0; x < rx1; x++)
                {
                    if (pixels[row + x * 4 + 3] != 0)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            if (maxX < minX || maxY < minY) return;
            int cw = maxX - minX + 1;
            int ch = maxY - minY + 1;
            var crop = new Bitmap(cw, ch, PixelFormat.Format32bppPArgb);
            using (Graphics cg = Graphics.FromImage(crop))
            {
                cg.CompositingMode = CompositingMode.SourceCopy;
                cg.DrawImage(source, new Rectangle(0, 0, cw, ch), minX, minY, cw, ch, GraphicsUnit.Pixel);
            }
            output.Add(new CachedSpriteRect { Bitmap = crop, LocalX = minX, LocalY = minY });
        }

        private void DisposeVectorGearShellCaches()
        {
            if (_vectorShellCache != null) { _vectorShellCache.Dispose(); _vectorShellCache = null; }
            if (_vectorReceptorCache != null) { _vectorReceptorCache.Dispose(); _vectorReceptorCache = null; }
            if (_vectorActiveKeyLabels != null)
            {
                for (int i = 0; i < _vectorActiveKeyLabels.Length; i++)
                {
                    if (_vectorActiveKeyLabels[i] != null) _vectorActiveKeyLabels[i].Dispose();
                }
                _vectorActiveKeyLabels = null;
            }
        }

        private void DisposeVectorComboDigits()
        {
            if (_vectorComboDigits != null)
            {
                for (int i = 0; i < _vectorComboDigits.Length; i++)
                {
                    if (_vectorComboDigits[i] != null) _vectorComboDigits[i].Dispose();
                }
                _vectorComboDigits = null;
            }
        }

        private void DisposeVectorCaches()
        {
            DisposeVectorGearShellCaches();
            DisposeVectorComboDigits();
            if (_hudHeaderCache != null) { _hudHeaderCache.Dispose(); _hudHeaderCache = null; }
            foreach (Bitmap b in _vectorNoteCache.Values) b.Dispose();
            _vectorNoteCache.Clear();
            foreach (Bitmap b in _vectorBeamCache.Values) b.Dispose();
            _vectorBeamCache.Clear();
            foreach (Bitmap b in _vectorBurstCache.Values) b.Dispose();
            _vectorBurstCache.Clear();
            foreach (CachedNineSliceStrips s in _nineSliceStripCache.Values) s.Dispose();
            _nineSliceStripCache.Clear();
            foreach (Bitmap b in _measureLabelCache.Values) b.Dispose();
            _measureLabelCache.Clear();
            foreach (SolidBrush br in _solidBrushCache.Values) br.Dispose();
            _solidBrushCache.Clear();
            foreach (Pen p in _penCache.Values) p.Dispose();
            _penCache.Clear();
        }

        private static int FindFirstMeasureIndex(double[] measures, double minNextTick)
        {
            int lo = 0;
            int hi = measures.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (measures[mid + 1] < minNextTick)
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

        private void DrawGridLines(
            Graphics g,
            RectangleF gear,
            float playTop,
            float judgeY,
            double currentTick,
            double currentMs,
            double pixelsPerTick,
            double pixelsPerMs,
            VsrgVisualPalette palette)
        {
            double[] measures = _projection.MeasureStartTicks;
            if (measures == null || measures.Length == 0)
            {
                return;
            }

            Pen measurePen = palette.MeasureLinePen;
            Pen beatPen = palette.BeatLinePen;
            int startM = FindFirstMeasureIndex(measures, currentTick - 48.0);
            for (int m = startM; m < measures.Length; m++)
            {
                double mTick = measures[m];
                double nextMTick = (m + 1 < measures.Length)
                    ? measures[m + 1]
                    : mTick + _projection.TimeMap.NativeTicksPerMeasure;

                if (nextMTick < currentTick - 48.0) continue;

                double mMs = _projection.TimeMap.TickToMs(mTick);
                float y = YForPosition(mTick, mMs, currentTick, currentMs, judgeY, pixelsPerTick, pixelsPerMs);
                if (y < playTop - 16f)
                {
                    break;
                }

                if (y >= playTop && y <= judgeY)
                {
                    g.DrawLine(measurePen, gear.Left, y, gear.Right, y);
                }

                // Draw quarter-note beat subdivisions between measure lines when zoom is spacious enough.
                double span = nextMTick - mTick;
                for (double bTick = mTick + TempoTimeMap.NativeTicksPerBeat; bTick < nextMTick - 1.0; bTick += TempoTimeMap.NativeTicksPerBeat)
                {
                    double bMs = _projection.TimeMap.TickToMs(bTick);
                    float by = YForPosition(bTick, bMs, currentTick, currentMs, judgeY, pixelsPerTick, pixelsPerMs);
                    if (by < playTop) break;
                    if (by <= judgeY && span > 48.0)
                    {
                        g.DrawLine(beatPen, gear.Left, by, gear.Right, by);
                    }
                }
            }
        }

        private void DrawOuterMeasureLabels(
            Graphics g,
            RectangleF vp,
            RectangleF gear,
            float playTop,
            float judgeY,
            double currentTick,
            double currentMs,
            double pixelsPerTick,
            double pixelsPerMs)
        {
            double[] measures = _projection.MeasureStartTicks;
            if (measures == null || measures.Length == 0) return;

            float leftMargin = gear.Left - vp.Left - 8f;
            if (leftMargin < 22f) return;

            int startM = FindFirstMeasureIndex(measures, currentTick - 48.0);
            for (int m = startM; m < measures.Length; m++)
            {
                double mTick = measures[m];
                double nextMTick = (m + 1 < measures.Length)
                    ? measures[m + 1]
                    : mTick + _projection.TimeMap.NativeTicksPerMeasure;
                if (nextMTick < currentTick - 48.0) continue;

                double mMs = _projection.TimeMap.TickToMs(mTick);
                float y = YForPosition(mTick, mMs, currentTick, currentMs, judgeY, pixelsPerTick, pixelsPerMs);
                if (y < playTop - 10f) break;
                if (y >= playTop && y <= judgeY)
                {
                    string label = (m >= 0 && m < s_measureLabels.Length)
                        ? s_measureLabels[m]
                        : m.ToString("000", CultureInfo.InvariantCulture);
                    Bitmap cachedLabel = GetOrBakeMeasureLabel(m, label);
                    if (cachedLabel != null)
                    {
                        InterpolationMode prev = g.InterpolationMode;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        int lx = (int)Math.Round(vp.Left + leftMargin - cachedLabel.Width);
                        int ly = (int)Math.Round(y - cachedLabel.Height * 0.5f);
                        g.DrawImageUnscaled(cachedLabel, lx, ly);
                        g.InterpolationMode = prev;
                    }
                    else
                    {
                        g.DrawString(
                            label,
                            _measureFont,
                            _outerMeasureBrush,
                            new RectangleF(vp.Left, y - 7f, leftMargin, 14f),
                            _rightFormat);
                    }
                }
            }
        }

        private void DrawSideRailGlows(
            Graphics g,
            RectangleF gear,
            float playTop,
            float judgeY,
            VsrgVisualPalette palette)
        {
            float railW = Math.Max(4f, gear.Width * 0.045f);
            if (_leftSideGlow > 0.02)
            {
                Color c = palette.PrimaryColor(VsrgLaneColorSlot.SideCyan);
                using (var br = new LinearGradientBrush(
                    new RectangleF(gear.Left, playTop, railW * 2.5f, judgeY - playTop),
                    Color.FromArgb((int)(145 * _leftSideGlow), c),
                    Color.FromArgb(0, c),
                    LinearGradientMode.Horizontal))
                {
                    g.FillRectangle(br, gear.Left, playTop, railW * 2.5f, judgeY - playTop);
                }
            }
            if (_rightSideGlow > 0.02)
            {
                Color c = palette.PrimaryColor(VsrgLaneColorSlot.SideOrange);
                float rx = gear.Right - railW * 2.5f;
                using (var br = new LinearGradientBrush(
                    new RectangleF(rx, playTop, railW * 2.5f, judgeY - playTop),
                    Color.FromArgb(0, c),
                    Color.FromArgb((int)(145 * _rightSideGlow), c),
                    LinearGradientMode.Horizontal))
                {
                    g.FillRectangle(br, rx, playTop, railW * 2.5f, judgeY - playTop);
                }
            }
        }

        private void DrawKeyBeams(
            Graphics g,
            RectangleF gear,
            float playTop,
            float judgeY,
            VsrgModeProfile profile)
        {
            int cols = profile.VisualColumnCount;
            int beamH = Math.Max(30, (int)Math.Round((judgeY - playTop) * 0.40f));
            int topY = (int)Math.Round(judgeY) - beamH;
            InterpolationMode prev = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            for (int c = 0; c < cols; c++)
            {
                double strength = _colBeamStrength[c];
                if (strength <= 0.02) continue;

                float x0 = _colLeft[c];
                int w = Math.Max(1, (int)Math.Round((_colLeft[c + 1] - x0) - 2f));
                Color tint = _colBeamColor[c].A == 0 ? Color.White : _colBeamColor[c];
                int alphaBucket = Math.Max(10, Math.Min(100, (int)Math.Round(strength * 10.0) * 10));
                Bitmap beamBmp = GetOrBakeVectorBeam(tint, w, beamH, alphaBucket);
                if (beamBmp != null)
                {
                    g.DrawImageUnscaled(beamBmp, (int)Math.Round(x0 + 1f), topY);
                }
            }
            g.InterpolationMode = prev;
        }

        private void DrawNoteLayer(
            Graphics g,
            List<int> indices,
            VsrgModeProfile profile,
            VsrgVisualPalette palette,
            double currentTick,
            double currentMs,
            float playTop,
            float judgeY,
            double pixelsPerTick,
            double pixelsPerMs,
            float baseNoteH,
            bool fxBodiesOnly,
            bool fxHeadsOnly)
        {
            if (indices.Count == 0) return;

            int cols = profile.VisualColumnCount;
            VsrgProjectedNote[] notes = _projection.Notes;
            RespectVNoteSkin noteSkin = _skins.Note;

            for (int k = 0; k < indices.Count; k++)
            {
                VsrgProjectedNote note = notes[indices[k]];
                VsrgLaneSpec lane = profile.Lanes[note.LaneIndex];

                int displayCol = MapDisplayColumn(lane.ColumnStart, lane.ColumnSpan, cols);
                float x0 = _colLeft[displayCol];
                float x1 = _colLeft[Math.Min(cols, displayCol + lane.ColumnSpan)];
                float spanW = x1 - x0;
                if (spanW <= 1f) continue;

                float headY = YForPosition(note.StartTick, note.StartMs, currentTick, currentMs, judgeY, pixelsPerTick, pixelsPerMs);
                float tailY = note.IsLongNote
                    ? YForPosition(note.EndTick, note.EndMs, currentTick, currentMs, judgeY, pixelsPerTick, pixelsPerMs)
                    : headY;

                // While an LN is actively being held across the judge line, clamp its bottom at judgeY.
                bool activeHold = note.IsLongNote && currentTick >= note.StartTick && currentTick <= note.EndTick;
                float clampedHeadY = activeHold ? judgeY : headY;

                if (clampedHeadY < playTop - baseNoteH * 2f && tailY < playTop - baseNoteH * 2f) continue;
                if (tailY > judgeY + baseNoteH * 2f) continue;

                Color primary = palette.PrimaryColor(lane.ColorSlot);
                Color highlight = palette.HighlightColor(lane.ColorSlot);

                if (lane.Role == VsrgLaneRole.SideTrack)
                {
                    Bitmap sideSprite = noteSkin != null
                        ? (displayCol == 0 ? noteSkin.SideLeft : noteSkin.SideRight)
                        : null;
                    if (sideSprite != null)
                    {
                        DrawSkinnedSideTrackNote(g, x0, spanW, clampedHeadY, tailY, playTop, baseNoteH, activeHold, primary, highlight, sideSprite);
                    }
                    else
                    {
                        DrawSideTrackNote(g, x0, spanW, clampedHeadY, tailY, playTop, baseNoteH, note.IsLongNote, activeHold, primary, highlight);
                    }
                }
                else if (lane.Role == VsrgLaneRole.FxTrigger)
                {
                    Bitmap fxSprite = noteSkin != null
                        ? (displayCol == 0 ? noteSkin.FxLeft : noteSkin.FxRight)
                        : null;
                    if (fxSprite != null && !fxBodiesOnly)
                    {
                        DrawSkinnedFxTriggerNote(g, x0, spanW, clampedHeadY, tailY, playTop, baseNoteH, note.IsLongNote, activeHold, primary, highlight, fxHeadsOnly, fxSprite);
                    }
                    else
                    {
                        DrawFxTriggerNote(g, x0, spanW, clampedHeadY, tailY, playTop, baseNoteH, note.IsLongNote, activeHold, primary, highlight, fxBodiesOnly, fxHeadsOnly);
                    }
                }
                else
                {
                    RespectVNoteSpriteEntry singleEntry;
                    RespectVNoteSpriteEntry longEntry;
                    if (noteSkin != null &&
                        noteSkin.TryGetTrackSprites(cols, displayCol, out singleEntry, out longEntry))
                    {
                        DrawSkinnedKeyNote(g, noteSkin.Id, cols, displayCol, x0, spanW, clampedHeadY, tailY, playTop, baseNoteH, note.IsLongNote, activeHold, primary, highlight, singleEntry, longEntry);
                    }
                    else
                    {
                        DrawKeyNote(g, x0, spanW, clampedHeadY, tailY, playTop, baseNoteH, note.IsLongNote, activeHold, primary, highlight, profile.GameStyle);
                    }
                }
            }
        }

        private void DrawSideTrackNote(
            Graphics g,
            float x0,
            float w,
            float headY,
            float tailY,
            float playTop,
            float baseNoteH,
            bool isLong,
            bool activeHold,
            Color primary,
            Color highlight)
        {
            float padX = 2f;
            float rx = x0 + padX;
            float rw = Math.Max(4f, w - padX * 2f);
            float top = Math.Max(playTop - 4f, Math.Min(headY, tailY));
            float bottom = Math.Max(top + baseNoteH * 0.75f, headY);
            float h = Math.Max(baseNoteH * 0.75f, bottom - top);

            int bodyAlpha = activeHold ? 105 : 64;
            g.FillRectangle(GetCachedSolidBrush(Color.FromArgb(bodyAlpha, primary)), rx, top, rw, h);
            g.DrawRectangle(GetCachedPen(Color.FromArgb(activeHold ? 240 : 185, highlight), 1.6f), rx, top, rw, h);

            // Bright leading bar at the head of the Side Track.
            float capH = Math.Max(4f, baseNoteH * 0.55f);
            g.FillRectangle(GetCachedSolidBrush(Color.FromArgb(225, highlight)), rx, headY - capH * 0.5f, rw, capH);
        }

        private void DrawFxTriggerNote(
            Graphics g,
            float x0,
            float w,
            float headY,
            float tailY,
            float playTop,
            float baseNoteH,
            bool isLong,
            bool activeHold,
            Color primary,
            Color highlight,
            bool bodiesOnly,
            bool headsOnly)
        {
            float padX = 2.5f;
            float rx = x0 + padX;
            float rw = Math.Max(6f, w - padX * 2f);
            float barH = Math.Max(6f, baseNoteH * 0.82f);

            if (!headsOnly && isLong)
            {
                float top = Math.Max(playTop - 4f, tailY);
                float bodyH = headY - top;
                if (bodyH > 1f)
                {
                    SolidBrush bodyBrush = GetCachedSolidBrush(Color.FromArgb(activeHold ? 92 : 56, primary));
                    Pen sidePen = GetCachedPen(Color.FromArgb(activeHold ? 225 : 175, highlight), 1.8f);
                    g.FillRectangle(bodyBrush, rx + 3f, top, Math.Max(2f, rw - 6f), bodyH);
                    g.DrawLine(sidePen, rx + 3f, top, rx + 3f, headY);
                    g.DrawLine(sidePen, rx + rw - 3f, top, rx + rw - 3f, headY);
                    if (tailY >= playTop - barH)
                    {
                        g.DrawLine(sidePen, rx + 3f, tailY, rx + rw - 3f, tailY);
                    }
                }
            }

            if (bodiesOnly)
            {
                return;
            }

            float by = headY - barH * 0.5f;
            int bw = Math.Max(2, (int)Math.Round(rw));
            int bh = Math.Max(2, (int)Math.Round(barH));
            Bitmap capBmp = GetOrBakeVectorNoteHead(
                Color.FromArgb(192, primary),
                Color.FromArgb(218, highlight),
                bw,
                bh);
            InterpolationMode prev = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImageUnscaled(capBmp, (int)Math.Round(rx), (int)Math.Round(by));
            g.InterpolationMode = prev;
        }

        private void DrawKeyNote(
            Graphics g,
            float x0,
            float w,
            float headY,
            float tailY,
            float playTop,
            float baseNoteH,
            bool isLong,
            bool activeHold,
            Color primary,
            Color highlight,
            VsrgGameStyle style)
        {
            float padX = style == VsrgGameStyle.Ez2OnReboot ? 1.5f : 2.5f;
            float rx = x0 + padX;
            float rw = Math.Max(4f, w - padX * 2f);
            float barH = style == VsrgGameStyle.Ez2OnReboot ? Math.Max(5f, baseNoteH * 0.80f) : baseNoteH;

            if (isLong)
            {
                float bodyPad = Math.Max(2f, rw * 0.12f);
                float bx = rx + bodyPad;
                float bw = Math.Max(2f, rw - bodyPad * 2f);
                float top = Math.Max(playTop - 4f, tailY);
                float bodyH = headY - top;
                if (bodyH > 1f)
                {
                    int alpha = activeHold ? 215 : 155;
                    SolidBrush bodyBrush = GetCachedSolidBrush(Color.FromArgb(alpha, primary));
                    SolidBrush innerBrush = GetCachedSolidBrush(Color.FromArgb(activeHold ? 150 : 95, highlight));
                    Pen rimPen = GetCachedPen(Color.FromArgb(225, highlight), 1f);
                    g.FillRectangle(bodyBrush, bx, top, bw, bodyH);
                    float coreW = Math.Max(1f, bw * 0.42f);
                    g.FillRectangle(innerBrush, bx + (bw - coreW) * 0.5f, top, coreW, bodyH);
                    g.DrawLine(rimPen, bx, top, bx, headY);
                    g.DrawLine(rimPen, bx + bw, top, bx + bw, headY);
                }
                // Crisp tail cap bar.
                if (tailY >= playTop - barH)
                {
                    float tailH = Math.Max(3f, barH * 0.5f);
                    SolidBrush tailBrush = GetCachedSolidBrush(Color.FromArgb(230, highlight));
                    g.FillRectangle(tailBrush, bx, tailY - tailH * 0.5f, bw, tailH);
                }
            }

            // Tap / LN head bar (pre-baked 32bppPArgb sprite — eliminates per-note LinearGradientBrush).
            int targetW = Math.Max(4, (int)Math.Round(rw));
            int targetH = Math.Max(4, (int)Math.Round(barH));
            Bitmap headBmp = GetOrBakeVectorNoteHead(primary, highlight, targetW, targetH);
            if (headBmp != null)
            {
                InterpolationMode prev = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImageUnscaled(headBmp, (int)Math.Round(rx), (int)Math.Round(headY - targetH * 0.5f));
                g.InterpolationMode = prev;
            }
        }

        private void DrawReceptorsAndJudgeLine(
            Graphics g,
            RectangleF gear,
            float judgeY,
            float receptorH,
            VsrgModeProfile profile,
            VsrgVisualPalette palette)
        {
            if (_vectorReceptorCache != null)
            {
                InterpolationMode prev = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImageUnscaled(
                    _vectorReceptorCache,
                    (int)Math.Round(gear.Left),
                    (int)Math.Round(gear.Top) + _vectorCacheReceptorTopLocal);
                g.InterpolationMode = prev;
            }

            int cols = profile.VisualColumnCount;
            float capTop = judgeY + 3f;
            float capH = Math.Max(10f, Math.Min(32f, receptorH - 3f));
            for (int c = 0; c < cols; c++)
            {
                double active = _colBeamStrength[c];
                if (active <= 0.05) continue;

                float x0 = _colLeft[c] + 2f;
                float w = Math.Max(4f, (_colLeft[c + 1] - _colLeft[c]) - 4f);
                VsrgLaneSpec lane = FindPrimaryLaneAtDisplayColumn(profile, c);
                Color baseCol = lane != null ? palette.PrimaryColor(lane.ColorSlot) : Color.White;

                int fillAlpha = Math.Min(240, ((int)(95 + 145 * active) / 16) * 16);
                SolidBrush capBrush = GetCachedSolidBrush(Color.FromArgb(fillAlpha, baseCol));
                Pen borderPen = GetCachedPen(Color.FromArgb(245, baseCol), 1.2f);
                g.FillRectangle(capBrush, x0, capTop, w, capH);
                g.DrawRectangle(borderPen, x0, capTop, w, capH);

                if (lane != null && capH >= 14f && w >= 16f)
                {
                    Bitmap labelBmp = (_vectorActiveKeyLabels != null && c < _vectorActiveKeyLabels.Length)
                        ? _vectorActiveKeyLabels[c]
                        : null;
                    if (labelBmp != null)
                    {
                        InterpolationMode prev = g.InterpolationMode;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.DrawImageUnscaled(
                            labelBmp,
                            (int)Math.Round(x0 + (w - labelBmp.Width) * 0.5f),
                            (int)Math.Round(capTop + (capH - labelBmp.Height) * 0.5f));
                        g.InterpolationMode = prev;
                    }
                    else
                    {
                        SolidBrush txtBrush = GetCachedSolidBrush(Color.FromArgb(255, 235, 242, 252));
                        g.DrawString(lane.Label, _keyLabelFont, txtBrush, new RectangleF(x0, capTop, w, capH), _centerFormat);
                    }
                }
            }
        }

        private void DrawHitBursts(Graphics g, float judgeY, VsrgModeProfile profile, double currentMs)
        {
            int cols = profile.VisualColumnCount;
            RespectVCoolbombSkin coolbomb = _skins.Coolbomb;
            Bitmap[] cbFrames = coolbomb != null ? coolbomb.PreferredFrames : null;

            if (cbFrames != null && cbFrames.Length > 0)
            {
                double durationMs = coolbomb.DurationMs;
                for (int c = 0; c < cols; c++)
                {
                    bool holding = _colBurstHolding[c];
                    double ageMs = _colBurstAgeMs[c];
                    if (!holding && (ageMs < 0.0 || ageMs > durationMs)) continue;

                    double effectiveMs = holding
                        ? (currentMs % Math.Max(120.0, durationMs))
                        : ageMs;
                    int frameIdx = (int)((effectiveMs / 1000.0) * coolbomb.Fps);
                    if (holding)
                    {
                        frameIdx = ((frameIdx % cbFrames.Length) + cbFrames.Length) % cbFrames.Length;
                    }
                    else if (frameIdx < 0 || frameIdx >= cbFrames.Length)
                    {
                        continue;
                    }

                    Bitmap bmp = cbFrames[frameIdx];
                    if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0) continue;

                    float cx = (_colLeft[c] + _colLeft[c + 1]) * 0.5f;
                    float colW = _colLeft[c + 1] - _colLeft[c];
                    float drawW = Math.Max(48f, colW * 2.55f);
                    float drawH = drawW * (bmp.Height / (float)bmp.Width);
                    int targetW = Math.Max(1, (int)Math.Round(drawW));
                    int targetH = Math.Max(1, (int)Math.Round(drawH));
                    Bitmap scaled = GetOrBakeCoolbombFrame(coolbomb.Id, cbFrames, frameIdx, targetW, targetH);
                    if (scaled != null)
                    {
                        InterpolationMode prev = g.InterpolationMode;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.DrawImageUnscaled(
                            scaled,
                            (int)Math.Round(cx - targetW * 0.5f),
                            (int)Math.Round(judgeY - targetH * 0.5f));
                        g.InterpolationMode = prev;
                    }
                    else
                    {
                        var dest = new RectangleF(cx - drawW * 0.5f, judgeY - drawH * 0.5f, drawW, drawH);
                        g.DrawImage(bmp, dest);
                    }
                }
                return;
            }

            InterpolationMode prevInterp = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            for (int c = 0; c < cols; c++)
            {
                double burst = _colBurstStrength[c];
                if (burst <= 0.03) continue;

                float cx = (_colLeft[c] + _colLeft[c + 1]) * 0.5f;
                int colW = Math.Max(8, (int)Math.Round(_colLeft[c + 1] - _colLeft[c]));
                int step = Math.Max(1, Math.Min(8, (int)Math.Round(burst * 8.0)));
                Color tint = _colBeamColor[c].A == 0 ? Color.White : _colBeamColor[c];
                Bitmap burstBmp = GetOrBakeVectorBurst(tint, colW, step);
                if (burstBmp != null)
                {
                    g.DrawImageUnscaled(
                        burstBmp,
                        (int)Math.Round(cx - burstBmp.Width * 0.5f),
                        (int)Math.Round(judgeY - burstBmp.Height * 0.5f));
                }
            }
            g.InterpolationMode = prevInterp;
        }

        private void DrawLaneCover(
            Graphics g,
            RectangleF gear,
            float playTop,
            float judgeY,
            VsrgVisualPalette palette)
        {
            if (_laneCover == VsrgLaneCoverMode.Off)
            {
                return;
            }

            float travelH = judgeY - playTop;
            Pen lipPen = palette.GearFrameAccentPen20;
            if (_laneCover == VsrgLaneCoverMode.Sudden20 || _laneCover == VsrgLaneCoverMode.Sudden35)
            {
                float frac = _laneCover == VsrgLaneCoverMode.Sudden35 ? 0.35f : 0.20f;
                float coverH = travelH * frac;
                g.FillRectangle(_laneCoverBrush, gear.Left, playTop, gear.Width, coverH);
                g.DrawLine(lipPen, gear.Left, playTop + coverH, gear.Right, playTop + coverH);
            }
            else if (_laneCover == VsrgLaneCoverMode.Hidden25)
            {
                float coverH = travelH * 0.25f;
                float top = judgeY - coverH;
                g.FillRectangle(_laneCoverBrush, gear.Left, top, gear.Width, coverH);
                g.DrawLine(lipPen, gear.Left, top, gear.Right, top);
            }
        }

        private void EnsureAccentResources(Color accent)
        {
            if (_cachedAccentBrush != null && _cachedAccentColor == accent)
            {
                return;
            }
            if (_cachedAccentBrush != null) _cachedAccentBrush.Dispose();
            if (_cachedComboBrush != null) _cachedComboBrush.Dispose();
            if (_cachedSkinnedSepPen != null) _cachedSkinnedSepPen.Dispose();
            _cachedAccentColor = accent;
            _cachedAccentBrush = new SolidBrush(accent);
            _cachedComboBrush = new SolidBrush(Color.FromArgb(195, accent));
            _cachedSkinnedSepPen = new Pen(Color.FromArgb(170, accent), 1.2f);
        }

        private void DrawGearFrameAndHud(
            Graphics g,
            RectangleF gear,
            float headerH,
            float playTop,
            float judgeY,
            VsrgModeProfile profile,
            VsrgVisualPalette palette,
            int combo,
            double currentBpm,
            bool hasSkinnedGear)
        {
            Color accent = (_skins.Gear != null) ? _skins.Gear.AccentColor : palette.HudAccent;
            EnsureAccentResources(accent);

            bool compact = gear.Width < 235f;
            int bpmDeci = (int)Math.Round(currentBpm * 10.0);
            int hiSpeedDeci = (int)Math.Round(_hiSpeed * 10.0);
            int gearWInt = Math.Max(1, (int)Math.Round(gear.Width));
            int headerHInt = Math.Max(1, (int)Math.Round(headerH));
            if (_cachedBpmDeci != bpmDeci || _cachedHiSpeedDeci != hiSpeedDeci ||
                _cachedBpmCompact != compact || _cachedBpmGearW != gearWInt)
            {
                _cachedBpmDeci = bpmDeci;
                _cachedHiSpeedDeci = hiSpeedDeci;
                _cachedBpmCompact = compact;
                _cachedBpmGearW = gearWInt;
                _cachedBpmText = compact
                    ? string.Format(CultureInfo.InvariantCulture, "{0:0.#} · {1:0.0}x", currentBpm, _hiSpeed)
                    : string.Format(CultureInfo.InvariantCulture, "{0:0.#} BPM  {1:0.0}x", currentBpm, _hiSpeed);
                _cachedBpmMetaW = Math.Min(gear.Width * 0.55f, g.MeasureString(_cachedBpmText, _hudMetaFont).Width + 10f);
            }

            string badgeText = compact && profile.GameStyle == VsrgGameStyle.DjmaxRespectV
                ? ("RV " + profile.KeyCount + "B" + (profile.HasSideTracks ? "+S" : string.Empty))
                : profile.DisplayName;

            Bitmap headerBmp = EnsureHudHeaderCache(
                gearWInt,
                headerHInt,
                badgeText,
                _cachedBpmText,
                _cachedBpmMetaW,
                accent,
                hasSkinnedGear,
                palette);
            if (headerBmp != null)
            {
                InterpolationMode prev = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImageUnscaled(headerBmp, (int)Math.Round(gear.Left), (int)Math.Round(gear.Top));
                g.InterpolationMode = prev;
            }

            // Live combo badge centered in upper-middle playfield while notes have passed.
            if (combo > 0 && (judgeY - playTop) > 120f)
            {
                float comboY = playTop + (judgeY - playTop) * 0.22f;
                if (_skins.Combo != null && _skins.Combo.HasAllDigits)
                {
                    DrawSkinnedCombo(g, gear, comboY, combo);
                }
                else
                {
                    DrawVectorCombo(g, gear, comboY, combo, accent);
                }
            }

            // Live Judgement popup right below the combo counter.
            if (_skins.Judgement != null &&
                _skins.Judgement.ActiveHitSprite != null &&
                _msSinceLastHit >= 0.0 &&
                _msSinceLastHit <= 480.0 &&
                (judgeY - playTop) > 140f)
            {
                DrawSkinnedJudgement(g, gear, playTop + (judgeY - playTop) * 0.42f, _skins.Judgement.ActiveHitSprite);
            }

            // Outer metallic frame border + glowing left/right rails (vector gear only).
            if (!hasSkinnedGear)
            {
                g.DrawLine(palette.GearFrameAccentPen20, gear.Left, gear.Top, gear.Left, gear.Bottom);
                g.DrawLine(palette.GearFrameAccentPen20, gear.Right, gear.Top, gear.Right, gear.Bottom);
                g.DrawRectangle(palette.GearOuterBorderPen, gear.X, gear.Y, gear.Width, gear.Height);
            }
        }

        // -----------------------------------------------------------------------------------
        // Respect V Skinned Rendering Helpers
        // -----------------------------------------------------------------------------------

        private void EnsureGearLayerCaches(
            RectangleF vp,
            RectangleF gear,
            float playTop,
            float judgeY,
            RespectVGearSkin skin,
            RespectVGearModeLayout modeLayout,
            float cx,
            float cy,
            float scale,
            VsrgModeProfile profile,
            VsrgVisualPalette palette,
            bool opaqueBackdrop)
        {
            int vpW = Math.Max(1, (int)Math.Ceiling(vp.Width));
            int vpH = Math.Max(1, (int)Math.Ceiling(vp.Height));
            float localPlayTop = playTop - vp.Top;
            float localJudgeY = judgeY - vp.Top;
            int cols = profile.VisualColumnCount;

            if (_gearUnderlayCache != null &&
                _gearOverlayCache != null &&
                _gearUnderlayOpaque == opaqueBackdrop &&
                string.Equals(_gearCacheId, skin.Id, StringComparison.OrdinalIgnoreCase) &&
                _gearCacheKeyCount == profile.KeyCount &&
                _gearCacheCols == cols &&
                _gearCacheSplitCol == profile.SplitAfterColumn &&
                _gearCacheVpW == vpW &&
                _gearCacheVpH == vpH &&
                Math.Abs(_gearCacheScale - scale) < 0.0005f &&
                Math.Abs(_gearCachePlayTop - localPlayTop) < 0.5f &&
                Math.Abs(_gearCacheJudgeY - localJudgeY) < 0.5f)
            {
                return;
            }

            DisposeGearLayerCaches();
            _gearUnderlayOpaque = opaqueBackdrop;
            _gearCacheId = skin.Id;
            _gearCacheKeyCount = profile.KeyCount;
            _gearCacheCols = cols;
            _gearCacheSplitCol = profile.SplitAfterColumn;
            _gearCacheVpW = vpW;
            _gearCacheVpH = vpH;
            _gearCacheScale = scale;
            _gearCachePlayTop = localPlayTop;
            _gearCacheJudgeY = localJudgeY;

            float localCx = cx - vp.Left;
            float localCy = cy - vp.Top;
            var localGear = new RectangleF(gear.X - vp.Left, gear.Y - vp.Top, gear.Width, gear.Height);
            // Respect V / Trilogy / EZ2ON gears all use a 1080px vertical Unity orthographic camera
            // (y in [-540, +540]). Clip baked gear caches vertically to [localGear.Top, localGear.Bottom]
            // so off-screen parked animations (e.g. GearS13/GearS19/GearXmas Fever text at y < -540)
            // and lower character art bleed never spill into letterboxed preview margins.
            int clipY0 = Math.Max(0, Math.Min(vpH, (int)Math.Floor(localGear.Top)));
            int clipY1 = Math.Max(clipY0, Math.Min(vpH, (int)Math.Ceiling(localGear.Bottom)));
            var verticalClipRect = new Rectangle(0, clipY0, vpW, Math.Max(0, clipY1 - clipY0));

            // 1. Bake static underlay (BG + all UnderNoteLayers + lane dividers).
            _gearUnderlayCache = new Bitmap(vpW, vpH, PixelFormat.Format32bppPArgb);
            using (Graphics ug = Graphics.FromImage(_gearUnderlayCache))
            {
                ug.CompositingQuality = CompositingQuality.HighQuality;
                ug.InterpolationMode = InterpolationMode.HighQualityBilinear;
                ug.SmoothingMode = SmoothingMode.AntiAlias;
                ug.Clear(opaqueBackdrop ? DJMaxEditor.UI.StudioDesignSystem.Void : Color.Transparent);
                if (verticalClipRect.Height > 0)
                {
                    ug.SetClip(verticalClipRect);
                }

                if (skin.Bg != null)
                {
                    DrawUnitySprite(ug, skin.Bg, localCx, localCy, scale, 1f);
                }
                else
                {
                    using (var bg = new SolidBrush(palette.GearBackground))
                    {
                        ug.FillRectangle(bg, localGear);
                    }
                }
            }

            if (modeLayout != null && modeLayout.UnderNoteLayers.Count > 0)
            {
                RenderUnityLayersOntoBitmap(
                    _gearUnderlayCache,
                    modeLayout.UnderNoteLayers,
                    skin.Masks,
                    localCx,
                    localCy,
                    scale,
                    1f,
                    clipY0,
                    clipY1);
            }

            using (Graphics ug = Graphics.FromImage(_gearUnderlayCache))
            {
                ug.SmoothingMode = SmoothingMode.AntiAlias;
                using (var dividerPen = new Pen(Color.FromArgb(42, 220, 235, 255), 1f))
                using (var splitPen = new Pen(Color.FromArgb(95, skin.AccentColor), 1.25f))
                {
                    for (int c = 1; c < cols; c++)
                    {
                        float x = _colLeft[c] - vp.Left;
                        Pen p = (profile.SplitAfterColumn == c) ? splitPen : dividerPen;
                        ug.DrawLine(p, x, localPlayTop, x, localJudgeY);
                    }
                }
            }

            // 2. Bake static foreground chrome (all OverNoteLayers — up to 180 layers in 1 bitmap),
            //    then extract tight non-transparent perimeter strips to avoid blending empty middle pixels.
            _gearOverlayCache = new Bitmap(vpW, vpH, PixelFormat.Format32bppPArgb);
            using (Graphics og = Graphics.FromImage(_gearOverlayCache))
            {
                og.Clear(Color.Transparent);
            }
            if (modeLayout != null && modeLayout.OverNoteLayers.Count > 0)
            {
                RenderUnityLayersOntoBitmap(
                    _gearOverlayCache,
                    modeLayout.OverNoteLayers,
                    skin.Masks,
                    localCx,
                    localCy,
                    scale,
                    1f,
                    clipY0,
                    clipY1);
            }
            _gearOverlayStrips = ExtractNonEmptyOverlayStrips(_gearOverlayCache, localGear, localPlayTop, localJudgeY);

            // 3. Bake static cropped JudgmentLine & per-column KeyPressBar / Hit overlays.
            RespectVSpriteLayer activeJudgeLine = (modeLayout != null && modeLayout.JudgmentLine != null)
                ? modeLayout.JudgmentLine
                : skin.JudgmentLine;
            if (activeJudgeLine != null)
            {
                _gearJudgeLineCache = BakeCroppedUnityLayers(new[] { activeJudgeLine }, skin.Masks, localCx, localCy, scale, vpW, vpH, clipY0, clipY1);
            }

            _gearKeyBeamCache = new CachedSpriteRect[cols];
            _gearHitOverlayCache = new CachedSpriteRect[cols];
            if (modeLayout != null)
            {
                for (int c = 0; c < cols; c++)
                {
                    RespectVGearButtonSlot slot;
                    if (modeLayout.Buttons.TryGetValue(c + 1, out slot) && slot.KeyPressBar != null)
                    {
                        _gearKeyBeamCache[c] = BakeCroppedUnityLayers(new[] { slot.KeyPressBar }, skin.Masks, localCx, localCy, scale, vpW, vpH, clipY0, clipY1);
                    }
                    List<RespectVSpriteLayer> hits;
                    if (modeLayout.HitColumnOverlays.TryGetValue(c, out hits) && hits != null && hits.Count > 0)
                    {
                        _gearHitOverlayCache[c] = BakeCroppedUnityLayers(hits, skin.Masks, localCx, localCy, scale, vpW, vpH, clipY0, clipY1);
                    }
                }
            }
        }

        private CachedSpriteRect BakeCroppedUnityLayers(
            IList<RespectVSpriteLayer> layers,
            Dictionary<int, RespectVSpriteMask> masks,
            float localCx,
            float localCy,
            float scale,
            int vpW,
            int vpH,
            int clipY0,
            int clipY1)
        {
            if (layers == null || layers.Count == 0) return null;

            float minX = float.MaxValue;
            float minY = float.MaxValue;
            float maxX = float.MinValue;
            float maxY = float.MinValue;

            for (int i = 0; i < layers.Count; i++)
            {
                RespectVSpriteLayer layer = layers[i];
                if (layer == null || layer.Bitmap == null || layer.Alpha <= 0.01f) continue;
                RectangleF bounds;
                if (!TryComputeUnitySpriteBounds(layer, localCx, localCy, scale, out bounds)) continue;
                if (bounds.Left < minX) minX = bounds.Left;
                if (bounds.Top < minY) minY = bounds.Top;
                if (bounds.Right > maxX) maxX = bounds.Right;
                if (bounds.Bottom > maxY) maxY = bounds.Bottom;
            }

            if (minX >= maxX || minY >= maxY) return null;

            int x0 = Math.Max(0, (int)Math.Floor(minX) - 1);
            int y0 = Math.Max(clipY0, (int)Math.Floor(minY) - 1);
            int x1 = Math.Min(vpW, (int)Math.Ceiling(maxX) + 1);
            int y1 = Math.Min(clipY1, (int)Math.Ceiling(maxY) + 1);
            int w = x1 - x0;
            int h = y1 - y0;
            if (w <= 0 || h <= 0) return null;

            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
            }
            RenderUnityLayersOntoBitmap(bmp, layers, masks, localCx - x0, localCy - y0, scale, 1f, 0, h);
            return new CachedSpriteRect { Bitmap = bmp, LocalX = x0, LocalY = y0 };
        }

        private static void BlitCachedViewportBitmap(Graphics g, Bitmap cached, RectangleF vp, bool sourceCopy = false)
        {
            if (cached == null) return;
            InterpolationMode prev = g.InterpolationMode;
            CompositingMode prevComp = g.CompositingMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            if (sourceCopy)
            {
                g.CompositingMode = CompositingMode.SourceCopy;
            }
            g.DrawImageUnscaled(cached, (int)Math.Round(vp.Left), (int)Math.Round(vp.Top));
            g.CompositingMode = prevComp;
            g.InterpolationMode = prev;
        }

        private void BlitCachedSpriteRect(Graphics g, CachedSpriteRect sprite, RectangleF vp, float alpha)
        {
            if (sprite == null || sprite.Bitmap == null || alpha <= 0.01f) return;
            int dx = (int)Math.Round(vp.Left) + sprite.LocalX;
            int dy = (int)Math.Round(vp.Top) + sprite.LocalY;
            InterpolationMode prev = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            if (alpha >= 0.995f)
            {
                g.DrawImageUnscaled(sprite.Bitmap, dx, dy);
            }
            else
            {
                int bucket = Math.Max(10, Math.Min(100, (int)Math.Round(alpha * 10.0) * 10));
                Bitmap cached = GetOrBakeHudSprite(sprite.Bitmap, sprite.Bitmap.Width, sprite.Bitmap.Height, bucket);
                if (cached != null)
                {
                    g.DrawImageUnscaled(cached, dx, dy);
                }
            }
            g.InterpolationMode = prev;
        }

        private Bitmap GetOrBakeHudSprite(Bitmap src, int targetW, int targetH, int alphaBucket)
        {
            if (src == null || targetW <= 0 || targetH <= 0 || alphaBucket <= 0) return null;
            var key = new VsrgCachedSpriteKey(src, targetW, targetH, alphaBucket);
            Bitmap cached;
            if (_hudSpriteCache.TryGetValue(key, out cached))
            {
                return cached;
            }
            if (_hudSpriteCache.Count >= MaxHudSpriteCacheEntries)
            {
                foreach (Bitmap entry in _hudSpriteCache.Values)
                {
                    entry.Dispose();
                }
                _hudSpriteCache.Clear();
            }

            var bmp = new Bitmap(targetW, targetH, PixelFormat.Format32bppPArgb);
            using (Graphics bg = Graphics.FromImage(bmp))
            {
                bg.CompositingQuality = CompositingQuality.HighQuality;
                bg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                bg.Clear(Color.Transparent);
                if (alphaBucket >= 100)
                {
                    bg.DrawImage(src, new Rectangle(0, 0, targetW, targetH), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
                }
                else
                {
                    _opacityMatrix.Matrix33 = alphaBucket / 100f;
                    _opacityAttributes.SetColorMatrix(_opacityMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    bg.DrawImage(
                        src,
                        new Rectangle(0, 0, targetW, targetH),
                        0, 0, src.Width, src.Height,
                        GraphicsUnit.Pixel,
                        _opacityAttributes);
                }
            }
            _hudSpriteCache[key] = bmp;
            return bmp;
        }

        private void BlitCachedHudSprite(Graphics g, Bitmap src, float x, float y, float w, float h, float alpha)
        {
            if (src == null || w <= 0.5f || h <= 0.5f || alpha <= 0.01f) return;
            int targetW = Math.Max(1, (int)Math.Round(w));
            int targetH = Math.Max(1, (int)Math.Round(h));
            int bucket = alpha >= 0.99f ? 100 : Math.Max(5, Math.Min(100, (int)Math.Round(alpha * 20.0) * 5));
            Bitmap cached = GetOrBakeHudSprite(src, targetW, targetH, bucket);
            if (cached != null)
            {
                InterpolationMode prev = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImageUnscaled(cached, (int)Math.Round(x), (int)Math.Round(y));
                g.InterpolationMode = prev;
            }
        }

        private void DisposeHudSpriteCache()
        {
            if (_hudSpriteCache.Count > 0)
            {
                foreach (Bitmap entry in _hudSpriteCache.Values)
                {
                    entry.Dispose();
                }
                _hudSpriteCache.Clear();
            }
        }

        private Bitmap GetOrBakeCoolbombFrame(string skinId, Bitmap[] sourceFrames, int frameIdx, int targetW, int targetH)
        {
            if (sourceFrames == null || frameIdx < 0 || frameIdx >= sourceFrames.Length) return null;
            Bitmap src = sourceFrames[frameIdx];
            if (src == null) return null;

            if (_coolbombCacheFrames == null ||
                !string.Equals(_coolbombCacheId, skinId, StringComparison.OrdinalIgnoreCase) ||
                _coolbombCacheW != targetW ||
                _coolbombCacheH != targetH ||
                _coolbombCacheFrames.Length != sourceFrames.Length)
            {
                DisposeCoolbombCache();
                _coolbombCacheId = skinId;
                _coolbombCacheW = targetW;
                _coolbombCacheH = targetH;
                _coolbombCacheFrames = new Bitmap[sourceFrames.Length];
            }

            Bitmap cached = _coolbombCacheFrames[frameIdx];
            if (cached == null)
            {
                cached = new Bitmap(targetW, targetH, PixelFormat.Format32bppPArgb);
                using (Graphics cg = Graphics.FromImage(cached))
                {
                    cg.CompositingQuality = CompositingQuality.HighQuality;
                    cg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    cg.Clear(Color.Transparent);
                    cg.DrawImage(src, new Rectangle(0, 0, targetW, targetH), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
                }
                _coolbombCacheFrames[frameIdx] = cached;
            }
            return cached;
        }

        private Bitmap GetOrBakeNoteSingle(string skinId, int cols, int displayCol, Bitmap src, int targetW, int targetH)
        {
            if (src == null || targetW <= 0 || targetH <= 0 || displayCol < 0 || displayCol >= cols) return null;

            if (_noteSingleCache == null ||
                !string.Equals(_noteCacheId, skinId, StringComparison.OrdinalIgnoreCase) ||
                _noteCacheCols != cols)
            {
                DisposeNoteCache();
                _noteCacheId = skinId;
                _noteCacheCols = cols;
                _noteSingleCache = new Bitmap[cols];
            }

            Bitmap cached = _noteSingleCache[displayCol];
            if (cached != null && cached.Width == targetW && cached.Height == targetH)
            {
                return cached;
            }

            if (cached != null)
            {
                cached.Dispose();
            }

            cached = new Bitmap(targetW, targetH, PixelFormat.Format32bppPArgb);
            using (Graphics ng = Graphics.FromImage(cached))
            {
                ng.CompositingQuality = CompositingQuality.HighQuality;
                ng.InterpolationMode = InterpolationMode.HighQualityBilinear;
                ng.Clear(Color.Transparent);
                ng.DrawImage(src, new Rectangle(0, 0, targetW, targetH), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
            }
            _noteSingleCache[displayCol] = cached;
            return cached;
        }

        private void DisposeGearLayerCaches()
        {
            if (_gearUnderlayCache != null) { _gearUnderlayCache.Dispose(); _gearUnderlayCache = null; }
            if (_gearOverlayCache != null) { _gearOverlayCache.Dispose(); _gearOverlayCache = null; }
            if (_gearOverlayStrips != null)
            {
                for (int i = 0; i < _gearOverlayStrips.Length; i++)
                {
                    if (_gearOverlayStrips[i] != null) _gearOverlayStrips[i].Dispose();
                }
                _gearOverlayStrips = null;
            }
            if (_gearJudgeLineCache != null) { _gearJudgeLineCache.Dispose(); _gearJudgeLineCache = null; }
            if (_gearKeyBeamCache != null)
            {
                for (int i = 0; i < _gearKeyBeamCache.Length; i++)
                {
                    if (_gearKeyBeamCache[i] != null) _gearKeyBeamCache[i].Dispose();
                }
                _gearKeyBeamCache = null;
            }
            if (_gearHitOverlayCache != null)
            {
                for (int i = 0; i < _gearHitOverlayCache.Length; i++)
                {
                    if (_gearHitOverlayCache[i] != null) _gearHitOverlayCache[i].Dispose();
                }
                _gearHitOverlayCache = null;
            }
            _gearCacheId = null;
            DisposeHudSpriteCache();
        }

        private void DisposeCoolbombCache()
        {
            if (_coolbombCacheFrames != null)
            {
                for (int i = 0; i < _coolbombCacheFrames.Length; i++)
                {
                    if (_coolbombCacheFrames[i] != null) _coolbombCacheFrames[i].Dispose();
                }
                _coolbombCacheFrames = null;
            }
            _coolbombCacheId = null;
        }

        private void DisposeNoteCache()
        {
            if (_noteSingleCache != null)
            {
                for (int i = 0; i < _noteSingleCache.Length; i++)
                {
                    if (_noteSingleCache[i] != null) _noteSingleCache[i].Dispose();
                }
                _noteSingleCache = null;
            }
            _noteCacheId = null;
            _noteCacheCols = -1;
        }

        private void DrawSkinnedGearOverlay(
            Graphics g,
            RectangleF vp,
            RespectVGearSkin skin,
            RespectVGearModeLayout modeLayout,
            float cx,
            float cy,
            float scale,
            VsrgModeProfile profile)
        {
            if (modeLayout == null) return;
            if (_gearOverlayStrips != null)
            {
                int vpLeft = (int)Math.Round(vp.Left);
                int vpTop = (int)Math.Round(vp.Top);
                InterpolationMode prev = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                for (int i = 0; i < _gearOverlayStrips.Length; i++)
                {
                    CachedSpriteRect strip = _gearOverlayStrips[i];
                    if (strip != null && strip.Bitmap != null)
                    {
                        g.DrawImageUnscaled(strip.Bitmap, vpLeft + strip.LocalX, vpTop + strip.LocalY);
                    }
                }
                g.InterpolationMode = prev;
            }
            else
            {
                BlitCachedViewportBitmap(g, _gearOverlayCache, vp);
            }

            // Active lit button overlays on columns currently firing notes.
            int cols = profile.VisualColumnCount;
            if (_gearHitOverlayCache != null)
            {
                for (int c = 0; c < cols && c < _gearHitOverlayCache.Length; c++)
                {
                    double strength = _colBeamStrength[c];
                    if (strength <= 0.05) continue;
                    CachedSpriteRect cachedHit = _gearHitOverlayCache[c];
                    if (cachedHit == null) continue;
                    BlitCachedSpriteRect(g, cachedHit, vp, (float)Math.Min(1.0, strength * 1.15));
                }
            }
        }

        private void DrawSkinnedKeyBeams(
            Graphics g,
            RectangleF vp,
            RectangleF gear,
            float playTop,
            float judgeY,
            VsrgModeProfile profile,
            RespectVGearModeLayout modeLayout,
            float cx,
            float cy,
            float scale)
        {
            int cols = profile.VisualColumnCount;
            bool anySkinned = false;
            if (_gearKeyBeamCache != null)
            {
                for (int c = 0; c < cols && c < _gearKeyBeamCache.Length; c++)
                {
                    double strength = _colBeamStrength[c];
                    if (strength <= 0.02) continue;
                    CachedSpriteRect cachedBeam = _gearKeyBeamCache[c];
                    if (cachedBeam != null)
                    {
                        anySkinned = true;
                        BlitCachedSpriteRect(g, cachedBeam, vp, (float)(strength * 0.85));
                    }
                }
            }
            if (!anySkinned)
            {
                DrawKeyBeams(g, gear, playTop, judgeY, profile);
            }
        }

        private void DrawSkinnedJudgmentLine(
            Graphics g,
            RectangleF vp,
            RectangleF gear,
            float judgeY,
            RespectVGearSkin skin,
            RespectVGearModeLayout modeLayout,
            float cx,
            float cy,
            float scale,
            VsrgVisualPalette palette)
        {
            RespectVSpriteLayer judgeLine = (modeLayout != null && modeLayout.JudgmentLine != null)
                ? modeLayout.JudgmentLine
                : skin.JudgmentLine;
            if (_gearJudgeLineCache != null)
            {
                BlitCachedSpriteRect(g, _gearJudgeLineCache, vp, 1f);
            }
            else if (judgeLine != null)
            {
                DrawUnitySprite(g, judgeLine, cx, cy, scale, 1f);
            }
            else
            {
                g.DrawLine(GetCachedPen(Color.FromArgb(80, skin.AccentColor), 5f), gear.Left, judgeY, gear.Right, judgeY);
                g.DrawLine(GetCachedPen(skin.AccentColor, 2f), gear.Left, judgeY, gear.Right, judgeY);
            }
        }

        private void DrawSkinnedKeyNote(
            Graphics g,
            string noteSkinId,
            int cols,
            int displayCol,
            float x0,
            float spanW,
            float headY,
            float tailY,
            float playTop,
            float baseNoteH,
            bool isLong,
            bool activeHold,
            Color primary,
            Color highlight,
            RespectVNoteSpriteEntry single,
            RespectVNoteSpriteEntry longNote)
        {
            float drawW = Math.Max(4f, spanW * 0.98f);
            float rx = x0 + (spanW - drawW) * 0.5f;
            float aspectH = single.W > 0.1f ? drawW * (single.H / single.W) : baseNoteH;
            float drawH = Math.Max(baseNoteH * 0.85f, Math.Min(spanW * 0.85f, aspectH));

            if (isLong)
            {
                float top = Math.Max(playTop - 4f, tailY);
                float bodyH = headY - top;
                if (bodyH > 1f)
                {
                    if (longNote != null && longNote.Bitmap != null)
                    {
                        DrawVerticalNineSlice(
                            g,
                            longNote.Bitmap,
                            rx,
                            top,
                            drawW,
                            bodyH,
                            longNote.BorderTop,
                            longNote.BorderBottom);
                    }
                    else
                    {
                        float bodyPad = Math.Max(2f, drawW * 0.12f);
                        g.FillRectangle(GetCachedSolidBrush(Color.FromArgb(activeHold ? 205 : 150, primary)), rx + bodyPad, top, Math.Max(2f, drawW - bodyPad * 2f), bodyH);
                    }
                }
            }

            if (single != null && single.Bitmap != null)
            {
                int targetW = Math.Max(1, (int)Math.Round(drawW));
                int targetH = Math.Max(1, (int)Math.Round(drawH));
                Bitmap scaled = GetOrBakeNoteSingle(noteSkinId, cols, displayCol, single.Bitmap, targetW, targetH);
                if (scaled != null)
                {
                    InterpolationMode prev = g.InterpolationMode;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.DrawImageUnscaled(scaled, (int)Math.Round(rx), (int)Math.Round(headY - targetH * 0.5f));
                    g.InterpolationMode = prev;
                }
                else
                {
                    DrawBitmapUnclipped(
                        g,
                        single.Bitmap,
                        new RectangleF(rx, headY - drawH * 0.5f, drawW, drawH),
                        1f);
                }
            }
        }

        private void DrawSkinnedFxTriggerNote(
            Graphics g,
            float x0,
            float w,
            float headY,
            float tailY,
            float playTop,
            float baseNoteH,
            bool isLong,
            bool activeHold,
            Color primary,
            Color highlight,
            bool headsOnly,
            Bitmap sprite)
        {
            if (!headsOnly && isLong)
            {
                DrawFxTriggerNote(g, x0, w, headY, tailY, playTop, baseNoteH, true, activeHold, primary, highlight, true, false);
            }
            float drawW = Math.Max(8f, w * 0.96f);
            float drawH = Math.Max(baseNoteH * 0.85f, Math.Min(26f, drawW * (sprite.Height / (float)Math.Max(1, sprite.Width))));
            float rx = x0 + (w - drawW) * 0.5f;
            BlitCachedHudSprite(g, sprite, rx, headY - drawH * 0.5f, drawW, drawH, 0.95f);
        }

        private void DrawSkinnedSideTrackNote(
            Graphics g,
            float x0,
            float w,
            float headY,
            float tailY,
            float playTop,
            float baseNoteH,
            bool activeHold,
            Color primary,
            Color highlight,
            Bitmap sprite)
        {
            float padX = 2f;
            float rx = x0 + padX;
            float rw = Math.Max(4f, w - padX * 2f);
            float top = Math.Max(playTop - 4f, Math.Min(headY, tailY));
            float bottom = Math.Max(top + baseNoteH * 0.65f, headY);
            float h = Math.Max(baseNoteH * 0.65f, bottom - top);

            g.FillRectangle(GetCachedSolidBrush(Color.FromArgb(activeHold ? 95 : 58, primary)), rx, top, rw, h);
            g.DrawRectangle(GetCachedPen(Color.FromArgb(activeHold ? 235 : 175, highlight), 1.4f), rx, top, rw, h);

            float capH = Math.Max(baseNoteH * 0.7f, Math.Min(22f, rw * (sprite.Height / (float)Math.Max(1, sprite.Width))));
            BlitCachedHudSprite(g, sprite, rx, headY - capH * 0.5f, rw, capH, 0.95f);
        }

        private CachedNineSliceStrips GetOrBakeNineSliceStrips(
            Bitmap bmp,
            int targetW,
            float bt,
            float bb)
        {
            var key = new NineSliceStripKey(bmp, targetW);
            CachedNineSliceStrips strips;
            if (_nineSliceStripCache.TryGetValue(key, out strips))
            {
                return strips;
            }
            if (_nineSliceStripCache.Count >= MaxNineSliceStripCacheEntries)
            {
                foreach (CachedNineSliceStrips s in _nineSliceStripCache.Values) s.Dispose();
                _nineSliceStripCache.Clear();
            }

            float srcW = bmp.Width;
            float srcH = bmp.Height;
            float scaleX = targetW / Math.Max(1f, srcW);
            int topH = bt > 0.5f ? Math.Max(1, (int)Math.Round(bt * scaleX)) : 0;
            int botH = bb > 0.5f ? Math.Max(1, (int)Math.Round(bb * scaleX)) : 0;
            float srcMidH = Math.Max(1f, srcH - bt - bb);
            int midH = Math.Max(1, Math.Min(64, (int)Math.Round(srcMidH)));

            strips = new CachedNineSliceStrips();
            if (topH > 0)
            {
                strips.Top = BakeNineSliceBand(bmp, targetW, topH, 0f, bt, _tileFlipAttributes);
            }
            strips.Mid = BakeNineSliceBand(bmp, targetW, midH, bt, srcMidH, _tileFlipAttributes);
            if (botH > 0)
            {
                strips.Bottom = BakeNineSliceBand(bmp, targetW, botH, srcH - bb, bb, _tileFlipAttributes);
            }
            _nineSliceStripCache[key] = strips;
            return strips;
        }

        private static Bitmap BakeNineSliceBand(
            Bitmap bmp,
            int targetW,
            int targetH,
            float srcY,
            float srcH,
            ImageAttributes tileAttrs)
        {
            var band = new Bitmap(targetW, targetH, PixelFormat.Format32bppPArgb);
            using (Graphics bg = Graphics.FromImage(band))
            {
                bg.CompositingMode = CompositingMode.SourceCopy;
                bg.InterpolationMode = InterpolationMode.Bilinear;
                bg.PixelOffsetMode = PixelOffsetMode.Half;
                var pts = new[] { new PointF(0f, 0f), new PointF(targetW, 0f), new PointF(0f, targetH) };
                bg.DrawImage(
                    bmp,
                    pts,
                    new RectangleF(0f, srcY, bmp.Width, srcH),
                    GraphicsUnit.Pixel,
                    tileAttrs);
            }
            return band;
        }

        private void DrawVerticalNineSlice(
            Graphics g,
            Bitmap bmp,
            float x,
            float y,
            float w,
            float h,
            float borderTopPx,
            float borderBottomPx)
        {
            if (bmp == null || w <= 1f || h <= 1f) return;
            float srcW = bmp.Width;
            float srcH = bmp.Height;
            float bt = Math.Max(0f, Math.Min(srcH * 0.4f, borderTopPx));
            float bb = Math.Max(0f, Math.Min(srcH * 0.4f, borderBottomPx));
            if (bt < 1f && bb < 1f)
            {
                bt = srcH * 0.18f;
                bb = srcH * 0.18f;
            }

            float scaleX = w / Math.Max(1f, srcW);
            float dstTop = Math.Min(h * 0.4f, bt * scaleX);
            float dstBot = Math.Min(h * 0.4f, bb * scaleX);
            int targetW = Math.Max(1, (int)Math.Round(w));
            CachedNineSliceStrips strips = GetOrBakeNineSliceStrips(bmp, targetW, bt, bb);

            int ix = (int)Math.Round(x);
            int iy0 = (int)Math.Round(y);
            int iy3 = Math.Max(iy0 + 1, (int)Math.Round(y + h));
            int totalH = iy3 - iy0;
            int iTop = (strips.Top != null && dstTop > 0.5f) ? Math.Min(totalH, Math.Max(1, (int)Math.Round(dstTop))) : 0;
            int iBot = (strips.Bottom != null && dstBot > 0.5f) ? Math.Min(totalH - iTop, Math.Max(1, (int)Math.Round(dstBot))) : 0;
            int iMid = Math.Max(0, totalH - iTop - iBot);

            PixelOffsetMode prevOffset = g.PixelOffsetMode;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            try
            {
                if (iTop > 0 && strips.Top != null)
                {
                    g.DrawImage(
                        strips.Top,
                        new Rectangle(ix, iy0, targetW, iTop),
                        0, 0, strips.Top.Width, strips.Top.Height,
                        GraphicsUnit.Pixel,
                        _tileFlipAttributes);
                }
                if (iMid > 0 && strips.Mid != null)
                {
                    g.DrawImage(
                        strips.Mid,
                        new Rectangle(ix, iy0 + iTop, targetW, iMid),
                        0, 0, strips.Mid.Width, strips.Mid.Height,
                        GraphicsUnit.Pixel,
                        _tileFlipAttributes);
                }
                if (iBot > 0 && strips.Bottom != null)
                {
                    g.DrawImage(
                        strips.Bottom,
                        new Rectangle(ix, iy0 + iTop + iMid, targetW, iBot),
                        0, 0, strips.Bottom.Width, strips.Bottom.Height,
                        GraphicsUnit.Pixel,
                        _tileFlipAttributes);
                }
            }
            finally
            {
                g.PixelOffsetMode = prevOffset;
            }
        }

        private void DrawSkinnedCombo(Graphics g, RectangleF gear, float centerY, int combo)
        {
            RespectVComboSkin skin = _skins.Combo;
            if (skin == null || !skin.HasAllDigits) return;

            double pop = 1.0;
            if (_msSinceLastHit >= 0.0 && _msSinceLastHit < 100.0)
            {
                double rawPop = 0.14 * (1.0 - _msSinceLastHit / 100.0);
                pop = 1.0 + Math.Round(rawPop / 0.035) * 0.035;
            }

            float digitH = Math.Max(18f, Math.Min(48f, gear.Width * 0.145f * (float)pop));
            int remaining = combo;
            int count = 0;
            while (remaining > 0 && count < _comboDigitScratch.Length)
            {
                _comboDigitScratch[count++] = remaining % 10;
                remaining /= 10;
            }
            if (count == 0) return;

            float totalW = 0f;
            float spacing = digitH * 0.04f;
            for (int i = count - 1; i >= 0; i--)
            {
                Bitmap bmp = skin.Digits[_comboDigitScratch[i]];
                totalW += digitH * (bmp.Width / (float)Math.Max(1, bmp.Height));
                if (i < count - 1) totalW += spacing;
            }
            if (totalW > gear.Width * 0.88f)
            {
                float shrink = (gear.Width * 0.88f) / totalW;
                digitH *= shrink;
                totalW *= shrink;
                spacing *= shrink;
            }

            if (skin.Label != null && skin.Label.Width > 0 && skin.Label.Height > 0)
            {
                float lblH = Math.Max(10f, digitH * 0.38f);
                float lblW = lblH * (skin.Label.Width / (float)skin.Label.Height);
                if (lblW > gear.Width * 0.70f)
                {
                    float s = (gear.Width * 0.70f) / lblW;
                    lblW *= s;
                    lblH *= s;
                }
                BlitCachedHudSprite(
                    g,
                    skin.Label,
                    gear.Left + (gear.Width - lblW) * 0.5f,
                    centerY - digitH * 0.5f - lblH - 2f,
                    lblW,
                    lblH,
                    0.95f);
            }

            float x = gear.Left + (gear.Width - totalW) * 0.5f;
            float y = centerY - digitH * 0.5f;
            for (int i = count - 1; i >= 0; i--)
            {
                Bitmap bmp = skin.Digits[_comboDigitScratch[i]];
                float dw = digitH * (bmp.Width / (float)Math.Max(1, bmp.Height));
                BlitCachedHudSprite(g, bmp, x, y, dw, digitH, 1f);
                x += dw + spacing;
            }
        }

        private void DrawSkinnedJudgement(Graphics g, RectangleF gear, float centerY, Bitmap sprite)
        {
            double pop = 1.0;
            if (_msSinceLastHit < 65.0)
            {
                double rawPop = 0.16 * (1.0 - _msSinceLastHit / 65.0);
                pop = 1.0 + Math.Round(rawPop / 0.04) * 0.04;
            }
            float alpha = _msSinceLastHit <= 320.0
                ? 1f
                : (float)Math.Max(0.0, 1.0 - (_msSinceLastHit - 320.0) / 160.0);
            if (alpha <= 0.02f) return;

            float maxW = gear.Width * 0.62f * (float)pop;
            float drawW = Math.Min(maxW, Math.Max(48f, gear.Width * 0.54f * (float)pop));
            float drawH = drawW * (sprite.Height / (float)Math.Max(1, sprite.Width));
            if (drawH > gear.Height * 0.10f)
            {
                float s = (gear.Height * 0.10f) / drawH;
                drawW *= s;
                drawH *= s;
            }

            BlitCachedHudSprite(
                g,
                sprite,
                gear.Left + (gear.Width - drawW) * 0.5f,
                centerY - drawH * 0.5f,
                drawW,
                drawH,
                alpha);
        }

        private static bool TryComputeUnitySpriteBounds(
            RespectVSpriteLayer layer,
            float cx,
            float cy,
            float scale,
            out RectangleF bounds)
        {
            bounds = RectangleF.Empty;
            if (layer == null || layer.Bitmap == null) return false;
            float effSx = layer.ScaleX * (layer.FlipX ? -1f : 1f);
            float effSy = layer.ScaleY * (layer.FlipY ? -1f : 1f);
            float drawW = layer.W;
            float drawH = layer.StretchFullHeight
                ? (1080f / Math.Max(0.001f, Math.Abs(effSy)))
                : layer.H;
            if (drawW * Math.Abs(effSx) <= 0.1f || drawH * Math.Abs(effSy) <= 0.1f) return false;

            float lx0 = -layer.PivotX * drawW * effSx;
            float lx1 = (1f - layer.PivotX) * drawW * effSx;
            float lyBot, lyTop;
            if (layer.StretchFullHeight)
            {
                lyTop = 540f - layer.Y;
                lyBot = -540f - layer.Y;
            }
            else
            {
                lyBot = -layer.PivotY * drawH * effSy;
                lyTop = (1f - layer.PivotY) * drawH * effSy;
            }

            float cos = 1f, sin = 0f;
            if (Math.Abs(layer.RotZ) > 0.05f)
            {
                double rad = layer.RotZ * (Math.PI / 180.0);
                cos = (float)Math.Cos(rad);
                sin = (float)Math.Sin(rad);
            }

            float p0x = cx + (layer.X + lx0 * cos - lyTop * sin) * scale;
            float p0y = cy - (layer.Y + lx0 * sin + lyTop * cos) * scale;
            float p1x = cx + (layer.X + lx1 * cos - lyTop * sin) * scale;
            float p1y = cy - (layer.Y + lx1 * sin + lyTop * cos) * scale;
            float p2x = cx + (layer.X + lx0 * cos - lyBot * sin) * scale;
            float p2y = cy - (layer.Y + lx0 * sin + lyBot * cos) * scale;
            float p3x = cx + (layer.X + lx1 * cos - lyBot * sin) * scale;
            float p3y = cy - (layer.Y + lx1 * sin + lyBot * cos) * scale;

            float minX = Math.Min(Math.Min(p0x, p1x), Math.Min(p2x, p3x));
            float maxX = Math.Max(Math.Max(p0x, p1x), Math.Max(p2x, p3x));
            float minY = Math.Min(Math.Min(p0y, p1y), Math.Min(p2y, p3y));
            float maxY = Math.Max(Math.Max(p0y, p1y), Math.Max(p2y, p3y));
            if (maxX - minX < 0.5f || maxY - minY < 0.5f) return false;
            bounds = new RectangleF(minX, minY, maxX - minX, maxY - minY);
            return true;
        }

        private void RenderUnityLayersOntoBitmap(
            Bitmap target,
            IList<RespectVSpriteLayer> layers,
            Dictionary<int, RespectVSpriteMask> masks,
            float cx,
            float cy,
            float scale,
            float extraAlpha,
            int clipY0,
            int clipY1)
        {
            if (target == null || layers == null || layers.Count == 0) return;
            int yMin = Math.Max(0, Math.Min(target.Height, clipY0));
            int yMax = Math.Max(yMin, Math.Min(target.Height, clipY1));
            if (yMax <= yMin) return;

            Graphics g = null;
            try
            {
                for (int i = 0; i < layers.Count; i++)
                {
                    RespectVSpriteLayer layer = layers[i];
                    if (layer == null || layer.Bitmap == null || layer.Alpha * extraAlpha <= 0.01f) continue;

                    bool hasMask = layer.MaskInteraction != 0 &&
                        layer.MaskIds != null &&
                        layer.MaskIds.Length > 0 &&
                        masks != null &&
                        masks.Count > 0;
                    bool needsPixelComposite = hasMask || layer.BlendMode != RespectVSpriteBlendMode.Normal;

                    if (!needsPixelComposite)
                    {
                        if (g == null)
                        {
                            g = Graphics.FromImage(target);
                            g.CompositingQuality = CompositingQuality.HighQuality;
                            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            if (yMin > 0 || yMax < target.Height)
                            {
                                g.SetClip(new Rectangle(0, yMin, target.Width, yMax - yMin));
                            }
                        }
                        DrawUnitySprite(g, layer, cx, cy, scale, extraAlpha);
                    }
                    else
                    {
                        if (g != null)
                        {
                            g.Dispose();
                            g = null;
                        }
                        CompositeSpecialUnityLayer(target, layer, hasMask ? masks : null, cx, cy, scale, extraAlpha, yMin, yMax);
                    }
                }
            }
            finally
            {
                if (g != null) g.Dispose();
            }
        }

        private void CompositeSpecialUnityLayer(
            Bitmap target,
            RespectVSpriteLayer layer,
            Dictionary<int, RespectVSpriteMask> masks,
            float cx,
            float cy,
            float scale,
            float extraAlpha,
            int clipY0,
            int clipY1)
        {
            RectangleF bounds;
            if (!TryComputeUnitySpriteBounds(layer, cx, cy, scale, out bounds)) return;

            int x0 = Math.Max(0, (int)Math.Floor(bounds.Left) - 1);
            int y0 = Math.Max(clipY0, (int)Math.Floor(bounds.Top) - 1);
            int x1 = Math.Min(target.Width, (int)Math.Ceiling(bounds.Right) + 1);
            int y1 = Math.Min(clipY1, (int)Math.Ceiling(bounds.Bottom) + 1);
            int rw = x1 - x0;
            int rh = y1 - y0;
            if (rw <= 0 || rh <= 0) return;

            using (var srcBmp = new Bitmap(rw, rh, PixelFormat.Format32bppArgb))
            {
                using (Graphics sg = Graphics.FromImage(srcBmp))
                {
                    sg.CompositingQuality = CompositingQuality.HighQuality;
                    sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    sg.SmoothingMode = SmoothingMode.AntiAlias;
                    sg.Clear(Color.Transparent);
                    DrawUnitySprite(sg, layer, cx - x0, cy - y0, scale, extraAlpha);
                }

                byte[] maskBytes = null;
                int maskStride = 0;
                if (masks != null && layer.MaskInteraction != 0 && layer.MaskIds != null)
                {
                    using (var maskBmp = new Bitmap(rw, rh, PixelFormat.Format32bppArgb))
                    {
                        bool anyMaskDrawn = false;
                        using (Graphics mg = Graphics.FromImage(maskBmp))
                        {
                            mg.CompositingQuality = CompositingQuality.HighQuality;
                            mg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                            mg.SmoothingMode = SmoothingMode.AntiAlias;
                            mg.Clear(Color.Transparent);
                            for (int m = 0; m < layer.MaskIds.Length; m++)
                            {
                                RespectVSpriteMask mask;
                                if (masks.TryGetValue(layer.MaskIds[m], out mask) && mask != null && mask.Bitmap != null)
                                {
                                    DrawUnityMaskSprite(mg, mask, cx - x0, cy - y0, scale);
                                    anyMaskDrawn = true;
                                }
                            }
                        }
                        if (anyMaskDrawn)
                        {
                            BitmapData mData = maskBmp.LockBits(
                                new Rectangle(0, 0, rw, rh),
                                ImageLockMode.ReadOnly,
                                PixelFormat.Format32bppArgb);
                            try
                            {
                                int rowBytes = rw * 4;
                                maskStride = rowBytes;
                                maskBytes = new byte[rowBytes * rh];
                                for (int y = 0; y < rh; y++)
                                {
                                    Marshal.Copy(IntPtr.Add(mData.Scan0, y * mData.Stride), maskBytes, y * rowBytes, rowBytes);
                                }
                            }
                            finally
                            {
                                maskBmp.UnlockBits(mData);
                            }
                        }
                    }
                }

                var rect = new Rectangle(x0, y0, rw, rh);
                BitmapData sData = srcBmp.LockBits(new Rectangle(0, 0, rw, rh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                BitmapData dData = target.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
                try
                {
                    int rowBytes = rw * 4;
                    byte[] sRowBuf = new byte[rowBytes];
                    byte[] dRowBuf = new byte[rowBytes];

                    RespectVSpriteBlendMode blend = layer.BlendMode;
                    int maskMode = (maskBytes != null) ? layer.MaskInteraction : 0;

                    for (int y = 0; y < rh; y++)
                    {
                        IntPtr sPtr = IntPtr.Add(sData.Scan0, y * sData.Stride);
                        IntPtr dPtr = IntPtr.Add(dData.Scan0, y * dData.Stride);
                        Marshal.Copy(sPtr, sRowBuf, 0, rowBytes);
                        Marshal.Copy(dPtr, dRowBuf, 0, rowBytes);

                        int mRow = y * maskStride;
                        bool rowDirty = false;
                        for (int x = 0; x < rw; x++)
                        {
                            int si = x * 4;
                            int sa = sRowBuf[si + 3];
                            if (sa == 0) continue;

                            if (maskMode != 0)
                            {
                                int ma = maskBytes[mRow + si + 3];
                                if (maskMode == 2) ma = 255 - ma;
                                if (ma == 0) continue;
                                if (ma < 255) sa = (sa * ma + 127) / 255;
                                if (sa == 0) continue;
                            }

                            int sb = sRowBuf[si];
                            int sgv = sRowBuf[si + 1];
                            int sr = sRowBuf[si + 2];

                            // Premultiply source pixel
                            int psr = (sr * sa + 127) / 255;
                            int psg = (sgv * sa + 127) / 255;
                            int psb = (sb * sa + 127) / 255;

                            int db = dRowBuf[si];
                            int dg = dRowBuf[si + 1];
                            int dr = dRowBuf[si + 2];
                            int da = dRowBuf[si + 3];

                            int outR, outG, outB, outA;
                            if (blend == RespectVSpriteBlendMode.Additive)
                            {
                                int lum = psr > psg ? (psr > psb ? psr : psb) : (psg > psb ? psg : psb);
                                if (lum == 0) continue;
                                outR = dr + psr; if (outR > 255) outR = 255;
                                outG = dg + psg; if (outG > 255) outG = 255;
                                outB = db + psb; if (outB > 255) outB = 255;
                                outA = da + lum - (da * lum) / 255;
                                int maxC = outR > outG ? (outR > outB ? outR : outB) : (outG > outB ? outG : outB);
                                if (outA < maxC) outA = maxC;
                                if (outA > 255) outA = 255;
                            }
                            else if (blend == RespectVSpriteBlendMode.Screen)
                            {
                                int lum = psr > psg ? (psr > psb ? psr : psb) : (psg > psb ? psg : psb);
                                if (lum == 0) continue;
                                outR = dr + psr - (dr * psr) / 255;
                                outG = dg + psg - (dg * psg) / 255;
                                outB = db + psb - (db * psb) / 255;
                                if (outR > 255) outR = 255;
                                if (outG > 255) outG = 255;
                                if (outB > 255) outB = 255;
                                outA = da + lum - (da * lum) / 255;
                                int maxC = outR > outG ? (outR > outB ? outR : outB) : (outG > outB ? outG : outB);
                                if (outA < maxC) outA = maxC;
                                if (outA > 255) outA = 255;
                            }
                            else
                            {
                                // Standard premultiplied SourceOver (for masked normal layers)
                                int invA = 255 - sa;
                                outR = psr + (dr * invA + 127) / 255;
                                outG = psg + (dg * invA + 127) / 255;
                                outB = psb + (db * invA + 127) / 255;
                                outA = sa + (da * invA + 127) / 255;
                                if (outA > 255) outA = 255;
                                if (outR > outA) outR = outA;
                                if (outG > outA) outG = outA;
                                if (outB > outA) outB = outA;
                            }

                            dRowBuf[si] = (byte)outB;
                            dRowBuf[si + 1] = (byte)outG;
                            dRowBuf[si + 2] = (byte)outR;
                            dRowBuf[si + 3] = (byte)outA;
                            rowDirty = true;
                        }

                        if (rowDirty)
                        {
                            Marshal.Copy(dRowBuf, 0, dPtr, rowBytes);
                        }
                    }
                }
                finally
                {
                    target.UnlockBits(dData);
                    srcBmp.UnlockBits(sData);
                }
            }
        }

        private void DrawUnityMaskSprite(
            Graphics g,
            RespectVSpriteMask mask,
            float cx,
            float cy,
            float scale)
        {
            if (mask == null || mask.Bitmap == null) return;
            float effSx = mask.ScaleX;
            float effSy = mask.ScaleY;
            if (mask.W * Math.Abs(effSx) <= 0.1f || mask.H * Math.Abs(effSy) <= 0.1f) return;

            float lx0 = -mask.PivotX * mask.W * effSx;
            float lx1 = (1f - mask.PivotX) * mask.W * effSx;
            float lyBot = -mask.PivotY * mask.H * effSy;
            float lyTop = (1f - mask.PivotY) * mask.H * effSy;

            float cos = 1f, sin = 0f;
            if (Math.Abs(mask.RotZ) > 0.05f)
            {
                double rad = mask.RotZ * (Math.PI / 180.0);
                cos = (float)Math.Cos(rad);
                sin = (float)Math.Sin(rad);
            }

            _destPoints[0] = new PointF(cx + (mask.X + lx0 * cos - lyTop * sin) * scale, cy - (mask.Y + lx0 * sin + lyTop * cos) * scale);
            _destPoints[1] = new PointF(cx + (mask.X + lx1 * cos - lyTop * sin) * scale, cy - (mask.Y + lx1 * sin + lyTop * cos) * scale);
            _destPoints[2] = new PointF(cx + (mask.X + lx0 * cos - lyBot * sin) * scale, cy - (mask.Y + lx0 * sin + lyBot * cos) * scale);

            var src = new RectangleF(0f, 0f, mask.Bitmap.Width, mask.Bitmap.Height);
            g.DrawImage(mask.Bitmap, _destPoints, src, GraphicsUnit.Pixel, _tileFlipAttributes);
        }

        private ImageAttributes PrepareUnitySpriteAttributes(RespectVSpriteLayer layer, float alpha)
        {
            if (alpha >= 0.995f && !layer.HasRgbTint)
            {
                return _tileFlipAttributes;
            }
            _tintMatrix.Matrix00 = layer.ColorR;
            _tintMatrix.Matrix11 = layer.ColorG;
            _tintMatrix.Matrix22 = layer.ColorB;
            _tintMatrix.Matrix33 = alpha;
            _tintAttributes.SetColorMatrix(_tintMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
            return _tintAttributes;
        }

        private void DrawUnitySprite(
            Graphics g,
            RespectVSpriteLayer layer,
            float cx,
            float cy,
            float scale,
            float extraAlpha)
        {
            if (layer == null || layer.Bitmap == null) return;
            float alpha = layer.Alpha * extraAlpha;
            if (alpha <= 0.01f) return;

            float effSx = layer.ScaleX * (layer.FlipX ? -1f : 1f);
            float effSy = layer.ScaleY * (layer.FlipY ? -1f : 1f);
            float drawW = layer.W;
            float drawH = layer.StretchFullHeight
                ? (1080f / Math.Max(0.001f, Math.Abs(effSy)))
                : layer.H;
            if (drawW * Math.Abs(effSx) <= 0.1f || drawH * Math.Abs(effSy) <= 0.1f) return;
            if (drawW * Math.Abs(effSx) * scale < 0.5f || drawH * Math.Abs(effSy) * scale < 0.5f) return;

            ImageAttributes attrs = PrepareUnitySpriteAttributes(layer, alpha);

            if (layer.DrawMode == 1 || layer.DrawMode == 2)
            {
                GraphicsState saved = g.Save();
                try
                {
                    float originY = layer.StretchFullHeight ? 0f : layer.Y;
                    float pivY = layer.StretchFullHeight ? 0.5f : layer.PivotY;
                    g.TranslateTransform(cx + layer.X * scale, cy - originY * scale);
                    if (Math.Abs(layer.RotZ) > 0.05f)
                    {
                        g.RotateTransform(-layer.RotZ);
                    }
                    g.ScaleTransform(effSx * scale, effSy * scale);
                    g.TranslateTransform(-layer.PivotX * drawW, -(1f - pivY) * drawH);

                    if (layer.DrawMode == 1)
                    {
                        DrawUnityNineSliceLocal(g, layer.Bitmap, drawW, drawH, layer.BorderLeft, layer.BorderTop, layer.BorderRight, layer.BorderBottom, attrs);
                    }
                    else
                    {
                        DrawUnityTiledLocal(g, layer.Bitmap, drawW, drawH, attrs);
                    }
                }
                finally
                {
                    g.Restore(saved);
                }
                return;
            }

            float lx0 = -layer.PivotX * drawW * effSx;
            float lx1 = (1f - layer.PivotX) * drawW * effSx;
            float lyBot, lyTop;
            if (layer.StretchFullHeight)
            {
                lyTop = 540f - layer.Y;
                lyBot = -540f - layer.Y;
            }
            else
            {
                lyBot = -layer.PivotY * drawH * effSy;
                lyTop = (1f - layer.PivotY) * drawH * effSy;
            }

            float cos = 1f, sin = 0f;
            if (Math.Abs(layer.RotZ) > 0.05f)
            {
                double rad = layer.RotZ * (Math.PI / 180.0);
                cos = (float)Math.Cos(rad);
                sin = (float)Math.Sin(rad);
            }

            _destPoints[0] = new PointF(cx + (layer.X + lx0 * cos - lyTop * sin) * scale, cy - (layer.Y + lx0 * sin + lyTop * cos) * scale);
            _destPoints[1] = new PointF(cx + (layer.X + lx1 * cos - lyTop * sin) * scale, cy - (layer.Y + lx1 * sin + lyTop * cos) * scale);
            _destPoints[2] = new PointF(cx + (layer.X + lx0 * cos - lyBot * sin) * scale, cy - (layer.Y + lx0 * sin + lyBot * cos) * scale);

            var src = new RectangleF(0f, 0f, layer.Bitmap.Width, layer.Bitmap.Height);
            g.DrawImage(layer.Bitmap, _destPoints, src, GraphicsUnit.Pixel, attrs);
        }

        private static void DrawUnityNineSliceLocal(
            Graphics g,
            Bitmap bmp,
            float dstW,
            float dstH,
            float borderL,
            float borderT,
            float borderR,
            float borderB,
            ImageAttributes attrs)
        {
            float srcW = bmp.Width;
            float srcH = bmp.Height;
            float sl = Math.Max(0f, Math.Min(srcW, borderL));
            float sr = Math.Max(0f, Math.Min(srcW - sl, borderR));
            float st = Math.Max(0f, Math.Min(srcH, borderT));
            float sb = Math.Max(0f, Math.Min(srcH - st, borderB));

            if (sl <= 0.1f && sr <= 0.1f && st <= 0.1f && sb <= 0.1f)
            {
                var pts = new[]
                {
                    new PointF(0f, 0f),
                    new PointF(dstW, 0f),
                    new PointF(0f, dstH)
                };
                g.DrawImage(bmp, pts, new RectangleF(0f, 0f, srcW, srcH), GraphicsUnit.Pixel, attrs);
                return;
            }

            float dl = sl, dr = sr, dt = st, db = sb;
            if (dl + dr > dstW && dl + dr > 0.1f)
            {
                float k = dstW / (dl + dr);
                dl *= k;
                dr *= k;
            }
            if (dt + db > dstH && dt + db > 0.1f)
            {
                float k = dstH / (dt + db);
                dt *= k;
                db *= k;
            }

            float[] sx = { 0f, sl, srcW - sr, srcW };
            float[] sy = { 0f, st, srcH - sb, srcH };
            float[] dx = { 0f, dl, dstW - dr, dstW };
            float[] dy = { 0f, dt, dstH - db, dstH };

            var pts3 = new PointF[3];
            for (int r = 0; r < 3; r++)
            {
                float sh = sy[r + 1] - sy[r];
                float dh = dy[r + 1] - dy[r];
                if (sh <= 0.05f || dh <= 0.05f) continue;
                for (int c = 0; c < 3; c++)
                {
                    float sw = sx[c + 1] - sx[c];
                    float dw = dx[c + 1] - dx[c];
                    if (sw <= 0.05f || dw <= 0.05f) continue;
                    pts3[0] = new PointF(dx[c], dy[r]);
                    pts3[1] = new PointF(dx[c + 1], dy[r]);
                    pts3[2] = new PointF(dx[c], dy[r + 1]);
                    g.DrawImage(bmp, pts3, new RectangleF(sx[c], sy[r], sw, sh), GraphicsUnit.Pixel, attrs);
                }
            }
        }

        private static void DrawUnityTiledLocal(
            Graphics g,
            Bitmap bmp,
            float dstW,
            float dstH,
            ImageAttributes attrs)
        {
            float tw = Math.Max(1f, bmp.Width);
            float th = Math.Max(1f, bmp.Height);
            int maxCols = Math.Min(64, (int)Math.Ceiling(dstW / tw));
            int maxRows = Math.Min(64, (int)Math.Ceiling(dstH / th));
            var pts3 = new PointF[3];
            for (int r = 0; r < maxRows; r++)
            {
                float y0 = r * th;
                float ch = Math.Min(th, dstH - y0);
                if (ch <= 0.05f) break;
                for (int c = 0; c < maxCols; c++)
                {
                    float x0 = c * tw;
                    float cw = Math.Min(tw, dstW - x0);
                    if (cw <= 0.05f) break;
                    pts3[0] = new PointF(x0, y0);
                    pts3[1] = new PointF(x0 + cw, y0);
                    pts3[2] = new PointF(x0, y0 + ch);
                    g.DrawImage(bmp, pts3, new RectangleF(0f, 0f, cw, ch), GraphicsUnit.Pixel, attrs);
                }
            }
        }

        private void DrawBitmapUnclipped(Graphics g, Bitmap bmp, RectangleF dest, float alpha)
        {
            if (bmp == null || dest.Width <= 0.5f || dest.Height <= 0.5f || alpha <= 0.01f) return;
            if (alpha >= 0.995f)
            {
                g.DrawImage(bmp, dest.X, dest.Y, dest.Width, dest.Height);
            }
            else
            {
                _opacityMatrix.Matrix33 = alpha;
                _opacityAttributes.SetColorMatrix(_opacityMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                g.DrawImage(
                    bmp,
                    Rectangle.Round(dest),
                    0,
                    0,
                    bmp.Width,
                    bmp.Height,
                    GraphicsUnit.Pixel,
                    _opacityAttributes);
            }
        }

        private void BlitBgaWithUnderlayComposite(
            Graphics g,
            RectangleF vp,
            Bitmap bga,
            int bgaFrameVersion,
            Bitmap underlay,
            int underlayLocalX,
            int underlayLocalY,
            int dimAlpha,
            bool isSkinned)
        {
            int vpW = Math.Max(1, (int)Math.Ceiling(vp.Width));
            int vpH = Math.Max(1, (int)Math.Ceiling(vp.Height));
            bool canReuse = bgaFrameVersion > 0 &&
                _bgaBackdropComposite != null &&
                ReferenceEquals(_bgaCompositeSourceRef, bga) &&
                ReferenceEquals(_bgaCompositeUnderlayRef, underlay) &&
                _bgaCompositeVersion == bgaFrameVersion &&
                _bgaCompositeVpW == vpW &&
                _bgaCompositeVpH == vpH &&
                _bgaCompositeGearX == underlayLocalX &&
                _bgaCompositeGearY == underlayLocalY &&
                _bgaCompositeDimAlpha == dimAlpha &&
                _bgaCompositeIsSkinned == isSkinned;

            if (!canReuse)
            {
                bool fullRebuild = _bgaBackdropComposite == null ||
                    _bgaBackdropComposite.Width != vpW ||
                    _bgaBackdropComposite.Height != vpH ||
                    !ReferenceEquals(_bgaCompositeUnderlayRef, underlay) ||
                    _bgaCompositeGearX != underlayLocalX ||
                    _bgaCompositeGearY != underlayLocalY ||
                    _bgaCompositeIsSkinned != isSkinned;

                if (fullRebuild)
                {
                    if (_bgaBackdropComposite == null || _bgaBackdropComposite.Width != vpW || _bgaBackdropComposite.Height != vpH)
                    {
                        _bgaBackdropComposite?.Dispose();
                        _bgaBackdropComposite = new Bitmap(vpW, vpH, PixelFormat.Format32bppPArgb);
                    }

                    using (Graphics cg = Graphics.FromImage(_bgaBackdropComposite))
                    {
                        cg.CompositingQuality = CompositingQuality.HighSpeed;
                        cg.SmoothingMode = SmoothingMode.None;
                        cg.Clear(DJMaxEditor.UI.StudioDesignSystem.Void);
                        DrawBgaBackdrop(cg, new RectangleF(0f, 0f, vpW, vpH), bga, dimAlpha);
                        if (underlay != null)
                        {
                            cg.InterpolationMode = InterpolationMode.NearestNeighbor;
                            cg.DrawImageUnscaled(underlay, underlayLocalX, underlayLocalY);
                        }
                    }
                }
                else
                {
                    // Incremental video-frame update (30/60 Hz): only re-composite the centered
                    // 16:9 BGA band instead of alpha-blending the entire 860px-tall underlay.
                    RectangleF bgaDest = ComputeBgaDestRect(new RectangleF(0f, 0f, vpW, vpH), bga);
                    int bx = Math.Max(0, (int)Math.Floor(bgaDest.X));
                    int by = Math.Max(0, (int)Math.Floor(bgaDest.Y));
                    int bw = Math.Min(vpW - bx, (int)Math.Ceiling(bgaDest.Right) - bx);
                    int bh = Math.Min(vpH - by, (int)Math.Ceiling(bgaDest.Bottom) - by);
                    if (bw > 0 && bh > 0)
                    {
                        using (Graphics cg = Graphics.FromImage(_bgaBackdropComposite))
                        {
                            cg.CompositingQuality = CompositingQuality.HighSpeed;
                            cg.SmoothingMode = SmoothingMode.None;
                            cg.SetClip(new Rectangle(bx, by, bw, bh));
                            DrawBgaBackdrop(cg, new RectangleF(0f, 0f, vpW, vpH), bga, dimAlpha);
                            if (underlay != null)
                            {
                                Rectangle src = Rectangle.Intersect(
                                    new Rectangle(bx - underlayLocalX, by - underlayLocalY, bw, bh),
                                    new Rectangle(0, 0, underlay.Width, underlay.Height));
                                if (src.Width > 0 && src.Height > 0)
                                {
                                    cg.InterpolationMode = InterpolationMode.NearestNeighbor;
                                    cg.DrawImage(
                                        underlay,
                                        new Rectangle(src.X + underlayLocalX, src.Y + underlayLocalY, src.Width, src.Height),
                                        src,
                                        GraphicsUnit.Pixel);
                                }
                            }
                        }
                    }
                }

                _bgaCompositeSourceRef = bga;
                _bgaCompositeUnderlayRef = underlay;
                _bgaCompositeVersion = bgaFrameVersion;
                _bgaCompositeVpW = vpW;
                _bgaCompositeVpH = vpH;
                _bgaCompositeGearX = underlayLocalX;
                _bgaCompositeGearY = underlayLocalY;
                _bgaCompositeDimAlpha = dimAlpha;
                _bgaCompositeIsSkinned = isSkinned;
            }

            CompositingMode prevCompMode = g.CompositingMode;
            InterpolationMode prevInterp = g.InterpolationMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImageUnscaled(_bgaBackdropComposite, (int)Math.Round(vp.Left), (int)Math.Round(vp.Top));
            g.InterpolationMode = prevInterp;
            g.CompositingMode = prevCompMode;
        }

        private static RectangleF ComputeBgaDestRect(RectangleF vp, Bitmap bga)
        {
            if (bga == null || bga.Width <= 0 || bga.Height <= 0) return RectangleF.Empty;
            float scale = Math.Min(vp.Width / bga.Width, vp.Height / bga.Height);
            float w = bga.Width * scale;
            float h = bga.Height * scale;
            return new RectangleF(
                vp.Left + (vp.Width - w) * 0.5f,
                vp.Top + (vp.Height - h) * 0.5f,
                w,
                h);
        }

        private void DrawBgaBackdrop(Graphics g, RectangleF vp, Bitmap bga, int dimAlpha)
        {
            RectangleF dest = ComputeBgaDestRect(vp, bga);
            if (dest.Width <= 0f || dest.Height <= 0f) return;

            int dstW = (int)Math.Round(dest.Width);
            int dstH = (int)Math.Round(dest.Height);
            CompositingMode prevComp = g.CompositingMode;
            InterpolationMode prevInterp = g.InterpolationMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            if (Math.Abs(dstW - bga.Width) <= 1 && Math.Abs(dstH - bga.Height) <= 1)
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImageUnscaled(bga, (int)Math.Round(dest.X), (int)Math.Round(dest.Y));
            }
            else
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(bga, dest);
            }
            g.InterpolationMode = prevInterp;
            g.CompositingMode = prevComp;

            if (dimAlpha > 0)
            {
                if (_bgaDimBrush == null || _bgaDimBrushAlpha != dimAlpha)
                {
                    _bgaDimBrush?.Dispose();
                    _bgaDimBrush = new SolidBrush(Color.FromArgb(dimAlpha, 0, 0, 0));
                    _bgaDimBrushAlpha = dimAlpha;
                }
                g.FillRectangle(_bgaDimBrush, dest);
            }
        }

        private VsrgLaneSpec FindPrimaryLaneAtDisplayColumn(VsrgModeProfile profile, int displayCol)
        {
            int cols = profile.VisualColumnCount;
            for (int i = 0; i < profile.Lanes.Count; i++)
            {
                VsrgLaneSpec lane = profile.Lanes[i];
                if (!lane.IsOverlay && lane.ColumnSpan == 1)
                {
                    if (MapDisplayColumn(lane.ColumnStart, 1, cols) == displayCol)
                    {
                        return lane;
                    }
                }
            }
            return null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DisposeGearLayerCaches();
            DisposeVectorCaches();
            DisposeCoolbombCache();
            DisposeNoteCache();
            DisposeHudSpriteCache();
            _outerMeasureBrush.Dispose();
            _skinnedHeaderBrush.Dispose();
            _hudMetaBrush.Dispose();
            _comboShadowBrush.Dispose();
            _laneCoverBrush.Dispose();
            if (_cachedAccentBrush != null) _cachedAccentBrush.Dispose();
            if (_cachedComboBrush != null) _cachedComboBrush.Dispose();
            if (_cachedSkinnedSepPen != null) _cachedSkinnedSepPen.Dispose();
            _hudBadgeFont.Dispose();
            _hudMetaFont.Dispose();
            _measureFont.Dispose();
            _keyLabelFont.Dispose();
            _comboFont.Dispose();
            _nearFormat.Dispose();
            _centerFormat.Dispose();
            _rightFormat.Dispose();
            _bgaBackdropComposite?.Dispose();
            _bgaBackdropComposite = null;
            _bgaCompositeSourceRef = null;
            _bgaCompositeUnderlayRef = null;
            _bgaDimBrush?.Dispose();
            _bgaDimBrush = null;
            _bgaDimBrushAlpha = -1;
            _opacityAttributes.Dispose();
            _tintAttributes.Dispose();
            _tileFlipAttributes.Dispose();
            _skins.Dispose();
        }

        private sealed class VsrgVisualPalette
        {
            public Color GearBackground;
            public Color HeaderFill;
            public Color ReceptorDeck;
            public Color LaneAlternateTint;
            public Color CenterLaneTint;
            public Color SideKeyLaneTint;
            public Color LaneDivider;
            public Color CenterSplitDivider;
            public Color MeasureLine;
            public Color BeatLine;
            public Color JudgeLineColor;
            public Color GearFrameAccent;
            public Color GearOuterBorder;
            public Color HudAccent;
            public int BgaDimAlpha;

            private SolidBrush _gearBackgroundBrush;
            private SolidBrush _headerFillBrush;
            private SolidBrush _laneAlternateTintBrush;
            private SolidBrush _centerLaneTintBrush;
            private SolidBrush _sideKeyLaneTintBrush;
            private Pen _laneDividerPen;
            private Pen _centerSplitDividerPen;
            private Pen _measureLinePen;
            private Pen _beatLinePen;
            private Pen _gearFrameAccentPen12;
            private Pen _gearFrameAccentPen20;
            private Pen _gearOuterBorderPen;

            public SolidBrush GearBackgroundBrush => _gearBackgroundBrush ?? (_gearBackgroundBrush = new SolidBrush(GearBackground));
            public SolidBrush HeaderFillBrush => _headerFillBrush ?? (_headerFillBrush = new SolidBrush(HeaderFill));
            public SolidBrush LaneAlternateTintBrush => _laneAlternateTintBrush ?? (_laneAlternateTintBrush = new SolidBrush(LaneAlternateTint));
            public SolidBrush CenterLaneTintBrush => _centerLaneTintBrush ?? (_centerLaneTintBrush = new SolidBrush(CenterLaneTint));
            public SolidBrush SideKeyLaneTintBrush => _sideKeyLaneTintBrush ?? (_sideKeyLaneTintBrush = new SolidBrush(SideKeyLaneTint));
            public Pen LaneDividerPen => _laneDividerPen ?? (_laneDividerPen = new Pen(LaneDivider, 1f));
            public Pen CenterSplitDividerPen => _centerSplitDividerPen ?? (_centerSplitDividerPen = new Pen(CenterSplitDivider, 1.5f));
            public Pen MeasureLinePen => _measureLinePen ?? (_measureLinePen = new Pen(MeasureLine, 1.25f));
            public Pen BeatLinePen => _beatLinePen ?? (_beatLinePen = new Pen(BeatLine, 1f));
            public Pen GearFrameAccentPen12 => _gearFrameAccentPen12 ?? (_gearFrameAccentPen12 = new Pen(GearFrameAccent, 1.2f));
            public Pen GearFrameAccentPen20 => _gearFrameAccentPen20 ?? (_gearFrameAccentPen20 = new Pen(GearFrameAccent, 2f));
            public Pen GearOuterBorderPen => _gearOuterBorderPen ?? (_gearOuterBorderPen = new Pen(GearOuterBorder, 1.5f));

            private Color _whitePrimary, _whiteHighlight;
            private Color _bluePrimary, _blueHighlight;
            private Color _yellowPrimary, _yellowHighlight;
            private Color _redFxPrimary, _redFxHighlight;
            private Color _sideCyanPrimary, _sideCyanHighlight;
            private Color _sideOrangePrimary, _sideOrangeHighlight;
            private Color _ezPinkPrimary, _ezPinkHighlight;
            private Color _ezGreenPrimary, _ezGreenHighlight;

            public Color PrimaryColor(VsrgLaneColorSlot slot)
            {
                switch (slot)
                {
                    case VsrgLaneColorSlot.Blue: return _bluePrimary;
                    case VsrgLaneColorSlot.Yellow: return _yellowPrimary;
                    case VsrgLaneColorSlot.RedFx: return _redFxPrimary;
                    case VsrgLaneColorSlot.SideCyan: return _sideCyanPrimary;
                    case VsrgLaneColorSlot.SideOrange: return _sideOrangePrimary;
                    case VsrgLaneColorSlot.EzPink: return _ezPinkPrimary;
                    case VsrgLaneColorSlot.EzGreen: return _ezGreenPrimary;
                    default: return _whitePrimary;
                }
            }

            public Color HighlightColor(VsrgLaneColorSlot slot)
            {
                switch (slot)
                {
                    case VsrgLaneColorSlot.Blue: return _blueHighlight;
                    case VsrgLaneColorSlot.Yellow: return _yellowHighlight;
                    case VsrgLaneColorSlot.RedFx: return _redFxHighlight;
                    case VsrgLaneColorSlot.SideCyan: return _sideCyanHighlight;
                    case VsrgLaneColorSlot.SideOrange: return _sideOrangeHighlight;
                    case VsrgLaneColorSlot.EzPink: return _ezPinkHighlight;
                    case VsrgLaneColorSlot.EzGreen: return _ezGreenHighlight;
                    default: return _whiteHighlight;
                }
            }

            private static readonly VsrgVisualPalette RespectV = new VsrgVisualPalette
            {
                GearBackground = Color.FromArgb(236, 10, 14, 24),
                HeaderFill = Color.FromArgb(245, 16, 22, 36),
                ReceptorDeck = Color.FromArgb(245, 13, 18, 30),
                LaneAlternateTint = Color.FromArgb(22, 120, 175, 255),
                CenterLaneTint = Color.FromArgb(26, 255, 200, 56),
                SideKeyLaneTint = Color.FromArgb(26, 255, 72, 110),
                LaneDivider = Color.FromArgb(65, 90, 120, 165),
                CenterSplitDivider = Color.FromArgb(145, 95, 195, 255),
                MeasureLine = Color.FromArgb(115, 185, 215, 245),
                BeatLine = Color.FromArgb(38, 145, 175, 215),
                JudgeLineColor = Color.FromArgb(255, 78, 224, 255),
                GearFrameAccent = Color.FromArgb(220, 62, 198, 255),
                GearOuterBorder = Color.FromArgb(180, 48, 72, 110),
                HudAccent = Color.FromArgb(255, 96, 224, 255),
                BgaDimAlpha = 165,
                _whitePrimary = Color.FromArgb(255, 216, 226, 240),
                _whiteHighlight = Color.FromArgb(255, 255, 255, 255),
                _bluePrimary = Color.FromArgb(255, 48, 166, 255),
                _blueHighlight = Color.FromArgb(255, 168, 232, 255),
                _yellowPrimary = Color.FromArgb(255, 255, 192, 42),
                _yellowHighlight = Color.FromArgb(255, 255, 242, 168),
                _redFxPrimary = Color.FromArgb(255, 255, 52, 86),
                _redFxHighlight = Color.FromArgb(255, 255, 168, 182),
                _sideCyanPrimary = Color.FromArgb(255, 32, 214, 255),
                _sideCyanHighlight = Color.FromArgb(255, 175, 246, 255),
                _sideOrangePrimary = Color.FromArgb(255, 255, 142, 46),
                _sideOrangeHighlight = Color.FromArgb(255, 255, 218, 162),
                _ezPinkPrimary = Color.FromArgb(255, 255, 76, 158),
                _ezPinkHighlight = Color.FromArgb(255, 255, 190, 224),
                _ezGreenPrimary = Color.FromArgb(255, 52, 230, 125),
                _ezGreenHighlight = Color.FromArgb(255, 180, 255, 210)
            };

            private static readonly VsrgVisualPalette Trilogy = new VsrgVisualPalette
            {
                GearBackground = Color.FromArgb(238, 11, 14, 26),
                HeaderFill = Color.FromArgb(245, 22, 25, 42),
                ReceptorDeck = Color.FromArgb(245, 16, 19, 34),
                LaneAlternateTint = Color.FromArgb(20, 150, 175, 235),
                CenterLaneTint = Color.FromArgb(28, 255, 185, 55),
                SideKeyLaneTint = Color.FromArgb(26, 235, 95, 75),
                LaneDivider = Color.FromArgb(72, 115, 130, 172),
                CenterSplitDivider = Color.FromArgb(155, 228, 185, 92),
                MeasureLine = Color.FromArgb(115, 225, 205, 155),
                BeatLine = Color.FromArgb(38, 165, 165, 195),
                JudgeLineColor = Color.FromArgb(255, 255, 206, 86),
                GearFrameAccent = Color.FromArgb(220, 212, 168, 76),
                GearOuterBorder = Color.FromArgb(185, 98, 86, 58),
                HudAccent = Color.FromArgb(255, 255, 214, 108),
                BgaDimAlpha = 170,
                _whitePrimary = Color.FromArgb(255, 220, 226, 238),
                _whiteHighlight = Color.FromArgb(255, 255, 255, 255),
                _bluePrimary = Color.FromArgb(255, 46, 128, 255),
                _blueHighlight = Color.FromArgb(255, 165, 212, 255),
                _yellowPrimary = Color.FromArgb(255, 255, 178, 32),
                _yellowHighlight = Color.FromArgb(255, 255, 238, 156),
                _redFxPrimary = Color.FromArgb(255, 240, 66, 78),
                _redFxHighlight = Color.FromArgb(255, 255, 178, 182),
                _sideCyanPrimary = Color.FromArgb(255, 58, 198, 245),
                _sideCyanHighlight = Color.FromArgb(255, 185, 242, 255),
                _sideOrangePrimary = Color.FromArgb(255, 255, 156, 52),
                _sideOrangeHighlight = Color.FromArgb(255, 255, 224, 165),
                _ezPinkPrimary = Color.FromArgb(255, 242, 74, 146),
                _ezPinkHighlight = Color.FromArgb(255, 255, 186, 216),
                _ezGreenPrimary = Color.FromArgb(255, 72, 225, 120),
                _ezGreenHighlight = Color.FromArgb(255, 190, 255, 212)
            };

            private static readonly VsrgVisualPalette Ez2On = new VsrgVisualPalette
            {
                GearBackground = Color.FromArgb(242, 7, 9, 16),
                HeaderFill = Color.FromArgb(248, 12, 16, 26),
                ReceptorDeck = Color.FromArgb(248, 10, 12, 20),
                LaneAlternateTint = Color.FromArgb(18, 95, 165, 235),
                CenterLaneTint = Color.FromArgb(24, 48, 232, 118),
                SideKeyLaneTint = Color.FromArgb(26, 255, 68, 154),
                LaneDivider = Color.FromArgb(62, 85, 108, 148),
                CenterSplitDivider = Color.FromArgb(145, 255, 82, 132),
                MeasureLine = Color.FromArgb(120, 175, 195, 225),
                BeatLine = Color.FromArgb(35, 120, 145, 185),
                JudgeLineColor = Color.FromArgb(255, 255, 58, 108),
                GearFrameAccent = Color.FromArgb(220, 68, 188, 255),
                GearOuterBorder = Color.FromArgb(185, 52, 72, 106),
                HudAccent = Color.FromArgb(255, 82, 225, 255),
                BgaDimAlpha = 180,
                _whitePrimary = Color.FromArgb(255, 230, 238, 248),
                _whiteHighlight = Color.FromArgb(255, 255, 255, 255),
                _bluePrimary = Color.FromArgb(255, 36, 198, 255),
                _blueHighlight = Color.FromArgb(255, 180, 242, 255),
                _yellowPrimary = Color.FromArgb(255, 255, 206, 48),
                _yellowHighlight = Color.FromArgb(255, 255, 246, 175),
                _redFxPrimary = Color.FromArgb(255, 255, 58, 98),
                _redFxHighlight = Color.FromArgb(255, 255, 176, 192),
                _sideCyanPrimary = Color.FromArgb(255, 36, 220, 255),
                _sideCyanHighlight = Color.FromArgb(255, 180, 248, 255),
                _sideOrangePrimary = Color.FromArgb(255, 255, 145, 52),
                _sideOrangeHighlight = Color.FromArgb(255, 255, 222, 168),
                _ezPinkPrimary = Color.FromArgb(255, 255, 62, 152),
                _ezPinkHighlight = Color.FromArgb(255, 255, 194, 226),
                _ezGreenPrimary = Color.FromArgb(255, 42, 232, 118),
                _ezGreenHighlight = Color.FromArgb(255, 188, 255, 214)
            };

            public static VsrgVisualPalette For(VsrgGameStyle style)
            {
                switch (style)
                {
                    case VsrgGameStyle.DjmaxTrilogy: return Trilogy;
                    case VsrgGameStyle.Ez2OnReboot: return Ez2On;
                    default: return RespectV;
                }
            }
        }
    }
}
