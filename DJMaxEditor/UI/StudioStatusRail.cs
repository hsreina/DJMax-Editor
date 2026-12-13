using System.Drawing;
using System.Windows.Forms;

namespace DJMaxEditor.UI
{
    public sealed class StudioStatusRail : Control
    {
        private string _leftText = "READY";
        private string _centerText = "SNAP 1/8";
        private string _rightText = "NO DOCUMENT";
        private string _performanceText = "idle";
        private readonly Font _perfFont;

        public StudioStatusRail()
        {
            BackColor = StudioDesignSystem.Void;
            Dock = DockStyle.Bottom;
            DoubleBuffered = true;
            Font = StudioDesignSystem.BodyFont(8.5f);
            _perfFont = StudioDesignSystem.UtilityFont(8.25f);
            ForeColor = StudioDesignSystem.Muted;
            Height = 28;
            MinimumSize = new Size(0, 28);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _perfFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        public void SetStatus(string left, string center, string right)
        {
            _leftText = string.IsNullOrWhiteSpace(left) ? "READY" : left;
            _centerText = string.IsNullOrWhiteSpace(center) ? "SNAP --" : center;
            _rightText = string.IsNullOrWhiteSpace(right) ? "NO DOCUMENT" : right;
            Invalidate();
        }

        /// <summary>
        /// The playback pump readout ("16.7 ms  60 fps"), shown in the rightmost slot
        /// while the timeline plays. Empty clears the slot; while playback is idle the
        /// last reading stays, matching the reference project's perf bar.
        /// </summary>
        public void SetPerformance(string performance)
        {
            _performanceText = performance ?? string.Empty;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Rectangle bounds = ClientRectangle;

            using (var line = new Pen(StudioDesignSystem.PulseCyan))
            using (var beat = new Pen(StudioDesignSystem.BeatViolet))
            {
                e.Graphics.DrawLine(line, 0, 0, bounds.Width, 0);
                int pulseWidth = System.Math.Min(bounds.Width / 5, 280);
                e.Graphics.DrawLine(beat, 0, 1, pulseWidth, 1);

                const TextFormatFlags baseFlags = TextFormatFlags.VerticalCenter
                    | TextFormatFlags.SingleLine
                    | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPrefix
                    | TextFormatFlags.NoPadding;

                TextRenderer.DrawText(
                    e.Graphics,
                    _leftText,
                    Font,
                    new Rectangle(12, 3, (int)(bounds.Width * 0.4f), bounds.Height - 3),
                    StudioDesignSystem.Frost,
                    baseFlags | TextFormatFlags.Left);

                TextRenderer.DrawText(
                    e.Graphics,
                    _centerText,
                    Font,
                    new Rectangle((int)(bounds.Width * 0.38f), 3, (int)(bounds.Width * 0.24f), bounds.Height - 3),
                    ForeColor,
                    baseFlags | TextFormatFlags.HorizontalCenter);

                bool hasPerformance = _performanceText.Length > 0;
                int perfSlotWidth = hasPerformance
                    ? (int)System.Math.Min(System.Math.Max(bounds.Width * 0.14f, 110f), 170f)
                    : 0;
                int rightLeft = hasPerformance ? (int)(bounds.Width * 0.54f) : (int)(bounds.Width * 0.56f);
                int rightLimit = hasPerformance ? (bounds.Width - perfSlotWidth - 12) : (bounds.Width - 12);
                int rightWidth = System.Math.Max(0, rightLimit - rightLeft);
                if (rightWidth > 0)
                {
                    TextRenderer.DrawText(
                        e.Graphics,
                        _rightText,
                        Font,
                        new Rectangle(rightLeft, 3, rightWidth, bounds.Height - 3),
                        ForeColor,
                        baseFlags | TextFormatFlags.Right);
                }

                if (hasPerformance && perfSlotWidth > 12)
                {
                    TextRenderer.DrawText(
                        e.Graphics,
                        _performanceText,
                        _perfFont,
                        new Rectangle(bounds.Width - perfSlotWidth, 3, perfSlotWidth - 12, bounds.Height - 3),
                        StudioDesignSystem.PulseCyan,
                        baseFlags | TextFormatFlags.Right);
                }
            }
        }
    }
}
