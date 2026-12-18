using System;
using System.Windows.Forms;
using DJMaxEditor.Controls.Editor.Renderers;

namespace DJMaxEditor.Editor
{
    public sealed class LegacyEditorSurfaceAdapter : IEditorSurface
    {
        private readonly EditorControl _editor;
        private EditorDocumentContext _document;

        public LegacyEditorSurfaceAdapter(EditorControl editor)
        {
            if (editor == null) throw new ArgumentNullException("editor");
            _editor = editor;
        }

        public Control View
        {
            get { return _editor; }
        }

        public bool SupportsEditing
        {
            get { return true; }
        }

        public int PlayheadVirtualTick
        {
            get
            {
                return _document == null ? 0 : _document.Model.VirtualCurrentTick;
            }
            set
            {
                if (_document != null)
                {
                    _document.Model.CurrentTick = value / DJMax.EventData.VirtualTickSize;
                    _editor.SetPlayheadPosition(value);
                }
            }
        }

        public double PlayheadPositionVirtualTick
        {
            get { return _editor.PlayheadPositionVirtualTick; }
            set { _editor.SetPlayheadPosition(value); }
        }

        public void Bind(EditorDocumentContext document)
        {
            if (document == null) throw new ArgumentNullException("document");
            bool alreadyBound = object.ReferenceEquals(_document, document);
            _document = document;
            if (!alreadyBound)
            {
                _editor.Bind(document);
            }
            else
            {
                _editor.Redraw();
            }
        }

        public void InvalidateView()
        {
            _editor.Redraw();
        }

        public void RevealPosition(int virtualTick, int trackIndex)
        {
            const int leftMargin = 150;
            var pos = virtualTick > leftMargin ? virtualTick - leftMargin : virtualTick;
            float zoom = _editor.GetZoom();
            _editor.UpdateScrollbars();
            _editor.ScrollToTrack((int)(pos * zoom), trackIndex);
            _editor.UpdateScrollbars();
            _editor.Redraw();
        }

        public bool TrySetTimeZoom(float zoom)
        {
            if (zoom < EditorControl.MinZoom || zoom > EditorControl.MaxZoom)
            {
                return false;
            }
            _editor.SetZoom(zoom);
            return true;
        }

        public EditorViewState CaptureViewState()
        {
            return new EditorViewState
            {
                PixelsPerTick = _editor.GetZoom(),
                PlayheadVirtualTick = PlayheadVirtualTick
            };
        }

        public void RestoreViewState(EditorViewState state)
        {
            if (state == null) return;
            // Horizontal (default 0.50) and Vertical (default 0.22) use independent
            // zoom scales; preserve each surface's own zoom across surface switches
            // (matching VerticalChartSurface.RestoreViewState).
            PlayheadVirtualTick = state.PlayheadVirtualTick;
            _editor.Redraw();
        }
    }
}
