using System.Windows.Forms;
using DJMaxEditor.UI;

namespace DJMaxEditor.Files.pt
{
    public partial class SaveSettingsDialog : Form
    {
        public bool EncryptFile
        {
            get
            {
                return checkBox1.Checked;
            }
            set
            {
                checkBox1.Checked = value;
            }
        }

        public SaveSettingsDialog()
        {
            InitializeComponent();
            Text = StudioLocale.T("Save Settings", "保存设置");
            checkBox1.Text = StudioLocale.T("Encrypt pattern (online)", "加密谱面（在线格式）");
            button2.Text = StudioLocale.T("OK", "确定");
            button1.Text = StudioLocale.T("Cancel", "取消");
            StudioTheme.ApplyToForm(this);
        }

        private void button2_Click(object sender, System.EventArgs e)
        {
            CloseWithResult(DialogResult.OK);
        }

        private void button1_Click(object sender, System.EventArgs e)
        {
            CloseWithResult(DialogResult.Cancel);
        }

        private void CloseWithResult(DialogResult dialogResult)
        {
            DialogResult = dialogResult;
            Close();
        }
    }
}
