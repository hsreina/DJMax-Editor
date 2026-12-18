using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using DJMaxEditor.UI;

namespace DJMaxEditor.Tests
{
    internal static partial class Program
    {
        private static void RunStudioThemeTests()
        {
            Test("StudioTheme_PaletteKeepsTimingAndSelectionDistinct", () =>
            {
                AssertTrue(StudioTheme.TimingCyan == Color.FromArgb(0x36, 0xD5, 0xFF),
                    "timing cyan changed");
                AssertTrue(StudioTheme.SelectionViolet == Color.FromArgb(0xA7, 0x7B, 0xFF),
                    "selection violet changed");
                AssertTrue(StudioTheme.TimingCyan != StudioTheme.SelectionViolet,
                    "timing and selection signals must remain distinguishable");
            });

            Test("StudioTheme_DockSkinHasDarkActiveAndInactiveTabs", () =>
            {
                var skin = StudioTheme.CreateDockSkin();
                var documents = skin.DockPaneStripSkin.DocumentGradient;
                AssertTrue(documents.ActiveTabGradient.StartColor == StudioTheme.RaisedSlate,
                    "active document tab is not raised");
                AssertTrue(documents.ActiveTabGradient.TextColor == StudioTheme.PrimaryText,
                    "active document text is not primary");
                AssertTrue(documents.InactiveTabGradient.StartColor == StudioTheme.PanelGraphite,
                    "inactive document tab is not graphite");
                AssertTrue(skin.DockPaneStripSkin.ToolWindowGradient.ActiveCaptionGradient.TextColor ==
                    StudioTheme.TimingCyan, "active tool caption lost its timing accent");
            });

            Test("StudioTheme_DataGridRemovesWhitePanelDefaults", () =>
            {
                using (var grid = new DataGridView())
                {
                    StudioTheme.ApplyDataGrid(grid);
                    AssertTrue(grid.BackgroundColor == StudioTheme.ConsoleBlack,
                        "data-grid background is not dark");
                    AssertTrue(grid.DefaultCellStyle.BackColor == StudioTheme.PanelGraphite,
                        "data-grid cells are not graphite");
                    AssertTrue(grid.DefaultCellStyle.SelectionBackColor == StudioTheme.DeepSelection,
                        "data-grid selection is not the studio selection color");
                }
            });

            Test("StudioTheme_TransportIconsAreCompactAndTransparent", () =>
            {
                using (var play = StudioTheme.CreatePlayIcon(StudioTheme.TimingCyan))
                using (var pause = StudioTheme.CreatePauseIcon(StudioTheme.TimingCyan))
                using (var stop = StudioTheme.CreateStopIcon(StudioTheme.MutedText))
                {
                    AssertTrue(play.Size == new Size(18, 18), "play icon size changed");
                    AssertTrue(pause.Size == new Size(18, 18), "pause icon size changed");
                    AssertTrue(stop.Size == new Size(18, 18), "stop icon size changed");
                    AssertTrue(play.GetPixel(0, 0).A == 0, "play icon corner is not transparent");
                }
            });

            Test("StudioShell_RetainsEveryFamiliarEventTheme", () =>
            {
                using (var editor = new EditorControl())
                {
                    string[] names = editor.EventsThemeList.Select(theme => theme.GetName()).ToArray();
                    AssertTrue(names.Contains("Default"), "Default event theme is missing");
                    AssertTrue(names.Contains("Technika"), "Technika event theme is missing");
                    AssertTrue(names.Contains("Trilogy"), "Trilogy event theme is missing");
                    AssertTrue(names.Contains("Cyclon"), "Cyclon event theme is missing");
                }
            });

            Test("Timelines_UseTheSharedStudioSemanticPalette", () =>
            {
                AssertTrue(StudioDesignSystem.Silver == Color.FromArgb(0xC6, 0xD4, 0xE6),
                    "Silver design token changed");
                AssertTrue(StudioDesignSystem.WithAlpha(StudioDesignSystem.PulseCyan, 128).A == 128,
                    "WithAlpha helper did not apply requested alpha");
                AssertTrue(ColorScheme.evenTrackColor == StudioDesignSystem.Void &&
                    ColorScheme.oddTrackColor == StudioDesignSystem.Deck,
                    "Horizontal editor rows are outside the shared design system");

                using (var editor = new EditorControl())
                {
                    var canvas = (Control)typeof(EditorControl)
                        .GetField("DrawingArea", BindingFlags.Instance | BindingFlags.NonPublic)
                        .GetValue(editor);
                    AssertTrue(canvas.BackColor == StudioDesignSystem.Void,
                        "Horizontal editor canvas is outside the shared design system");
                }

                using (var bar = new StudioScrollBar { Minimum = 0, Maximum = 100, LargeChange = 20 })
                {
                    bar.Value = 250;
                    AssertTrue(bar.Value <= bar.Maximum, "StudioScrollBar did not clamp overflow value");
                    bar.Value = -10;
                    AssertTrue(bar.Value == 0, "StudioScrollBar did not clamp negative value");
                }
            });
        }
    }
}
