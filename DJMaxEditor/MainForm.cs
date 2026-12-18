// #define ENABLE_EVENT_FORM

using System;
using System.Linq;
using System.Windows.Forms;
using System.IO;
using WeifenLuo.WinFormsUI.Docking;
using System.Threading;
using System.Diagnostics;
using System.Globalization;
using DJMaxEditor.Undo.Action;
using DJMaxEditor.PropertyLayer;
using DJMaxEditor.Controls.Editor.Renderers.Events;
using DJMaxEditor.DJMax;
using System.Collections.Generic;
using DJMaxEditor.Panels;
using DJMaxEditor.Files;
using DJMaxEditor.Controls.Editor.Renderers.Zones;
using DJMaxEditor.Files.pt;
using DJMaxEditor.Files.bytes;
using DJMaxEditor.Files.bms;
using DJMaxEditor.Files.Cyclon;
using DJMaxEditor.Editor;
using DJMaxEditor.Editor.Commands;
using DJMaxEditor.Preview;
using DJMaxEditor.UI;
using DJMaxEditor.Video;

namespace DJMaxEditor
{
    public partial class MainForm : Form
    {
        #region public defs

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (!IsTextEntryFocused())
            {
                if (keyData == (Keys.Control | Keys.NumPad0))
                {
                    if (m_editorForm != null && !m_editorForm.IsDisposed)
                    {
                        m_editorForm.ResetActiveZoom();
                        return true;
                    }
                }
                string disabledExplanation;
                if (m_commands.TryExecuteShortcut(
                    keyData, GetActiveCommandContext(), out disabledExplanation))
                {
                    return true;
                }
                if (!string.IsNullOrEmpty(disabledExplanation))
                {
                    SetStudioStatus(disabledExplanation);
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private StudioCommandContext GetActiveCommandContext()
        {
            StudioCommandContext context = StudioCommandContext.Global |
                StudioCommandContext.Timeline |
                StudioCommandContext.Playback;
            if (_documentContext != null)
            {
                context |= StudioCommandContext.Document;
                if (_documentContext.Selection.Count > 0)
                {
                    context |= StudioCommandContext.Selection;
                }
            }
            return context;
        }

        private bool IsTextEntryFocused()
        {
            Control focused = this;
            while (focused != null)
            {
                Control child = focused.Controls
                    .Cast<Control>()
                    .FirstOrDefault(control => control.ContainsFocus);
                if (child == null) break;
                focused = child;
            }

            return focused is TextBoxBase ||
                focused is ComboBox ||
                (focused is StudioDropdown dropdown && (dropdown.Editable || dropdown.DroppedDown)) ||
                focused is NumericUpDown ||
                focused is DataGridView;
        }

        private void UpdateAttributesBinding(EventData eventData)
        {
            if (m_propertiesForm == null || m_propertiesForm.IsDisposed)
            {
                return;
            }
            if (eventData == null)
            {
                m_propertiesForm.PropertyObject = null;
                return;
            }

            switch (eventData.EventType)
            {
                case EventType.Note:
                    {
                        m_propertiesForm.PropertyObject = new NoteEventPropertiesLayer(eventData, _documentContext?.Edits);
                    }
                    break;
                case EventType.Volume:
                    {
                        m_propertiesForm.PropertyObject = new VolumeEventPropertiesLayer(eventData, _documentContext?.Edits);
                    }
                    break;
                case EventType.Tempo:
                    {
                        m_propertiesForm.PropertyObject = new TempoEventPropertiesLayer(eventData, _documentContext?.Edits);
                    }
                    break;
                case EventType.Beat:
                    {
                        m_propertiesForm.PropertyObject = new BeatEventPropertiesLayer(eventData, _documentContext?.Edits);
                    }
                    break;
                default:
                    m_propertiesForm.PropertyObject = null;
                    break;
            }

        }

        public void Editor_OnSelectItem(object sender, EventData[] selectedItems)
        {
            bool hasProps = m_propertiesForm != null && !m_propertiesForm.IsDisposed;
            bool hasAudio = m_audioList != null && !m_audioList.IsDisposed && m_audioList.List != null;

            if (null == selectedItems || selectedItems.Length < 1)
            {
                m_selectedEvent = null;
                if (hasProps) m_propertiesForm.PropertyObject = null;
                if (hasAudio) m_audioList.List.ClearSelection();
                return;
            }

            if (selectedItems.Length > 1)
            {
                m_selectedEvent = null;

                if (_documentContext != null &&
                    selectedItems.All(item => item.EventType == EventType.Note))
                {
                    if (hasProps)
                    {
                        m_propertiesForm.PropertyObject = new MultiNotePropertiesLayer(
                            selectedItems,
                            _documentContext.Edits);
                    }

                    InstrumentData sharedInstrument = selectedItems[0].Instrument;
                    if (selectedItems.All(item => object.ReferenceEquals(item.Instrument, sharedInstrument)))
                    {
                        SelectInstrumentRow(sharedInstrument);
                    }
                    else if (hasAudio)
                    {
                        m_audioList.List.ClearSelection();
                    }
                    RevealInspectorTab();
                }
                else if (_documentContext != null &&
                    selectedItems.All(item => item.EventType == EventType.Volume))
                {
                    if (hasProps)
                    {
                        m_propertiesForm.PropertyObject = new MultiVolumePropertiesLayer(
                            selectedItems,
                            _documentContext.Edits);
                    }
                    if (hasAudio) m_audioList.List.ClearSelection();
                }
                else if (_documentContext != null &&
                    selectedItems.All(item => item.EventType == EventType.Tempo))
                {
                    if (hasProps)
                    {
                        m_propertiesForm.PropertyObject = new MultiTempoPropertiesLayer(
                            selectedItems,
                            _documentContext.Edits);
                    }
                    if (hasAudio) m_audioList.List.ClearSelection();
                }
                else if (_documentContext != null &&
                    selectedItems.All(item => item.EventType == EventType.Beat))
                {
                    if (hasProps)
                    {
                        m_propertiesForm.PropertyObject = new MultiBeatPropertiesLayer(
                            selectedItems,
                            _documentContext.Edits);
                    }
                    if (hasAudio) m_audioList.List.ClearSelection();
                }
                else
                {
                    if (hasProps) m_propertiesForm.PropertyObject = null;
                    if (hasAudio) m_audioList.List.ClearSelection();
                }
                return;
            }

            var firstEvent = m_selectedEvent = selectedItems[0];
            UpdateAttributesBinding(firstEvent);

            // Check the selected note instrument
            SelectInstrumentRow(firstEvent.Instrument);

            if (firstEvent.EventType == EventType.Note)
            {
                RevealInspectorTab();
            }
        }

        /// <summary>
        /// Bring the Inspector dock tab to the front without stealing keyboard focus
        /// from the chart editor (so shortcuts keep working after a note click).
        /// </summary>
        private void RevealInspectorTab()
        {
            if (m_propertiesForm == null || m_propertiesForm.IsDisposed)
            {
                return;
            }

            if (m_propertiesForm.DockPanel == null)
            {
                m_propertiesForm.Show(dockPanel);
                return;
            }

            if (m_propertiesForm.IsHidden)
            {
                m_propertiesForm.Show(dockPanel);
            }

            if (m_propertiesForm.Pane != null)
            {
                m_propertiesForm.Pane.ActiveContent = m_propertiesForm;
            }
        }

        private void SelectInstrumentRow(InstrumentData instrumentData)
        {
            if (m_audioList == null || m_audioList.IsDisposed || m_audioList.List == null)
            {
                return;
            }
            // Highlighting the Sounds row for a note selection must not be treated as the
            // user picking a new instrument (SelectionChanged would rewrite the note).
            _suppressAudioListInstrumentApply = true;
            try
            {
                if (instrumentData != null)
                {
                    var row = m_audioList.List.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.DataBoundItem == instrumentData);
                    // If we got something, select and move to this track
                    if (row != null && row.Visible)
                    {
                        row.Selected = true;
                        m_audioList.List.FirstDisplayedScrollingRowIndex = row.Index;
                    }
                }
                else
                {
                    m_audioList.List.ClearSelection();
                }
            }
            finally
            {
                _suppressAudioListInstrumentApply = false;
            }
        }

        public void NoteSelect_OnSelectData(EventData eventData)
        {
            m_currentTemplateEvent = eventData;

            if (!CanMutateThroughActiveSurface())
            {
                return;
            }

            m_editorForm.Editor.TemplateEvent = eventData;

            // if the event is a note, set it's instrument to the current selected one on the musics list
            if (eventData != null && eventData.EventType == EventType.Note)
            {

                DataGridViewSelectedRowCollection rows = m_audioList.List.SelectedRows;

                if (rows.Count > 0)
                {
                    DataGridViewRow selectedRow = rows[0];

                    if (selectedRow != null)
                    {
                        eventData.Instrument = selectedRow.DataBoundItem as InstrumentData;
                    }
                }

            }

        }

        public void Editor_OnRequestEvent(byte index)
        {
            m_notes.SelectEvent(index);
        }

        public void AudioList_onInstrumentChanged(object sender, InstrumentData instrumentData, string filename)
        {
            if (!CanMutateThroughActiveSurface())
            {
                Logs.Write("Instrument replacement is unavailable on the active read-only editor surface.");
                return;
            }

            bool res = m_audioPlayer.LoadSound(instrumentData.InsNum, filename, 0);
            if (!res)
            {
                Logs.Write("Failed to load sound {0} - {1}", instrumentData.InsNum, instrumentData.Name);
            }
            else
            {
                m_undoManager.ExecAction(
                    new RenameInstrumentEventAction(instrumentData, Path.GetFileName(filename))
                );

                ApplyLoadedAudioTail(_documentContext?.Model, _activeDocument);
                //instrumentData.Name = Path.GetFileName(filename);
            }
        }

        public MainForm() : this(null)
        {
        }

        public MainForm(string[] startupFiles)
        {
            _startupFiles = startupFiles;

            InitializeComponent();

            _saveHandler = new SaveHandler();
            _saveHandler.Register(new PTSaveFile());
            _saveHandler.Register(new TQSaveFile());
            _saveHandler.Register(new BMESaveFile());
            _saveHandler.Register(new BmsonSaveFile());
            _saveHandler.Register(new DJMaxEditor.Files.Tech.TechSaveFile());
            _saveHandler.Register(new DJMaxEditor.Files.Ez2On.EzffSaveFile());

            _loadHandler = new LoadHandler();
            _loadHandler.Register(new PTOpenFile());
            _loadHandler.Register(new TQOpenFile());
            _loadHandler.Register(new CyclonXmlOpenFile());
            _loadHandler.Register(new BmsOpenFile());
            _loadHandler.Register(new DJMaxEditor.Files.Tech.TechOpenFile());
            _loadHandler.Register(new DJMaxEditor.Files.Ez2On.EzffOpenFile());

            if (m_editorForm == null || m_editorForm.IsDisposed)
            {
                return;
            }
            var editor = m_editorForm.Editor;

            var audioList = this.m_audioList = new AudioListForm();
            audioList.OnPlayPressed += this.AudioList_onPlayPressed;
            audioList.OnStopPressed += this.AudioList_onStopPressed;
            audioList.OnInstrumentChanged += this.AudioList_onInstrumentChanged;

            Logs.OnLogWrite += this.Logs_OnWrite;

            m_deserializeDockContent = new DeserializeDockContent(GetContentFromPersistString);
            
            m_notes = new NoteSelectForm(editor.EventsRenderer);

            m_homeForm.CloseButton = false;
            m_homeForm.CloseButtonVisible = false;
            WireEditorForm(m_homeForm);

            m_notes.OnSelectDataEvent += NoteSelect_OnSelectData;

            m_audioList.List.SelectionChanged += AudioList_selectionChanged;

            var eventsThemeList = editor.EventsThemeList;
            var currentTheme = editor.CurrentEventsTheme;
            string savedSkin = FeatureFlags.EditorNoteSkin;
            if (!string.IsNullOrWhiteSpace(savedSkin))
            {
                var matchedSaved = eventsThemeList.FirstOrDefault(t =>
                    string.Equals(t.GetName(), savedSkin, StringComparison.OrdinalIgnoreCase));
                if (matchedSaved != null)
                {
                    currentTheme = matchedSaved;
                }
            }

            m_noteSkinListBox = new StudioPopupListBox
            {
                Font = StudioTheme.BodyFont(8.75f)
            };
            PopulateNoteSkinListBox(eventsThemeList, currentTheme);

            var noteSkinHost = new ToolStripControlHost(m_noteSkinListBox)
            {
                AutoSize = false,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                Size = m_noteSkinListBox.Size
            };
            var noteSkinDropDown = new ToolStripDropDown
            {
                AutoSize = true,
                BackColor = StudioDesignSystem.Border,
                Padding = new Padding(1),
                Margin = Padding.Empty,
                DropShadowEnabled = false
            };
            noteSkinDropDown.Items.Add(noteSkinHost);
            ThemeDropDownButton.DropDown = noteSkinDropDown;
            m_noteSkinListBox.AttachWheelFilter(noteSkinDropDown);

            long noteSkinClosedBySelfMs = 0;
            noteSkinDropDown.Closing += delegate(object s, ToolStripDropDownClosingEventArgs ev)
            {
                if (ev.CloseReason == ToolStripDropDownCloseReason.AppClicked ||
                    ev.CloseReason == ToolStripDropDownCloseReason.AppFocusChange)
                {
                    ToolStrip ownerStrip = ThemeDropDownButton.Owner;
                    if (ownerStrip != null && !ownerStrip.IsDisposed && ownerStrip.IsHandleCreated)
                    {
                        System.Drawing.Point pt = ownerStrip.PointToClient(Cursor.Position);
                        if (ThemeDropDownButton.Bounds.Contains(pt))
                        {
                            noteSkinClosedBySelfMs = (System.Diagnostics.Stopwatch.GetTimestamp() * 1000L) /
                                System.Diagnostics.Stopwatch.Frequency;
                        }
                    }
                }
            };
            noteSkinDropDown.Opening += delegate(object s, System.ComponentModel.CancelEventArgs ev)
            {
                long nowMs = (System.Diagnostics.Stopwatch.GetTimestamp() * 1000L) /
                    System.Diagnostics.Stopwatch.Frequency;
                if (noteSkinClosedBySelfMs > 0 && (nowMs - noteSkinClosedBySelfMs) < 400)
                {
                    noteSkinClosedBySelfMs = 0;
                    ev.Cancel = true;
                }
                else
                {
                    noteSkinClosedBySelfMs = 0;
                }
            };

            m_noteSkinListBox.EntryActivated += delegate(object s, StudioPopupListBox.EntryEventArgs ev)
            {
                var chosen = ev.Entry?.Tag as IEventRenderer;
                if (chosen != null)
                {
                    FeatureFlags.SetEditorNoteSkin(chosen.GetName());
                    ApplyEventsTheme(chosen);
                    SyncSkinSetToGameplayPreview(chosen);
                }
                noteSkinDropDown.Close();
            };
            m_noteSkinListBox.CancelRequested += delegate
            {
                noteSkinDropDown.Close();
            };
            noteSkinDropDown.Opened += delegate
            {
                m_noteSkinListBox.ScrollActiveIntoView();
                m_noteSkinListBox.Focus();
            };

            if (currentTheme != null)
            {
                ApplyEventsTheme(currentTheme);
            }

            var zonesThemeList = editor.ZonesThemeList;
            var currentZoneTheme = editor.CurrentZonesTheme;
            foreach (var theme in zonesThemeList)
            {
                ToolStripMenuItem toolStripMenuItem = new ToolStripMenuItem(theme.GetName());
                zoneRendererToolStripDropDownButton.DropDownItems.Add(toolStripMenuItem);

                if (currentZoneTheme != theme)
                {
                    continue;
                }

                toolStripMenuItem.Checked = true;
                ApplyZonesTheme(theme);
            }

            var eventDisplayModes = GetAll<EventDisplayMode>();

            var currentEventDisplayMode = editor.EventDisplayMode;
            foreach (var eventDisplayMode in eventDisplayModes)
            {
                var mode = (EventDisplayMode)eventDisplayMode.Key;
                var toolStripMenuItem = new ToolStripMenuItem(FormatEventDisplayModeLabel(mode))
                {
                    Tag = mode
                };
                eventDisplayModeToolStripDropDownButton.DropDownItems.Add(toolStripMenuItem);

                if (mode != currentEventDisplayMode)
                {
                    continue;
                }
                toolStripMenuItem.Checked = true;
                eventDisplayModeToolStripDropDownButton.Text = FormatEventDisplayModeLabel(mode);
            }

            ApplyStudioShell();
            RegisterStudioCommands();
            dockPanel.ActiveDocumentChanged += delegate { ActivateDockedDocument(); };
            AllowDrop = true;
        }

        private void ApplyStudioShell()
        {
            StudioTheme.ApplyMainShell(this, menuStrip1, toolStrip1, dockPanel);

            m_documentRail = new StudioDocumentRail();
            m_statusRail = new StudioStatusRail();
            m_statusRail.SetPerformance("idle");
            m_documentRail.HorizontalRequested += delegate { SetEditorSurface(EditorSurfaceKind.Horizontal); };
            m_documentRail.VerticalRequested += delegate { SetEditorSurface(EditorSurfaceKind.VerticalVsrg); };
            m_documentRail.PreviewRequested += delegate { ShowGameplayPreview(); };
            m_documentRail.WorkspaceRequested += delegate(object sender, StudioWorkspaceRequestedEventArgs e)
            {
                ApplyWorkspacePreset(e.Preset);
            };
            m_documentRail.CommandPaletteRequested += delegate { ShowCommandPalette(); };
            m_documentRail.OpenRequested += delegate { openToolStripMenuItem_Click(this, EventArgs.Empty); };
            m_documentRail.SaveRequested += delegate { SaveCurrentDocument(); };
            m_documentRail.SaveAsRequested += delegate { saveAsToolStripMenuItem_Click(this, EventArgs.Empty); };
            m_documentRail.UndoRequested += delegate { undoToolStripMenuItem_Click(this, EventArgs.Empty); };
            m_documentRail.RedoRequested += delegate { redoToolStripMenuItem_Click(this, EventArgs.Empty); };
            m_documentRail.FollowPlaybackRequested += delegate
            {
                SetFollowPlayback(!m_editorForm.Editor.FollowTracksProgressWhilePlaying);
            };
            m_documentRail.SelectFilterToggleRequested += delegate
            {
                SetSelectFilter(!EventSelectMode.BoxSelectionFilterEnabled);
            };
            m_documentRail.SelectFilterKindRequested += delegate
            {
                SetSelectFilterKind(m_documentRail.SelectedFilterKind);
            };
            m_documentRail.ZoomResetRequested += delegate { m_editorForm.ResetActiveZoom(); };
            resetZoomToolStripMenuItem.ShortcutKeys = Keys.Control | Keys.D0;

            m_studioTopHost = new TableLayoutPanel
            {
                BackColor = StudioDesignSystem.Void,
                ColumnCount = 1,
                Dock = DockStyle.Top,
                Height = 120,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                RowCount = 3
            };
            m_studioTopHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            m_studioTopHost.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
            m_studioTopHost.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
            m_studioTopHost.RowStyles.Add(new RowStyle(SizeType.Absolute, 46f));

            menuStrip1.Dock = DockStyle.Fill;
            menuStrip1.Margin = Padding.Empty;
            toolStrip1.Dock = DockStyle.Fill;
            toolStrip1.Margin = Padding.Empty;
            m_documentRail.Dock = DockStyle.Fill;
            m_studioTopHost.Controls.Add(menuStrip1, 0, 0);
            m_studioTopHost.Controls.Add(m_documentRail, 0, 1);
            m_studioTopHost.Controls.Add(toolStrip1, 0, 2);
            Controls.Add(m_statusRail);
            Controls.Add(m_studioTopHost);

            toolStripButton1.AutoSize = false;
            toolStripButton1.Size = new System.Drawing.Size(38, 32);
            toolStripButton1.Margin = new Padding(0, 0, 3, 0);
            toolStripButton1.Text = "Play";

            toolStripButton2.AutoSize = false;
            toolStripButton2.Size = new System.Drawing.Size(38, 32);
            toolStripButton2.Margin = new Padding(0, 0, 8, 0);
            toolStripButton2.Text = "Stop";

            currentProgress.AutoSize = false;
            currentProgress.Width = 196;
            currentProgress.TextAlign = System.Drawing.ContentAlignment.MiddleCenter;
            currentProgress.Font = StudioTheme.MonoFont(9f);
            currentProgress.ForeColor = StudioTheme.PrimaryText;
            currentProgress.Text = "00:00.000  |  TICK 0";
            currentProgress.ToolTipText = "Click Time or TICK to jump / play from position";

            ConfigureWorkflowControl(toolStripDropDownButton1, 134);
            ConfigureWorkflowControl(ThemeDropDownButton, 182);
            ConfigureWorkflowControl(zoneRendererToolStripDropDownButton, 162);
            ConfigureWorkflowControl(eventDisplayModeToolStripDropDownButton, 118);

            toolStripDropDownButton1.Text = "Quantize  1/8";
            AddToolModeDeck();
            m_fmod.TabText = StudioLocale.T("Audio Engine", "音频引擎");

            StudioTheme.ApplyToForm(m_editorForm);
            StudioTheme.ApplyToForm(m_debugOutput);
            StudioTheme.ApplyToForm(m_audioList);
            StudioTheme.ApplyToForm(m_propertiesForm);
            StudioTheme.ApplyToForm(m_fmod);
            StudioTheme.ApplyToForm(m_notes);
            if (m_preview != null)
            {
                StudioTheme.ApplyToForm(m_preview);
            }
            StudioTheme.ApplyToForm(m_bgaPreview);
            m_gameplayPreviewMenuItem = new ToolStripMenuItem(
                "Gameplay Preview", null, delegate { ShowGameplayPreview(); });
            m_bgaPreviewMenuItem = new ToolStripMenuItem(
                "BGA Preview", null, delegate { ShowBgaPreview(); });
            windowsToolStripMenuItem.DropDownItems.Add(m_gameplayPreviewMenuItem);
            windowsToolStripMenuItem.DropDownItems.Add(m_bgaPreviewMenuItem);
            // Keep FMOD last in Window, after any items appended at runtime.
            windowsToolStripMenuItem.DropDownItems.Remove(fMODInformationsToolStripMenuItem1);
            windowsToolStripMenuItem.DropDownItems.Add(fMODInformationsToolStripMenuItem1);

            m_langEnglishItem = new ToolStripMenuItem("English", null, delegate { StudioLocale.SetLanguage(StudioLanguage.English); });
            m_langChineseItem = new ToolStripMenuItem("简体中文", null, delegate { StudioLocale.SetLanguage(StudioLanguage.Chinese); });
            m_languageMenuItem = new ToolStripMenuItem("Language / 语言");
            m_languageMenuItem.DropDownItems.Add(m_langEnglishItem);
            m_languageMenuItem.DropDownItems.Add(m_langChineseItem);
            optionsToolStripMenuItem.DropDownItems.Add(new ToolStripSeparator());
            optionsToolStripMenuItem.DropDownItems.Add(m_languageMenuItem);
            ApplyUnifiedStudioIcons();

            StudioLocale.LanguageChanged += OnMainFormLocaleChanged;
            ApplyMainFormLocale();

            if (m_editorForm != null && !m_editorForm.IsDisposed)
            {
                SetFollowPlayback(m_editorForm.Editor.FollowTracksProgressWhilePlaying);
            }
            SetSplitView(_splitViewEnabled);
            SyncSelectFilterUi();
            UpdateStudioRails();
        }

        private void AddToolModeDeck()
        {
            toolStrip1.Items.Add(new ToolStripSeparator());
            m_toolsLabel = new ToolStripLabel("TOOLS")
            {
                Font = StudioTheme.BodyFont(8.5f),
                ForeColor = StudioTheme.MutedText,
                Margin = new Padding(8, 0, 5, 0)
            };
            toolStrip1.Items.Add(m_toolsLabel);

            AddToolButton(TimelineTool.Select, "V  SELECT");
            AddToolButton(TimelineTool.Draw, "B  DRAW");
            AddToolButton(TimelineTool.Erase, "E  ERASE");
            AddToolButton(TimelineTool.Pan, "H  PAN");

            toolStrip1.Items.Add(new ToolStripSeparator());
            m_resetZoomButton = new ToolStripButton("R  RESET")
            {
                AutoSize = false,
                DisplayStyle = ToolStripItemDisplayStyle.Text,
                Font = StudioTheme.BodyFont(8.5f),
                ForeColor = StudioTheme.MutedText,
                Height = 28,
                Margin = new Padding(2, 1, 2, 1),
                Width = 68,
                ToolTipText = "Reset zoom to 100%"
            };
            m_resetZoomButton.Click += delegate { m_editorForm.ResetActiveZoom(); };
            toolStrip1.Items.Add(m_resetZoomButton);

            m_splitViewMenuItem = new ToolStripMenuItem("Split Chart Panes") { CheckOnClick = true };
            m_splitViewMenuItem.Click += delegate { SetSplitView(m_splitViewMenuItem.Checked); };

            m_docSplitMenuItem = new ToolStripMenuItem("Dual Chart View") { CheckOnClick = true };
            m_docSplitMenuItem.Click += delegate { SetDocumentSplit(m_docSplitMenuItem.Checked); };

            m_viewMenuButton = new ToolStripDropDownButton("VIEW")
            {
                AutoSize = false,
                DisplayStyle = ToolStripItemDisplayStyle.Text,
                Font = StudioTheme.BodyFont(8.5f),
                ForeColor = StudioTheme.MutedText,
                Height = 28,
                Margin = new Padding(2, 1, 2, 1),
                Width = 74,
                ToolTipText = "Split chart panes or compare two charts"
            };
            m_viewMenuButton.DropDownItems.Add(m_splitViewMenuItem);
            m_viewMenuButton.DropDownItems.Add(m_docSplitMenuItem);
            AttachMenuIcon(m_splitViewMenuItem, StudioMenuIcon.SplitHorizontal);
            AttachMenuIcon(m_docSplitMenuItem, StudioMenuIcon.DualView);
            StudioTheme.StyleDropDown(m_viewMenuButton.DropDown);
            toolStrip1.Items.Add(m_viewMenuButton);

            SetActiveTool(TimelineTool.Select);
        }

        private readonly List<System.Drawing.Image> m_ownedMenuIcons = new List<System.Drawing.Image>();
        private readonly List<ToolStripItem> m_ownedMenuIconItems = new List<ToolStripItem>();
        private System.Drawing.Image m_toolbarPlayIcon;
        private System.Drawing.Image m_toolbarPauseIcon;
        private System.Drawing.Image m_menuPlayIcon;
        private System.Drawing.Image m_menuPauseIcon;

        private System.Drawing.Bitmap CreateOwnedIcon(StudioMenuIcon icon, int size = 16)
        {
            int dpi = StudioTheme.GetControlDpi(this);
            int scaled = StudioDesignSystem.Scale(size, dpi);
            System.Drawing.Bitmap bmp = StudioTheme.CreateMenuIcon(icon, scaled);
            m_ownedMenuIcons.Add(bmp);
            return bmp;
        }

        private void AttachMenuIcon(ToolStripItem item, StudioMenuIcon icon, int size = 16)
        {
            if (item == null)
            {
                return;
            }
            StudioTheme.BindMenuIcon(item, icon);
            item.Image = CreateOwnedIcon(icon, size);
            m_ownedMenuIconItems.Add(item);
        }

        private void ApplyUnifiedStudioIcons()
        {
            // File
            AttachMenuIcon(openToolStripMenuItem, StudioMenuIcon.Open);
            AttachMenuIcon(saveToolStripMenuItem, StudioMenuIcon.Save);
            AttachMenuIcon(saveAsToolStripMenuItem, StudioMenuIcon.SaveAs);
            AttachMenuIcon(exitToolStripMenuItem, StudioMenuIcon.Exit);

            // Edit
            AttachMenuIcon(undoToolStripMenuItem, StudioMenuIcon.Undo);
            AttachMenuIcon(redoToolStripMenuItem, StudioMenuIcon.Redo);
            AttachMenuIcon(findNotesToolStripMenuItem, StudioMenuIcon.Find);

            // Select
            AttachMenuIcon(allToolStripMenuItem, StudioMenuIcon.SelectAll);
            AttachMenuIcon(deselectToolStripMenuItem, StudioMenuIcon.Deselect);
            AttachMenuIcon(inverseToolStripMenuItem, StudioMenuIcon.Inverse);
            AttachMenuIcon(boxSelectFilterToolStripMenuItem, StudioMenuIcon.Filter);
            AttachMenuIcon(boxSelectFilterVolumeToolStripMenuItem, StudioMenuIcon.FilterVolume);
            AttachMenuIcon(boxSelectFilterTempoToolStripMenuItem, StudioMenuIcon.FilterTempo);
            AttachMenuIcon(boxSelectFilterBeatToolStripMenuItem, StudioMenuIcon.FilterBeat);
            AttachMenuIcon(boxSelectFilterVideoStartToolStripMenuItem, StudioMenuIcon.FilterVideo);

            // Options
            AttachMenuIcon(follwTrackPrgressToolStripMenuItem, StudioMenuIcon.FollowScroll);
            AttachMenuIcon(m_languageMenuItem, StudioMenuIcon.Language);
            AttachMenuIcon(m_langEnglishItem, StudioMenuIcon.LangEn);
            AttachMenuIcon(m_langChineseItem, StudioMenuIcon.LangZh);

            // Controls (cache Play & Pause icons so playback state toggles stay in Studio vector style)
            m_toolbarPlayIcon = CreateOwnedIcon(StudioMenuIcon.PlayPause, 18);
            m_toolbarPauseIcon = CreateOwnedIcon(StudioMenuIcon.Pause, 18);
            m_menuPlayIcon = CreateOwnedIcon(StudioMenuIcon.PlayPause, 16);
            m_menuPauseIcon = CreateOwnedIcon(StudioMenuIcon.Pause, 16);
            if (playPauseToolStripMenuItem != null)
            {
                StudioTheme.BindMenuIcon(playPauseToolStripMenuItem, StudioMenuIcon.PlayPause);
                playPauseToolStripMenuItem.Image = m_menuPlayIcon;
            }
            AttachMenuIcon(stopToolStripMenuItem, StudioMenuIcon.Stop);
            if (toolStripButton1 != null)
            {
                StudioTheme.BindMenuIcon(toolStripButton1, StudioMenuIcon.PlayPause);
                toolStripButton1.Image = m_toolbarPlayIcon;
            }
            AttachMenuIcon(toolStripButton2, StudioMenuIcon.Stop, 18);

            // Views
            AttachMenuIcon(resetZoomToolStripMenuItem, StudioMenuIcon.ResetZoom);

            // Window
            AttachMenuIcon(propertiesToolStripMenuItem1, StudioMenuIcon.Properties);
            AttachMenuIcon(debugOutpuToolStripMenuItem, StudioMenuIcon.OutputLog);
            AttachMenuIcon(notesToolStripMenuItem1, StudioMenuIcon.NotesPalette);
            AttachMenuIcon(soundsToolStripMenuItem1, StudioMenuIcon.SoundsList);
            AttachMenuIcon(eventsToolStripMenuItem, StudioMenuIcon.EventsTable);
            AttachMenuIcon(m_gameplayPreviewMenuItem, StudioMenuIcon.GameplayPreview);
            AttachMenuIcon(m_bgaPreviewMenuItem, StudioMenuIcon.BgaPreview);
            AttachMenuIcon(fMODInformationsToolStripMenuItem1, StudioMenuIcon.AudioEngine);

            // Help
            AttachMenuIcon(aboutToolStripMenuItem, StudioMenuIcon.About);

            // Row 2 command bar workflow dropdowns (18x18 matching Row 1 StudioDocumentRail)
            AttachMenuIcon(toolStripDropDownButton1, StudioMenuIcon.Quantize, 18);
            AttachMenuIcon(ThemeDropDownButton, StudioMenuIcon.SkinTheme, 18);
            AttachMenuIcon(zoneRendererToolStripDropDownButton, StudioMenuIcon.LaneGuide, 18);
            AttachMenuIcon(eventDisplayModeToolStripDropDownButton, StudioMenuIcon.DisplayMode, 18);
        }

        private void AddToolButton(TimelineTool tool, string text)
        {
            var button = new ToolStripButton(text)
            {
                AutoSize = false,
                CheckOnClick = false,
                DisplayStyle = ToolStripItemDisplayStyle.Text,
                Font = StudioTheme.BodyFont(8.5f),
                ForeColor = StudioTheme.MutedText,
                Height = 28,
                Margin = new Padding(2, 1, 2, 1),
                Width = text.Length > 8 ? 78 : 70
            };
            button.Click += delegate { SetActiveTool(tool); };
            m_toolButtons.Add(tool, button);
            toolStrip1.Items.Add(button);
        }

        private void RegisterStudioCommands()
        {
            m_commands.Register(new StudioCommand(
                "application.command-palette", "Open command palette", "Application",
                Keys.Control | Keys.K, StudioCommandContext.Global,
                () => true, () => string.Empty, ShowCommandPalette,
                "打开命令面板", "应用"));
            m_commands.Register(new StudioCommand(
                "document.open", "Open chart", "Document", Keys.Control | Keys.O,
                StudioCommandContext.Global, () => true, () => string.Empty,
                () => openToolStripMenuItem_Click(this, EventArgs.Empty),
                "打开谱面", "文档"));
            m_commands.Register(new StudioCommand(
                "document.save", "Save chart", "Document", Keys.Control | Keys.S,
                StudioCommandContext.Document, () => _documentContext != null,
                () => StudioLocale.T("Open a chart before saving.", "请先打开谱面再保存。"),
                () => SaveCurrentDocument(),
                "保存谱面", "文档"));
            m_commands.Register(new StudioCommand(
                "document.save-as", "Save chart as", "Document", Keys.Control | Keys.Shift | Keys.S,
                StudioCommandContext.Document, () => _documentContext != null,
                () => StudioLocale.T("Open a chart before saving.", "请先打开谱面再保存。"),
                () => saveAsToolStripMenuItem_Click(this, EventArgs.Empty),
                "谱面另存为", "文档"));
            m_commands.Register(new StudioCommand(
                "transport.play-pause", "Play or pause", "Playback", Keys.Space,
                StudioCommandContext.Global, () => true, () => string.Empty,
                () => toolStripButton1_Click(this, EventArgs.Empty),
                "播放 / 暂停", "播放"));
            m_commands.Register(new StudioCommand(
                "panel.gameplay-preview", "Show gameplay preview", "Panels", Keys.None,
                StudioCommandContext.Global, () => true, () => string.Empty,
                ShowGameplayPreview,
                "显示实时游玩预览", "面板"));
            m_commands.Register(new StudioCommand(
                "panel.bga-preview", "Show BGA preview", "Panels", Keys.None,
                StudioCommandContext.Global, () => true, () => string.Empty,
                ShowBgaPreview,
                "显示 BGA 预览", "面板"));
            m_commands.Register(new StudioCommand(
                "edit.undo", "Undo", "Edit", Keys.Control | Keys.Z,
                StudioCommandContext.Document, () => _documentContext != null && m_undoManager.CanUndo,
                () => StudioLocale.T("There is nothing to undo.", "没有可撤销的操作。"),
                () => undoToolStripMenuItem_Click(this, EventArgs.Empty),
                "撤销", "编辑"));
            m_commands.Register(new StudioCommand(
                "edit.redo", "Redo", "Edit", Keys.Control | Keys.Y,
                StudioCommandContext.Document, () => _documentContext != null && m_undoManager.CanRedo,
                () => StudioLocale.T("There is nothing to redo.", "没有可重做的操作。"),
                () => redoToolStripMenuItem_Click(this, EventArgs.Empty),
                "重做", "编辑"));
            RegisterToolCommand("tool.select", "Select tool", "选择工具", Keys.V, TimelineTool.Select);
            RegisterToolCommand("tool.draw", "Draw tool", "绘制工具", Keys.B, TimelineTool.Draw);
            RegisterToolCommand("tool.erase", "Erase tool", "擦除工具", Keys.E, TimelineTool.Erase);
            RegisterToolCommand("tool.pan", "Pan tool", "平移工具", Keys.H, TimelineTool.Pan);
            m_commands.Register(new StudioCommand(
                "view.surface-vertical", "Switch to Vertical VSRG Editor", "View", Keys.None,
                StudioCommandContext.Global, () => true, () => string.Empty,
                () => SetEditorSurface(EditorSurfaceKind.VerticalVsrg),
                "切换到垂直 VSRG 编辑器", "视图"));
            m_commands.Register(new StudioCommand(
                "view.reset-zoom", "Reset zoom", "View", Keys.R,
                StudioCommandContext.Timeline, () => _documentContext != null,
                () => StudioLocale.T("Open a chart before resetting the zoom.", "请先打开谱面再重置缩放。"),
                () => m_editorForm.ResetActiveZoom(),
                "重置缩放", "视图"));
            m_commands.Register(new StudioCommand(
                "view.split-panes", "Toggle split editor panes", "View", Keys.S,
                StudioCommandContext.Global,
                () => m_editorForm == null || m_editorForm.IsHorizontalSurfaceActive,
                () => StudioLocale.T("Split chart panes is only available in Horizontal view.", "上下分屏轨道仅在水平视图下可用。"),
                () => SetSplitView(!_splitViewEnabled),
                "切换上下分屏编辑视图", "视图"));
            m_commands.Register(new StudioCommand(
                "view.split-documents", "Split open charts top and bottom", "View", Keys.None,
                StudioCommandContext.Document, () => _documents.Count >= 2,
                () => StudioLocale.T("Open at least two charts to split the document area.", "请至少打开两份谱面以启用上下分屏对比。"),
                () => SetDocumentSplit(!_documentSplitEnabled),
                "上下分屏对比已打开的谱面", "视图"));
            RegisterWorkspaceCommand(
                "workspace.editing", "Use Editing workspace", "切换到编辑工作区", StudioWorkspacePreset.Editing);
            RegisterWorkspaceCommand(
                "workspace.preview", "Use Preview workspace", "切换到预览工作区", StudioWorkspacePreset.Preview);
            RegisterWorkspaceCommand(
                "workspace.compact", "Use Compact workspace", "切换到紧凑工作区", StudioWorkspacePreset.Compact);
        }

        private void RegisterToolCommand(string id, string name, string nameZh, Keys shortcut, TimelineTool tool)
        {
            m_commands.Register(new StudioCommand(
                id, name, "Tools", shortcut, StudioCommandContext.Timeline,
                CanUseEditingTools,
                () => _documentContext == null
                    ? StudioLocale.T("Open a chart before choosing an editing tool.", "请先打开谱面再选择编辑工具。")
                    : StudioLocale.T("Editing is unavailable for this document or timeline.", "当前文档或视图暂不支持编辑。"),
                () => SetActiveTool(tool),
                nameZh, "工具"));
        }

        private void RegisterWorkspaceCommand(
            string id,
            string name,
            string nameZh,
            StudioWorkspacePreset preset)
        {
            m_commands.Register(new StudioCommand(
                id, name, "Workspaces", Keys.None, StudioCommandContext.Global,
                () => true, () => string.Empty,
                () => ApplyWorkspacePreset(preset),
                nameZh, "工作区"));
        }

        private void ShowCommandPalette()
        {
            if (m_commandPalette == null || m_commandPalette.IsDisposed)
            {
                m_commandPalette = new StudioCommandPaletteForm(
                    m_commands, GetActiveCommandContext);
                m_commandPalette.FormClosed += delegate { m_commandPalette = null; };
                m_commandPalette.Show(this);
            }
            else
            {
                m_commandPalette.Activate();
            }
        }

        private void EnsureGameplayPreviewForm()
        {
            if (m_preview != null && !m_preview.IsDisposed)
            {
                return;
            }
            m_preview = new GameplayPreviewForm();
            m_preview.SpriteStyleChanged += GameplayPreview_SpriteStyleChanged;
            StudioTheme.ApplyToForm(m_preview);
        }

        private void GameplayPreview_SpriteStyleChanged(TechnikaSpriteStyle style)
        {
            if (style == null || IsDisposed || Disposing)
            {
                return;
            }
            if (!(m_currentEventsTheme is TechnikaThemeRenderer))
            {
                return;
            }
            EditorForm refForm = _activeDocument?.Form ?? m_editorForm;
            if (refForm == null || refForm.IsDisposed || refForm.Editor == null)
            {
                return;
            }
            IEventRenderer matched = MatchTechnikaSkinForStyle(refForm.Editor.EventsThemeList, style);
            if (matched == null || object.ReferenceEquals(matched, m_currentEventsTheme))
            {
                return;
            }
            FeatureFlags.SetEditorNoteSkin(matched.GetName());
            ApplyEventsTheme(matched);
        }

        private void ShowGameplayPreview()
        {
            EnsureGameplayPreviewForm();
            m_preview.Bind(_documentContext);
            if (m_preview.DockState == DockState.Unknown || m_preview.DockState == DockState.Hidden)
            {
                if (m_propertiesForm != null && !m_propertiesForm.IsDisposed && m_propertiesForm.Pane != null)
                {
                    m_preview.Show(m_propertiesForm.Pane, (IDockContent)null);
                }
                else
                {
                    m_preview.Show(dockPanel, DockState.DockRight);
                }
            }
            else
            {
                m_preview.Show(dockPanel);
            }
            m_preview.Activate();
            m_preview.RefreshPlaybackImmediately();
            SetStudioStatus(StudioLocale.T(
                "GAMEPLAY PREVIEW  •  VIEW ONLY",
                "实时游玩预览  •  仅查看"));
        }

        private void EnsureGameplayPreviewVisibleForPlayback()
        {
            EnsureGameplayPreviewForm();
            m_preview.Bind(_documentContext);
            bool isHidden = !m_preview.Visible ||
                m_preview.DockState == DockState.Unknown ||
                m_preview.DockState == DockState.Hidden;
            bool isBackgroundTab = m_preview.Pane != null &&
                !object.ReferenceEquals(m_preview.Pane.ActiveContent, m_preview);

            if (isHidden)
            {
                if (m_propertiesForm != null && !m_propertiesForm.IsDisposed && m_propertiesForm.Pane != null)
                {
                    m_preview.Show(m_propertiesForm.Pane, (IDockContent)null);
                }
                else
                {
                    m_preview.Show(dockPanel, DockState.DockRight);
                }
            }
            if (isHidden || isBackgroundTab)
            {
                if (m_preview.Pane != null)
                {
                    m_preview.Pane.ActiveContent = m_preview;
                }
                m_preview.Activate();
                if (m_editorForm != null && !m_editorForm.IsDisposed)
                {
                    m_editorForm.Activate();
                }
            }
            m_preview.RefreshPlaybackImmediately();
        }

        private void ShowBgaPreview()
        {
            EnsureBgaPreviewForm();
            BindBgaPreview();
            m_bgaPreview.Show(dockPanel);
            m_bgaPreview.Activate();
            m_bgaPreview.SyncNow();
            SetStudioStatus("BGA PREVIEW  •  FOLLOWS PLAYHEAD");
        }

        private void EnsureBgaPreviewForm()
        {
            if (m_bgaPreview != null && !m_bgaPreview.IsDisposed)
            {
                return;
            }
            m_bgaPreview = new BgaPreviewForm();
            StudioTheme.ApplyToForm(m_bgaPreview);
        }

        private void BindBgaPreview()
        {
            EnsureBgaPreviewForm();
            m_bgaPreview.Bind(
                _documentContext,
                () => m_editorForm != null && m_editorForm.ActiveSurface != null
                    ? m_editorForm.ActiveSurface.PlayheadVirtualTick
                    : (_documentContext != null && _documentContext.Model != null
                        ? _documentContext.Model.VirtualCurrentTick
                        : 0));
        }

        private void ApplyWorkspacePreset(StudioWorkspacePreset preset)
        {
            dockPanel.SuspendLayout(true);
            try
            {
                HideStudioToolWindows();
                if (m_editorForm != null && !m_editorForm.IsDisposed)
                {
                    m_editorForm.Show(dockPanel, DockState.Document);
                }

                switch (preset)
                {
                    case StudioWorkspacePreset.Editing:
                        dockPanel.DockLeftPortion = 0.14;
                        dockPanel.DockRightPortion = 0.24;
                        dockPanel.DockBottomPortion = 0.18;
                        m_notes.Show(dockPanel, DockState.DockLeft);
                        if (m_notes.Pane != null)
                        {
                            m_audioList.Show(m_notes.Pane, (IDockContent)null);
                        }
                        else
                        {
                            m_audioList.Show(dockPanel, DockState.DockLeft);
                        }
                        m_propertiesForm.Show(dockPanel, DockState.DockRight);
                        EnsureGameplayPreviewForm();
                        if (m_propertiesForm.Pane != null)
                        {
                            m_preview.Show(m_propertiesForm.Pane, (IDockContent)null);
                        }
                        else
                        {
                            m_preview.Show(dockPanel, DockState.DockRight);
                        }
                        m_preview.Bind(_documentContext);
                        m_debugOutput.Show(dockPanel, DockState.DockBottomAutoHide);
                        ActivateSmartLeftDockTab(_documentContext?.Model);
                        m_preview.Activate();
                        break;

                    case StudioWorkspacePreset.Preview:
                        dockPanel.DockRightPortion = 0.40;
                        ShowGameplayPreview();
                        break;

                    case StudioWorkspacePreset.Compact:
                        break;
                }
            }
            finally
            {
                dockPanel.ResumeLayout(true, true);
            }

            if (preset == StudioWorkspacePreset.Editing && m_preview != null && !m_preview.IsDisposed)
            {
                if (m_preview.Pane != null)
                {
                    m_preview.Pane.ActiveContent = m_preview;
                }
                m_preview.Activate();
                if (m_editorForm != null && !m_editorForm.IsDisposed)
                {
                    m_editorForm.Activate();
                }
                m_preview.RefreshPlaybackImmediately();
            }

            SetStudioStatus(
                "WORKSPACE  " + preset.ToString().ToUpperInvariant() +
                "  •  SESSION PRESET");
        }

        private void HideStudioToolWindows()
        {
            HideDockContent(m_notes);
            HideDockContent(m_audioList);
            HideDockContent(m_propertiesForm);
            HideDockContent(m_debugOutput);
            HideDockContent(m_fmod);
            HideDockContent(m_preview);
            HideDockContent(m_bgaPreview);
        }

        private static void HideDockContent(DockContent content)
        {
            if (content != null && !content.IsDisposed)
            {
                content.Hide();
            }
        }

        private void EnsureAudioEngineForm()
        {
            if (m_fmod != null && !m_fmod.IsDisposed)
            {
                return;
            }
            m_fmod = new FModForm();
            m_fmod.TabText = StudioLocale.T("Audio Engine", "音频引擎");
            StudioTheme.ApplyToForm(m_fmod);
        }

        private bool CanUseEditingTools()
        {
            return _documentContext != null &&
                _documentContext.Capabilities.CanEdit &&
                m_editorForm != null &&
                !m_editorForm.IsDisposed &&
                m_editorForm.ActiveSurface != null &&
                m_editorForm.ActiveSurface.SupportsEditing;
        }

        private void SetActiveTool(TimelineTool tool)
        {
            if (_documentContext != null)
            {
                _documentContext.Interaction.Tool = tool;
            }
            SyncToolButtons(tool);
            SetStudioStatus("TOOL  " + tool.ToString().ToUpperInvariant());
        }

        private void SyncToolButtons(TimelineTool tool)
        {
            foreach (var pair in m_toolButtons)
            {
                pair.Value.Checked = pair.Key == tool;
                pair.Value.ForeColor = pair.Key == tool
                    ? StudioDesignSystem.PulseCyan
                    : StudioDesignSystem.Muted;
            }
        }

        private void SetEditorSurface(EditorSurfaceKind kind)
        {
            foreach (EditorForm form in AllEditorForms())
            {
                if (!form.IsDisposed)
                {
                    form.SwitchSurface(kind);
                }
            }
            UpdateStudioRails();
        }

        private void UpdateStudioRails()
        {
            if (m_documentRail == null || m_statusRail == null)
            {
                return;
            }

            if (_documentContext == null)
            {
                m_documentRail.ShowEmpty();
                m_documentRail.SetDocumentState(false);
                m_documentRail.SetEditState(false, false);
                m_statusRail.SetStatus(
                    StudioLocale.T("READY", "就绪"),
                    toolStripDropDownButton1.Text.ToUpperInvariant(),
                    StudioLocale.T("NO DOCUMENT", "未打开谱面"));
                UpdateZoomDisplay();
                return;
            }

            DocumentCapabilities capabilities = _documentContext.Capabilities;
            bool isVertical = m_editorForm.IsVerticalSurfaceActive;
            string surfaceKey = isVertical ? "VERTICAL VSRG" : "HORIZONTAL";
            string surfaceDisplay = isVertical
                ? StudioLocale.T("VERTICAL", "垂直下落")
                : StudioLocale.T("HORIZONTAL", "水平谱面");
            m_documentRail.ShowDocument(
                Path.GetFileName(_documentContext.SourcePath),
                surfaceKey);
            m_documentRail.SetDocumentState(true);
            m_documentRail.SetEditState(
                m_undoManager.CanUndo,
                m_undoManager.CanRedo);

            int selected = _documentContext.Selection.Count;
            string leftStatus = selected == 0
                ? StudioLocale.T("READY  •  SELECT TOOL", "就绪  •  选择工具")
                : (StudioLocale.IsChinese
                    ? "已选 " + selected + " 个事件"
                    : selected + " EVENT" + (selected == 1 ? string.Empty : "S") + " SELECTED");

            TrackAudioMixer mixer = _documentContext.Model?.TrackMixer;
            if (mixer != null && (mixer.HasAnyMute || mixer.HasAnySolo))
            {
                leftStatus += StudioLocale.IsChinese
                    ? string.Format("  •  静音:{0} 独奏:{1}", mixer.MutedCount, mixer.SoloedCount)
                    : string.Format("  •  M:{0} S:{1}", mixer.MutedCount, mixer.SoloedCount);
            }

            m_statusRail.SetStatus(
                leftStatus,
                toolStripDropDownButton1.Text.ToUpperInvariant(),
                surfaceDisplay + "  •  " + FormatStudioCapabilitySummary(capabilities));
            UpdateZoomDisplay();
        }

        private void SetStudioStatus(string message)
        {
            if (m_statusRail == null)
            {
                return;
            }
            string right = _documentContext == null
                ? StudioLocale.T("NO DOCUMENT", "未打开谱面")
                : FormatStudioCapabilitySummary(_documentContext.Capabilities);
            m_statusRail.SetStatus(message, toolStripDropDownButton1.Text.ToUpperInvariant(), right);
        }

        private static string FormatStudioCapabilitySummary(DocumentCapabilities capabilities)
        {
            if (capabilities == null)
            {
                return StudioLocale.T("NO DOCUMENT", "未打开谱面");
            }
            if (string.IsNullOrWhiteSpace(capabilities.GameDisplayName))
            {
                return capabilities.StatusLabel;
            }
            string access = capabilities.CanEdit
                ? StudioLocale.T("EDITABLE", "可编辑")
                : StudioLocale.T("READ ONLY", "只读");
            return capabilities.GameDisplayName + "  •  " + access;
        }

        private void OnMainFormLocaleChanged(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(ApplyMainFormLocale));
                return;
            }
            ApplyMainFormLocale();
        }

        private void ApplyMainFormLocale()
        {
            fileToolStripMenuItem.Text = StudioLocale.T("File", "文件");
            openToolStripMenuItem.Text = StudioLocale.T("Open", "打开");
            saveToolStripMenuItem.Text = StudioLocale.T("Save", "保存");
            saveAsToolStripMenuItem.Text = StudioLocale.T("Save As...", "另存为...");
            exitToolStripMenuItem.Text = StudioLocale.T("Exit", "退出");

            editToolStripMenuItem.Text = StudioLocale.T("Edit", "编辑");
            undoToolStripMenuItem.Text = StudioLocale.T("Undo", "撤销");
            redoToolStripMenuItem.Text = StudioLocale.T("Redo", "重做");
            findNotesToolStripMenuItem.Text = StudioLocale.T("Find Notes by Sound...", "按音频查找音符...");

            selectToolStripMenuItem.Text = StudioLocale.T("Select", "选择");
            allToolStripMenuItem.Text = StudioLocale.T("All", "全选");
            deselectToolStripMenuItem.Text = StudioLocale.T("Deselect", "取消选择");
            inverseToolStripMenuItem.Text = StudioLocale.T("Inverse", "反选");
            boxSelectFilterToolStripMenuItem.Text = StudioLocale.T("Select Filter", "框选过滤");

            optionsToolStripMenuItem.Text = StudioLocale.T("Options", "选项");
            follwTrackPrgressToolStripMenuItem.Text = StudioLocale.T("Follow while playing", "播放时跟随滚动");
            if (m_languageMenuItem != null)
            {
                m_languageMenuItem.Text = StudioLocale.T("Language", "界面语言");
                m_langEnglishItem.Checked = !StudioLocale.IsChinese;
                m_langChineseItem.Checked = StudioLocale.IsChinese;
            }

            controlsToolStripMenuItem.Text = StudioLocale.T("Controls", "控制");
            playPauseToolStripMenuItem.Text = StudioLocale.T("Play/Pause", "播放 / 暂停");
            stopToolStripMenuItem.Text = StudioLocale.T("Stop", "停止");

            ViewsMenu.Text = StudioLocale.T("Views", "视图");
            resetZoomToolStripMenuItem.Text = StudioLocale.T("Reset zoom", "重置缩放");

            windowsToolStripMenuItem.Text = StudioLocale.T("Window", "窗口");
            propertiesToolStripMenuItem1.Text = StudioLocale.T("Inspector", "属性面板");
            debugOutpuToolStripMenuItem.Text = StudioLocale.T("Output", "输出日志");
            notesToolStripMenuItem1.Text = StudioLocale.T("Notes", "音符模板");
            soundsToolStripMenuItem1.Text = StudioLocale.T("Sounds", "音频列表");
            fMODInformationsToolStripMenuItem1.Text = StudioLocale.T("Audio Engine", "音频引擎");
            if (m_gameplayPreviewMenuItem != null)
            {
                m_gameplayPreviewMenuItem.Text = StudioLocale.T("Gameplay Preview", "实时预览");
            }
            if (m_bgaPreviewMenuItem != null)
            {
                m_bgaPreviewMenuItem.Text = StudioLocale.T("BGA Preview", "BGA 预览");
            }
            toolStripMenuItem1.Text = StudioLocale.T("?", "帮助");
            aboutToolStripMenuItem.Text = StudioLocale.T("About", "关于");

            if (m_fmod != null && !m_fmod.IsDisposed)
            {
                m_fmod.TabText = StudioLocale.T("Audio Engine", "音频引擎");
            }

            currentProgress.ToolTipText = StudioLocale.T(
                "Click Time or TICK to jump / play from position",
                "点击时间或 TICK 跳转到指定位置播放");
            toolStripDropDownButton1.Text = StudioLocale.T("Quantize  1/", "量化  1/") + Math.Max(1, m_quantizeNoteValue);
            if (m_currentEventsTheme != null)
            {
                ThemeDropDownButton.Text = StudioLocale.T("Skin  ", "皮肤  ") + FormatSkinDisplayName(m_currentEventsTheme);
            }
            if (m_noteSkinListBox != null && !m_noteSkinListBox.IsDisposed)
            {
                var refEditor = (_activeDocument?.Form ?? m_editorForm)?.Editor;
                if (refEditor != null)
                {
                    PopulateNoteSkinListBox(refEditor.EventsThemeList, m_currentEventsTheme);
                    if (ThemeDropDownButton.DropDown?.Items.Count > 0 &&
                        ThemeDropDownButton.DropDown.Items[0] is ToolStripControlHost host)
                    {
                        host.Size = m_noteSkinListBox.Size;
                    }
                }
            }
            if (m_currentZonesTheme != null)
            {
                zoneRendererToolStripDropDownButton.Text = StudioLocale.T("Lane Guide  ", "轨道线  ") + m_currentZonesTheme.GetName();
            }
            if (eventDisplayModeToolStripDropDownButton != null)
            {
                EventDisplayMode activeMode = m_editorForm != null && m_editorForm.Editor != null
                    ? m_editorForm.Editor.EventDisplayMode
                    : EventDisplayMode.Attribute;
                foreach (ToolStripMenuItem item in eventDisplayModeToolStripDropDownButton.DropDownItems)
                {
                    if (item.Tag is EventDisplayMode modeTag)
                    {
                        item.Text = FormatEventDisplayModeLabel(modeTag);
                        item.Checked = modeTag == activeMode;
                    }
                }
                eventDisplayModeToolStripDropDownButton.Text = FormatEventDisplayModeLabel(activeMode);
            }

            if (m_toolsLabel != null) m_toolsLabel.Text = StudioLocale.T("TOOLS", "工具");
            if (m_toolButtons.ContainsKey(TimelineTool.Select)) m_toolButtons[TimelineTool.Select].Text = StudioLocale.T("V  SELECT", "V  选择");
            if (m_toolButtons.ContainsKey(TimelineTool.Draw)) m_toolButtons[TimelineTool.Draw].Text = StudioLocale.T("B  DRAW", "B  绘制");
            if (m_toolButtons.ContainsKey(TimelineTool.Erase)) m_toolButtons[TimelineTool.Erase].Text = StudioLocale.T("E  ERASE", "E  擦除");
            if (m_toolButtons.ContainsKey(TimelineTool.Pan)) m_toolButtons[TimelineTool.Pan].Text = StudioLocale.T("H  PAN", "H  平移");
            if (m_resetZoomButton != null)
            {
                m_resetZoomButton.Text = StudioLocale.T("R  RESET", "R  重置");
                m_resetZoomButton.ToolTipText = StudioLocale.T("Reset zoom to 100%", "重置缩放到 100%");
            }
            if (m_viewMenuButton != null)
            {
                m_viewMenuButton.Text = StudioLocale.T("VIEW", "视图");
                m_viewMenuButton.ToolTipText = StudioLocale.T("Split chart panes or compare two charts", "上下分屏或双谱面对比");
                m_splitViewMenuItem.Text = StudioLocale.T("Split Chart Panes", "上下分屏视图");
                m_docSplitMenuItem.Text = StudioLocale.T("Dual Chart View", "双谱面对比视图");
            }

            UpdateStudioRails();
        }

        private void ActivateSmartLeftDockTab(PlayerData model)
        {
            if (model == null || m_notes == null || m_notes.IsDisposed || m_audioList == null || m_audioList.IsDisposed)
            {
                return;
            }
            if (m_notes.Pane == null || !object.ReferenceEquals(m_notes.Pane, m_audioList.Pane))
            {
                return;
            }

            GameplayPreviewProfile profile = GameplayPreviewProfileResolver.Suggest(model).Profile;
            if (profile == GameplayPreviewProfile.Technika || profile == GameplayPreviewProfile.Cyclon)
            {
                m_notes.Pane.ActiveContent = m_notes;
            }
            else if (profile == GameplayPreviewProfile.Vsrg)
            {
                m_audioList.Pane.ActiveContent = m_audioList;
            }
        }

        private static string GetDocumentFormatBadge(PlayerData model)
        {
            if (model == null) return string.Empty;
            switch (model.SourceFormat)
            {
                case DJMaxEditor.Files.FormatDetection.ChartFormat.Ez2OnEzff: return "[EZ] ";
                case DJMaxEditor.Files.FormatDetection.ChartFormat.BmsClassic: return "[BMS] ";
                case DJMaxEditor.Files.FormatDetection.ChartFormat.TrailerRespectV:
                    return DJMaxEditor.Modes.VsrgModeResolver.IsRespectVVsrgChart(model) ? "[RV] " : "[TQ] ";
                case DJMaxEditor.Files.FormatDetection.ChartFormat.PtffDecrypted:
                case DJMaxEditor.Files.FormatDetection.ChartFormat.PtffEncryptedTechnika: return "[PT] ";
                case DJMaxEditor.Files.FormatDetection.ChartFormat.TechmaniaTrack: return "[TECH] ";
                case DJMaxEditor.Files.FormatDetection.ChartFormat.CyclonXml: return "[CYC] ";
                default: return string.Empty;
            }
        }

        private static void UpdateDocumentTabTitle(ChartDocument doc)
        {
            if (doc == null || doc.Form == null || doc.Form.IsDisposed || doc.Context == null)
            {
                return;
            }
            string name = Path.GetFileName(doc.Context.SourcePath);
            string badge = GetDocumentFormatBadge(doc.Context.Model);
            string dirty = doc.IsDirty ? "*" : string.Empty;
            string ro = doc.Context.Model != null && doc.Context.Model.IsReadOnly ? " (RO)" : string.Empty;
            doc.Form.Title = badge + name + dirty + ro;
        }

        private static void ConfigureWorkflowControl(ToolStripDropDownButton button, int width)
        {
            button.AutoSize = false;
            button.DisplayStyle = ToolStripItemDisplayStyle.ImageAndText;
            button.Width = width;
            button.Height = 32;
            button.Margin = new Padding(2, 0, 2, 0);
            button.Padding = new Padding(8, 0, 4, 0);
            button.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            button.Font = StudioTheme.BodyFont(8.75f);
            button.ForeColor = StudioTheme.PrimaryText;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            StudioTheme.TryApplyDarkTitleBar(this);
        }

        #endregion // public defs

        #region private defs

        private DeserializeDockContent m_deserializeDockContent;
        private PropertiesForm m_propertiesForm = new PropertiesForm();
        private EditorForm m_homeForm = new EditorForm();
        private DebugOutput m_debugOutput = new DebugOutput();
        private AudioListForm m_audioList;
        //private PerformancesForm m_performances = new PerformancesForm();
        private FModForm m_fmod = new FModForm();
        private NoteSelectForm m_notes;
        private EventData m_currentTemplateEvent;
        private SaveHandler _saveHandler;
        private LoadHandler _loadHandler;
        private ToolStripLabel m_toolsLabel;
        private ToolStripButton m_resetZoomButton;
        private ToolStripDropDownButton m_viewMenuButton;
        private ToolStripMenuItem m_splitViewMenuItem;
        private ToolStripMenuItem m_docSplitMenuItem;
        private ToolStripMenuItem m_gameplayPreviewMenuItem;
        private ToolStripMenuItem m_bgaPreviewMenuItem;
        private ToolStripMenuItem m_languageMenuItem;
        private ToolStripMenuItem m_langEnglishItem;
        private ToolStripMenuItem m_langChineseItem;
        private PlayerData _subscribedMixerModel;
        private bool _splitViewEnabled = Properties.Settings.Default.SplitEditorPanes;
        private bool _documentSplitEnabled;
        private readonly StudioCommandRegistry m_commands = new StudioCommandRegistry();
        private readonly Dictionary<TimelineTool, ToolStripButton> m_toolButtons =
            new Dictionary<TimelineTool, ToolStripButton>();
        private StudioDocumentRail m_documentRail;
        private StudioStatusRail m_statusRail;
        private StudioPopupListBox m_noteSkinListBox;
        private StudioCommandPaletteForm m_commandPalette;
        private FindSoundNotesForm m_findNotesForm;
        private GameplayPreviewForm m_preview;
        private BgaPreviewForm m_bgaPreview = new BgaPreviewForm();
        private TableLayoutPanel m_studioTopHost;

        private sealed class ChartDocument
        {
            public EditorDocumentContext Context { get; set; }
            public EditorForm Form { get; set; }
            public bool IsDirty { get; set; }
            public string SoundContextKey { get; set; }
        }

        private readonly List<ChartDocument> _documents = new List<ChartDocument>();
        private readonly HashSet<EditorForm> _wiredEditorForms = new HashSet<EditorForm>();
        private readonly Queue<string> _deferredExternalOpens = new Queue<string>();
        private bool _ioOperationInProgress;
        private ChartDocument _activeDocument;
        private bool _closingAll;
        private readonly string[] _startupFiles;
        private IDisposable _singleInstanceServer;

        private EditorForm m_editorForm
        {
            get { return _activeDocument != null ? _activeDocument.Form : m_homeForm; }
        }

        private EditorDocumentContext _documentContext
        {
            get { return _activeDocument != null ? _activeDocument.Context : null; }
        }

        private UndoManager m_undoManager
        {
            get {
                return _activeDocument != null
                    ? _activeDocument.Context.UndoManager
                    : UndoManager.GetInstance();
            }
        }

        private readonly PlayerData m_emptyPlayerData = new PlayerData();

        private PlayerData m_playerData
        {
            get { return _activeDocument != null ? _activeDocument.Context.Model : m_emptyPlayerData; }
        }

        private IEventRenderer m_currentEventsTheme;
        private IZoneRenderer m_currentZonesTheme;
        private int m_quantizeNoteValue;
        private int m_lastZoomPercent = -1;

        private bool m_isPaused = true;

        private const string APP_NAME = "DJMax Editor";

        private const int ReservedChannel = 99;

        // the PT player
        private Player m_player = new Player();

        // the audio player
        private IAudioPlayer m_audioPlayer = new AudioPlayerFmodEx();

        private EventData m_selectedEvent = null;

        // When true, Sounds-list SelectionChanged only stops preview audio and must not
        // rewrite TemplateEvent / selected-note instruments (DataSource rebind, UI sync).
        private bool _suppressAudioListInstrumentApply;

        private bool m_isFullScreen = false;

        private FormWindowState _oldState = FormWindowState.Maximized;

        private bool CanMutateThroughActiveSurface()
        {
            string reason;
            return DocumentMutationGuard.CanMutate(
                m_playerData,
                m_editorForm.ActiveSurface.SupportsEditing,
                out reason);
        }

        public static IDictionary<int, string> GetAll<TEnum>() where TEnum : struct
        {
            var enumerationType = typeof(TEnum);

            if (!enumerationType.IsEnum)
                throw new ArgumentException("Enumeration type is expected.");

            var dictionary = new Dictionary<int, string>();

            foreach (int value in Enum.GetValues(enumerationType))
            {
                var name = Enum.GetName(enumerationType, value);
                dictionary.Add(value, name);
            }

            return dictionary;
        }

        private void AudioList_selectionChanged(object sender, EventArgs e)
        {
            this.m_audioPlayer.StopSound(ReservedChannel);

            // DataSource rebinds (tab switch), search filter updates, and programmatic row
            // highlights also fire SelectionChanged; those must not rewrite note instruments.
            if (_suppressAudioListInstrumentApply || (m_audioList != null && m_audioList.IsFiltering))
            {
                return;
            }

            if (!CanMutateThroughActiveSurface())
            {
                return;
            }

            DataGridView audioList = sender as DataGridView;

            if (audioList == null) { return; }

            DataGridViewSelectedRowCollection rows = audioList.SelectedRows;

            if (rows == null || rows.Count == 0) { return; }

            DataGridViewRow selectedRow = rows[0];

            if (selectedRow == null) { return; }

            InstrumentData instrumentData = selectedRow.DataBoundItem as InstrumentData;

            // Update the active template event when available
            EventData eventData = m_editorForm?.Editor?.TemplateEvent;
            if (eventData != null)
            {
                eventData.Instrument = instrumentData;
            }

            // update the instrument on every selected event (single or multi selection)
            if (_documentContext != null && _documentContext.Selection.Count > 0)
            {
                _documentContext.Edits.SetSelectionInstrument(instrumentData);
            }
        }

        private void Logs_OnWrite(string data)
        {
            if (IsDisposed || Disposing || !IsHandleCreated)
            {
                return;
            }

            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (!IsDisposed && m_debugOutput != null && !m_debugOutput.IsDisposed)
                        {
                            m_debugOutput.Log(data);
                        }
                    }));
                }
                catch (ObjectDisposedException)
                {
                }
                catch (InvalidOperationException)
                {
                }
            }
            else if (m_debugOutput != null && !m_debugOutput.IsDisposed)
            {
                m_debugOutput.Log(data);
            }
        }

        private void Form1_Load(object sender, EventArgs e)
        {
            //this.TopMost = true;
            //this.FormBorderStyle = FormBorderStyle.None;
            this.WindowState = FormWindowState.Maximized;

#if !ENABLE_EVENT_FORM
            eventsToolStripMenuItem.Visible = false;
#endif

            ApplyWorkspacePreset(StudioWorkspacePreset.Editing);

            m_player.OnEvent += Player_OnEvent;
            m_player.OnStatusChange += Player_OnStatusChange;
            DJMaxEditor.Controls.Editor.Renderers.TechnikaHdAssets.AssetsChanged += TechnikaAssets_Changed;
        }

        private void TechnikaAssets_Changed(object sender, EventArgs e)
        {
            ShowOnUi(() =>
            {
                foreach (EditorForm form in AllEditorForms())
                {
                    if (!form.IsDisposed && form.Editor != null)
                    {
                        form.Editor.Redraw();
                    }
                }
                if (m_notes != null && !m_notes.IsDisposed && m_currentEventsTheme != null)
                {
                    m_notes.ApplyTheme(m_currentEventsTheme);
                }
            });
        }

        private void Player_OnStatusChange(object sender)
        {
            if (InvokeRequired)
            {
                ShowOnUi(ApplyPlayerStatusChange);
                return;
            }
            ApplyPlayerStatusChange();
        }

        private void ApplyPlayerStatusChange()
        {
            if (IsDisposed || Disposing)
            {
                return;
            }

            bool isPlaying = m_player.IsPlaying;
            EditorForm editorForm = m_editorForm;
            if (editorForm != null && !editorForm.IsDisposed && editorForm.Editor != null)
            {
                editorForm.Editor.IsPlayerPlaying = isPlaying;
            }

            if (isPlaying)
            {
                EnsureGameplayPreviewVisibleForPlayback();
                StartPlaybackLoops();
            }
            else
            {
                bool wasPlaying = m_playbackPumpWasPlaying;
                StopPlaybackLoops();
                if (m_player.IsStopped && wasPlaying)
                {
                    // Natural end (or Stop): align editor playhead, transport readout, and
                    // Gameplay Preview together at tick 0 instead of leaving Preview stranded.
                    ResetPlayheadToStart();
                }
                else
                {
                    UpdateProgressLabel(force: true);
                }
            }

            if (editorForm != null && !editorForm.IsDisposed && editorForm.ActiveSurface != null)
            {
                editorForm.ActiveSurface.InvalidateView();
            }
            CheckAndUpdatePlayPauseIcons();
        }

        private void Player_OnEvent(EventData eventData, uint trackIndex, EventType eventType, byte pan)
        {
            PlayerData data = m_playerData;
            IAudioPlayer audio = m_audioPlayer;
            if (data == null || data.Tracks == null || audio == null || eventData == null)
            {
                return;
            }

            ushort soundIndex = (ushort)((eventData.Instrument != null) ? eventData.Instrument.InsNum : 0);

            TrackData track = data.Tracks.GetTrackAtIndex(trackIndex);
            if (track == null)
            {
                return;
            }

            switch (eventType)
            {
                case EventType.Note:

                    if (soundIndex > 0 &&
                        (data.TrackMixer == null || data.TrackMixer.IsAudible(trackIndex)))
                    {
                        var evTick = eventData.Tick;
                        var currentTick = m_player.GetCurrentTick();
                        if (evTick < currentTick - 50)
                        {
                        }
                        else
                        {
                            if (!audio.PlaySound(trackIndex, soundIndex, track.Volume, pan))
                            {
                                Logs.Write("Failed to play sound on track : {0}, soundIndex : {1}", trackIndex, soundIndex);
                            }
                        }
                    }

                    break;
                case EventType.Volume:

                    ushort volume = eventData.Volume;

                    float newVolume = ((float)volume / (float)sbyte.MaxValue);
                    track.Volume = newVolume;
                    audio.SetVolume(trackIndex, newVolume);

                    break;
            }

        }

        private void OpenFileComplete(PlayerData playerData, string filename, bool success)
        {
            if (false == success) 
            {
                MessageBox.Show(
                    this,
                    StudioLocale.T("Failed to load the file.", "文件加载失败。"),
                    StudioLocale.T("Load file error", "加载文件错误"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }

            bool readOnly = playerData != null && playerData.IsReadOnly;
            string displayName = Path.GetFileName(filename);

            if (readOnly)
            {
                DJMaxEditor.Diagnostics.DiagnosticLog.Write("open.readonly",
                    filename + " opened read-only (source=" + playerData.SourceFormat + ")");
            }

            // A chart that is already open gets its tab activated instead of a duplicate.
            ChartDocument existing = _documents.Find(doc =>
                string.Equals(doc.Context.SourcePath, filename, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.Form.Show(dockPanel, DockState.Document);
                existing.Form.Activate();
                SetActiveDocument(existing);
                return;
            }

            var context = new EditorDocumentContext(playerData, filename, new UndoManager());
            var document = new ChartDocument
            {
                Context = context,
                SoundContextKey = filename ?? string.Empty
            };

            EditorForm form;
            if (_documents.Count == 0 && m_homeForm != null && !m_homeForm.IsDisposed)
            {
                form = m_homeForm;
                m_homeForm = null;
                form.CloseButton = true;
                form.CloseButtonVisible = true;
            }
            else
            {
                form = CreateDocumentForm();
            }
            document.Form = form;
            _documents.Add(document);

            context.Selection.SelectionChanged += DocumentSelectionChanged;
            context.Interaction.ToolChanged += DocumentToolChanged;
            context.UndoManager.OnUndoRedo += UndoManager_OnUndoRedo;

            form.Bind(context);
            UpdateDocumentTabTitle(document);
            if (!form.Visible)
            {
                form.Show(dockPanel, DockState.Document);
            }
            form.Activate();

            SetActiveDocument(document);
        }

        private void EditorForm_OpenRequested(object sender, EventArgs e)
        {
            openToolStripMenuItem_Click(this, EventArgs.Empty);
        }

        private void EditorForm_ActiveSurfaceChanged(object sender, EventArgs e)
        {
            UpdateStudioRails();
        }

        private void WireEditorForm(EditorForm form)
        {
            if (form == null || !_wiredEditorForms.Add(form))
            {
                return;
            }
            form.OpenRequested += EditorForm_OpenRequested;
            form.ActiveSurfaceChanged += EditorForm_ActiveSurfaceChanged;
            form.ActiveZoomChanged += Editor_ViewSettingsChanged;
            form.FormClosing += DocumentForm_FormClosing;
            form.FormClosed += DocumentForm_FormClosed;
            var editor = form.Editor;
            editor.OnSelectItem += Editor_OnSelectItem;
            editor.OnRequestEvent += Editor_OnRequestEvent;
            editor.PlayheadSeekRequested += Editor_PlayheadSeekRequested;
            editor.StatusFeedbackRequested += Editor_StatusFeedbackRequested;
            editor.SplitViewEnabled = _splitViewEnabled;
            var vertical = form.VerticalSurface;
            if (vertical != null)
            {
                vertical.OnSelectItem += Editor_OnSelectItem;
                vertical.PlayheadSeekRequested += Editor_PlayheadSeekRequested;
                vertical.AuditionRequested += VerticalSurface_AuditionRequested;
                vertical.ActiveInstrumentProvider = GetActiveAudioListInstrument;
                vertical.AudioPlayerProvider = () => m_audioPlayer;
                vertical.SoundContextKeyProvider = () => GetSoundContextKeyForForm(form);
            }
            StudioTheme.ApplyToForm(form);
        }

        private void UnwireEditorForm(EditorForm form)
        {
            if (form == null || !_wiredEditorForms.Remove(form))
            {
                return;
            }
            form.OpenRequested -= EditorForm_OpenRequested;
            form.ActiveSurfaceChanged -= EditorForm_ActiveSurfaceChanged;
            form.ActiveZoomChanged -= Editor_ViewSettingsChanged;
            form.FormClosing -= DocumentForm_FormClosing;
            form.FormClosed -= DocumentForm_FormClosed;
            var editor = form.Editor;
            if (editor != null)
            {
                editor.OnSelectItem -= Editor_OnSelectItem;
                editor.OnRequestEvent -= Editor_OnRequestEvent;
                editor.PlayheadSeekRequested -= Editor_PlayheadSeekRequested;
                editor.StatusFeedbackRequested -= Editor_StatusFeedbackRequested;
            }
            var vertical = form.VerticalSurface;
            if (vertical != null)
            {
                vertical.OnSelectItem -= Editor_OnSelectItem;
                vertical.PlayheadSeekRequested -= Editor_PlayheadSeekRequested;
                vertical.AuditionRequested -= VerticalSurface_AuditionRequested;
                vertical.ActiveInstrumentProvider = null;
                vertical.AudioPlayerProvider = null;
                vertical.SoundContextKeyProvider = null;
            }
        }

        private string GetSoundContextKeyForForm(EditorForm form)
        {
            ChartDocument doc = _documents.Find(d => object.ReferenceEquals(d.Form, form));
            if (doc != null)
            {
                return doc.SoundContextKey ?? doc.Context?.SourcePath ?? string.Empty;
            }
            return _activeDocument?.SoundContextKey ?? _activeDocument?.Context?.SourcePath ?? string.Empty;
        }

        private void VerticalSurface_AuditionRequested(object sender, EventData evt)
        {
            if (evt == null || evt.Instrument == null || evt.Instrument.InsNum == 0 || m_audioPlayer == null)
            {
                return;
            }
            m_audioPlayer.PlaySound(ReservedChannel, evt.Instrument.InsNum, 1f, evt.Pan, audition: true);
        }

        private InstrumentData GetActiveAudioListInstrument()
        {
            return m_audioList == null || m_audioList.IsDisposed
                ? null
                : m_audioList.GetCurrentSelection();
        }

        private void Editor_ViewSettingsChanged(object sender, EventArgs e)
        {
            UpdateZoomDisplay();
        }

        private void Editor_PlayheadSeekRequested(object sender, int virtualTick)
        {
            SeekPlayheadAndMaybePlay(virtualTick, forcePlay: false);
        }

        private void Editor_StatusFeedbackRequested(object sender, string message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                SetStudioStatus(message);
            }
        }

        private EditorForm CreateDocumentForm()
        {
            var form = new EditorForm();
            WireEditorForm(form);
            if (m_currentEventsTheme != null)
            {
                form.Editor.CurrentEventsTheme = m_currentEventsTheme;
            }
            if (m_currentZonesTheme != null)
            {
                form.Editor.CurrentZonesTheme = m_currentZonesTheme;
            }
            if (m_quantizeNoteValue > 0)
            {
                form.Editor.NoteValue = m_quantizeNoteValue;
            }
            form.Editor.FollowTracksProgressWhilePlaying =
                follwTrackPrgressToolStripMenuItem.Checked;
            if (m_editorForm != null && !m_editorForm.IsDisposed)
            {
                form.SwitchSurface(m_editorForm.ActiveSurfaceKind);
            }
            return form;
        }

        private void ActivateDockedDocument()
        {
            ChartDocument document = _documents.Find(doc =>
                object.ReferenceEquals(doc.Form, dockPanel.ActiveDocument));
            if (document != null)
            {
                SetActiveDocument(document);
            }
        }

        private void SetActiveDocument(ChartDocument document)
        {
            if (object.ReferenceEquals(_activeDocument, document))
            {
                return;
            }

            StopPlaybackLoops();
            m_playbackPumpWasPlaying = false;
            if (_activeDocument != null && _activeDocument.Form != null && !_activeDocument.Form.IsDisposed)
            {
                _activeDocument.Form.Editor.IsPlayerPlaying = false;
            }
            m_audioPlayer.StopAllSounds();
            if (_subscribedMixerModel != null)
            {
                _subscribedMixerModel.TrackMixer.Changed -= ActiveTrackMixer_Changed;
                _subscribedMixerModel = null;
            }
            _activeDocument = document;
            m_lastPlaybackVirtualTick = -1;
            m_pausedNativeTick = -1;

            if (document == null)
            {
                m_player.LoadPlayerData(m_emptyPlayerData);
                m_audioPlayer.SetSoundContext(string.Empty);
                this.Text = APP_NAME;
                _suppressAudioListInstrumentApply = true;
                try
                {
                    m_audioList.SetInstruments(null);
                }
                finally
                {
                    _suppressAudioListInstrumentApply = false;
                }
                if (m_propertiesForm != null && !m_propertiesForm.IsDisposed)
                {
                    m_propertiesForm.Bind(null);
                    m_propertiesForm.PropertyObject = null;
                }
                if (m_preview != null && !m_preview.IsDisposed)
                {
                    m_preview.Bind(null);
                }
                if (m_bgaPreview != null && !m_bgaPreview.IsDisposed)
                {
                    m_bgaPreview.Bind(null, null);
                }
                undoToolStripMenuItem.Enabled = false;
                redoToolStripMenuItem.Enabled = false;
                if (m_notes != null && !m_notes.IsDisposed && m_homeForm != null && !m_homeForm.IsDisposed)
                {
                    m_notes.SetEventsRenderer(m_homeForm.Editor.EventsRenderer);
                }
                UpdateStudioRails();
                return;
            }

            PlayerData model = document.Context.Model;
            _subscribedMixerModel = model;
            model.TrackMixer.Changed += ActiveTrackMixer_Changed;
            SyncTrackMixerMuteStates(model);
            m_player.LoadPlayerData(model);
            string soundKey = document.SoundContextKey ?? document.Context.SourcePath ?? string.Empty;
            document.SoundContextKey = soundKey;
            m_audioPlayer.SetSoundContext(soundKey);
            if (!m_audioPlayer.IsSoundContextLoaded(soundKey))
            {
                LoadDocumentSounds(model, document.Context.SourcePath);
                m_audioPlayer.MarkSoundContextLoaded(soundKey);
            }
            ApplyLoadedAudioTail(model, document);
            document.Form?.VerticalSurface?.InvalidateWaveform();
            // Rebinding the shared Sounds grid fires SelectionChanged and would otherwise
            // apply the auto-selected row (usually InsNum 0 / "none") onto any notes that
            // were still selected in the document being activated.
            _suppressAudioListInstrumentApply = true;
            try
            {
                m_audioList.SetInstruments(model.Instruments);
            }
            finally
            {
                _suppressAudioListInstrumentApply = false;
            }
            ActivateSmartLeftDockTab(model);
            if (m_propertiesForm != null && !m_propertiesForm.IsDisposed)
            {
                m_propertiesForm.Bind(document.Context);
            }
            if (m_preview != null && !m_preview.IsDisposed)
            {
                m_preview.Bind(document.Context);
                m_preview.RefreshPlaybackImmediately();
            }
            if (m_bgaPreview != null && !m_bgaPreview.IsDisposed && m_bgaPreview.Visible)
            {
                BindBgaPreview();
            }
            SyncToolButtons(document.Context.Interaction.Tool);

            // Restore inspector + Sounds highlight from this document's persisted selection
            // before re-applying the Notes template (which reads the current Sounds row).
            Editor_OnSelectItem(this, document.Context.Selection.Items.ToArray());

            // Re-apply the Notes panel template to the newly active editor so Ctrl+click
            // note creation works right after a tab switch and uses the template currently
            // picked in the Notes panel instead of the editor's stale one.
            if (m_currentTemplateEvent != null)
            {
                NoteSelect_OnSelectData(m_currentTemplateEvent);
            }
            if (m_notes != null && !m_notes.IsDisposed && document.Form != null && !document.Form.IsDisposed)
            {
                m_notes.SetEventsRenderer(document.Form.Editor.EventsRenderer);
            }
            ApplyThemesForChart(model);

            undoToolStripMenuItem.Enabled = document.Context.UndoManager.CanUndo;
            redoToolStripMenuItem.Enabled = document.Context.UndoManager.CanRedo;

            string displayName = Path.GetFileName(document.Context.SourcePath);
            bool readOnly = model.IsReadOnly;
            this.Text = String.Format("{0} - {1}{2}", APP_NAME, displayName, readOnly ? "   [READ-ONLY]" : "");
            CheckAndUpdatePlayPauseIcons();
            UpdateStudioRails();
        }

        private void LoadDocumentSounds(PlayerData playerData, string sourcePath)
        {
            if (playerData == null || string.IsNullOrWhiteSpace(sourcePath))
            {
                return;
            }

            string directory;
            try
            {
                directory = Path.GetDirectoryName(sourcePath);
            }
            catch (Exception)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(directory))
            {
                return;
            }

            IReadOnlyList<string> audioDirs = DJMaxEditor.Files.SafeChartPath.DiscoverAudioDirectories(directory);
            int preferredDirIndex = 0;
            int loadedCount = 0;
            int missingCount = 0;

            for (int i = 0, l = playerData.Instruments.Count; i < l; i++)
            {
                InstrumentData instrument = playerData.Instruments[i];
                if (instrument == null || instrument.InsNum == 0)
                {
                    continue;
                }

                if (!DJMaxEditor.Files.SafeChartPath.TryResolveSoundFile(
                    audioDirs, instrument.Name, ref preferredDirIndex, out string soundPath, out bool blockedUnsafe))
                {
                    if (blockedUnsafe)
                    {
                        Logs.Write("Blocked unsafe sound path {0} - {1}", instrument.InsNum, instrument.Name);
                    }
                    else
                    {
                        missingCount++;
                    }
                    continue;
                }

                bool res = m_audioPlayer.LoadSound(instrument.InsNum, soundPath, 0);
                if (res)
                {
                    loadedCount++;
                }
                else
                {
                    Logs.Write("Failed to load sound {0} - {1}", instrument.InsNum, instrument.Name);
                }
            }

            if (loadedCount > 0 || missingCount > 0)
            {
                string resolvedRoot = (preferredDirIndex >= 0 && preferredDirIndex < audioDirs.Count)
                    ? audioDirs[preferredDirIndex]
                    : directory;
                Logs.Write("Loaded {0} sound(s) ({1} missing) from {2}", loadedCount, missingCount, resolvedRoot);
                if (m_debugOutput != null && !m_debugOutput.IsDisposed)
                {
                    m_debugOutput.ReportWarnings(missingCount);
                }
            }
        }

        /// <summary>
        /// Computes the furthest native tick reached by any note's loaded audio sample
        /// (backing BGM/MR stems or trailing keysounds), integrated accurately across
        /// all tempo changes and chart stops.
        /// </summary>
        internal static int ComputeAudioEndTick(
            PlayerData model,
            Func<uint, uint> getSoundLengthMilliseconds)
        {
            if (model == null || model.Tracks == null || getSoundLengthMilliseconds == null)
            {
                return 0;
            }

            DJMaxEditor.Modes.TempoTimeMap timeMap = DJMaxEditor.Modes.TempoTimeMap.Build(model);
            var soundLengths = new Dictionary<ushort, uint>(256);
            double maxAudioEndMs = 0.0;
            const double invVirtualTick = 1.0 / EventData.VirtualTickSize;
            const uint maxReasonableSampleMs = 30U * 60U * 1000U; // 30-minute safety cap

            foreach (TrackData track in model.Tracks)
            {
                if (track == null)
                {
                    continue;
                }

                foreach (EventData ev in track.Events)
                {
                    if (ev == null || ev.EventType != EventType.Note ||
                        ev.Instrument == null || ev.Instrument.InsNum == 0)
                    {
                        continue;
                    }

                    ushort insNum = ev.Instrument.InsNum;
                    uint lenMs;
                    if (!soundLengths.TryGetValue(insNum, out lenMs))
                    {
                        lenMs = getSoundLengthMilliseconds(insNum);
                        soundLengths[insNum] = lenMs;
                    }
                    if (lenMs == 0 || lenMs > maxReasonableSampleMs)
                    {
                        continue;
                    }

                    double startMs = timeMap.TickToMs(Math.Max(0, ev.VirtualTick) * invVirtualTick);
                    double endMs = startMs + lenMs;
                    if (endMs > maxAudioEndMs)
                    {
                        maxAudioEndMs = endMs;
                    }
                }
            }

            if (maxAudioEndMs <= 0.0 || double.IsNaN(maxAudioEndMs) || double.IsInfinity(maxAudioEndMs))
            {
                return 0;
            }

            double endTickExact = timeMap.MsToTick(maxAudioEndMs);
            if (double.IsNaN(endTickExact) || double.IsInfinity(endTickExact) || endTickExact <= 0.0)
            {
                return 0;
            }
            if (endTickExact >= PlayerData.MaxSafeTick)
            {
                return PlayerData.MaxSafeTick;
            }
            return (int)Math.Ceiling(endTickExact);
        }

        private void ApplyLoadedAudioTail(PlayerData model, ChartDocument document)
        {
            if (model == null || m_audioPlayer == null)
            {
                return;
            }

            int previousMaxTick = model.MaxTick;
            int audioEndTick = ComputeAudioEndTick(model, m_audioPlayer.GetSoundLengthMilliseconds);
            if (audioEndTick > model.AudioEndTick)
            {
                model.AudioEndTick = audioEndTick;
            }

            if (model.MaxTick > previousMaxTick &&
                document != null && document.Form != null && !document.Form.IsDisposed)
            {
                document.Form.Editor?.UpdateDrawableZone();
                document.Form.Editor?.UpdateScrollbars();
                document.Form.Editor?.Redraw();
                document.Form.VerticalSurface?.InvalidateView();
            }
        }

        private readonly HashSet<uint> _mutedMixerTracks = new HashSet<uint>();

        private void SyncTrackMixerMuteStates(PlayerData model)
        {
            _mutedMixerTracks.Clear();
            if (model == null || model.Tracks == null || m_audioPlayer == null)
            {
                return;
            }
            TrackAudioMixer mixer = model.TrackMixer;
            foreach (TrackData track in model.Tracks)
            {
                if (track == null) continue;
                bool muted = mixer != null && !mixer.IsAudible(track.Idx);
                if (muted)
                {
                    _mutedMixerTracks.Add(track.Idx);
                }
                m_audioPlayer.SetTrackMuted(track.Idx, muted);
            }
        }

        private void ActiveTrackMixer_Changed(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => ActiveTrackMixer_Changed(sender, e)));
                return;
            }

            PlayerData model = _documentContext?.Model;
            if (model != null && model.Tracks != null && m_audioPlayer != null)
            {
                TrackAudioMixer mixer = model.TrackMixer;
                HashSet<uint> newlyAudibleTracks = null;
                foreach (TrackData track in model.Tracks)
                {
                    if (track == null) continue;
                    bool audible = mixer == null || mixer.IsAudible(track.Idx);
                    bool wasMuted = _mutedMixerTracks.Contains(track.Idx);
                    if (audible)
                    {
                        _mutedMixerTracks.Remove(track.Idx);
                        if (wasMuted)
                        {
                            if (newlyAudibleTracks == null)
                            {
                                newlyAudibleTracks = new HashSet<uint>();
                            }
                            newlyAudibleTracks.Add(track.Idx);
                        }
                    }
                    else
                    {
                        _mutedMixerTracks.Add(track.Idx);
                    }

                    // Mute/unmute live FMOD voices in place rather than stopping them so long
                    // BGM tracks keep advancing silently and resume immediately when unmuted.
                    m_audioPlayer.SetTrackMuted(track.Idx, !audible);
                }

                if (newlyAudibleTracks != null &&
                    newlyAudibleTracks.Count > 0 &&
                    m_player != null &&
                    m_player.IsPlaying)
                {
                    // If a track was muted before a BGM/pad note started, the sequencer skipped
                    // striking it; restore any still-ringing voices at the exact mid-sample offset
                    // while skipping voices that are already running and were just unmuted.
                    RestoreSoundingVoices(
                        m_player.GetCurrentTick(),
                        exactNativeTick: m_player.GetCurrentTickExact(),
                        includeCurrentTick: true,
                        trackFilter: newlyAudibleTracks,
                        skipAlreadyPlaying: true);
                }
            }
            UpdateStudioRails();
        }

        private void DocumentForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (_closingAll)
            {
                return;
            }

            ChartDocument document = _documents.Find(doc => object.ReferenceEquals(doc.Form, sender));
            if (document == null || !document.IsDirty)
            {
                return;
            }

            string fileNameOnly = Path.GetFileName(document.Context.SourcePath);
            DialogResult result = MessageBox.Show(this,
                StudioLocale.T(
                    "Save changes to " + fileNameOnly + "?",
                    "是否保存对 " + fileNameOnly + " 的修改？"),
                StudioLocale.T("Close chart", "关闭谱面"),
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (result == DialogResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (result == DialogResult.Yes)
            {
                if (!SaveDocument(document))
                {
                    e.Cancel = true;
                    return;
                }
            }
            document.IsDirty = false;
        }

        private bool ConfirmCloseDirtyDocuments()
        {
            foreach (ChartDocument document in _documents.ToArray())
            {
                if (!document.IsDirty)
                {
                    continue;
                }

                document.Form.Activate();
                string fileNameOnly = Path.GetFileName(document.Context.SourcePath);
                DialogResult result = MessageBox.Show(this,
                    StudioLocale.T(
                        "Save changes to " + fileNameOnly + "?",
                        "是否保存对 " + fileNameOnly + " 的修改？"),
                    "DJMax Editor", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (result == DialogResult.Cancel)
                {
                    return false;
                }
                if (result == DialogResult.Yes)
                {
                    if (!SaveDocument(document))
                    {
                        return false;
                    }
                }
                document.IsDirty = false;
            }
            _closingAll = true;
            return true;
        }

        private bool SaveDocument(ChartDocument document)
        {
            if (document == null)
            {
                return false;
            }

            string sourcePath = document.Context.SourcePath;
            if (string.IsNullOrEmpty(sourcePath))
            {
                document.Form.Activate();
                return SaveAsCurrentDocument();
            }
            return SaveFile(sourcePath, 0, document.Context.Model);
        }

        private void DocumentForm_FormClosed(object sender, FormClosedEventArgs e)
        {
            EditorForm form = sender as EditorForm;
            if (form == null)
            {
                return;
            }

            UnwireEditorForm(form);

            if (object.ReferenceEquals(form, m_homeForm))
            {
                m_homeForm = null;
                if (_documents.Count == 0 && !IsDisposed && !Disposing && !_closingAll)
                {
                    m_homeForm = new EditorForm();
                    m_homeForm.CloseButton = false;
                    m_homeForm.CloseButtonVisible = false;
                    WireEditorForm(m_homeForm);
                    m_homeForm.Show(dockPanel, DockState.Document);
                }
                return;
            }

            ChartDocument document = _documents.Find(doc => object.ReferenceEquals(doc.Form, form));
            if (document == null)
            {
                return;
            }

            document.Context.Selection.SelectionChanged -= DocumentSelectionChanged;
            document.Context.Interaction.ToolChanged -= DocumentToolChanged;
            document.Context.UndoManager.OnUndoRedo -= UndoManager_OnUndoRedo;
            _documents.Remove(document);
            m_audioPlayer.ReleaseSoundContext(document.SoundContextKey ?? document.Context.SourcePath ?? string.Empty);

            if (object.ReferenceEquals(_activeDocument, document))
            {
                _activeDocument = null;
                if (_documents.Count > 0)
                {
                    ChartDocument next = _documents[_documents.Count - 1];
                    next.Form.Activate();
                    SetActiveDocument(next);
                }
                else
                {
                    SetActiveDocument(null);
                    ShowHomeForm();
                }
            }
        }

        private void ShowHomeForm()
        {
            if (m_homeForm == null || m_homeForm.IsDisposed)
            {
                m_homeForm = new EditorForm();
                m_homeForm.CloseButton = false;
                m_homeForm.CloseButtonVisible = false;
                WireEditorForm(m_homeForm);
            }
            m_homeForm.Show(dockPanel, DockState.Document);
        }

        private void DocumentSelectionChanged(object sender, EventArgs e)
        {
            if (_documentContext == null ||
                !object.ReferenceEquals(sender, _documentContext.Selection))
            {
                return;
            }
            Editor_OnSelectItem(this, _documentContext.Selection.Items.ToArray());
            UpdateStudioRails();
        }

        private void DocumentToolChanged(object sender, EventArgs e)
        {
            if (_documentContext == null)
            {
                return;
            }
            SyncToolButtons(_documentContext.Interaction.Tool);
            SetStudioStatus(
                "TOOL  " +
                _documentContext.Interaction.Tool.ToString().ToUpperInvariant());
        }

        private bool SaveFile(string filename, int filterIndex = 0, PlayerData model = null)
        {
            if (_ioOperationInProgress || string.IsNullOrWhiteSpace(filename))
            {
                return false;
            }

            model = model ?? m_playerData;
            var extension = Path.GetExtension(filename).ToLower();

            var handler = filterIndex > 0 ?
                _saveHandler.GetHandlerForFilterIndex(filterIndex) :
                _saveHandler.GetHandlerForExtension(extension);
            if (handler == null && model != null && model.SourceFormat.HasValue)
            {
                // Extensionless charts carry no extension for the lookup above (detection
                // is content-based): fall back to the detected format so they still save
                // back to their own path instead of silently doing nothing.
                handler = GetSaveHandlerForFormat(model.SourceFormat.Value);
            }
            if (handler == null)
            {
                return false;
            }

            if (model != null && model.IsReadOnly)
            {
                string formatSuffix = model.SourceFormat.HasValue ? " (" + model.SourceFormat + ")" : "";
                MessageBox.Show(this,
                    StudioLocale.T(
                        "This chart was opened read-only" + formatSuffix +
                        ".\n\nSaving it back is disabled because lossless round-trip and in-game compatibility " +
                        "have not been verified for this format.",
                        "此谱面以只读模式打开" + formatSuffix +
                        "。\n\n该格式的无损回写与游戏内兼容性尚未验证，因此已禁用保存功能。"),
                    StudioLocale.T("Read-only chart", "只读谱面"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            if (handler is BMESaveFile &&
                BmsonChartSerializer.ShouldUseForClassicBmsOverflow(model))
            {
                int requiredKeysounds = BmsChartSerializer.CountRequiredKeysounds(model);
                MessageBox.Show(this,
                    StudioLocale.T(
                        "This chart needs " + requiredKeysounds +
                        " unique keysounds, but classic BMS only has 1,295 usable IDs.\n\n" +
                        "DJMax Editor will save it as BMSON instead. BMSON keeps every keysound and " +
                        "is supported by Pulsus and BmsONE.",
                        "此谱面需要 " + requiredKeysounds +
                        " 个独立音频键音，但经典 BMS 格式仅支持 1,295 个有效 ID。\n\n" +
                        "DJMax Editor 将改为保存为 BMSON 格式，以保留全部音频键音（支持 Pulsus 和 BmsONE）。"),
                    StudioLocale.T("Using BMSON for this chart", "将改用 BMSON 格式保存"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);

                using (var bmsonDialog = new SaveFileDialog())
                {
                    bmsonDialog.Filter = "Be-Music JSON (*.bmson)|*.bmson";
                    bmsonDialog.DefaultExt = "bmson";
                    bmsonDialog.AddExtension = true;
                    bmsonDialog.OverwritePrompt = true;
                    bmsonDialog.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(filename));
                    bmsonDialog.FileName = Path.GetFileNameWithoutExtension(filename) + ".bmson";
                    if (bmsonDialog.ShowDialog(this) != DialogResult.OK) return false;
                    filename = bmsonDialog.FileName;
                }
                handler = new BmsonSaveFile();
            }

            using (var settingsForm = handler.GetSettingsForm())
            {
                if (settingsForm != null)
                {
                    settingsForm.Icon = this.Icon;
                    settingsForm.StartPosition = FormStartPosition.CenterParent;
                    settingsForm.FormBorderStyle = FormBorderStyle.FixedToolWindow;
                    settingsForm.Text = StudioLocale.T("Save as...", "另存为...");
                    if (settingsForm.ShowDialog(this) != DialogResult.OK)
                    {
                        return false;
                    }
                }
            }

            // Pause playback before background serialization so PlayerTimer cannot race with the writer.
            if (m_player.IsPlaying)
            {
                m_player.Pause();
                m_audioPlayer.PauseAllSounds();
                SyncPlayheadOnPause();
            }

            bool ok = false;
            _ioOperationInProgress = true;
            try
            {
                ok = RunWithLoadingDialog(StudioLocale.T("Saving pattern...", "正在保存谱面..."), () =>
                {
                    try
                    {
                        return handler.Save(filename, model);
                    }
                    catch (Exception ex)
                    {
                        DJMaxEditor.Diagnostics.DiagnosticLog.Exception("save.error", ex);
                        return false;
                    }
                });
            }
            finally
            {
                _ioOperationInProgress = false;
            }

            if (!ok)
            {
                MessageBox.Show(this,
                    StudioLocale.T(
                        "The file could not be saved. The target may be unchanged or incomplete; " +
                        "see the local diagnostics log.\n\nLog: ",
                        "无法保存文件，目标文件可能未更改或不完整，请查看本地诊断日志。\n\n日志：") +
                    DJMaxEditor.Diagnostics.DiagnosticLog.LogPath,
                    StudioLocale.T("Save failed", "保存失败"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            else
            {
                DJMaxEditor.Diagnostics.DiagnosticLog.Write("save.ok", filename);
                SetStudioStatus("SAVED  " + Path.GetFileName(filename).ToUpperInvariant());

                ChartDocument saved = _documents.Find(doc =>
                    object.ReferenceEquals(doc.Context.Model, model));
                if (saved != null)
                {
                    if (!string.Equals(saved.Context.SourcePath, filename, StringComparison.OrdinalIgnoreCase))
                    {
                        // Save As to a new path: migrate the FMOD sound context only if no other
                        // open document owns the destination key.
                        bool destOwnedByOther = _documents.Any(doc =>
                            !object.ReferenceEquals(doc, saved) &&
                            string.Equals(doc.SoundContextKey, filename, StringComparison.OrdinalIgnoreCase));
                        if (!destOwnedByOther)
                        {
                            string oldKey = saved.SoundContextKey ?? saved.Context.SourcePath ?? string.Empty;
                            m_audioPlayer.RenameSoundContext(oldKey, filename);
                            saved.SoundContextKey = filename;
                        }
                        saved.Context.SetSourcePath(filename);
                        UpdateStudioRails();
                    }
                    saved.IsDirty = false;
                    UpdateDocumentTabTitle(saved);
                }
            }

            DrainDeferredExternalOpens();
            return ok;
        }

        private TResult RunWithLoadingDialog<TResult>(string message, Func<TResult> work)
        {
            TResult result = default(TResult);
            Exception captured = null;
            int started = 0;
            using (var done = new ManualResetEventSlim(false))
            using (var loading = new LoadingForm { DisplayedMessage = message })
            {
                var worker = new Thread(() =>
                {
                    try
                    {
                        result = work();
                    }
                    catch (Exception ex)
                    {
                        captured = ex;
                    }
                    finally
                    {
                        done.Set();
                        try
                        {
                            SpinWait.SpinUntil(() => loading.IsHandleCreated || loading.IsDisposed, 2000);
                            if (!loading.IsDisposed && loading.IsHandleCreated)
                            {
                                loading.BeginInvoke(new Action(() =>
                                {
                                    if (!loading.IsDisposed)
                                    {
                                        loading.Close();
                                    }
                                }));
                            }
                        }
                        catch (Exception ex)
                        {
                            DJMaxEditor.Diagnostics.DiagnosticLog.Exception("loading.close", ex);
                        }
                    }
                })
                {
                    IsBackground = true
                };

                loading.FormClosing += (s, e) =>
                {
                    if (e.CloseReason == CloseReason.UserClosing && !done.IsSet)
                    {
                        e.Cancel = true;
                    }
                };
                loading.Shown += (s, e) =>
                {
                    if (Interlocked.Exchange(ref started, 1) == 0)
                    {
                        worker.Start();
                    }
                };
                loading.ShowDialog(this);
                if (Volatile.Read(ref started) == 0)
                {
                    result = work();
                }
                else
                {
                    worker.Join();
                }
            }

            if (captured != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
            }
            return result;
        }

        private void DrainDeferredExternalOpens()
        {
            if (_ioOperationInProgress || IsDisposed)
            {
                return;
            }
            while (_deferredExternalOpens.Count > 0 && !_ioOperationInProgress && !IsDisposed)
            {
                string next = _deferredExternalOpens.Dequeue();
                if (!string.IsNullOrEmpty(next) && File.Exists(next))
                {
                    OpenFile(next);
                }
            }
        }

        private void SaveCurrentDocument()
        {
            if (_activeDocument == null || m_playerData == null)
            {
                return;
            }

            SaveDocument(_activeDocument);
        }

        private void SetFollowPlayback(bool follow)
        {
            m_editorForm.Editor.FollowTracksProgressWhilePlaying = follow;
            follwTrackPrgressToolStripMenuItem.Checked = follow;
            if (m_documentRail != null)
            {
                m_documentRail.SetFollowPlayback(follow);
            }
        }

        private void UpdateViewMenuVisuals()
        {
            if (m_splitViewMenuItem != null)
            {
                m_splitViewMenuItem.Checked = _splitViewEnabled;
            }
            if (m_docSplitMenuItem != null)
            {
                m_docSplitMenuItem.Checked = _documentSplitEnabled;
            }
            if (m_viewMenuButton != null)
            {
                bool anyActive = _splitViewEnabled || _documentSplitEnabled;
                m_viewMenuButton.ForeColor = anyActive
                    ? StudioDesignSystem.PulseCyan
                    : StudioDesignSystem.Muted;
            }
        }

        private void SetSplitView(bool split)
        {
            _splitViewEnabled = split;
            foreach (var form in _wiredEditorForms)
            {
                if (form.IsDisposed)
                {
                    continue;
                }
                form.Editor.SplitViewEnabled = split;
            }
            UpdateViewMenuVisuals();
            Properties.Settings.Default.SplitEditorPanes = split;
            Properties.Settings.Default.Save();
        }

        private void SetDocumentSplit(bool split)
        {
            if (split && _documents.Count < 2)
            {
                UpdateViewMenuVisuals();
                SetStudioStatus(StudioLocale.T(
                    "OPEN TWO CHARTS TO USE DUAL CHART VIEW",
                    "请先打开至少两个谱面再启用双谱面对比"));
                return;
            }

            _documentSplitEnabled = split;
            UpdateViewMenuVisuals();

            if (split)
            {
                ApplyDocumentSplit();
            }
            else
            {
                MergeDocumentPanes();
            }
        }

        private void ApplyDocumentSplit()
        {
            if (_activeDocument == null || _activeDocument.Form.IsDisposed)
            {
                return;
            }

            ChartDocument anchor = _documents.Find(
                doc => !object.ReferenceEquals(doc, _activeDocument));
            DockPane anchorPane = anchor == null ? null : anchor.Form.DockHandler.Pane;
            EditorForm activeForm = _activeDocument.Form;
            if (anchorPane == null)
            {
                return;
            }

            if (object.ReferenceEquals(activeForm.DockHandler.Pane, anchorPane))
            {
                activeForm.Show(anchorPane, DockAlignment.Bottom, 0.5);
            }
            activeForm.Activate();
        }

        private void MergeDocumentPanes()
        {
            if (_documents.Count == 0)
            {
                return;
            }

            DockPane primary = _documents[0].Form.DockHandler.Pane;
            if (primary == null)
            {
                return;
            }

            foreach (ChartDocument doc in _documents)
            {
                DockPane pane = doc.Form.DockHandler.Pane;
                if (pane != null && !object.ReferenceEquals(pane, primary))
                {
                    doc.Form.Show(primary, (IDockContent)null);
                }
            }

            if (_activeDocument != null && !_activeDocument.Form.IsDisposed)
            {
                _activeDocument.Form.Activate();
            }
        }

        private int GetActiveZoomPercent()
        {
            if (m_editorForm == null)
            {
                return 100;
            }
            return (int)Math.Round(m_editorForm.ActiveZoomFactor * 100f);
        }

        private void UpdateZoomDisplay()
        {
            int percent = GetActiveZoomPercent();
            if (percent != m_lastZoomPercent)
            {
                m_lastZoomPercent = percent;
                if (m_documentRail != null)
                {
                    m_documentRail.SetZoomPercent(percent);
                }
            }
        }

        private IOpenFile GetHandlerForFormat(DJMaxEditor.Files.FormatDetection.ChartFormat format)
        {
            switch (format)
            {
                case DJMaxEditor.Files.FormatDetection.ChartFormat.PtffDecrypted:
                    return _loadHandler.GetHandlerForExtension(".pt");
                case DJMaxEditor.Files.FormatDetection.ChartFormat.TrailerRespectV:
                    return _loadHandler.GetHandlerForExtension(".bytes");
                case DJMaxEditor.Files.FormatDetection.ChartFormat.CyclonXml:
                    return _loadHandler.GetHandlerForExtension(".xml");
                case DJMaxEditor.Files.FormatDetection.ChartFormat.BmsClassic:
                    return _loadHandler.GetHandlerForExtension(".bms");
                case DJMaxEditor.Files.FormatDetection.ChartFormat.TechmaniaTrack:
                    return _loadHandler.GetHandlerForExtension(".tech");
                case DJMaxEditor.Files.FormatDetection.ChartFormat.Ez2OnEzff:
                    return _loadHandler.GetHandlerForExtension(".ez");
                default:
                    return null;
            }
        }

        // Save-side counterpart of GetHandlerForFormat: the fallback that lets charts
        // opened without an extension (or with one no handler claims) save back to their
        // own path with the serializer their detected format implies.
        private ISaveFile GetSaveHandlerForFormat(DJMaxEditor.Files.FormatDetection.ChartFormat format)
        {
            switch (format)
            {
                case DJMaxEditor.Files.FormatDetection.ChartFormat.PtffDecrypted:
                case DJMaxEditor.Files.FormatDetection.ChartFormat.PtffEncryptedTechnika:
                    return _saveHandler.GetHandlerForExtension(".pt");
                case DJMaxEditor.Files.FormatDetection.ChartFormat.TrailerRespectV:
                    return _saveHandler.GetHandlerForExtension(".bytes");
                case DJMaxEditor.Files.FormatDetection.ChartFormat.BmsClassic:
                    return _saveHandler.GetHandlerForExtension(".bms");
                case DJMaxEditor.Files.FormatDetection.ChartFormat.TechmaniaTrack:
                    return _saveHandler.GetHandlerForExtension(".tech");
                case DJMaxEditor.Files.FormatDetection.ChartFormat.Ez2OnEzff:
                    return _saveHandler.GetHandlerForExtension(".ez");
                default:
                    return null;
            }
        }

        private void ShowOnUi(Action action)
        {
            if (action == null || IsDisposed || Disposing || !IsHandleCreated)
            {
                return;
            }
            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (!IsDisposed)
                        {
                            action();
                        }
                    }));
                }
                catch (ObjectDisposedException)
                {
                }
                catch (InvalidOperationException)
                {
                }
            }
            else
            {
                action();
            }
        }

        // A multi-difficulty track.tech container opens one pattern at a time; the chooser
        // picks which slot imports while every other slot is retained verbatim for save-back.
        private bool ChooseTechPattern(DJMaxEditor.Files.Tech.TechOpenFile handler, string filename)
        {
            handler.SelectedPatternIndex = 0;
            var patterns = handler.EnumeratePatterns(filename);
            if (patterns == null || patterns.Count <= 1)
            {
                return true;
            }

            using (var picker = new DJMaxEditor.Files.Tech.TechPatternPickerForm(patterns))
            {
                picker.Icon = this.Icon;
                if (picker.ShowDialog(this) != DialogResult.OK)
                {
                    return false;
                }
                handler.SelectedPatternIndex = picker.SelectedPatternIndex;
                return true;
            }
        }

        private sealed class LoadResult
        {
            public PlayerData Data;
            public string FullName;
            public string FileName;
            public bool Success;
            public DJMaxEditor.Files.ChartLoadException LoadException;
            public Exception UnexpectedException;
        }

        private void ExecuteLoadWithDialog(
            string loadingMessage,
            string filename,
            bool readOnly,
            DJMaxEditor.Files.FormatDetection.ChartFormat sourceFormat,
            Func<PlayerData> loader)
        {
            FileInfo fi = new FileInfo(filename);
            _ioOperationInProgress = true;
            LoadResult outcome;
            try
            {
                outcome = RunWithLoadingDialog(loadingMessage, () =>
                {
                    var res = new LoadResult { FullName = fi.FullName, FileName = fi.Name };
                    Logs.Write("Opening file {0}", filename);
                    try
                    {
                        PlayerData data = loader();
                        if (data == null)
                        {
                            Logs.Write("Failed to open ({0})", filename);
                            res.Success = false;
                            return res;
                        }
                        data.IsReadOnly = data.IsReadOnly || readOnly;
                        if (data.SourceFormat == null)
                        {
                            data.SourceFormat = sourceFormat;
                        }
                        res.Data = data;
                        res.Success = true;
                        return res;
                    }
                    catch (DJMaxEditor.Files.ChartLoadException ex)
                    {
                        DJMaxEditor.Diagnostics.DiagnosticLog.Write("open.error", fi.Name + ": " + ex);
                        res.LoadException = ex;
                        return res;
                    }
                    catch (Exception ex)
                    {
                        DJMaxEditor.Diagnostics.DiagnosticLog.Exception("open.unexpected", ex);
                        res.UnexpectedException = ex;
                        return res;
                    }
                });
            }
            finally
            {
                _ioOperationInProgress = false;
            }

            if (IsDisposed || outcome == null)
            {
                return;
            }

            if (outcome.LoadException != null)
            {
                ShowChartLoadError(outcome.FileName, outcome.LoadException);
            }
            else if (outcome.UnexpectedException != null)
            {
                ShowUnexpectedLoadError(outcome.FileName, outcome.UnexpectedException);
            }
            else
            {
                OpenFileComplete(outcome.Data, outcome.Success ? outcome.FullName : outcome.FileName, outcome.Success);
            }

            DrainDeferredExternalOpens();
        }

        private void OpenFile(string filename, int filterIndex = 0)
        {
            if (string.IsNullOrEmpty(filename) || false == File.Exists(filename))
            {
                return;
            }

            if (_ioOperationInProgress)
            {
                _deferredExternalOpens.Enqueue(filename);
                return;
            }

            byte[] data;
            try
            {
                data = DJMaxEditor.Files.SafeChartPath.ReadFileBytesBounded(filename);
            }
            catch (DJMaxEditor.Files.ChartLoadException ex)
            {
                DJMaxEditor.Diagnostics.DiagnosticLog.Write("open.oversized", Path.GetFileName(filename) + ": " + ex.Message);
                ShowChartLoadError(Path.GetFileName(filename), ex);
                return;
            }
            catch (Exception ex)
            {
                DJMaxEditor.Diagnostics.DiagnosticLog.Exception("open.read", ex);
                MessageBox.Show(this,
                    StudioLocale.T("The file could not be read.\n\n", "无法读取该文件。\n\n") + ex.Message,
                    StudioLocale.T("Load file error", "加载文件错误"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // Content-based detection is authoritative; the extension is only a hint (a .pt file that is
            // really a Respect V trailer chart must NOT be force-routed to the PTFF parser, and a .bytes
            // file is still validated). Detection never decrypts and never touches the network.
            var extension = Path.GetExtension(filename).ToLower();
            var detection = DJMaxEditor.Files.FormatDetection.ChartFormatDetector.Detect(data, extension);
            DJMaxEditor.Diagnostics.DiagnosticLog.Write("open.detect", Path.GetFileName(filename) + ": " + detection);

            // Opening an EZ2ON .ezi keysound index (including empty 0-byte .ezi files) next to its
            // companion .ez chart redirects to the .ez chart so tab title, deduplication, editing,
            // and saving all target the chart.
            bool isEziRedirectCandidate =
                (detection.Format == DJMaxEditor.Files.FormatDetection.ChartFormat.Ez2OnEzff &&
                 !DJMaxEditor.Files.Ez2On.EzffOpenFile.IsEzffBinary(data)) ||
                (string.Equals(extension, ".ezi", StringComparison.OrdinalIgnoreCase) &&
                 !detection.IsOpenable);
            if (isEziRedirectCandidate &&
                DJMaxEditor.Files.Ez2On.EzffOpenFile.TryResolveCompanionEz(filename, out string companionEz))
            {
                try
                {
                    byte[] ezBytes = DJMaxEditor.Files.SafeChartPath.ReadFileBytesBounded(companionEz);
                    var ezDetection = DJMaxEditor.Files.FormatDetection.ChartFormatDetector.Detect(ezBytes, ".ez");
                    if (ezDetection.Format == DJMaxEditor.Files.FormatDetection.ChartFormat.Ez2OnEzff &&
                        ezDetection.IsOpenable &&
                        DJMaxEditor.Files.Ez2On.EzffOpenFile.IsEzffBinary(ezBytes))
                    {
                        DJMaxEditor.Diagnostics.DiagnosticLog.Write(
                            "open.ezi",
                            Path.GetFileName(filename) + " -> " + Path.GetFileName(companionEz));
                        filename = companionEz;
                        data = ezBytes;
                        detection = ezDetection;
                    }
                }
                catch (Exception ex)
                {
                    DJMaxEditor.Diagnostics.DiagnosticLog.Exception("open.ezi.companion", ex);
                }
            }

            // Positively-identified encrypted Technika/Trilogy charts are decrypted OFFLINE (no network)
            // via the local PtCodec, on explicit user confirmation. This only runs after a positive
            // encrypted identification — never as a fallback for a generic parse failure.
            if (detection.Format == DJMaxEditor.Files.FormatDetection.ChartFormat.PtffEncryptedTechnika)
            {
                OpenEncryptedPt(filename, data, detection);
                return;
            }

            if (!detection.IsOpenable)
            {
                ShowLoadDiagnostic(Path.GetFileName(filename), detection);
                return;
            }

            var handler = GetHandlerForFormat(detection.Format);
            if (handler == null)
            {
                ShowLoadDiagnostic(Path.GetFileName(filename), detection);
                return;
            }

            var techHandler = handler as DJMaxEditor.Files.Tech.TechOpenFile;
            if (techHandler != null && !ChooseTechPattern(techHandler, filename))
            {
                return;
            }

            using (var settingsForm = handler.GetSettingsForm())
            {
                if (settingsForm != null)
                {
                    settingsForm.Icon = this.Icon;
                    settingsForm.StartPosition = FormStartPosition.CenterParent;
                    settingsForm.FormBorderStyle = FormBorderStyle.FixedToolWindow;
                    settingsForm.Text = StudioLocale.T("Loading file...", "正在加载文件...");
                    if (settingsForm.ShowDialog(this) != DialogResult.OK)
                    {
                        return;
                    }
                }
            }

            var det = detection;
            ExecuteLoadWithDialog(
                StudioLocale.T("Loading pattern...", "正在加载谱面..."),
                filename,
                det.IsReadOnly,
                det.Format,
                () => handler.Open(filename, out PlayerData parsed) ? parsed : null);
        }

        // Offline decrypt-to-open for encrypted Technika/Trilogy charts. No network, no external process,
        // no temp files: PtCodec runs in-process on the bytes already in memory. The decrypted output is
        // re-validated as a real PTFF chart before it is allowed near the parser.
        private void OpenEncryptedPt(string filename, byte[] data,
            DJMaxEditor.Files.FormatDetection.FormatDetectionResult detection)
        {
            string name = Path.GetFileName(filename);

            var choice = MessageBox.Show(this,
                StudioLocale.T(
                    "This is an encrypted Technika/Trilogy chart.\n\n" +
                    "Decrypt it offline and open it? Decryption runs entirely on this machine " +
                    "(no upload, no network request). The original file is not modified.\n\n" +
                    "File: " + name +
                    (string.IsNullOrEmpty(detection.Evidence) ? "" : "\nEvidence: " + detection.Evidence),
                    "这是一个加密的 Technika/Trilogy 谱面。\n\n" +
                    "是否离线解密并打开？解密完全在本地执行（不上传、无网络请求），原文件不会被修改。\n\n" +
                    "文件：" + name +
                    (string.IsNullOrEmpty(detection.Evidence) ? "" : "\n特征：" + detection.Evidence)),
                StudioLocale.T("Decrypt encrypted chart?", "是否解密加密谱面？"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (choice != DialogResult.Yes)
            {
                DJMaxEditor.Diagnostics.DiagnosticLog.Write("open.decrypt", name + ": declined by user");
                return;
            }

            byte[] decrypted;
            try
            {
                decrypted = DJMaxEditor.Files.pt.PtCodec.Decrypt(data);
            }
            catch (Exception ex)
            {
                DJMaxEditor.Diagnostics.DiagnosticLog.Exception("open.decrypt", ex);
                MessageBox.Show(this,
                    StudioLocale.T(
                        "The chart could not be decrypted.\n\n" + ex.Message +
                        "\n\nFile: " + name + "\nThe file was not modified.",
                        "无法解密该谱面。\n\n" + ex.Message +
                        "\n\n文件：" + name + "\n原文件未被修改。"),
                    StudioLocale.T("Decryption failed", "解密失败"),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Re-validate: the decrypted bytes must present as a genuine decrypted PTFF chart (PTFF + EZTR),
            // otherwise the wrong key/format produced garbage and we must not feed it to the parser.
            var reDetect = DJMaxEditor.Files.FormatDetection.ChartFormatDetector.Detect(decrypted, ".pt");
            DJMaxEditor.Diagnostics.DiagnosticLog.Write("open.decrypt", name + " -> " + reDetect);

            if (reDetect.Format != DJMaxEditor.Files.FormatDetection.ChartFormat.PtffDecrypted)
            {
                MessageBox.Show(this,
                    StudioLocale.T(
                        "Decryption did not produce a valid chart (no PTFF/EZTR structure was found). " +
                        "This file may use a different key or format.\n\n" +
                        "File: " + name +
                        (string.IsNullOrEmpty(reDetect.Evidence) ? "" : "\nDecrypted evidence: " + reDetect.Evidence),
                        "解密结果不是有效的谱面结构（未发现 PTFF/EZTR）。该文件可能使用了其他密钥或格式。\n\n" +
                        "文件：" + name +
                        (string.IsNullOrEmpty(reDetect.Evidence) ? "" : "\n解密特征：" + reDetect.Evidence)),
                    StudioLocale.T("Decryption produced invalid data", "解密结果无效"),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var handler = GetHandlerForFormat(DJMaxEditor.Files.FormatDetection.ChartFormat.PtffDecrypted)
                as PTOpenFile;
            if (handler == null)
            {
                ShowLoadDiagnostic(name, detection);
                return;
            }

            ExecuteLoadWithDialog(
                StudioLocale.T("Decrypting and loading pattern...", "正在解密并加载谱面..."),
                filename,
                false,
                DJMaxEditor.Files.FormatDetection.ChartFormat.PtffEncryptedTechnika,
                () => handler.OpenFromBytes(filename, decrypted, true, out PlayerData parsed) ? parsed : null);
        }

        private void ShowLoadDiagnostic(string filename, DJMaxEditor.Files.FormatDetection.FormatDetectionResult detection)
        {
            string title;
            string message;
            switch (detection.Format)
            {
                case DJMaxEditor.Files.FormatDetection.ChartFormat.PtffEncryptedTechnika:
                    title = StudioLocale.T("Encrypted DJMax chart", "加密的 DJMax 谱面");
                    message = StudioLocale.T(
                        "This file appears to be an encrypted Technika or Trilogy chart.\n\n" +
                        "Offline decryption is available (no network is used), but it could not be " +
                        "started for this file. No data was uploaded and the file was not modified.",
                        "该文件疑似为加密的 Technika 或 Trilogy 谱面。\n\n" +
                        "离线解密（无网络请求）无法对此文件启动，未上传任何数据，原文件未被修改。");
                    break;
                case DJMaxEditor.Files.FormatDetection.ChartFormat.Malformed:
                    title = StudioLocale.T("Chart file is malformed", "谱面文件格式损坏");
                    message = StudioLocale.T(
                        "The chart contains an invalid offset, count, or truncated data block. " +
                        "The file was not modified.",
                        "该谱面包含无效偏移、数量或被截断的数据块，原文件未被修改。");
                    break;
                default:
                    title = StudioLocale.T("Unsupported chart format", "不支持的谱面格式");
                    message = StudioLocale.T(
                        "The file does not match PTFF, encrypted Technika, Respect V / Technika Q trailer, " +
                        "EZ2ON EZFF (.ez/.ezi), classic BMS, TECHMANIA (.tech), or Cyclon XML format. " +
                        "No decryption or network request was attempted.",
                        "该文件不匹配 PTFF、加密 Technika、Respect V / Technika Q、EZ2ON EZFF (.ez/.ezi)、" +
                        "经典 BMS、TECHMANIA (.tech) 或 Cyclon XML 格式，未执行解密或网络请求。");
                    break;
            }

            message += StudioLocale.T("\n\nFile: ", "\n\n文件：") + filename;
            if (!string.IsNullOrEmpty(detection.Evidence)) message += StudioLocale.T("\nEvidence: ", "\n特征：") + detection.Evidence;
            if (detection.FailureReason != null) message += StudioLocale.T("\nReason: ", "\n原因：") + detection.FailureReason;
            if (detection.Offset.HasValue) message += StudioLocale.T("\nOffset: 0x", "\n偏移：0x") + detection.Offset.Value.ToString("X");

            MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void ShowChartLoadError(string filename, DJMaxEditor.Files.ChartLoadException ex)
        {
            string offset = ex.Offset.HasValue ? StudioLocale.T("\nOffset: 0x", "\n偏移：0x") + ex.Offset.Value.ToString("X") : "";
            MessageBox.Show(this,
                StudioLocale.T(
                    "The chart could not be read: " + ex.Message +
                    "\n\nFile: " + filename + "\nError type: " + ex.Kind + offset +
                    "\n\nThe file was not modified.",
                    "无法读取该谱面：" + ex.Message +
                    "\n\n文件：" + filename + "\n错误类型：" + ex.Kind + offset +
                    "\n\n原文件未被修改。"),
                StudioLocale.T("Chart could not be read", "无法读取谱面"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void ShowUnexpectedLoadError(string filename, Exception ex)
        {
            MessageBox.Show(this,
                StudioLocale.T(
                    "An unexpected error occurred while loading the chart. It was logged locally.\n\n" +
                    ex.Message + "\n\nFile: " + filename + "\nLog: " + DJMaxEditor.Diagnostics.DiagnosticLog.LogPath,
                    "加载谱面时发生意外错误，详细信息已写入本地诊断日志。\n\n" +
                    ex.Message + "\n\n文件：" + filename + "\n日志：" + DJMaxEditor.Diagnostics.DiagnosticLog.LogPath),
                StudioLocale.T("Load file error", "加载文件错误"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private void TryOpenFromCommandLine()
        {
            if (_startupFiles == null)
            {
                return;
            }

            foreach (var fileToLoad in _startupFiles)
            {
                if (String.IsNullOrEmpty(fileToLoad) || !File.Exists(fileToLoad))
                {
                    continue;
                }
                OpenFile(fileToLoad);
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            // Host the single-instance pipe: files passed to later processes are forwarded
            // here and opened as tabs in this one.
            try
            {
                _singleInstanceServer = SingleInstance.StartServer(paths =>
                {
                    try
                    {
                        if (IsDisposed || !IsHandleCreated)
                        {
                            return;
                        }
                        BeginInvoke(new Action(() => OnExternalOpen(paths)));
                    }
                    catch (Exception ex)
                    {
                        DJMaxEditor.Diagnostics.DiagnosticLog.Exception("singleinstance.invoke", ex);
                    }
                });
            }
            catch (Exception ex)
            {
                DJMaxEditor.Diagnostics.DiagnosticLog.Exception("singleinstance.server.start", ex);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StudioLocale.LanguageChanged -= OnMainFormLocaleChanged;
            if (_subscribedMixerModel != null)
            {
                _subscribedMixerModel.TrackMixer.Changed -= ActiveTrackMixer_Changed;
                _subscribedMixerModel = null;
            }
            Logs.OnLogWrite -= this.Logs_OnWrite;
            DJMaxEditor.Controls.Editor.Renderers.TechnikaHdAssets.AssetsChanged -= TechnikaAssets_Changed;
            StopPlaybackLoops();
            LongIntervaleTimer?.Stop();

            if (toolStripButton1 != null) toolStripButton1.Image = null;
            if (playPauseToolStripMenuItem != null) playPauseToolStripMenuItem.Image = null;
            for (int i = 0; i < m_ownedMenuIconItems.Count; i++)
            {
                if (m_ownedMenuIconItems[i] != null && !m_ownedMenuIconItems[i].IsDisposed)
                {
                    m_ownedMenuIconItems[i].Image = null;
                }
            }
            m_ownedMenuIconItems.Clear();
            m_toolbarPlayIcon = null;
            m_toolbarPauseIcon = null;
            m_menuPlayIcon = null;
            m_menuPauseIcon = null;
            for (int i = 0; i < m_ownedMenuIcons.Count; i++)
            {
                m_ownedMenuIcons[i]?.Dispose();
            }
            m_ownedMenuIcons.Clear();

            if (_singleInstanceServer != null)
            {
                _singleInstanceServer.Dispose();
                _singleInstanceServer = null;
            }
            if (m_fmod != null && !m_fmod.IsDisposed)
            {
                m_fmod.Dispose();
                m_fmod = null;
            }
            if (m_bgaPreview != null && !m_bgaPreview.IsDisposed)
            {
                m_bgaPreview.Dispose();
                m_bgaPreview = null;
            }
            if (m_preview != null && !m_preview.IsDisposed)
            {
                m_preview.Dispose();
                m_preview = null;
            }
            if (m_findNotesForm != null && !m_findNotesForm.IsDisposed)
            {
                m_findNotesForm.Dispose();
                m_findNotesForm = null;
            }
            if (m_commandPalette != null && !m_commandPalette.IsDisposed)
            {
                m_commandPalette.Dispose();
                m_commandPalette = null;
            }
            if (m_audioPlayer != null)
            {
                m_audioPlayer.Dispose();
                m_audioPlayer = null;
            }
            base.OnFormClosed(e);
        }

        private void OnExternalOpen(string[] paths)
        {
            // Bring the editor up before any dialog is shown: the settings dialog and the
            // loading form are modal, and a background process cannot pop them to the front.
            ForceForeground();
            if (paths != null)
            {
                foreach (var path in paths)
                {
                    if (String.IsNullOrEmpty(path) || !File.Exists(path))
                    {
                        continue;
                    }
                    OpenFile(path);
                }
            }
        }

        private void ForceForeground()
        {
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            if (!Visible)
            {
                Show();
            }

            // SetForegroundWindow is restricted for background processes; attaching to the
            // foreground thread's input queue is the usual way to make it stick.
            IntPtr foreground = NativeMethods.GetForegroundWindow();
            uint foregroundProcessId;
            uint foregroundThread = NativeMethods.GetWindowThreadProcessId(foreground, out foregroundProcessId);
            uint currentThread = NativeMethods.GetCurrentThreadId();
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                NativeMethods.AttachThreadInput(currentThread, foregroundThread, true);
                NativeMethods.SetForegroundWindow(Handle);
                NativeMethods.BringWindowToTop(Handle);
                NativeMethods.AttachThreadInput(currentThread, foregroundThread, false);
            }
            else
            {
                NativeMethods.SetForegroundWindow(Handle);
            }
            Activate();
        }

        private static class NativeMethods
        {
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
            public static extern bool SetForegroundWindow(IntPtr hWnd);

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            public static extern IntPtr GetForegroundWindow();

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
            public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

            [System.Runtime.InteropServices.DllImport("kernel32.dll")]
            public static extern uint GetCurrentThreadId();

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
            public static extern bool BringWindowToTop(IntPtr hWnd);

            [System.Runtime.InteropServices.DllImport("winmm.dll")]
            public static extern uint timeBeginPeriod(uint uPeriod);

            [System.Runtime.InteropServices.DllImport("winmm.dll")]
            public static extern uint timeEndPeriod(uint uPeriod);
        }

        private void Form1_Shown(object sender, EventArgs e)
        {
            StudioTheme.ApplyNativeDarkMode(this);
            TryOpenFromCommandLine();
        }

        private void LongIntervaleTimer_Tick(object sender, EventArgs e)
        {
            if (m_fmod != null && !m_fmod.IsDisposed && m_fmod.Visible && m_audioPlayer != null)
            {
                m_fmod.UpdateDebugInfo(m_audioPlayer.GetDebugInfo());
            }
        }

        private void CheckAndUpdatePlayPauseIcons()
        {
            bool isPaused = m_player.IsPaused;
            bool isStopped = m_player.IsStopped;

            if (isPaused != m_isPaused || isStopped)
            {
                m_isPaused = isPaused;

                if (m_isPaused || isStopped)
                {
                    m_isPaused = true;
                    StudioTheme.BindMenuIcon(toolStripButton1, StudioMenuIcon.PlayPause);
                    StudioTheme.BindMenuIcon(playPauseToolStripMenuItem, StudioMenuIcon.PlayPause);
                    if (m_toolbarPlayIcon != null)
                    {
                        toolStripButton1.Image = m_toolbarPlayIcon;
                    }
                    if (m_menuPlayIcon != null)
                    {
                        playPauseToolStripMenuItem.Image = m_menuPlayIcon;
                    }
                }
                else
                {
                    StudioTheme.BindMenuIcon(toolStripButton1, StudioMenuIcon.Pause);
                    StudioTheme.BindMenuIcon(playPauseToolStripMenuItem, StudioMenuIcon.Pause);
                    if (m_toolbarPauseIcon != null)
                    {
                        toolStripButton1.Image = m_toolbarPauseIcon;
                    }
                    if (m_menuPauseIcon != null)
                    {
                        playPauseToolStripMenuItem.Image = m_menuPauseIcon;
                    }
                }
            }
        }

        private int m_pausedNativeTick = -1;

        private void toolStripButton1_Click(object sender, EventArgs e)
        {
            if (!m_player.IsReady)
            {
                return;
            }

            // Resume directly when paused at the exact spot we paused on so every active
            // FMOD voice (BGM + ringing keysounds) continues without any re-seek drop.
            if (m_player.IsPaused &&
                m_pausedNativeTick >= 0 &&
                GetPlayheadNativeTick() == m_pausedNativeTick)
            {
                m_pausedNativeTick = -1;
                SyncTrackMixerMuteStates(m_playerData);
                m_player.Resume();
                m_audioPlayer.PauseAllSounds();
                RestoreSoundingVoices(
                    m_player.GetCurrentTick(),
                    exactNativeTick: m_player.GetCurrentTickExact(),
                    includeCurrentTick: true,
                    trackFilter: null,
                    skipAlreadyPlaying: true);
                EnsureGameplayPreviewVisibleForPlayback();
                return;
            }

            // Stopped or seeked while paused: start from the parked playhead so keysound
            // checks can begin mid-chart (click empty timeline to move it). Playing: pause.
            // After natural end the playhead still sits at MaxTick while Player.Reset()
            // already zeroed the sequencer — start from 0 in that case.
            if (m_player.IsStopped || m_player.IsPaused)
            {
                m_pausedNativeTick = -1;
                int tick = GetPlayheadNativeTick();
                if (IsNativeTickAtOrPastEnd(tick))
                {
                    tick = 0;
                    SeekPlayheadAndMaybePlay(0, forcePlay: false);
                }
                m_audioPlayer.StopAllSounds();
                SyncTrackMixerMuteStates(m_playerData);
                m_player.Play(tick);
                RestoreSoundingVoices(tick);
                SyncPreviewToPlayhead();
                EnsureGameplayPreviewVisibleForPlayback();
            }
            else
            {
                m_player.Pause();
                m_audioPlayer.PauseAllSounds();
                SyncPlayheadOnPause();
            }
        }

        private void SyncPlayheadOnPause()
        {
            int pausedTick = m_player.GetCurrentTick();
            int virtualTick = pausedTick * EventData.VirtualTickSize;
            double exactVirtualTick = Math.Min(
                m_player.GetCurrentTickExact() * EventData.VirtualTickSize,
                virtualTick + EventData.VirtualTickSize - 1);
            if (m_editorForm != null && m_editorForm.ActiveSurface != null)
            {
                m_editorForm.ActiveSurface.PlayheadVirtualTick = virtualTick;
                m_editorForm.ActiveSurface.PlayheadPositionVirtualTick = exactVirtualTick;
            }
            if (_documentContext != null && _documentContext.Model != null)
            {
                _documentContext.Model.CurrentTick = pausedTick;
                _documentContext.Model.SmoothVirtualCurrentTick = exactVirtualTick;
            }
            m_pausedNativeTick = pausedTick;
        }

        private void ResetPlayheadToStart()
        {
            m_pausedNativeTick = -1;
            m_lastPlaybackVirtualTick = -1;
            if (m_editorForm != null && m_editorForm.ActiveSurface != null)
            {
                m_editorForm.ActiveSurface.PlayheadVirtualTick = 0;
                m_editorForm.ActiveSurface.PlayheadPositionVirtualTick = 0;
                m_editorForm.ActiveSurface.InvalidateView();
            }
            if (_documentContext != null && _documentContext.Model != null)
            {
                _documentContext.Model.CurrentTick = 0;
                _documentContext.Model.SmoothVirtualCurrentTick = 0;
            }
            currentProgress.Text = "00:00.000  |  TICK 0";
            SyncPreviewToPlayhead();
        }

        /// <summary>Native sequencer tick under the playhead (virtual / VirtualTickSize).</summary>
        private int GetPlayheadNativeTick()
        {
            if (m_editorForm == null || m_editorForm.ActiveSurface == null)
            {
                return 0;
            }
            int virtualTick = m_editorForm.ActiveSurface.PlayheadVirtualTick;
            int tick = virtualTick / EventData.VirtualTickSize;
            return tick < 0 ? 0 : tick;
        }

        /// <summary>
        /// True when the playhead is at/past the authored end — the spot left after
        /// natural song end, where pressing Play would instantly re-stop.
        /// </summary>
        private bool IsNativeTickAtOrPastEnd(int nativeTick)
        {
            if (m_playerData == null)
            {
                return false;
            }
            int maxTick = m_playerData.MaxTick;
            return maxTick > 0 && nativeTick >= maxTick;
        }

        private void toolStripButton2_Click(object sender, EventArgs e)
        {
            m_audioPlayer.StopAllSounds();
            //RenderTimer.Enabled = false;
            m_player.Reset();
            ResetPlayheadToStart();
        }

        private void zoomMenu_DropDownItemClicked(object sender, ToolStripItemClickedEventArgs e)
        {
            /*
            foreach (ToolStripMenuItem it in zoomMenu.DropDown.Items) {
                it.Checked = false;
            }
                
            (e.ClickedItem as ToolStripMenuItem).Checked = true;

            String s = e.ClickedItem.Text;

            int ind = s.IndexOf(" %");
            s = s.Remove(ind);

            float z = Int32.Parse(s);
            _editorForm.Editor.SetZoom(z / 100);
            */
        }

        private void openToolStripMenuItem_Click(object sender, EventArgs e)
        {
            openFileDialog1.Filter = _loadHandler.GetOpenFilter(
                StudioLocale.T("All Supported Charts", "所有支持的谱面"));
            openFileDialog1.Multiselect = true;
            DialogResult result = openFileDialog1.ShowDialog(this);
            if (result == DialogResult.OK)
            {
                foreach (string name in openFileDialog1.FileNames)
                {
                    OpenFile(name, openFileDialog1.FilterIndex);
                }
            }
        }

        private void follwTrackPrgressToolStripMenuItem_DropDownItemClicked(object sender, ToolStripItemClickedEventArgs e)
        {

        }

        private void follwTrackPrgressToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (m_editorForm != null && !m_editorForm.IsDisposed)
            {
                SetFollowPlayback(!m_editorForm.Editor.FollowTracksProgressWhilePlaying);
            }
        }

        private void propertiesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            m_propertiesForm.Show(dockPanel);
        }

        private void debugOutputToolStripMenuItem_Click(object sender, EventArgs e)
        {
            m_debugOutput.Show(dockPanel);
        }

        private void soundsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            m_audioList.Show(dockPanel);
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_closingAll && !ConfirmCloseDirtyDocuments())
            {
                e.Cancel = true;
                return;
            }

            try
            {
                string configFile = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "layout.config");
                dockPanel.SaveAsXml(configFile);
            }
            catch (Exception ex)
            {
                DJMaxEditor.Diagnostics.DiagnosticLog.Exception("layout.save", ex);
            }
        }

        private IDockContent GetContentFromPersistString(string persistString)
        {
            if (persistString == typeof(PropertiesForm).ToString())
                return m_propertiesForm != null && !m_propertiesForm.IsDisposed ? m_propertiesForm : null;

            else if (persistString == typeof(EditorForm).ToString())
                return m_editorForm != null && !m_editorForm.IsDisposed ? m_editorForm : null;

            else if (persistString == typeof(DebugOutput).ToString())
                return m_debugOutput != null && !m_debugOutput.IsDisposed ? m_debugOutput : null;

            else if (persistString == typeof(AudioListForm).ToString())
                return m_audioList != null && !m_audioList.IsDisposed ? m_audioList : null;

            else if (persistString == typeof(Panels.FModForm).ToString())
                return m_fmod != null && !m_fmod.IsDisposed ? m_fmod : null;

            else if (persistString == typeof(Panels.NoteSelectForm).ToString())
                return m_notes != null && !m_notes.IsDisposed ? m_notes : null;

            else if (persistString == typeof(BgaPreviewForm).ToString())
            {
                EnsureBgaPreviewForm();
                return m_bgaPreview;
            }
            else
            {
                return null;
            }
        }

        private void resetZoomToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (m_editorForm != null && !m_editorForm.IsDisposed)
            {
                m_editorForm.ResetActiveZoom();
            }
        }

        private void saveToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SaveCurrentDocument();
        }

        private void saveAsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SaveAsCurrentDocument();
        }

        private bool SaveAsCurrentDocument()
        {
            saveFileDialog1.Filter = _saveHandler.GetFilter();
            saveFileDialog1.DefaultExt = _saveHandler.GetDefaultExtension();

            // Default to the active document's own folder and name: the dialog is a
            // shared instance, so without this it would reopen wherever (and as
            // whatever) a previously saved document left it.
            string sourcePath = _activeDocument != null
                ? _activeDocument.Context.SourcePath
                : null;
            if (!string.IsNullOrEmpty(sourcePath))
            {
                try
                {
                    saveFileDialog1.InitialDirectory =
                        Path.GetDirectoryName(Path.GetFullPath(sourcePath));
                    saveFileDialog1.FileName = Path.GetFileName(sourcePath);
                }
                catch (ArgumentException)
                {
                    // A malformed stored path must not break Save As altogether.
                }
                catch (PathTooLongException)
                {
                }
            }
            else
            {
                saveFileDialog1.FileName = string.Empty;
            }

            if (saveFileDialog1.ShowDialog(this) != DialogResult.OK)
            {
                return false;
            }
            return SaveFile(saveFileDialog1.FileName, saveFileDialog1.FilterIndex);
        }

        private void fMODInformationsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            EnsureAudioEngineForm();
            if (!m_fmod.Visible)
            {
                m_fmod.Show(dockPanel);
            }
        }

        private void toolStripComboBox1_SelectedIndexChanged(object sender, EventArgs e)
        {
            Console.WriteLine("ok");
        }

        private void toolStripDropDownButton1_DropDownItemClicked(object sender, ToolStripItemClickedEventArgs e)
        {
            var clicked = e?.ClickedItem as ToolStripMenuItem;
            if (clicked == null)
            {
                return;
            }

            foreach (ToolStripItem item in toolStripDropDownButton1.DropDown.Items)
            {
                if (item is ToolStripMenuItem menuItem)
                {
                    menuItem.Checked = false;
                }
            }
            clicked.Checked = true;

            String s = clicked.Text ?? string.Empty;
            toolStripDropDownButton1.Text = StudioLocale.T("Quantize  ", "量化  ") + s;
            string stringValue = s.Replace("1/", "");

            int value = 1;
            if (Int32.TryParse(stringValue, out value) && value > 0)
            {
                m_quantizeNoteValue = value;
                foreach (EditorForm form in AllEditorForms())
                {
                    form.Editor.NoteValue = value;
                    form.Editor.Redraw();
                }
            }
        }

        private void aboutToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using (AboutForm form = new AboutForm())
            {
                form.ShowDialog(this);
            }
        }

        private void notesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            m_notes.Show(dockPanel);
        }

        private void fullScreenToolStripMenuItem_Click(object sender, EventArgs e)
        {

            m_isFullScreen = !m_isFullScreen;

            fullScreenToolStripMenuItem.Checked = m_isFullScreen;

            if (m_isFullScreen)
            {
                _oldState = this.WindowState;

                //this.WindowState = FormWindowState.Normal;

                //DJMaxEditor.libs.WinApi.SetWinFullScreen(this.Handle);
                this.TopMost = true;
                this.WindowState = FormWindowState.Maximized;
                this.FormBorderStyle = FormBorderStyle.None;


            }
            else
            {
                this.TopMost = false;
                this.FormBorderStyle = FormBorderStyle.Sizable;
                this.WindowState = _oldState;
            }
            //this.TopMost = true;
            //
        }

        private void dockPanel_DragEnter(object sender, DragEventArgs e) { }

        private void dockPanel_DragDrop(object sender, DragEventArgs e) { }

        private void MainForm_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        }

        private void MainForm_DragDrop(object sender, DragEventArgs e)
        {
            string[] files = e.Data?.GetData(DataFormats.FileDrop) as string[];
            if (files == null)
            {
                return;
            }
            foreach (string file in files)
            {
                if (!string.IsNullOrEmpty(file) && File.Exists(file))
                {
                    OpenFile(file);
                }
            }
        }

        private void eventsToolStripMenuItem_Click(object sender, EventArgs e)
        {
        }

        private void undoToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (CanMutateThroughActiveSurface())
            {
                m_undoManager.Undo();
            }
        }

        private void redoToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (CanMutateThroughActiveSurface())
            {
                m_undoManager.Redo();
            }
        }

        private void findNotesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (_activeDocument == null)
            {
                return;
            }

            if (m_findNotesForm == null || m_findNotesForm.IsDisposed)
            {
                m_findNotesForm = new FindSoundNotesForm(
                    () => _documentContext == null ? null : _documentContext.Model,
                    () => _documentContext == null ? 0 : _documentContext.Model.VirtualCurrentTick,
                    LocateNote);
            }

            if (!m_findNotesForm.Visible)
            {
                m_findNotesForm.Show(this);
            }
            if (m_findNotesForm.WindowState == FormWindowState.Minimized)
            {
                m_findNotesForm.WindowState = FormWindowState.Normal;
            }
            m_findNotesForm.Activate();
        }

        private void LocateNote(EventData eventData)
        {
            if (eventData == null || _documentContext == null)
            {
                return;
            }

            _documentContext.Selection.Replace(new[] { eventData });

            var surface = m_editorForm == null ? null : m_editorForm.ActiveSurface;
            if (surface != null)
            {
                surface.RevealPosition(eventData.VirtualTick, (int)eventData.TrackId);
            }
        }

        private void UndoManager_OnUndoRedo(object sender, UndoManager.Action action)
        {

            UndoManager manager = sender as UndoManager;

            if (manager == null)
            {
                return;
            }

            ChartDocument edited = _documents.Find(doc =>
                object.ReferenceEquals(doc.Context.UndoManager, manager));
            if (edited != null)
            {
                edited.IsDirty = true;
                UpdateDocumentTabTitle(edited);
            }

            redoToolStripMenuItem.Enabled = manager.CanRedo;
            undoToolStripMenuItem.Enabled = manager.CanUndo;
            if (m_documentRail != null)
            {
                m_documentRail.SetEditState(
                    _documentContext != null && manager.CanUndo,
                    _documentContext != null && manager.CanRedo);
            }
            if (m_editorForm != null && !m_editorForm.IsDisposed && m_editorForm.ActiveSurface != null)
            {
                m_editorForm.ActiveSurface.InvalidateView();
            }
        }

        private void AudioList_onPlayPressed(object sender)
        {
            AudioListForm audioListForm = sender as AudioListForm;
            if (null == audioListForm) 
            {
                return;
            }

            var selection = audioListForm.GetCurrentSelection();
            if (null == selection)
            {
                return;
            }

            this.m_audioPlayer.StopSound(ReservedChannel);
            this.m_audioPlayer.PlaySound(ReservedChannel, selection.InsNum, 1, 64, audition: true);
        }

        private void AudioList_onStopPressed(object sender)
        {
            AudioListForm audioListForm = sender as AudioListForm;
            if (null == audioListForm)
            {
                return;
            }

            var selection = audioListForm.GetCurrentSelection();
            if (null == selection)
            {
                return;
            }

            this.m_audioPlayer.StopSound(ReservedChannel);
        }

#endregion // private defs

        private void exitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        private void trackLengthTextBox_TextChanged(object sender, EventArgs e)
        {
            if (m_editorForm == null || m_editorForm.IsDisposed || !m_editorForm.IsLegacySurfaceActive)
            {
                return;
            }

            this.m_editorForm.Editor.UpdateDrawableZone();
            this.m_editorForm.Editor.UpdateScrollbars();

        }

        private void ThemeDropDownButton_DropDownItemClicked(object sender, ToolStripItemClickedEventArgs e)
        {
            if (!(sender is ToolStripDropDownButton toolStripDropDownButton))
            {
                return;
            }

            if (!(e.ClickedItem is ToolStripMenuItem toolStripMenuItem))
            {
                return;
            }

            if (m_editorForm == null || m_editorForm.IsDisposed)
            {
                return;
            }
            var editor = m_editorForm.Editor;
            var themes = editor.EventsThemeList;
            foreach (var theme in themes)
            {
                if (toolStripMenuItem.Text != theme.GetName())
                {
                    continue;
                }

                foreach (ToolStripItem rawItem in toolStripDropDownButton.DropDown.Items)
                {
                    var it = rawItem as ToolStripMenuItem;
                    if (it != null)
                    {
                        it.Checked = false;
                    }
                }

                toolStripMenuItem.Checked = true;
                FeatureFlags.SetEditorNoteSkin(theme.GetName());
                ApplyEventsTheme(theme);
                SyncSkinSetToGameplayPreview(theme);
                break;
            }
        }

        private void SyncSkinSetToGameplayPreview(IEventRenderer theme)
        {
            if (theme == null)
            {
                return;
            }
            if (theme is TechnikaSpriteEventRenderer techSkin)
            {
                if (m_preview != null && !m_preview.IsDisposed)
                {
                    m_preview.SelectTechnikaSpriteStyle(techSkin.StyleId);
                }
                else
                {
                    FeatureFlags.SetPreviewSpriteStyleId(techSkin.StyleId);
                }
                return;
            }
            if (theme is TechnikaThemeRenderer)
            {
                if (m_preview != null && !m_preview.IsDisposed)
                {
                    m_preview.SelectTechnikaSpriteStyle("t3:pop:0");
                }
                else
                {
                    FeatureFlags.SetPreviewSpriteStyleId("t3:pop:0");
                }
                return;
            }
            string themeKey = theme is RespectVNoteEventRenderer rv
                ? rv.SkinId
                : theme.GetName();
            if (m_preview != null && !m_preview.IsDisposed)
            {
                m_preview.ApplyFullSkinSet(themeKey);
            }
            else
            {
                RespectVSkinCatalog.FullSkinSetSelection set =
                    RespectVSkinCatalog.Build().ResolveFullSetForTheme(themeKey);
                if (set != null)
                {
                    FeatureFlags.SetPreviewVsrgGearSkinId(set.GearId);
                    FeatureFlags.SetPreviewVsrgNoteSkinId(set.NoteId);
                    FeatureFlags.SetPreviewVsrgCoolbombSkinId(set.CoolbombId);
                    FeatureFlags.SetPreviewVsrgJudgementSkinId(set.JudgementId);
                    FeatureFlags.SetPreviewVsrgComboSkinId(set.ComboId);
                    if (!string.IsNullOrWhiteSpace(set.TechnikaStageThemeId))
                    {
                        FeatureFlags.SetPreviewTechnikaThemeId(set.TechnikaStageThemeId);
                    }
                }
            }
        }

        private static string FormatSkinDisplayName(IEventRenderer theme)
        {
            if (theme == null)
            {
                return string.Empty;
            }
            string raw = theme.GetName();
            if (theme is RespectVNoteEventRenderer || theme is TechnikaSpriteEventRenderer)
            {
                return raw;
            }
            if (string.Equals(raw, "Default", StringComparison.OrdinalIgnoreCase))
            {
                return StudioLocale.T("Default (Vector)", "默认 (矢量)");
            }
            if (string.Equals(raw, "Technika", StringComparison.OrdinalIgnoreCase))
            {
                return StudioLocale.T("Technika3 (Touch)", "Technika3 (触控音符)");
            }
            if (string.Equals(raw, "Trilogy", StringComparison.OrdinalIgnoreCase))
            {
                return StudioLocale.T("Trilogy (Built-in)", "Trilogy (内置)");
            }
            if (string.Equals(raw, "Cyclon", StringComparison.OrdinalIgnoreCase))
            {
                return StudioLocale.T("Cyclon (Touch)", "Cyclon (触控音符)");
            }
            return raw;
        }

        private void PopulateNoteSkinListBox(IEnumerable<IEventRenderer> eventsThemeList, IEventRenderer currentTheme)
        {
            if (m_noteSkinListBox == null || m_noteSkinListBox.IsDisposed || eventsThemeList == null)
            {
                return;
            }

            var pinnedThemes = eventsThemeList
                .Where(t => !(t is RespectVNoteEventRenderer) && !(t is TechnikaSpriteEventRenderer))
                .ToList();
            var rvDefault = eventsThemeList
                .OfType<RespectVNoteEventRenderer>()
                .FirstOrDefault(t => string.Equals(t.SkinId, "NoteDefault", StringComparison.OrdinalIgnoreCase))
                ?? eventsThemeList
                    .OfType<RespectVNoteEventRenderer>()
                    .FirstOrDefault(t => !t.Descriptor.IsEz2On && !t.Descriptor.IsTrilogy);
            if (rvDefault != null)
            {
                pinnedThemes.Add(rvDefault);
            }
            var ezDefault = eventsThemeList
                .OfType<RespectVNoteEventRenderer>()
                .FirstOrDefault(t => string.Equals(t.SkinId, "Ez2OnNote_ez2on", StringComparison.OrdinalIgnoreCase))
                ?? eventsThemeList
                    .OfType<RespectVNoteEventRenderer>()
                    .FirstOrDefault(t => t.Descriptor.IsEz2On);
            if (ezDefault != null)
            {
                pinnedThemes.Add(ezDefault);
            }

            var technikaNoteSkins = eventsThemeList
                .OfType<TechnikaSpriteEventRenderer>()
                .Cast<IEventRenderer>()
                .ToList();
            var respectVNoteSkins = eventsThemeList
                .OfType<RespectVNoteEventRenderer>()
                .Where(t => !t.Descriptor.IsEz2On && !t.Descriptor.IsTrilogy)
                .OrderByDescending(t => object.ReferenceEquals(t, rvDefault))
                .ThenBy(t => t.GetName(), StringComparer.OrdinalIgnoreCase)
                .Cast<IEventRenderer>()
                .ToList();
            var trilogyNoteSkins = eventsThemeList
                .OfType<RespectVNoteEventRenderer>()
                .Where(t => t.Descriptor.IsTrilogy)
                .OrderBy(t => t.SkinId, StringComparer.OrdinalIgnoreCase)
                .Cast<IEventRenderer>()
                .ToList();
            var ez2OnNoteSkins = eventsThemeList
                .OfType<RespectVNoteEventRenderer>()
                .Where(t => t.Descriptor.IsEz2On)
                .OrderByDescending(t => object.ReferenceEquals(t, ezDefault))
                .ThenByDescending(t => string.Equals(t.SkinId, "Ez2OnNote_reboot", StringComparison.OrdinalIgnoreCase))
                .ThenBy(t => t.GetName(), StringComparer.OrdinalIgnoreCase)
                .Cast<IEventRenderer>()
                .ToList();

            var skinEntries = new List<StudioPopupListBox.Entry>();
            int activeSkinIndex = -1;
            int popupWidth = 220;
            System.Drawing.Font skinFont = m_noteSkinListBox.Font ?? StudioTheme.BodyFont(8.75f);

            Action<IEnumerable<IEventRenderer>, bool> appendGroup = (group, addSep) =>
            {
                bool any = false;
                foreach (var theme in group)
                {
                    if (!any && addSep && skinEntries.Count > 0)
                    {
                        skinEntries.Add(new StudioPopupListBox.Entry(string.Empty, null, true));
                    }
                    any = true;
                    string label = FormatSkinDisplayName(theme);
                    System.Drawing.Size sz = TextRenderer.MeasureText(
                        label,
                        skinFont,
                        new System.Drawing.Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.SingleLine);
                    popupWidth = Math.Max(popupWidth, sz.Width + 46);
                    if (activeSkinIndex < 0 &&
                        currentTheme != null &&
                        string.Equals(currentTheme.GetName(), theme.GetName(), StringComparison.OrdinalIgnoreCase))
                    {
                        activeSkinIndex = skinEntries.Count;
                    }
                    skinEntries.Add(new StudioPopupListBox.Entry(label, theme, false));
                }
            };

            appendGroup(pinnedThemes, false);
            appendGroup(technikaNoteSkins, true);
            appendGroup(respectVNoteSkins, true);
            appendGroup(trilogyNoteSkins, true);
            appendGroup(ez2OnNoteSkins, true);

            const int maxVisibleSkinRows = 18;
            if (skinEntries.Count > maxVisibleSkinRows)
            {
                popupWidth += SystemInformation.VerticalScrollBarWidth;
            }
            popupWidth = Math.Min(popupWidth, 340);

            m_noteSkinListBox.SetEntries(skinEntries, activeSkinIndex);
            m_noteSkinListBox.Size = new System.Drawing.Size(popupWidth, m_noteSkinListBox.ComputeHeight(maxVisibleSkinRows));
        }

        private void ApplyEventsTheme(IEventRenderer theme)
        {
            if (null == theme)
            {
                return;
            }

            if (theme is TechnikaSpriteEventRenderer techSkin)
            {
                DJMaxEditor.Controls.Editor.Renderers.TechnikaHdAssets.ApplySpriteDirectory(techSkin.NoteRoot);
            }
            else if (theme is TechnikaThemeRenderer)
            {
                DJMaxEditor.Controls.Editor.Renderers.TechnikaHdAssets.ApplySpriteDirectory(null);
            }

            m_currentEventsTheme = theme;
            EditorForm active = m_editorForm;
            foreach (EditorForm form in AllEditorForms())
            {
                form.Editor.CurrentEventsTheme = theme;
            }
            ThemeDropDownButton.Text = StudioLocale.T("Skin  ", "皮肤  ") + FormatSkinDisplayName(theme);
            if (m_noteSkinListBox != null && !m_noteSkinListBox.IsDisposed)
            {
                m_noteSkinListBox.SetActiveByTag(
                    theme.GetName(),
                    (tag, target) => tag is IEventRenderer r &&
                        string.Equals(r.GetName(), target as string, StringComparison.OrdinalIgnoreCase));
            }
            if (m_notes != null && !m_notes.IsDisposed)
            {
                if (active != null && !active.IsDisposed)
                {
                    m_notes.SetEventsRenderer(active.Editor.EventsRenderer);
                }
                m_notes.ApplyTheme(theme);
            }
        }

        // Apply appropriate Note Skin & Lane Guide when opening or activating a chart tab:
        // - Respect V VSRG (.bytes 4B/5B/6B/8B) preserves any chosen Respect V Note skin (or picks Respect V: Default)
        //   and auto-selects the matching Respect V 4B/5B/6B/8B Lane Guide.
        // - DJMax Trilogy (.pt 4K..8K) preserves any chosen Trilogy Note skin (or picks Trilogy: Basic)
        //   and syncs the Trilogy Preview skin set + Trilogy 4-8 keys Lane Guide.
        // - EZ2ON (.ez / BMS) switches away from non-matching game skins to EZ2ON skins.
        // - Classic Technika (.pt / .tech / Technika Q .bytes) switches to Technika (Touch) & Lane Guide.
        private void ApplyThemesForChart(PlayerData playerData)
        {
            if (playerData == null)
            {
                return;
            }

            var activeForm = _activeDocument?.Form ?? m_editorForm;
            if (activeForm == null || activeForm.IsDisposed || activeForm.Editor == null)
            {
                return;
            }
            var editor = activeForm.Editor;
            ApplyZoneGuideForChart(playerData);

            if (DJMaxEditor.Modes.VsrgModeResolver.IsRespectVVsrgChart(playerData))
            {
                bool alreadyRespectV = m_currentEventsTheme is RespectVNoteEventRenderer curRv &&
                    !curRv.Descriptor.IsEz2On && !curRv.Descriptor.IsTrilogy;
                if (!alreadyRespectV)
                {
                    string savedSkin = FeatureFlags.EditorNoteSkin;
                    IEventRenderer target = null;
                    if (!string.IsNullOrWhiteSpace(savedSkin))
                    {
                        target = editor.EventsThemeList.FirstOrDefault(theme =>
                            theme is RespectVNoteEventRenderer rv &&
                            !rv.Descriptor.IsEz2On && !rv.Descriptor.IsTrilogy &&
                            string.Equals(theme.GetName(), savedSkin, StringComparison.OrdinalIgnoreCase));
                    }
                    if (target == null)
                    {
                        target = editor.EventsThemeList
                            .OfType<RespectVNoteEventRenderer>()
                            .FirstOrDefault(theme => string.Equals(theme.SkinId, "NoteDefault", StringComparison.OrdinalIgnoreCase))
                            ?? (IEventRenderer)editor.EventsThemeList
                                .OfType<RespectVNoteEventRenderer>()
                                .FirstOrDefault(theme => !theme.Descriptor.IsEz2On && !theme.Descriptor.IsTrilogy);
                    }
                    if (target != null)
                    {
                        CheckThemeItem(ThemeDropDownButton, target.GetName());
                        ApplyEventsTheme(target);
                        SyncSkinSetToGameplayPreview(target);
                    }
                }
                return;
            }

            if (DJMaxEditor.Modes.VsrgModeResolver.IsTrilogyPtffChart(playerData))
            {
                bool alreadyTrilogy = (m_currentEventsTheme is TrilogyThemeRenderer) ||
                    (m_currentEventsTheme is RespectVNoteEventRenderer curTr && curTr.Descriptor.IsTrilogy);
                if (!alreadyTrilogy)
                {
                    string savedSkin = FeatureFlags.EditorNoteSkin;
                    IEventRenderer target = null;
                    if (!string.IsNullOrWhiteSpace(savedSkin))
                    {
                        target = editor.EventsThemeList.FirstOrDefault(theme =>
                            theme is RespectVNoteEventRenderer rv && rv.Descriptor.IsTrilogy &&
                            string.Equals(theme.GetName(), savedSkin, StringComparison.OrdinalIgnoreCase));
                    }
                    if (target == null)
                    {
                        target = editor.EventsThemeList
                            .OfType<RespectVNoteEventRenderer>()
                            .FirstOrDefault(theme => string.Equals(theme.SkinId, "TrilogyNote_01", StringComparison.OrdinalIgnoreCase))
                            ?? (IEventRenderer)editor.EventsThemeList
                                .OfType<RespectVNoteEventRenderer>()
                                .FirstOrDefault(theme => theme.Descriptor.IsTrilogy)
                            ?? editor.EventsThemeList.FirstOrDefault(theme => theme is TrilogyThemeRenderer);
                    }
                    if (target != null)
                    {
                        CheckThemeItem(ThemeDropDownButton, target.GetName());
                        ApplyEventsTheme(target);
                        SyncSkinSetToGameplayPreview(target);
                    }
                }
                return;
            }

            if (playerData.SourceFormat == DJMaxEditor.Files.FormatDetection.ChartFormat.Ez2OnEzff ||
                playerData.SourceFormat == DJMaxEditor.Files.FormatDetection.ChartFormat.BmsClassic)
            {
                bool alreadyEz2On = m_currentEventsTheme is RespectVNoteEventRenderer curEz && curEz.Descriptor.IsEz2On;
                bool isNonVsrgTouchTheme = m_currentEventsTheme is TechnikaThemeRenderer || m_currentEventsTheme is CyclonThemeRenderer;
                bool shouldSwitch = playerData.SourceFormat == DJMaxEditor.Files.FormatDetection.ChartFormat.Ez2OnEzff
                    ? !alreadyEz2On
                    : isNonVsrgTouchTheme || (m_currentEventsTheme is RespectVNoteEventRenderer curOther && !curOther.Descriptor.IsEz2On);
                if (shouldSwitch)
                {
                    string savedSkin = FeatureFlags.EditorNoteSkin;
                    IEventRenderer target = null;
                    if (!string.IsNullOrWhiteSpace(savedSkin))
                    {
                        target = editor.EventsThemeList.FirstOrDefault(theme =>
                            theme is RespectVNoteEventRenderer rv && rv.Descriptor.IsEz2On &&
                            string.Equals(theme.GetName(), savedSkin, StringComparison.OrdinalIgnoreCase));
                    }
                    if (target == null)
                    {
                        target = editor.EventsThemeList
                            .OfType<RespectVNoteEventRenderer>()
                            .FirstOrDefault(theme => string.Equals(theme.SkinId, "Ez2OnNote_ez2on", StringComparison.OrdinalIgnoreCase))
                            ?? (IEventRenderer)editor.EventsThemeList
                                .OfType<RespectVNoteEventRenderer>()
                                .FirstOrDefault(theme => theme.Descriptor.IsEz2On);
                    }
                    if (target != null)
                    {
                        CheckThemeItem(ThemeDropDownButton, target.GetName());
                        ApplyEventsTheme(target);
                        SyncSkinSetToGameplayPreview(target);
                    }
                }
                return;
            }

            string autoZone = DJMaxEditor.Controls.Editor.Renderers.ZonesRenderer.ResolveAutoZoneName(playerData);
            if (string.Equals(autoZone, "Cyclon", StringComparison.OrdinalIgnoreCase))
            {
                if (!(m_currentEventsTheme is CyclonThemeRenderer))
                {
                    IEventRenderer target = editor.EventsThemeList.FirstOrDefault(theme => theme is CyclonThemeRenderer);
                    if (target != null && !object.ReferenceEquals(target, m_currentEventsTheme))
                    {
                        CheckThemeItem(ThemeDropDownButton, target.GetName());
                        ApplyEventsTheme(target);
                    }
                }
                return;
            }
            if (string.Equals(autoZone, "Technika", StringComparison.OrdinalIgnoreCase))
            {
                bool alreadyTechnika = m_currentEventsTheme is TechnikaThemeRenderer;
                if (!alreadyTechnika)
                {
                    IEventRenderer target = FindPreferredTechnikaTheme(editor.EventsThemeList);
                    if (target != null && !object.ReferenceEquals(target, m_currentEventsTheme))
                    {
                        CheckThemeItem(ThemeDropDownButton, target.GetName());
                        ApplyEventsTheme(target);
                    }
                }
            }
        }

        private static IEventRenderer MatchTechnikaSkinForStyle(
            IEnumerable<IEventRenderer> themes,
            TechnikaSpriteStyle style)
        {
            if (themes == null || style == null)
            {
                return null;
            }
            if (style.IsPackaged)
            {
                return themes.FirstOrDefault(t =>
                    !(t is TechnikaSpriteEventRenderer) && t is TechnikaThemeRenderer);
            }
            TechnikaSpriteEventRenderer exact = themes
                .OfType<TechnikaSpriteEventRenderer>()
                .FirstOrDefault(t => string.Equals(t.StyleId, style.Id, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
            {
                return exact;
            }
            if (style.Id.StartsWith("t3:", StringComparison.OrdinalIgnoreCase) && style.SetNumber >= 0)
            {
                TechnikaSpriteEventRenderer bySet = themes
                    .OfType<TechnikaSpriteEventRenderer>()
                    .FirstOrDefault(t =>
                        t.StyleId.StartsWith("t3:", StringComparison.OrdinalIgnoreCase) &&
                        t.SetNumber == style.SetNumber);
                if (bySet != null)
                {
                    return bySet;
                }
            }
            return themes.FirstOrDefault(t =>
                !(t is TechnikaSpriteEventRenderer) && t is TechnikaThemeRenderer);
        }

        private static IEventRenderer FindPreferredTechnikaTheme(IEnumerable<IEventRenderer> themes)
        {
            if (themes == null)
            {
                return null;
            }
            string persistedStyleId = FeatureFlags.PreviewSpriteStyleId;
            if (!string.IsNullOrWhiteSpace(persistedStyleId) &&
                !string.Equals(persistedStyleId, TechnikaSpriteStyle.AutoId, StringComparison.OrdinalIgnoreCase))
            {
                TechnikaSpriteEventRenderer exact = themes
                    .OfType<TechnikaSpriteEventRenderer>()
                    .FirstOrDefault(t => string.Equals(t.StyleId, persistedStyleId, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    return exact;
                }
                if (persistedStyleId.StartsWith("t3:", StringComparison.OrdinalIgnoreCase))
                {
                    int lastColon = persistedStyleId.LastIndexOf(':');
                    int parsedSet;
                    if (lastColon >= 0 &&
                        int.TryParse(persistedStyleId.Substring(lastColon + 1), out parsedSet))
                    {
                        TechnikaSpriteEventRenderer bySet = themes
                            .OfType<TechnikaSpriteEventRenderer>()
                            .FirstOrDefault(t =>
                                t.StyleId.StartsWith("t3:", StringComparison.OrdinalIgnoreCase) &&
                                t.SetNumber == parsedSet);
                        if (bySet != null)
                        {
                            return bySet;
                        }
                    }
                }
            }
            string savedSkin = FeatureFlags.EditorNoteSkin;
            if (!string.IsNullOrWhiteSpace(savedSkin))
            {
                IEventRenderer savedTech = themes.FirstOrDefault(t =>
                    t is TechnikaThemeRenderer &&
                    string.Equals(t.GetName(), savedSkin, StringComparison.OrdinalIgnoreCase));
                if (savedTech != null)
                {
                    return savedTech;
                }
            }
            return (IEventRenderer)themes
                .OfType<TechnikaSpriteEventRenderer>()
                .FirstOrDefault(t =>
                    t.StyleId.StartsWith("t3:", StringComparison.OrdinalIgnoreCase) &&
                    t.SetNumber == 0)
                ?? themes.FirstOrDefault(t =>
                    !(t is TechnikaSpriteEventRenderer) && t is TechnikaThemeRenderer);
        }

        private void ApplyZoneGuideForChart(PlayerData playerData)
        {
            if (playerData == null || m_editorForm == null || m_editorForm.IsDisposed)
            {
                return;
            }
            string targetZoneName = DJMaxEditor.Controls.Editor.Renderers.ZonesRenderer.ResolveAutoZoneName(playerData);
            var zonesTheme = m_editorForm.Editor.ZonesThemeList.FirstOrDefault(theme =>
                string.Equals(theme.GetName(), targetZoneName, StringComparison.OrdinalIgnoreCase));
            if (zonesTheme != null && !object.ReferenceEquals(zonesTheme, m_currentZonesTheme))
            {
                CheckThemeItem(zoneRendererToolStripDropDownButton, zonesTheme.GetName());
                ApplyZonesTheme(zonesTheme);
            }
        }

        private static void CheckThemeItem(ToolStripDropDownButton button, string themeName)
        {
            foreach (ToolStripItem item in button.DropDownItems)
            {
                var menuItem = item as ToolStripMenuItem;
                if (menuItem != null)
                {
                    menuItem.Checked = menuItem.Text == themeName;
                }
            }
        }

        private void ApplyZonesTheme(IZoneRenderer theme)
        {
            if (null == theme)
            {
                return;
            }

            m_currentZonesTheme = theme;
            foreach (EditorForm form in AllEditorForms())
            {
                form.Editor.CurrentZonesTheme = theme;
            }
            zoneRendererToolStripDropDownButton.Text = StudioLocale.T("Lane Guide  ", "轨道线  ") + theme.GetName();
        }

        private IEnumerable<EditorForm> AllEditorForms()
        {
            if (m_homeForm != null && !m_homeForm.IsDisposed)
            {
                yield return m_homeForm;
            }
            foreach (ChartDocument document in _documents)
            {
                if (document.Form != null && !document.Form.IsDisposed)
                {
                    yield return document.Form;
                }
            }
        }


        private static string FormatEventDisplayModeLabel(EventDisplayMode mode)
        {
            switch (mode)
            {
                case EventDisplayMode.Attribute: return StudioLocale.T("Attribute", "属性/编号");
                case EventDisplayMode.Instrument: return StudioLocale.T("Instrument", "音频编号");
                case EventDisplayMode.Duration: return StudioLocale.T("Duration", "音符时长");
                case EventDisplayMode.Pan: return StudioLocale.T("Pan", "声像平衡");
                case EventDisplayMode.Velocity: return StudioLocale.T("Velocity", "音量力度");
                default: return mode.ToString();
            }
        }

        private void eventDisplayModeToolStripDropDownButton_DropDownItemClicked(object sender, ToolStripItemClickedEventArgs e)
        {
            if (!(sender is ToolStripDropDownButton toolStripDropDownButton))
            {
                return;
            }

            if (!(e.ClickedItem is ToolStripMenuItem toolStripMenuItem))
            {
                return;
            }

            if (toolStripMenuItem.Tag is EventDisplayMode selectedMode)
            {
                foreach (ToolStripMenuItem it in toolStripDropDownButton.DropDown.Items)
                {
                    it.Checked = false;
                }

                if (m_editorForm != null && !m_editorForm.IsDisposed)
                {
                    m_editorForm.Editor.EventDisplayMode = selectedMode;
                }
                toolStripMenuItem.Checked = true;
                toolStripDropDownButton.Text = FormatEventDisplayModeLabel(selectedMode);
            }
        }

        private void allToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (m_editorForm != null && !m_editorForm.IsDisposed) m_editorForm.SelectAll();
        }

        private void deselectToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (m_editorForm != null && !m_editorForm.IsDisposed) m_editorForm.Deselect();
        }

        private void inverseToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (m_editorForm != null && !m_editorForm.IsDisposed) m_editorForm.InverseSelection();
        }

        private void boxSelectFilterToolStripMenuItem_CheckedChanged(object sender, EventArgs e)
        {
            SetSelectFilter(boxSelectFilterToolStripMenuItem.Checked);
        }

        private void boxSelectFilterKindToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (sender == boxSelectFilterVolumeToolStripMenuItem)
            {
                SetSelectFilterKind(EventSelectMode.SpecialEventKind.Volume);
            }
            else if (sender == boxSelectFilterTempoToolStripMenuItem)
            {
                SetSelectFilterKind(EventSelectMode.SpecialEventKind.Tempo);
            }
            else if (sender == boxSelectFilterBeatToolStripMenuItem)
            {
                SetSelectFilterKind(EventSelectMode.SpecialEventKind.Beat);
            }
            else if (sender == boxSelectFilterVideoStartToolStripMenuItem)
            {
                SetSelectFilterKind(EventSelectMode.SpecialEventKind.VideoStart);
            }
        }

        private void SetSelectFilter(bool enabled)
        {
            EventSelectMode.BoxSelectionFilterEnabled = enabled;
            SyncSelectFilterUi();
            SetStudioStatus(enabled
                ? "SELECT FILTER  " + EventSelectMode.BoxSelectionFilterKind.ToString().ToUpperInvariant()
                : "SELECT FILTER  OFF");
        }

        private void SetSelectFilterKind(EventSelectMode.SpecialEventKind kind)
        {
            EventSelectMode.BoxSelectionFilterKind = kind;
            // Picking a kind also turns the filter on.
            EventSelectMode.BoxSelectionFilterEnabled = true;
            SyncSelectFilterUi();
            SetStudioStatus("SELECT FILTER  " + kind.ToString().ToUpperInvariant());
        }

        private void SyncSelectFilterUi()
        {
            boxSelectFilterToolStripMenuItem.Checked = EventSelectMode.BoxSelectionFilterEnabled;
            boxSelectFilterVolumeToolStripMenuItem.Checked =
                EventSelectMode.BoxSelectionFilterKind == EventSelectMode.SpecialEventKind.Volume;
            boxSelectFilterTempoToolStripMenuItem.Checked =
                EventSelectMode.BoxSelectionFilterKind == EventSelectMode.SpecialEventKind.Tempo;
            boxSelectFilterBeatToolStripMenuItem.Checked =
                EventSelectMode.BoxSelectionFilterKind == EventSelectMode.SpecialEventKind.Beat;
            boxSelectFilterVideoStartToolStripMenuItem.Checked =
                EventSelectMode.BoxSelectionFilterKind == EventSelectMode.SpecialEventKind.VideoStart;
            m_documentRail.SetSelectFilter(
                EventSelectMode.BoxSelectionFilterEnabled,
                EventSelectMode.BoxSelectionFilterKind);
        }

        private void zoneRendererToolStripDropDownButton_DropDownItemClicked(object sender, ToolStripItemClickedEventArgs e)
        {
            if (!(sender is ToolStripDropDownButton toolStripDropDownButton))
            {
                return;
            }

            if (!(e.ClickedItem is ToolStripMenuItem toolStripMenuItem))
            {
                return;
            }

            if (m_editorForm == null || m_editorForm.IsDisposed)
            {
                return;
            }
            var editor = m_editorForm.Editor;
            var themes = editor.ZonesThemeList;
            foreach (var theme in themes)
            {
                if (toolStripMenuItem.Text != theme.GetName())
                {
                    continue;
                }

                foreach (ToolStripMenuItem it in toolStripDropDownButton.DropDown.Items)
                {
                    it.Checked = false;
                }
                toolStripMenuItem.Checked = true;
                ApplyZonesTheme(theme);
                break;
            }
        }

        private int m_lastPlaybackVirtualTick = -1;

        private readonly Stopwatch m_playbackPumpClock = Stopwatch.StartNew();

        private double m_lastPlaybackFrameMilliseconds = -1;

        private double m_lastProgressTextUpdateMs = -100;

        private double m_lastPerfTextUpdateMs = -200;

        private bool m_playbackPumpWasPlaying;

        private string m_lastPerformanceText;

        private int m_playbackLoopsRunning;

        private int m_awaitingIdlePaint;

        private int m_pumpExecuting;

        private int m_starvedIdleFallback;

        private long m_pumpFinishedTicks;

        private bool m_idleHooked;

        private bool m_timerPeriodRequested;

        private Thread m_sequencerThread;

        private Thread m_renderPacerThread;

        private ManualResetEventSlim m_renderFrameDone;

        /// <summary>
        /// Starts two dedicated high-precision loops while playback is active:
        /// 1. An AboveNormal 1 ms audio sequencer thread that drives <see cref="Player.Update"/>
        ///    and FMOD <c>update()</c> independently of WinForms WM_PAINT/WM_TIMER starvation.
        /// 2. A monitor-refresh-paced render thread (depth-1 BeginInvoke queue) that drives
        ///    smooth playhead/timeline/preview updates up to native 144/240 Hz without flooding
        ///    the UI message queue.
        /// </summary>
        private void StartPlaybackLoops()
        {
            if (IsDisposed || Disposing || !IsHandleCreated)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref m_playbackLoopsRunning, 1, 0) != 0)
            {
                return;
            }

            if (!m_timerPeriodRequested)
            {
                NativeMethods.timeBeginPeriod(1);
                m_timerPeriodRequested = true;
            }

            m_lastPlaybackFrameMilliseconds = -1;
            m_lastPlaybackVirtualTick = -1;
            m_playbackPumpWasPlaying = true;

            if (!m_idleHooked)
            {
                Application.Idle += OnApplicationIdle;
                m_idleHooked = true;
            }
            Interlocked.Exchange(ref m_awaitingIdlePaint, 0);
            Interlocked.Exchange(ref m_pumpExecuting, 0);
            Interlocked.Exchange(ref m_starvedIdleFallback, 0);
            Interlocked.Exchange(ref m_pumpFinishedTicks, 0);

            m_renderFrameDone?.Dispose();
            m_renderFrameDone = new ManualResetEventSlim(true);

            var fmodAudio = m_audioPlayer as AudioPlayerFmodEx;
            m_sequencerThread = new Thread(() =>
            {
                var sw = Stopwatch.StartNew();
                double lastFmodUpdateMs = 0.0;
                while (Volatile.Read(ref m_playbackLoopsRunning) != 0 && m_player.IsPlaying)
                {
                    try
                    {
                        m_player.Update();
                        double now = sw.Elapsed.TotalMilliseconds;
                        if (fmodAudio != null && now - lastFmodUpdateMs >= 8.0)
                        {
                            fmodAudio.UpdateSystem();
                            lastFmodUpdateMs = now;
                        }
                    }
                    catch (Exception ex)
                    {
                        DJMaxEditor.Diagnostics.DiagnosticLog.Exception("playback.sequencer", ex);
                    }
                    Thread.Sleep(1);
                }
            })
            {
                IsBackground = true,
                Name = "PlaybackSequencer",
                Priority = ThreadPriority.AboveNormal
            };
            m_sequencerThread.Start();

            int refreshHz = Math.Max(60, DJMaxEditor.Controls.Editor.DisplayRefreshRate.GetFor(this));
            double slotIntervalMs = 1000.0 / refreshHz;
            ManualResetEventSlim frameDone = m_renderFrameDone;
            Action pumpUiAction = () =>
            {
                bool deferUntilIdle = false;
                bool flushStarvedPaints = Interlocked.Exchange(ref m_starvedIdleFallback, 0) != 0;
                try
                {
                    if (!IsDisposed && !Disposing && Visible && WindowState != FormWindowState.Minimized)
                    {
                        PumpPlaybackUiFrame();
                        if (flushStarvedPaints && m_player.IsPlaying)
                        {
                            // Continuous high-rate WM_MOUSEMOVE (e.g. 1000 Hz scrollbar dragging)
                            // sits at higher Win32 priority than WM_PAINT and keeps Application.Idle
                            // from firing. Flushing dirty playback surfaces synchronously here keeps
                            // timeline & Gameplay Preview smooth and holds m_pumpExecuting=1 so the
                            // pacer never floods BeginInvoke or starves WM_TIMER.
                            FlushStarvedPlaybackPaints();
                        }
                        deferUntilIdle = m_player.IsPlaying;
                    }
                }
                finally
                {
                    if (deferUntilIdle)
                    {
                        // Prefer releasing frameDone on Application.Idle (right after Win32
                        // drains WM_PAINT for every dirty control). Record completion time
                        // before clearing m_pumpExecuting so the pacer can apply a bounded
                        // fallback when high-rate WM_MOUSEMOVE drags keep the queue non-idle.
                        Interlocked.Exchange(ref m_pumpFinishedTicks, Stopwatch.GetTimestamp());
                        Interlocked.Exchange(ref m_awaitingIdlePaint, 1);
                        Interlocked.Exchange(ref m_pumpExecuting, 0);
                    }
                    else
                    {
                        Interlocked.Exchange(ref m_pumpExecuting, 0);
                        try { frameDone.Set(); } catch (ObjectDisposedException) { }
                    }
                }
            };

            m_renderPacerThread = new Thread(() =>
            {
                var sw = Stopwatch.StartNew();
                double nextSlotAt = 0.0;
                double idleFallbackMs = Math.Max(6.0, Math.Min(16.0, slotIntervalMs * 1.5));
                try
                {
                    while (Volatile.Read(ref m_playbackLoopsRunning) != 0 && m_player.IsPlaying)
                    {
                        double now = sw.Elapsed.TotalMilliseconds;
                        double wait = nextSlotAt - now;
                        if (wait > 2.0)
                        {
                            Thread.Sleep((int)(wait - 1.5));
                            continue;
                        }
                        if (wait > 0.0)
                        {
                            Thread.SpinWait(60);
                            continue;
                        }

                        if (!frameDone.Wait(0))
                        {
                            // If pumpUiAction has already returned and the UI message queue
                            // stayed busy (e.g. continuous scrollbar dragging sending high-rate
                            // WM_MOUSEMOVE so Application.Idle never fires), break the idle wait
                            // after a bounded interval and request an explicit WM_PAINT flush.
                            if (Volatile.Read(ref m_pumpExecuting) == 0 &&
                                Volatile.Read(ref m_awaitingIdlePaint) != 0)
                            {
                                long finishedTicks = Volatile.Read(ref m_pumpFinishedTicks);
                                double elapsedSincePumpMs =
                                    (Stopwatch.GetTimestamp() - finishedTicks) * 1000.0 / Stopwatch.Frequency;
                                if (elapsedSincePumpMs >= idleFallbackMs &&
                                    Interlocked.Exchange(ref m_awaitingIdlePaint, 0) != 0)
                                {
                                    Interlocked.Exchange(ref m_starvedIdleFallback, 1);
                                    try { frameDone.Set(); } catch (ObjectDisposedException) { }
                                    continue;
                                }
                            }
                            frameDone.Wait(4);
                            continue;
                        }

                        frameDone.Reset();
                        Interlocked.Exchange(ref m_pumpExecuting, 1);
                        try
                        {
                            if (IsDisposed || Disposing || !IsHandleCreated)
                            {
                                Interlocked.Exchange(ref m_pumpExecuting, 0);
                                frameDone.Set();
                                break;
                            }
                            BeginInvoke(pumpUiAction);
                        }
                        catch (ObjectDisposedException)
                        {
                            Interlocked.Exchange(ref m_pumpExecuting, 0);
                            try { frameDone.Set(); } catch (ObjectDisposedException) { }
                            break;
                        }
                        catch (InvalidOperationException)
                        {
                            Interlocked.Exchange(ref m_pumpExecuting, 0);
                            try { frameDone.Set(); } catch (ObjectDisposedException) { }
                            break;
                        }

                        nextSlotAt = sw.Elapsed.TotalMilliseconds + slotIntervalMs;
                    }
                }
                catch (ObjectDisposedException)
                {
                }
                catch (Exception ex)
                {
                    DJMaxEditor.Diagnostics.DiagnosticLog.Exception("playback.pacer", ex);
                }
                finally
                {
                    if (!ReferenceEquals(m_renderFrameDone, frameDone))
                    {
                        try { frameDone.Dispose(); } catch { }
                    }
                }
            })
            {
                IsBackground = true,
                Name = "PlaybackRenderPacer"
            };
            m_renderPacerThread.Start();
        }

        private void OnApplicationIdle(object sender, EventArgs e)
        {
            if (Interlocked.Exchange(ref m_awaitingIdlePaint, 0) != 0)
            {
                ManualResetEventSlim done = m_renderFrameDone;
                if (done != null)
                {
                    try { done.Set(); } catch (ObjectDisposedException) { }
                }
            }
        }

        private void StopPlaybackLoops()
        {
            Interlocked.Exchange(ref m_playbackLoopsRunning, 0);
            Interlocked.Exchange(ref m_awaitingIdlePaint, 0);
            Interlocked.Exchange(ref m_pumpExecuting, 0);
            Interlocked.Exchange(ref m_starvedIdleFallback, 0);
            m_playbackPumpWasPlaying = false;
            if (m_idleHooked)
            {
                Application.Idle -= OnApplicationIdle;
                m_idleHooked = false;
            }
            ManualResetEventSlim frameDone = m_renderFrameDone;
            if (frameDone != null)
            {
                try { frameDone.Set(); } catch (ObjectDisposedException) { }
            }

            Thread seq = m_sequencerThread;
            m_sequencerThread = null;
            if (seq != null && !ReferenceEquals(seq, Thread.CurrentThread))
            {
                seq.Join(250);
            }

            Thread pacer = m_renderPacerThread;
            m_renderPacerThread = null;
            bool pacerExited = true;
            if (pacer != null && !ReferenceEquals(pacer, Thread.CurrentThread))
            {
                pacerExited = pacer.Join(250);
            }

            m_renderFrameDone = null;
            if (frameDone != null && pacerExited)
            {
                try { frameDone.Dispose(); } catch { }
            }

            if (m_timerPeriodRequested)
            {
                NativeMethods.timeEndPeriod(1);
                m_timerPeriodRequested = false;
            }
        }

        private void FlushStarvedPlaybackPaints()
        {
            EditorForm editorForm = m_editorForm;
            if (editorForm != null && !editorForm.IsDisposed)
            {
                if (editorForm.IsLegacySurfaceActive)
                {
                    editorForm.Editor?.FlushPendingPaint();
                }
                else
                {
                    editorForm.VerticalSurface?.FlushPendingPaint();
                }
            }
            if (m_preview != null && !m_preview.IsDisposed && m_preview.Visible)
            {
                m_preview.FlushPendingPaint();
            }
            if (m_bgaPreview != null && !m_bgaPreview.IsDisposed && m_bgaPreview.Visible)
            {
                m_bgaPreview.Update();
            }
        }

        private void UpdateProgressLabel(bool force)
        {
            double now = m_playbackPumpClock.Elapsed.TotalMilliseconds;
            if (!force && now - m_lastProgressTextUpdateMs < 50.0)
            {
                return;
            }
            m_lastProgressTextUpdateMs = now;

            long currentMs = Math.Max(0L, m_player.GetCurrentMsTime());
            var tick = m_player.GetCurrentTick();

            string progressText = string.Format(
                CultureInfo.InvariantCulture,
                "{0}  |  TICK {1}",
                PlayTickDialog.FormatTimeMs(currentMs),
                tick);
            if (currentProgress.Text != progressText)
            {
                currentProgress.Text = progressText;
            }
        }

        private void PumpPlaybackUiFrame()
        {
            if (IsDisposed || Disposing || !m_player.IsReady)
            {
                return;
            }

            UpdateProgressLabel(force: false);

            bool playing = m_player.IsPlaying;
            if (playing && !m_playbackPumpWasPlaying)
            {
                // (Re)start: drop the stale frame-time baseline so the first reading is honest.
                m_lastPlaybackFrameMilliseconds = -1;
                m_lastPlaybackVirtualTick = -1;
            }
            else if (!playing && m_playbackPumpWasPlaying && m_player.IsStopped &&
                     IsNativeTickAtOrPastEnd(GetPlayheadNativeTick()))
            {
                // Natural end: Player.Reset() already zeroed the sequencer; snap the UI
                // playhead to match so the next Play starts from the top.
                SeekPlayheadAndMaybePlay(0, forcePlay: false);
            }
            m_playbackPumpWasPlaying = playing;
            if (!playing)
            {
                return;
            }

            double exactTick = m_player.GetCurrentTickExact();
            double exactVirtualTick = exactTick * EventData.VirtualTickSize;
            int virtualTick = (int)exactVirtualTick;

            m_playerData.CurrentTick = virtualTick / EventData.VirtualTickSize;
            m_playerData.SmoothVirtualCurrentTick = exactVirtualTick;

            EditorForm editorForm = m_editorForm;
            if (editorForm == null || editorForm.IsDisposed || editorForm.ActiveSurface == null)
            {
                return;
            }

            // Update only PlayheadPositionVirtualTick (smooth double) so we never trigger
            // duplicate SetPlayheadPosition / Invalidate passes in the same frame.
            editorForm.ActiveSurface.PlayheadPositionVirtualTick = exactVirtualTick;

            if (virtualTick != m_lastPlaybackVirtualTick)
            {
                m_lastPlaybackVirtualTick = virtualTick;
                if (m_bgaPreview != null && !m_bgaPreview.IsDisposed)
                {
                    m_bgaPreview.RefreshPlayback();
                }
            }
            if (m_preview != null && !m_preview.IsDisposed && m_preview.Visible)
            {
                m_preview.RefreshPlayback();
            }

            double now = m_playbackPumpClock.Elapsed.TotalMilliseconds;
            if (now - m_lastPerfTextUpdateMs >= 125.0)
            {
                double frameDelta = 0;
                if (editorForm.IsLegacySurfaceActive)
                {
                    var editor = editorForm.Editor;
                    if (editor.DebugClockNowMs - editor.DebugLastPaintAtMs < 100)
                    {
                        frameDelta = editor.DebugLastPaintDeltaMs;
                    }
                }
                else if (editorForm.VerticalSurface != null)
                {
                    var vertical = editorForm.VerticalSurface;
                    if (vertical.DebugClockNowMs - vertical.DebugLastPaintAtMs < 100)
                    {
                        frameDelta = vertical.DebugLastPaintDeltaMs;
                    }
                }
                else
                {
                    frameDelta = m_lastPlaybackFrameMilliseconds > 0
                        ? now - m_lastPlaybackFrameMilliseconds
                        : 0;
                }
                if (frameDelta > 0 && m_statusRail != null)
                {
                    m_lastPerfTextUpdateMs = now;
                    string performanceText = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:0.0} ms  {1:0} fps",
                        frameDelta,
                        1000.0 / frameDelta);
                    if (performanceText != m_lastPerformanceText)
                    {
                        m_lastPerformanceText = performanceText;
                        m_statusRail.SetPerformance(performanceText);
                    }
                }
            }
            m_lastPlaybackFrameMilliseconds = now;
        }

        private void currentProgress_Click(object sender, EventArgs e)
        {
            PlayPositionFocus initialFocus = PlayPositionFocus.Tick;
            if (currentProgress.Owner != null && !currentProgress.Owner.IsDisposed)
            {
                System.Drawing.Point local = currentProgress.Owner.PointToClient(Cursor.Position);
                int splitX = currentProgress.Bounds.Left + (int)(currentProgress.Bounds.Width * 0.48);
                if (local.X < splitX)
                {
                    initialFocus = PlayPositionFocus.Time;
                }
            }

            PlayerData model = _documentContext != null ? _documentContext.Model : null;
            using (PlayTickDialog t = new PlayTickDialog(GetPlayheadNativeTick(), model, initialFocus))
            {
                if (t.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                int clampedTick = Math.Max(0, Math.Min(t.TargetTick, PlayerData.MaxSafeTick));
                SeekPlayheadAndMaybePlay(clampedTick * EventData.VirtualTickSize, forcePlay: t.ShouldAutoPlay);
            }
        }

        /// <summary>
        /// Parks the playhead at <paramref name="virtualTick"/>. Only <paramref name="forcePlay"/>
        /// (Go-To-Tick) or an already-running transport restarts audio from that spot —
        /// a scrub while paused/stopped must not auto-play.
        /// Always pushes the BGA/preview to the same tick - the playback pump alone
        /// would leave the video stranded until the next timer tick (or forever while
        /// stopped).
        /// </summary>
        private void SeekPlayheadAndMaybePlay(int virtualTick, bool forcePlay)
        {
            virtualTick = Math.Max(0, virtualTick);
            if (m_editorForm != null && m_editorForm.ActiveSurface != null)
            {
                m_editorForm.ActiveSurface.PlayheadVirtualTick = virtualTick;
                m_editorForm.ActiveSurface.PlayheadPositionVirtualTick = virtualTick;
            }
            if (_documentContext != null && _documentContext.Model != null)
            {
                _documentContext.Model.CurrentTick = virtualTick / EventData.VirtualTickSize;
                _documentContext.Model.SmoothVirtualCurrentTick = virtualTick;
            }

            int nativeTick = virtualTick / EventData.VirtualTickSize;
            double seekMs = 0.0;
            if (_documentContext != null && _documentContext.Model != null)
            {
                seekMs = DJMaxEditor.Modes.TempoTimeMap.Build(_documentContext.Model).TickToMs(nativeTick);
            }
            currentProgress.Text = string.Format(
                CultureInfo.InvariantCulture,
                "{0}  |  TICK {1}",
                PlayTickDialog.FormatTimeMs(seekMs),
                nativeTick);
            // Force the next pump to treat this as a fresh position.
            m_lastPlaybackVirtualTick = -1;
            m_pausedNativeTick = -1;

            if (m_player.IsReady)
            {
                // Playing: restart from the new spot. Paused/stopped: park only.
                bool restart = forcePlay || m_player.IsPlaying;
                if (restart)
                {
                    m_audioPlayer.StopAllSounds();
                    SyncTrackMixerMuteStates(m_playerData);
                    m_player.Play(nativeTick);
                    RestoreSoundingVoices(nativeTick);
                }
                else if (m_editorForm != null && m_editorForm.ActiveSurface != null)
                {
                    m_editorForm.ActiveSurface.InvalidateView();
                }
            }

            SyncPreviewToPlayhead();
        }

        /// <summary>
        /// Seeks Gameplay Preview BGA and the standalone BGA Preview to the parked
        /// playhead immediately (scrub while stopped, or mid-chart play start).
        /// </summary>
        private void SyncPreviewToPlayhead()
        {
            if (m_preview != null && !m_preview.IsDisposed && m_preview.Visible)
            {
                m_preview.RefreshPlaybackImmediately();
            }
            if (m_bgaPreview != null && !m_bgaPreview.IsDisposed)
            {
                m_bgaPreview.SyncNow();
            }
        }

        internal struct RestoredVoice
        {
            public uint TrackIndex;
            public uint SoundIndex;
            public float Volume;
            public byte Pan;
            public uint OffsetMilliseconds;
        }

        /// <summary>
        /// Collects every note started strictly before <paramref name="nativeTick"/> whose
        /// audio sample is still ringing at <paramref name="nativeTick"/>, along with its
        /// tempo-integrated mid-sample offset. Restoring all overlapping still-sounding
        /// voices per track ensures long backing tracks (e.g. a BMS BGM track that holds
        /// both a full-song backing track and hundreds of shorter keysounds) are never
        /// drowned out by a later short note on the same track.
        /// Notes sitting exactly at <paramref name="nativeTick"/> are excluded because the
        /// sequencer drains them on the first Update() tick.
        /// </summary>
        internal static List<RestoredVoice> CollectSoundingVoices(
            PlayerData model,
            int nativeTick,
            Func<uint, uint> getSoundLengthMilliseconds)
        {
            return CollectSoundingVoices(
                model,
                nativeTick,
                getSoundLengthMilliseconds,
                exactNativeTick: null,
                includeCurrentTick: false,
                trackFilter: null);
        }

        internal static List<RestoredVoice> CollectSoundingVoices(
            PlayerData model,
            int nativeTick,
            Func<uint, uint> getSoundLengthMilliseconds,
            double? exactNativeTick,
            bool includeCurrentTick,
            ICollection<uint> trackFilter)
        {
            var voices = new List<RestoredVoice>();
            if ((!includeCurrentTick && nativeTick <= 0) ||
                nativeTick < 0 ||
                model == null ||
                model.Tracks == null ||
                getSoundLengthMilliseconds == null)
            {
                return voices;
            }

            DJMaxEditor.Modes.TempoTimeMap timeMap = DJMaxEditor.Modes.TempoTimeMap.Build(model);
            double targetMs = exactNativeTick.HasValue
                ? timeMap.TickToMs(exactNativeTick.Value)
                : timeMap.TickToMs(nativeTick);
            var soundLengths = new Dictionary<uint, uint>(128);

            foreach (TrackData track in model.Tracks)
            {
                if (track == null)
                {
                    continue;
                }
                if (trackFilter != null && !trackFilter.Contains(track.Idx))
                {
                    continue;
                }

                foreach (EventData ev in track.Events)
                {
                    if (ev == null || ev.EventType != EventType.Note)
                    {
                        continue;
                    }
                    if (includeCurrentTick ? ev.Tick > nativeTick : ev.Tick >= nativeTick)
                    {
                        break;
                    }
                    if (ev.Instrument == null || ev.Instrument.InsNum == 0)
                    {
                        continue;
                    }

                    uint soundIndex = ev.Instrument.InsNum;
                    uint lengthMs;
                    if (!soundLengths.TryGetValue(soundIndex, out lengthMs))
                    {
                        lengthMs = getSoundLengthMilliseconds(soundIndex);
                        soundLengths[soundIndex] = lengthMs;
                    }
                    if (lengthMs == 0)
                    {
                        continue;
                    }

                    double startMs = timeMap.TickToMs(ev.Tick);
                    double elapsedMs = targetMs - startMs;
                    if (elapsedMs < 0.0 || elapsedMs >= lengthMs)
                    {
                        continue;
                    }

                    voices.Add(new RestoredVoice
                    {
                        TrackIndex = track.Idx,
                        SoundIndex = soundIndex,
                        Volume = track.Volume,
                        Pan = ev.Pan,
                        OffsetMilliseconds = (uint)elapsedMs
                    });
                }
            }

            return voices;
        }

        /// <summary>
        /// Re-strikes every voice that would still be sounding at
        /// <paramref name="nativeTick"/>, mid-sample. The sequencer skips past notes
        /// strictly before the seek tick; without this the BGM (often a short-duration
        /// note carrying a long ogg on the same BMS BGM track as shorter keysounds)
        /// restarts silent or from 0:00.
        /// </summary>
        private void RestoreSoundingVoices(
            int nativeTick,
            double? exactNativeTick = null,
            bool includeCurrentTick = false,
            ICollection<uint> trackFilter = null,
            bool skipAlreadyPlaying = false)
        {
            if ((!includeCurrentTick && nativeTick <= 0) ||
                nativeTick < 0 ||
                m_playerData == null ||
                m_audioPlayer == null)
            {
                return;
            }

            List<RestoredVoice> voices = CollectSoundingVoices(
                m_playerData,
                nativeTick,
                m_audioPlayer.GetSoundLengthMilliseconds,
                exactNativeTick,
                includeCurrentTick,
                trackFilter);

            for (int i = 0; i < voices.Count; i++)
            {
                RestoredVoice voice = voices[i];
                if (m_playerData.TrackMixer != null && !m_playerData.TrackMixer.IsAudible(voice.TrackIndex))
                {
                    continue;
                }
                if (skipAlreadyPlaying && m_audioPlayer.IsSoundPlayingOnTrack(voice.TrackIndex, voice.SoundIndex))
                {
                    continue;
                }
                if (!m_audioPlayer.PlaySound(
                        voice.TrackIndex,
                        voice.SoundIndex,
                        voice.Volume,
                        voice.Pan,
                        voice.OffsetMilliseconds))
                {
                    Logs.Write(
                        "Failed to restore sounding voice on track : {0}, soundIndex : {1}",
                        voice.TrackIndex,
                        voice.SoundIndex);
                }
            }
        }

        private static List<EventData> ExtractTempoEvents(PlayerData model)
        {
            var result = new List<EventData>();
            EventData[] timeline = model != null && model.Tracks != null ? model.Tracks.Events : null;
            if (timeline == null)
            {
                return result;
            }

            for (int i = 0; i < timeline.Length; i++)
            {
                EventData ev = timeline[i];
                if (ev != null && ev.EventType == EventType.Tempo && ev.Tempo > 0)
                {
                    result.Add(ev);
                }
            }
            return result;
        }

        private static double TickToMilliseconds(int tick, float initialTempo, List<EventData> tempoEvents)
        {
            if (tick <= 0)
            {
                return 0.0;
            }

            double period = PeriodForTempo(initialTempo);
            double ms = 0.0;
            int cursor = 0;

            if (tempoEvents != null)
            {
                for (int i = 0; i < tempoEvents.Count; i++)
                {
                    EventData ev = tempoEvents[i];
                    if (ev.Tick >= tick)
                    {
                        break;
                    }
                    ms += (ev.Tick - cursor) * period;
                    cursor = ev.Tick;
                    period = PeriodForTempo(ev.Tempo);
                }
            }

            ms += (tick - cursor) * period;
            return ms;
        }

        /// <summary>
        /// Wall-clock ms from <paramref name="fromTick"/> to <paramref name="toTick"/>,
        /// integrating the chart tempo map the same way the sequencer does
        /// (48 ticks per beat).
        /// </summary>
        private static double ElapsedMillisecondsBetween(int fromTick, int toTick, PlayerData model)
        {
            if (model == null || toTick <= fromTick)
            {
                return 0.0;
            }

            List<EventData> tempoEvents = ExtractTempoEvents(model);
            return TickToMilliseconds(toTick, model.Tempo, tempoEvents) -
                TickToMilliseconds(fromTick, model.Tempo, tempoEvents);
        }

        private static double PeriodForTempo(float tempo)
        {
            if (tempo <= 0)
            {
                tempo = 120.0f;
            }
            return 60000.0 / (tempo * 48.0);
        }
    }
}

/*
richtextbox1.Select(richtextbox1.TextLength, 0) 
richtextbox1.SelectionColor = Color.Green 
richtextbox1.AppendText("Append Text might be good idea since select text puts text where the carret is")
 */
