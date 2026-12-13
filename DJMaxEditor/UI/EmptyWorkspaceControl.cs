using System;
using System.Drawing;
using System.Windows.Forms;

namespace DJMaxEditor.UI
{
    public sealed class EmptyWorkspaceControl : UserControl
    {
        private readonly Label _eyebrow;
        private readonly Label _title;
        private readonly Label _detail;
        private readonly Button _openButton;
        private readonly Button _importButton;
        private readonly Label _safety;

        public EmptyWorkspaceControl()
        {
            BackColor = StudioDesignSystem.Void;
            Dock = DockStyle.Fill;

            var card = new Panel
            {
                Anchor = AnchorStyles.None,
                BackColor = StudioDesignSystem.Deck,
                Size = new Size(560, 260)
            };
            card.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var border = new Pen(StudioDesignSystem.Border))
                using (var pulse = new Pen(StudioDesignSystem.PulseCyan, 2f))
                {
                    e.Graphics.DrawRectangle(border, 0, 0, card.Width - 1, card.Height - 1);
                    e.Graphics.DrawLine(pulse, 0, 0, card.Width, 0);
                }
            };

            _eyebrow = CreateLabel(
                string.Empty,
                new Point(38, 32),
                new Size(480, 24),
                StudioDesignSystem.PulseCyan,
                StudioDesignSystem.BodyFont(8.5f, FontStyle.Bold));
            _title = CreateLabel(
                string.Empty,
                new Point(38, 64),
                new Size(480, 42),
                StudioDesignSystem.Frost,
                StudioDesignSystem.DisplayFont(18f));
            _detail = CreateLabel(
                string.Empty,
                new Point(38, 112),
                new Size(474, 42),
                StudioDesignSystem.Muted,
                StudioDesignSystem.BodyFont(9f));

            _openButton = StudioDesignSystem.CreateDeckButton(string.Empty);
            _openButton.Location = new Point(38, 178);
            _openButton.Size = new Size(210, 38);
            _openButton.FlatAppearance.BorderColor = StudioDesignSystem.PulseCyan;
            _openButton.ForeColor = StudioDesignSystem.PulseCyan;
            _openButton.Click += delegate { if (OpenRequested != null) OpenRequested(this, EventArgs.Empty); };

            _importButton = StudioDesignSystem.CreateDeckButton(string.Empty);
            _importButton.Location = new Point(258, 178);
            _importButton.Size = new Size(130, 38);
            _importButton.Click += delegate { if (OpenRequested != null) OpenRequested(this, EventArgs.Empty); };

            _safety = CreateLabel(
                string.Empty,
                new Point(38, 226),
                new Size(474, 22),
                StudioDesignSystem.SignalAmber,
                StudioDesignSystem.BodyFont(8.25f));

            card.Controls.Add(_eyebrow);
            card.Controls.Add(_title);
            card.Controls.Add(_detail);
            card.Controls.Add(_openButton);
            card.Controls.Add(_importButton);
            card.Controls.Add(_safety);
            Controls.Add(card);

            Resize += delegate
            {
                card.Left = Math.Max(16, (ClientSize.Width - card.Width) / 2);
                card.Top = Math.Max(16, (ClientSize.Height - card.Height) / 2);
            };

            StudioLocale.LanguageChanged += OnLanguageChanged;
            ApplyLocale();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StudioLocale.LanguageChanged -= OnLanguageChanged;
            }
            base.Dispose(disposing);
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
            _eyebrow.Text = StudioLocale.T("DJMAX  //  AUTHORING WORKSPACE", "DJMAX  //  谱面创作工作区");
            _title.Text = StudioLocale.T("Turn a chart into a session.", "打开谱面，开始创作与预览。");
            _detail.Text = StudioLocale.T(
                "Open PT, Respect V, EZ2ON (.ez/.ezi), Technika, XML, BMS, BME, BML, or PMS. Detection and safety rules stay active.",
                "支持 PT、Respect V、EZ2ON (.ez/.ezi)、Technika、XML、BMS/BME/BML/PMS 格式，自动识别并启用安全校验。");
            _openButton.Text = StudioLocale.T("OPEN CHART   Ctrl+O", "打开谱面   Ctrl+O");
            _importButton.Text = StudioLocale.T("IMPORT BMS", "导入 BMS");
            _safety.Text = StudioLocale.T(
                "OFFLINE • CAPABILITY-AWARE • NON-DESTRUCTIVE",
                "离线运行 • 自动格式识别 • 非破坏性安全编辑");
        }

        public event EventHandler OpenRequested;

        private static Label CreateLabel(
            string text,
            Point location,
            Size size,
            Color color,
            Font font)
        {
            return new Label
            {
                AutoEllipsis = true,
                BackColor = StudioDesignSystem.Deck,
                Font = font,
                ForeColor = color,
                Location = location,
                Size = size,
                Text = text
            };
        }
    }
}
