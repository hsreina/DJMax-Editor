namespace DJMaxEditor {
    sealed partial class EditorControl {
        private System.ComponentModel.IContainer components = null;

        protected override void Dispose(bool disposing) {
            if (disposing) {
                DisposeOwnedResources();
                if (components != null) {
                    components.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        #region Component Designer generated code

        private void InitializeComponent() {
            this.tableLayoutPanel1 = new System.Windows.Forms.TableLayoutPanel();
            this.hScrollBar = new DJMaxEditor.UI.StudioScrollBar();
            this.vScrollBar = new DJMaxEditor.UI.StudioScrollBar();
            this.DrawingArea = new DJMaxEditor.Controls.Editor.EditorRenderControl();
            this.tableLayoutPanel1.SuspendLayout();
            this.SuspendLayout();
            // 
            // tableLayoutPanel1 (3x3: [Corner|Ruler|TopRight], [TrackHeader|DrawingArea|VScroll], [BottomLeft|HScroll|BottomRight])
            // 
            this.tableLayoutPanel1.BackColor = DJMaxEditor.UI.StudioDesignSystem.Void;
            this.tableLayoutPanel1.ColumnCount = 3;
            this.tableLayoutPanel1.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, TrackHeaderWidth));
            this.tableLayoutPanel1.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            this.tableLayoutPanel1.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, ScrollBarThickness));
            this.tableLayoutPanel1.RowCount = 3;
            this.tableLayoutPanel1.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, RulerHeight));
            this.tableLayoutPanel1.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
            this.tableLayoutPanel1.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, ScrollBarThickness));
            this.tableLayoutPanel1.Controls.Add(this.hScrollBar, 1, 2);
            this.tableLayoutPanel1.Controls.Add(this.vScrollBar, 2, 1);
            this.tableLayoutPanel1.Controls.Add(this.DrawingArea, 1, 1);
            this.tableLayoutPanel1.Dock = System.Windows.Forms.DockStyle.Fill;
            this.tableLayoutPanel1.Location = new System.Drawing.Point(0, 0);
            this.tableLayoutPanel1.Margin = new System.Windows.Forms.Padding(0);
            this.tableLayoutPanel1.Name = "tableLayoutPanel1";
            this.tableLayoutPanel1.Size = new System.Drawing.Size(560, 420);
            this.tableLayoutPanel1.TabIndex = 1;
            this.tableLayoutPanel1.Paint += new System.Windows.Forms.PaintEventHandler(this.tableLayoutPanel1_Paint);
            // 
            // hScrollBar
            // 
            this.hScrollBar.Dock = System.Windows.Forms.DockStyle.Fill;
            this.hScrollBar.Margin = new System.Windows.Forms.Padding(0);
            this.hScrollBar.Orientation = System.Windows.Forms.Orientation.Horizontal;
            this.hScrollBar.LargeChange = 16;
            this.hScrollBar.Maximum = 12000;
            this.hScrollBar.Name = "hScrollBar";
            this.hScrollBar.SmallChange = 16;
            this.hScrollBar.TabIndex = 2;
            this.hScrollBar.ValueChanged += new System.EventHandler(this.hScrollBar_ValueChanged);
            // 
            // vScrollBar
            // 
            this.vScrollBar.Dock = System.Windows.Forms.DockStyle.Fill;
            this.vScrollBar.Margin = new System.Windows.Forms.Padding(0);
            this.vScrollBar.Orientation = System.Windows.Forms.Orientation.Vertical;
            this.vScrollBar.LargeChange = 16;
            this.vScrollBar.Maximum = 2000;
            this.vScrollBar.Name = "vScrollBar";
            this.vScrollBar.SmallChange = 16;
            this.vScrollBar.TabIndex = 3;
            this.vScrollBar.ValueChanged += new System.EventHandler(this.vScrollBar_ValueChanged);
            // 
            // DrawingArea
            // 
            this.DrawingArea.BackColor = DJMaxEditor.UI.StudioDesignSystem.Void;
            this.DrawingArea.Dock = System.Windows.Forms.DockStyle.Fill;
            this.DrawingArea.Location = new System.Drawing.Point(0, 0);
            this.DrawingArea.Margin = new System.Windows.Forms.Padding(0);
            this.DrawingArea.Name = "DrawingArea";
            this.DrawingArea.TabIndex = 1;
            this.DrawingArea.TabStop = false;
            this.DrawingArea.SizeChanged += new System.EventHandler(this.DrawingArea_SizeChanged);
            this.DrawingArea.Paint += new System.Windows.Forms.PaintEventHandler(this.DrawingArea_Paint);
            this.DrawingArea.DoubleClick += new System.EventHandler(this.DrawingArea_DoubleClick);
            this.DrawingArea.MouseDown += new System.Windows.Forms.MouseEventHandler(this.DrawingArea_MouseDown);
            this.DrawingArea.MouseMove += new System.Windows.Forms.MouseEventHandler(this.DrawingArea_MouseMove);
            this.DrawingArea.MouseUp += new System.Windows.Forms.MouseEventHandler(this.DrawingArea_MouseUp);
            this.DrawingArea.Resize += new System.EventHandler(this.DrawingArea_Resize);
            // 
            // EditorControl
            // 
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.None;
            this.BackColor = DJMaxEditor.UI.StudioDesignSystem.Void;
            this.Controls.Add(this.tableLayoutPanel1);
            this.Margin = new System.Windows.Forms.Padding(0);
            this.Name = "EditorControl";
            this.Size = new System.Drawing.Size(560, 420);
            this.SizeChanged += new System.EventHandler(this.EditorControl_SizeChanged);
            this.KeyPress += new System.Windows.Forms.KeyPressEventHandler(this.EditorControl_KeyPress);
            this.tableLayoutPanel1.ResumeLayout(false);
            this.ResumeLayout(false);
        }

        #endregion

        private System.Windows.Forms.TableLayoutPanel tableLayoutPanel1;
        private DJMaxEditor.UI.StudioScrollBar hScrollBar;
        private DJMaxEditor.UI.StudioScrollBar vScrollBar;
        private DJMaxEditor.Controls.Editor.EditorRenderControl DrawingArea;
    }
}
