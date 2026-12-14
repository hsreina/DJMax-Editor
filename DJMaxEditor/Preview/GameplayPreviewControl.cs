using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.DJMax;
using DJMaxEditor.Editor;
using DJMaxEditor.Files.Tech;
using DJMaxEditor.Modes;
using DJMaxEditor.UI;
using DJMaxEditor.Video;

namespace DJMaxEditor.Preview
{
    public sealed class GameplayPreviewControl : Control
    {
        private EditorDocumentContext _document;
        private GameplayPreviewProjection _projection;
        private GameplayPreviewFrame _frame;
        private GameplayPreviewProfile _profile = GameplayPreviewProfile.Generic;
        private TechnikaScrollDirection _scrollDirection = TechnikaScrollDirection.Clockwise;
        private readonly TechnikaPlayfieldRenderer _technikaRenderer =
            new TechnikaPlayfieldRenderer();
        private readonly VsrgPlayfieldRenderer _vsrgRenderer =
            new VsrgPlayfieldRenderer();
        private readonly CyclonPlayfieldRenderer _cyclonRenderer =
            new CyclonPlayfieldRenderer();
        private RespectVSkinCatalog _respectVSkinCatalog;
        private string _vsrgGearSkinId = RespectVSkinDescriptor.AutoId;
        private string _vsrgNoteSkinId = RespectVSkinDescriptor.AutoId;
        private string _vsrgCoolbombSkinId = RespectVSkinDescriptor.AutoId;
        private string _vsrgJudgementSkinId = RespectVSkinDescriptor.AutoId;
        private string _vsrgComboSkinId = RespectVSkinDescriptor.AutoId;
        private VsrgGameStyle? _vsrgGameStyleOverride;
        private int? _vsrgKeyCountOverride;
        private double _exactNativeTick;
        private readonly BgaPlayer _bga = new BgaPlayer();
        private readonly BgaClockMap _bgaClock = new BgaClockMap();
        private readonly SolidBrush _bgaDimBrush = new SolidBrush(Color.FromArgb(180, 0, 0, 0));
        private readonly SolidBrush _genericDeckBrush = new SolidBrush(StudioDesignSystem.Deck);
        private readonly Pen _genericBorderPen = new Pen(StudioDesignSystem.Border);
        private readonly Pen _genericLanePen = new Pen(Color.FromArgb(100, StudioDesignSystem.Border));
        private readonly Pen _genericGlowPen = new Pen(Color.FromArgb(58, StudioDesignSystem.BeatViolet), 8f);
        private readonly Pen _genericLinePen = new Pen(StudioDesignSystem.BeatViolet, 2f);
        private readonly SolidBrush _genericActiveBrush = new SolidBrush(StudioDesignSystem.PulseCyan);
        private readonly SolidBrush _genericMutedBrush = new SolidBrush(StudioDesignSystem.Muted);
        private readonly SolidBrush _voidBrush = new SolidBrush(StudioDesignSystem.Void);
        private readonly DibBackBuffer _backBuffer = new DibBackBuffer();
        private bool _backBufferInitialized;
        private Rectangle _lastTechnikaDirtyRect;
        private Bitmap _genericBgaComposite;
        private Image _genericBgaSourceRef;
        private int _genericBgaVersion;
        private int _genericBgaVpW;
        private int _genericBgaVpH;
        private bool _bgaEnabled = true;
        private int _bgaAttachGeneration;
        private CancellationTokenSource _bgaAttachCts;
        private string _bgaPath;

        public GameplayPreviewControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.ResizeRedraw |
                ControlStyles.UserPaint,
                true);
            BackColor = StudioDesignSystem.Void;
            Dock = DockStyle.Fill;
            MinimumSize = new Size(320, 220);
            TabStop = true;

            // The persisted sprite style applies from construction so the preview draws the
            // owner's chosen set before any document is bound; the form's dropdown re-sends
            // the same id harmlessly when it initialises.
            SpriteStyleId = FeatureFlags.PreviewSpriteStyleId;
            TechnikaStageThemeId = FeatureFlags.PreviewTechnikaThemeId;
            _vsrgGearSkinId = FeatureFlags.PreviewVsrgGearSkinId;
            _vsrgNoteSkinId = FeatureFlags.PreviewVsrgNoteSkinId;
            _vsrgCoolbombSkinId = FeatureFlags.PreviewVsrgCoolbombSkinId;
            _vsrgJudgementSkinId = FeatureFlags.PreviewVsrgJudgementSkinId;
            _vsrgComboSkinId = FeatureFlags.PreviewVsrgComboSkinId;
        }

        public EditorDocumentContext Document
        {
            get { return _document; }
        }

        public GameplayPreviewProfile Profile
        {
            get { return _profile; }
        }

        /// <summary>
        /// The TECHNIKA scroll-direction effector. Changing it re-projects the chart -
        /// note positions, scanlines, hold bodies and the approach glow all read the one
        /// direction - so it rebuilds the projection like a profile change does.
        /// </summary>
        public TechnikaScrollDirection ScrollDirection
        {
            get { return _scrollDirection; }
            set
            {
                if (_scrollDirection == value) return;
                _scrollDirection = value;
                RebuildProjection();
            }
        }

        /// <summary>The note-series effector (fade in / fade out), applied per paint from
        /// each note's distance to the sweep.</summary>
        internal TechnikaNoteFader NoteFader
        {
            get { return _technikaRenderer.NoteFader; }
            set
            {
                if (_technikaRenderer.NoteFader == value) return;
                _technikaRenderer.NoteFader = value;
                Invalidate();
            }
        }

        /// <summary>The timeline-series effector (blink / blind), applied per paint from
        /// the frame's musical phase.</summary>
        internal TechnikaLineEffector LineEffector
        {
            get { return _technikaRenderer.LineEffector; }
            set
            {
                if (_technikaRenderer.LineEffector == value) return;
                _technikaRenderer.LineEffector = value;
                Invalidate();
            }
        }

        /// <summary>"ARCADE SPRITES" or "PACKAGED GLYPHS" - which note set the TECHNIKA
        /// playfield resolved, for the panel header. A named style reports its own name
        /// (<c>T3 STAR #03</c>) instead.</summary>
        internal string SpriteSourceLabel
        {
            get { return _technikaRenderer.SpriteSourceLabel; }
        }

        internal string TechnikaStageThemeLabel
        {
            get { return _technikaRenderer.StageThemeLabel; }
        }

        internal string TechnikaStageThemeId
        {
            get { return _technikaRenderer.StageThemeId; }
            set
            {
                TechnikaStageThemeDescriptor desc = TechnikaStageThemeCatalog.Resolve(value);
                if (_technikaRenderer.SetStageTheme(desc))
                {
                    _backBufferInitialized = false;
                    _lastTechnikaDirtyRect = Rectangle.Empty;
                    Invalidate();
                }
            }
        }

        internal void ApplyTechnikaStageTheme(TechnikaStageThemeDescriptor descriptor)
        {
            if (_technikaRenderer.SetStageTheme(descriptor))
            {
                _backBufferInitialized = false;
                _lastTechnikaDirtyRect = Rectangle.Empty;
                Invalidate();
            }
        }

        /// <summary>
        /// The SPRITE SET choice, as a catalog style id. Resolving goes through the catalog
        /// rather than straight to the renderer so a persisted id that no longer matches
        /// anything on disk falls back to the same answer AUTO would give, instead of
        /// failing or rendering nothing.
        /// </summary>
        internal string SpriteStyleId
        {
            set
            {
                TechnikaSpriteStyle style = TechnikaSpriteCatalog.Resolve(value);
                if (_technikaRenderer.SetSpriteStyle(style))
                {
                    Invalidate();
                }
            }
        }

        /// <summary>The SPRITE SET choice when the caller already holds the resolved catalog
        /// entry (startup selection, catalog rebuild). Skips the persisted-id re-probe the
        /// setter above performs; sheets load lazily at the next paint.</summary>
        internal void ApplySpriteStyle(TechnikaSpriteStyle style)
        {
            if (_technikaRenderer.SetSpriteStyle(style))
            {
                Invalidate();
            }
        }

        /// <summary>The dropdown pick: the chosen set was decoded and pre-warmed on a loader
        /// thread, so this is the cheap swap. Returns true when ownership of <paramref name="sprites"/>
        /// was accepted; false when the id is unchanged so the caller can dispose the unused set.</summary>
        internal bool ApplySpriteStyle(TechnikaSpriteStyle style, TechnikaNoteSprites sprites)
        {
            if (_technikaRenderer.SetSpriteStyle(style, sprites))
            {
                Invalidate();
                return true;
            }
            return false;
        }

        /// <summary>The playback position the current frame was built at, or 0 before a
        /// document is bound. Surfaced in the header status line, which is where the
        /// floating overlay used to draw it.</summary>
        internal int CurrentTick
        {
            get { return _frame == null ? 0 : _frame.CurrentTick; }
        }

        /// <summary>
        /// The chart's scroll speed as a SWEEP-rate multiplier: notes never move
        /// from their authored scan positions; the scanline crosses the field at
        /// this many times the musical rate (BYTES attribute 1 = half, 2 = double).
        /// Hit states, the hit flash and the approach glow measure from the sweep,
        /// so they follow the faster line.
        /// </summary>
        public double ScrollSpeed
        {
            get { return _scrollSpeed; }
            set
            {
                double clamped = Math.Max(0.25, Math.Min(4.0, value));
                if (Math.Abs(_scrollSpeed - clamped) < 1e-9) return;
                _scrollSpeed = clamped;
                RefreshPlayback();
            }
        }
        private double _scrollSpeed = 1.0;

        public string ProjectionStatus
        {
            get
            {
                if (_profile == GameplayPreviewProfile.Vsrg && _document != null)
                {
                    return _vsrgRenderer.StatusSummary;
                }
                if (_profile == GameplayPreviewProfile.Cyclon && _document != null)
                {
                    return _cyclonRenderer.StatusSummary;
                }
                return _projection == null
                    ? "NO DOCUMENT"
                    : _projection.StatusLabel;
            }
        }

        public int DiagnosticCount
        {
            get { return _projection == null ? 0 : _projection.Diagnostics.Count; }
        }

        /// <summary>When true and a video is loaded, the BGA paints under the playfield notes.</summary>
        public bool BgaEnabled
        {
            get { return _bgaEnabled; }
            set
            {
                if (_bgaEnabled == value)
                {
                    return;
                }
                _bgaEnabled = value;
                if (_bgaEnabled)
                {
                    SyncBga(synchronous: true);
                }
                Invalidate();
            }
        }

        public bool BgaIsOpen
        {
            get { return _bga.IsOpen; }
        }

        public string BgaStatusText
        {
            get { return _bga.StatusText; }
        }

        public string BgaPath
        {
            get { return _bgaPath; }
        }

        public event EventHandler BgaChanged;
        public event EventHandler VsrgSettingsChanged;
        public event EventHandler CyclonSettingsChanged;

        public int CyclonSpeedIndex
        {
            get { return _cyclonRenderer.SpeedIndex; }
            set
            {
                int clamped = Math.Max(0, Math.Min(CyclonPlayfieldProjection.SpeedPresets.Length - 1, value));
                if (_cyclonRenderer.SpeedIndex == clamped) return;
                _cyclonRenderer.SpeedIndex = clamped;
                Invalidate();
                CyclonSettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public CyclonStageTheme CyclonStageTheme
        {
            get { return _cyclonRenderer.StageTheme; }
            set
            {
                if (_cyclonRenderer.StageTheme == value) return;
                _cyclonRenderer.StageTheme = value;
                _backBufferInitialized = false;
                Invalidate();
                CyclonSettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public CyclonNoteEffector CyclonNoteEffector
        {
            get { return _cyclonRenderer.NoteEffector; }
            set
            {
                if (_cyclonRenderer.NoteEffector == value) return;
                _cyclonRenderer.NoteEffector = value;
                Invalidate();
                CyclonSettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public bool CyclonMirror
        {
            get { return _cyclonRenderer.Mirror; }
            set
            {
                if (_cyclonRenderer.Mirror == value) return;
                _cyclonRenderer.Mirror = value;
                Invalidate();
                CyclonSettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public VsrgGameStyle? VsrgGameStyleOverride
        {
            get { return _vsrgGameStyleOverride; }
            set
            {
                if (_vsrgGameStyleOverride == value) return;
                _vsrgGameStyleOverride = value;
                RebuildVsrgProjection();
            }
        }

        public int? VsrgKeyCountOverride
        {
            get { return _vsrgKeyCountOverride; }
            set
            {
                if (_vsrgKeyCountOverride == value) return;
                _vsrgKeyCountOverride = value;
                RebuildVsrgProjection();
            }
        }

        public double VsrgHiSpeed
        {
            get { return _vsrgRenderer.HiSpeed; }
            set
            {
                double clamped = Math.Max(1.0, Math.Min(9.0, value));
                if (Math.Abs(_vsrgRenderer.HiSpeed - clamped) < 1e-6) return;
                _vsrgRenderer.HiSpeed = clamped;
                Invalidate();
                VsrgSettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public VsrgScrollMode VsrgScrollMode
        {
            get { return _vsrgRenderer.ScrollMode; }
            set
            {
                if (_vsrgRenderer.ScrollMode == value) return;
                _vsrgRenderer.ScrollMode = value;
                Invalidate();
                VsrgSettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public VsrgLaneCoverMode VsrgLaneCover
        {
            get { return _vsrgRenderer.LaneCover; }
            set
            {
                if (_vsrgRenderer.LaneCover == value) return;
                _vsrgRenderer.LaneCover = value;
                Invalidate();
                VsrgSettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public bool VsrgMirror
        {
            get { return _vsrgRenderer.Mirror; }
            set
            {
                if (_vsrgRenderer.Mirror == value) return;
                _vsrgRenderer.Mirror = value;
                Invalidate();
                VsrgSettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        internal VsrgModeProfile ActiveVsrgProfile
        {
            get { return _vsrgRenderer.Projection == null ? null : _vsrgRenderer.Projection.Profile; }
        }

        internal RespectVSkinCatalog RespectVSkinCatalog
        {
            get
            {
                if (_respectVSkinCatalog == null)
                {
                    _respectVSkinCatalog = RespectVSkinCatalog.Build();
                }
                return _respectVSkinCatalog;
            }
        }

        internal void ApplyVsrgSkinSelection(RespectVSkinKind kind, string skinId)
        {
            string normalized = string.IsNullOrWhiteSpace(skinId)
                ? RespectVSkinDescriptor.AutoId
                : skinId;
            switch (kind)
            {
                case RespectVSkinKind.Gear: _vsrgGearSkinId = normalized; break;
                case RespectVSkinKind.Note: _vsrgNoteSkinId = normalized; break;
                case RespectVSkinKind.Coolbomb: _vsrgCoolbombSkinId = normalized; break;
                case RespectVSkinKind.Judgement: _vsrgJudgementSkinId = normalized; break;
                case RespectVSkinKind.Combo: _vsrgComboSkinId = normalized; break;
            }
            if (_profile == GameplayPreviewProfile.Vsrg)
            {
                SyncVsrgSkinsForActiveStyle();
                Invalidate();
            }
        }

        internal void ApplyVsrgSkinSet(
            string gearId,
            string noteId,
            string coolbombId,
            string judgementId,
            string comboId)
        {
            _vsrgGearSkinId = string.IsNullOrWhiteSpace(gearId) ? RespectVSkinDescriptor.AutoId : gearId;
            _vsrgNoteSkinId = string.IsNullOrWhiteSpace(noteId) ? RespectVSkinDescriptor.AutoId : noteId;
            _vsrgCoolbombSkinId = string.IsNullOrWhiteSpace(coolbombId) ? RespectVSkinDescriptor.AutoId : coolbombId;
            _vsrgJudgementSkinId = string.IsNullOrWhiteSpace(judgementId) ? RespectVSkinDescriptor.AutoId : judgementId;
            _vsrgComboSkinId = string.IsNullOrWhiteSpace(comboId) ? RespectVSkinDescriptor.AutoId : comboId;
            if (_profile == GameplayPreviewProfile.Vsrg)
            {
                SyncVsrgSkinsForActiveStyle();
                Invalidate();
            }
        }

        private void SyncVsrgSkinsForActiveStyle()
        {
            VsrgGameStyle style = _vsrgRenderer.Projection != null
                ? _vsrgRenderer.Projection.Profile.GameStyle
                : (_vsrgGameStyleOverride ?? VsrgGameStyle.DjmaxRespectV);

            RespectVSkinCatalog cat = RespectVSkinCatalog;
            _vsrgRenderer.Skins.SetGear(cat.ResolveConcrete(RespectVSkinKind.Gear, _vsrgGearSkinId, style));
            _vsrgRenderer.Skins.SetNote(cat.ResolveConcrete(RespectVSkinKind.Note, _vsrgNoteSkinId, style));
            _vsrgRenderer.Skins.SetCoolbomb(cat.ResolveConcrete(RespectVSkinKind.Coolbomb, _vsrgCoolbombSkinId, style));
            _vsrgRenderer.Skins.SetJudgement(cat.ResolveConcrete(RespectVSkinKind.Judgement, _vsrgJudgementSkinId, style));
            _vsrgRenderer.Skins.SetCombo(cat.ResolveConcrete(RespectVSkinKind.Combo, _vsrgComboSkinId, style));
        }

        public void Bind(EditorDocumentContext document)
        {
            BindCore(document, _profile, _scrollSpeed);
        }

        internal void Bind(
            EditorDocumentContext document,
            GameplayPreviewProfile profile,
            double scrollSpeed)
        {
            BindCore(document, profile, Math.Max(0.25, Math.Min(4.0, scrollSpeed)));
        }

        private void BindCore(
            EditorDocumentContext document,
            GameplayPreviewProfile profile,
            double scrollSpeed)
        {
            if (_document != null)
            {
                _document.Model.Tracks.EventAdded -= ChartTopologyChanged;
                _document.Model.Tracks.EventRemoved -= ChartTopologyChanged;
                _document.UndoManager.OnUndoRedo -= DocumentUndoRedo;
            }

            _document = document;
            _profile = profile;
            _scrollSpeed = scrollSpeed;
            if (_document != null)
            {
                _document.Model.Tracks.EventAdded += ChartTopologyChanged;
                _document.Model.Tracks.EventRemoved += ChartTopologyChanged;
                _document.UndoManager.OnUndoRedo += DocumentUndoRedo;
                string title = _document.Model?.TechMetadata != null &&
                    !string.IsNullOrWhiteSpace(_document.Model.TechMetadata.Title)
                    ? _document.Model.TechMetadata.Title
                    : (!string.IsNullOrWhiteSpace(_document.SourcePath)
                        ? Path.GetFileNameWithoutExtension(_document.SourcePath)
                        : string.Empty);
                _technikaRenderer.SongTitle = title;
                _cyclonRenderer.SongTitle = title;
            }
            else
            {
                _technikaRenderer.SongTitle = string.Empty;
                _cyclonRenderer.SongTitle = string.Empty;
            }
            _backBufferInitialized = false;
            _lastTechnikaDirtyRect = Rectangle.Empty;
            RebuildProjection();
            AttachBgaForDocument(document);
        }

        public void SetProfile(GameplayPreviewProfile profile)
        {
            if (_profile == profile) return;
            _profile = profile;
            _backBufferInitialized = false;
            _lastTechnikaDirtyRect = Rectangle.Empty;
            RebuildProjection();
        }

        public void RefreshTopology()
        {
            RebuildProjection();
        }

        public void RefreshPlayback()
        {
            RefreshPlayback(synchronousBga: false);
        }

        public void RefreshPlayback(bool synchronousBga)
        {
            bool usesDirectRenderer = _projection != null &&
                (_projection.Profile == GameplayPreviewProfile.Vsrg ||
                 _projection.Profile == GameplayPreviewProfile.Cyclon);

            if (_projection == null || _document == null)
            {
                _frame = null;
                _exactNativeTick = 0.0;
            }
            else
            {
                int integerTick = _document.Model.CurrentTick;
                double smoothNativeTick = _document.Model.SmoothVirtualCurrentTick / EventData.VirtualTickSize;
                double exactTick = (smoothNativeTick >= integerTick && smoothNativeTick < integerTick + 1.0)
                    ? smoothNativeTick
                    : integerTick;
                _exactNativeTick = exactTick;
                if (!usesDirectRenderer)
                {
                    _frame = _projection.CreateRenderableFrameExact(
                        exactTick, integerTick, _scrollSpeed);
                }
            }
            SyncBga(synchronousBga);
            if (_backBufferInitialized && _projection != null && (usesDirectRenderer || _frame != null))
            {
                Rectangle viewport = ClientRectangle;
                viewport.Inflate(-12, -12);
                if (_projection.Profile == GameplayPreviewProfile.Technika)
                {
                    Rectangle activeRect = _technikaRenderer.GetActivePlayfieldRect(viewport);
                    if (!activeRect.IsEmpty && activeRect == _lastTechnikaDirtyRect)
                    {
                        Invalidate(activeRect);
                        return;
                    }
                    _lastTechnikaDirtyRect = activeRect;
                }
                else if (viewport.Width > 0 && viewport.Height > 0)
                {
                    Invalidate(viewport);
                    return;
                }
            }
            Invalidate();
        }

        /// <summary>Opens a BGA file for the backdrop. Returns false when the decoder rejects it.</summary>
        public async Task<bool> LoadBgaAsync(string path)
        {
            if (IsDisposed || Disposing || string.IsNullOrEmpty(path))
            {
                return false;
            }

            CancelPendingBgaAttach();
            _bgaPath = path;
            int generation = _bgaAttachGeneration;
            var cts = new CancellationTokenSource();
            _bgaAttachCts = cts;
            CancellationToken token = cts.Token;

            try
            {
                string playable = path;

                if (BgaSourceResolver.RequiresTranscode(path))
                {
                    string resolved = null;
                    string failure = null;
                    await Task.Run(() =>
                    {
                        if (!BgaSourceResolver.TryResolve(path, out resolved, out failure, token))
                        {
                            resolved = null;
                        }
                    }).ConfigureAwait(true);

                    if (IsDisposed || Disposing || generation != _bgaAttachGeneration || token.IsCancellationRequested)
                    {
                        return false;
                    }

                    if (resolved == null)
                    {
                        Logs.Write("BGA: transcode failed: {0} for {1}", failure, path);
                        RaiseBgaChanged();
                        return false;
                    }

                    playable = resolved;
                }

                if (IsDisposed || Disposing || generation != _bgaAttachGeneration || token.IsCancellationRequested)
                {
                    return false;
                }

                string error;
                bool ok = _bga.TryOpen(playable, out error);
                if (!ok)
                {
                    Logs.Write("BGA: open failed: {0} for {1}", error, playable);
                }
                SyncBga(synchronous: true);
                Invalidate();
                RaiseBgaChanged();
                return ok;
            }
            catch (Exception ex)
            {
                Diagnostics.DiagnosticLog.Exception("preview.bga.load", ex);
                if (!IsDisposed && !Disposing && generation == _bgaAttachGeneration)
                {
                    RaiseBgaChanged();
                }
                return false;
            }
            finally
            {
                if (ReferenceEquals(_bgaAttachCts, cts))
                {
                    _bgaAttachCts = null;
                }
                cts.Dispose();
            }
        }

        public void ClearBga()
        {
            CancelPendingBgaAttach();
            _bgaPath = null;
            _bga.Clear();
            _bgaClock.Clear();
            Invalidate();
            RaiseBgaChanged();
        }

        private void CancelPendingBgaAttach()
        {
            _bgaAttachGeneration++;
            CancellationTokenSource cts = _bgaAttachCts;
            _bgaAttachCts = null;
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CancelPendingBgaAttach();
                if (_document != null)
                {
                    _document.Model.Tracks.EventAdded -= ChartTopologyChanged;
                    _document.Model.Tracks.EventRemoved -= ChartTopologyChanged;
                    _document.UndoManager.OnUndoRedo -= DocumentUndoRedo;
                    _document = null;
                }
                _technikaRenderer.Dispose();
                _vsrgRenderer.Dispose();
                _cyclonRenderer.Dispose();
                _bga.Dispose();
                _bgaDimBrush.Dispose();
                _genericDeckBrush.Dispose();
                _genericBorderPen.Dispose();
                _genericLanePen.Dispose();
                _genericGlowPen.Dispose();
                _genericLinePen.Dispose();
                _genericActiveBrush.Dispose();
                _genericMutedBrush.Dispose();
                _voidBrush.Dispose();
                _genericBgaComposite?.Dispose();
                _genericBgaComposite = null;
                _backBuffer.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnResize(EventArgs e)
        {
            _backBufferInitialized = false;
            _lastTechnikaDirtyRect = Rectangle.Empty;
            base.OnResize(e);
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            // All pixels are painted via DibBackBuffer in OnPaint.
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_profile == GameplayPreviewProfile.Vsrg && (ModifierKeys & Keys.Control) == 0)
            {
                VsrgHiSpeed = Math.Round((VsrgHiSpeed + (e.Delta > 0 ? 0.25 : -0.25)) * 4.0) / 4.0;
            }
            else if (_profile == GameplayPreviewProfile.Cyclon && (ModifierKeys & Keys.Control) == 0)
            {
                CyclonSpeedIndex = CyclonSpeedIndex + (e.Delta > 0 ? 1 : -1);
            }
            base.OnMouseWheel(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int width = ClientSize.Width;
            int height = ClientSize.Height;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            Rectangle fullRect = new Rectangle(0, 0, width, height);
            Rectangle clip = e.ClipRectangle.IsEmpty
                ? fullRect
                : Rectangle.Intersect(fullRect, e.ClipRectangle);
            if (clip.IsEmpty)
            {
                return;
            }

            bool resized = _backBuffer.Width != width || _backBuffer.Height != height;
            if (_backBuffer.EnsureSize(width, height))
            {
                bool needsFullInit = resized || !_backBufferInitialized;
                Rectangle renderClip = needsFullInit ? fullRect : clip;
                RenderIntoSurface(_backBuffer.Graphics, fullRect, renderClip);
                _backBufferInitialized = true;
                _backBuffer.Present(e.Graphics, clip);
            }
            else
            {
                RenderIntoSurface(e.Graphics, fullRect, clip);
            }
        }

        private void RenderIntoSurface(Graphics graphics, Rectangle fullRect, Rectangle clip)
        {
            graphics.CompositingQuality = CompositingQuality.HighSpeed;
            graphics.ResetClip();
            if (clip != fullRect)
            {
                graphics.SetClip(clip, CombineMode.Replace);
            }

            _bga.ConsumePendingFrame();
            bool showBga = _bgaEnabled && _bga.IsOpen && _bga.CurrentBitmap != null;
            int bgaVersion = showBga ? _bga.CurrentFrameVersion : 0;

            Rectangle viewport = fullRect;
            viewport.Inflate(-12, -12);
            if (viewport.Width <= 0 || viewport.Height <= 0)
            {
                FillSolidVoid(graphics, clip);
                return;
            }

            bool usesDirectRenderer = _projection != null &&
                (_projection.Profile == GameplayPreviewProfile.Vsrg ||
                 _projection.Profile == GameplayPreviewProfile.Cyclon);
            if (_projection == null || (!usesDirectRenderer && _frame == null))
            {
                FillSolidVoid(graphics, clip);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                DrawEmptyState(graphics, viewport);
                return;
            }

            if (_projection.Profile == GameplayPreviewProfile.Technika)
            {
                Rectangle activeRect = _technikaRenderer.GetActivePlayfieldRect(viewport);
                _lastTechnikaDirtyRect = activeRect;
                // On live playback frames, clip is strictly inside activeRect which
                // _chrome (or _bgaChromeComposite) overwrites via SourceCopy — skip clearing the full surface.
                if (activeRect.IsEmpty || !activeRect.Contains(clip))
                {
                    FillSolidVoid(graphics, clip);
                }
                graphics.SmoothingMode = SmoothingMode.None;
                _technikaRenderer.Paint(
                    graphics, viewport, _projection, _frame,
                    showBga ? _bga.CurrentBitmap : null,
                    showBga,
                    bgaVersion);
            }
            else if (_projection.Profile == GameplayPreviewProfile.Vsrg)
            {
                if (!showBga || !viewport.Contains(clip))
                {
                    FillSolidVoid(graphics, clip);
                }
                graphics.SmoothingMode = SmoothingMode.None;
                _vsrgRenderer.Paint(new GameplayPreviewRenderContext(
                    graphics,
                    viewport,
                    _exactNativeTick,
                    showBga ? _bga.CurrentBitmap : null,
                    showBga,
                    bgaVersion));
            }
            else if (_projection.Profile == GameplayPreviewProfile.Cyclon)
            {
                Rectangle stageRect = CyclonPlayfieldRenderer.ComputeStageRect(viewport);
                if (stageRect.IsEmpty || !stageRect.Contains(clip))
                {
                    FillSolidVoid(graphics, clip);
                }
                graphics.SmoothingMode = SmoothingMode.None;
                _cyclonRenderer.Paint(new GameplayPreviewRenderContext(
                    graphics,
                    viewport,
                    _exactNativeTick,
                    showBga ? _bga.CurrentBitmap : null,
                    showBga,
                    bgaVersion));
            }
            else
            {
                if (!showBga || !viewport.Contains(clip))
                {
                    FillSolidVoid(graphics, clip);
                }
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                if (showBga)
                {
                    DrawGenericBga(graphics, viewport, _bga.CurrentBitmap, bgaVersion);
                }
                DrawGenericFrame(graphics, viewport);
            }
        }

        private void FillSolidVoid(Graphics graphics, Rectangle rect)
        {
            CompositingMode prev = graphics.CompositingMode;
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.FillRectangle(_voidBrush, rect);
            graphics.CompositingMode = prev;
        }

        private void AttachBgaForDocument(EditorDocumentContext document)
        {
            CancelPendingBgaAttach();
            _bga.Clear();
            _bgaPath = null;
            _bgaClock.Clear();

            if (document == null || document.Model == null)
            {
                RaiseBgaChanged();
                return;
            }

            ReloadBgaClock(document.Model);

            string discovered = BgaAttachmentHelper.DiscoverBgaPath(document);
            if (!string.IsNullOrEmpty(discovered))
            {
                _ = LoadBgaAsync(discovered);
            }
            else
            {
                RaiseBgaChanged();
            }
        }

        private void SyncBga(bool synchronous = true)
        {
            if (!_bgaEnabled || !_bga.IsOpen || _document == null || _document.Model == null)
            {
                return;
            }

            // Prefer the document playhead: VirtualCurrentTick is the same source the
            // timeline and VideoStart marker share. Frame.CurrentTick is a rounded native
            // copy of that value and must not drift the BGA relative to the cue.
            int virtualTick = _document.Model.VirtualCurrentTick;
            TimeSpan position = _bgaClock.TimeForVirtualTick(virtualTick);
            Rectangle vp = ClientRectangle;
            vp.Inflate(-12, -12);
            int capW = Math.Max(240, vp.Width);
            int capH = Math.Max(180, vp.Height);
            if (synchronous)
            {
                _bga.Seek(position, capW, capH);
            }
            else
            {
                _bga.RequestSeekAsync(position, capW, capH);
            }
        }

        private void ReloadBgaClock(PlayerData model)
        {
            _bgaClock.Clear();
            if (model == null)
            {
                return;
            }

            _bgaClock.Load(model);
            _bgaClock.Offset = BgaAttachmentHelper.ResolveBgaOffset(model, _bgaClock);
        }

        private void RaiseBgaChanged()
        {
            EventHandler handler = BgaChanged;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private void DrawGenericBga(Graphics graphics, Rectangle viewport, Image frame, int bgaVersion)
        {
            if (frame == null || viewport.Width <= 0 || viewport.Height <= 0)
            {
                return;
            }

            bool canReuse = bgaVersion > 0 &&
                _genericBgaComposite != null &&
                ReferenceEquals(_genericBgaSourceRef, frame) &&
                _genericBgaVersion == bgaVersion &&
                _genericBgaVpW == viewport.Width &&
                _genericBgaVpH == viewport.Height;

            if (!canReuse)
            {
                if (_genericBgaComposite == null ||
                    _genericBgaComposite.Width != viewport.Width ||
                    _genericBgaComposite.Height != viewport.Height)
                {
                    _genericBgaComposite?.Dispose();
                    _genericBgaComposite = new Bitmap(viewport.Width, viewport.Height, PixelFormat.Format32bppPArgb);
                }

                Rectangle localRect = new Rectangle(0, 0, viewport.Width, viewport.Height);
                RectangleF dest = Cover(localRect, frame.Width, frame.Height);
                using (Graphics cg = Graphics.FromImage(_genericBgaComposite))
                {
                    cg.CompositingQuality = CompositingQuality.HighSpeed;
                    cg.SmoothingMode = SmoothingMode.None;
                    if (dest.Width >= 1f && dest.Height >= 1f)
                    {
                        cg.CompositingMode = CompositingMode.SourceCopy;
                        cg.InterpolationMode = InterpolationMode.Bilinear;
                        cg.DrawImage(frame, dest);
                        cg.CompositingMode = CompositingMode.SourceOver;
                        cg.FillRectangle(_bgaDimBrush, localRect);
                    }
                    else
                    {
                        cg.Clear(StudioDesignSystem.Void);
                    }
                }

                _genericBgaSourceRef = frame;
                _genericBgaVersion = bgaVersion;
                _genericBgaVpW = viewport.Width;
                _genericBgaVpH = viewport.Height;
            }

            CompositingMode prevComp = graphics.CompositingMode;
            InterpolationMode prevInterp = graphics.InterpolationMode;
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.DrawImageUnscaled(_genericBgaComposite, viewport.X, viewport.Y);
            graphics.InterpolationMode = prevInterp;
            graphics.CompositingMode = prevComp;
        }

        private static RectangleF Cover(Rectangle bounds, int pixelWidth, int pixelHeight)
        {
            if (pixelWidth <= 0 || pixelHeight <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return RectangleF.Empty;
            }

            float scale = Math.Max(
                (float)bounds.Width / pixelWidth,
                (float)bounds.Height / pixelHeight);
            float width = pixelWidth * scale;
            float height = pixelHeight * scale;
            return new RectangleF(
                bounds.X + ((bounds.Width - width) / 2f),
                bounds.Y + ((bounds.Height - height) / 2f),
                width,
                height);
        }

        private void RebuildProjection()
        {
            // Re-probe for sprites an owner may have dropped in since startup; a changed set
            // is worth a repaint even when the projection itself is unchanged.
            if (_technikaRenderer.ReloadSprites())
            {
                Invalidate();
            }
            _projection = _document == null
                ? null
                : GameplayPreviewProjector.Project(_document.Model, _profile, _scrollDirection);
            RebuildVsrgProjectionCore();
            RebuildCyclonProjectionCore();
            RefreshPlayback(synchronousBga: true);
        }

        private void RebuildCyclonProjectionCore()
        {
            if (_document == null || _document.Model == null || _profile != GameplayPreviewProfile.Cyclon)
            {
                _cyclonRenderer.SetProjection(null);
                return;
            }
            _cyclonRenderer.SetProjection(CyclonPlayfieldProjection.Build(_document.Model));
        }

        private void RebuildVsrgProjection()
        {
            RebuildVsrgProjectionCore();
            Invalidate();
            VsrgSettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        private void RebuildVsrgProjectionCore()
        {
            if (_document == null || _document.Model == null || _profile != GameplayPreviewProfile.Vsrg)
            {
                _vsrgRenderer.SetProjection(null);
                return;
            }
            _vsrgRenderer.SetProjection(VsrgPlayfieldProjection.Build(
                _document.Model,
                _vsrgGameStyleOverride,
                _vsrgKeyCountOverride));
            SyncVsrgSkinsForActiveStyle();
        }

        private void ChartTopologyChanged(object sender, EventArgs e)
        {
            RebuildProjection();
            if (_document != null)
            {
                ReloadBgaClock(_document.Model);
                SyncBga();
            }
        }

        private void DocumentUndoRedo(object sender, UndoManager.Action action)
        {
            RebuildProjection();
            if (_document != null)
            {
                ReloadBgaClock(_document.Model);
                SyncBga();
            }
        }

        private void DrawEmptyState(Graphics graphics, Rectangle viewport)
        {
            Font title = StudioDesignSystem.DisplayFont(14f);
            Font body = StudioDesignSystem.BodyFont(9f);
            using (var primary = new SolidBrush(StudioDesignSystem.Frost))
            using (var muted = new SolidBrush(StudioDesignSystem.Muted))
            {
                graphics.DrawString(StudioLocale.T("GAMEPLAY PREVIEW", "实时游玩预览"), title, primary,
                    viewport.Left + 18, viewport.Top + 18);
                graphics.DrawString(
                    StudioLocale.T(
                        "Open a chart to visualize the shared playback position.",
                        "打开谱面即可实时同步预览演奏画面。"),
                    body,
                    muted,
                    viewport.Left + 18,
                    viewport.Top + 54);
            }
        }

        private void DrawGenericFrame(Graphics graphics, Rectangle viewport)
        {
            graphics.FillRectangle(_genericDeckBrush, viewport);
            graphics.DrawRectangle(_genericBorderPen, viewport);
            DrawLaneGrid(graphics, viewport, Math.Min(32, _projection.LaneCount), _genericLanePen);

            int playhead = viewport.Left + viewport.Width / 2;
            graphics.DrawLine(_genericGlowPen, playhead, viewport.Top, playhead, viewport.Bottom);
            graphics.DrawLine(_genericLinePen, playhead, viewport.Top, playhead, viewport.Bottom);

            const int size = 12;
            const int half = size / 2;
            var frameNotes = _frame.Notes;
            for (int i = 0; i < frameNotes.Count; i++)
            {
                ProjectedGameplayNote note = frameNotes[i];
                if (note.X <= 0.04 || note.X >= 0.96) continue;
                int x = viewport.Left + (int)Math.Round(note.X * viewport.Width);
                int y = viewport.Top + (int)Math.Round(note.Y * viewport.Height);
                SolidBrush brush = note.State == GameplayPreviewNoteState.Active
                    ? _genericActiveBrush
                    : _genericMutedBrush;
                graphics.FillEllipse(brush, x - half, y - half, size, size);
            }
        }

        private void DrawLaneGrid(
            Graphics graphics,
            Rectangle rectangle,
            int lanes,
            Pen pen)
        {
            lanes = Math.Max(1, lanes);
            for (int lane = 1; lane < lanes; lane++)
            {
                int y = rectangle.Top + (rectangle.Height * lane / lanes);
                graphics.DrawLine(pen, rectangle.Left, y, rectangle.Right, y);
            }
        }
    }
}
