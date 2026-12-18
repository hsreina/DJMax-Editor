using System.Windows.Forms;
using DJMaxEditor.UI;

namespace DJMaxEditor.Files.bytes
{
    public partial class OpenSettingsDialog : Form
    {
        public OpenSettingsDialog()
        {
            InitializeComponent();
            Text = StudioLocale.T("Open Settings", "打开设置");
            checkBox1.Text = StudioLocale.T("Rename .wav to .ogg", "将音频引用 .wav 重命名为 .ogg");
            button2.Text = StudioLocale.T("OK", "确定");
            button1.Text = StudioLocale.T("Cancel", "取消");
            StudioTheme.ApplyToForm(this);
        }

        public bool RenameInst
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
