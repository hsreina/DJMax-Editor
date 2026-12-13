using System;
using System.Windows.Forms;
using DJMaxEditor.UI;

namespace DJMaxEditor 
{
    public partial class DebugOutput : ToolWindow 
    {
        private int _warningCount;

        public void Log(string message) 
        {
            DebugConsole.AppendText(message + "\n");
            DebugConsole.ScrollToCaret();
        }

        public void ReportWarnings(int count)
        {
            _warningCount = Math.Max(0, count);
            ApplyLocale();
        }

        public void ClearWarnings()
        {
            if (_warningCount == 0) return;
            _warningCount = 0;
            ApplyLocale();
        }

        public DebugOutput() 
        {
            InitializeComponent();
            DebugConsole.ContextMenuStrip = ConsoleMenu;
            StudioLocale.LanguageChanged += OnLanguageChanged;
            ApplyLocale();
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            ClearWarnings();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StudioLocale.LanguageChanged -= OnLanguageChanged;
            base.OnFormClosed(e);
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
            string baseTitle = StudioLocale.T("Output", "输出日志");
            TabText = _warningCount > 0 ? baseTitle + " (!" + _warningCount + ")" : baseTitle;
            Text = baseTitle;
            if (copyToolStripMenuItem != null)
            {
                copyToolStripMenuItem.Text = StudioLocale.T("Copy", "复制");
            }
        }

        private void copyToolStripMenuItem_Click(object sender, EventArgs e) 
        {
            string selected = DebugConsole.SelectedText;
            if (string.IsNullOrEmpty(selected))
            {
                return;
            }
            try
            {
                Clipboard.SetText(selected);
            }
            catch (Exception)
            {
            }
        }
    }
}
