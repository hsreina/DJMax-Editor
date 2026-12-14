using System;
using System.Windows.Forms;
using DJMaxEditor.UI;

namespace DJMaxEditor 
{
    public partial class DebugOutput : ToolWindow 
    {
        private int _warningCount;

        private const int MaxLogChars = 65536;
        private const int TrimTargetChars = 32768;

        public void Log(string message) 
        {
            if (IsDisposed || DebugConsole == null || DebugConsole.IsDisposed)
            {
                return;
            }
            string text = (message ?? string.Empty) + "\n";
            if (DebugConsole.TextLength + text.Length > MaxLogChars)
            {
                int removeLen = Math.Max(text.Length, DebugConsole.TextLength - TrimTargetChars);
                if (removeLen > 0 && removeLen < DebugConsole.TextLength)
                {
                    int newlineIdx = DebugConsole.Text.IndexOf('\n', removeLen);
                    if (newlineIdx >= 0 && newlineIdx + 1 < DebugConsole.TextLength)
                    {
                        removeLen = newlineIdx + 1;
                    }
                    DebugConsole.Select(0, removeLen);
                    DebugConsole.ReadOnly = false;
                    DebugConsole.SelectedText = string.Empty;
                    DebugConsole.ReadOnly = true;
                }
                else
                {
                    DebugConsole.Clear();
                }
            }
            DebugConsole.AppendText(text);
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
