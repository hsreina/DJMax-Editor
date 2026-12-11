using System;
using System.Windows.Forms;

namespace DJMaxEditor.Controls.Editor
{
    /// <summary>
    /// Paint surface for the legacy editor timeline. EditorControl rasterizes into its own
    /// 32bpp PArgb DIB backbuffer and presents complete frames with a single BitBlt, so we
    /// avoid WS_EX_COMPOSITED and WinForms OptimizedDoubleBuffer extra copies and DDB stalls.
    /// </summary>
    public partial class EditorRenderControl : Control
    {
        public EditorRenderControl()
        {
            InitializeComponent();
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.Opaque |
                ControlStyles.ResizeRedraw,
                true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            // Backbuffer covers the entire client rectangle; skip redundant background erase.
        }
    }
}
