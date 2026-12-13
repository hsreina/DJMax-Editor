using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using DJMaxEditor.Editor.Commands;

namespace DJMaxEditor.UI
{
    public sealed class StudioCommandPaletteEntry
    {
        public string Id { get; internal set; }
        public string DisplayName { get; internal set; }
        public string Category { get; internal set; }
        public Keys Shortcut { get; internal set; }
        public bool IsAvailable { get; internal set; }
        public string DisabledExplanation { get; internal set; }
        public bool HasShortcutConflict { get; internal set; }
        public string ConflictExplanation { get; internal set; }
    }

    /// <summary>
    /// Searchable command and shortcut center. Shortcut changes live only in the
    /// supplied registry, so closing the editor restores every registered default.
    /// </summary>
    public sealed class StudioCommandPaletteForm : Form
    {
        private readonly StudioCommandRegistry _registry;
        private readonly Func<StudioCommandContext> _activeContext;
        private readonly Label _eyebrow;
        private readonly Label _title;
        private readonly TextBox _search;
        private readonly DataGridView _commandList;
        private readonly Label _summary;
        private readonly Label _detail;
        private readonly Label _captureHint;
        private readonly Button _run;
        private readonly Button _reassign;
        private readonly Button _reset;
        private readonly Button _resetAll;
        private readonly Font _shortcutCellFont;
        private readonly Font _shortcutTextCellFont;
        private readonly Font _statusCellFont;
        private StudioCommandPaletteEntry[] _visibleEntries =
            new StudioCommandPaletteEntry[0];
        private bool _capturingShortcut;

        public StudioCommandPaletteForm(
            StudioCommandRegistry registry,
            Func<StudioCommandContext> activeContext)
        {
            if (registry == null) throw new ArgumentNullException("registry");
            if (activeContext == null) throw new ArgumentNullException("activeContext");

            _registry = registry;
            _activeContext = activeContext;
            _shortcutCellFont = StudioDesignSystem.UtilityFont(8.5f);
            _shortcutTextCellFont = StudioDesignSystem.BodyFont(8.5f);
            _statusCellFont = StudioDesignSystem.BodyFont(8f, FontStyle.Bold);

            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = StudioDesignSystem.Void;
            ClientSize = new Size(820, 570);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            KeyPreview = true;
            MaximizeBox = false;
            MinimizeBox = false;
            MinimumSize = new Size(700, 500);
            Padding = new Padding(1);
            ShowIcon = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;

            var header = BuildHeader(out _eyebrow, out _title);
            var searchHost = BuildSearchHost(out _search);
            _commandList = BuildCommandList();
            var detailHost = BuildDetailHost(
                out _summary,
                out _detail,
                out _captureHint,
                out _run,
                out _reassign,
                out _reset,
                out _resetAll);

            Controls.Add(_commandList);
            Controls.Add(detailHost);
            Controls.Add(searchHost);
            Controls.Add(header);

            _search.TextChanged += delegate { RefreshEntries(true); };
            _commandList.SelectionChanged += delegate { RefreshSelectionDetail(); };
            _commandList.CellDoubleClick += delegate { ExecuteAndClose(); };
            _run.Click += delegate { ExecuteAndClose(); };
            _reassign.Click += delegate { BeginShortcutCapture(); };
            _reset.Click += delegate
            {
                ResetSelectedShortcut();
                _captureHint.Text = StudioLocale.T(
                    "Default shortcut restored for this session.",
                    "已恢复该命令的默认快捷键。");
            };
            _resetAll.Click += delegate
            {
                _registry.ResetShortcutsToDefaults();
                RefreshEntries(false);
                _captureHint.Text = StudioLocale.T(
                    "All shortcuts restored to registered defaults.",
                    "已将全部快捷键恢复为默认值。");
            };

            Activated += delegate
            {
                RefreshEntries(false);
                _search.Focus();
            };

            StudioLocale.LanguageChanged += OnLanguageChanged;
            ApplyLocalization(resetHint: true);
            RefreshEntries(true);
        }

        public string SearchText
        {
            get { return _search.Text; }
            set { _search.Text = value ?? string.Empty; }
        }

        public IEnumerable<StudioCommandPaletteEntry> VisibleEntries
        {
            get { return _visibleEntries; }
        }

        public string SelectedCommandId
        {
            get
            {
                StudioCommandPaletteEntry selected = SelectedEntry;
                return selected == null ? null : selected.Id;
            }
            set
            {
                foreach (DataGridViewRow row in _commandList.Rows)
                {
                    var entry = row.Tag as StudioCommandPaletteEntry;
                    if (entry != null &&
                        string.Equals(entry.Id, value, StringComparison.OrdinalIgnoreCase))
                    {
                        row.Selected = true;
                        _commandList.CurrentCell = row.Cells[0];
                        RefreshSelectionDetail();
                        return;
                    }
                }
            }
        }

        public bool ExecuteSelected(out string feedback)
        {
            StudioCommandPaletteEntry selected = SelectedEntry;
            if (selected == null)
            {
                feedback = StudioLocale.T("Choose a command first.", "请先选择一条命令。");
                return false;
            }

            StudioCommand command = _registry.Get(selected.Id);
            if (command == null)
            {
                feedback = StudioLocale.T(
                    "The selected command is no longer registered.",
                    "所选命令已不存在。");
                RefreshEntries(true);
                return false;
            }

            if (!selected.IsAvailable)
            {
                feedback = string.IsNullOrWhiteSpace(selected.DisabledExplanation)
                    ? StudioLocale.T(
                        "This command is currently unavailable.",
                        "该命令当前不可用。")
                    : selected.DisabledExplanation;
                _captureHint.Text = feedback;
                return false;
            }

            bool executed = command.TryExecute(out feedback);
            if (!executed)
            {
                _captureHint.Text = string.IsNullOrWhiteSpace(feedback)
                    ? StudioLocale.T(
                        "This command is currently unavailable.",
                        "该命令当前不可用。")
                    : feedback;
            }
            return executed;
        }

        public bool ReassignSelectedShortcut(Keys shortcut, out string feedback)
        {
            StudioCommandPaletteEntry selected = SelectedEntry;
            if (selected == null)
            {
                feedback = StudioLocale.T("Choose a command first.", "请先选择一条命令。");
                return false;
            }

            if (!_registry.ReassignShortcut(selected.Id, shortcut))
            {
                feedback = StudioLocale.T(
                    "The selected command is no longer registered.",
                    "所选命令已不存在。");
                return false;
            }

            string selectedId = selected.Id;
            RefreshEntries(false);
            SelectedCommandId = selectedId;
            StudioCommandPaletteEntry refreshed = SelectedEntry;
            feedback = refreshed != null && refreshed.HasShortcutConflict
                ? refreshed.ConflictExplanation
                : StudioLocale.T(
                    "Shortcut changed for this session.",
                    "快捷键已更新（仅本次会话生效）。");
            return true;
        }

        public void ResetSelectedShortcut()
        {
            StudioCommandPaletteEntry selected = SelectedEntry;
            if (selected == null)
            {
                return;
            }

            string selectedId = selected.Id;
            _registry.ResetShortcut(selectedId);
            RefreshEntries(false);
            SelectedCommandId = selectedId;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            RefreshEntries(false);
            _search.SelectAll();
            _search.Focus();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_capturingShortcut)
            {
                CaptureShortcut(e);
                return;
            }

            if (e.KeyCode == Keys.Escape)
            {
                Close();
                e.SuppressKeyPress = true;
                return;
            }

            if (e.KeyCode == Keys.Enter)
            {
                ExecuteAndClose();
                e.SuppressKeyPress = true;
                return;
            }

            if (e.Control && e.KeyCode == Keys.K)
            {
                _search.SelectAll();
                _search.Focus();
                e.SuppressKeyPress = true;
                return;
            }

            base.OnKeyDown(e);
        }

        private static Panel BuildHeader(out Label eyebrow, out Label title)
        {
            var header = new Panel
            {
                BackColor = StudioDesignSystem.Deck,
                Dock = DockStyle.Top,
                Height = 76,
                Padding = new Padding(22, 14, 22, 8)
            };
            eyebrow = new Label
            {
                AutoSize = false,
                Dock = DockStyle.Top,
                Font = StudioDesignSystem.BodyFont(8.25f, FontStyle.Bold),
                ForeColor = StudioDesignSystem.PulseCyan,
                Height = 18
            };
            title = new Label
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                Font = StudioDesignSystem.DisplayFont(17f),
                ForeColor = StudioDesignSystem.Frost
            };
            header.Controls.Add(title);
            header.Controls.Add(eyebrow);
            return header;
        }

        private static Panel BuildSearchHost(out TextBox search)
        {
            var host = new Panel
            {
                BackColor = StudioDesignSystem.Deck,
                Dock = DockStyle.Top,
                Height = 68,
                Padding = new Padding(22, 8, 22, 12)
            };
            var label = new Label
            {
                Dock = DockStyle.Left,
                Font = StudioDesignSystem.DisplayFont(13f),
                ForeColor = StudioDesignSystem.BeatViolet,
                Text = ">",
                TextAlign = ContentAlignment.MiddleCenter,
                Width = 32
            };
            search = new TextBox
            {
                BackColor = StudioDesignSystem.Lift,
                BorderStyle = BorderStyle.FixedSingle,
                Dock = DockStyle.Fill,
                Font = StudioDesignSystem.BodyFont(13f),
                ForeColor = StudioDesignSystem.Frost,
                Margin = Padding.Empty
            };
            host.Controls.Add(search);
            host.Controls.Add(label);
            return host;
        }

        private static DataGridView BuildCommandList()
        {
            var list = new DataGridView
            {
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = StudioDesignSystem.Void,
                BorderStyle = BorderStyle.None,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                ColumnHeadersHeight = 32,
                Dock = DockStyle.Fill,
                EnableHeadersVisualStyles = false,
                GridColor = StudioDesignSystem.Border,
                MultiSelect = false,
                ReadOnly = true,
                RowHeadersVisible = false,
                RowTemplate = { Height = 38 },
                SelectionMode = DataGridViewSelectionMode.FullRowSelect
            };
            list.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = StudioDesignSystem.Deck,
                Font = StudioDesignSystem.BodyFont(8.5f, FontStyle.Bold),
                ForeColor = StudioDesignSystem.Muted,
                Padding = new Padding(8, 0, 8, 0),
                SelectionBackColor = StudioDesignSystem.Deck
            };
            list.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = StudioDesignSystem.Void,
                Font = StudioDesignSystem.BodyFont(9.5f),
                ForeColor = StudioDesignSystem.Frost,
                Padding = new Padding(8, 0, 8, 0),
                SelectionBackColor = StudioDesignSystem.Selected,
                SelectionForeColor = StudioDesignSystem.Frost
            };

            list.Columns.Add(new DataGridViewTextBoxColumn
            {
                FillWeight = 43,
                HeaderText = "COMMAND",
                Name = "Command"
            });
            list.Columns.Add(new DataGridViewTextBoxColumn
            {
                FillWeight = 19,
                HeaderText = "CATEGORY",
                Name = "Category"
            });
            list.Columns.Add(new DataGridViewTextBoxColumn
            {
                FillWeight = 20,
                HeaderText = "SHORTCUT",
                Name = "Shortcut"
            });
            list.Columns.Add(new DataGridViewTextBoxColumn
            {
                FillWeight = 18,
                HeaderText = "STATUS",
                Name = "Status"
            });
            return list;
        }

        private static Panel BuildDetailHost(
            out Label summary,
            out Label detail,
            out Label captureHint,
            out Button run,
            out Button reassign,
            out Button reset,
            out Button resetAll)
        {
            var host = new Panel
            {
                BackColor = StudioDesignSystem.Deck,
                Dock = DockStyle.Bottom,
                Height = 142,
                Padding = new Padding(22, 12, 22, 12)
            };

            summary = new Label
            {
                AutoEllipsis = true,
                Dock = DockStyle.Top,
                Font = StudioDesignSystem.BodyFont(8.5f, FontStyle.Bold),
                ForeColor = StudioDesignSystem.PulseCyan,
                Height = 20
            };
            detail = new Label
            {
                AutoEllipsis = true,
                Dock = DockStyle.Top,
                Font = StudioDesignSystem.BodyFont(9f),
                ForeColor = StudioDesignSystem.Muted,
                Height = 24
            };
            captureHint = new Label
            {
                AutoEllipsis = true,
                Dock = DockStyle.Top,
                Font = StudioDesignSystem.BodyFont(8.25f),
                ForeColor = StudioDesignSystem.SignalAmber,
                Height = 22
            };

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                Height = 40,
                Padding = Padding.Empty,
                WrapContents = false
            };
            run = CreateActionButton("RUN  Enter", 112, StudioDesignSystem.PulseCyan);
            reassign = CreateActionButton("REASSIGN", 112, StudioDesignSystem.BeatViolet);
            reset = CreateActionButton("RESET SELECTED", 140, StudioDesignSystem.Muted);
            resetAll = CreateActionButton("RESET ALL", 104, StudioDesignSystem.Muted);
            buttons.Controls.Add(run);
            buttons.Controls.Add(reassign);
            buttons.Controls.Add(reset);
            buttons.Controls.Add(resetAll);

            host.Controls.Add(buttons);
            host.Controls.Add(captureHint);
            host.Controls.Add(detail);
            host.Controls.Add(summary);
            return host;
        }

        private static Button CreateActionButton(string text, int minWidth, Color foreground)
        {
            Button button = StudioDesignSystem.CreateDeckButton(text);
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.ForeColor = foreground;
            button.MinimumSize = new Size(minWidth, 32);
            button.Padding = new Padding(12, 0, 12, 0);
            button.Margin = new Padding(6, 4, 0, 4);
            return button;
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => OnLanguageChanged(sender, e))); }
                catch (ObjectDisposedException) { }
                return;
            }
            ApplyLocalization(resetHint: !_capturingShortcut);
            RefreshEntries(false);
        }

        private void ApplyLocalization(bool resetHint)
        {
            Text = StudioLocale.T("Command Palette / Shortcut Center", "命令面板 / 快捷键中心");
            _eyebrow.Text = StudioLocale.T("DJMAX  //  WORKFLOW CONTROL", "DJMAX  //  工作流控制");
            _title.Text = StudioLocale.T("COMMAND PALETTE  /  SHORTCUT CENTER", "命令面板  /  快捷键中心");

            if (_commandList.Columns.Count >= 4)
            {
                _commandList.Columns[0].HeaderText = StudioLocale.T("COMMAND", "命令");
                _commandList.Columns[1].HeaderText = StudioLocale.T("CATEGORY", "分类");
                _commandList.Columns[2].HeaderText = StudioLocale.T("SHORTCUT", "快捷键");
                _commandList.Columns[3].HeaderText = StudioLocale.T("STATUS", "状态");
            }

            _run.Text = StudioLocale.T("RUN  Enter", "执行  Enter");
            _reassign.Text = StudioLocale.T("REASSIGN", "修改快捷键");
            _reset.Text = StudioLocale.T("RESET SELECTED", "重置所选");
            _resetAll.Text = StudioLocale.T("RESET ALL", "全部重置");

            if (_capturingShortcut)
            {
                _captureHint.Text = StudioLocale.T(
                    "PRESS A SHORTCUT  //  Backspace clears  //  Escape cancels",
                    "请按下新的快捷键  //  Backspace 清除  //  Esc 取消");
            }
            else if (resetHint)
            {
                _captureHint.Text = StudioLocale.T(
                    "ENTER runs  //  ESC closes  //  shortcut edits last for this session only",
                    "Enter 执行  //  Esc 关闭  //  快捷键修改仅在本次会话生效");
            }
        }

        private StudioCommandPaletteEntry SelectedEntry
        {
            get
            {
                if (_commandList.SelectedRows.Count == 0)
                {
                    return null;
                }
                return _commandList.SelectedRows[0].Tag as StudioCommandPaletteEntry;
            }
        }

        private void RefreshEntries(bool selectFirst)
        {
            string previousId = selectFirst ? null : SelectedCommandId;
            Dictionary<string, StudioShortcutConflict> conflicts =
                _registry.FindShortcutConflicts()
                    .SelectMany(conflict => conflict.CommandIds.Select(
                        id => new { Id = id, Conflict = conflict }))
                    .ToDictionary(pair => pair.Id, pair => pair.Conflict,
                        StringComparer.OrdinalIgnoreCase);

            _visibleEntries = _registry.Search(_search.Text)
                .Select(command => CreateEntry(command, conflicts))
                .ToArray();

            _commandList.Rows.Clear();
            bool isZh = StudioLocale.IsChinese;
            foreach (StudioCommandPaletteEntry entry in _visibleEntries)
            {
                string categoryCell = isZh ? entry.Category : entry.Category.ToUpperInvariant();
                string statusCell = entry.HasShortcutConflict
                    ? StudioLocale.T("CONFLICT", "冲突")
                    : (entry.IsAvailable
                        ? StudioLocale.T("READY", "就绪")
                        : StudioLocale.T("UNAVAILABLE", "不可用"));
                int index = _commandList.Rows.Add(
                    entry.DisplayName,
                    categoryCell,
                    FormatShortcut(entry.Shortcut),
                    statusCell);
                DataGridViewRow row = _commandList.Rows[index];
                row.Tag = entry;
                row.Cells[2].Style.Font = (entry.Shortcut == Keys.None && isZh)
                    ? _shortcutTextCellFont
                    : _shortcutCellFont;
                row.Cells[3].Style.Font = _statusCellFont;
                row.Cells[3].Style.ForeColor = entry.HasShortcutConflict
                    ? StudioDesignSystem.FaultRed
                    : (entry.IsAvailable
                        ? StudioDesignSystem.PulseCyan
                        : StudioDesignSystem.Disabled);
                if (!entry.IsAvailable)
                {
                    row.DefaultCellStyle.ForeColor = StudioDesignSystem.Disabled;
                }
            }

            if (!string.IsNullOrEmpty(previousId))
            {
                SelectedCommandId = previousId;
            }
            if (_commandList.SelectedRows.Count == 0 && _commandList.Rows.Count > 0)
            {
                _commandList.Rows[0].Selected = true;
                _commandList.CurrentCell = _commandList.Rows[0].Cells[0];
            }

            RefreshSelectionDetail();
        }

        private StudioCommandPaletteEntry CreateEntry(
            StudioCommand command,
            IDictionary<string, StudioShortcutConflict> conflicts)
        {
            bool contextIsActive =
                command.ActiveContext == StudioCommandContext.Global ||
                (command.ActiveContext & _activeContext()) != 0;
            bool commandIsAvailable = command.IsAvailable;
            bool isAvailable = contextIsActive && commandIsAvailable;
            StudioShortcutConflict conflict;
            bool hasConflict = conflicts.TryGetValue(command.Id, out conflict);
            string[] otherIds = hasConflict
                ? conflict.CommandIds
                    .Where(id => !string.Equals(id, command.Id,
                        StringComparison.OrdinalIgnoreCase))
                    .ToArray()
                : new string[0];

            return new StudioCommandPaletteEntry
            {
                Id = command.Id,
                DisplayName = command.DisplayName,
                Category = command.Category,
                Shortcut = _registry.GetCurrentShortcut(command.Id),
                IsAvailable = isAvailable,
                DisabledExplanation = isAvailable
                    ? string.Empty
                    : (!commandIsAvailable
                        ? command.DisabledExplanation
                        : StudioLocale.T(
                            "Unavailable in the current editor context.",
                            "在当前编辑上下文中不可用。")),
                HasShortcutConflict = hasConflict,
                ConflictExplanation = hasConflict
                    ? StudioLocale.T(
                        "Shortcut conflict with " + string.Join(", ", otherIds) + ".",
                        "快捷键冲突：" + string.Join("、", otherIds) + "。")
                    : string.Empty
            };
        }

        private void RefreshSelectionDetail()
        {
            StudioCommandPaletteEntry selected = SelectedEntry;
            bool hasSelection = selected != null;
            _run.Enabled = hasSelection && selected.IsAvailable;
            _reassign.Enabled = hasSelection;
            _reset.Enabled = hasSelection;

            if (!hasSelection)
            {
                _summary.Text = StudioLocale.T("NO MATCHING COMMANDS", "没有匹配的命令");
                _detail.Text = StudioLocale.T(
                    "Try a command name, stable ID, or category.",
                    "请尝试输入命令名称、命令 ID 或分类。");
                return;
            }

            _summary.Text = selected.Id + "  //  " +
                FormatShortcut(selected.Shortcut);
            if (selected.HasShortcutConflict)
            {
                _detail.ForeColor = StudioDesignSystem.FaultRed;
                _detail.Text = selected.ConflictExplanation;
            }
            else if (!selected.IsAvailable)
            {
                _detail.ForeColor = StudioDesignSystem.SignalAmber;
                _detail.Text = string.IsNullOrWhiteSpace(selected.DisabledExplanation)
                    ? StudioLocale.T(
                        "This command is unavailable in the current editor state.",
                        "该命令在当前编辑器状态下不可用。")
                    : selected.DisabledExplanation;
            }
            else
            {
                _detail.ForeColor = StudioDesignSystem.Muted;
                _detail.Text = StudioLocale.T(
                    selected.Category + " command is available in the current editor state.",
                    selected.Category + "命令在当前编辑器状态下可用。");
            }
        }

        private void BeginShortcutCapture()
        {
            if (SelectedEntry == null)
            {
                return;
            }
            _capturingShortcut = true;
            _captureHint.Text = StudioLocale.T(
                "PRESS A SHORTCUT  //  Backspace clears  //  Escape cancels",
                "请按下新的快捷键  //  Backspace 清除  //  Esc 取消");
            _captureHint.ForeColor = StudioDesignSystem.PulseCyan;
        }

        private void CaptureShortcut(KeyEventArgs e)
        {
            e.SuppressKeyPress = true;
            e.Handled = true;

            if (e.KeyCode == Keys.Escape)
            {
                EndShortcutCapture(StudioLocale.T(
                    "Shortcut change cancelled.",
                    "已取消快捷键修改。"));
                return;
            }

            if (e.KeyCode == Keys.ControlKey ||
                e.KeyCode == Keys.ShiftKey ||
                e.KeyCode == Keys.Menu)
            {
                return;
            }

            Keys shortcut = e.KeyCode == Keys.Back
                ? Keys.None
                : e.KeyData;
            string feedback;
            ReassignSelectedShortcut(shortcut, out feedback);
            EndShortcutCapture(feedback);
        }

        private void EndShortcutCapture(string feedback)
        {
            _capturingShortcut = false;
            _captureHint.ForeColor = StudioDesignSystem.SignalAmber;
            _captureHint.Text = feedback;
        }

        private void ExecuteAndClose()
        {
            string feedback;
            if (ExecuteSelected(out feedback))
            {
                Close();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StudioLocale.LanguageChanged -= OnLanguageChanged;
                _shortcutCellFont?.Dispose();
                _shortcutTextCellFont?.Dispose();
                _statusCellFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        private static string FormatShortcut(Keys shortcut)
        {
            if (shortcut == Keys.None)
            {
                return StudioLocale.T("UNASSIGNED", "未分配");
            }

            var parts = new List<string>();
            if ((shortcut & Keys.Control) == Keys.Control) parts.Add("Ctrl");
            if ((shortcut & Keys.Shift) == Keys.Shift) parts.Add("Shift");
            if ((shortcut & Keys.Alt) == Keys.Alt) parts.Add("Alt");

            Keys keyCode = shortcut & Keys.KeyCode;
            if (keyCode != Keys.None)
            {
                string keyName = keyCode == Keys.Space
                    ? "Space"
                    : keyCode.ToString();
                parts.Add(keyName);
            }
            return string.Join("+", parts);
        }
    }
}
