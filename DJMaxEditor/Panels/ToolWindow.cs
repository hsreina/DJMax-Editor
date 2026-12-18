using System.Windows.Forms;
using WeifenLuo.WinFormsUI.Docking;

namespace DJMaxEditor 
{
    public partial class ToolWindow : DockContent 
    {
        public ToolWindow() {
            InitializeComponent();
        }

        private void ToolWindow_FormClosing(object sender, FormClosingEventArgs e) 
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                this.Hide();
                e.Cancel = true; // hide tool window instead of destroying it when closed by user
            }
        }
    }
}