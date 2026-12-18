using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using DJMaxEditor.Editor;

namespace DJMaxEditor.UI
{
    public sealed class StudioDocumentRail : UserControl
    {
        private const int ToolbarIconSize = 18;

        private readonly Button _horizontalButton;
        private readonly Button _verticalVsrg;
        private readonly Button _workspace;
        private readonly Button _palette;
        private readonly Button _langButton;
        private readonly ContextMenuStrip _workspaceMenu;
        private readonly Button _openButton;
        private readonly Button _saveButton;
        private readonly Button _saveAsButton;
        private readonly Button _undoButton;
        private readonly Button _redoButton;
        private readonly Button _followButton;
        private readonly Button _selectFilterButton;
        private readonly Button _selectFilterMenuButton;
        private readonly ContextMenuStrip _selectFilterMenu;
        private readonly Image _selectFilterCheckIcon;
        private readonly List<KeyValuePair<ToolStripMenuItem, EventSelectMode.SpecialEventKind>> _selectFilterItems =
            new List<KeyValuePair<ToolStripMenuItem, EventSelectMode.SpecialEventKind>>();
        private readonly Button _zoomButton;
        private readonly ToolTip _toolTip;
        private readonly List<Image> _ownedImages = new List<Image>();

        private EditorSurfaceKind _activeKind = EditorSurfaceKind.Horizontal;
        private bool _followActive;
        private bool _filterEnabled;

        public StudioDocumentRail()
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = StudioDesignSystem.Deck;
            Dock = DockStyle.Top;
            Height = 42;
            MinimumSize = new Size(760, 42);
            Padding = new Padding(10, 5, 10, 5);

            int iconPx = StudioDesignSystem.Scale(ToolbarIconSize, StudioTheme.GetControlDpi(this));
            _toolTip = new ToolTip();
            _openButton = CreateIconButton(StudioTheme.CreateMenuIcon(StudioMenuIcon.Open, iconPx), "Open");
            _saveButton = CreateIconButton(StudioTheme.CreateMenuIcon(StudioMenuIcon.Save, iconPx), "Save");
            _saveAsButton = CreateIconButton(StudioTheme.CreateMenuIcon(StudioMenuIcon.SaveAs, iconPx), "Save As");
            _undoButton = CreateIconButton(StudioTheme.CreateMenuIcon(StudioMenuIcon.Undo, iconPx), "Undo");
            _redoButton = CreateIconButton(StudioTheme.CreateMenuIcon(StudioMenuIcon.Redo, iconPx), "Redo");

            // Keep Follow Playhead scroll toggle in Row 1 with a clear playhead+scroll glyph & label
            // so it cannot be mistaken for a duplicate Play transport button.
            Image followIcon = StudioTheme.CreateMenuIcon(StudioMenuIcon.FollowScroll, iconPx);
            _ownedImages.Add(followIcon);
            _followButton = StudioDesignSystem.CreateDeckButton("FOLLOW");
            _followButton.AutoSize = true;
            _followButton.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _followButton.MinimumSize = new Size(0, 28);
            _followButton.Height = 28;
            _followButton.Margin = new Padding(6, 3, 2, 3);
            _followButton.Padding = new Padding(6, 0, 8, 0);
            _followButton.Image = followIcon;
            _followButton.ImageAlign = ContentAlignment.MiddleLeft;
            _followButton.TextAlign = ContentAlignment.MiddleRight;
            _followButton.TextImageRelation = TextImageRelation.ImageBeforeText;
            _toolTip.SetToolTip(_followButton, "Follow playhead auto-scroll");

            _selectFilterButton = CreateIconButton(StudioTheme.CreateMenuIcon(StudioMenuIcon.Filter, iconPx), "Select Filter");
            _selectFilterMenuButton = CreateIconButton(StudioTheme.CreateMenuIcon(StudioMenuIcon.ChevronDown, iconPx), "Select Filter options");
            _selectFilterMenuButton.Margin = new Padding(0, 3, 2, 3);
            _selectFilterMenuButton.Width = 22;
            _selectFilterCheckIcon = CreateCheckIcon();
            _selectFilterMenu = BuildSelectFilterMenu();

            _zoomButton = StudioDesignSystem.CreateDeckButton("100%");
            _zoomButton.AutoSize = true;
            _zoomButton.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _zoomButton.MinimumSize = new Size(0, 28);
            _zoomButton.Margin = new Padding(3, 3, 3, 3);
            _zoomButton.Font = StudioDesignSystem.UtilityFont(8.5f);
            _zoomButton.ForeColor = StudioDesignSystem.Muted;
            _zoomButton.Click += delegate { ZoomResetRequested?.Invoke(this, EventArgs.Empty); };
            _toolTip.SetToolTip(_zoomButton, "Reset zoom to 100%");

            _openButton.Click += delegate { OpenRequested?.Invoke(this, EventArgs.Empty); };
            _saveButton.Click += delegate { SaveRequested?.Invoke(this, EventArgs.Empty); };
            _saveAsButton.Click += delegate { SaveAsRequested?.Invoke(this, EventArgs.Empty); };
            _undoButton.Click += delegate { UndoRequested?.Invoke(this, EventArgs.Empty); };
            _redoButton.Click += delegate { RedoRequested?.Invoke(this, EventArgs.Empty); };
            _followButton.Click += delegate { FollowPlaybackRequested?.Invoke(this, EventArgs.Empty); };
            _selectFilterButton.Click += delegate { SelectFilterToggleRequested?.Invoke(this, EventArgs.Empty); };
            _selectFilterMenuButton.Click += delegate
            {
                _selectFilterMenu.Show(_selectFilterMenuButton, new Point(0, _selectFilterMenuButton.Height));
            };

            var toolbar = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = StudioDesignSystem.Deck,
                Dock = DockStyle.Left,
                FlowDirection = FlowDirection.LeftToRight,
                Height = 32,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                WrapContents = false
            };
            toolbar.Controls.Add(_openButton);
            toolbar.Controls.Add(_saveButton);
            toolbar.Controls.Add(_saveAsButton);
            toolbar.Controls.Add(_undoButton);
            toolbar.Controls.Add(_redoButton);
            toolbar.Controls.Add(_followButton);
            toolbar.Controls.Add(_selectFilterButton);
            toolbar.Controls.Add(_selectFilterMenuButton);

            _horizontalButton = CreateRailButton("HORIZONTAL");
            _verticalVsrg = CreateRailButton("VERTICAL");
            _workspace = CreateRailButton("WORKSPACE  ▾");
            _palette = CreateRailButton("COMMANDS  Ctrl+K");
            _langButton = CreateRailButton(StudioLocale.ShortCode);
            _langButton.Click += delegate { StudioLocale.Toggle(); };
            _workspaceMenu = BuildWorkspaceMenu();

            _horizontalButton.Click += delegate { HorizontalRequested?.Invoke(this, EventArgs.Empty); };
            _verticalVsrg.Click += delegate { VerticalRequested?.Invoke(this, EventArgs.Empty); };
            _workspace.Click += delegate
            {
                _workspaceMenu.Show(_workspace, new Point(0, _workspace.Height));
            };
            _palette.Click += delegate { CommandPaletteRequested?.Invoke(this, EventArgs.Empty); };

            var right = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = StudioDesignSystem.Deck,
                Dock = DockStyle.Right,
                FlowDirection = FlowDirection.LeftToRight,
                Height = 32,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                WrapContents = false
            };
            right.Controls.Add(_zoomButton);
            right.Controls.Add(_horizontalButton);
            right.Controls.Add(_verticalVsrg);
            right.Controls.Add(_workspace);
            right.Controls.Add(_palette);
            right.Controls.Add(_langButton);

            Controls.Add(right);
            Controls.Add(toolbar);
            right.BringToFront();

            StudioLocale.LanguageChanged += StudioLocale_LanguageChanged;
            ShowEmpty();
            SetActiveSurface(EditorSurfaceKind.Horizontal);
            SetDocumentState(false);
            SetEditState(false, false);
            SetFollowPlayback(false);
            SetSelectFilter(false, EventSelectMode.SpecialEventKind.Volume);
            SetZoomPercent(100);
            ApplyLocale();
        }

        public event EventHandler HorizontalRequested;
        public event EventHandler VerticalRequested;
        public event EventHandler PreviewRequested;
        public event EventHandler<StudioWorkspaceRequestedEventArgs> WorkspaceRequested;
        public event EventHandler CommandPaletteRequested;
        public event EventHandler OpenRequested;
        public event EventHandler SaveRequested;
        public event EventHandler SaveAsRequested;
        public event EventHandler UndoRequested;
        public event EventHandler RedoRequested;
        public event EventHandler FollowPlaybackRequested;
        public event EventHandler SelectFilterToggleRequested;
        public event EventHandler SelectFilterKindRequested;
        public event EventHandler ZoomResetRequested;

        internal EventSelectMode.SpecialEventKind SelectedFilterKind { get; private set; }

        public StudioWorkspacePreset[] WorkspacePresets
        {
            get
            {
                return new[]
                {
                    StudioWorkspacePreset.Editing,
                    StudioWorkspacePreset.Compact
                };
            }
        }

        public string DocumentName { get; private set; }
        public string SurfaceName { get; private set; }

        public void ShowEmpty()
        {
            ShowDocument("NO DOCUMENT", "HORIZONTAL");
        }

        public void ShowDocument(string documentName, string surfaceName)
        {
            DocumentName = string.IsNullOrWhiteSpace(documentName) ? "UNTITLED" : documentName;
            SurfaceName = string.IsNullOrWhiteSpace(surfaceName) ? "HORIZONTAL" : surfaceName;

            if (SurfaceName.IndexOf("VERTICAL", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                SetActiveSurface(EditorSurfaceKind.VerticalVsrg);
            }
            else
            {
                SetActiveSurface(EditorSurfaceKind.Horizontal);
            }
        }

        public void SetActiveSurface(EditorSurfaceKind kind)
        {
            _activeKind = kind;
            SurfaceName = kind == EditorSurfaceKind.VerticalVsrg ? "VERTICAL VSRG" : "HORIZONTAL";
            StyleSegment(_horizontalButton, kind == EditorSurfaceKind.Horizontal);
            StyleSegment(_verticalVsrg, kind == EditorSurfaceKind.VerticalVsrg);
        }

        public void SetDocumentState(bool hasDocument)
        {
            _saveButton.Enabled = hasDocument;
            _saveAsButton.Enabled = hasDocument;
        }

        public void SetEditState(bool canUndo, bool canRedo)
        {
            _undoButton.Enabled = canUndo;
            _redoButton.Enabled = canRedo;
        }

        public void SetFollowPlayback(bool following)
        {
            _followActive = following;
            StyleSegment(_followButton, following);
        }

        internal void SetSelectFilter(bool enabled, EventSelectMode.SpecialEventKind kind)
        {
            _filterEnabled = enabled;
            SelectedFilterKind = kind;
            StyleSegment(_selectFilterButton, enabled);
            foreach (var pair in _selectFilterItems)
            {
                pair.Key.Image = pair.Value == kind ? _selectFilterCheckIcon : null;
            }
            UpdateToolTips();
        }

        public void ApplyLocale()
        {
            _followButton.Text = StudioLocale.T("FOLLOW", "跟随");
            _horizontalButton.Text = StudioLocale.T("HORIZONTAL", "水平");
            _verticalVsrg.Text = StudioLocale.T("VERTICAL", "垂直");
            _workspace.Text = StudioLocale.T("WORKSPACE  ▾", "工作区  ▾");
            _palette.Text = StudioLocale.T("COMMANDS  Ctrl+K", "命令面板  Ctrl+K");
            _langButton.Text = StudioLocale.IsChinese ? "中文 / EN" : "EN / 中文";

            if (_workspaceMenu != null && _workspaceMenu.Items.Count >= 3)
            {
                _workspaceMenu.Items[0].Text = StudioLocale.T("EDITING", "标准编谱");
                _workspaceMenu.Items[1].Text = StudioLocale.T("PREVIEW", "打开实机预览");
                _workspaceMenu.Items[2].Text = StudioLocale.T("COMPACT", "紧凑模式");
            }

            UpdateToolTips();
            SetActiveSurface(_activeKind);
            StyleSegment(_followButton, _followActive);
            StyleSegment(_selectFilterButton, _filterEnabled);
        }

        private void StudioLocale_LanguageChanged(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(ApplyLocale)); } catch { }
                return;
            }
            ApplyLocale();
        }

        private void UpdateToolTips()
        {
            _toolTip.SetToolTip(_openButton, StudioLocale.T("Open chart (Ctrl+O)", "打开谱面 (Ctrl+O)"));
            _toolTip.SetToolTip(_saveButton, StudioLocale.T("Save (Ctrl+S)", "保存 (Ctrl+S)"));
            _toolTip.SetToolTip(_saveAsButton, StudioLocale.T("Save As...", "另存为..."));
            _toolTip.SetToolTip(_undoButton, StudioLocale.T("Undo (Ctrl+Z)", "撤销 (Ctrl+Z)"));
            _toolTip.SetToolTip(_redoButton, StudioLocale.T("Redo (Ctrl+Y)", "重做 (Ctrl+Y)"));
            _toolTip.SetToolTip(_followButton, StudioLocale.T("Follow playhead auto-scroll while playing", "播放时自动跟随播放头滚动"));
            _toolTip.SetToolTip(_zoomButton, StudioLocale.T("Reset zoom to 100%", "重置缩放到 100%"));
            _toolTip.SetToolTip(_langButton, StudioLocale.T("Switch language (English / 中文)", "切换界面语言 (中文 / English)"));
            _toolTip.SetToolTip(
                _selectFilterButton,
                _filterEnabled
                    ? StudioLocale.T("Select Filter: ", "选择过滤: ") + SelectedFilterKind.ToString().ToUpperInvariant()
                    : StudioLocale.T("Select Filter", "事件选择过滤"));
        }

        private ContextMenuStrip BuildSelectFilterMenu()
        {
            var menu = new ContextMenuStrip
            {
                BackColor = StudioDesignSystem.Deck,
                Font = StudioDesignSystem.BodyFont(9f),
                ForeColor = StudioDesignSystem.Frost,
                ShowImageMargin = true
            };
            menu.Renderer = new StudioToolStripRenderer(false);
            AddSelectFilterItem(menu, "VOLUME", EventSelectMode.SpecialEventKind.Volume);
            AddSelectFilterItem(menu, "TEMPO", EventSelectMode.SpecialEventKind.Tempo);
            AddSelectFilterItem(menu, "BEAT", EventSelectMode.SpecialEventKind.Beat);
            AddSelectFilterItem(menu, "VIDEOSTART", EventSelectMode.SpecialEventKind.VideoStart);
            return menu;
        }

        private void AddSelectFilterItem(
            ContextMenuStrip menu,
            string label,
            EventSelectMode.SpecialEventKind kind)
        {
            var item = new ToolStripMenuItem(label)
            {
                BackColor = StudioDesignSystem.Deck,
                ForeColor = StudioDesignSystem.Frost
            };
            item.Click += delegate
            {
                SelectedFilterKind = kind;
                SelectFilterKindRequested?.Invoke(this, EventArgs.Empty);
            };
            _selectFilterItems.Add(
                new KeyValuePair<ToolStripMenuItem, EventSelectMode.SpecialEventKind>(item, kind));
            menu.Items.Add(item);
        }

        private static Image CreateCheckIcon()
        {
            var bitmap = new Bitmap(16, 16);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (var pen = new Pen(StudioDesignSystem.PulseCyan, 2f))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.DrawLines(pen, new[]
                {
                    new Point(3, 8),
                    new Point(7, 12),
                    new Point(13, 4)
                });
            }
            return bitmap;
        }

        public void SetZoomPercent(int percent)
        {
            string text = percent + "%";
            if (_zoomButton.Text != text)
            {
                _zoomButton.Text = text;
            }
        }

        public void RequestWorkspace(StudioWorkspacePreset preset)
        {
            WorkspaceRequested?.Invoke(this, new StudioWorkspaceRequestedEventArgs(preset));
        }

        private ContextMenuStrip BuildWorkspaceMenu()
        {
            var menu = new ContextMenuStrip
            {
                BackColor = StudioDesignSystem.Deck,
                Font = StudioDesignSystem.BodyFont(9f),
                ForeColor = StudioDesignSystem.Frost,
                ShowImageMargin = false
            };
            menu.Renderer = new StudioToolStripRenderer(false);
            AddWorkspaceItem(menu, "EDITING", StudioWorkspacePreset.Editing);
            AddWorkspaceAction(menu, "PREVIEW", delegate
            {
                PreviewRequested?.Invoke(this, EventArgs.Empty);
            });
            AddWorkspaceItem(menu, "COMPACT", StudioWorkspacePreset.Compact);
            return menu;
        }

        private void AddWorkspaceItem(
            ContextMenuStrip menu,
            string label,
            StudioWorkspacePreset preset)
        {
            AddWorkspaceAction(menu, label, delegate { RequestWorkspace(preset); });
        }

        private static void AddWorkspaceAction(
            ContextMenuStrip menu,
            string label,
            EventHandler onClick)
        {
            var item = new ToolStripMenuItem(label)
            {
                BackColor = StudioDesignSystem.Deck,
                ForeColor = StudioDesignSystem.Frost
            };
            item.Click += onClick;
            menu.Items.Add(item);
        }

        private static Button CreateRailButton(string text)
        {
            Button button = StudioDesignSystem.CreateDeckButton(text);
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.MinimumSize = new Size(0, 28);
            button.Margin = new Padding(2, 3, 2, 3);
            return button;
        }

        private Button CreateIconButton(Image image, string toolTipText)
        {
            if (image != null)
            {
                _ownedImages.Add(image);
            }
            Button button = StudioDesignSystem.CreateDeckButton(string.Empty);
            button.Height = 28;
            button.Margin = new Padding(2, 3, 2, 3);
            button.Width = 32;
            button.Image = image;
            button.ImageAlign = ContentAlignment.MiddleCenter;
            _toolTip.SetToolTip(button, toolTipText);
            return button;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StudioLocale.LanguageChanged -= StudioLocale_LanguageChanged;
                foreach (var pair in _selectFilterItems)
                {
                    pair.Key.Image = null;
                }
                _selectFilterItems.Clear();

                if (_openButton != null) _openButton.Image = null;
                if (_saveButton != null) _saveButton.Image = null;
                if (_saveAsButton != null) _saveAsButton.Image = null;
                if (_undoButton != null) _undoButton.Image = null;
                if (_redoButton != null) _redoButton.Image = null;
                if (_followButton != null) _followButton.Image = null;
                if (_selectFilterButton != null) _selectFilterButton.Image = null;
                if (_selectFilterMenuButton != null) _selectFilterMenuButton.Image = null;

                _workspaceMenu?.Dispose();
                _selectFilterMenu?.Dispose();
                _toolTip?.Dispose();
                _selectFilterCheckIcon?.Dispose();

                for (int i = 0; i < _ownedImages.Count; i++)
                {
                    _ownedImages[i].Dispose();
                }
                _ownedImages.Clear();
            }
            base.Dispose(disposing);
        }

        private static void StyleSegment(Button button, bool active)
        {
            button.BackColor = active ? StudioDesignSystem.Selected : StudioDesignSystem.Lift;
            button.ForeColor = active ? StudioDesignSystem.PulseCyan : StudioDesignSystem.Muted;
            button.FlatAppearance.BorderColor = active
                ? StudioDesignSystem.PulseCyan
                : StudioDesignSystem.Border;
        }
    }
}
