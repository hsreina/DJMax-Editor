using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using DJMaxEditor.Controls.Editor;

namespace DJMaxEditor.UI
{
    /// <summary>
    /// DropDownList-style picker whose popup is a managed ToolStripDropDown instead of the
    /// native combobox listbox. On machines running desktop-hook software (remote-desktop
    /// tools, overlay/input utilities) the native CB_SHOWDROPDOWN path burns ~90ms inside
    /// USER32 per open and per close - every dropdown in every application stutters there -
    /// while a managed popup opens and closes in ~3ms. The control keeps the flat, dark
    /// studio look and the same contract as the ComboBox it replaces: an Items collection,
    /// SelectedIndex/SelectedIndexChanged, arrow-key selection while focused.
    ///
    /// <para>With <see cref="Editable"/> set it also covers the ComboBox DropDown style: an
    /// embedded text box with prefix auto-suggestion from the items (the SuggestAppend the
    /// search dialogs use), committed with Enter or a click.</para>
    /// </summary>
    internal sealed class StudioDropdown : Control
    {
        private const int ArrowWidth = 16;

        private readonly ItemCollection _items;
        private int _selectedIndex = -1;
        private bool _hot;
        private ToolStripDropDown _popup;
        private long _lastClosedBySelfClickMs;

        private TextBox _editor;
        private bool _editable;
        private int _updateCount;
        private bool _completing;
        private bool _suggesting;
        private bool _suppressAutoSuggest;
        private string _lastEditorText = string.Empty;
        private int _highlightIndex = -1;

        public StudioDropdown()
        {
            _items = new ItemCollection(this);
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable |
                ControlStyles.StandardClick |
                ControlStyles.UserPaint, true);
            BackColor = StudioDesignSystem.Deck;
            ForeColor = StudioDesignSystem.Frost;
            Font = StudioDesignSystem.BodyFont(8.5f);
            Size = new Size(126, 22);
            TabStop = true;
        }

        public event EventHandler SelectedIndexChanged;

        public ItemCollection Items
        {
            get { return _items; }
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                if (value < -1 || value >= _items.Count)
                {
                    throw new ArgumentOutOfRangeException("value");
                }
                if (_selectedIndex == value)
                {
                    return;
                }
                _selectedIndex = value;
                Invalidate();
                EventHandler handler = SelectedIndexChanged;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            }
        }

        public bool DroppedDown
        {
            get { return _popup != null; }
        }

        /// <summary>ComboBox DropDown style: an embedded text box with item suggestions
        /// instead of a fixed pick list. Text/TextChanged/SelectAll forward to the editor.</summary>
        public bool Editable
        {
            get { return _editable; }
            set
            {
                if (_editable == value)
                {
                    return;
                }
                _editable = value;
                if (_editable)
                {
                    EnsureEditor();
                    _editor.Visible = true;
                    LayoutEditor();
                }
                else if (_editor != null)
                {
                    _editor.Visible = false;
                }
                Invalidate();
            }
        }

        /// <summary>The picked label (DropDownList) or the editor content (Editable).</summary>
        public new string Text
        {
            get
            {
                if (_editable)
                {
                    return Editor.Text;
                }
                return _selectedIndex >= 0 && _selectedIndex < _items.Count
                    ? (_items[_selectedIndex]?.ToString() ?? string.Empty)
                    : string.Empty;
            }
            set
            {
                if (_editable)
                {
                    Editor.Text = value ?? string.Empty;
                    return;
                }
                for (int i = 0; i < _items.Count; i++)
                {
                    if (string.Equals(_items[i]?.ToString() ?? string.Empty, value, StringComparison.OrdinalIgnoreCase))
                    {
                        SelectedIndex = i;
                        return;
                    }
                }
            }
        }

        public void SelectAll()
        {
            if (_editable)
            {
                Editor.Focus();
                Editor.SelectAll();
            }
        }

        /// <summary>Batches structural item changes; the repaint waits for
        /// <see cref="EndUpdate"/>.</summary>
        public void BeginUpdate()
        {
            _updateCount++;
        }

        public void EndUpdate()
        {
            if (_updateCount > 0)
            {
                _updateCount--;
            }
            if (_updateCount == 0)
            {
                Invalidate();
            }
        }

        private TextBox Editor
        {
            get
            {
                EnsureEditor();
                return _editor;
            }
        }

        private void EnsureEditor()
        {
            if (_editor != null)
            {
                return;
            }
            _editor = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = StudioDesignSystem.Deck,
                ForeColor = StudioDesignSystem.Frost,
                Font = Font
            };
            _editor.TextChanged += EditorTextChanged;
            _editor.KeyDown += EditorKeyDown;
            Controls.Add(_editor);
            LayoutEditor();
        }

        private void LayoutEditor()
        {
            if (_editor == null)
            {
                return;
            }
            int height = Math.Min(_editor.PreferredHeight, Height - 2);
            _editor.Bounds = new Rectangle(
                4, (Height - height) / 2, Width - ArrowWidth - 8, height);
        }

        /// <summary>Structural item change: keep the selection inside the new bounds and
        /// repaint, firing SelectedIndexChanged when the index actually moved.</summary>
        internal void OnItemsChanged()
        {
            if (_selectedIndex >= _items.Count)
            {
                SelectedIndex = _items.Count - 1;
            }
            else if (_updateCount == 0)
            {
                Invalidate();
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutEditor();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hot = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hot = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left)
            {
                return;
            }
            if (_editable && e.X < Width - ArrowWidth)
            {
                // Text area click: the embedded editor receives it and places the caret.
                return;
            }
            Focus();
            if (DroppedDown)
            {
                CloseDropdown();
                return;
            }
            // When the popup is already open with AutoClose=true, clicking this button causes
            // ToolStripDropDown to close on WM_LBUTTONDOWN milliseconds before OnMouseDown fires.
            // Suppress immediate re-open so a second left-click cleanly toggles the popup closed.
            if (_lastClosedBySelfClickMs > 0 && (NowMs() - _lastClosedBySelfClickMs) < 400)
            {
                _lastClosedBySelfClickMs = 0;
                return;
            }
            _lastClosedBySelfClickMs = 0;
            OpenDropdown(null);
        }

        private static long NowMs()
        {
            return (Stopwatch.GetTimestamp() * 1000L) / Stopwatch.Frequency;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_editable)
            {
                return; // the embedded editor owns the keys
            }
            if (e.Alt && e.KeyCode == Keys.Down)
            {
                OpenDropdown(null);
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Escape && DroppedDown)
            {
                CloseDropdown();
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
            {
                if (_items.Count == 0)
                {
                    return;
                }
                int delta = e.KeyCode == Keys.Down ? 1 : -1;
                int next = _selectedIndex < 0
                    ? (delta > 0 ? 0 : _items.Count - 1)
                    : (_selectedIndex + delta + _items.Count) % _items.Count;
                SelectedIndex = next;
                e.Handled = true;
            }
        }

        private void EditorKeyDown(object sender, KeyEventArgs e)
        {
            _suppressAutoSuggest = e.KeyCode == Keys.Back || e.KeyCode == Keys.Delete;
            if (e.Alt && e.KeyCode == Keys.Down)
            {
                if (DroppedDown) { CloseDropdown(); } else { OpenDropdown(null); }
                e.Handled = true;
                return;
            }
            if (DroppedDown && _suggesting)
            {
                if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
                {
                    MoveHighlight(e.KeyCode == Keys.Down ? 1 : -1);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                }
                if (e.KeyCode == Keys.Enter)
                {
                    CommitHighlight();
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                }
                if (e.KeyCode == Keys.Escape)
                {
                    CloseDropdown();
                    e.Handled = true;
                    return;
                }
            }
            else if (e.KeyCode == Keys.Down)
            {
                OpenDropdown(null);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        private void EditorTextChanged(object sender, EventArgs e)
        {
            string currentText = Editor.Text ?? string.Empty;
            bool textShrunk = currentText.Length < _lastEditorText.Length;
            _lastEditorText = currentText;

            bool suppress = _suppressAutoSuggest || textShrunk;
            _suppressAutoSuggest = false;

            if (!_completing)
            {
                if (suppress)
                {
                    if (currentText.Length == 0)
                    {
                        CloseDropdown();
                    }
                }
                else
                {
                    ApplyAutoSuggest();
                }
            }
            OnTextChanged(e);
            Invalidate();
        }

        /// <summary>SuggestAppend: extend the typed prefix to the first matching item and
        /// list every prefix match in the popup. Nothing happens on a zero-length or
        /// unmatched prefix - the popup simply stays closed.</summary>
        private void ApplyAutoSuggest()
        {
            if (!_editable)
            {
                return;
            }
            string prefix = Editor.Text;
            if (prefix.Length == 0)
            {
                CloseDropdown();
                return;
            }

            var matches = new List<int>();
            for (int i = 0; i < _items.Count; i++)
            {
                string candidate = _items[i]?.ToString() ?? string.Empty;
                if (candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(i);
                }
            }
            if (matches.Count == 0)
            {
                CloseDropdown();
                return;
            }

            string first = _items[matches[0]]?.ToString() ?? string.Empty;
            if (first.Length > prefix.Length && !string.Equals(first, prefix, StringComparison.Ordinal))
            {
                _completing = true;
                try
                {
                    Editor.Text = first;
                    _lastEditorText = first;
                    Editor.Select(prefix.Length, first.Length - prefix.Length);
                }
                finally
                {
                    _completing = false;
                }
            }
            OpenDropdown(matches);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (_editable && _editor != null && !_editor.Focused)
            {
                _editor.Focus();
            }
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Invalidate();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_editor != null)
            {
                _editor.Font = Font;
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (var brush = new SolidBrush(StudioDesignSystem.Deck))
            {
                g.FillRectangle(brush, ClientRectangle);
            }

            Color border = !Enabled
                ? StudioDesignSystem.Border
                : _hot || DroppedDown || Focused || (_editor != null && _editor.Focused)
                    ? StudioDesignSystem.Hover
                    : StudioDesignSystem.Border;
            using (var pen = new Pen(border))
            {
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }

            Color textColor = Enabled ? ForeColor : StudioDesignSystem.Disabled;
            if (!_editable)
            {
                string label = _selectedIndex >= 0 && _selectedIndex < _items.Count
                    ? (_items[_selectedIndex]?.ToString() ?? string.Empty)
                    : string.Empty;
                var textBounds = new Rectangle(4, 0, Width - ArrowWidth - 8, Height);
                TextRenderer.DrawText(g, label, Font, textBounds, textColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            }

            int arrowCenterX = Width - ArrowWidth / 2;
            int arrowCenterY = Height / 2;
            var arrow = new[]
            {
                new Point(arrowCenterX - 4, arrowCenterY - 2),
                new Point(arrowCenterX + 4, arrowCenterY - 2),
                new Point(arrowCenterX, arrowCenterY + 3),
            };
            using (var brush = new SolidBrush(textColor))
            {
                g.FillPolygon(brush, arrow);
            }
        }

        /// <summary>The whole-catalogue popup (filter null) or the suggestion list for the
        /// typed prefix. Suggestion popups navigate with the arrows and commit with Enter;
        /// both close on click, Escape or an outside click.</summary>
        private void OpenDropdown(IList<int> filter)
        {
            int count = filter == null ? _items.Count : filter.Count;
            if (count == 0)
            {
                return;
            }
            CloseDropdown();

            if (filter == null)
            {
                OpenScrollableDropdown();
                return;
            }

            var dropDown = new ToolStripDropDownMenu
            {
                BackColor = StudioDesignSystem.Deck,
                ForeColor = StudioDesignSystem.Frost,
                Renderer = DarkPopupRenderer.Instance,
                Padding = new Padding(2),
                ShowImageMargin = false,
                ShowCheckMargin = true,
                MaximumSize = new Size(0, 24 * 16 + 8)
            };

            int width = Width;
            for (int position = 0; position < count; position++)
            {
                int index = filter[position];
                string text = _items[index]?.ToString() ?? string.Empty;
                Size textSize = TextRenderer.MeasureText(
                    text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine);
                width = Math.Max(width, textSize.Width + 28);

                var item = new ToolStripMenuItem(text)
                {
                    Tag = index,
                    Padding = new Padding(6, 2, 6, 2),
                    Margin = Padding.Empty,
                    AutoSize = true
                };
                int picked = index;
                item.Click += delegate
                {
                    CommitItem(picked);
                };
                if (position == 0)
                {
                    item.Select();
                }
                dropDown.Items.Add(item);
            }
            dropDown.MinimumSize = new Size(width, 0);
            AttachPopupLifecycle(dropDown, true);
            _popup = dropDown;
            _suggesting = true;
            _highlightIndex = 0;
            Invalidate();
            dropDown.Show(this, new Point(0, Height));
        }

        private void OpenScrollableDropdown()
        {
            int count = _items.Count;
            int width = Width;
            var labels = new List<StudioPopupListBox.Entry>(count);
            for (int i = 0; i < count; i++)
            {
                string text = _items[i]?.ToString() ?? string.Empty;
                Size textSize = TextRenderer.MeasureText(
                    text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine);
                width = Math.Max(width, textSize.Width + 40);
                labels.Add(new StudioPopupListBox.Entry(text, i, false));
            }

            int visibleRows = Math.Min(count, 16);
            bool needsScroll = count > visibleRows;
            if (needsScroll)
            {
                width += SystemInformation.VerticalScrollBarWidth;
            }
            width = Math.Min(Math.Max(width, Width), 360);

            var listBox = new StudioPopupListBox
            {
                Font = Font
            };
            listBox.SetEntries(labels, _selectedIndex);
            int listHeight = listBox.ComputeHeight(visibleRows);
            listBox.Size = new Size(width, listHeight);

            var host = new ToolStripControlHost(listBox)
            {
                AutoSize = false,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                Size = listBox.Size
            };

            var dropDown = new ToolStripDropDown
            {
                AutoSize = true,
                BackColor = StudioDesignSystem.Border,
                Padding = new Padding(1),
                Margin = Padding.Empty,
                DropShadowEnabled = false
            };
            dropDown.Items.Add(host);

            listBox.EntryActivated += delegate(object sender, StudioPopupListBox.EntryEventArgs e)
            {
                if (e.Entry == null || e.Entry.IsSeparator)
                {
                    return;
                }
                int picked = (int)e.Entry.Tag;
                if (_editable)
                {
                    CommitItem(picked);
                }
                else
                {
                    SelectedIndex = picked;
                    CloseDropdown();
                }
            };
            listBox.CancelRequested += delegate
            {
                CloseDropdown();
            };

            listBox.AttachWheelFilter(dropDown);
            dropDown.Opened += delegate
            {
                listBox.ScrollActiveIntoView();
                listBox.Focus();
            };

            AttachPopupLifecycle(dropDown, false);
            _popup = dropDown;
            _suggesting = false;
            _highlightIndex = -1;
            Invalidate();
            dropDown.Show(this, new Point(0, Height));
        }

        private void AttachPopupLifecycle(ToolStripDropDown dropDown, bool suggesting)
        {
            dropDown.Closing += delegate(object sender, ToolStripDropDownClosingEventArgs e)
            {
                if (e.CloseReason == ToolStripDropDownCloseReason.AppClicked ||
                    e.CloseReason == ToolStripDropDownCloseReason.AppFocusChange)
                {
                    try
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            Point localPt = PointToClient(Cursor.Position);
                            if (ClientRectangle.Contains(localPt))
                            {
                                _lastClosedBySelfClickMs = NowMs();
                            }
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            };
            dropDown.Closed += delegate
            {
                if (_popup == dropDown)
                {
                    _popup = null;
                    _suggesting = false;
                    _highlightIndex = -1;
                    Invalidate();
                }
                ScheduleDropDownDispose(dropDown);
            };
        }

        private void MoveHighlight(int delta)
        {
            if (_popup == null || !_suggesting)
            {
                return;
            }
            int count = _popup.Items.Count;
            if (count == 0)
            {
                return;
            }
            int next = _highlightIndex < 0
                ? (delta > 0 ? 0 : count - 1)
                : (_highlightIndex + delta + count) % count;
            _highlightIndex = next;
            _popup.Items[next].Select();
        }

        private void CommitHighlight()
        {
            if (_popup == null || !_suggesting || _highlightIndex < 0 ||
                _highlightIndex >= _popup.Items.Count)
            {
                CloseDropdown();
                return;
            }
            int index = (int)_popup.Items[_highlightIndex].Tag;
            CommitItem(index);
        }

        private void CommitItem(int index)
        {
            _completing = true;
            try
            {
                string text = _items[index]?.ToString() ?? string.Empty;
                Editor.Text = text;
                _lastEditorText = text;
                Editor.Select(text.Length, 0);
                SelectedIndex = index;
            }
            finally
            {
                _completing = false;
            }
            CloseDropdown();
        }

        private void CloseDropdown()
        {
            ToolStripDropDown dropDown = _popup;
            if (dropDown == null)
            {
                return;
            }
            _popup = null;
            _suggesting = false;
            _highlightIndex = -1;
            Invalidate();
            dropDown.Close();
            ScheduleDropDownDispose(dropDown);
        }

        private void ScheduleDropDownDispose(ToolStripDropDown dropDown)
        {
            if (dropDown == null || dropDown.IsDisposed)
            {
                return;
            }
            if (!IsDisposed && !Disposing && IsHandleCreated)
            {
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (!dropDown.IsDisposed)
                        {
                            dropDown.Dispose();
                        }
                    }));
                    return;
                }
                catch (InvalidOperationException)
                {
                }
            }
            if (!dropDown.IsDisposed)
            {
                dropDown.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ToolStripDropDown dropDown = _popup;
                _popup = null;
                if (dropDown != null && !dropDown.IsDisposed)
                {
                    dropDown.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        /// <summary>The dark palette for the popup menu, matching the studio dropdowns it
        /// replaces: deck background, hover/selected highlight, frost text.</summary>
        private sealed class DarkPopupRenderer : ToolStripProfessionalRenderer
        {
            internal static readonly DarkPopupRenderer Instance = new DarkPopupRenderer();

            private DarkPopupRenderer()
            {
            }

            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                using (var brush = new SolidBrush(StudioDesignSystem.Deck))
                {
                    e.Graphics.FillRectangle(brush, e.AffectedBounds);
                }
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                var bounds = new Rectangle(Point.Empty, e.Item.Size);
                Color fill = e.Item.Selected || e.Item.Pressed
                    ? StudioDesignSystem.Hover
                    : StudioDesignSystem.Deck;
                using (var brush = new SolidBrush(fill))
                {
                    e.Graphics.FillRectangle(brush, bounds);
                }
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = StudioDesignSystem.Frost;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                using (var pen = new Pen(StudioDesignSystem.Border))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0,
                        e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
                }
            }
        }

        /// <summary>Object item list with the small mutation surface the dropdowns use
        /// (Add/AddRange/Clear/indexer). Structural changes clamp the selection and repaint.</summary>
        public sealed class ItemCollection : IList
        {
            private readonly StudioDropdown _owner;
            private readonly List<object> _items = new List<object>();

            internal ItemCollection(StudioDropdown owner)
            {
                _owner = owner;
            }

            public int Count
            {
                get { return _items.Count; }
            }

            public bool IsReadOnly
            {
                get { return false; }
            }

            public bool IsFixedSize
            {
                get { return false; }
            }

            public bool IsSynchronized
            {
                get { return false; }
            }

            public object SyncRoot
            {
                get { return this; }
            }

            public object this[int index]
            {
                get { return _items[index]; }
                set { _items[index] = value; _owner.Invalidate(); }
            }

            public int Add(object value)
            {
                int index = _items.Count;
                _items.Add(value);
                _owner.OnItemsChanged();
                return index;
            }

            public void AddRange(IEnumerable values)
            {
                foreach (object value in values)
                {
                    _items.Add(value);
                }
                _owner.OnItemsChanged();
            }

            public void Clear()
            {
                if (_items.Count == 0)
                {
                    return;
                }
                _items.Clear();
                _owner.OnItemsChanged();
            }

            public bool Contains(object value)
            {
                return _items.Contains(value);
            }

            public int IndexOf(object value)
            {
                return _items.IndexOf(value);
            }

            public void Insert(int index, object value)
            {
                _items.Insert(index, value);
                _owner.OnItemsChanged();
            }

            public void Remove(object value)
            {
                if (_items.Remove(value))
                {
                    _owner.OnItemsChanged();
                }
            }

            public void RemoveAt(int index)
            {
                _items.RemoveAt(index);
                _owner.OnItemsChanged();
            }

            public void CopyTo(Array array, int index)
            {
                ((ICollection)_items).CopyTo(array, index);
            }

            public IEnumerator GetEnumerator()
            {
                return _items.GetEnumerator();
            }
        }
    }

    /// <summary>
    /// Dark-themed custom-painted scrollable popup list hosted inside a <see cref="ToolStripDropDown"/>
    /// via <see cref="ToolStripControlHost"/>. Uses a non-modal dark <see cref="StudioScrollBar"/>
    /// instead of a native Win32 <see cref="ListBox"/> scrollbar so dragging the thumb never enters
    /// the modal <c>USER32!SBTrackLoop</c> or starves live playback rendering.
    /// Shared by <see cref="StudioDropdown"/> and the toolbar Note Skin picker.
    /// </summary>
    internal sealed class StudioPopupListBox : Control
    {
        internal sealed class Entry
        {
            public Entry(string text, object tag, bool isSeparator)
            {
                Text = text ?? string.Empty;
                Tag = tag;
                IsSeparator = isSeparator;
            }

            public string Text { get; }
            public object Tag { get; }
            public bool IsSeparator { get; }

            public override string ToString()
            {
                return Text;
            }
        }

        internal sealed class EntryEventArgs : EventArgs
        {
            public EntryEventArgs(Entry entry, int index)
            {
                Entry = entry;
                Index = index;
            }

            public Entry Entry { get; }
            public int Index { get; }
        }

        private const int RowHeight = 24;
        private const int ScrollBarWidth = 12;

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly StudioScrollBar _scrollBar;
        private readonly DibBackBuffer _backBuffer = new DibBackBuffer();
        private readonly SolidBrush _deckBrush = new SolidBrush(StudioDesignSystem.Deck);
        private readonly SolidBrush _hoverBrush = new SolidBrush(StudioDesignSystem.Hover);
        private readonly SolidBrush _activeBrush = new SolidBrush(Color.FromArgb(255, 28, 38, 56));
        private readonly Pen _separatorPen = new Pen(StudioDesignSystem.Border);
        private readonly Pen _checkPen = new Pen(StudioDesignSystem.PulseCyan, 1.8f);

        private int _activeIndex = -1;
        private int _hoverIndex = -1;
        private int _scrollOffsetPx;
        private bool _syncingScrollBar;
        private bool _mouseDownOnClient;
        private ToolStripDropDown _wheelDropDown;

        private bool _bufValid;
        private int _bufWidth;
        private int _bufHeight;
        private int _bufScrollOffsetPx;
        private int _bufHoverIndex = -1;
        private int _bufActiveIndex = -1;
        private int _entriesVersion;
        private int _bufEntriesVersion = -1;
        private long _lastPaintTicks;

        private sealed class PopupWheelMessageFilter : IMessageFilter
        {
            private const int WM_MOUSEWHEEL = 0x020A;
            private static readonly PopupWheelMessageFilter Instance = new PopupWheelMessageFilter();
            private static readonly List<StudioPopupListBox> ActivePopups = new List<StudioPopupListBox>();
            private static bool _installed;

            public static void Register(StudioPopupListBox listBox)
            {
                if (listBox == null) return;
                if (!ActivePopups.Contains(listBox))
                {
                    ActivePopups.Add(listBox);
                }
                if (!_installed && ActivePopups.Count > 0)
                {
                    Application.AddMessageFilter(Instance);
                    _installed = true;
                }
            }

            public static void Unregister(StudioPopupListBox listBox)
            {
                if (listBox == null) return;
                ActivePopups.Remove(listBox);
                if (_installed && ActivePopups.Count == 0)
                {
                    Application.RemoveMessageFilter(Instance);
                    _installed = false;
                }
            }

            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != WM_MOUSEWHEEL || ActivePopups.Count == 0)
                {
                    return false;
                }
                for (int i = ActivePopups.Count - 1; i >= 0; i--)
                {
                    StudioPopupListBox lb = ActivePopups[i];
                    if (lb == null || lb.IsDisposed || lb._wheelDropDown == null || lb._wheelDropDown.IsDisposed)
                    {
                        ActivePopups.RemoveAt(i);
                        continue;
                    }
                    if (!lb._wheelDropDown.Visible || !lb.IsHandleCreated)
                    {
                        continue;
                    }
                    int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                    lb.ScrollByWheelDelta(delta);
                    return true;
                }
                if (ActivePopups.Count == 0 && _installed)
                {
                    Application.RemoveMessageFilter(Instance);
                    _installed = false;
                }
                return false;
            }
        }

        public void AttachWheelFilter(ToolStripDropDown dropDown)
        {
            if (dropDown == null) return;
            _wheelDropDown = dropDown;
            dropDown.Opened += delegate { PopupWheelMessageFilter.Register(this); };
            dropDown.Closed += delegate { PopupWheelMessageFilter.Unregister(this); };
            dropDown.Disposed += delegate { PopupWheelMessageFilter.Unregister(this); };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                PopupWheelMessageFilter.Unregister(this);
                _scrollBar.ValueChanged -= ScrollBar_ValueChanged;
                _backBuffer.Dispose();
                _deckBrush.Dispose();
                _hoverBrush.Dispose();
                _activeBrush.Dispose();
                _separatorPen.Dispose();
                _checkPen.Dispose();
            }
            base.Dispose(disposing);
        }

        public StudioPopupListBox()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);
            BackColor = StudioDesignSystem.Deck;
            ForeColor = StudioDesignSystem.Frost;
            TabStop = true;

            _scrollBar = new StudioScrollBar
            {
                Orientation = Orientation.Vertical,
                Dock = DockStyle.Right,
                Width = ScrollBarWidth,
                SmallChange = RowHeight,
                Visible = false
            };
            _scrollBar.ValueChanged += ScrollBar_ValueChanged;
            Controls.Add(_scrollBar);
        }

        public event EventHandler<EntryEventArgs> EntryActivated;
        public event EventHandler CancelRequested;

        public int ItemCount => _entries.Count;

        public int ScrollOffsetPx => _scrollOffsetPx;

        internal StudioScrollBar VerticalScrollBar => _scrollBar;

        public int ActiveIndex
        {
            get { return _activeIndex; }
            set
            {
                if (_activeIndex == value) return;
                int prev = _activeIndex;
                _activeIndex = value;
                InvalidateItem(prev);
                InvalidateItem(_activeIndex);
            }
        }

        private int ContentWidth => Math.Max(0, ClientSize.Width - (_scrollBar.Visible ? _scrollBar.Width : 0));

        private int MaxScrollPx => Math.Max(0, _entries.Count * RowHeight - Math.Max(1, ClientSize.Height));

        public int ComputeHeight(int maxVisibleRows)
        {
            int rows = Math.Max(1, Math.Min(_entries.Count, Math.Max(1, maxVisibleRows)));
            return rows * RowHeight + 2;
        }

        public void SetEntries(IList<Entry> entries, int activeIndex)
        {
            _entries.Clear();
            if (entries != null)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    _entries.Add(entries[i]);
                }
            }
            _activeIndex = activeIndex;
            _hoverIndex = activeIndex;
            _scrollOffsetPx = 0;
            _entriesVersion++;
            _bufValid = false;
            UpdateScrollBarMetrics();
            Invalidate();
        }

        public void SetActiveByTag(object tag, Func<object, object, bool> equals)
        {
            int found = -1;
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry entry = _entries[i];
                if (entry != null && !entry.IsSeparator && equals(entry.Tag, tag))
                {
                    found = i;
                    break;
                }
            }
            ActiveIndex = found;
        }

        public void ScrollActiveIntoView()
        {
            if (_entries.Count == 0) return;
            int target = _activeIndex >= 0 && _activeIndex < _entries.Count ? _activeIndex : 0;
            int visible = Math.Max(1, ClientSize.Height / RowHeight);
            int targetTopRow = Math.Max(0, target - visible / 3);
            UpdateScrollBarMetrics();
            SetScrollOffsetPx(targetTopRow * RowHeight);
            _hoverIndex = target;
            Invalidate();
        }

        public void ScrollByWheelDelta(int delta)
        {
            if (_entries.Count == 0 || delta == 0)
            {
                return;
            }
            int maxScroll = MaxScrollPx;
            if (maxScroll <= 0)
            {
                return;
            }
            int notches = Math.Max(1, Math.Abs(delta) / 120);
            int lines = Math.Max(1, SystemInformation.MouseWheelScrollLines) * notches;
            int stepPx = (delta > 0 ? -lines : lines) * RowHeight;
            if (SetScrollOffsetPx(_scrollOffsetPx + stepPx))
            {
                RefreshHoverFromCursor();
            }
        }

        private void ScrollBar_ValueChanged(object sender, EventArgs e)
        {
            if (_syncingScrollBar)
            {
                return;
            }
            int clamped = Math.Max(0, Math.Min(MaxScrollPx, _scrollBar.Value));
            if (clamped != _scrollOffsetPx)
            {
                _scrollOffsetPx = clamped;
                RefreshHoverFromCursor();
                Invalidate(new Rectangle(0, 0, ContentWidth, ClientSize.Height));
                if (_scrollBar.IsDragging && IsHandleCreated && !IsDisposed)
                {
                    double sinceMs = _lastPaintTicks == 0
                        ? double.MaxValue
                        : (Stopwatch.GetTimestamp() - _lastPaintTicks) * 1000.0 / Stopwatch.Frequency;
                    if (sinceMs >= 6.0)
                    {
                        _scrollBar.FlushIfStarved(6.0);
                        Update();
                    }
                }
            }
        }

        private void UpdateScrollBarMetrics()
        {
            int totalHeight = _entries.Count * RowHeight;
            int viewportHeight = Math.Max(1, ClientSize.Height);
            bool needBar = totalHeight > viewportHeight;

            _syncingScrollBar = true;
            try
            {
                if (_scrollBar.Visible != needBar)
                {
                    _scrollBar.Visible = needBar;
                }
                int maxScroll = Math.Max(0, totalHeight - viewportHeight);
                if (_scrollOffsetPx > maxScroll)
                {
                    _scrollOffsetPx = maxScroll;
                }
                else if (_scrollOffsetPx < 0)
                {
                    _scrollOffsetPx = 0;
                }

                if (needBar)
                {
                    _scrollBar.Minimum = 0;
                    _scrollBar.Maximum = totalHeight;
                    _scrollBar.LargeChange = viewportHeight;
                    _scrollBar.Enabled = true;
                    _scrollBar.Value = _scrollOffsetPx;
                }
                else
                {
                    _scrollBar.Minimum = 0;
                    _scrollBar.Maximum = viewportHeight;
                    _scrollBar.LargeChange = viewportHeight;
                    _scrollBar.Value = 0;
                    _scrollBar.Enabled = false;
                }
            }
            finally
            {
                _syncingScrollBar = false;
            }
        }

        private bool SetScrollOffsetPx(int nextOffset)
        {
            int clamped = Math.Max(0, Math.Min(MaxScrollPx, nextOffset));
            if (clamped == _scrollOffsetPx)
            {
                return false;
            }
            _scrollOffsetPx = clamped;
            if (_scrollBar.Visible)
            {
                _syncingScrollBar = true;
                try
                {
                    _scrollBar.Value = _scrollOffsetPx;
                }
                finally
                {
                    _syncingScrollBar = false;
                }
            }
            Invalidate(new Rectangle(0, 0, ContentWidth, ClientSize.Height));
            return true;
        }

        private void EnsureIndexVisible(int idx)
        {
            if (idx < 0 || idx >= _entries.Count)
            {
                return;
            }
            int itemTop = idx * RowHeight;
            int itemBottom = itemTop + RowHeight;
            if (itemTop < _scrollOffsetPx)
            {
                SetScrollOffsetPx(itemTop);
            }
            else if (itemBottom > _scrollOffsetPx + ClientSize.Height)
            {
                SetScrollOffsetPx(itemBottom - ClientSize.Height);
            }
        }

        private void RefreshHoverFromCursor()
        {
            if (!IsHandleCreated)
            {
                return;
            }
            Point client = PointToClient(Cursor.Position);
            if (client.X >= 0 && client.X < ContentWidth && client.Y >= 0 && client.Y < ClientSize.Height)
            {
                UpdateHover(IndexFromPoint(client));
            }
        }

        private int IndexFromPoint(Point pt)
        {
            if (pt.X < 0 || pt.X >= ContentWidth || pt.Y < 0 || pt.Y >= ClientSize.Height)
            {
                return -1;
            }
            int idx = (pt.Y + _scrollOffsetPx) / RowHeight;
            return idx >= 0 && idx < _entries.Count ? idx : -1;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            UpdateScrollBarMetrics();
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            ScrollByWheelDelta(e.Delta);
            if (e is HandledMouseEventArgs hme)
            {
                hme.Handled = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            UpdateHover(IndexFromPoint(e.Location));
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            UpdateHover(-1);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            _mouseDownOnClient = (e.Button == MouseButtons.Left) &&
                e.X >= 0 && e.X < ContentWidth && e.Y >= 0 && e.Y < ClientSize.Height;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool allowActivate = _mouseDownOnClient;
            _mouseDownOnClient = false;
            if (!allowActivate || e.Button != MouseButtons.Left ||
                e.X < 0 || e.X >= ContentWidth || e.Y < 0 || e.Y >= ClientSize.Height)
            {
                return;
            }
            int idx = IndexFromPoint(e.Location);
            ActivateIndex(idx);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.Up || code == Keys.Down ||
                code == Keys.PageUp || code == Keys.PageDown ||
                code == Keys.Home || code == Keys.End ||
                code == Keys.Enter || code == Keys.Escape)
            {
                return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                CancelRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Enter)
            {
                int idx = _hoverIndex >= 0 ? _hoverIndex : _activeIndex;
                ActivateIndex(idx);
                e.Handled = true;
                return;
            }
            if ((e.KeyCode == Keys.Down || e.KeyCode == Keys.Up) && _entries.Count > 0)
            {
                int dir = e.KeyCode == Keys.Down ? 1 : -1;
                int idx = _hoverIndex >= 0 ? _hoverIndex : (_activeIndex >= 0 ? _activeIndex : 0);
                for (int tries = 0; tries < _entries.Count; tries++)
                {
                    idx = (idx + dir + _entries.Count) % _entries.Count;
                    Entry entry = _entries[idx];
                    if (entry != null && !entry.IsSeparator)
                    {
                        UpdateHover(idx);
                        EnsureIndexVisible(idx);
                        break;
                    }
                }
                e.Handled = true;
                return;
            }
            if ((e.KeyCode == Keys.PageDown || e.KeyCode == Keys.PageUp) && _entries.Count > 0)
            {
                int page = Math.Max(1, ClientSize.Height / RowHeight);
                int dir = e.KeyCode == Keys.PageDown ? 1 : -1;
                int start = _hoverIndex >= 0 ? _hoverIndex : (_activeIndex >= 0 ? _activeIndex : 0);
                int idx = Math.Max(0, Math.Min(_entries.Count - 1, start + dir * page));
                while (idx >= 0 && idx < _entries.Count && (_entries[idx] == null || _entries[idx].IsSeparator))
                {
                    idx += dir;
                }
                if (idx >= 0 && idx < _entries.Count)
                {
                    UpdateHover(idx);
                    EnsureIndexVisible(idx);
                }
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        internal void ActivateIndex(int idx)
        {
            if (idx < 0 || idx >= _entries.Count)
            {
                return;
            }
            Entry entry = _entries[idx];
            if (entry == null || entry.IsSeparator)
            {
                return;
            }
            ActiveIndex = idx;
            EntryActivated?.Invoke(this, new EntryEventArgs(entry, idx));
        }

        private void UpdateHover(int idx)
        {
            if (idx < 0 || idx >= _entries.Count)
            {
                idx = -1;
            }
            else if (_entries[idx] == null || _entries[idx].IsSeparator)
            {
                idx = -1;
            }
            if (_hoverIndex == idx)
            {
                return;
            }
            int prev = _hoverIndex;
            _hoverIndex = idx;
            InvalidateItem(prev);
            InvalidateItem(_hoverIndex);
        }

        private void InvalidateItem(int idx)
        {
            if (idx < 0 || idx >= _entries.Count || !IsHandleCreated)
            {
                return;
            }
            int y = idx * RowHeight - _scrollOffsetPx;
            if (y + RowHeight <= 0 || y >= ClientSize.Height)
            {
                return;
            }
            Invalidate(new Rectangle(0, y, ContentWidth, RowHeight));
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            _bufValid = false;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            // Entire content surface is presented through _backBuffer (DibBackBuffer).
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            _lastPaintTicks = Stopwatch.GetTimestamp();
            int contentW = ContentWidth;
            int h = ClientSize.Height;
            if (contentW <= 0 || h <= 0)
            {
                base.OnPaint(e);
                return;
            }

            Rectangle contentRect = new Rectangle(0, 0, contentW, h);
            Rectangle clip = e.ClipRectangle.IsEmpty
                ? contentRect
                : Rectangle.Intersect(contentRect, e.ClipRectangle);
            if (clip.IsEmpty)
            {
                base.OnPaint(e);
                return;
            }

            if (_backBuffer.EnsureSize(contentW, h))
            {
                Graphics bufG = _backBuffer.Graphics;
                bool structuralMatch = _bufValid &&
                    _bufWidth == contentW &&
                    _bufHeight == h &&
                    _bufEntriesVersion == _entriesVersion &&
                    _bufActiveIndex == _activeIndex;

                if (structuralMatch)
                {
                    int deltaY = _scrollOffsetPx - _bufScrollOffsetPx;
                    int prevHover = _bufHoverIndex;
                    if (deltaY == 0)
                    {
                        if (prevHover != _hoverIndex)
                        {
                            _bufHoverIndex = _hoverIndex;
                            RenderSingleRowIntoBuffer(bufG, contentW, h, prevHover);
                            RenderSingleRowIntoBuffer(bufG, contentW, h, _hoverIndex);
                        }
                    }
                    else if (Math.Abs(deltaY) < h / 2)
                    {
                        // Incremental vertical BitBlt: shift cached rows and redraw only the thin exposed band.
                        Rectangle exposed = _backBuffer.ScrollVertical(deltaY);
                        _bufScrollOffsetPx = _scrollOffsetPx;
                        _bufHoverIndex = _hoverIndex;
                        if (!exposed.IsEmpty)
                        {
                            RenderRowsBand(bufG, contentW, h, exposed);
                        }
                        if (prevHover != _hoverIndex)
                        {
                            RenderSingleRowIntoBuffer(bufG, contentW, h, prevHover);
                            RenderSingleRowIntoBuffer(bufG, contentW, h, _hoverIndex);
                        }
                    }
                    else
                    {
                        RenderRowsBand(bufG, contentW, h, contentRect);
                        _bufScrollOffsetPx = _scrollOffsetPx;
                        _bufHoverIndex = _hoverIndex;
                    }
                }
                else
                {
                    RenderRowsBand(bufG, contentW, h, contentRect);
                    _bufValid = true;
                    _bufWidth = contentW;
                    _bufHeight = h;
                    _bufScrollOffsetPx = _scrollOffsetPx;
                    _bufHoverIndex = _hoverIndex;
                    _bufActiveIndex = _activeIndex;
                    _bufEntriesVersion = _entriesVersion;
                }

                _backBuffer.Present(e.Graphics, clip);
            }
            else
            {
                RenderRowsBand(e.Graphics, contentW, h, clip);
            }

            base.OnPaint(e);
        }

        private void RenderSingleRowIntoBuffer(Graphics g, int contentW, int height, int index)
        {
            if (index < 0 || index >= _entries.Count)
            {
                return;
            }
            int y = index * RowHeight - _scrollOffsetPx;
            if (y + RowHeight <= 0 || y >= height)
            {
                return;
            }
            Rectangle rowBand = Rectangle.Intersect(
                new Rectangle(0, 0, contentW, height),
                new Rectangle(0, y, contentW, RowHeight));
            if (!rowBand.IsEmpty)
            {
                RenderRowsBand(g, contentW, height, rowBand);
            }
        }

        private void RenderRowsBand(Graphics g, int contentW, int height, Rectangle band)
        {
            if (band.Width <= 0 || band.Height <= 0)
            {
                return;
            }

            var prevClip = g.ClipBounds;
            g.SetClip(band);
            try
            {
                g.FillRectangle(_deckBrush, band);
                if (_entries.Count == 0)
                {
                    return;
                }

                int clipTop = Math.Max(0, band.Top);
                int clipBottom = Math.Min(height, band.Bottom);
                int first = Math.Max(0, (clipTop + _scrollOffsetPx) / RowHeight);
                int last = Math.Min(_entries.Count - 1, (Math.Max(clipTop, clipBottom - 1) + _scrollOffsetPx) / RowHeight);

                for (int i = first; i <= last; i++)
                {
                    Entry entry = _entries[i];
                    if (entry == null)
                    {
                        continue;
                    }

                    int y = i * RowHeight - _scrollOffsetPx;
                    Rectangle bounds = new Rectangle(0, y, contentW, RowHeight);

                    if (entry.IsSeparator)
                    {
                        int sepY = bounds.Top + bounds.Height / 2;
                        g.DrawLine(_separatorPen, bounds.Left + 8, sepY, bounds.Right - 8, sepY);
                        continue;
                    }

                    bool isHovered = i == _hoverIndex;
                    bool isActive = i == _activeIndex;
                    if (isHovered)
                    {
                        g.FillRectangle(_hoverBrush, bounds);
                    }
                    else if (isActive)
                    {
                        g.FillRectangle(_activeBrush, bounds);
                    }

                    if (isActive)
                    {
                        int cx = bounds.Left + 10;
                        int cy = bounds.Top + bounds.Height / 2;
                        g.DrawLine(_checkPen, cx - 3, cy, cx, cy + 3);
                        g.DrawLine(_checkPen, cx, cy + 3, cx + 5, cy - 4);
                    }

                    Rectangle textRect = new Rectangle(bounds.Left + 24, bounds.Top, Math.Max(0, bounds.Width - 28), bounds.Height);
                    Color fg = isActive ? Color.White : StudioDesignSystem.Frost;
                    TextRenderer.DrawText(
                        g,
                        entry.Text,
                        Font,
                        textRect,
                        fg,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                }
            }
            finally
            {
                g.ResetClip();
            }
        }
    }
}
