using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Drawing.Drawing2D;
using DJMaxEditor.Undo.Action;
using DJMaxEditor.Controls.Editor.Renderers;
using DJMaxEditor.DJMax;
using DJMaxEditor.Controls.Editor.Renderers.Events;
using DJMaxEditor.Controls.Editor.Renderers.Zones;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.Controls.Editor.Handlers;
using DJMaxEditor.Editor;

namespace DJMaxEditor 
{
    public sealed partial class EditorControl : UserControl
    {
        #region public defs

        public event EventHandler OnUndoRedo;

        public event EventRequestHandler OnRequestEvent;

        public event EventHandler ViewSettingsChanged;

        /// <summary>
        /// Raised when the owner parks the playhead by clicking empty timeline space.
        /// Argument is the snapped virtual tick. MainForm restarts playback from that
        /// spot when the transport is already running.
        /// </summary>
        public event EventHandler<int> PlayheadSeekRequested;

        public UndoManager UndoManager = UndoManager.GetInstance();

        public const float MinZoom = 0.20f;

        public const float MaxZoom = 2f;

        public const float DefaultZoom = 0.5f;

        // template event to add an event in PlayerData
        public EventData TemplateEvent = null;

        public bool FollowTracksProgressWhilePlaying
        {
            get { return _followTracksProgressWhilePlaying; }
            set
            {
                if (_followTracksProgressWhilePlaying == value) return;
                _followTracksProgressWhilePlaying = value;
                RaiseViewSettingsChanged();
            }
        }

        public bool IsPlayerPlaying
        {
            get { return _isPlayerPlaying; }
            set
            {
                if (_isPlayerPlaying == value) return;
                _isPlayerPlaying = value;
                RaiseViewSettingsChanged();
            }
        }

        /// <summary>
        /// The playhead position at sub-tick precision, in virtual ticks. The playback
        /// pump feeds this every frame; the whole-tick sequencer position alone moves at
        /// tempo * 48 ticks a second, below the display's refresh rate at low tempos, and
        /// this is what keeps the playhead line and the follow scroll moving smoothly.
        /// </summary>
        public double PlayheadPositionVirtualTick
        {
            get { return _smoothVirtualTick; }
        }

        /// <summary>Moves the smooth playhead and repaints; called by the playback pump.</summary>
        public void SetPlayheadPosition(double virtualTick)
        {
            _smoothVirtualTick = Math.Max(0.0, virtualTick);
            RepaintPlayheadStrip();
        }

        /// <summary>
        /// Invalidates just the strip of client area the playhead line occupies -
        /// the union of its previous and new position - when the scene behind it
        /// is static (playback without follow-scroll). The reference project's
        /// pump re-records only its overlay layer per frame; this is the GDI+
        /// equivalent, and it is what keeps playback painting cheap. While
        /// follow-scroll is active the origin moves every frame, so the whole
        /// surface repaints as before.
        /// </summary>
        private void RepaintPlayheadStrip()
        {
            const float pad = 6f;

            if (IsFollowing || !_ready)
            {
                if (PlaybackPaintGateOpen())
                {
                    InvalidatePlayheadStripFull();
                }
                else
                {
                    _playheadStripValid = false;
                }
                return;
            }

            float zoom = _zoom;
            int originX = _viewablePixels.X;

            if (!_playheadStripValid ||
                _playheadStripOriginX != originX ||
                Math.Abs(_playheadStripZoom - zoom) > 0.0001f)
            {
                if (PlaybackPaintGateOpen())
                {
                    InvalidatePlayheadStripFull();
                }
                else
                {
                    _playheadStripValid = false;
                }
                return;
            }

            if (!PlaybackPaintGateOpen())
            {
                // Gated: do NOT advance _playheadStripLastVirtualX because no paint was
                // issued for this position; keeping the last actually-painted X ensures the
                // next allowed paint erases the visible playhead cleanly without ghost trails.
                return;
            }

            float width = _progress.Width * zoom;
            float oldX = (float)(_playheadStripLastVirtualX - _progress.Width / 2.0 - originX) * zoom;
            float newX = (float)(_smoothVirtualTick - _progress.Width / 2.0 - originX) * zoom;
            float left = Math.Min(oldX, newX) - pad;
            float right = Math.Max(oldX, newX) + width + pad;

            var strip = new Rectangle(
                (int)Math.Floor(left),
                0,
                (int)Math.Ceiling(right - left),
                DrawingArea.Height);
            if (strip.Right >= 0 && strip.Left <= DrawingArea.Width)
            {
                DrawingArea.Invalidate(strip);
            }
            InvalidateRulerPlayheadStrip(oldX, newX);

            RememberPlayheadStrip(originX, zoom);
        }

        /// <summary>
        /// During playback, painting faster than the display presents only burns
        /// UI-thread time on extra full scene rasterizations; the reference project
        /// redraws at the composition (display) rate instead. Allows one repaint per
        /// display interval - measured from the last real paint - and drops the rest.
        /// The dropped ticks lose nothing: a paint always reads the latest playhead
        /// position, so the line still lands exactly where the next allowed paint
        /// puts it. Editing and scrubbing are never gated.
        /// </summary>
        private bool PlaybackPaintGateOpen()
        {
            if (!IsPlayerPlaying)
            {
                return true;
            }
            if (_playbackPaintIntervalMs <= 0)
            {
                int hz = DisplayRefreshRate.GetFor(DrawingArea);
                _playbackPaintIntervalMs = 1000.0 / Math.Max(30, hz);
            }
            double nowMs = _debugClock.Elapsed.TotalMilliseconds;
            if (_lastPaintStartAtMs > 0 &&
                nowMs - _lastPaintStartAtMs < _playbackPaintIntervalMs * 0.70)
            {
                return false;
            }
            return true;
        }

        private double _playbackPaintIntervalMs;
        private double _lastPaintStartAtMs;

        private void InvalidatePlayheadStripFull()
        {
            // Keep the cached scrolling scene intact during follow-scroll playback so
            // DrawingArea_Paint can incrementally scroll-blit instead of repainting all notes.
            DrawingArea.Invalidate();
            // When following playback, BeginFrameMetrics updates _viewablePixels.X and
            // invalidates the ruler once with the new origin (avoiding duplicate ruler paints).
            if (!IsFollowing)
            {
                InvalidateRuler();
            }
            RememberPlayheadStrip(_viewablePixels.X, _zoom);
        }

        private void RememberPlayheadStrip(int originX, float zoom)
        {
            _playheadStripLastVirtualX = _smoothVirtualTick;
            _playheadStripOriginX = originX;
            _playheadStripZoom = zoom;
            _playheadStripValid = true;
        }

        private bool _playheadStripValid;

        private double _playheadStripLastVirtualX;

        private int _playheadStripOriginX;

        private float _playheadStripZoom;

        // Paint diagnostics for the hosted benchmark: a shared monotonic clock so the
        // harness can ask "how long since the last paint" in the same timebase.
        public int DebugPaintCount { get; private set; }

        public double DebugPaintMilliseconds { get; private set; }

        public double DebugLastPaintAtMs { get; private set; }

        /// <summary>
        /// Milliseconds between the two most recent paint passes - the real
        /// displayed frame time, which is what the status rail's "ms / fps"
        /// readout shows (the playback pump's own tick cadence is not).
        /// </summary>
        public double DebugLastPaintDeltaMs { get; private set; }

        public double DebugClockNowMs
        {
            get { return _debugClock.Elapsed.TotalMilliseconds; }
        }

        /// <summary>Where the last paint's time went - the hosted benchmark prints
        /// these next to paintMs.</summary>
        public double DebugEventsMs => _diagEventsMs;

        public double DebugFillMs => TracksRenderer.DebugFillMs;

        public double DebugChromeMs => TracksRenderer.DebugChromeMs;

        public double DebugScrollMs => _diagScrollMs;

        public int DebugNoteDraws => TracksRenderer.DebugNoteDraws;

        public double DebugPanesMs => _diagPanesMs;

        public double DebugProgressMs => _diagProgressMs;

        public double DebugSelectMs => _diagSelectMs;

        private static readonly Stopwatch _debugClock = Stopwatch.StartNew();

        public event EventDataHandler OnSelectItem;

        internal readonly TracksRenderer TracksRenderer;

        private readonly ZonesRenderer ZonesRenderer;

        public IEnumerable<IEventRenderer> EventsThemeList => EventsRenderer.Themes;

        public IEventRenderer CurrentEventsTheme
        {
            get => EventsRenderer.Theme;
            set
            {
                EventsRenderer.Theme = value;
                Redraw();
                RaiseViewSettingsChanged();
            }
        }

        internal IEnumerable<IZoneRenderer> ZonesThemeList => ZonesRenderer.Themes;

        internal IZoneRenderer CurrentZonesTheme
        {
            get => ZonesRenderer.Theme;
            set
            {
                ZonesRenderer.Theme = value;
                Redraw();
                RaiseViewSettingsChanged();
            }
        }

        internal readonly EventsRenderer EventsRenderer;

        public int NoteValue
        {
            get => _noteValue;

            set
            {
                _noteValue = Math.Max(1, value);
                UpdateBlockSize();
                RaiseViewSettingsChanged();
            }
        }

        private readonly TextBox _mTextBox;

        private TrackData _mSelectedTrack;

        public EditorControl() 
        {
            DoubleBuffered = true;
            ZonesRenderer = new ZonesRenderer();
            EventsRenderer = new EventsRenderer();
            TracksRenderer = new TracksRenderer(EventsRenderer, ZonesRenderer);
            ContextMenu contextMenu = new ContextMenu();
            contextMenu.Popup += MenuContextPopup;
            ContextMenu = contextMenu;

            _mTextBox = new TextBox();
            _mTextBox.Leave += TextBoxLeave;
            _mTextBox.Visible = false;
            _mTextBox.Parent = this;
            _mTextBox.MaxLength = 0x40;
            _mTextBox.TextChanged += TextBoxTextChanged;
            _mTextBox.LostFocus += TextBoxLostFocus;
            _mTextBox.KeyPress += TextBoxKeyPressed;

            InitializeComponent();
            InitializeSplitScrollbars();
            InitializeStudioHeaders();

            DrawingArea.BackColor = UI.StudioDesignSystem.Void;
            MouseWheel += DrawingArea_MouseWheel;
            DrawingArea.MouseWheel += DrawingArea_MouseWheel;

            _autoScrollTimer = new Timer { Interval = 40 };
            _autoScrollTimer.Tick += AutoScrollTimer_Tick;

            SetStyle(ControlStyles.Selectable, true);
        }

        private void DisposeOwnedResources()
        {
            UnbindCurrentDocument();
            DisposeStudioHeaders();
            _ready = false;
            _autoScrollTimer?.Stop();
            _autoScrollTimer?.Dispose();
            if (_selectMode != null)
            {
                _selectMode.OnSelectEvents -= selectMode_OnSelect;
                _selectMode.OnChangeEventPosition -= selectMode_OnChangePosition;
                _selectMode.OnDeleteEvent -= SelectMode_OnDeleteEvent;
                _selectMode.Dispose();
                _selectMode = null;
            }
            _progress?.Dispose();
            TracksRenderer?.Dispose();
            _sceneBuffer?.Dispose();
            _backBuffer?.Dispose();
            _dividerBrush?.Dispose();
            if (ContextMenu != null)
            {
                ContextMenu.Popup -= MenuContextPopup;
                ContextMenu.Dispose();
                ContextMenu = null;
            }
        }

        private void InitializeSplitScrollbars()
        {
            _vScrollBarUpper = new UI.StudioScrollBar
            {
                Orientation = Orientation.Vertical,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                LargeChange = 16,
                SmallChange = 16
            };
            _vScrollBarUpper.ValueChanged += vScrollBarUpper_ValueChanged;

            _scrollPanel = new TableLayoutPanel
            {
                BackColor = UI.StudioDesignSystem.Void,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                ColumnCount = 1,
                RowCount = 2
            };
            _scrollPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ScrollBarThickness));
            _scrollPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            _scrollPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));

            tableLayoutPanel1.Controls.Remove(vScrollBar);
            vScrollBar.Dock = DockStyle.Fill;
            _scrollPanel.Controls.Add(_vScrollBarUpper, 0, 0);
            _scrollPanel.Controls.Add(vScrollBar, 0, 1);
            tableLayoutPanel1.Controls.Add(_scrollPanel, 2, 1);

            tableLayoutPanel1.ColumnStyles[2].SizeType = SizeType.Absolute;
            tableLayoutPanel1.ColumnStyles[2].Width = ScrollBarThickness;

            ApplySplitLayout();
        }

        private void ApplySplitLayout()
        {
            if (_scrollPanel == null || _vScrollBarUpper == null)
            {
                return;
            }
            _vScrollBarUpper.Visible = _splitView;
            _scrollPanel.RowStyles[0].Height = _splitView ? 50F : 0F;
            _scrollPanel.RowStyles[1].Height = _splitView ? 50F : 100F;
        }

        private void vScrollBarUpper_ValueChanged(object sender, EventArgs e)
        {
            if (!IsFollowing)
            {
                UpdateScrollbars();
            }
            DrawingArea.Invalidate();
            _trackHeaderPanel?.Invalidate();
        }

        public void SelectAll()
        {
            _selectMode.SelectAll();
        }

        public int SelectedEventCount
        {
            get { return _selectMode == null ? 0 : _selectMode.SelectedItems.Count; }
        }

        public IList<EventData> SelectedEvents
        {
            get
            {
                return _selectMode == null
                    ? new List<EventData>().AsReadOnly()
                    : _selectMode.SelectedItems;
            }
        }

        public void Deselect()
        {
            _selectMode.ClearSelection();
            Redraw();
        }

        public void InverseSelection()
        {
            if (_selectMode == null)
            {
                return;
            }
            _selectMode.InvertSelection();
            Redraw();
        }

        private bool _isCommittingTrackRename;

        private void CommitTrackRename()
        {
            if (_isCommittingTrackRename || !_mTextBox.Visible)
            {
                return;
            }

            _isCommittingTrackRename = true;
            try
            {
                _mTextBox.Visible = false;
                if (CanMutateDocument && _mSelectedTrack != null &&
                    !string.Equals(_mSelectedTrack.TrackName, _mTextBox.Text, StringComparison.Ordinal))
                {
                    UndoManager.ExecAction(new RenameTrackAction(_mSelectedTrack, _mTextBox.Text));
                    _trackHeaderPanel?.Invalidate();
                }
            }
            finally
            {
                _isCommittingTrackRename = false;
            }
        }

        private void TextBoxKeyPressed(object sender, KeyPressEventArgs e)
        {
            if (!CanMutateDocument)
            {
                e.Handled = true;
                return;
            }

            if (e.KeyChar == Convert.ToChar(Keys.Enter))
            {
                CommitTrackRename();
                ActiveControl = null;
                e.Handled = true;
            }
            else if (e.KeyChar == Convert.ToChar(Keys.Escape))
            {
                _mTextBox.Visible = false;
                ActiveControl = null;
                e.Handled = true;
            }
        }

        private void TextBoxLostFocus(object sender, EventArgs e)
        {
            CommitTrackRename();
        }

        private void TextBoxTextChanged(object sender, EventArgs e)
        {
            if (!(sender is TextBox textBox))
            {
                return;
            }
        }

        private void MenuContextPopup(object sender, EventArgs e)
        {
            if (!(sender is ContextMenu contextMenu))
            {
                return;
            }

            if (null == _selectMode)
            {
                return;
            }

            contextMenu.MenuItems.Clear();

            if (!CanMutateDocument)
            {
                return;
            }

            var screenPoint = Cursor.Position;
            Control sourceControl = contextMenu.SourceControl ?? DrawingArea;
            var pictureBoxPoint = sourceControl.PointToClient(screenPoint);


            var eventData = _selectMode.GetEventAtPos(
                (int)(pictureBoxPoint.X / _zoom) + _viewablePixels.X,
                ScreenToVirtualY(pictureBoxPoint.Y)
            );

            if (eventData != null)
            {
                if (_documentContext != null)
                {
                    if (!_documentContext.Selection.Items.Contains(eventData))
                    {
                        _documentContext.Selection.Replace(new[] { eventData });
                    }
                    contextMenu.MenuItems.Add(UI.StudioLocale.T("Cu&t", "剪切(&T)"), delegate
                    {
                        _documentContext.Clipboard.CutSelection();
                    });
                    contextMenu.MenuItems.Add(UI.StudioLocale.T("&Copy", "复制(&C)"), delegate
                    {
                        _documentContext.Clipboard.CopySelection();
                    });
                    contextMenu.MenuItems.Add(UI.StudioLocale.T("&Duplicate", "原地复制(&D)"), delegate
                    {
                        _documentContext.Clipboard.DuplicateSelection(QuantizeVirtualStep);
                    });
                    contextMenu.MenuItems.Add("-");
                    contextMenu.MenuItems.Add(UI.StudioLocale.T("&Delete", "删除(&D)"), delegate
                    {
                        _documentContext.Edits.DeleteSelection();
                    });
                    contextMenu.MenuItems.Add(UI.StudioLocale.T("Reveal in &Inspector", "在属性栏查看(&I)"), delegate
                    {
                        OnSelectItem?.Invoke(this, _documentContext.Selection.Items.ToArray());
                    });
                }
                return;
            }

            TrackData trackData = _selectMode.GetTrackAtPos(
                (int)(pictureBoxPoint.X / _zoom) + _viewablePixels.X,
                ScreenToVirtualY(pictureBoxPoint.Y)
            );

            if (null == trackData)
            {
                return;
            }

            _mSelectedTrack = trackData;

            _mTextBox.Text = trackData.TrackName;
            _mTextBox.Left = TrackHeaderWidth + pictureBoxPoint.X;
            _mTextBox.Top = RulerHeight + pictureBoxPoint.Y;
            _mTextBox.BringToFront();
            contextMenu.MenuItems.Add(UI.StudioLocale.T("&Rename track", "重命名轨道(&R)"), new EventHandler(OpenTrackRename));
        }

        private void OpenTrackRename(object sender, EventArgs e)
        {
            _mTextBox.Visible = true;
            _mTextBox.Focus();
        }

        private void TextBoxLeave(object sender, EventArgs e)
        {
            _mTextBox.Visible = false;
        }

        public void UpdateDrawableZone()
        {
            if (null == _playerData)
            {
                return;
            }

            _drawableZone.Height = _playerData.Tracks.Count * EventsRenderer.VirtualTrackheight;
            _drawableZone.Width = (int)_playerData.VirtualMaxTick;
        }

        public void Bind(EditorDocumentContext document)
        {
            if (document == null) throw new ArgumentNullException("document");
            UnbindCurrentDocument();
            _documentContext = document;
            UndoManager = document.UndoManager;
            _documentContext.Selection.SelectionChanged += SharedSelectionChanged;
            InitializeCore(document.Model, document.Selection);
        }

        public void Initialize(PlayerData playerData)
        {
            UnbindCurrentDocument();
            _documentContext = null;
            InitializeCore(playerData, new ChartSelectionService());
        }

        private void UnbindCurrentDocument()
        {
            if (_documentContext != null)
            {
                _documentContext.Selection.SelectionChanged -= SharedSelectionChanged;
            }
            if (_playerData != null)
            {
                _playerData.Tracks.EventAdded -= NoteAddedOrRemoved;
                _playerData.Tracks.EventRemoved -= NoteAddedOrRemoved;
                _playerData.TrackMixer.Changed -= TrackMixer_Changed;
            }
            if (UndoManager != null)
            {
                UndoManager.OnUndoRedo -= UndoManager_OnUndoRedo;
            }
        }

        private void InitializeCore(PlayerData playerData, ChartSelectionService selection)
        {
            hScrollBar.Visible = true;
            vScrollBar.Visible = true;

            hScrollBar.Value = 0;
            vScrollBar.Value = 0;
            _vScrollBarUpper.Value = 0;
            _smoothVirtualTick = 0;
            _playheadStripValid = false;

            DrawingArea.Width = Math.Max((int)playerData.MaxTick, _drawableZone.Width);

            _playerData = playerData;
            _roleMap = HorizontalTrackRoleMap.Build(playerData);
            EventsRenderer.SetTrackRoleMap(_roleMap);
            TracksRenderer.TrackMixer = playerData.TrackMixer;
            playerData.TrackMixer.Changed += TrackMixer_Changed;

            var tracks = playerData.Tracks;
            tracks.EventAdded += NoteAddedOrRemoved;
            tracks.EventRemoved += NoteAddedOrRemoved;

            UpdateDrawableZone();
            
            _selectMode?.Dispose();
            _selectMode = new EventSelectMode(this, _playerData, EventsRenderer, selection);

            _selectMode.OnSelectEvents += selectMode_OnSelect;

            _selectMode.OnChangeEventPosition += selectMode_OnChangePosition;
            _selectMode.OnDeleteEvent += SelectMode_OnDeleteEvent;

            UndoManager.OnUndoRedo += UndoManager_OnUndoRedo;

            _ready = true;

            SetZoom(_zoom);
        }

        private void SharedSelectionChanged(object sender, EventArgs e)
        {
            Redraw();
        }

        public void SetZoom(float nZoom) 
        {
            if (float.IsNaN(nZoom) || float.IsInfinity(nZoom) || nZoom < 0.01f)
            {
                nZoom = 0.01f;
            }

            float prevZoom = _zoom > 0f ? _zoom : DefaultZoom;
            // Make the top corner stay the same between zooms
            hScrollBar.Value = Math.Max(hScrollBar.Minimum, Math.Min(hScrollBar.Maximum, (int)(hScrollBar.Value * (nZoom / prevZoom))));
            vScrollBar.Value = Math.Max(vScrollBar.Minimum, Math.Min(vScrollBar.Maximum, (int)(vScrollBar.Value * (nZoom / prevZoom))));
            if (_vScrollBarUpper != null)
            {
                _vScrollBarUpper.Value = Math.Max(_vScrollBarUpper.Minimum, Math.Min(_vScrollBarUpper.Maximum, (int)(_vScrollBarUpper.Value * (nZoom / prevZoom))));
            }

            this._zoom = nZoom;
            _playheadStripValid = false;

            UpdateScrollbars();

            UpdateBlockSize();

            this.Redraw();
            RaiseViewSettingsChanged();
        }

        public float GetZoom()
        {
            return _zoom;
        }

        /// <summary>
        /// Next wheel zoom step on a 10%-of-default grid, so the default zoom
        /// (100%) is always reachable no matter how many wheel events fired.
        /// </summary>
        public static float NextZoomStep(float current, int direction)
        {
            float gridStep = DefaultZoom / 10f;
            int gridIndex = (int)Math.Round(current / gridStep) + Math.Sign(direction);
            float zoom = gridIndex * gridStep;
            if (Math.Abs(zoom - DefaultZoom) < gridStep / 2f)
            {
                zoom = DefaultZoom;
            }
            return Math.Min(MaxZoom, Math.Max(MinZoom, zoom));
        }

        public void ScrollEditorPixel(int? x = null, int? y = null) 
        {
            if (x < 0) { x = 0; }
            if (y < 0) { y = 0; }

            if (x != null) {
                hScrollBar.Value = Math.Max(hScrollBar.Minimum, Math.Min(hScrollBar.Maximum, x ?? 0));
            }

            if (y != null) {
                vScrollBar.Value = Math.Max(vScrollBar.Minimum, Math.Min(vScrollBar.Maximum, y ?? 0));
            }
        }

        public void Repaint() 
        {
            _sceneValid = false;
            DrawingArea.Invalidate();
            InvalidateHeaders();
        }

        public void ScrollTo(int x, int y) 
        {
            if (x > -1) {
                hScrollBar.Value = Math.Max(hScrollBar.Minimum, Math.Min(hScrollBar.Maximum, x));
            }

            if (y > -1) {
                vScrollBar.Value = Math.Max(vScrollBar.Minimum, Math.Min(vScrollBar.Maximum, y));
            }
        }

        public void ScrollToTrack(int x, int trackIndex)
        {
            if (x > -1)
            {
                hScrollBar.Value = Math.Max(hScrollBar.Minimum, Math.Min(hScrollBar.Maximum, x));
            }

            if (trackIndex < 0)
            {
                return;
            }

            int laneHeight = EventsRenderer.VirtualTrackheight;
            int splitCount = SplitTrackCount;
            if (_splitView && splitCount > 0)
            {
                if (trackIndex < splitCount)
                {
                    if (_vScrollBarUpper != null)
                    {
                        int upperY = (int)(Math.Max(0, (trackIndex - 1) * laneHeight) * _zoom);
                        SetBarValue(_vScrollBarUpper, upperY);
                    }
                    return;
                }

                int lowerTrack = trackIndex - splitCount;
                int lowerY = (int)(Math.Max(0, (lowerTrack - 1) * laneHeight) * _zoom);
                SetBarValue(vScrollBar, lowerY);
                return;
            }

            int targetY = (int)(Math.Max(0, (trackIndex - 1) * laneHeight) * _zoom);
            SetBarValue(vScrollBar, targetY);
        }

        public void Redraw() 
        {
            Repaint();
        }

        #endregion // public defs

        #region private defs

        private const int VirtualLeftMargin = EventsRenderer.VirtualNoteWidth / 2 + 4;

        private const int UpperPaneTrackCount = 16;

        private Rectangle _viewablePixels = new Rectangle();

        private UI.StudioScrollBar _vScrollBarUpper;

        private TableLayoutPanel _scrollPanel;

        private bool _splitView;

        private bool _dragUpperPane;

        private readonly Timer _autoScrollTimer;

        private Point _autoScrollMouse;

        public bool SplitViewEnabled
        {
            get { return _splitView; }
            set
            {
                if (_splitView == value) return;
                _splitView = value;
                ApplySplitLayout();
                UpdateScrollbars();
                Redraw();
                RaiseViewSettingsChanged();
            }
        }

        private int SplitTrackCount
        {
            get
            {
                if (!_splitView) return 0;
                return Math.Min(UpperPaneTrackCount, _playerData == null ? 0 : _playerData.Tracks.Count);
            }
        }

        private int LowerPaneVirtualTop
        {
            get { return SplitTrackCount * EventsRenderer.VirtualTrackheight; }
        }

        private int UpperPaneHeight
        {
            get { return _splitView ? DrawingArea.Height / 2 : 0; }
        }

        private int UpperViewY
        {
            get { return _vScrollBarUpper == null ? 0 : (int)(_vScrollBarUpper.Value / _zoom); }
        }

        private int LowerViewY
        {
            get { return (int)(vScrollBar.Value / _zoom); }
        }

        private int ScreenToVirtualY(int screenY)
        {
            if (screenY < UpperPaneHeight)
            {
                return (int)(screenY / _zoom) + UpperViewY;
            }
            return (int)((screenY - UpperPaneHeight) / _zoom) + LowerPaneVirtualTop + LowerViewY;
        }

        private static void SetBarValue(UI.StudioScrollBar bar, int value)
        {
            bar.Value = Math.Max(bar.Minimum, Math.Min(bar.Maximum, value));
        }

        private Rectangle _drawableZone = new Rectangle();

        private PlayerData _playerData;

        private EditorDocumentContext _documentContext;

        private object _activeMoveUndoGroup;

        private object _activeResizeUndoGroup;

        private int _activeResizeLastX;

        private bool CanMutateDocument
        {
            get
            {
                string reason;
                return DocumentMutationGuard.CanMutate(_playerData, true, out reason);
            }
        }

        private bool _ignoreMouse = false;

        private bool _followTracksProgressWhilePlaying;

        private bool _isPlayerPlaying;

        private double _smoothVirtualTick;

        private float _zoom = DefaultZoom;

        private bool _ready = false;

        private int _noteValue = 8;

        private readonly ProgressBar _progress = new ProgressBar();

        private readonly Drag _drag = new Drag();

        private EventSelectMode _selectMode = null;

        public EventDisplayMode EventDisplayMode
        {
            get => EventsRenderer.EventDisplayMode;

            set
            {
                EventsRenderer.EventDisplayMode = value;
                Redraw();
                RaiseViewSettingsChanged();
            }
        }

        private void RaiseViewSettingsChanged()
        {
            ViewSettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        private void EditorControl_SizeChanged(object sender, EventArgs e) 
        {
            //DrawingArea.Invalidate();
            //updateTextBoxPosition();
        }

        private void UpdateBlockSize() 
        {
            if (!_ready) { return; }
            _selectMode.BlockSize.X = QuantizeVirtualStep;
            _selectMode.BlockSize.Y = EventsRenderer.VirtualTrackheight;
        }

        private int QuantizeVirtualStep
        {
            get
            {
                return Math.Max(
                    EventData.VirtualTickSize,
                    (int)((_playerData.TickPerMinute / Math.Max(1, _noteValue)) *
                        EventData.VirtualTickSize));
            }
        }

        private void selectMode_OnChangePosition(List<EventData> eventData, int trackDelta, int positionDelta) 
        {
            if (!CanMutateDocument)
            {
                return;
            }

            if (positionDelta != 0 || trackDelta != 0)
            {
                if (_documentContext != null)
                {
                    _documentContext.Edits.MoveSelection(
                        trackDelta,
                        positionDelta,
                        _activeMoveUndoGroup);
                }
                else
                {
                    UndoManager.ExecAction(new MoveEventAction(_playerData, eventData, trackDelta, positionDelta));
                }
            }
        }

        private void SelectMode_OnDeleteEvent(object sender, EventData[] events)
        {
            if (!CanMutateDocument)
            {
                return;
            }

            if (_documentContext != null)
            {
                _documentContext.Edits.DeleteSelection();
            }
            else
            {
                UndoManager.ExecAction(new RemoveEventAction(_playerData, events));
            }
        }

        private void selectMode_OnSelect(object sender, EventData[] events) 
        {
            if (_documentContext == null)
            {
                OnSelectItem?.Invoke(this, events);
            }
        }

        private void DrawingArea_MouseWheel(object sender, MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs handledArgs)
            {
                if (handledArgs.Handled)
                {
                    return;
                }
                handledArgs.Handled = true;
            }

            switch (Control.ModifierKeys)
            {
                case Keys.Alt:
                    float nextZoom = NextZoomStep(_zoom, e.Delta);
                    if (nextZoom != _zoom)
                    {
                        SetZoom(nextZoom);
                    }
                    break;
                case Keys.Control:
                    ScrollEditorPixel(hScrollBar.Value - e.Delta / 4, null);
                    break;
                default:
                    if (DrawingArea.PointToClient(Cursor.Position).Y < UpperPaneHeight)
                    {
                        SetBarValue(_vScrollBarUpper, _vScrollBarUpper.Value - e.Delta / 4);
                    }
                    else
                    {
                        SetBarValue(vScrollBar, vScrollBar.Value - e.Delta / 4);
                    }
                    break;
            }
        }

        private GraphicsWrapper m_gw = new GraphicsWrapper();

        private readonly DibBackBuffer _sceneBuffer = new DibBackBuffer();

        private readonly DibBackBuffer _backBuffer = new DibBackBuffer();

        private readonly SolidBrush _dividerBrush = new SolidBrush(UI.StudioDesignSystem.Border);

        private bool _sceneValid;
        private int _sceneWidth;
        private int _sceneHeight;
        private float _sceneZoom;
        private bool _sceneSplitView;
        private int _sceneUpperViewY;
        private int _sceneLowerViewY;
        private int _sceneOriginVirtualX;
        private double _sceneOriginVirtualExactX;
        private int _sceneNoteValue;
        private Rectangle _sceneDrawableZone;
        private EventData[] _sceneEventsRef;
        private IEventRenderer _sceneEventsTheme;
        private IZoneRenderer _sceneZonesTheme;
        private EventDisplayMode _sceneDisplayMode;

        private double EffectiveOriginVirtualX => _sceneValid ? _sceneOriginVirtualExactX : _viewablePixels.X;

        private bool IsFollowing => FollowTracksProgressWhilePlaying && IsPlayerPlaying && _playerData != null && (_playerData.CurrentTick < _playerData.MaxTick);

        // Paint-phase diagnostics (see DebugEventsMs); reset per frame.
        private double _diagScrollMs;
        private double _diagPanesMs;
        private double _diagProgressMs;
        private double _diagSelectMs;
        private double _diagEventsMs;

        // Single-signature entry point preserved for reflection-based tests.
        private void DrawToBuffer(Graphics g)
        {
            DrawToBufferDirect(g, new Rectangle(0, 0, DrawingArea.Width, DrawingArea.Height));
        }

        private void DrawToBufferDirect(Graphics g, Rectangle clipRect)
        {
            if (!_ready) { return; }

            var frameWatch = Stopwatch.StartNew();
            BeginFrameMetrics(frameWatch);
            if (_playerData == null) { return; }

            ConfigureFastGraphics(g);
            var gw = m_gw;
            gw.UpdateGraphics(g);

            var beatSize = Math.Max(1, EventData.VirtualTickSize * Math.Max(1, (int)_playerData.TickPerMinute));
            var blockSize = Math.Max(1, beatSize / Math.Max(1, _noteValue));

            int upperHeight = UpperPaneHeight;
            if (_splitView)
            {
                DrawPaneDirect(g, gw, 0, upperHeight, 0, UpperViewY, beatSize, blockSize, clipRect);
                DrawPaneDirect(g, gw, upperHeight, DrawingArea.Height - upperHeight, LowerPaneVirtualTop, LowerViewY, beatSize, blockSize, clipRect);
                DrawPaneDivider(g, upperHeight);
            }
            else
            {
                DrawPaneDirect(g, gw, 0, DrawingArea.Height, 0, LowerViewY, beatSize, blockSize, clipRect);
            }
            _diagPanesMs = frameWatch.Elapsed.TotalMilliseconds - _diagScrollMs;
        }

        private void BeginFrameMetrics(Stopwatch frameWatch)
        {
            GraphicsWrapper.DebugDrawImageCalls = 0;
            GraphicsWrapper.DebugUncachedDraws = 0;
            TracksRenderer.BeginFrameDiagnostics();
            _diagScrollMs = 0;
            _diagPanesMs = 0;
            _diagProgressMs = 0;
            _diagSelectMs = 0;
            _diagEventsMs = 0;

            if (IsFollowing)
            {
                int prevOriginX = _viewablePixels.X;
                const double spacing = 150;
                var pos = _smoothVirtualTick > spacing ? _smoothVirtualTick - spacing : _smoothVirtualTick;
                int maxH = Math.Max(hScrollBar.Minimum, hScrollBar.Maximum - hScrollBar.LargeChange);
                int targetH = Math.Max(hScrollBar.Minimum, Math.Min(maxH, (int)Math.Round(pos * _zoom)));
                if (hScrollBar.Value != targetH)
                {
                    hScrollBar.Value = targetH;
                }
                _viewablePixels.X = (int)(hScrollBar.Value / _zoom) - VirtualLeftMargin;
                _viewablePixels.Width = (int)Math.Ceiling((float)DrawingArea.Width / _zoom);
                _viewablePixels.Height = (int)Math.Ceiling((float)DrawingArea.Height / _zoom);
                if (_viewablePixels.X != prevOriginX)
                {
                    InvalidateRuler();
                }
                else
                {
                    float oldPx = (float)(_playheadStripLastVirtualX - EffectiveOriginVirtualX) * _zoom;
                    float newPx = (float)(_smoothVirtualTick - EffectiveOriginVirtualX) * _zoom;
                    InvalidateRulerPlayheadStrip(oldPx, newPx);
                }
            }

            _diagScrollMs = frameWatch.Elapsed.TotalMilliseconds;
        }

        private static void ConfigureFastGraphics(Graphics g)
        {
            g.CompositingQuality = CompositingQuality.HighSpeed;
            g.SmoothingMode = SmoothingMode.None;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;
        }

        private void DrawCachedFrame(int width, int height, Rectangle clipRect)
        {
            if (!_ready) { return; }

            var frameWatch = Stopwatch.StartNew();
            BeginFrameMetrics(frameWatch);
            if (_playerData == null) { return; }

            var beatSize = Math.Max(1, EventData.VirtualTickSize * Math.Max(1, (int)_playerData.TickPerMinute));
            var blockSize = Math.Max(1, beatSize / Math.Max(1, _noteValue));
            EventData[] currentEventsRef = _playerData.Tracks.Events;

            bool structuralMatch = _sceneValid &&
                _sceneWidth == width &&
                _sceneHeight == height &&
                _sceneZoom == _zoom &&
                _sceneSplitView == _splitView &&
                _sceneUpperViewY == UpperViewY &&
                _sceneLowerViewY == LowerViewY &&
                _sceneNoteValue == _noteValue &&
                _sceneDrawableZone == _drawableZone &&
                ReferenceEquals(_sceneEventsRef, currentEventsRef) &&
                ReferenceEquals(_sceneEventsTheme, EventsRenderer.Theme) &&
                ReferenceEquals(_sceneZonesTheme, ZonesRenderer.Theme) &&
                _sceneDisplayMode == EventsRenderer.EventDisplayMode;

            double exactShift = structuralMatch
                ? (_viewablePixels.X - _sceneOriginVirtualExactX) * (double)_zoom
                : 0.0;
            int shiftPx = structuralMatch ? (int)Math.Round(exactShift) : 0;
            bool canIncrementalScroll = structuralMatch &&
                shiftPx != 0 &&
                Math.Abs(shiftPx) < width / 2;

            bool sceneModified = false;
            if (structuralMatch && shiftPx == 0)
            {
                // Static viewport (or sub-half-pixel follow tick):
                // reuse cached _sceneBuffer with zero background/note redraws.
            }
            else if (canIncrementalScroll)
            {
                // Smooth horizontal scroll at ANY zoom level: shift cached scene pixels with
                // one memmove BitBlt and advance the exact pixel-locked virtual origin by
                // shiftPx / _zoom so newly exposed strips join seamlessly with zero drift.
                _sceneOriginVirtualExactX += shiftPx / (double)_zoom;
                _sceneOriginVirtualX = _viewablePixels.X;
                Rectangle exposedStrip = _sceneBuffer.ScrollHorizontal(shiftPx);
                RenderSceneRegion(_sceneBuffer.Graphics, beatSize, blockSize, exposedStrip);
                sceneModified = true;
            }
            else
            {
                // Full scene rebuild into _sceneBuffer.
                _sceneOriginVirtualExactX = _viewablePixels.X;
                _sceneOriginVirtualX = _viewablePixels.X;
                var fullRect = new Rectangle(0, 0, width, height);
                RenderSceneRegion(_sceneBuffer.Graphics, beatSize, blockSize, fullRect);
                _sceneValid = true;
                _sceneWidth = width;
                _sceneHeight = height;
                _sceneZoom = _zoom;
                _sceneSplitView = _splitView;
                _sceneUpperViewY = UpperViewY;
                _sceneLowerViewY = LowerViewY;
                _sceneNoteValue = _noteValue;
                _sceneDrawableZone = _drawableZone;
                _sceneEventsRef = currentEventsRef;
                _sceneEventsTheme = EventsRenderer.Theme;
                _sceneZonesTheme = ZonesRenderer.Theme;
                _sceneDisplayMode = EventsRenderer.EventDisplayMode;
                sceneModified = true;
            }

            // Composite cached scene + lightweight overlays (chrome, playhead, selection, divider).
            _backBuffer.CopyFrom(_sceneBuffer, clipRect, flushSource: sceneModified);
            RenderOverlayRegion(_backBuffer.Graphics, clipRect);
            _diagPanesMs = frameWatch.Elapsed.TotalMilliseconds - _diagScrollMs;
        }

        private void RenderSceneRegion(Graphics g, int beatSize, int blockSize, Rectangle region)
        {
            if (region.Width <= 0 || region.Height <= 0) { return; }
            ConfigureFastGraphics(g);
            var gw = m_gw;
            gw.UpdateGraphics(g);

            int upperHeight = UpperPaneHeight;
            if (_splitView)
            {
                RenderScenePane(g, gw, 0, upperHeight, 0, UpperViewY, beatSize, blockSize, region);
                RenderScenePane(g, gw, upperHeight, DrawingArea.Height - upperHeight, LowerPaneVirtualTop, LowerViewY, beatSize, blockSize, region);
            }
            else
            {
                RenderScenePane(g, gw, 0, DrawingArea.Height, 0, LowerViewY, beatSize, blockSize, region);
            }
        }

        private void RenderScenePane(
            Graphics g,
            GraphicsWrapper gw,
            int screenTop,
            int screenHeight,
            int virtualTop,
            int viewY,
            int beatSize,
            int blockSize,
            Rectangle clipRect)
        {
            if (screenHeight <= 0) { return; }
            var paneScreenRect = new Rectangle(0, screenTop, DrawingArea.Width, screenHeight);
            Rectangle visibleScreen = Rectangle.Intersect(paneScreenRect, clipRect);
            if (visibleScreen.IsEmpty) { return; }

            double originX = _sceneOriginVirtualExactX;
            int originFloorX = (int)Math.Floor(originX);
            int boundsY = virtualTop + viewY;
            float translateY = -(boundsY - screenTop / _zoom);
            int paneVirtualHeight = (int)Math.Ceiling(screenHeight / _zoom);
            int paneVirtualWidth = (int)Math.Ceiling(DrawingArea.Width / (double)_zoom) + 2;
            var fullBounds = new Rectangle(originFloorX, boundsY, paneVirtualWidth, paneVirtualHeight);

            int virtualClipLeft = (int)Math.Floor(originX + visibleScreen.Left / (double)_zoom) - 1;
            int virtualClipRight = (int)Math.Ceiling(originX + visibleScreen.Right / (double)_zoom) + 1;
            int cullLeft = Math.Max(originFloorX, virtualClipLeft);
            int cullWidth = Math.Max(1, Math.Min(fullBounds.Right, virtualClipRight) - cullLeft);
            var dirtyBounds = new Rectangle(cullLeft, boundsY, cullWidth, paneVirtualHeight);

            var phaseWatch = Stopwatch.StartNew();
            GraphicsState state = g.Save();
            try
            {
                g.ResetTransform();
                g.SetClip(visibleScreen, CombineMode.Replace);
                gw.BeginDeviceSpace(_zoom, _zoom, (float)(-originX * _zoom), translateY * _zoom);

                TracksRenderer.RenderTrackBackgroundAndGrid(gw, _playerData.Tracks, fullBounds, beatSize, blockSize, _playerData.VirtualMaxTick, _drawableZone, dirtyBounds);
                double afterBg = phaseWatch.Elapsed.TotalMilliseconds;

                TracksRenderer.RenderTrackEvents(gw, _playerData.Tracks, dirtyBounds, _drawableZone);
                gw.EndDeviceSpace();
                _diagEventsMs += phaseWatch.Elapsed.TotalMilliseconds - afterBg;
            }
            finally
            {
                g.Restore(state);
            }
        }

        private void RenderOverlayRegion(Graphics g, Rectangle clipRect)
        {
            ConfigureFastGraphics(g);
            var gw = m_gw;
            gw.UpdateGraphics(g);

            int upperHeight = UpperPaneHeight;
            if (_splitView)
            {
                RenderOverlayPane(g, gw, 0, upperHeight, 0, UpperViewY, clipRect);
                RenderOverlayPane(g, gw, upperHeight, DrawingArea.Height - upperHeight, LowerPaneVirtualTop, LowerViewY, clipRect);
                g.ResetClip();
                DrawPaneDivider(g, upperHeight);
            }
            else
            {
                RenderOverlayPane(g, gw, 0, DrawingArea.Height, 0, LowerViewY, clipRect);
            }
        }

        private void RenderOverlayPane(
            Graphics g,
            GraphicsWrapper gw,
            int screenTop,
            int screenHeight,
            int virtualTop,
            int viewY,
            Rectangle clipRect)
        {
            if (screenHeight <= 0) { return; }
            var paneScreenRect = new Rectangle(0, screenTop, DrawingArea.Width, screenHeight);
            Rectangle visibleScreen = Rectangle.Intersect(paneScreenRect, clipRect);
            if (visibleScreen.IsEmpty) { return; }

            double originX = _sceneOriginVirtualExactX;
            int originFloorX = (int)Math.Floor(originX);
            int boundsY = virtualTop + viewY;
            float translateY = -(boundsY - screenTop / _zoom);
            int paneVirtualHeight = (int)Math.Ceiling(screenHeight / _zoom);
            int paneVirtualWidth = (int)Math.Ceiling(DrawingArea.Width / (double)_zoom) + 2;
            var fullBounds = new Rectangle(originFloorX, boundsY, paneVirtualWidth, paneVirtualHeight);

            int virtualClipLeft = (int)Math.Floor(originX + visibleScreen.Left / (double)_zoom) - 1;
            int virtualClipRight = (int)Math.Ceiling(originX + visibleScreen.Right / (double)_zoom) + 1;
            int cullLeft = Math.Max(originFloorX, virtualClipLeft);
            int cullWidth = Math.Max(1, Math.Min(fullBounds.Right, virtualClipRight) - cullLeft);
            var dirtyBounds = new Rectangle(cullLeft, boundsY, cullWidth, paneVirtualHeight);

            var phaseWatch = Stopwatch.StartNew();
            GraphicsState state = g.Save();
            try
            {
                g.ResetTransform();
                g.SetClip(visibleScreen, CombineMode.Replace);
                gw.BeginDeviceSpace(_zoom, _zoom, (float)(-originX * _zoom), translateY * _zoom);

                TracksRenderer.RenderTrackChrome(gw, _playerData.Tracks, fullBounds, _drawableZone, dirtyBounds);
                double afterChrome = phaseWatch.Elapsed.TotalMilliseconds;

                _progress.Position = _smoothVirtualTick;
                _progress.Render(gw, fullBounds);
                double afterProgress = phaseWatch.Elapsed.TotalMilliseconds;
                _diagProgressMs += afterProgress - afterChrome;

                _selectMode?.Render(gw);
                _diagSelectMs += phaseWatch.Elapsed.TotalMilliseconds - afterProgress;

                gw.EndDeviceSpace();
            }
            finally
            {
                g.Restore(state);
            }
        }

        private void DrawPaneDirect(
            Graphics g,
            GraphicsWrapper gw,
            int screenTop,
            int screenHeight,
            int virtualTop,
            int viewY,
            int beatSize,
            int blockSize,
            Rectangle clipRect)
        {
            if (screenHeight <= 0) { return; }

            var paneScreenRect = new Rectangle(0, screenTop, DrawingArea.Width, screenHeight);
            Rectangle visibleScreen = clipRect.IsEmpty
                ? paneScreenRect
                : Rectangle.Intersect(paneScreenRect, clipRect);
            if (visibleScreen.IsEmpty)
            {
                return;
            }

            int boundsY = virtualTop + viewY;
            float translateY = -(boundsY - screenTop / _zoom);
            int paneVirtualHeight = (int)Math.Ceiling(screenHeight / _zoom);
            var fullBounds = new Rectangle(
                _viewablePixels.X,
                boundsY,
                _viewablePixels.Width,
                paneVirtualHeight);

            int virtualClipLeft = _viewablePixels.X + (int)Math.Floor(visibleScreen.Left / _zoom);
            int virtualClipRight = _viewablePixels.X + (int)Math.Ceiling(visibleScreen.Right / _zoom);
            int cullLeft = Math.Max(_viewablePixels.X, virtualClipLeft);
            int cullWidth = Math.Max(1, Math.Min(_viewablePixels.Right, virtualClipRight) - cullLeft);

            var dirtyBounds = new Rectangle(
                cullLeft,
                boundsY,
                cullWidth,
                paneVirtualHeight);

            var phaseWatch = Stopwatch.StartNew();
            GraphicsState state = g.Save();
            try
            {
                g.ResetTransform();
                g.SetClip(visibleScreen, CombineMode.Replace);
                gw.BeginDeviceSpace(_zoom, _zoom, -_viewablePixels.X * _zoom, translateY * _zoom);

                TracksRenderer.RenderTracskList(gw, _playerData.Tracks, fullBounds, beatSize, blockSize, _playerData.VirtualMaxTick, _drawableZone, dirtyBounds);
                double afterTracks = phaseWatch.Elapsed.TotalMilliseconds;

                _progress.Position = _smoothVirtualTick;
                _progress.Render(gw, fullBounds);
                double afterProgress = phaseWatch.Elapsed.TotalMilliseconds;
                _diagProgressMs += afterProgress - afterTracks;

                _selectMode?.Render(gw);
                double afterSelect = phaseWatch.Elapsed.TotalMilliseconds;
                _diagSelectMs += afterSelect - afterProgress;

                TracksRenderer.RenderTrackEvents(gw, _playerData.Tracks, dirtyBounds, _drawableZone);
                gw.EndDeviceSpace();
                _diagEventsMs += phaseWatch.Elapsed.TotalMilliseconds - afterSelect;
            }
            finally
            {
                g.Restore(state);
            }
        }

        private void DrawPaneDivider(Graphics g, int y)
        {
            g.FillRectangle(_dividerBrush, 0, y - 1, DrawingArea.Width, 3);
        }

        private void EditorControl_KeyPress(object sender, KeyPressEventArgs e) 
        {
            byte countFrom = (byte)'1';
            byte countTo = (byte)'9';
            byte kc = (byte)e.KeyChar;

            if ((kc >= countFrom) && (kc <= countTo)) {
                OnRequestEvent?.Invoke((byte)(kc - countFrom));
            }            
        }

        private void DrawingArea_DoubleClick(object sender, EventArgs e) 
        {
            if (!(e is MouseEventArgs mouseEvent) || _selectMode == null) { return; }

            _selectMode.MouseDoubleClick(
                (int)(mouseEvent.X / _zoom) + _viewablePixels.X,
                ScreenToVirtualY(mouseEvent.Y),
                mouseEvent.Button
            );
        }

        private void UndoManager_OnUndoRedo(object sender, UndoManager.Action action) 
        {
            if (
                action == UndoManager.Action.Undo ||
                action == UndoManager.Action.Redo
            ) {
                // _selectMode.ClearSelection();
            }

            OnUndoRedo?.Invoke(UndoManager, null);
        }

        private void DrawingArea_Paint(object sender, PaintEventArgs e)
        {
            _lastPaintStartAtMs = _debugClock.Elapsed.TotalMilliseconds;
            var paintWatch = Stopwatch.StartNew();
            try
            {
                int width = DrawingArea.Width;
                int height = DrawingArea.Height;
                Rectangle clip = e.ClipRectangle.IsEmpty
                    ? new Rectangle(0, 0, width, height)
                    : e.ClipRectangle;

                if (_sceneBuffer.EnsureSize(width, height) && _backBuffer.EnsureSize(width, height))
                {
                    DrawCachedFrame(width, height, clip);
                    _backBuffer.Present(e.Graphics, clip);
                }
                else
                {
                    DrawToBufferDirect(e.Graphics, clip);
                }
            }
            finally
            {
                paintWatch.Stop();
                DebugPaintCount++;
                DebugPaintMilliseconds = paintWatch.Elapsed.TotalMilliseconds;
                double nowMs = _debugClock.Elapsed.TotalMilliseconds;
                DebugLastPaintDeltaMs = DebugLastPaintAtMs > 0 ? nowMs - DebugLastPaintAtMs : 0;
                DebugLastPaintAtMs = nowMs;
            }
        }

        public void UpdateScrollbars() 
        {
            ApplyScrollBarBounds(
                hScrollBar,
                (int)Math.Floor((_drawableZone.Width + VirtualLeftMargin) * _zoom),
                DrawingArea.Width);

            int upperPaneHeight = UpperPaneHeight;
            int lowerPaneHeight = Math.Max(1, DrawingArea.Height - upperPaneHeight);

            if (_vScrollBarUpper != null)
            {
                ApplyScrollBarBounds(
                    _vScrollBarUpper,
                    (int)Math.Floor(SplitTrackCount * EventsRenderer.VirtualTrackheight * _zoom),
                    Math.Max(1, upperPaneHeight));
            }

            ApplyScrollBarBounds(
                vScrollBar,
                (int)Math.Floor(Math.Max(0, _drawableZone.Height - SplitTrackCount * EventsRenderer.VirtualTrackheight) * _zoom),
                lowerPaneHeight);

            _viewablePixels.X = (int)(hScrollBar.Value / _zoom) - VirtualLeftMargin;
            _viewablePixels.Width = (int)Math.Ceiling((float)DrawingArea.Width / _zoom);
            _viewablePixels.Height = (int)Math.Ceiling((float)DrawingArea.Height / _zoom);
        }

        private static void ApplyScrollBarBounds(UI.StudioScrollBar bar, int max, int largeChange)
        {
            int clampedMax = Math.Max(bar.Minimum, max);
            int clampedLarge = Math.Max(1, largeChange);
            if (bar.Maximum != clampedMax)
            {
                bar.Maximum = clampedMax;
            }
            if (bar.LargeChange != clampedLarge)
            {
                bar.LargeChange = clampedLarge;
            }
            int maxValue = Math.Max(bar.Minimum, clampedMax - clampedLarge);
            int clampedValue = Math.Min(bar.Value, maxValue);
            if (bar.Value != clampedValue)
            {
                bar.Value = clampedValue;
            }
            bool shouldEnable = clampedMax > clampedLarge;
            if (bar.Enabled != shouldEnable)
            {
                bar.Enabled = shouldEnable;
            }
        }

        private void vScrollBar_ValueChanged(object sender, EventArgs e) 
        {
            if (!IsFollowing)
            {
                UpdateScrollbars();
            }
            DrawingArea.Invalidate();
            _trackHeaderPanel?.Invalidate();
        }

        private void hScrollBar_ValueChanged(object sender, EventArgs e)
        {
            if (IsFollowing)
            {
                return;
            }

            UpdateScrollbars();
            DrawingArea.Invalidate();
            _rulerPanel?.Invalidate();
        }

        private void DrawingArea_MouseDown(object sender, MouseEventArgs e) 
        {
            ActiveControl = null;

            if (null == _selectMode)
            {
                return;
            }

            if (!IsPlayerPlaying)
            {
                Redraw();
            }

            TimelineTool activeTool = _documentContext == null
                ? TimelineTool.Select
                : _documentContext.Interaction.Tool;

            // Alt + left, middle click, or the explicit Pan tool enters viewport movement.
            if (e.Button == MouseButtons.Middle ||
                e.Button == MouseButtons.Left &&
                    (Control.ModifierKeys == Keys.Alt || activeTool == TimelineTool.Pan))
            {
                _dragUpperPane = e.Y < UpperPaneHeight;
                _drag.Start(e.X, e.Y, 0, 0);
                return;
            }

            int virtualX = (int)(e.X / _zoom) + _viewablePixels.X;
            int virtualY = ScreenToVirtualY(e.Y);

            if (e.Button == MouseButtons.Left &&
                activeTool == TimelineTool.Draw &&
                _documentContext != null)
            {
                CreateEventAt(virtualX, virtualY);
                return;
            }

            if (e.Button == MouseButtons.Left &&
                activeTool == TimelineTool.Erase &&
                _documentContext != null)
            {
                EventData eraseTarget = _selectMode.GetEventAtPos(virtualX, virtualY);
                if (eraseTarget != null)
                {
                    _documentContext.Selection.Replace(new[] { eraseTarget });
                    _documentContext.Edits.DeleteSelection();
                }
                return;
            }

            if (e.Button == MouseButtons.Left &&
                activeTool == TimelineTool.Resize &&
                _documentContext != null)
            {
                EventData resizeTarget = _selectMode.GetEventAtPos(virtualX, virtualY);
                if (resizeTarget != null && resizeTarget.EventType == EventType.Note)
                {
                    if (!_documentContext.Selection.Items.Contains(resizeTarget))
                    {
                        _documentContext.Selection.Replace(new[] { resizeTarget });
                    }
                    _activeResizeUndoGroup = new object();
                    _activeResizeLastX = _selectMode.EvaluateBlock(virtualX, true);
                    _documentContext.Interaction.Begin(
                        TimelineInteractionKind.ResizingEnd,
                        new TimelineInteractionAnchor(
                            resizeTarget.VirtualTick + resizeTarget.VirtualDuration,
                            (int)resizeTarget.TrackId));
                    Cursor = Cursors.SizeWE;
                }
                return;
            }

            bool leftAndControlPressed =
                e.Button == MouseButtons.Left && Control.ModifierKeys == Keys.Control;
            bool additiveSelection =
                e.Button == MouseButtons.Left &&
                (Control.ModifierKeys == Keys.Shift || leftAndControlPressed);

            _activeMoveUndoGroup = new object();

            if (_selectMode != null)
            {
                bool res = _selectMode.MouseDown(
                    virtualX,
                    virtualY,
                    e.Button,
                    additiveSelection
                );

                if (res)
                {
                    return;
                }
            }

            // Empty Select click parks the playhead only while stopped/paused —
            // scrubbing mid-playback would yank the transport and restart audio.
            if (e.Button == MouseButtons.Left &&
                activeTool == TimelineTool.Select &&
                !additiveSelection &&
                _selectMode != null)
            {
                if (IsPlayerPlaying)
                {
                    return;
                }

                int seekTick = Math.Max(0, _selectMode.EvaluateBlock(virtualX, true));
                SetPlayheadPosition(seekTick);
                if (_playerData != null)
                {
                    _playerData.CurrentTick = seekTick / EventData.VirtualTickSize;
                }
                if (PlayheadSeekRequested != null)
                {
                    PlayheadSeekRequested(this, seekTick);
                }
                Redraw();
                return;
            }

            if (leftAndControlPressed) {

                if (!CanMutateDocument)
                {
                    return;
                }

                if (TemplateEvent == null)
                {
                    return;
                }

                CreateEventAt(virtualX, virtualY);
                return;
            }

            Focus();
        }

        private void CreateEventAt(int virtualX, int virtualY)
        {
            if (!CanMutateDocument || TemplateEvent == null || _selectMode == null)
            {
                return;
            }

            int trackIndex =
                _selectMode.EvaluateBlock(virtualY, false) /
                EventsRenderer.VirtualTrackheight;
            int virtualTick = _selectMode.EvaluateBlock(virtualX, true);

            if (_documentContext != null)
            {
                _documentContext.Edits.CreateEvent(
                    TemplateEvent,
                    (uint)Math.Max(0, trackIndex),
                    Math.Max(0, virtualTick));
            }
            else
            {
                var created = TemplateEvent.Clone() as EventData;
                created.VirtualTick = Math.Max(0, virtualTick);
                created.TrackId = (uint)Math.Max(0, trackIndex);
                UndoManager.ExecAction(new AddEventAction(
                    _playerData,
                    new List<EventData> { created }));
            }
            Redraw();
        }

        private void DrawingArea_SizeChanged(object sender, EventArgs e) 
        {
            _ignoreMouse = true;
            hScrollBar.LargeChange = DrawingArea.Width + 16;
            hScrollBar.Value = Math.Max(0, Math.Min(hScrollBar.Value, hScrollBar.Maximum - hScrollBar.LargeChange));
            if (_vScrollBarUpper != null)
            {
                _vScrollBarUpper.LargeChange = UpperPaneHeight + 16;
                _vScrollBarUpper.Value = Math.Max(0, Math.Min(_vScrollBarUpper.Value, _vScrollBarUpper.Maximum - _vScrollBarUpper.LargeChange));
            }
            vScrollBar.LargeChange = (DrawingArea.Height - UpperPaneHeight) + 16;
            vScrollBar.Value = Math.Max(0, Math.Min(vScrollBar.Value, vScrollBar.Maximum - vScrollBar.LargeChange));
        }

        private void DrawingArea_MouseMove(object sender, MouseEventArgs e) 
        {
            if (_ignoreMouse)
            {
                _ignoreMouse = false;
                return;
            }

            var xx = (int)(e.X / _zoom) + _viewablePixels.X;
            var yy = ScreenToVirtualY(e.Y);

            var shouldReDraw = false;

            if (_drag.Active)
            {
                var newX = e.X;
                var newY = e.Y;
                var xDelta = newX - _drag.X;
                var yDelta = newY - _drag.Y;
                ScrollEditorPixel(hScrollBar.Value - xDelta, null);
                if (_dragUpperPane)
                {
                    SetBarValue(_vScrollBarUpper, _vScrollBarUpper.Value - yDelta);
                }
                else
                {
                    SetBarValue(vScrollBar, vScrollBar.Value - yDelta);
                }
                _drag.X = newX;
                _drag.Y = newY;
                shouldReDraw = true;
            }
            else if (_activeResizeUndoGroup != null &&
                e.Button == MouseButtons.Left &&
                _documentContext != null)
            {
                int snappedX = _selectMode.EvaluateBlock(xx, true);
                int delta = snappedX - _activeResizeLastX;
                if (delta != 0 &&
                    _documentContext.Edits.ResizeSelection(
                        delta,
                        _activeResizeUndoGroup))
                {
                    _activeResizeLastX = snappedX;
                }
                shouldReDraw = true;
            }
            else if ((e.Button == MouseButtons.Left || e.Button == MouseButtons.Right) && _selectMode != null)
            {
                if (_selectMode != null)
                {
                    _selectMode.MouseDrag(xx, yy);
                    if (_selectMode.IsBoxSelecting)
                    {
                        UpdateBoxSelectAutoScroll(e.X, e.Y);
                    }
                    shouldReDraw = true;
                }
            }
            else
            {
                if (_documentContext != null &&
                    _documentContext.Interaction.Tool == TimelineTool.Resize &&
                    _selectMode != null)
                {
                    EventData hover = _selectMode.GetEventAtPos(xx, yy);
                    Cursor = hover != null && hover.EventType == EventType.Note
                        ? Cursors.SizeWE
                        : Cursors.Default;
                }
                else
                {
                    _selectMode?.MouseMove(xx, yy);
                }
            }

            if (shouldReDraw && !IsPlayerPlaying)
            {
                Redraw();
            }
        }

        private void DrawingArea_MouseUp(object sender, MouseEventArgs e) 
        {
            _drag.Stop();
            _autoScrollTimer.Stop();

            _selectMode?.MouseUp();
            _activeMoveUndoGroup = null;
            _activeResizeUndoGroup = null;
            if (_documentContext != null)
            {
                _documentContext.Interaction.Complete();
            }

            if (!IsPlayerPlaying)
            {
                Redraw();
            }
        }

        /// <summary>
        /// Auto scroll step in screen pixels for a mouse overshoot beyond the editor edge
        /// </summary>
        private static int AutoScrollStep(int overshoot)
        {
            return Math.Min(48, 8 + overshoot / 4);
        }

        /// <summary>
        /// Track the box selection mouse position and toggle edge auto scrolling
        /// </summary>
        private void UpdateBoxSelectAutoScroll(int x, int y)
        {
            _autoScrollMouse = new Point(x, y);

            bool outside = x < 0 || x > DrawingArea.Width || y < 0 || y > DrawingArea.Height;
            if (outside)
            {
                if (!_autoScrollTimer.Enabled)
                {
                    _autoScrollTimer.Start();
                }
            }
            else
            {
                _autoScrollTimer.Stop();
            }
        }

        private void AutoScrollTimer_Tick(object sender, EventArgs e)
        {
            if (_selectMode == null || !_selectMode.IsBoxSelecting)
            {
                _autoScrollTimer.Stop();
                return;
            }

            int x = _autoScrollMouse.X;
            int y = _autoScrollMouse.Y;

            int dx = 0;
            if (x < 0) dx = -AutoScrollStep(-x);
            else if (x > DrawingArea.Width) dx = AutoScrollStep(x - DrawingArea.Width);

            int dy = 0;
            if (y < 0) dy = -AutoScrollStep(-y);
            else if (y > DrawingArea.Height) dy = AutoScrollStep(y - DrawingArea.Height);

            if (dx == 0 && dy == 0)
            {
                _autoScrollTimer.Stop();
                return;
            }

            if (dx != 0)
            {
                SetBarValue(hScrollBar, hScrollBar.Value + dx);
            }
            if (dy != 0)
            {
                UI.StudioScrollBar bar = _splitView && y < UpperPaneHeight ? _vScrollBarUpper : vScrollBar;
                SetBarValue(bar, bar.Value + dy);
            }

            // Re-evaluate the selection so the box keeps tracking the mouse while scrolling
            _selectMode.MouseDrag(
                (int)(x / _zoom) + _viewablePixels.X,
                ScreenToVirtualY(y));
            Redraw();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData) 
        {
            if (_documentContext == null)
            {
                if (keyData != Keys.Delete)
                {
                    return base.ProcessCmdKey(ref msg, keyData);
                }
                if (CanMutateDocument && _selectMode != null)
                {
                    _selectMode.DeleteSelection();
                }
                return true;
            }

            if (keyData == Keys.Escape)
            {
                _documentContext.Interaction.Cancel();
                _documentContext.Selection.Clear();
                Redraw();
                return true;
            }
            if (keyData == Keys.Delete || keyData == Keys.Back)
            {
                _documentContext.Edits.DeleteSelection();
                return true;
            }
            if (keyData == (Keys.Control | Keys.A))
            {
                SelectAll();
                return true;
            }
            if (keyData == (Keys.Control | Keys.C))
            {
                _documentContext.Clipboard.CopySelection();
                return true;
            }
            if (keyData == (Keys.Control | Keys.X))
            {
                _documentContext.Clipboard.CutSelection();
                return true;
            }
            if (keyData == (Keys.Control | Keys.V))
            {
                _documentContext.Clipboard.PasteAt(_documentContext.Model.VirtualCurrentTick);
                return true;
            }

            int multiplier = (keyData & Keys.Shift) == Keys.Shift ? 4 : 1;
            Keys keyCode = keyData & Keys.KeyCode;
            if (keyCode == Keys.Left || keyCode == Keys.Right)
            {
                int direction = keyCode == Keys.Left ? -1 : 1;
                _documentContext.Edits.MoveSelection(
                    0,
                    direction * QuantizeVirtualStep * multiplier);
                return true;
            }
            if (keyCode == Keys.Up || keyCode == Keys.Down)
            {
                int direction = keyCode == Keys.Up ? -1 : 1;
                _documentContext.Edits.MoveSelection(direction * multiplier, 0);
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        #endregion // private defs

        private void DrawingArea_Resize(object sender, EventArgs e)
        {
            UpdateScrollbars();
            DrawingArea.Invalidate();
            InvalidateHeaders();
        }

        private void NoteAddedOrRemoved(object sender, EventArgs e)
        {
            int prevWidth = _drawableZone.Width;
            int prevHeight = _drawableZone.Height;
            UpdateDrawableZone();
            if (IsHandleCreated && (_drawableZone.Width != prevWidth || _drawableZone.Height != prevHeight))
            {
                UpdateScrollbars();
            }
        }

        private void tableLayoutPanel1_Paint(object sender, PaintEventArgs e)
        {

        }
    }
}
