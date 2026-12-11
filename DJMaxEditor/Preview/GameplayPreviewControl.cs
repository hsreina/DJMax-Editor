using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DJMaxEditor.DJMax;
using DJMaxEditor.Editor;
using DJMaxEditor.Files.Tech;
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
        private float _noteZoom = 1.0f;
        private readonly TechnikaPlayfieldRenderer _technikaRenderer =
            new TechnikaPlayfieldRenderer();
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
        private bool _bgaEnabled = true;
        private int _bgaAttachGeneration;
        private CancellationTokenSource _bgaAttachCts;
        private string _bgaPath;

        public GameplayPreviewControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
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

        public float NoteZoom
        {
            get { return _noteZoom; }
            set
            {
                _noteZoom = Math.Max(0.75f, Math.Min(2.5f, value));
                Invalidate();
            }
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
            }
            RebuildProjection();
            AttachBgaForDocument(document);
        }

        public void SetProfile(GameplayPreviewProfile profile)
        {
            if (_profile == profile) return;
            _profile = profile;
            RebuildProjection();
        }

        public void RefreshTopology()
        {
            RebuildProjection();
        }

        public void RefreshPlayback()
        {
            if (_projection == null || _document == null)
            {
                _frame = null;
            }
            else
            {
                int integerTick = _document.Model.CurrentTick;
                double smoothNativeTick = _document.Model.SmoothVirtualCurrentTick / EventData.VirtualTickSize;
                double exactTick = (smoothNativeTick >= integerTick && smoothNativeTick < integerTick + 1.0)
                    ? smoothNativeTick
                    : integerTick;
                _frame = _projection.CreateRenderableFrameExact(
                    exactTick, integerTick, _scrollSpeed);
            }
            SyncBga();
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
            SyncBga();
            Invalidate();
            RaiseBgaChanged();
            return ok;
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
                cts.Dispose();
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
                _bga.Dispose();
                _bgaDimBrush.Dispose();
                _genericDeckBrush.Dispose();
                _genericBorderPen.Dispose();
                _genericLanePen.Dispose();
                _genericGlowPen.Dispose();
                _genericLinePen.Dispose();
                _genericActiveBrush.Dispose();
                _genericMutedBrush.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            NoteZoom += e.Delta > 0 ? 0.1f : -0.1f;
            base.OnMouseWheel(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            graphics.CompositingQuality = CompositingQuality.HighSpeed;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(StudioDesignSystem.Void);

            bool showBga = _bgaEnabled && _bga.IsOpen && _bga.CurrentBitmap != null;

            Rectangle viewport = ClientRectangle;
            viewport.Inflate(-12, -12);
            if (viewport.Width <= 0 || viewport.Height <= 0) return;

            if (_projection == null || _frame == null)
            {
                DrawEmptyState(graphics, viewport);
                return;
            }

            if (_projection.Profile == GameplayPreviewProfile.Technika)
            {
                _technikaRenderer.Paint(
                    graphics, viewport, _projection, _frame, _noteZoom,
                    showBga ? _bga.CurrentBitmap : null,
                    showBga);
            }
            else
            {
                if (showBga)
                {
                    DrawGenericBga(graphics, viewport, _bga.CurrentBitmap);
                }
                DrawGenericFrame(graphics, viewport);
            }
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

        private void SyncBga()
        {
            if (!_bgaEnabled || !_bga.IsOpen || _document == null || _document.Model == null)
            {
                return;
            }

            // Prefer the document playhead: VirtualCurrentTick is the same source the
            // timeline and VideoStart marker share. Frame.CurrentTick is a rounded native
            // copy of that value and must not drift the BGA relative to the cue.
            int virtualTick = _document.Model.VirtualCurrentTick;
            _bga.Seek(_bgaClock.TimeForVirtualTick(virtualTick));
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

        private void DrawGenericBga(Graphics graphics, Rectangle viewport, Image frame)
        {
            if (frame == null)
            {
                return;
            }

            RectangleF dest = Cover(viewport, frame.Width, frame.Height);
            if (dest.Width < 1f || dest.Height < 1f)
            {
                return;
            }

            var previous = graphics.InterpolationMode;
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            GraphicsState clip = graphics.Save();
            graphics.SetClip(viewport);
            graphics.DrawImage(frame, dest);
            graphics.Restore(clip);
            graphics.FillRectangle(_bgaDimBrush, viewport);
            graphics.InterpolationMode = previous;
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
            RefreshPlayback();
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
            using (var title = StudioDesignSystem.DisplayFont(14f))
            using (var body = StudioDesignSystem.BodyFont(9f))
            using (var primary = new SolidBrush(StudioDesignSystem.Frost))
            using (var muted = new SolidBrush(StudioDesignSystem.Muted))
            {
                graphics.DrawString("GAMEPLAY PREVIEW", title, primary,
                    viewport.Left + 18, viewport.Top + 18);
                graphics.DrawString(
                    "Open a chart to visualize the shared playback position.",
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

            int size = Math.Max(6, (int)Math.Round(12 * _noteZoom));
            int half = size / 2;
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
