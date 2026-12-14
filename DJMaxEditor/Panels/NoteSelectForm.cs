using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using System.Drawing.Drawing2D;
using DJMaxEditor.Controls.Editor.Renderers;
using DJMaxEditor.Controls.Editor.Renderers.Events;
using DJMaxEditor.DJMax;
using DJMaxEditor.Controls.Editor;

namespace DJMaxEditor.Panels 
{
    public partial class NoteSelectForm : ToolWindow 
    {
        public delegate void OnSelectDataEventDelegate(EventData eventData);

        public event OnSelectDataEventDelegate OnSelectDataEvent;

        private EventsRenderer m_eventsRenderer;

        private GraphicsWrapper m_gw = new GraphicsWrapper();

        private readonly List<KeyValuePair<string, EventData>> m_templates =
            new List<KeyValuePair<string, EventData>>();

        private int _lastPreviewSize = -1;

        internal void SetEventsRenderer(EventsRenderer eventsRenderer)
        {
            if (eventsRenderer == null || object.ReferenceEquals(m_eventsRenderer, eventsRenderer))
            {
                return;
            }
            m_eventsRenderer = eventsRenderer;
            _lastPreviewSize = -1;
            RebuildNotes();
        }

        private NoteListContent CreateNoteFromEventData(string name, EventData eventData, int size)
        {
            NoteListContent basicNote = new NoteListContent();

            basicNote.Description = name;

            basicNote.NotePreview = new Bitmap(size, size);

            if (m_eventsRenderer != null)
            {
                using (var g = Graphics.FromImage(basicNote.NotePreview))
                {
                    var gw = m_gw;
                    gw.UpdateGraphics(g);

                    float scale = 0.5f * size / _SupportSize.Y;
                    g.ScaleTransform(scale, scale, MatrixOrder.Prepend);
                    m_eventsRenderer.RenderEventDataAtInRect(gw, eventData, new Rectangle(0, 0, 90, 90), 70, 70);
                    gw.UpdateGraphics(null);
                }
            }
            basicNote.EventData = eventData;

            return basicNote;
        }

        public void ApplyTheme(IEventRenderer theme)
        {
            if (null == theme)
            {
                return;
            }

            m_templates.Clear();
            foreach (var keyvalue in theme.GetTemplates())
            {
                m_templates.Add(keyvalue);
            }
            _lastPreviewSize = -1;

            RebuildNotes();
        }

        private void RebuildNotes()
        {
            if (m_templates.Count == 0)
            {
                return;
            }

            int size = ComputePreviewSize(m_templates.Count);
            if (size == _lastPreviewSize && m_notes.Count == m_templates.Count)
            {
                return;
            }
            _lastPreviewSize = size;

            DisposeNotePreviews();
            m_notes.Clear();

            foreach (var keyvalue in m_templates)
            {
                m_notes.Add(this.CreateNoteFromEventData(
                    keyvalue.Key,
                    keyvalue.Value,
                    size
                ));
            }

            AvailableNotesList.DataSource = m_notes;
        }

        private void DisposeNotePreviews()
        {
            for (int i = 0; i < m_notes.Count; i++)
            {
                if (m_notes[i]?.NotePreview != null)
                {
                    m_notes[i].NotePreview.Dispose();
                    m_notes[i].NotePreview = null;
                }
            }
        }

        private int ComputePreviewSize(int count)
        {
            if (count <= 0)
            {
                return _SupportSize.Y;
            }

            int availableHeight = AvailableNotesList.ClientSize.Height - 2;
            if (availableHeight <= 0)
            {
                return _SupportSize.Y;
            }

            // Shrink the previews when the theme has more notes than fit on one
            // page, so the whole palette stays visible without scrolling.
            int perRow = availableHeight / count;
            return Math.Max(24, Math.Min(_SupportSize.Y, perRow - 4));
        }

        internal NoteSelectForm(EventsRenderer eventsRenderer) 
            : base()
        {
            InitializeComponent();

            m_eventsRenderer = eventsRenderer;
            AvailableNotesList.SizeChanged += delegate { RebuildNotes(); };
            UI.StudioLocale.LanguageChanged += OnLocaleChanged;
            ApplyLocale();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            UI.StudioLocale.LanguageChanged -= OnLocaleChanged;
            base.OnFormClosed(e);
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
            TabText = UI.StudioLocale.T("Notes", "音符模板");
            Text = TabText;
        }

        public void SelectEvent(byte index) 
        {
            if (index < AvailableNotesList.Rows.Count)
            {
                AvailableNotesList.Rows[index].Selected = true;
            }
        }

        private Rectangle dragBoxFromMouseDown;

        private int rowIndexFromMouseDown;

        private int rowIndexOfItemUnderMouseToDrop;

        private BindingList<NoteListContent> m_notes = new BindingList<NoteListContent>();

        private Rectangle _rect = new Rectangle(0, 0, 0, 5);

        private Point _SupportSize = new Point(70, 70);

        private void AvailableNotesList_SelectionChanged(object sender, EventArgs e) 
        {
            if (sender is DataGridView) {

                DataGridViewSelectedRowCollection selectedRows = (sender as DataGridView).SelectedRows;

                if (selectedRows != null && selectedRows.Count > 0) {

                    DataGridViewRow selectedRow = selectedRows[0];

                    NoteListContent noteListContent = (selectedRow.DataBoundItem as NoteListContent);

                    if (noteListContent != null && OnSelectDataEvent != null) {
                        OnSelectDataEvent(noteListContent.EventData);
                    }
                }
            }
        }

        private void AvailableNotesList_CellToolTipTextNeeded(object sender, DataGridViewCellToolTipTextNeededEventArgs e) 
        {
            DataGridView datagridView = sender as DataGridView;

            if (datagridView == null) { return; }

            string newLine = Environment.NewLine;
            if (e.RowIndex > -1) {

                DataGridViewRow dataGridViewRow1 = datagridView.Rows[e.RowIndex];

                NoteListContent noteListContent = dataGridViewRow1.DataBoundItem as NoteListContent;

                if (noteListContent != null) {
                    e.ToolTipText = noteListContent.Description;
                }
            }
        }

        private void AvailableNotesList_MouseMove(object sender, MouseEventArgs e) 
        {
            if ((e.Button & MouseButtons.Left) == MouseButtons.Left) {
                // If the mouse moves outside the rectangle, start the drag.
                if (dragBoxFromMouseDown != Rectangle.Empty &&
                !dragBoxFromMouseDown.Contains(e.X, e.Y) &&
                rowIndexFromMouseDown >= 0 &&
                rowIndexFromMouseDown < AvailableNotesList.Rows.Count) {
                    // Proceed with the drag and drop, passing in the list item.                    
                    DragDropEffects dropEffect = AvailableNotesList.DoDragDrop(
                          AvailableNotesList.Rows[rowIndexFromMouseDown],
                          DragDropEffects.Move);
                }
            }
        }

        private void AvailableNotesList_MouseDown(object sender, MouseEventArgs e)
        {
            // Get the index of the item the mouse is below.
            rowIndexFromMouseDown = AvailableNotesList.HitTest(e.X, e.Y).RowIndex;

            if (rowIndexFromMouseDown != -1) {
                // Remember the point where the mouse down occurred.
                // The DragSize indicates the size that the mouse can move
                // before a drag event should be started.
                Size dragSize = SystemInformation.DragSize;

                // Create a rectangle using mouseDownPoint, autosize and center.
                dragBoxFromMouseDown = new Rectangle(
                    new Point(e.X - (dragSize.Width / 2),
                              e.Y - (dragSize.Height / 2)),
                    dragSize);
            }
            else {
                // Reset the rectangle if the mouse is not over an item.
                dragBoxFromMouseDown = Rectangle.Empty;
            }
        }

        private void AvailableNotesList_DragOver(object sender, DragEventArgs e) 
        {
            e.Effect = e.Data != null && e.Data.GetDataPresent(typeof(DataGridViewRow))
                ? DragDropEffects.Move
                : DragDropEffects.None;
        }

        private void AvailableNotesList_DragDrop(object sender, DragEventArgs e) 
        {
            // The mouse locations are relative to the screen, so they must be 
            // converted to client coordinates.
            Point clientPoint = AvailableNotesList.PointToClient(new Point(e.X, e.Y));

            // Get the row index of the item the mouse is below. 
            rowIndexOfItemUnderMouseToDrop = AvailableNotesList.HitTest(clientPoint.X, clientPoint.Y).RowIndex;

            // If the drag operation was a move then reorder the bound data source safely.
            if (e.Effect == DragDropEffects.Move &&
                rowIndexFromMouseDown >= 0 && rowIndexFromMouseDown < m_notes.Count &&
                rowIndexOfItemUnderMouseToDrop >= 0 && rowIndexOfItemUnderMouseToDrop < m_notes.Count &&
                rowIndexFromMouseDown != rowIndexOfItemUnderMouseToDrop)
            {
                NoteListContent item = m_notes[rowIndexFromMouseDown];
                m_notes.RemoveAt(rowIndexFromMouseDown);
                m_notes.Insert(rowIndexOfItemUnderMouseToDrop, item);

                if (rowIndexFromMouseDown < m_templates.Count &&
                    rowIndexOfItemUnderMouseToDrop <= m_templates.Count)
                {
                    var template = m_templates[rowIndexFromMouseDown];
                    m_templates.RemoveAt(rowIndexFromMouseDown);
                    m_templates.Insert(Math.Min(rowIndexOfItemUnderMouseToDrop, m_templates.Count), template);
                }

                if (rowIndexOfItemUnderMouseToDrop < AvailableNotesList.Rows.Count)
                {
                    AvailableNotesList.ClearSelection();
                    AvailableNotesList.Rows[rowIndexOfItemUnderMouseToDrop].Selected = true;
                }
            }
        }
    }

    public class NoteListContent 
    {
        public Bitmap NotePreview { get; set; }

        [Browsable(false)]
        public EventData EventData { get; set; }

        [Browsable(false)]
        public String Description { get; set; }
    }
}
