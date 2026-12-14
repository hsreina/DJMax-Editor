using System;
using System.Windows.Forms;
using DJMaxEditor.Editor;
using DJMaxEditor.UI;

namespace DJMaxEditor
{
    public partial class PropertiesForm : ToolWindow
    {
        private EditorDocumentContext _document;
        private readonly Label _advancedHeader;

        private const float PropertyFontSize = 8.5f;

        public PropertiesForm()
        {
            InitializeComponent();
            propertyGrid1.Visible = true;
            propertyGrid1.Dock = DockStyle.Fill;
            propertyGrid1.BackColor = StudioDesignSystem.Deck;
            propertyGrid1.CategoryForeColor = StudioDesignSystem.PulseCyan;
            propertyGrid1.CommandsBackColor = StudioDesignSystem.Deck;
            propertyGrid1.CommandsForeColor = StudioDesignSystem.Frost;
            propertyGrid1.HelpBackColor = StudioDesignSystem.Deck;
            propertyGrid1.HelpForeColor = StudioDesignSystem.Muted;
            propertyGrid1.LineColor = StudioDesignSystem.Border;
            propertyGrid1.ViewBackColor = StudioDesignSystem.Void;
            propertyGrid1.ViewForeColor = StudioDesignSystem.Frost;

            _advancedHeader = new Label
            {
                AutoEllipsis = true,
                BackColor = StudioDesignSystem.Deck,
                Dock = DockStyle.Top,
                Font = StudioDesignSystem.BodyFont(PropertyFontSize, System.Drawing.FontStyle.Bold),
                ForeColor = StudioDesignSystem.BeatViolet,
                Height = 26,
                Padding = new Padding(10, 7, 0, 0)
            };

            Controls.Add(_advancedHeader);
            StudioLocale.LanguageChanged += OnLanguageChanged;
            ApplyLocale();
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
            TabText = StudioLocale.T("Inspector", "属性面板");
            Text = TabText;
            _advancedHeader.Text = StudioLocale.T(
                "ADVANCED  //  FORMAT-SPECIFIC PROPERTIES",
                "高级属性  //  谱面格式字段");
        }

        public object PropertyObject
        {
            get { return propertyGrid1.SelectedObject; }
            set { propertyGrid1.SelectedObject = value; }
        }

        public void Bind(EditorDocumentContext document)
        {
            if (_document != null)
            {
                _document.Selection.SelectionChanged -= SelectionChanged;
                _document.UndoManager.OnUndoRedo -= DocumentUndoRedo;
            }
            _document = document;
            if (_document != null)
            {
                _document.Selection.SelectionChanged += SelectionChanged;
                _document.UndoManager.OnUndoRedo += DocumentUndoRedo;
            }
            ShowSelection();
        }

        private void SelectionChanged(object sender, EventArgs e)
        {
            ShowSelection();
        }

        private void DocumentUndoRedo(object sender, UndoManager.Action action)
        {
            ShowSelection();
        }

        private void ShowSelection()
        {
            propertyGrid1.Refresh();
        }
    }
}
