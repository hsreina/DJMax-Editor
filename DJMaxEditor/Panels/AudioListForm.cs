using DJMaxEditor.DJMax;
using DJMaxEditor.UI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace DJMaxEditor 
{
    public partial class AudioListForm : ToolWindow 
    {
        public delegate void ButtonClickedDelegate(object sender);

        public delegate void InstrumentChangedDelegate(object sender, InstrumentData instrumentData, string filename);

        public ButtonClickedDelegate OnPlayPressed { get; set; }

        public ButtonClickedDelegate OnStopPressed { get; set; }

        public InstrumentChangedDelegate OnInstrumentChanged { get; set; }

        private Panel _searchBar;
        private TextBox _searchBox;
        private Label _searchPlaceholder;
        private Button _clearSearchButton;
        private IList<InstrumentData> _allInstruments;
        private bool _updatingFilter;
        private Bitmap _playIcon;
        private Bitmap _stopIcon;

        public DataGridView List {
            get {
                return SoundList;
            }
            set{
                SoundList = value;
            }
        }

        public AudioListForm() 
        {
            InitializeComponent();
            int iconPx = StudioDesignSystem.Scale(16, StudioTheme.GetControlDpi(this));
            _playIcon = StudioTheme.CreateMenuIcon(StudioMenuIcon.PlayPause, iconPx);
            _stopIcon = StudioTheme.CreateMenuIcon(StudioMenuIcon.Stop, iconPx);
            if (toolStripButton1 != null)
            {
                StudioTheme.BindMenuIcon(toolStripButton1, StudioMenuIcon.PlayPause);
                toolStripButton1.Image = _playIcon;
            }
            if (toolStripButton2 != null)
            {
                StudioTheme.BindMenuIcon(toolStripButton2, StudioMenuIcon.Stop);
                toolStripButton2.Image = _stopIcon;
            }
            InitializeSearchBar();
            ConfigureSoundList();
            StudioLocale.LanguageChanged += OnLanguageChanged;
            ApplyLocale();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StudioLocale.LanguageChanged -= OnLanguageChanged;
                if (toolStripButton1 != null)
                {
                    toolStripButton1.Image = null;
                }
                if (toolStripButton2 != null)
                {
                    toolStripButton2.Image = null;
                }
                if (_playIcon != null)
                {
                    _playIcon.Dispose();
                    _playIcon = null;
                }
                if (_stopIcon != null)
                {
                    _stopIcon.Dispose();
                    _stopIcon = null;
                }
                if (components != null)
                {
                    components.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        private void InitializeSearchBar()
        {
            _searchBar = new Panel
            {
                BackColor = StudioDesignSystem.Deck,
                Dock = DockStyle.Top,
                Height = 28,
                Padding = new Padding(6, 4, 6, 4)
            };
            _searchBar.Paint += delegate (object s, PaintEventArgs e)
            {
                using (var pen = new Pen(StudioDesignSystem.Border))
                {
                    e.Graphics.DrawLine(pen, 0, _searchBar.Height - 1, _searchBar.Width, _searchBar.Height - 1);
                }
            };

            var inputWrap = new Panel
            {
                BackColor = StudioDesignSystem.Void,
                Dock = DockStyle.Fill,
                Padding = new Padding(6, 2, 2, 2)
            };
            inputWrap.Paint += delegate (object s, PaintEventArgs e)
            {
                using (var pen = new Pen(StudioDesignSystem.Border))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, inputWrap.Width - 1, inputWrap.Height - 1);
                }
            };

            _clearSearchButton = new Button
            {
                BackColor = StudioDesignSystem.Void,
                Cursor = Cursors.Hand,
                Dock = DockStyle.Right,
                FlatStyle = FlatStyle.Flat,
                Font = StudioDesignSystem.UtilityFont(7.5f),
                ForeColor = StudioDesignSystem.Muted,
                TabStop = false,
                Text = "×",
                Visible = false,
                Width = 18
            };
            _clearSearchButton.FlatAppearance.BorderSize = 0;
            _clearSearchButton.Click += delegate
            {
                _searchBox.Text = string.Empty;
                _searchBox.Focus();
            };

            _searchBox = new TextBox
            {
                BackColor = StudioDesignSystem.Void,
                BorderStyle = BorderStyle.None,
                Dock = DockStyle.Fill,
                Font = StudioDesignSystem.BodyFont(8.25f),
                ForeColor = StudioDesignSystem.Frost
            };
            _searchBox.TextChanged += delegate
            {
                if (_updatingFilter) return;
                UpdateSearchPlaceholder();
                ApplySearchFilter();
            };
            _searchBox.GotFocus += delegate { UpdateSearchPlaceholder(); };
            _searchBox.LostFocus += delegate { UpdateSearchPlaceholder(); };

            _searchPlaceholder = new Label
            {
                AutoSize = false,
                BackColor = Color.Transparent,
                Cursor = Cursors.IBeam,
                Dock = DockStyle.Fill,
                Font = StudioDesignSystem.BodyFont(8f),
                ForeColor = StudioDesignSystem.Muted,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _searchPlaceholder.Click += delegate { _searchBox.Focus(); };

            inputWrap.Controls.Add(_searchPlaceholder);
            inputWrap.Controls.Add(_searchBox);
            inputWrap.Controls.Add(_clearSearchButton);
            _searchPlaceholder.BringToFront();
            _searchBar.Controls.Add(inputWrap);

            // Insert between toolStrip1 (top) and SoundList (fill)
            Controls.Add(_searchBar);
            Controls.SetChildIndex(_searchBar, 1);
            UpdateSearchPlaceholder();
        }

        private void UpdateSearchPlaceholder()
        {
            if (_searchPlaceholder == null || _searchBox == null) return;
            bool empty = string.IsNullOrEmpty(_searchBox.Text);
            _searchPlaceholder.Visible = empty && !_searchBox.Focused;
            _clearSearchButton.Visible = !empty;
        }

        /// <summary>
        /// Binds a document's instrument list and resets the search filter cleanly.
        /// </summary>
        public void SetInstruments(IList<InstrumentData> instruments)
        {
            _allInstruments = instruments;
            _updatingFilter = true;
            try
            {
                if (_searchBox != null)
                {
                    _searchBox.Text = string.Empty;
                }
            }
            finally
            {
                _updatingFilter = false;
            }
            UpdateSearchPlaceholder();
            SoundList.DataSource = instruments;
        }

        public bool IsFiltering { get; private set; }

        private void ApplySearchFilter()
        {
            if (_allInstruments == null)
            {
                return;
            }
            IsFiltering = true;
            try
            {
                string query = (_searchBox?.Text ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(query))
                {
                    SoundList.DataSource = _allInstruments;
                    return;
                }

                var filtered = new List<InstrumentData>();
                for (int i = 0; i < _allInstruments.Count; i++)
                {
                    InstrumentData item = _allInstruments[i];
                    if (item == null) continue;
                    bool matchNum = item.InsNum.ToString().IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                    bool matchName = item.Name != null && item.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (matchNum || matchName)
                    {
                        filtered.Add(item);
                    }
                }
                SoundList.DataSource = new BindingList<InstrumentData>(filtered);
            }
            finally
            {
                IsFiltering = false;
            }
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(ApplyLocale));
                return;
            }
            ApplyLocale();
        }

        private void ApplyLocale()
        {
            TabText = StudioLocale.T("Sounds", "音频列表");
            Text = TabText;
            if (_searchPlaceholder != null)
            {
                _searchPlaceholder.Text = StudioLocale.T("Filter sounds by # or name...", "按编号或文件名筛选音频...");
            }
            if (SoundList != null && SoundList.Columns.Contains("Name"))
            {
                SoundList.Columns["Name"].HeaderText = StudioLocale.T("File", "文件名");
            }
            if (changeToolStripMenuItem != null)
            {
                changeToolStripMenuItem.Text = StudioLocale.T("Change", "替换音频");
            }
            if (toolStripButton1 != null)
            {
                toolStripButton1.ToolTipText = StudioLocale.T("Preview sound", "试听音频");
            }
            if (toolStripButton2 != null)
            {
                toolStripButton2.ToolTipText = StudioLocale.T("Stop preview", "停止试听");
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplyCompactCellStyle();
        }

        private void ConfigureSoundList()
        {
            SoundList.AutoGenerateColumns = false;
            SoundList.Columns.Clear();
            SoundList.Columns.Add(new DataGridViewTextBoxColumn
            {
                DataPropertyName = "InsNum",
                HeaderText = "#",
                Name = "InsNum",
                Width = 36,
                MinimumWidth = 28,
                FillWeight = 18,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                ReadOnly = true,
                Resizable = DataGridViewTriState.True,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            SoundList.Columns.Add(new DataGridViewTextBoxColumn
            {
                DataPropertyName = "Name",
                HeaderText = StudioLocale.T("File", "文件名"),
                Name = "Name",
                MinimumWidth = 48,
                FillWeight = 100,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                ReadOnly = true,
                Resizable = DataGridViewTriState.True,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            ApplyCompactCellStyle();
        }

        private void ApplyCompactCellStyle()
        {
            var pad = new Padding(4, 1, 4, 1);
            SoundList.DefaultCellStyle.Padding = pad;
            SoundList.AlternatingRowsDefaultCellStyle.Padding = pad;
            SoundList.ColumnHeadersDefaultCellStyle.Padding = pad;
            SoundList.RowTemplate.Height = 22;
            if (SoundList.Columns.Contains("InsNum"))
            {
                SoundList.Columns["InsNum"].Width = Math.Max(
                    SoundList.Columns["InsNum"].MinimumWidth, 36);
                SoundList.Columns["InsNum"].DefaultCellStyle.Alignment =
                    DataGridViewContentAlignment.MiddleRight;
            }
            if (_searchBox != null)
            {
                _searchBox.BackColor = StudioDesignSystem.Void;
                _searchBox.ForeColor = StudioDesignSystem.Frost;
            }
        }

        public InstrumentData GetCurrentSelection()
        {
            DataGridViewSelectedRowCollection rows = SoundList.SelectedRows;

            if (rows == null || rows.Count == 0)
            {
                return null;
            }

            DataGridViewRow selectedRow = rows[0];

            if (selectedRow == null)
            {
                return null;
            }

            return selectedRow.DataBoundItem as InstrumentData;
        }

        private void toolStripButton1_Click(object sender, EventArgs e)
        {
            TriggerPlayPressed();
        }

        private void toolStripButton2_Click(object sender, EventArgs e)
        {
            OnStopPressed?.Invoke(this);
        }

        private void SoundList_DoubleClick(object sender, EventArgs e)
        {
            TriggerPlayPressed();
        }

        private void TriggerPlayPressed() 
        {
            OnPlayPressed?.Invoke(this);
        }

        private void SoundList_MouseDown(object sender, MouseEventArgs e)
        {
            DataGridView dataGridView = sender as DataGridView;
            if (null == dataGridView)
            {
                return;
            }

            if (e.Button == MouseButtons.Right)
            {
                var hti = dataGridView.HitTest(e.X, e.Y);
                dataGridView.ClearSelection();

                int rowIndex = hti.RowIndex;
                var rows = dataGridView.Rows;
                if (rowIndex > -1 && rowIndex < rows.Count)
                {
                    rows[rowIndex].Selected = true;
                }
            }
        }

        private void changeToolStripMenuItem_Click(object sender, EventArgs e)
        {
            var currentSelection = GetCurrentSelection();

            if (null == currentSelection)
            {
                return;
            }

            if (currentSelection.Name == "none")
            {
                return;
            }

            DialogResult result = openFileDialog1.ShowDialog(this);
            if (result == DialogResult.OK)
            {
                OnInstrumentChanged?.Invoke(this, currentSelection, openFileDialog1.FileName);
            }
        }
    }
}
