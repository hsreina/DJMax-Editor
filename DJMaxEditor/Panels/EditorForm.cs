using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using DJMaxEditor.Controls.VerticalEditor;
using DJMaxEditor.Editor;
using DJMaxEditor.Panels;
using DJMaxEditor.UI;
using WeifenLuo.WinFormsUI.Docking;

namespace DJMaxEditor 
{
    public partial class EditorForm : DockContent 
    {
        private readonly Panel _surfaceHost;
        private readonly EmptyWorkspaceControl _emptyWorkspace;
        private readonly LegacyEditorSurfaceAdapter _legacySurface;
        private readonly VerticalChartSurface _verticalSurface;
        private EditorDocumentContext _document;
        private string _documentStatusText = "NO DOCUMENT";

        public string Title {
            get {
                return this.Text;
            }
            set {
                this.Text = value;
            }
        }

        public EditorForm()
        {
            InitializeComponent();

            Controls.Remove(editorControl1);
            _surfaceHost = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = StudioDesignSystem.Void
            };
            _emptyWorkspace = new EmptyWorkspaceControl();
            _emptyWorkspace.OpenRequested += delegate
            {
                if (OpenRequested != null) OpenRequested(this, EventArgs.Empty);
            };

            _legacySurface = new LegacyEditorSurfaceAdapter(editorControl1);
            _verticalSurface = new VerticalChartSurface();
            editorControl1.ViewSettingsChanged += EditorControl_ViewSettingsChanged;
            _verticalSurface.ZoomChanged += delegate { ActiveZoomChanged?.Invoke(this, EventArgs.Empty); };
            SyncSurfaceSettings();
            PrepareSurface(_legacySurface);
            PrepareSurface(_verticalSurface);

            Controls.Add(_emptyWorkspace);
            Controls.Add(_surfaceHost);

            ActiveSurface = _legacySurface;
            ShowActiveSurface();
        }

        public IEditorSurface ActiveSurface { get; private set; }

        public EditorDocumentContext Document
        {
            get { return _document; }
        }

        public event EventHandler OpenRequested;
        public event EventHandler ActiveSurfaceChanged;
        public event EventHandler ActiveZoomChanged;

        public bool IsHorizontalSurfaceActive
        {
            get { return object.ReferenceEquals(ActiveSurface, _legacySurface); }
        }

        public bool IsLegacySurfaceActive
        {
            get { return IsHorizontalSurfaceActive; }
        }

        public bool IsVerticalSurfaceActive
        {
            get { return object.ReferenceEquals(ActiveSurface, _verticalSurface); }
        }

        public EditorSurfaceKind ActiveSurfaceKind
        {
            get
            {
                return IsVerticalSurfaceActive
                    ? EditorSurfaceKind.VerticalVsrg
                    : EditorSurfaceKind.Horizontal;
            }
        }

        public VerticalChartSurface VerticalSurface
        {
            get { return _verticalSurface; }
        }

        /// <summary>
        /// Zoom of the active surface relative to its own default (1.0 = default zoom).
        /// </summary>
        public float ActiveZoomFactor
        {
            get
            {
                if (IsVerticalSurfaceActive)
                {
                    return (float)(_verticalSurface.TimeZoom / VerticalEditorLayout.DefaultPixelsPerVirtualTick);
                }
                return editorControl1.GetZoom() / EditorControl.DefaultZoom;
            }
        }

        public void ResetActiveZoom()
        {
            if (IsVerticalSurfaceActive)
            {
                _verticalSurface.TrySetTimeZoom((float)VerticalEditorLayout.DefaultPixelsPerVirtualTick);
            }
            else
            {
                editorControl1.SetZoom(EditorControl.DefaultZoom);
            }
        }

        public string DocumentStatusText
        {
            get { return _documentStatusText; }
        }

        public EditorControl Editor 
        {
            get
            {
                return editorControl1;
            }
        }

        public string[] EventThemeNames
        {
            get
            {
                return editorControl1.EventsThemeList
                    .Select(theme => theme.GetName())
                    .ToArray();
            }
        }

        public string[] ZoneThemeNames
        {
            get
            {
                return editorControl1.ZonesThemeList
                    .Select(theme => theme.GetName())
                    .ToArray();
            }
        }

        public string ActiveEventThemeName
        {
            get
            {
                return editorControl1.CurrentEventsTheme == null
                    ? string.Empty
                    : editorControl1.CurrentEventsTheme.GetName();
            }
        }

        public string ActiveZoneThemeName
        {
            get
            {
                return editorControl1.CurrentZonesTheme == null
                    ? string.Empty
                    : editorControl1.CurrentZonesTheme.GetName();
            }
        }

        public int QuantizeDivision
        {
            get { return editorControl1.NoteValue; }
        }

        public bool SetEventTheme(string name)
        {
            var theme = editorControl1.EventsThemeList.FirstOrDefault(
                candidate => string.Equals(
                    candidate.GetName(),
                    name,
                    StringComparison.OrdinalIgnoreCase));
            if (theme == null)
                return false;
            editorControl1.CurrentEventsTheme = theme;
            return true;
        }

        public bool SetZoneTheme(string name)
        {
            var theme = editorControl1.ZonesThemeList.FirstOrDefault(
                candidate => string.Equals(
                    candidate.GetName(),
                    name,
                    StringComparison.OrdinalIgnoreCase));
            if (theme == null)
                return false;
            editorControl1.CurrentZonesTheme = theme;
            return true;
        }

        public void SetQuantizeDivision(int division)
        {
            editorControl1.NoteValue = Math.Max(1, division);
        }

        public void Bind(EditorDocumentContext document)
        {
            if (document == null) throw new ArgumentNullException("document");
            _document = document;
            ActiveSurface.Bind(document);
            _emptyWorkspace.Visible = false;
            UpdateDocumentStatus();
        }

        public void SwitchSurface(EditorSurfaceKind kind)
        {
            IEditorSurface requested = kind == EditorSurfaceKind.VerticalVsrg
                ? (IEditorSurface)_verticalSurface
                : _legacySurface;
            if (object.ReferenceEquals(ActiveSurface, requested))
            {
                return;
            }

            EditorViewState state = ActiveSurface.CaptureViewState();
            ActiveSurface = requested;
            if (_document != null)
            {
                ActiveSurface.Bind(_document);
                ActiveSurface.RestoreViewState(state);
            }
            SyncSurfaceSettings();
            ShowActiveSurface();
            UpdateDocumentStatus();
            if (ActiveSurfaceChanged != null) ActiveSurfaceChanged(this, EventArgs.Empty);
        }

        private void EditorForm_Resize(object sender, EventArgs e) 
        {
            if (ActiveSurface != null)
            {
                ActiveSurface.InvalidateView();
            }
        }

        private void EditorControl_ViewSettingsChanged(object sender, EventArgs e)
        {
            SyncSurfaceSettings();
            ActiveZoomChanged?.Invoke(this, EventArgs.Empty);
        }

        private void SyncSurfaceSettings()
        {
            _verticalSurface.QuantizeDivision = editorControl1.NoteValue;
            _verticalSurface.EventTheme = editorControl1.CurrentEventsTheme;
            _verticalSurface.FollowPlayback =
                editorControl1.FollowTracksProgressWhilePlaying;
            _verticalSurface.IsPlaybackActive = editorControl1.IsPlayerPlaying;
            _verticalSurface.InvalidateView();
        }

        public void SelectAll()
        {
            if (IsLegacySurfaceActive)
            {
                editorControl1.SelectAll();
            }
            else if (IsVerticalSurfaceActive)
            {
                _verticalSurface.SelectAll();
            }
        }

        public void Deselect()
        {
            if (IsLegacySurfaceActive)
            {
                editorControl1.Deselect();
            }
            else if (IsVerticalSurfaceActive)
            {
                _verticalSurface.Deselect();
            }
        }

        public void InverseSelection()
        {
            if (IsLegacySurfaceActive)
            {
                editorControl1.InverseSelection();
            }
            else if (IsVerticalSurfaceActive)
            {
                _verticalSurface.InverseSelection();
            }
        }

        private void PrepareSurface(IEditorSurface surface)
        {
            surface.View.Dock = DockStyle.Fill;
            surface.View.Visible = false;
            _surfaceHost.Controls.Add(surface.View);
        }

        private void ShowActiveSurface()
        {
            _legacySurface.View.Visible = IsHorizontalSurfaceActive;
            _verticalSurface.View.Visible = IsVerticalSurfaceActive;
            ActiveSurface.View.BringToFront();
        }

        private void UpdateDocumentStatus()
        {
            if (_document == null)
            {
                _documentStatusText = "NO DOCUMENT";
                return;
            }

            string source = !string.IsNullOrWhiteSpace(_document.Capabilities.GameDisplayName)
                ? _document.Capabilities.GameDisplayName
                : (_document.Capabilities.SourceFormat.HasValue
                    ? _document.Capabilities.SourceFormat.Value.ToString()
                    : "Unknown format");
            string encryption = _document.Capabilities.IsEncrypted
                ? " | encrypted source, decrypted in memory"
                : string.Empty;
            string surface = IsVerticalSurfaceActive ? "VERTICAL" : "HORIZONTAL";
            _documentStatusText = source + encryption + " | " + surface + " | " +
                _document.Capabilities.StatusLabel;
        }
    }
}
