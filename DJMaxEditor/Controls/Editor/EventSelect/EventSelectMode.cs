using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using DJMaxEditor.Undo.Action;
using DJMaxEditor.Controls.Editor.Renderers;
using DJMaxEditor.DJMax;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.Controls.Editor.Handlers;
using DJMaxEditor.Editor;
using DJMaxEditor.UI;

namespace DJMaxEditor 
{
    class EventSelectMode : IDisposable
    {
        public Point BlockSize = new Point(1, 1);

        public int HitTolerance = 8;

        public event EventDataHandler OnSelectEvents;

        public event ChangeEventDataPositionHandler OnChangeEventPosition;

        public event EventDataHandler OnDeleteEvent;

        public EventSelectMode(
            EditorControl editor,
            PlayerData playerData,
            EventsRenderer eventsRenderer,
            ChartSelectionService sharedSelection)
        {
            m_playerData = playerData;
            m_editor = editor;
            m_eventsRenderer = eventsRenderer;
            m_sharedSelection = sharedSelection ?? new ChartSelectionService();
            m_sharedSelection.SelectionChanged += SharedSelectionChanged;
            SharedSelectionChanged(this, EventArgs.Empty);
        }

        public IList<EventData> SelectedItems
        {
            get { return m_selectedObjects.AsReadOnly(); }
        }

        /// <summary>
        /// True while a box selection drag is in progress
        /// </summary>
        public bool IsBoxSelecting
        {
            get { return m_drag.Active && m_selectMode; }
        }

        public void Dispose()
        {
            m_sharedSelection.SelectionChanged -= SharedSelectionChanged;
            if (tbrush != null)
            {
                tbrush.Dispose();
                tbrush = null;
            }
            if (selection_border != null)
            {
                selection_border.Dispose();
                selection_border = null;
            }
        }

        /// <summary>
        /// Delete all the current selection items
        /// </summary>
        public void DeleteSelection()
        {
            OnDeleteEvent?.Invoke(this, m_selectedObjects.ToArray());            
            m_selectedObjects.Clear();
            PublishSharedSelection();
            m_editor.Repaint();
        }

        /// <summary>
        /// Select all event in a track
        /// </summary>
        /// <param name="trackData"></param>
        public void SelectTrack(TrackData trackData)
        {
            if (trackData == null)
            {
                return;
            }

            m_selectedObjects.Clear();

            foreach (EventData eventData in trackData.Events)
            {
                m_selectedObjects.Add(eventData);
            }
            PublishSharedSelection();
        }

        /// <summary>
        /// Select all events
        /// </summary>
        public void SelectAll()
        {
            m_selectedObjects.Clear();

            foreach (EventData eventData in m_playerData.Tracks.Events)
            {
                m_selectedObjects.Add(eventData);
            }

            PublishSharedSelection();
            m_editor.Redraw();
        }

        public void InvertSelection()
        {
            if (m_playerData?.Tracks == null)
            {
                return;
            }

            var currentSelection = new HashSet<EventData>(m_selectedObjects);
            m_selectedObjects.Clear();

            foreach (EventData eventData in m_playerData.Tracks.Events)
            {
                if (currentSelection.Contains(eventData))
                {
                    continue;
                }

                m_selectedObjects.Add(eventData);
            }
            PublishSharedSelection();
        }

        public bool ToggleSelectionAtPos(int x1, int y1, int x2, int y2, bool singleFile = false, bool tootle = false)
        {
            return ToggleSelectionAtPos(x1, y1, x2, y2, singleFile, tootle, null);
        }

        private bool ToggleSelectionAtPos(int x1, int y1, int x2, int y2, bool singleFile, bool tootle, SpecialEventKind? selectionFilter)
        {
            if (x1 > x2)
            {
                int aux = x1;
                x1 = x2;
                x2 = aux;
            }
            if (y1 > y2)
            {
                int aux = y1;
                y1 = y2;
                y2 = aux;
            }

            Rectangle r = new Rectangle(x1, y1, x2 - x1, y2 - y1);
            m_selectionRectangle = r;

            List<EventData> nextSelection;
            HashSet<EventData> nextSet = null;
            if (tootle)
            {
                nextSelection = new List<EventData>(m_selectedObjects);
                nextSet = new HashSet<EventData>(m_selectedObjects);
            }
            else
            {
                nextSelection = new List<EventData>();
            }

            bool didSelect = false;
            foreach (EventData o in m_playerData.Tracks.Events)
            {
                if (o == null)
                {
                    continue;
                }
                if (selectionFilter.HasValue && GetSpecialEventKind(o) != selectionFilter.Value)
                {
                    continue;
                }

                Rectangle eventRectangle = m_eventsRenderer.GetEventRectangle(o, (int)o.TrackId * EventsRenderer.VirtualTrackheight);
                eventRectangle.Inflate(HitTolerance, HitTolerance);
                if (!r.IntersectsWith(eventRectangle))
                {
                    continue;
                }

                didSelect = true;
                if (tootle)
                {
                    if (nextSet.Remove(o))
                    {
                        nextSelection.Remove(o);
                    }
                    else
                    {
                        nextSet.Add(o);
                        nextSelection.Add(o);
                    }
                }
                else
                {
                    nextSelection.Add(o);
                }

                if (singleFile)
                {
                    break;
                }
            }

            if (!SameSelection(nextSelection))
            {
                m_selectedObjects.Clear();
                m_selectedObjects.AddRange(nextSelection);
                PublishSharedSelection();
            }
            return didSelect;
        }

        public EventData GetEventAtPos(int x, int y)
        {
            Rectangle rect = new Rectangle(x, y, 1, 1);
            foreach (EventData o in m_playerData.Tracks.Events)
            {
                Rectangle eventRectangle = m_eventsRenderer.GetEventRectangle(o, (int)o.TrackId * EventsRenderer.VirtualTrackheight);
                eventRectangle.Inflate(HitTolerance, HitTolerance);
                if (eventRectangle.IntersectsWith(rect))
                {
                    return o;
                }
            }

            return null;
        }

        public void Render(GraphicsWrapper g, Rectangle? visibleBounds = null)
        {
            if (m_drag.Active && m_selectMode)
            {
                g.FillRectangle(tbrush, m_selectionRectangle);
                g.DrawRectangle(Pens.LightBlue, m_selectionRectangle);
            }

            Rectangle cullRect = Rectangle.Empty;
            bool cull = visibleBounds.HasValue;
            if (cull)
            {
                cullRect = visibleBounds.Value;
                cullRect.Inflate(16, 16);
            }

            var eventsRenderer = m_eventsRenderer;
            for (int i = 0; i < m_selectedObjects.Count; i++)
            {
                EventData o = m_selectedObjects[i];
                Rectangle rec = eventsRenderer.GetEventRectangle(o, (int)o.TrackId * EventsRenderer.VirtualTrackheight);
                if (cull && !rec.IntersectsWith(cullRect))
                {
                    continue;
                }
                g.FillRectangle(tbrush, rec);
                g.DrawRectangle(selection_border, rec);
                if (o.EventType == EventType.Note && o.VirtualDuration > 0)
                {
                    const int handleSize = 8;
                    int handleY = rec.Top + Math.Max(0, (rec.Height - handleSize) / 2);
                    g.FillRectangle(Brushes.White,
                        rec.Left - (handleSize / 2), handleY, handleSize, handleSize);
                    g.FillRectangle(Brushes.White,
                        rec.Right - (handleSize / 2), handleY, handleSize, handleSize);
                }
            }
        }

        public int EvaluateBlock(int value, bool x)
        {
            int divBy = Math.Max(1, x ? BlockSize.X : BlockSize.Y);
            return (int)Math.Truncate((decimal)((value + (x ? (divBy / 2) : 0) ) / divBy) * divBy);        
        }

        public void MouseDoubleClick(int x, int y, MouseButtons buttons)
        {
            var trackData = GetTrackAtPos(x, y);
            SelectTrack(trackData);
        }

        public TrackData GetTrackAtPos(int x, int y)
        {
            Rectangle rect = new Rectangle(x, y, 1, 1);
            foreach (TrackData trackData in m_playerData.Tracks)
            {
                Rectangle rectangle = m_eventsRenderer.GetTrackRectangle(trackData, m_playerData.VirtualMaxTick);
                if (rect.IntersectsWith(rectangle))
                {
                    return trackData;
                }
            }
            return null;
        }

        public bool MouseDown(int x, int y, MouseButtons buttons, bool toogle = false)
        {
            m_drag.Start(x, y, EvaluateBlock(x, true), EvaluateBlock(y, false));

            bool didToggledAtPos = false;

            if (m_selectMode || toogle)
            {
                didToggledAtPos = ToggleSelectionAtPos(x, y, x, y, true, toogle);
            }

            m_selectMode = m_selectedObjects.Count == 0;

            m_editor.Cursor = GetCursorAtPos(x, y);

            return didToggledAtPos;
        }

        public void MouseUp()
        {
            m_drag.Stop();
            PublishSharedSelection();
            OnSelectEvents?.Invoke(this, m_selectedObjects.ToArray());
        }

        public void MouseMove(int x, int y)
        {
            m_editor.Cursor = GetCursorAtPos(x, y);
            m_selectMode = GetActionAtPos(x, y) == 0;
        }

        public void ClearSelection()
        {
            m_selectedObjects.Clear();
            PublishSharedSelection();
        }

        public void MouseDrag(int x, int y)
        {
            if (m_drag.Active && m_selectMode)
            {

                DoSelection(m_drag.X, x, m_drag.Y, y);

            }
            else if (m_drag.Active)
            {

                //if (_selectedObjects.Count == 1) {

                int vx = EvaluateBlock(x, true);
                int vy = EvaluateBlock(y, false);

                int xDelta = vx - m_drag.LX;
                int yDelta = vy - m_drag.LY;

                if (xDelta != 0 || yDelta != 0)
                {
                    int position = xDelta;
                    int track = 0;
                    if (yDelta != 0)
                    {
                        int trackStep = Math.Max(1, BlockSize.Y);
                        track = yDelta / trackStep;
                        if (track == 0)
                        {
                            track = yDelta > 0 ? 1 : -1;
                        }
                    }
                    OnChangeEventPosition?.Invoke(m_selectedObjects, track, position);
                }
                
                m_drag.LX = EvaluateBlock(x, true);
                m_drag.LY = EvaluateBlock(y, false);
            }
        }

        /// <summary>
        /// Select mode
        /// </summary>
        private bool m_selectMode = false;

        /// <summary>
        /// instance of editor control
        /// </summary>
        private EditorControl m_editor;

        /// <summary>
        /// Instance of PlayerData
        /// </summary>
        private PlayerData m_playerData;

        /// <summary>
        /// Selection Rectangle
        /// </summary>
        private Rectangle m_selectionRectangle = new Rectangle();

        /// <summary>
        /// Drag n Drop element
        /// </summary>
        private Drag m_drag = new Drag();

        /// <summary>
        /// List of selected objects
        /// </summary>
        private List<EventData> m_selectedObjects = new List<EventData>();

        /// <summary>
        /// Global switch restricting box selection to a single special event kind
        /// </summary>
        public static bool BoxSelectionFilterEnabled { get; set; }

        /// <summary>
        /// Special event kind picked while the box selection filter is on (Volume by default)
        /// </summary>
        public static SpecialEventKind BoxSelectionFilterKind { get; set; } = SpecialEventKind.Volume;

        private Brush tbrush = new SolidBrush(Color.FromArgb(62, StudioDesignSystem.PulseCyan));

        private Pen selection_border = new Pen(StudioDesignSystem.PulseCyan, 2f);

        private void RenderSelectedObject(EventData o, Graphics g) { }

        private EventsRenderer m_eventsRenderer;

        private readonly ChartSelectionService m_sharedSelection;

        private void PublishSharedSelection()
        {
            m_sharedSelection.Replace(m_selectedObjects);
        }

        private void SharedSelectionChanged(object sender, EventArgs e)
        {
            if (SameSelection(m_sharedSelection.Items))
            {
                return;
            }

            m_selectedObjects.Clear();
            m_selectedObjects.AddRange(m_sharedSelection.Items);
            m_editor.Repaint();
        }

        private bool SameSelection(IList<EventData> selection)
        {
            if (selection == null || selection.Count != m_selectedObjects.Count)
            {
                return false;
            }
            for (int i = 0; i < selection.Count; i++)
            {
                if (!object.ReferenceEquals(selection[i], m_selectedObjects[i]))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Special event kinds that can restrict box selection to a single kind
        /// </summary>
        internal enum SpecialEventKind
        {
            Volume,
            Tempo,
            Beat,
            VideoStart
        }

        /// <summary>
        /// Return the special kind of an event, or null for regular notes/events
        /// </summary>
        private static SpecialEventKind? GetSpecialEventKind(EventData eventData)
        {
            if (eventData == null)
            {
                return null;
            }

            switch (eventData.EventType)
            {
                case EventType.Volume:
                    return SpecialEventKind.Volume;
                case EventType.Tempo:
                    return SpecialEventKind.Tempo;
                case EventType.Beat:
                    return SpecialEventKind.Beat;
                case EventType.Note:
                    if (eventData.Attribute == (byte)EventAttribute.VideoStart)
                    {
                        return SpecialEventKind.VideoStart;
                    }
                    break;
            }

            return null;
        }

        private bool selectIfInside(EventData it, Rectangle r, SpecialEventKind? selectionFilter)
        {
            if (it == null)
            {
                return false;
            }

            if (selectionFilter.HasValue && GetSpecialEventKind(it) != selectionFilter.Value)
            {
                return false;
            }

            Rectangle eventRectangle = this.m_eventsRenderer.GetEventRectangle(it, (int)it.TrackId * EventsRenderer.VirtualTrackheight);
            eventRectangle.Inflate(HitTolerance, HitTolerance);

            if (r.IntersectsWith(eventRectangle))
            {
                if (m_selectedObjects.Contains(it))
                {
                    m_selectedObjects.Remove(it);
                }
                else
                {
                    m_selectedObjects.Add(it);
                }
                
                return true;
            }
            
            return false;
        }

        /// <summary>
        /// Get
        /// </summary>
        /// <param name="x"></param>
        /// <param name="y"></param>
        /// <returns></returns>
        private int GetActionAtPos(int x, int y)
        {
            foreach (EventData o in m_selectedObjects)
            {
                Rectangle r = new Rectangle(x, y, 0, 0);

                Rectangle eventRectangle = this.m_eventsRenderer.GetEventRectangle(o, (int)o.TrackId * EventsRenderer.VirtualTrackheight);
                eventRectangle.Inflate(HitTolerance, HitTolerance);
                if (r.IntersectsWith(eventRectangle)) {
                    return 1;
                }
            }

            return 0;
        }

        /// <summary>
        /// Return cursor at pos x, y
        /// </summary>
        /// <param name="x"></param>
        /// <param name="y"></param>
        /// <returns></returns>
        private Cursor GetCursorAtPos(int x, int y)
        {
            foreach (EventData o in m_selectedObjects)
            {
                Rectangle r = new Rectangle(x, y, 0, 0);

                Rectangle eventRectangle = this.m_eventsRenderer.GetEventRectangle(o, (int)o.TrackId * EventsRenderer.VirtualTrackheight);
                eventRectangle.Inflate(HitTolerance, HitTolerance);
                

                if (r.IntersectsWith(eventRectangle))
                {
                    return Cursors.SizeAll;
                }
            }

            return Cursors.Default;
        }
        
        /// <summary>
        /// Do selection from position x1, x2, y1, y2
        /// </summary>
        /// <param name="x1"></param>
        /// <param name="x2"></param>
        /// <param name="y1"></param>
        /// <param name="y2"></param>
        private void DoSelection(int x1, int x2, int y1, int y2)
        {
            SpecialEventKind? filter = BoxSelectionFilterEnabled ? BoxSelectionFilterKind : (SpecialEventKind?)null;
            ToggleSelectionAtPos(x1, y1, x2, y2, false, false, filter);
        }
    }
}
