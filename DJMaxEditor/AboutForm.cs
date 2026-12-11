using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Reflection;
using System.Deployment.Application;
using System.Diagnostics;

namespace DJMaxEditor {
    public partial class AboutForm : Form {
        public AboutForm() {
            InitializeComponent();

            Assembly assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            Version version = assembly?.GetName()?.Version ?? new Version(1, 0, 0, 0);

            var buildDateTime = new DateTime(2000, 1, 1).Add(new TimeSpan(
                TimeSpan.TicksPerDay * Math.Max(0, version.Build) +
                TimeSpan.TicksPerSecond * 2L * Math.Max(0, version.Revision)));

            label1.Text = "DJMax Editor - build " + buildDateTime.ToString();
        }

        private void button1_Click(object sender, EventArgs e) {
            this.Close();
        }

        private void button1_KeyPress(object sender, KeyPressEventArgs e)
        {
            if (e.KeyChar == 27) 
            {
                this.Close();
            }
        }

        private void linkLabel1_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(@"https://github.com/hsreina/DJMax-editor")
                {
                    UseShellExecute = true
                }))
                {
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
