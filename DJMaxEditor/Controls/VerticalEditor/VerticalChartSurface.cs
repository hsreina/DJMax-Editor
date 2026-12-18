using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.Controls.Editor.Renderers.Events;
using DJMaxEditor.DJMax;
using DJMaxEditor.Editor;
using DJMaxEditor.Modes;
using DJMaxEditor.UI;
using DJMaxEditor.Undo.Action;

namespace DJMaxEditor.Controls.VerticalEditor
{
    /// <summary>
    /// Dedicated bottom-up vertical scrolling rhythm game (VSRG) chart editor surface
    /// for DJMax Respect V, DJMax Trilogy, and EZ2ON REBOOT: R. Implements
    /// <see cref="IEditorSurface"/> with full undoable editing through
    /// <see cref="ChartEditController"/>, <see cref="ChartSelectionService"/>, and
    /// <see cref="ChartClipboardService"/>, and 240Hz-capable presentation via
    /// <see cref="DibBackBuffer"/>.
    /// </summary>
    public sealed class VerticalChartSurface : UserControl, IEditorSurface
    {
        private const int MinimapBuckets = 128;
        private const int ResizeHitTolerancePx = 6;
        private const int TapDefaultDurationNative = 6;

        private readonly Panel _topBar;
        private readonly FlowLayoutPanel _topBarFlow;
        private readonly StudioDropdown _styleCombo;
        private readonly StudioDropdown _keyModeCombo;
        private readonly StudioDropdown _layerCombo;
        private readonly Button _bgmToggleButton;
        private readonly Button _waveToggleButton;
        private readonly Button _mirrorButton;
        private readonly Button _toolsButton;
        private readonly ContextMenuStrip _toolsMenu;
        private readonly ToolTip _topBarToolTip;
        private readonly Label _hintLabel;
        private readonly VerticalCanvasControl _canvas;
        private readonly Timer _actionToastTimer;
        private readonly SolidBrush _toastBgBrush = new SolidBrush(Color.FromArgb(238, 17, 25, 40));
        private readonly SolidBrush _toastAccentBrush = new SolidBrush(StudioDesignSystem.PulseCyan);
        private readonly SolidBrush _toastWarnBrush = new SolidBrush(Color.FromArgb(255, 245, 184, 65));
        private readonly Pen _toastAccentPen = new Pen(StudioDesignSystem.PulseCyan, 1.5f);
        private readonly Pen _toastWarnPen = new Pen(Color.FromArgb(255, 245, 184, 65), 1.5f);

        private readonly VerticalEditorLayout _layout = new VerticalEditorLayout();
        private readonly VerticalChartRenderer _renderer = new VerticalChartRenderer();
        private readonly VerticalRenderOverlayState _overlay = new VerticalRenderOverlayState();
        private readonly DibBackBuffer _backBuffer = new DibBackBuffer();
        private readonly Stopwatch _playbackClock = Stopwatch.StartNew();

        private EditorDocumentContext _document;
        private VsrgModeProfile _profile;
        private VsrgGameStyle? _styleOverride;
        private int? _keyCountOverride;
        private VerticalEditLayer _editLayer = VerticalEditLayer.Keys;
        private List<VerticalAuxColumn> _auxColumns = new List<VerticalAuxColumn>();

        // Spatial lookup cache rebuilt lazily only when chart topology mutates.
        private EventData[] _indexedEvents = Array.Empty<EventData>();
        private int _maxEventVirtualDuration;
        private double _maxChartVirtualTick = 192 * EventData.VirtualTickSize * 16;
        private int[] _minimapDensity = new int[MinimapBuckets];
        private int _minimapDensityVersion;
        private bool _indexDirty = true;
        private readonly List<EventData> _visibleScratch = new List<EventData>(512);

        private int _playheadVirtualTick;
        private double _playheadPositionVirtualTick;
        private bool _isPlaybackActive;
        private bool _followPlayback;
        private int _quantizeDivision = 8;
        private IEventRenderer _eventTheme;
        private bool _updatingTopBar;
        private int _shuffleCounter = 1;
        private VsrgChartStats _cachedChartStats;
        private bool _statsDirty = true;
        private bool _showWaveform = true;
        private VerticalWaveformSnapshot _waveformSnapshot;
        private bool _waveformDirty = true;
        private bool _waveformBuilding;
        private int _waveformGeneration;

        // Transient visual feedback toast & button pulse for MIRROR / TOOLS transforms.
        private string _actionToastText;
        private bool _actionToastIsWarning;
        private double _actionToastExpiresAtMs;
        private Button _pulsedButton;
        private double _buttonPulseExpiresAtMs;

        // Interactive pointer gesture state.
        private enum DragKind
        {
            None,
            Pan,
            MinimapScrub,
            BoxSelect,
            MoveSelection,
            ResizeSelection,
            DrawLongNote,
            EraseSweep
        }

        private DragKind _dragKind = DragKind.None;
        private Point _dragStartPoint;
        private Point _lastPointerPoint;
        private double _panStartOriginTick;
        private int _panStartAuxScrollPx;
        private object _activeUndoGroupKey;
        private int _dragAnchorSnappedTick;
        private int _dragAnchorVisualCol;
        private int _dragLastAppliedTickDelta;
        private int _dragLastAppliedColDelta;
        private int _resizeLastSnappedTick;
        private EventData _drawCreatedEvent;
        private int _drawStartVirtualTick;
        private readonly HashSet<EventData> _erasedDuringSweep = new HashSet<EventData>();

        public event EventHandler ZoomChanged;
        public event EventHandler<int> PlayheadSeekRequested;
        public event EventHandler<EventData[]> OnSelectItem;
        public event EventHandler<EventData> AuditionRequested;

        /// <summary>
        /// Optional provider supplying the currently selected instrument from the Sounds panel
        /// when creating notes in Draw tool.
        /// </summary>
        public Func<InstrumentData> ActiveInstrumentProvider { get; set; }

        /// <summary>Optional audio player used to extract decoded PCM peaks for the waveform underlay.</summary>
        public Func<IAudioPlayer> AudioPlayerProvider { get; set; }

        /// <summary>Optional provider returning the FMOD sound-context key for the bound document.</summary>
        public Func<string> SoundContextKeyProvider { get; set; }

        public VerticalChartSurface()
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = StudioDesignSystem.Void;
            TabStop = true;

            _topBar = new Panel
            {
                BackColor = StudioDesignSystem.Deck,
                Dock = DockStyle.Top,
                Height = 36,
                Padding = new Padding(8, 5, 8, 6)
            };
            _topBar.Paint += TopBar_Paint;

            _topBarFlow = new FlowLayoutPanel
            {
                AutoSize = false,
                BackColor = StudioDesignSystem.Deck,
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                WrapContents = false
            };

            _styleCombo = CreateCompactCombo(BuildStyleComboItems());
            _styleCombo.SelectedIndexChanged += delegate
            {
                if (_updatingTopBar || _styleCombo.SelectedIndex < 0) return;
                switch (_styleCombo.SelectedIndex)
                {
                    case 1: _styleOverride = VsrgGameStyle.DjmaxRespectV; break;
                    case 2: _styleOverride = VsrgGameStyle.DjmaxTrilogy; break;
                    case 3: _styleOverride = VsrgGameStyle.Ez2OnReboot; break;
                    default: _styleOverride = null; break;
                }
                RebuildProfileAndAuxColumns();
                RequestRepaint();
            };

            _keyModeCombo = CreateCompactCombo(BuildKeyModeComboItems());
            _keyModeCombo.SelectedIndexChanged += delegate
            {
                if (_updatingTopBar || _keyModeCombo.SelectedIndex < 0) return;
                switch (_keyModeCombo.SelectedIndex)
                {
                    case 1: _keyCountOverride = 4; break;
                    case 2: _keyCountOverride = 5; break;
                    case 3: _keyCountOverride = 6; break;
                    case 4: _keyCountOverride = 7; break;
                    case 5: _keyCountOverride = 8; break;
                    default: _keyCountOverride = null; break;
                }
                RebuildProfileAndAuxColumns();
                RequestRepaint();
            };

            _layerCombo = CreateCompactCombo(BuildLayerComboItems());
            _layerCombo.SelectedIndexChanged += delegate
            {
                if (_updatingTopBar || _layerCombo.SelectedIndex < 0) return;
                _editLayer = (VerticalEditLayer)_layerCombo.SelectedIndex;
                UpdateHintText();
                RequestRepaint();
            };

            _bgmToggleButton = CreateCompactButton(StudioLocale.T("BGM COLS", "BGM 轨"));
            _bgmToggleButton.Click += delegate
            {
                _layout.ShowAuxColumns = !_layout.ShowAuxColumns;
                StyleToggle(_bgmToggleButton, _layout.ShowAuxColumns);
                RequestRepaint();
            };
            StyleToggle(_bgmToggleButton, _layout.ShowAuxColumns);

            _waveToggleButton = CreateCompactButton(StudioLocale.T("WAVE", "波形"));
            _waveToggleButton.Click += delegate
            {
                ShowWaveform = !_showWaveform;
            };
            StyleToggle(_waveToggleButton, _showWaveform);

            _mirrorButton = CreateCompactButton(StudioLocale.T("MIRROR", "镜像"));
            _mirrorButton.Click += delegate { ApplyMirrorMenu(); };

            _topBarToolTip = new ToolTip
            {
                AutoPopDelay = 8000,
                InitialDelay = 350,
                ReshowDelay = 150
            };

            _actionToastTimer = new Timer { Interval = 180 };
            _actionToastTimer.Tick += ActionToastTimer_Tick;

            _toolsMenu = BuildToolsMenu();
            _toolsButton = CreateCompactButton(StudioLocale.T("TOOLS ▾", "工具 ▾"));
            UpdateTopBarToolTips();
            StudioLocale.LanguageChanged += OnLocaleChanged;
            _toolsButton.Click += delegate
            {
                if (_toolsMenu != null && !_toolsMenu.IsDisposed)
                {
                    RefreshToolsMenuState();
                    _toolsMenu.Show(_toolsButton, new Point(0, _toolsButton.Height));
                }
            };

            _hintLabel = new Label
            {
                AutoSize = true,
                Font = StudioDesignSystem.BodyFont(8.5f),
                ForeColor = StudioDesignSystem.Muted,
                Margin = new Padding(10, 4, 0, 0),
                Text = "LMB Select/Draw · Drag Up LN · RMB Erase · Tab Layer"
            };

            _topBarFlow.Controls.Add(_styleCombo);
            _topBarFlow.Controls.Add(_keyModeCombo);
            _topBarFlow.Controls.Add(_layerCombo);
            _topBarFlow.Controls.Add(_bgmToggleButton);
            _topBarFlow.Controls.Add(_waveToggleButton);
            _topBarFlow.Controls.Add(_mirrorButton);
            _topBarFlow.Controls.Add(_toolsButton);
            _topBarFlow.Controls.Add(_hintLabel);
            _topBar.Controls.Add(_topBarFlow);
            RefreshTopBarMetrics();

            _canvas = new VerticalCanvasControl(this)
            {
                Dock = DockStyle.Fill,
                BackColor = StudioDesignSystem.Void,
                TabStop = true
            };

            Controls.Add(_canvas);
            Controls.Add(_topBar);
        }

        public Control View => this;

        public bool SupportsEditing => true;

        public EditorDocumentContext Document => _document;

        public VsrgModeProfile ActiveProfile => _profile;

        public VerticalEditorLayout LayoutMetrics => _layout;

        public VerticalEditLayer EditLayer
        {
            get { return _editLayer; }
            set
            {
                if (_editLayer == value) return;
                _editLayer = value;
                _updatingTopBar = true;
                try
                {
                    int idx = (int)value;
                    if (idx >= 0 && idx < _layerCombo.Items.Count)
                    {
                        _layerCombo.SelectedIndex = idx;
                    }
                }
                finally
                {
                    _updatingTopBar = false;
                }
                UpdateHintText();
                RequestRepaint();
            }
        }

        public int QuantizeDivision
        {
            get { return _quantizeDivision; }
            set
            {
                int clamped = Math.Max(1, value);
                if (_quantizeDivision == clamped) return;
                _quantizeDivision = clamped;
                RequestRepaint();
            }
        }

        public IEventRenderer EventTheme
        {
            get { return _eventTheme; }
            set
            {
                if (object.ReferenceEquals(_eventTheme, value) &&
                    (_renderer.NoteSkin == null || RespectVEditorNoteSkinCache.IsAlive(_renderer.NoteSkin)))
                {
                    return;
                }
                _eventTheme = value;
                RefreshRendererNoteSkin();
                RequestRepaint();
            }
        }

        private void RefreshRendererNoteSkin()
        {
            if (_eventTheme is RespectVNoteEventRenderer rvRenderer)
            {
                _renderer.NoteSkin = rvRenderer.GetLoadedSkin();
            }
            else if (_eventTheme is TrilogyThemeRenderer trilogyRenderer)
            {
                _renderer.NoteSkin = trilogyRenderer.GetLoadedSkin();
            }
            else
            {
                _renderer.NoteSkin = null;
            }
        }

        public bool FollowPlayback
        {
            get { return _followPlayback; }
            set { _followPlayback = value; }
        }

        public bool IsPlaybackActive
        {
            get { return _isPlaybackActive; }
            set
            {
                _isPlaybackActive = value;
                RequestRepaint();
            }
        }

        public bool ShowWaveform
        {
            get { return _showWaveform; }
            set
            {
                if (_showWaveform == value) return;
                _showWaveform = value;
                StyleToggle(_waveToggleButton, _showWaveform);
                if (_showWaveform && _waveformSnapshot == null)
                {
                    _waveformDirty = true;
                }
                RequestRepaint();
            }
        }

        public void InvalidateWaveform()
        {
            _waveformGeneration++;
            _waveformSnapshot = null;
            _waveformDirty = true;
            _waveformBuilding = false;
            RequestRepaint();
        }

        internal VerticalWaveformSnapshot RebuildWaveformSync()
        {
            IAudioPlayer audio = AudioPlayerProvider?.Invoke();
            if (_document?.Model == null || audio == null)
            {
                _waveformSnapshot = null;
                _waveformDirty = false;
                return null;
            }
            string key = SoundContextKeyProvider?.Invoke() ?? _document.SourcePath ?? string.Empty;
            _waveformSnapshot = VerticalWaveformBuilder.Build(_document.Model, audio, key);
            _waveformDirty = false;
            return _waveformSnapshot;
        }

        public double TimeZoom => _layout.PixelsPerVirtualTick;

        public int PlayheadVirtualTick
        {
            get { return _playheadVirtualTick; }
            set
            {
                int next = Math.Max(0, value);
                if (_playheadVirtualTick == next && Math.Abs(_playheadPositionVirtualTick - next) < 0.0001)
                {
                    return;
                }
                _playheadVirtualTick = next;
                _playheadPositionVirtualTick = next;
                FollowPlayheadIfNeeded();
                RequestPlaybackRepaint();
            }
        }

        public double PlayheadPositionVirtualTick
        {
            get { return _playheadPositionVirtualTick; }
            set
            {
                double next = Math.Max(0.0, value);
                if (Math.Abs(_playheadPositionVirtualTick - next) < 0.0001)
                {
                    return;
                }
                _playheadPositionVirtualTick = next;
                _playheadVirtualTick = (int)Math.Floor(next);
                FollowPlayheadIfNeeded();
                RequestPlaybackRepaint();
            }
        }

        public int DebugPaintCount { get; private set; }

        public double DebugPaintMilliseconds { get; private set; }

        public double DebugLastPaintAtMs { get; private set; }

        public double DebugLastPaintDeltaMs { get; private set; }

        public double DebugClockNowMs => _playbackClock.Elapsed.TotalMilliseconds;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RefreshTopBarMetrics();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            RefreshTopBarMetrics();
        }

        public void Bind(EditorDocumentContext document)
        {
            if (document == null) throw new ArgumentNullException("document");

            UnsubscribeDocumentEvents();
            _document = document;
            SubscribeDocumentEvents(document);

            _updatingTopBar = true;
            try
            {
                _styleOverride = null;
                _keyCountOverride = null;
                _editLayer = VerticalEditLayer.Keys;
                _styleCombo.SelectedIndex = 0;
                _keyModeCombo.SelectedIndex = 0;
                _layerCombo.SelectedIndex = 0;
            }
            finally
            {
                _updatingTopBar = false;
            }

            _indexDirty = true;
            _statsDirty = true;
            _waveformGeneration++;
            _waveformSnapshot = null;
            _waveformDirty = true;
            _waveformBuilding = false;
            RebuildProfileAndAuxColumns();
            EnsureIndexBuilt();
            _layout.OriginVirtualTick = 0.0;
            _layout.HorizontalAuxScrollPx = 0;
            RequestRepaint();
        }

        public void InvalidateView()
        {
            _indexDirty = true;
            RequestRepaint();
        }

        public void ApplyTheme()
        {
            BackColor = StudioDesignSystem.Void;
            _topBar.BackColor = StudioDesignSystem.Deck;
            foreach (Control child in _topBar.Controls)
            {
                child.BackColor = StudioDesignSystem.Deck;
            }
            _styleCombo.BackColor = StudioDesignSystem.Deck;
            _styleCombo.ForeColor = StudioDesignSystem.Frost;
            _keyModeCombo.BackColor = StudioDesignSystem.Deck;
            _keyModeCombo.ForeColor = StudioDesignSystem.Frost;
            _layerCombo.BackColor = StudioDesignSystem.Deck;
            _layerCombo.ForeColor = StudioDesignSystem.Frost;
            StudioDesignSystem.RefreshDeckButton(_bgmToggleButton);
            StyleToggle(_bgmToggleButton, _layout.ShowAuxColumns);
            StudioDesignSystem.RefreshDeckButton(_waveToggleButton);
            StyleToggle(_waveToggleButton, _showWaveform);
            StudioDesignSystem.RefreshDeckButton(_mirrorButton);
            StudioDesignSystem.RefreshDeckButton(_toolsButton);
            StyleToolsMenu();
            _hintLabel.ForeColor = StudioDesignSystem.Muted;
            _canvas.BackColor = StudioDesignSystem.Void;
            RequestRepaint();
        }

        public bool TrySetTimeZoom(float zoom)
        {
            if (float.IsNaN(zoom) || float.IsInfinity(zoom) || zoom <= 0f)
            {
                return false;
            }
            double clamped = Math.Max(
                VerticalEditorLayout.MinPixelsPerVirtualTick,
                Math.Min(VerticalEditorLayout.MaxPixelsPerVirtualTick, zoom));
            if (Math.Abs(_layout.PixelsPerVirtualTick - clamped) < 1e-6)
            {
                return false;
            }
            _layout.PixelsPerVirtualTick = clamped;
            ZoomChanged?.Invoke(this, EventArgs.Empty);
            RequestRepaint();
            return true;
        }

        public EditorViewState CaptureViewState()
        {
            return new EditorViewState
            {
                PixelsPerTick = _layout.PixelsPerVirtualTick,
                OriginTick = _layout.OriginVirtualTick,
                FirstVisibleRow = 0,
                PlayheadVirtualTick = _playheadVirtualTick
            };
        }

        public void RestoreViewState(EditorViewState state)
        {
            if (state == null) return;
            _layout.OriginVirtualTick = Math.Max(0.0, state.OriginTick);
            _playheadVirtualTick = Math.Max(0, state.PlayheadVirtualTick);
            _playheadPositionVirtualTick = _playheadVirtualTick;
            RequestRepaint();
        }

        public void RevealPosition(int virtualTick, int trackIndex)
        {
            int target = Math.Max(0, virtualTick);
            double visibleTicks = _layout.GridHeight / Math.Max(1e-6, _layout.PixelsPerVirtualTick);
            _layout.OriginVirtualTick = Math.Max(0.0, target - visibleTicks * 0.25);

            // If target track is in aux columns, scroll aux horizontally to reveal it.
            if (trackIndex >= 0 && _layout.ShowAuxColumns)
            {
                for (int i = 0; i < _auxColumns.Count; i++)
                {
                    if ((int)_auxColumns[i].TrackIdx == trackIndex)
                    {
                        int desiredScroll = Math.Max(0, i * VerticalEditorLayout.DefaultAuxColumnWidth - 60);
                        _layout.HorizontalAuxScrollPx = Math.Min(_layout.MaxHorizontalAuxScrollPx, desiredScroll);
                        break;
                    }
                }
            }
            RequestRepaint();
        }

        public void SelectAll()
        {
            if (_document == null || _document.Model == null) return;
            EnsureIndexBuilt();
            var playable = new List<EventData>(_indexedEvents.Length);
            for (int i = 0; i < _indexedEvents.Length; i++)
            {
                EventData ev = _indexedEvents[i];
                if (ev != null && ev.EventType == EventType.Note &&
                    _profile != null && _profile.TryGetLaneByTrack(ev.TrackId, out _))
                {
                    playable.Add(ev);
                }
            }
            _document.Selection.Replace(playable);
            NotifySelectionChanged();
            RequestRepaint();
        }

        public void Deselect()
        {
            if (_document == null) return;
            _document.Selection.Clear();
            NotifySelectionChanged();
            RequestRepaint();
        }

        public void InverseSelection()
        {
            if (_document == null || _profile == null) return;
            EnsureIndexBuilt();
            var next = new List<EventData>();
            for (int i = 0; i < _indexedEvents.Length; i++)
            {
                EventData ev = _indexedEvents[i];
                if (ev != null && ev.EventType == EventType.Note &&
                    _profile.TryGetLaneByTrack(ev.TrackId, out _) &&
                    !_document.Selection.Contains(ev))
                {
                    next.Add(ev);
                }
            }
            _document.Selection.Replace(next);
            NotifySelectionChanged();
            RequestRepaint();
        }

        /// <summary>
        /// Horizontally mirrors all currently selected playable notes across the active
        /// <see cref="VsrgModeProfile"/> (including Respect V 8B FX L&lt;-&gt;R, Side L&lt;-&gt;R,
        /// and EZ2ON 8K L(16)&lt;-&gt;R(19)) as one atomic undoable action.
        /// </summary>
        public bool MirrorSelection()
        {
            if (_document == null || _profile == null)
            {
                return false;
            }
            if (!_document.Capabilities.CanEdit)
            {
                ShowActionFeedback(
                    StudioLocale.T("Read-only chart — mirror unavailable", "当前谱面为只读，无法执行镜像"),
                    isWarning: true);
                return false;
            }
            if (_document.Selection.Count == 0)
            {
                return false;
            }

            var moves = new List<MoveEventsAction.EventMove>(_document.Selection.Count);
            int totalCols = _profile.VisualColumnCount;
            foreach (EventData ev in _document.Selection.Items)
            {
                if (ev == null || !_profile.TryGetLaneByTrack(ev.TrackId, out VsrgLaneSpec srcLane))
                {
                    continue;
                }
                int mirroredCol = totalCols - srcLane.ColumnStart - srcLane.ColumnSpan;
                VsrgLaneSpec dstLane = FindLaneMatching(srcLane.Role, mirroredCol, srcLane.ColumnSpan);
                if (dstLane == null || dstLane.SourceTrackIdx == ev.TrackId)
                {
                    continue;
                }
                moves.Add(new MoveEventsAction.EventMove(
                    ev, ev.TrackId, ev.VirtualTick, dstLane.SourceTrackIdx, ev.VirtualTick));
            }

            if (moves.Count == 0)
            {
                ShowActionFeedback(
                    StudioLocale.T("Mirror: selected notes are already symmetric", "镜像：选中音符位于中轴或无可翻转轨道"),
                    isWarning: true);
                return false;
            }
            bool ok = _document.Edits.MoveEventsExplicit(moves);
            if (ok)
            {
                _indexDirty = true;
                _statsDirty = true;
                ShowActionFeedback(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        StudioLocale.T("Mirrored {0} selected notes · Ctrl+Z to undo", "已镜像选中的 {0} 个音符 · Ctrl+Z 可撤销"),
                        moves.Count),
                    isWarning: false,
                    pulseButton: _mirrorButton);
            }
            return ok;
        }

        public bool RotateSelectionLanes(int step, bool allowAllWhenEmpty = false)
        {
            bool right = step > 0;
            return ApplyTransformBatch(
                allowAllWhenEmpty,
                targets => VsrgPatternTransforms.BuildRotateLanes(targets, _profile, step),
                right ? StudioLocale.T("Rotated lanes right", "轨道已向右轮换") : StudioLocale.T("Rotated lanes left", "轨道已向左轮换"),
                StudioLocale.T("Rotate lanes: no movable notes", "轨道轮换：没有可移动的音符"));
        }

        public bool MirrorHalfSelection(bool rightHalf, bool allowAllWhenEmpty = false)
        {
            return ApplyTransformBatch(
                allowAllWhenEmpty,
                targets => VsrgPatternTransforms.BuildMirrorHalf(targets, _profile, rightHalf),
                rightHalf ? StudioLocale.T("Mirrored right half", "已镜像右半区") : StudioLocale.T("Mirrored left half", "已镜像左半区"),
                StudioLocale.T("Half mirror: no mirrorable notes in half-field", "半区镜像：该半区没有可翻转的音符"));
        }

        public bool ShuffleSelectionLanes(int? seed = null, bool allowAllWhenEmpty = false)
        {
            int chosenSeed = seed ?? unchecked(Environment.TickCount ^ (_shuffleCounter++ * 265443576));
            return ApplyTransformBatch(
                allowAllWhenEmpty,
                targets => VsrgPatternTransforms.BuildShuffleLanes(targets, _profile, chosenSeed),
                StudioLocale.T("Shuffled lanes", "已随机打乱轨道"),
                StudioLocale.T("Shuffle lanes: no movable notes", "随机打乱：没有可打乱的音符"));
        }

        public bool QuantizeSelection(bool allowAllWhenEmpty = false)
        {
            string gridLabel = "1/" + Math.Max(1, _quantizeDivision);
            return ApplyTransformBatch(
                allowAllWhenEmpty,
                targets => VsrgPatternTransforms.BuildQuantize(targets, _profile, _quantizeDivision, VirtualTicksPerMeasure),
                string.Format(CultureInfo.InvariantCulture, StudioLocale.T("Quantized to {0} grid", "已对齐到 {0} 网格"), gridLabel),
                string.Format(CultureInfo.InvariantCulture, StudioLocale.T("Quantize: already aligned to {0} grid", "对齐网格：音符已在 {0} 网格上，无需改动"), gridLabel));
        }

        public bool TimeStretchSelection(double scaleFactor, bool allowAllWhenEmpty = false)
        {
            string label = scaleFactor >= 1.0
                ? StudioLocale.T("Stretched selection 2x", "已将选中音符拉伸 2x")
                : StudioLocale.T("Compressed selection 0.5x", "已将选中音符压缩 0.5x");
            return ApplyTransformBatch(
                allowAllWhenEmpty,
                targets => VsrgPatternTransforms.BuildTimeStretch(targets, _profile, scaleFactor),
                label,
                StudioLocale.T("Time stretch: select at least 2 notes", "时间缩放：请至少选中 2 个音符"));
        }

        public bool ConvertSelectionToTap(bool allowAllWhenEmpty = false)
        {
            return ApplyTransformBatch(
                allowAllWhenEmpty,
                targets => VsrgPatternTransforms.BuildConvertToTap(targets, _profile),
                StudioLocale.T("Converted to Tap", "已转为单键"),
                StudioLocale.T("Convert to Tap: no long notes in selection", "转为单键：选中项中没有长按音符"));
        }

        public bool ConvertSelectionToLongNote(bool allowAllWhenEmpty = false)
        {
            int step = VerticalEditorLayout.QuantizeStepVirtualTicks(_quantizeDivision, VirtualTicksPerMeasure);
            int gap = Math.Max(EventData.VirtualTickSize, step / 2);
            return ApplyTransformBatch(
                allowAllWhenEmpty,
                targets => VsrgPatternTransforms.BuildConvertToLongNote(targets, _profile, step, gap),
                StudioLocale.T("Converted to LN", "已转为长按"),
                StudioLocale.T("Convert to LN: no convertible tap notes", "转为长按：选中项中没有可转换的单键"));
        }

        public bool TrimLongNoteOverlaps(bool allowAllWhenEmpty = true)
        {
            int step = VerticalEditorLayout.QuantizeStepVirtualTicks(_quantizeDivision, VirtualTicksPerMeasure);
            int gap = Math.Max(EventData.VirtualTickSize * 2, Math.Min(step / 2, EventData.VirtualTickSize * 6));
            return ApplyTransformBatch(
                allowAllWhenEmpty,
                targets => VsrgPatternTransforms.BuildTrimLongNoteOverlaps(targets, _profile, gap),
                StudioLocale.T("Trimmed overlapping LNs", "已裁剪重叠长按"),
                StudioLocale.T("Trim LNs: no overlapping long notes found", "裁剪重叠长按：未发现重叠长按"));
        }

        public VsrgChartStats GetCurrentStats()
        {
            if (_document == null || _profile == null) return new VsrgChartStats();
            if (_document.Selection.Count > 0)
            {
                return VsrgPatternTransforms.ComputeStats(_document.Model, _profile, _document.Selection.Items);
            }
            if (_statsDirty)
            {
                _cachedChartStats = VsrgPatternTransforms.ComputeStats(_document.Model, _profile);
                _statsDirty = false;
            }
            return _cachedChartStats;
        }

        private bool ApplyTransformBatch(
            bool allowAllWhenEmpty,
            Func<IEnumerable<EventData>, VsrgTransformBatch> builder,
            string successTitle = null,
            string noOpMessage = null)
        {
            if (_document == null || _profile == null || builder == null)
            {
                return false;
            }
            if (!_document.Capabilities.CanEdit)
            {
                ShowActionFeedback(
                    StudioLocale.T("Read-only chart — transform unavailable", "当前谱面为只读，无法执行变换"),
                    isWarning: true);
                return false;
            }

            IEnumerable<EventData> targets = ResolveTransformTargets(allowAllWhenEmpty);
            if (targets == null)
            {
                if (!string.IsNullOrEmpty(noOpMessage))
                {
                    ShowActionFeedback(noOpMessage, isWarning: true);
                }
                return false;
            }

            VsrgTransformBatch batch = builder(targets);
            if (batch == null || !batch.HasChanges)
            {
                if (!string.IsNullOrEmpty(noOpMessage))
                {
                    ShowActionFeedback(noOpMessage, isWarning: true);
                }
                return false;
            }

            bool ok = _document.Edits.TransformEventsExplicit(batch.Moves, batch.Resizes);
            if (ok)
            {
                _indexDirty = true;
                _statsDirty = true;
                int affected = Math.Max(batch.Moves.Count, batch.Resizes.Count);
                if (!string.IsNullOrEmpty(successTitle))
                {
                    ShowActionFeedback(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            StudioLocale.T("{0} ({1} notes) · Ctrl+Z to undo", "{0}（{1} 个音符）· Ctrl+Z 可撤销"),
                            successTitle,
                            affected),
                        isWarning: false,
                        pulseButton: _toolsButton);
                }
                else
                {
                    UpdateHintText();
                    RequestRepaint();
                }
                NotifySelectionChanged();
            }
            return ok;
        }

        private IEnumerable<EventData> ResolveTransformTargets(bool allowAllWhenEmpty)
        {
            if (_document == null) return null;
            if (_document.Selection.Count > 0)
            {
                return _document.Selection.Items;
            }
            if (!allowAllWhenEmpty || _document.Model?.Tracks?.Events == null || _profile == null)
            {
                return null;
            }

            var playable = new List<EventData>();
            EventData[] all = _document.Model.Tracks.Events;
            for (int i = 0; i < all.Length; i++)
            {
                EventData ev = all[i];
                if (ev != null && ev.EventType == EventType.Note && _profile.TryGetLaneByTrack(ev.TrackId, out _))
                {
                    playable.Add(ev);
                }
            }
            return playable.Count > 0 ? playable : null;
        }

        private ContextMenuStrip BuildToolsMenu()
        {
            var menu = new ContextMenuStrip
            {
                ShowImageMargin = false
            };

            PopulateToolsMenuItems(menu);
            StyleToolsMenu(menu);
            return menu;
        }

        private void PopulateToolsMenuItems(ContextMenuStrip menu)
        {
            menu.Items.Clear();
            AddMenuItem(menu, StudioLocale.T("Mirror All Lanes (Ctrl+M)", "镜像全部轨道 (Ctrl+M)"), false, delegate { ApplyMirrorMenu(); });
            AddMenuItem(menu, StudioLocale.T("Mirror Left Half (Ctrl+Shift+L)", "镜像左半区 (Ctrl+Shift+L)"), false, delegate { MirrorHalfSelection(rightHalf: false, allowAllWhenEmpty: true); });
            AddMenuItem(menu, StudioLocale.T("Mirror Right Half (Ctrl+Shift+R)", "镜像右半区 (Ctrl+Shift+R)"), false, delegate { MirrorHalfSelection(rightHalf: true, allowAllWhenEmpty: true); });
            menu.Items.Add(new ToolStripSeparator());
            AddMenuItem(menu, StudioLocale.T("Rotate Lanes Left (Ctrl+[)", "轨道左移轮换 (Ctrl+[)"), false, delegate { RotateSelectionLanes(-1, allowAllWhenEmpty: true); });
            AddMenuItem(menu, StudioLocale.T("Rotate Lanes Right (Ctrl+])", "轨道右移轮换 (Ctrl+])"), false, delegate { RotateSelectionLanes(1, allowAllWhenEmpty: true); });
            AddMenuItem(menu, StudioLocale.T("Shuffle Lanes (Random)", "随机打乱轨道"), false, delegate { ShuffleSelectionLanes(null, allowAllWhenEmpty: true); });
            menu.Items.Add(new ToolStripSeparator());
            AddMenuItem(menu, StudioLocale.T("Quantize to Grid (Ctrl+Q)", "对齐到网格 (Ctrl+Q)"), false, delegate { QuantizeSelection(allowAllWhenEmpty: true); });
            AddMenuItem(menu, StudioLocale.T("Time Stretch 2x (Half-Time)", "时间拉伸 2x (半速)"), true, delegate { TimeStretchSelection(2.0, allowAllWhenEmpty: false); });
            AddMenuItem(menu, StudioLocale.T("Time Compress 0.5x (Double-Time)", "时间压缩 0.5x (倍速)"), true, delegate { TimeStretchSelection(0.5, allowAllWhenEmpty: false); });
            menu.Items.Add(new ToolStripSeparator());
            AddMenuItem(menu, StudioLocale.T("Convert Selection to Tap", "将选中音符转为单键"), true, delegate { ConvertSelectionToTap(allowAllWhenEmpty: false); });
            AddMenuItem(menu, StudioLocale.T("Convert Selection to LN (Quantize)", "将选中音符转为长按 (按量化)"), true, delegate { ConvertSelectionToLongNote(allowAllWhenEmpty: false); });
            AddMenuItem(menu, StudioLocale.T("Trim Overlapping LNs", "裁剪重叠长按"), false, delegate { TrimLongNoteOverlaps(allowAllWhenEmpty: true); });
        }

        internal bool ApplyMirrorMenu()
        {
            if (_document != null && _document.Selection.Count > 0)
            {
                return MirrorSelection();
            }
            // Mirror all playable notes when triggered with empty selection.
            if (_document == null || _profile == null) return false;
            if (!_document.Capabilities.CanEdit)
            {
                ShowActionFeedback(
                    StudioLocale.T("Read-only chart — mirror unavailable", "当前谱面为只读，无法执行镜像"),
                    isWarning: true);
                return false;
            }
            IEnumerable<EventData> all = ResolveTransformTargets(allowAllWhenEmpty: true);
            if (all == null)
            {
                ShowActionFeedback(
                    StudioLocale.T("Mirror: no playable notes in chart", "镜像：谱面中没有可游玩音符"),
                    isWarning: true);
                return false;
            }
            var moves = new List<MoveEventsAction.EventMove>();
            int totalCols = _profile.VisualColumnCount;
            foreach (EventData ev in all)
            {
                if (ev == null || !_profile.TryGetLaneByTrack(ev.TrackId, out VsrgLaneSpec srcLane)) continue;
                int mirroredCol = totalCols - srcLane.ColumnStart - srcLane.ColumnSpan;
                VsrgLaneSpec dstLane = FindLaneMatching(srcLane.Role, mirroredCol, srcLane.ColumnSpan);
                if (dstLane == null || dstLane.SourceTrackIdx == ev.TrackId) continue;
                moves.Add(new MoveEventsAction.EventMove(ev, ev.TrackId, ev.VirtualTick, dstLane.SourceTrackIdx, ev.VirtualTick));
            }
            if (moves.Count == 0)
            {
                ShowActionFeedback(
                    StudioLocale.T("Mirror: no mirrorable notes found", "镜像：当前没有可翻转的音符"),
                    isWarning: true);
                return false;
            }
            if (_document.Edits.MoveEventsExplicit(moves))
            {
                _indexDirty = true;
                _statsDirty = true;
                ShowActionFeedback(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        StudioLocale.T("Mirrored entire chart ({0} notes) · Click again or Ctrl+Z to revert", "已镜像整张谱面（{0} 个音符）· 再次点击或 Ctrl+Z 可还原"),
                        moves.Count),
                    isWarning: false,
                    pulseButton: _mirrorButton);
                return true;
            }
            return false;
        }

        internal string ActiveActionToastText
        {
            get
            {
                if (!string.IsNullOrEmpty(_actionToastText) &&
                    _playbackClock.Elapsed.TotalMilliseconds < _actionToastExpiresAtMs)
                {
                    return _actionToastText;
                }
                return string.Empty;
            }
        }

        private void ShowActionFeedback(string message, bool isWarning = false, Button pulseButton = null)
        {
            if (string.IsNullOrEmpty(message))
            {
                return;
            }
            double nowMs = _playbackClock.Elapsed.TotalMilliseconds;
            _actionToastText = message;
            _actionToastIsWarning = isWarning;
            _actionToastExpiresAtMs = nowMs + 2800.0;

            RestorePulsedButton();
            if (pulseButton != null && !pulseButton.IsDisposed)
            {
                _pulsedButton = pulseButton;
                _buttonPulseExpiresAtMs = nowMs + 700.0;
                pulseButton.BackColor = StudioDesignSystem.Lift;
                pulseButton.ForeColor = isWarning ? Color.FromArgb(255, 245, 184, 65) : StudioDesignSystem.PulseCyan;
                pulseButton.FlatAppearance.BorderColor = pulseButton.ForeColor;
            }

            UpdateHintText();
            if (!_actionToastTimer.Enabled)
            {
                _actionToastTimer.Start();
            }
            RequestRepaint();
        }

        private void RestorePulsedButton()
        {
            if (_pulsedButton != null && !_pulsedButton.IsDisposed)
            {
                _pulsedButton.BackColor = StudioDesignSystem.Deck;
                _pulsedButton.ForeColor = StudioDesignSystem.Frost;
                _pulsedButton.FlatAppearance.BorderColor = StudioDesignSystem.Border;
            }
            _pulsedButton = null;
            _buttonPulseExpiresAtMs = 0.0;
        }

        private void ActionToastTimer_Tick(object sender, EventArgs e)
        {
            if (IsDisposed)
            {
                _actionToastTimer.Stop();
                return;
            }
            double nowMs = _playbackClock.Elapsed.TotalMilliseconds;
            if (_pulsedButton != null && nowMs >= _buttonPulseExpiresAtMs)
            {
                RestorePulsedButton();
            }
            if (nowMs >= _actionToastExpiresAtMs)
            {
                _actionToastText = null;
                _actionToastExpiresAtMs = 0.0;
                RestorePulsedButton();
                _actionToastTimer.Stop();
                UpdateHintText();
                RequestRepaint();
            }
        }

        private void UpdateTopBarToolTips()
        {
            if (_topBarToolTip == null)
            {
                return;
            }
            if (_mirrorButton != null && !_mirrorButton.IsDisposed)
            {
                _topBarToolTip.SetToolTip(
                    _mirrorButton,
                    StudioLocale.T(
                        "Mirror selected playable notes horizontally (or entire chart when nothing is selected) [Ctrl+M]",
                        "左右镜像翻转选中的可游玩音符（未选中时镜像整张谱面，支持 Ctrl+Z 撤销）[Ctrl+M]"));
            }
            if (_toolsButton != null && !_toolsButton.IsDisposed)
            {
                _topBarToolTip.SetToolTip(
                    _toolsButton,
                    StudioLocale.T(
                        "Pattern transform tools (Mirror, Rotate, Shuffle, Quantize, Time Stretch, LN tools)",
                        "谱面变换工具（镜像、轨道轮换、随机打乱、网格对齐、时间缩放、长按转换与裁剪）"));
            }
        }

        private static void AddMenuItem(ContextMenuStrip menu, string text, bool requiresSelection, EventHandler onClick)
        {
            var item = new ToolStripMenuItem(text)
            {
                Tag = requiresSelection
            };
            item.Click += onClick;
            menu.Items.Add(item);
        }

        private void RefreshToolsMenuState()
        {
            if (_toolsMenu == null) return;
            bool editable = CanEditNow;
            bool hasSelection = _document != null && _document.Selection.Count > 0;
            for (int i = 0; i < _toolsMenu.Items.Count; i++)
            {
                var item = _toolsMenu.Items[i] as ToolStripMenuItem;
                if (item == null) continue;
                bool requiresSelection = item.Tag is bool && (bool)item.Tag;
                item.Enabled = editable && (!requiresSelection || hasSelection);
            }
        }

        private void StyleToolsMenu(ContextMenuStrip target = null)
        {
            ContextMenuStrip menu = target ?? _toolsMenu;
            if (menu == null || menu.IsDisposed) return;
            menu.BackColor = StudioDesignSystem.Deck;
            menu.ForeColor = StudioDesignSystem.Frost;
            menu.Font = StudioDesignSystem.BodyFont(8.25f, FontStyle.Regular);
            menu.Renderer = new StudioToolStripRenderer(false);
            for (int i = 0; i < menu.Items.Count; i++)
            {
                menu.Items[i].BackColor = StudioDesignSystem.Deck;
                menu.Items[i].ForeColor = StudioDesignSystem.Frost;
            }
        }

        /// <summary>
        /// Renders the vertical editor directly onto an external <see cref="Graphics"/> surface
        /// (used by offscreen visual regression verification and tests).
        /// </summary>
        internal void RenderToGraphics(Graphics graphics, Rectangle bounds)
        {
            EnsureIndexBuilt();
            _layout.Update(bounds, _profile, _auxColumns);
            PopulateOverlayState();
            QueryVisibleEvents();
            _renderer.Render(graphics, _layout, _document, _visibleScratch, _overlay);
            DrawActionToast(graphics, bounds);
        }

        private void OnLocaleChanged(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                if (!IsHandleCreated) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (!IsDisposed) ApplyLocale();
                    }));
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                return;
            }
            ApplyLocale();
        }

        private void ApplyLocale()
        {
            _updatingTopBar = true;
            try
            {
                ReplaceComboItemsPreservingSelection(_styleCombo, BuildStyleComboItems());
                ReplaceComboItemsPreservingSelection(_keyModeCombo, BuildKeyModeComboItems());
                ReplaceComboItemsPreservingSelection(_layerCombo, BuildLayerComboItems());
            }
            finally
            {
                _updatingTopBar = false;
            }

            _bgmToggleButton.Text = StudioLocale.T("BGM COLS", "BGM 轨");
            _waveToggleButton.Text = StudioLocale.T("WAVE", "波形");
            _mirrorButton.Text = StudioLocale.T("MIRROR", "镜像");
            _toolsButton.Text = StudioLocale.T("TOOLS ▾", "工具 ▾");
            UpdateTopBarToolTips();
            if (_toolsMenu != null && !_toolsMenu.IsDisposed)
            {
                PopulateToolsMenuItems(_toolsMenu);
                StyleToolsMenu(_toolsMenu);
            }
            RefreshTopBarMetrics();
            UpdateHintText();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StudioLocale.LanguageChanged -= OnLocaleChanged;
                UnsubscribeDocumentEvents();
                _actionToastTimer.Stop();
                _actionToastTimer.Tick -= ActionToastTimer_Tick;
                _actionToastTimer.Dispose();
                _toolsMenu?.Dispose();
                _topBarToolTip?.Dispose();
                _toastBgBrush.Dispose();
                _toastAccentBrush.Dispose();
                _toastWarnBrush.Dispose();
                _toastAccentPen.Dispose();
                _toastWarnPen.Dispose();
                _backBuffer.Dispose();
                _renderer.Dispose();
            }
            base.Dispose(disposing);
        }

        // -------------------------------------------------------------------------------
        // Document synchronization & indexing
        // -------------------------------------------------------------------------------

        private void SubscribeDocumentEvents(EditorDocumentContext doc)
        {
            if (doc == null) return;
            doc.Model.Tracks.EventAdded += Document_TopologyChanged;
            doc.Model.Tracks.EventRemoved += Document_TopologyChanged;
            doc.UndoManager.OnUndoRedo += Document_UndoRedo;
            doc.Selection.SelectionChanged += Document_SelectionChanged;
            doc.Interaction.ToolChanged += Document_ToolChanged;
        }

        private void UnsubscribeDocumentEvents()
        {
            if (_document == null) return;
            _document.Model.Tracks.EventAdded -= Document_TopologyChanged;
            _document.Model.Tracks.EventRemoved -= Document_TopologyChanged;
            _document.UndoManager.OnUndoRedo -= Document_UndoRedo;
            _document.Selection.SelectionChanged -= Document_SelectionChanged;
            _document.Interaction.ToolChanged -= Document_ToolChanged;
        }

        private void Document_TopologyChanged(object sender, EventArgs e)
        {
            _indexDirty = true;
            _statsDirty = true;
            UpdateHintText();
            RequestRepaint();
        }

        private void Document_UndoRedo(object sender, UndoManager.Action action)
        {
            _indexDirty = true;
            _statsDirty = true;
            UpdateHintText();
            NotifySelectionChanged();
            RequestRepaint();
        }

        private void Document_SelectionChanged(object sender, EventArgs e)
        {
            UpdateHintText();
            RequestRepaint();
        }

        private void Document_ToolChanged(object sender, EventArgs e)
        {
            _overlay.HasGhostNote = false;
            UpdateCursorForTool();
            RequestRepaint();
        }

        private void RebuildProfileAndAuxColumns()
        {
            PlayerData model = _document?.Model;
            _profile = VsrgModeResolver.Resolve(model, _styleOverride, _keyCountOverride);

            var aux = new List<VerticalAuxColumn>(32);
            if (model != null && model.Tracks != null)
            {
                bool hasTempoTrack = false;
                uint tempoTrackIdx = 0;
                var bgmTracks = new List<TrackData>();

                foreach (TrackData track in model.Tracks)
                {
                    if (track == null) continue;
                    if (_profile.TryGetLaneByTrack(track.Idx, out _)) continue;

                    bool hasTempo = false;
                    bool hasNote = false;
                    if (track.Events != null)
                    {
                        foreach (EventData ev in track.Events)
                        {
                            if (ev == null) continue;
                            if (ev.EventType == EventType.Tempo) hasTempo = true;
                            else if (ev.EventType == EventType.Note) hasNote = true;
                        }
                    }

                    if (hasTempo && !hasTempoTrack)
                    {
                        hasTempoTrack = true;
                        tempoTrackIdx = track.Idx;
                    }
                    if (hasNote)
                    {
                        bgmTracks.Add(track);
                    }
                }

                if (hasTempoTrack)
                {
                    aux.Add(new VerticalAuxColumn(aux.Count, tempoTrackIdx, "BPM", isTempoColumn: true));
                }
                for (int i = 0; i < bgmTracks.Count; i++)
                {
                    TrackData t = bgmTracks[i];
                    string label = "B" + (i + 1).ToString(CultureInfo.InvariantCulture);
                    aux.Add(new VerticalAuxColumn(aux.Count, t.Idx, label, isTempoColumn: false));
                }
            }
            _auxColumns = aux;

            if (_editLayer == VerticalEditLayer.FxTriggers && !_profile.HasFxTriggers)
            {
                _editLayer = VerticalEditLayer.Keys;
            }
            if (_editLayer == VerticalEditLayer.SideTracks && !_profile.HasSideTracks)
            {
                _editLayer = VerticalEditLayer.Keys;
            }
            _updatingTopBar = true;
            try
            {
                _layerCombo.SelectedIndex = (int)_editLayer;
                _layerCombo.Enabled = _profile.HasFxTriggers || _profile.HasSideTracks;
            }
            finally
            {
                _updatingTopBar = false;
            }
            UpdateHintText();
        }

        private void UpdateHintText()
        {
            string activeToast = ActiveActionToastText;
            if (!string.IsNullOrEmpty(activeToast))
            {
                _hintLabel.ForeColor = _actionToastIsWarning
                    ? Color.FromArgb(255, 245, 184, 65)
                    : StudioDesignSystem.PulseCyan;
                _hintLabel.Text = activeToast;
                return;
            }

            _hintLabel.ForeColor = StudioDesignSystem.Muted;
            if (_profile == null)
            {
                _hintLabel.Text = StudioLocale.T("NO DOCUMENT", "无打开谱面");
                return;
            }
            string layerTag = _editLayer == VerticalEditLayer.FxTriggers
                ? " [FX]"
                : (_editLayer == VerticalEditLayer.SideTracks ? StudioLocale.T(" [SIDE]", " [侧轨]") : string.Empty);

            if (_document != null && _document.Selection.Count > 0)
            {
                VsrgChartStats sel = GetCurrentStats();
                _hintLabel.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    StudioLocale.T(
                        "{0}{1} · SEL {2} ({3} LN · Peak {4:0.#}/s)",
                        "{0}{1} · 已选 {2} ({3} 长按 · 峰值 {4:0.#}/s)"),
                    _profile.DisplayName,
                    layerTag,
                    _document.Selection.Count,
                    sel.LongNotes,
                    sel.PeakNps);
                return;
            }

            VsrgChartStats stats = GetCurrentStats();
            string stopTag = stats.StopCount > 0
                ? string.Format(CultureInfo.InvariantCulture, StudioLocale.T(" · {0} STOP", " · {0} 停顿"), stats.StopCount)
                : string.Empty;
            _hintLabel.Text = string.Format(
                CultureInfo.InvariantCulture,
                StudioLocale.T(
                    "{0}{1} · {2} Notes ({3} LN) · Peak {4:0.#}/s{5}",
                    "{0}{1} · {2} 音符 ({3} 长按) · 峰值 {4:0.#}/s{5}"),
                _profile.DisplayName,
                layerTag,
                stats.PlayableNotes,
                stats.LongNotes,
                stats.PeakNps,
                stopTag);
        }

        private void EnsureIndexBuilt()
        {
            if (!_indexDirty) return;
            _indexDirty = false;

            if (_document == null || _document.Model == null || _document.Model.Tracks == null)
            {
                _indexedEvents = Array.Empty<EventData>();
                _maxEventVirtualDuration = 0;
                _maxChartVirtualTick = 192 * EventData.VirtualTickSize * 16;
                Array.Clear(_minimapDensity, 0, _minimapDensity.Length);
                _minimapDensityVersion++;
                return;
            }

            EventData[] raw = _document.Model.Tracks.Events;
            if (raw == null || raw.Length == 0)
            {
                _indexedEvents = Array.Empty<EventData>();
                _maxEventVirtualDuration = 0;
                _maxChartVirtualTick = Math.Max(
                    192 * EventData.VirtualTickSize * 16,
                    (double)_document.Model.MaxTick * EventData.VirtualTickSize);
                Array.Clear(_minimapDensity, 0, _minimapDensity.Length);
                _minimapDensityVersion++;
                return;
            }

            var list = new List<EventData>(raw.Length);
            int maxDur = 0;
            double maxTick = Math.Max(
                192 * EventData.VirtualTickSize * 8,
                (double)_document.Model.MaxTick * EventData.VirtualTickSize);

            for (int i = 0; i < raw.Length; i++)
            {
                EventData ev = raw[i];
                if (ev == null) continue;
                if (ev.EventType != EventType.Note && ev.EventType != EventType.Tempo) continue;
                list.Add(ev);
                if (ev.VirtualDuration > maxDur) maxDur = ev.VirtualDuration;
                double end = (double)ev.VirtualTick + ev.VirtualDuration;
                if (end > maxTick) maxTick = end;
            }

            list.Sort((a, b) => a.VirtualTick.CompareTo(b.VirtualTick));
            _indexedEvents = list.ToArray();
            _maxEventVirtualDuration = maxDur;
            _maxChartVirtualTick = maxTick + (192 * EventData.VirtualTickSize);

            Array.Clear(_minimapDensity, 0, _minimapDensity.Length);
            double denom = Math.Max(1.0, _maxChartVirtualTick);
            for (int i = 0; i < _indexedEvents.Length; i++)
            {
                EventData ev = _indexedEvents[i];
                if (ev.EventType != EventType.Note) continue;
                if (_profile != null && !_profile.TryGetLaneByTrack(ev.TrackId, out _)) continue;
                int bucket = (int)((ev.VirtualTick / denom) * (MinimapBuckets - 1));
                if (bucket >= 0 && bucket < MinimapBuckets)
                {
                    _minimapDensity[bucket]++;
                }
            }
            _minimapDensityVersion++;
        }

        private void QueryVisibleEvents()
        {
            _visibleScratch.Clear();
            if (_indexedEvents.Length == 0) return;

            double minTick = Math.Max(0.0, _layout.BottomVisibleVirtualTick - _maxEventVirtualDuration - 120.0);
            double maxTick = _layout.TopVisibleVirtualTick + 120.0;

            // Binary search lower bound.
            int low = 0;
            int high = _indexedEvents.Length;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (_indexedEvents[mid].VirtualTick < minTick) low = mid + 1;
                else high = mid;
            }

            for (int i = low; i < _indexedEvents.Length; i++)
            {
                EventData ev = _indexedEvents[i];
                if (ev.VirtualTick > maxTick) break;
                if ((double)ev.VirtualTick + ev.VirtualDuration >= _layout.BottomVisibleVirtualTick - 120.0)
                {
                    _visibleScratch.Add(ev);
                }
            }
        }

        private void PopulateOverlayState()
        {
            _overlay.PlayheadVirtualTick = _playheadPositionVirtualTick;
            _overlay.IsPlaybackActive = _isPlaybackActive;
            _overlay.QuantizeDivision = _quantizeDivision;
            _overlay.VirtualTicksPerMeasure = (_document?.Model != null && _document.Model.TickPerMinute > 0)
                ? _document.Model.TickPerMinute * EventData.VirtualTickSize
                : 192 * EventData.VirtualTickSize;
            _overlay.ActiveLayer = _editLayer;
            _overlay.MaxChartVirtualTick = _maxChartVirtualTick;
            _overlay.MinimapDensity = _minimapDensity;
            _overlay.MinimapDensityVersion = _minimapDensityVersion;
            _overlay.ShowWaveform = _showWaveform;
            _overlay.Waveform = _waveformSnapshot;
        }

        private double _lastWaveformProbeMs = -1000.0;

        private void EnsureWaveformRequested()
        {
            if (!_showWaveform || !_waveformDirty || _waveformBuilding || _document?.Model == null)
            {
                return;
            }
            double nowMs = _playbackClock.Elapsed.TotalMilliseconds;
            if (nowMs - _lastWaveformProbeMs < 250.0)
            {
                return;
            }
            _lastWaveformProbeMs = nowMs;

            IAudioPlayer audio = AudioPlayerProvider?.Invoke();
            if (audio == null)
            {
                return;
            }

            string key = SoundContextKeyProvider?.Invoke() ?? _document.SourcePath ?? string.Empty;
            if (!audio.IsSoundContextLoaded(key))
            {
                return;
            }

            _waveformDirty = false;
            _waveformBuilding = true;
            int generation = ++_waveformGeneration;
            EventData[] eventsSnapshot = _document.Model.Tracks != null ? _document.Model.Tracks.Events : null;
            TempoTimeMap timeMapSnapshot = TempoTimeMap.Build(_document.Model);

            Task.Run(() =>
            {
                VerticalWaveformSnapshot built = null;
                try
                {
                    built = VerticalWaveformBuilder.BuildFromSnapshot(eventsSnapshot, timeMapSnapshot, audio, key);
                }
                catch (Exception)
                {
                }

                if (IsDisposed || Disposing || !IsHandleCreated) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed || generation != _waveformGeneration) return;
                        _waveformBuilding = false;
                        _waveformSnapshot = built;
                        RequestRepaint();
                    }));
                }
                catch (ObjectDisposedException)
                {
                }
                catch (InvalidOperationException)
                {
                }
            });
        }

        private void FollowPlayheadIfNeeded()
        {
            if (!_followPlayback || !_isPlaybackActive || _layout.GridHeight <= 20f)
            {
                return;
            }
            double visibleTicks = _layout.GridHeight / Math.Max(1e-6, _layout.PixelsPerVirtualTick);
            double desiredOrigin = Math.Max(0.0, _playheadPositionVirtualTick - visibleTicks * 0.16);
            _layout.OriginVirtualTick = desiredOrigin;
        }

        private void RequestRepaint()
        {
            if (!IsDisposed && _canvas != null && !_canvas.IsDisposed)
            {
                _canvas.Invalidate();
            }
        }

        private void RequestPlaybackRepaint()
        {
            if (IsDisposed || _canvas == null || _canvas.IsDisposed) return;
            // MainForm paces playback to the monitor refresh rate with depth-1 backpressure,
            // and WinForms coalesces WM_PAINT natively; invalidating directly avoids integer-ms
            // frame drops on 240Hz displays.
            _canvas.Invalidate();
        }

        // -------------------------------------------------------------------------------
        // Canvas painting & pointer / keyboard editing interaction
        // -------------------------------------------------------------------------------

        internal void FlushPendingPaint()
        {
            if (!IsDisposed && IsHandleCreated && _canvas != null && !_canvas.IsDisposed && _canvas.IsHandleCreated)
            {
                _canvas.Update();
            }
        }

        private void PaintCanvas(Graphics targetGraphics, Rectangle clientRect)
        {
            if (clientRect.Width <= 0 || clientRect.Height <= 0) return;

            double paintStartMs = _playbackClock.Elapsed.TotalMilliseconds;
            if (_renderer.NoteSkin != null && !RespectVEditorNoteSkinCache.IsAlive(_renderer.NoteSkin))
            {
                RefreshRendererNoteSkin();
            }
            EnsureIndexBuilt();
            EnsureWaveformRequested();
            _layout.Update(clientRect, _profile, _auxColumns);
            PopulateOverlayState();
            QueryVisibleEvents();

            _backBuffer.EnsureSize(clientRect.Width, clientRect.Height);
            Graphics buf = _backBuffer.Graphics;
            if (buf == null)
            {
                _renderer.Render(targetGraphics, _layout, _document, _visibleScratch, _overlay);
                DrawActionToast(targetGraphics, clientRect);
            }
            else
            {
                _renderer.Render(buf, _layout, _document, _visibleScratch, _overlay);
                DrawActionToast(buf, clientRect);
                _backBuffer.Present(targetGraphics, clientRect);
            }

            double nowMs = _playbackClock.Elapsed.TotalMilliseconds;
            DebugPaintCount++;
            DebugPaintMilliseconds = Math.Max(0.0, nowMs - paintStartMs);
            DebugLastPaintDeltaMs = DebugLastPaintAtMs > 0.0 ? Math.Max(0.0, nowMs - DebugLastPaintAtMs) : 0.0;
            DebugLastPaintAtMs = nowMs;
        }

        private void DrawActionToast(Graphics g, Rectangle clientRect)
        {
            string message = ActiveActionToastText;
            if (string.IsNullOrEmpty(message) || clientRect.Width < 120 || clientRect.Height < 64)
            {
                return;
            }

            Font toastFont = StudioDesignSystem.BodyFont(8.75f, FontStyle.Bold);
            Size textSize = TextRenderer.MeasureText(
                g,
                message,
                toastFont,
                new Size(Math.Max(100, clientRect.Width - 64), 32),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            int padX = 14;
            int dotGap = 14;
            int pillW = Math.Min(clientRect.Width - 24, textSize.Width + padX * 2 + dotGap);
            int pillH = Math.Max(26, textSize.Height + 10);
            int x = clientRect.Left + Math.Max(12, (clientRect.Width - pillW) / 2);
            int y = clientRect.Top + 28;
            Rectangle pill = new Rectangle(x, y, pillW, pillH);

            g.FillRectangle(_toastBgBrush, pill);
            g.DrawRectangle(_actionToastIsWarning ? _toastWarnPen : _toastAccentPen, pill);

            int dotSize = 7;
            int dotY = pill.Top + (pill.Height - dotSize) / 2;
            g.FillRectangle(_actionToastIsWarning ? _toastWarnBrush : _toastAccentBrush, pill.Left + 10, dotY, dotSize, dotSize);

            Rectangle textRect = new Rectangle(
                pill.Left + 10 + dotGap,
                pill.Top,
                Math.Max(0, pill.Width - 10 - dotGap - 10),
                pill.Height);
            TextRenderer.DrawText(
                g,
                message,
                toastFont,
                textRect,
                _actionToastIsWarning ? Color.FromArgb(255, 245, 184, 65) : StudioDesignSystem.Frost,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private TimelineTool ActiveTool => _document != null ? _document.Interaction.Tool : TimelineTool.Select;

        private bool CanEditNow => _document != null && _document.Capabilities.CanEdit;

        private int VirtualTicksPerMeasure =>
            (_document?.Model != null && _document.Model.TickPerMinute > 0)
                ? _document.Model.TickPerMinute * EventData.VirtualTickSize
                : 192 * EventData.VirtualTickSize;

        private void HandleCanvasMouseDown(MouseEventArgs e)
        {
            _canvas.Focus();
            _lastPointerPoint = e.Location;
            _dragStartPoint = e.Location;

            if (_document == null) return;
            EnsureIndexBuilt();

            // Minimap click/drag jumps viewport anywhere in chart.
            if (e.Button == MouseButtons.Left && e.X >= _layout.MinimapLeft)
            {
                _dragKind = DragKind.MinimapScrub;
                ScrubFromMinimap(e.Y);
                return;
            }

            // Middle button or Pan tool always pans smoothly.
            if (e.Button == MouseButtons.Middle ||
                (e.Button == MouseButtons.Left && ActiveTool == TimelineTool.Pan))
            {
                _dragKind = DragKind.Pan;
                _panStartOriginTick = _layout.OriginVirtualTick;
                _panStartAuxScrollPx = _layout.HorizontalAuxScrollPx;
                _canvas.Cursor = Cursors.SizeAll;
                return;
            }

            // Ruler gutter left click seeks playhead (when paused/stopped).
            if (e.Button == MouseButtons.Left && e.X < _layout.PlayableLeft)
            {
                if (!_isPlaybackActive)
                {
                    int seekTick = VerticalEditorLayout.SnapVirtualTick(
                        _layout.YToTick(e.Y), _quantizeDivision, VirtualTicksPerMeasure);
                    SeekPlayhead(seekTick);
                }
                return;
            }

            // Right-click quick erase in Select or Draw tool (pro VSRG mapping workflow).
            if (e.Button == MouseButtons.Right && CanEditNow)
            {
                EventData hitRight = HitTestEvent(e.Location, out _);
                if (hitRight != null)
                {
                    _document.Edits.RemoveEvents(new[] { hitRight });
                    _indexDirty = true;
                    NotifySelectionChanged();
                    RequestRepaint();
                }
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            // Alt+Click auditions a note's keysound without mutating selection.
            if ((ModifierKeys & Keys.Alt) != 0)
            {
                EventData hitAlt = HitTestEvent(e.Location, out _);
                if (hitAlt != null)
                {
                    AuditionRequested?.Invoke(this, hitAlt);
                }
                return;
            }

            if (ActiveTool == TimelineTool.Erase)
            {
                if (!CanEditNow) return;
                _dragKind = DragKind.EraseSweep;
                _erasedDuringSweep.Clear();
                EraseAtPoint(e.Location);
                return;
            }

            if (ActiveTool == TimelineTool.Draw)
            {
                if (!CanEditNow) return;
                BeginDrawGesture(e.Location);
                return;
            }

            // Select tool.
            EventData hit = HitTestEvent(e.Location, out bool isResizeEdge);
            if (hit != null)
            {
                bool additive = (ModifierKeys & (Keys.Control | Keys.Shift)) != 0;
                if (additive)
                {
                    _document.Selection.Toggle(hit);
                    NotifySelectionChanged();
                    AuditionRequested?.Invoke(this, hit);
                    RequestRepaint();
                    return;
                }

                if (!_document.Selection.Contains(hit))
                {
                    _document.Selection.Replace(new[] { hit });
                    NotifySelectionChanged();
                }
                AuditionRequested?.Invoke(this, hit);

                if (CanEditNow && hit.EventType == EventType.Note)
                {
                    _activeUndoGroupKey = new object();
                    if (isResizeEdge)
                    {
                        _dragKind = DragKind.ResizeSelection;
                        _resizeLastSnappedTick = VerticalEditorLayout.SnapVirtualTick(
                            _layout.YToTick(e.Y), _quantizeDivision, VirtualTicksPerMeasure);
                    }
                    else
                    {
                        _dragKind = DragKind.MoveSelection;
                        _dragAnchorSnappedTick = VerticalEditorLayout.SnapVirtualTick(
                            _layout.YToTick(e.Y), _quantizeDivision, VirtualTicksPerMeasure);
                        _dragAnchorVisualCol = ResolveVisualColumnForPoint(e.X, hit);
                        _dragLastAppliedTickDelta = 0;
                        _dragLastAppliedColDelta = 0;
                    }
                }
                RequestRepaint();
                return;
            }

            // Clicked empty lane area in Select tool: start box-selection (or seek on simple click).
            if ((ModifierKeys & (Keys.Control | Keys.Shift)) == 0)
            {
                _document.Selection.Clear();
                NotifySelectionChanged();
            }
            _dragKind = DragKind.BoxSelect;
            _overlay.HasSelectionBox = false;
            RequestRepaint();
        }

        private void HandleCanvasMouseMove(MouseEventArgs e)
        {
            _lastPointerPoint = e.Location;
            if (_document == null) return;

            switch (_dragKind)
            {
                case DragKind.MinimapScrub:
                    ScrubFromMinimap(e.Y);
                    return;

                case DragKind.Pan:
                {
                    double dy = e.Y - _dragStartPoint.Y;
                    int dx = e.X - _dragStartPoint.X;
                    double deltaTicks = dy / Math.Max(1e-6, _layout.PixelsPerVirtualTick);
                    _layout.OriginVirtualTick = Math.Max(0.0, _panStartOriginTick + deltaTicks);
                    _layout.HorizontalAuxScrollPx = Math.Max(0, Math.Min(
                        _layout.MaxHorizontalAuxScrollPx, _panStartAuxScrollPx - dx));
                    RequestRepaint();
                    return;
                }

                case DragKind.EraseSweep:
                    EraseAtPoint(e.Location);
                    return;

                case DragKind.DrawLongNote:
                    ContinueDrawLongNoteGesture(e.Location);
                    return;

                case DragKind.ResizeSelection:
                    ContinueResizeGesture(e.Location);
                    return;

                case DragKind.MoveSelection:
                    ContinueMoveGesture(e.Location);
                    return;

                case DragKind.BoxSelect:
                {
                    float x0 = Math.Min(_dragStartPoint.X, e.X);
                    float y0 = Math.Min(_dragStartPoint.Y, e.Y);
                    float w = Math.Abs(e.X - _dragStartPoint.X);
                    float h = Math.Abs(e.Y - _dragStartPoint.Y);
                    if (w >= 4f || h >= 4f)
                    {
                        _overlay.HasSelectionBox = true;
                        _overlay.SelectionBoxRect = new RectangleF(x0, y0, w, h);
                        RequestRepaint();
                    }
                    return;
                }
            }

            // Idle hover feedback.
            if (ActiveTool == TimelineTool.Draw && CanEditNow)
            {
                UpdateGhostPreview(e.Location);
                _overlay.HoveredEvent = null;
                _overlay.HoverIsResizeEdge = false;
                _canvas.Cursor = Cursors.Cross;
                RequestRepaint();
            }
            else
            {
                _overlay.HasGhostNote = false;
                EventData hovered = HitTestEvent(e.Location, out bool resizeEdge);
                bool changed = !object.ReferenceEquals(_overlay.HoveredEvent, hovered) ||
                    _overlay.HoverIsResizeEdge != resizeEdge;
                _overlay.HoveredEvent = hovered;
                _overlay.HoverIsResizeEdge = resizeEdge;

                if (ActiveTool == TimelineTool.Pan) _canvas.Cursor = Cursors.Hand;
                else if (ActiveTool == TimelineTool.Erase) _canvas.Cursor = Cursors.No;
                else if (resizeEdge && CanEditNow) _canvas.Cursor = Cursors.SizeNS;
                else if (hovered != null) _canvas.Cursor = Cursors.Hand;
                else _canvas.Cursor = Cursors.Default;

                if (changed) RequestRepaint();
            }
        }

        private void CancelActiveDrag()
        {
            if (_dragKind == DragKind.None && !_overlay.HasSelectionBox)
            {
                return;
            }
            _dragKind = DragKind.None;
            _overlay.HasSelectionBox = false;
            _activeUndoGroupKey = null;
            _drawCreatedEvent = null;
            _erasedDuringSweep.Clear();
            UpdateCursorForTool();
            RequestRepaint();
        }

        private void HandleCanvasMouseUp(MouseEventArgs e)
        {
            if (_dragKind == DragKind.BoxSelect)
            {
                if (_overlay.HasSelectionBox)
                {
                    ApplyBoxSelection(_overlay.SelectionBoxRect);
                    _overlay.HasSelectionBox = false;
                }
                else if (!_isPlaybackActive && e.Button == MouseButtons.Left && e.Y >= _layout.GridTop && e.Y <= _layout.BaselineY)
                {
                    int seekTick = VerticalEditorLayout.SnapVirtualTick(
                        _layout.YToTick(e.Y), _quantizeDivision, VirtualTicksPerMeasure);
                    SeekPlayhead(seekTick);
                }
            }

            _dragKind = DragKind.None;
            _activeUndoGroupKey = null;
            _drawCreatedEvent = null;
            _erasedDuringSweep.Clear();
            UpdateCursorForTool();
            RequestRepaint();
        }

        private void HandleCanvasMouseWheel(MouseEventArgs e)
        {
            HandleMouseWheelInput(e.Delta, ModifierKeys, e.Y);
        }

        internal void HandleMouseWheelInput(int delta, Keys modifiers, int pointerY)
        {
            if (_document == null) return;

            if ((modifiers & (Keys.Control | Keys.Alt)) != 0)
            {
                // Zoom vertically anchored at cursor tick (Ctrl+Wheel, also Alt+Wheel for parity).
                double cursorTick = _layout.YToTick(pointerY);
                double factor = delta > 0 ? 1.18 : (1.0 / 1.18);
                double nextZoom = Math.Max(
                    VerticalEditorLayout.MinPixelsPerVirtualTick,
                    Math.Min(VerticalEditorLayout.MaxPixelsPerVirtualTick, _layout.PixelsPerVirtualTick * factor));
                if (Math.Abs(nextZoom - _layout.PixelsPerVirtualTick) > 1e-6)
                {
                    _layout.PixelsPerVirtualTick = nextZoom;
                    double newOrigin = cursorTick - ((_layout.BaselineY - pointerY) / nextZoom);
                    _layout.OriginVirtualTick = Math.Max(0.0, newOrigin);
                    ZoomChanged?.Invoke(this, EventArgs.Empty);
                    RequestRepaint();
                }
                return;
            }

            if ((modifiers & Keys.Shift) != 0 && _layout.ShowAuxColumns)
            {
                int deltaX = delta > 0 ? -68 : 68;
                _layout.HorizontalAuxScrollPx = Math.Max(0, Math.Min(
                    _layout.MaxHorizontalAuxScrollPx, _layout.HorizontalAuxScrollPx + deltaX));
                RequestRepaint();
                return;
            }

            // Standard wheel scrolls upward into the chart (forward in time) on wheel up.
            double scrollPx = (delta / 120.0) * 92.0;
            double scrollTicks = scrollPx / Math.Max(1e-6, _layout.PixelsPerVirtualTick);
            _layout.OriginVirtualTick = Math.Max(0.0, _layout.OriginVirtualTick + scrollTicks);
            RequestRepaint();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Control active = ActiveControl;
            while (active is ContainerControl container && container.ActiveControl != null &&
                   !ReferenceEquals(container.ActiveControl, active))
            {
                active = container.ActiveControl;
            }
            bool textInputFocused = active is TextBoxBase ||
                active is ComboBox ||
                active is NumericUpDown ||
                (active is StudioDropdown dd && (dd.Editable || dd.DroppedDown));

            if (!textInputFocused && HandleCanvasKeyDown(keyData))
            {
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        internal bool HandleCanvasKeyDown(Keys keyData)
        {
            if (_document == null) return false;

            Keys keyCode = keyData & Keys.KeyCode;
            bool ctrl = (keyData & Keys.Control) != 0;
            bool shift = (keyData & Keys.Shift) != 0;
            bool alt = (keyData & Keys.Alt) != 0;

            if (alt)
            {
                return false;
            }

            if (!ctrl && !shift && keyCode == Keys.Tab)
            {
                CycleEditLayer();
                return true;
            }
            if (!ctrl && !shift && keyCode == Keys.Escape)
            {
                if (_dragKind != DragKind.None || _overlay.HasSelectionBox)
                {
                    CancelActiveDrag();
                    return true;
                }
                Deselect();
                return true;
            }
            if (!ctrl && !shift && (keyCode == Keys.Delete || keyCode == Keys.Back) && CanEditNow)
            {
                if (_document.Edits.DeleteSelection())
                {
                    _indexDirty = true;
                    NotifySelectionChanged();
                    RequestRepaint();
                }
                return true;
            }
            if (ctrl && !shift && keyCode == Keys.A)
            {
                SelectAll();
                return true;
            }
            if (ctrl && !shift && keyCode == Keys.M && CanEditNow)
            {
                ApplyMirrorMenu();
                return true;
            }
            if (ctrl && shift && keyCode == Keys.L && CanEditNow)
            {
                MirrorHalfSelection(rightHalf: false, allowAllWhenEmpty: true);
                return true;
            }
            if (ctrl && shift && keyCode == Keys.R && CanEditNow)
            {
                MirrorHalfSelection(rightHalf: true, allowAllWhenEmpty: true);
                return true;
            }
            if (ctrl && !shift && keyCode == Keys.OemOpenBrackets && CanEditNow)
            {
                RotateSelectionLanes(-1, allowAllWhenEmpty: true);
                return true;
            }
            if (ctrl && !shift && keyCode == Keys.OemCloseBrackets && CanEditNow)
            {
                RotateSelectionLanes(1, allowAllWhenEmpty: true);
                return true;
            }
            if (ctrl && !shift && keyCode == Keys.Q && CanEditNow)
            {
                QuantizeSelection(allowAllWhenEmpty: true);
                return true;
            }
            if (ctrl && !shift && keyCode == Keys.C)
            {
                _document.Clipboard.CopySelection();
                return true;
            }
            if (ctrl && !shift && keyCode == Keys.X && CanEditNow)
            {
                if (_document.Clipboard.CutSelection())
                {
                    _indexDirty = true;
                    NotifySelectionChanged();
                    RequestRepaint();
                }
                return true;
            }
            if (ctrl && !shift && keyCode == Keys.V && CanEditNow)
            {
                if (_document.Clipboard.PasteAt(_playheadVirtualTick).Count > 0)
                {
                    _indexDirty = true;
                    NotifySelectionChanged();
                    RequestRepaint();
                }
                return true;
            }
            if (ctrl && !shift && keyCode == Keys.D && CanEditNow)
            {
                int step = VerticalEditorLayout.QuantizeStepVirtualTicks(_quantizeDivision, VirtualTicksPerMeasure);
                var duplicated = _document.Clipboard.DuplicateSelection(step);
                if (duplicated.Count > 0)
                {
                    _indexDirty = true;
                    _statsDirty = true;
                    NotifySelectionChanged();
                    ShowActionFeedback(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            StudioLocale.T("Duplicated {0} notes · Ctrl+Z to undo", "已原地复制 {0} 个音符 · Ctrl+Z 可撤销"),
                            duplicated.Count),
                        isWarning: false);
                    RequestRepaint();
                }
                return true;
            }
            if (!ctrl && !shift && keyCode == Keys.Home)
            {
                _layout.OriginVirtualTick = 0.0;
                RequestRepaint();
                return true;
            }
            if (!ctrl && !shift && keyCode == Keys.End)
            {
                double visibleTicks = _layout.GridHeight / Math.Max(1e-6, _layout.PixelsPerVirtualTick);
                _layout.OriginVirtualTick = Math.Max(0.0, _maxChartVirtualTick - visibleTicks);
                RequestRepaint();
                return true;
            }
            if (!ctrl && !shift && (keyCode == Keys.PageUp || keyCode == Keys.PageDown))
            {
                double pageTicks = (_layout.GridHeight * 0.8) / Math.Max(1e-6, _layout.PixelsPerVirtualTick);
                _layout.OriginVirtualTick = Math.Max(0.0, _layout.OriginVirtualTick + (keyCode == Keys.PageUp ? pageTicks : -pageTicks));
                RequestRepaint();
                return true;
            }

            // Arrow nudge for selected notes (Shift = 4x step, matching Horizontal editor).
            if (!ctrl && CanEditNow && _document.Selection.Count > 0)
            {
                int multiplier = shift ? 4 : 1;
                int step = VerticalEditorLayout.QuantizeStepVirtualTicks(_quantizeDivision, VirtualTicksPerMeasure) * multiplier;
                if (keyCode == Keys.Up) { NudgeSelection(0, step); return true; }
                if (keyCode == Keys.Down) { NudgeSelection(0, -step); return true; }
                if (keyCode == Keys.Left) { NudgeSelection(-multiplier, 0); return true; }
                if (keyCode == Keys.Right) { NudgeSelection(multiplier, 0); return true; }
            }

            return false;
        }

        // -------------------------------------------------------------------------------
        // Editing gesture helpers (all mutations flow through ChartEditController)
        // -------------------------------------------------------------------------------

        private void BeginDrawGesture(Point pt)
        {
            if (!_layout.TryResolveTargetTrackAtX(pt.X, _editLayer, out uint trackIdx, out float x0, out float x1, out VsrgLaneSpec lane))
            {
                return;
            }

            int snappedTick = VerticalEditorLayout.SnapVirtualTick(
                _layout.YToTick(pt.Y), _quantizeDivision, VirtualTicksPerMeasure);
            var template = new EventData
            {
                EventType = EventType.Note,
                Attribute = (byte)EventAttribute.BasicNote,
                Duration = TapDefaultDurationNative,
                Volume = 127,
                Vel = 127,
                Pan = 64,
                Instrument = ResolveDefaultInstrument()
            };

            EventData created = _document.Edits.CreateEvent(template, trackIdx, snappedTick);
            if (created == null) return;

            _indexDirty = true;
            _drawCreatedEvent = created;
            _drawStartVirtualTick = snappedTick;
            _activeUndoGroupKey = new object();
            _dragKind = DragKind.DrawLongNote;
            _overlay.HasGhostNote = false;
            NotifySelectionChanged();
            AuditionRequested?.Invoke(this, created);
            RequestRepaint();
        }

        private void ContinueDrawLongNoteGesture(Point pt)
        {
            if (_drawCreatedEvent == null) return;
            int snappedEnd = VerticalEditorLayout.SnapVirtualTick(
                _layout.YToTick(pt.Y), _quantizeDivision, VirtualTicksPerMeasure);

            int desiredVirtualDur = snappedEnd > _drawStartVirtualTick
                ? Math.Min(ushort.MaxValue, snappedEnd - _drawStartVirtualTick)
                : TapDefaultDurationNative * EventData.VirtualTickSize;
            int delta = desiredVirtualDur - _drawCreatedEvent.VirtualDuration;
            if (delta != 0)
            {
                _document.Edits.ResizeSelection(delta, _activeUndoGroupKey);
                _indexDirty = true;
                RequestRepaint();
            }
        }

        private void ContinueResizeGesture(Point pt)
        {
            int snappedTick = VerticalEditorLayout.SnapVirtualTick(
                _layout.YToTick(pt.Y), _quantizeDivision, VirtualTicksPerMeasure);
            int delta = snappedTick - _resizeLastSnappedTick;
            if (delta == 0) return;

            if (_document.Edits.ResizeSelection(delta, _activeUndoGroupKey))
            {
                _resizeLastSnappedTick = snappedTick;
                _indexDirty = true;
                RequestRepaint();
            }
        }

        private void ContinueMoveGesture(Point pt)
        {
            int snappedTick = VerticalEditorLayout.SnapVirtualTick(
                _layout.YToTick(pt.Y), _quantizeDivision, VirtualTicksPerMeasure);
            int currentCol = _layout.XToKeyColumn(pt.X);
            if (currentCol < 0) currentCol = _dragAnchorVisualCol;

            int desiredTickDelta = snappedTick - _dragAnchorSnappedTick;
            int desiredColDelta = currentCol - _dragAnchorVisualCol;
            int stepTickDelta = desiredTickDelta - _dragLastAppliedTickDelta;
            int stepColDelta = desiredColDelta - _dragLastAppliedColDelta;
            if (stepTickDelta == 0 && stepColDelta == 0) return;

            if (ApplyColumnAndTickMove(stepColDelta, stepTickDelta, _activeUndoGroupKey))
            {
                _dragLastAppliedTickDelta = desiredTickDelta;
                _dragLastAppliedColDelta = desiredColDelta;
                _indexDirty = true;
                RequestRepaint();
            }
        }

        private void NudgeSelection(int colDelta, int tickDelta)
        {
            if (ApplyColumnAndTickMove(colDelta, tickDelta, null))
            {
                _indexDirty = true;
                RequestRepaint();
            }
        }

        private bool ApplyColumnAndTickMove(int colDelta, int tickDelta, object undoGroupKey)
        {
            if (_document == null || _profile == null || _document.Selection.Count == 0) return false;

            var moves = new List<MoveEventsAction.EventMove>(_document.Selection.Count);
            foreach (EventData ev in _document.Selection.Items)
            {
                if (ev == null) continue;
                long destTick = (long)ev.VirtualTick + tickDelta;
                if (destTick < 0 || destTick > int.MaxValue) return false;

                uint destTrack = ev.TrackId;
                if (colDelta != 0)
                {
                    if (_profile.TryGetLaneByTrack(ev.TrackId, out VsrgLaneSpec srcLane))
                    {
                        if (!srcLane.IsOverlay)
                        {
                            int targetCol = srcLane.ColumnStart + colDelta;
                            VsrgLaneSpec dstLane = FindPrimaryLaneAtColumn(targetCol);
                            if (dstLane == null) return false;
                            destTrack = dstLane.SourceTrackIdx;
                        }
                        else if (srcLane.Role == VsrgLaneRole.FxTrigger || srcLane.Role == VsrgLaneRole.SideTrack)
                        {
                            // Shift between L and R overlay when dragging across halves.
                            int targetCol = colDelta > 0
                                ? Math.Min(_profile.VisualColumnCount - srcLane.ColumnSpan, srcLane.ColumnStart + srcLane.ColumnSpan)
                                : Math.Max(0, srcLane.ColumnStart - srcLane.ColumnSpan);
                            VsrgLaneSpec dstLane = FindLaneMatching(srcLane.Role, targetCol, srcLane.ColumnSpan);
                            if (dstLane != null) destTrack = dstLane.SourceTrackIdx;
                        }
                    }
                    else
                    {
                        long rawTrack = (long)ev.TrackId + colDelta;
                        if (rawTrack < 0 || rawTrack >= _document.Model.Tracks.Count) return false;
                        destTrack = (uint)rawTrack;
                    }
                }

                moves.Add(new MoveEventsAction.EventMove(
                    ev, ev.TrackId, ev.VirtualTick, destTrack, (int)destTick));
            }

            return _document.Edits.MoveEventsExplicit(moves, undoGroupKey);
        }

        private void EraseAtPoint(Point pt)
        {
            EventData hit = HitTestEvent(pt, out _);
            if (hit == null || !_erasedDuringSweep.Add(hit)) return;
            if (_document.Edits.RemoveEvents(new[] { hit }))
            {
                _indexDirty = true;
                NotifySelectionChanged();
                RequestRepaint();
            }
        }

        private void ApplyBoxSelection(RectangleF box)
        {
            EnsureIndexBuilt();
            QueryVisibleEvents();
            var matched = new List<EventData>();

            for (int i = 0; i < _visibleScratch.Count; i++)
            {
                EventData ev = _visibleScratch[i];
                if (ev == null) continue;
                if (!_layout.TryGetTrackBoundsX(ev.TrackId, out float x0, out float x1, out VsrgLaneSpec lane, out _))
                {
                    continue;
                }
                bool isLong = lane != null && _profile != null && _profile.IsLongNote(ev);
                float headY = _layout.TickToY(ev.VirtualTick);
                float tailY = isLong ? _layout.TickToY(ev.VirtualTick + ev.VirtualDuration) : headY - 12f;
                var evRect = new RectangleF(x0, Math.Min(tailY, headY - 12f), Math.Max(4f, x1 - x0), Math.Max(12f, headY - tailY));
                if (box.IntersectsWith(evRect))
                {
                    matched.Add(ev);
                }
            }

            if ((ModifierKeys & (Keys.Shift | Keys.Control)) != 0)
            {
                for (int i = 0; i < matched.Count; i++)
                {
                    _document.Selection.Add(matched[i]);
                }
            }
            else
            {
                _document.Selection.Replace(matched);
            }
            NotifySelectionChanged();
        }

        private EventData HitTestEvent(Point pt, out bool isResizeEdge)
        {
            isResizeEdge = false;
            if (_document == null || pt.Y < _layout.GridTop || pt.Y > _layout.BaselineY)
            {
                return null;
            }

            EnsureIndexBuilt();
            QueryVisibleEvents();

            // Check playable layers in priority order: active edit layer first, then top-down visual order.
            int primaryLayer = _editLayer == VerticalEditLayer.FxTriggers ? 2
                : (_editLayer == VerticalEditLayer.SideTracks ? 0 : 1);
            int[] layerOrder = primaryLayer == 2
                ? new[] { 2, 1, 0 }
                : (primaryLayer == 0 ? new[] { 0, 1, 2 } : new[] { 1, 2, 0 });

            for (int li = 0; li < layerOrder.Length; li++)
            {
                int wantLayer = layerOrder[li];
                for (int i = _visibleScratch.Count - 1; i >= 0; i--)
                {
                    EventData ev = _visibleScratch[i];
                    if (ev == null || ev.EventType != EventType.Note) continue;
                    if (_profile == null || !_profile.TryGetLaneByTrack(ev.TrackId, out VsrgLaneSpec lane)) continue;
                    if (lane.RenderLayer != wantLayer) continue;

                    float x0 = _layout.KeyColumnLeft(lane.ColumnStart);
                    float x1 = _layout.KeyColumnLeft(lane.ColumnStart + lane.ColumnSpan);
                    if (pt.X < x0 || pt.X > x1) continue;

                    bool isLong = _profile.IsLongNote(ev);
                    float headY = _layout.TickToY(ev.VirtualTick);
                    float tailY = isLong ? _layout.TickToY(ev.VirtualTick + ev.VirtualDuration) : headY - 12f;

                    if (isLong && Math.Abs(pt.Y - tailY) <= ResizeHitTolerancePx)
                    {
                        isResizeEdge = true;
                        return ev;
                    }
                    if (!isLong && _document.Selection.Contains(ev) && Math.Abs(pt.Y - (headY - 12f)) <= 4f)
                    {
                        isResizeEdge = true;
                        return ev;
                    }
                    if (pt.Y >= Math.Min(tailY, headY - 14f) && pt.Y <= headY + 3f)
                    {
                        return ev;
                    }
                }
            }

            // Aux / BGM & Tempo hit-test.
            if (_layout.ShowAuxColumns && pt.X >= _layout.AuxLeft && pt.X <= _layout.AuxRight)
            {
                for (int i = _visibleScratch.Count - 1; i >= 0; i--)
                {
                    EventData ev = _visibleScratch[i];
                    if (ev == null) continue;
                    if (!_layout.TryGetTrackBoundsX(ev.TrackId, out float x0, out float x1, out VsrgLaneSpec lane, out int auxIdx)) continue;
                    if (lane != null || auxIdx < 0) continue;
                    if (pt.X < x0 || pt.X > x1) continue;

                    float headY = _layout.TickToY(ev.VirtualTick);
                    if (pt.Y >= headY - 11f && pt.Y <= headY + 2f)
                    {
                        return ev;
                    }
                }
            }

            return null;
        }

        private void UpdateGhostPreview(Point pt)
        {
            if (pt.Y < _layout.GridTop || pt.Y > _layout.BaselineY ||
                !_layout.TryResolveTargetTrackAtX(pt.X, _editLayer, out _, out float x0, out float x1, out VsrgLaneSpec lane))
            {
                _overlay.HasGhostNote = false;
                return;
            }

            _overlay.HasGhostNote = true;
            _overlay.GhostX0 = x0;
            _overlay.GhostX1 = x1;
            _overlay.GhostStartVirtualTick = VerticalEditorLayout.SnapVirtualTick(
                _layout.YToTick(pt.Y), _quantizeDivision, VirtualTicksPerMeasure);
            _overlay.GhostVirtualDuration = TapDefaultDurationNative * EventData.VirtualTickSize;
            _overlay.GhostColorSlot = lane != null ? lane.ColorSlot : VsrgLaneColorSlot.Blue;
            _overlay.GhostIsOverlay = lane != null && lane.IsOverlay;
        }

        private void ScrubFromMinimap(int y)
        {
            double frac = (_layout.BaselineY - y) / Math.Max(1f, _layout.GridHeight);
            frac = Math.Max(0.0, Math.Min(1.0, frac));
            double visibleTicks = _layout.GridHeight / Math.Max(1e-6, _layout.PixelsPerVirtualTick);
            double targetTick = frac * _maxChartVirtualTick;
            _layout.OriginVirtualTick = Math.Max(0.0, targetTick - visibleTicks * 0.35);
            RequestRepaint();
        }

        private void SeekPlayhead(int virtualTick)
        {
            int clamped = Math.Max(0, virtualTick);
            _playheadVirtualTick = clamped;
            _playheadPositionVirtualTick = clamped;
            if (_document != null && _document.Model != null)
            {
                _document.Model.CurrentTick = clamped / EventData.VirtualTickSize;
                _document.Model.SmoothVirtualCurrentTick = clamped;
            }
            PlayheadSeekRequested?.Invoke(this, clamped);
            RequestRepaint();
        }

        private void CycleEditLayer()
        {
            if (_profile == null) return;
            if (_editLayer == VerticalEditLayer.Keys)
            {
                if (_profile.HasFxTriggers) EditLayer = VerticalEditLayer.FxTriggers;
                else if (_profile.HasSideTracks) EditLayer = VerticalEditLayer.SideTracks;
            }
            else if (_editLayer == VerticalEditLayer.FxTriggers)
            {
                EditLayer = _profile.HasSideTracks ? VerticalEditLayer.SideTracks : VerticalEditLayer.Keys;
            }
            else
            {
                EditLayer = VerticalEditLayer.Keys;
            }
        }

        private int ResolveVisualColumnForPoint(int x, EventData referenceEvent)
        {
            int col = _layout.XToKeyColumn(x);
            if (col >= 0) return col;
            if (referenceEvent != null && _profile != null && _profile.TryGetLaneByTrack(referenceEvent.TrackId, out VsrgLaneSpec lane))
            {
                return lane.ColumnStart;
            }
            return 0;
        }

        private VsrgLaneSpec FindPrimaryLaneAtColumn(int col)
        {
            if (_profile == null || col < 0 || col >= _profile.VisualColumnCount) return null;
            for (int i = 0; i < _profile.Lanes.Count; i++)
            {
                VsrgLaneSpec lane = _profile.Lanes[i];
                if (!lane.IsOverlay && lane.ColumnStart == col) return lane;
            }
            return null;
        }

        private VsrgLaneSpec FindLaneMatching(VsrgLaneRole role, int colStart, int colSpan)
        {
            if (_profile == null) return null;
            for (int i = 0; i < _profile.Lanes.Count; i++)
            {
                VsrgLaneSpec lane = _profile.Lanes[i];
                if (lane.ColumnStart == colStart && lane.ColumnSpan == colSpan &&
                    (lane.Role == role || (!lane.IsOverlay && role != VsrgLaneRole.FxTrigger && role != VsrgLaneRole.SideTrack)))
                {
                    return lane;
                }
            }
            return null;
        }

        private InstrumentData ResolveDefaultInstrument()
        {
            InstrumentData active = ActiveInstrumentProvider?.Invoke();
            if (active != null) return active;
            if (_document?.Model?.Instruments != null)
            {
                foreach (InstrumentData ins in _document.Model.Instruments)
                {
                    if (ins != null && ins.InsNum > 0) return ins;
                }
                if (_document.Model.Instruments.Count > 0) return _document.Model.Instruments[0];
            }
            return null;
        }

        private void NotifySelectionChanged()
        {
            if (_document == null) return;
            OnSelectItem?.Invoke(this, _document.Selection.Items.ToArray());
        }

        private void UpdateCursorForTool()
        {
            if (_canvas == null || _canvas.IsDisposed) return;
            switch (ActiveTool)
            {
                case TimelineTool.Draw: _canvas.Cursor = Cursors.Cross; break;
                case TimelineTool.Erase: _canvas.Cursor = Cursors.No; break;
                case TimelineTool.Pan: _canvas.Cursor = Cursors.Hand; break;
                default: _canvas.Cursor = Cursors.Default; break;
            }
        }

        private static object[] BuildStyleComboItems()
        {
            return new object[]
            {
                StudioLocale.T("AUTO STYLE", "自动风格"),
                "RESPECT V",
                "TRILOGY",
                "EZ2ON"
            };
        }

        private static object[] BuildKeyModeComboItems()
        {
            return new object[]
            {
                StudioLocale.T("AUTO KEYS", "自动键位"),
                "4B / 4K",
                "5B / 5K",
                "6B / 6K",
                "7K",
                "8B / 8K"
            };
        }

        private static object[] BuildLayerComboItems()
        {
            return new object[]
            {
                StudioLocale.T("LAYER: KEYS", "编辑层: 按键"),
                StudioLocale.T("LAYER: FX", "编辑层: FX"),
                StudioLocale.T("LAYER: SIDE", "编辑层: 侧轨")
            };
        }

        private static void ReplaceComboItemsPreservingSelection(StudioDropdown combo, object[] items)
        {
            int selected = combo.SelectedIndex;
            combo.Items.Clear();
            combo.Items.AddRange(items);
            if (items.Length > 0)
            {
                combo.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, selected));
            }
        }

        private static StudioDropdown CreateCompactCombo(object[] items)
        {
            var combo = new StudioDropdown
            {
                Height = 24,
                Margin = new Padding(0, 0, 6, 0)
            };
            combo.Items.AddRange(items);
            combo.SelectedIndex = 0;
            return combo;
        }

        private static Button CreateCompactButton(string text)
        {
            Button btn = StudioDesignSystem.CreateDeckButton(text);
            btn.AutoSize = false;
            btn.Padding = Padding.Empty;
            btn.TextAlign = ContentAlignment.MiddleCenter;
            btn.Height = 24;
            btn.Margin = new Padding(0, 0, 6, 0);
            btn.Font = StudioDesignSystem.BodyFont(8f, FontStyle.Bold);
            return btn;
        }

        private void TopBar_Paint(object sender, PaintEventArgs e)
        {
            using (var borderPen = new Pen(StudioDesignSystem.Border, 1f))
            {
                int y = Math.Max(0, _topBar.Height - 1);
                e.Graphics.DrawLine(borderPen, 0, y, _topBar.Width, y);
            }
        }

        private void RefreshTopBarMetrics()
        {
            if (_topBar == null || _topBarFlow == null) return;

            int comboTextH = TextRenderer.MeasureText("Ay中文", _styleCombo.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine).Height;
            int btnTextH = TextRenderer.MeasureText("Ay中文", _bgmToggleButton.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine).Height;
            int controlH = Math.Max(24, Math.Max(comboTextH, btnTextH) + 8);
            int padVTop = 5;
            int padVBot = 6; // extra 1px reserved for bottom border line

            _topBar.SuspendLayout();
            _topBarFlow.SuspendLayout();
            try
            {
                _topBar.Padding = new Padding(8, padVTop, 8, padVBot);
                _topBar.Height = controlH + padVTop + padVBot + 1;

                SizeCompactCombo(_styleCombo, controlH, 96);
                SizeCompactCombo(_keyModeCombo, controlH, 92);
                SizeCompactCombo(_layerCombo, controlH, 100);

                SizeCompactButton(_bgmToggleButton, controlH, 68);
                SizeCompactButton(_waveToggleButton, controlH, 54);
                SizeCompactButton(_mirrorButton, controlH, 62);
                SizeCompactButton(_toolsButton, controlH, 68);

                int hintH = TextRenderer.MeasureText("Ay中文", _hintLabel.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine).Height;
                int hintTop = Math.Max(0, (controlH - hintH) / 2);
                _hintLabel.Margin = new Padding(10, hintTop, 0, 0);
            }
            finally
            {
                _topBarFlow.ResumeLayout(true);
                _topBar.ResumeLayout(true);
            }
        }

        private static void SizeCompactCombo(StudioDropdown combo, int height, int minWidth)
        {
            int maxW = 0;
            for (int i = 0; i < combo.Items.Count; i++)
            {
                string label = combo.Items[i] != null ? combo.Items[i].ToString() : string.Empty;
                int w = TextRenderer.MeasureText(label, combo.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine).Width;
                if (w > maxW) maxW = w;
            }
            // ArrowWidth (16) + left/right padding + small breathing room so labels never ellipsize.
            combo.Size = new Size(Math.Max(minWidth, maxW + 30), height);
            combo.Margin = new Padding(0, 0, 6, 0);
        }

        private static void SizeCompactButton(Button button, int height, int minWidth)
        {
            int textW = TextRenderer.MeasureText(
                button.Text ?? string.Empty,
                button.Font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine).Width;
            button.Size = new Size(Math.Max(minWidth, textW + 18), height);
            button.Margin = new Padding(0, 0, 6, 0);
        }

        private static void StyleToggle(Button btn, bool active)
        {
            btn.BackColor = active ? StudioDesignSystem.Lift : StudioDesignSystem.Deck;
            btn.ForeColor = active ? StudioDesignSystem.PulseCyan : StudioDesignSystem.Muted;
            btn.FlatAppearance.BorderColor = active ? StudioDesignSystem.PulseCyan : StudioDesignSystem.Border;
        }

        private sealed class VerticalCanvasControl : Control
        {
            private readonly VerticalChartSurface _owner;

            public VerticalCanvasControl(VerticalChartSurface owner)
            {
                _owner = owner;
                SetStyle(
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw |
                    ControlStyles.Selectable,
                    true);
            }

            protected override bool IsInputKey(Keys keyData)
            {
                Keys code = keyData & Keys.KeyCode;
                if (code == Keys.Tab || code == Keys.Up || code == Keys.Down ||
                    code == Keys.Left || code == Keys.Right)
                {
                    return true;
                }
                return base.IsInputKey(keyData);
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (!Capture)
                {
                    _owner.CancelActiveDrag();
                }
            }

            protected override void OnLostFocus(EventArgs e)
            {
                base.OnLostFocus(e);
                _owner.CancelActiveDrag();
            }

            protected override void OnPaintBackground(PaintEventArgs pevent)
            {
                // Entire frame is painted through DibBackBuffer.
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                _owner.PaintCanvas(e.Graphics, ClientRectangle);
                base.OnPaint(e);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                _owner.HandleCanvasMouseDown(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                _owner.HandleCanvasMouseMove(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                _owner.HandleCanvasMouseUp(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                _owner._overlay.HasGhostNote = false;
                _owner._overlay.HoveredEvent = null;
                _owner.RequestRepaint();
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                _owner.HandleCanvasMouseWheel(e);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                // Shortcuts are intercepted at VerticalChartSurface.ProcessCmdKey so they stay
                // active even after clicking toolbar buttons (MIRROR / BGM COLS / TOOLS).
                base.OnKeyDown(e);
            }
        }
    }
}
