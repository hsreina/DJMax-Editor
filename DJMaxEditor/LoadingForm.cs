using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using DJMaxEditor.UI;

namespace DJMaxEditor {
    public partial class LoadingForm : Form {

        public LoadingForm() {
            InitializeComponent();
            label1.Text = StudioLocale.T("Loading pattern...", "正在加载谱面...");
            StudioTheme.ApplyToForm(this);
        }


        public string DisplayedMessage {

            set {
                label1.Text = value;
            }

            get {
                return label1.Text;
            }
        }

    }
}
