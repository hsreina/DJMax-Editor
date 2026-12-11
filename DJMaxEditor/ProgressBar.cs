using System;
using DJMaxEditor.Controls.Editor;
using System.Drawing;

namespace DJMaxEditor 
{
    internal class ProgressBar : IDisposable
    {
        /// <summary>
        /// Current position, in virtual ticks at sub-tick precision: the playhead line is
        /// drawn from this, and whole-tick steps would stutter at low tempos.
        /// </summary>
        public double Position { get; set; }

        /// <summary>
        /// The width
        /// </summary>
        public int Width { get; set; }

        public ProgressBar()
        {
            m_brush1 = new SolidBrush(Color.FromArgb(255, 255, 38, 38));
            Position = 0;
            Width = 3;
        }

        /// <summary>
        /// Render the Progressbar in Graphics/viewablePixels
        /// </summary>
        /// <param name="g"></param>
        /// <param name="viewablePixels"></param>
        public void Render(GraphicsWrapper g, Rectangle viewablePixels)
        {
            if (m_brush1 == null)
            {
                return;
            }
            g.FillRectangle(m_brush1, new RectangleF(
                (float)(Position - (Width / 2.0)),
                viewablePixels.Y,
                Width,
                viewablePixels.Height));
        }

        public void Dispose()
        {
            if (m_brush1 != null)
            {
                m_brush1.Dispose();
                m_brush1 = null;
            }
        }

        /// <summary>
        /// The brush to track the ProgressBar
        /// </summary>
        private Brush m_brush1;
    }
}
