using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.Controls.Editor.Renderers.Events;
using DJMaxEditor.DJMax;
using DJMaxEditor.Files.FormatDetection;
using DJMaxEditor.Preview;
using DJMaxEditor.UI;

namespace DJMaxEditor.Tests
{
    internal static partial class Program
    {
        private static void RunStudioRedesignTests()
        {
            Test("TrackAudioMixer_MuteSoloPrecedenceAndClearAll", () =>
            {
                var mixer = new TrackAudioMixer();
                int changeEvents = 0;
                mixer.Changed += (s, e) => changeEvents++;

                // Initially all tracks are audible
                AssertTrue(mixer.IsAudible(0) && mixer.IsAudible(1) && mixer.IsAudible(2),
                    "fresh mixer should make all tracks audible");
                AssertTrue(mixer.MutedCount == 0 && mixer.SoloedCount == 0,
                    "fresh mixer counts should be zero");

                // Mute track 1 only
                mixer.ToggleMute(1);
                AssertTrue(mixer.IsMuted(1) && !mixer.IsAudible(1), "muted track must not be audible");
                AssertTrue(mixer.IsAudible(0) && mixer.IsAudible(2), "unmuted tracks must stay audible");
                AssertTrue(mixer.MutedCount == 1 && mixer.SoloedCount == 0, "mute count mismatch");
                AssertTrue(changeEvents == 1, "ToggleMute must raise Changed");

                // Solo track 2 while track 1 is muted -> only track 2 is audible
                mixer.ToggleSolo(2);
                AssertTrue(mixer.IsSoloed(2) && mixer.IsAudible(2), "soloed track must be audible");
                AssertTrue(!mixer.IsAudible(0) && !mixer.IsAudible(1), "non-soloed tracks must be silenced when solo active");
                AssertTrue(mixer.SoloedCount == 1 && mixer.MutedCount == 1, "solo/mute counts mismatch");

                // ClearMutes clears muted track 1 while keeping track 2 soloed
                mixer.ClearMutes();
                AssertTrue(mixer.MutedCount == 0 && mixer.SoloedCount == 1, "ClearMutes should only clear mutes");
                AssertTrue(mixer.IsAudible(2) && !mixer.IsAudible(0), "solo state should persist after ClearMutes");

                // DAW mutual exclusion: muting a soloed track un-solos it and mutes it
                mixer.ToggleMute(2);
                AssertTrue(mixer.IsMuted(2) && !mixer.IsSoloed(2) && !mixer.IsAudible(2),
                    "muting a soloed track should switch it from solo to mute");
                AssertTrue(mixer.IsAudible(0) && mixer.IsAudible(1),
                    "once last solo is cleared, other unmuted tracks should become audible again");

                // DAW mutual exclusion: soloing a muted track un-mutes it and solos it
                mixer.ToggleSolo(2);
                AssertTrue(mixer.IsSoloed(2) && !mixer.IsMuted(2) && mixer.IsAudible(2),
                    "soloing a muted track should switch it from mute to solo");

                // ClearSolos restores everything
                mixer.ClearSolos();
                AssertTrue(mixer.SoloedCount == 0 && mixer.IsAudible(0) && mixer.IsAudible(1) && mixer.IsAudible(2),
                    "ClearSolos should restore all tracks");

                // ClearAll clears both
                mixer.ToggleMute(0);
                mixer.ToggleSolo(1);
                mixer.ClearAll();
                AssertTrue(mixer.MutedCount == 0 && mixer.SoloedCount == 0 && mixer.IsAudible(0) && mixer.IsAudible(1),
                    "ClearAll must reset both mute and solo sets");
            });

            Test("StudioLocale_SwitchesLanguagesAndNotifiesListeners", () =>
            {
                StudioLanguage original = StudioLocale.Current;
                int notifications = 0;
                EventHandler handler = (s, e) => notifications++;
                StudioLocale.LanguageChanged += handler;
                try
                {
                    StudioLocale.SetLanguage(StudioLanguage.English, persist: false);
                    AssertTrue(!StudioLocale.IsChinese && StudioLocale.ShortCode == "EN", "English mode mismatch");
                    AssertTrue(StudioLocale.T("Sounds", "音频列表") == "Sounds", "English T() mismatch");

                    int beforeToggle = notifications;
                    StudioLocale.SetLanguage(StudioLanguage.Chinese, persist: false);
                    AssertTrue(StudioLocale.IsChinese && StudioLocale.ShortCode == "中文", "Chinese mode mismatch");
                    AssertTrue(StudioLocale.T("Sounds", "音频列表") == "音频列表", "Chinese T() mismatch");
                    AssertTrue(notifications == beforeToggle + 1, "LanguageChanged did not fire on switch");

                    // Setting same language again is a no-op
                    StudioLocale.SetLanguage(StudioLanguage.Chinese, persist: false);
                    AssertTrue(notifications == beforeToggle + 1, "setting same language should not fire duplicate event");

                    // Toggle switches back
                    StudioLocale.Toggle(persist: false);
                    AssertTrue(StudioLocale.Current == StudioLanguage.English, "Toggle did not switch back to English");
                }
                finally
                {
                    StudioLocale.LanguageChanged -= handler;
                    StudioLocale.SetLanguage(original, persist: false);
                }
            });

            Test("GameplayPreviewForm_DrawersStartCollapsedToggleCleanlyAndHasNoNoteSizeSlider", () =>
            {
                using (var form = new GameplayPreviewForm())
                {
                    form.Size = new Size(420, 760);
                    form.CreateControl();

                    // Both Skins and Effectors drawers must start collapsed to maximize playfield height
                    AssertTrue(!form.IsSkinsDrawerExpanded, "Skins drawer should start collapsed");
                    AssertTrue(!form.IsEffectorsDrawerExpanded, "Effectors drawer should start collapsed");

                    // NOTE SIZE slider (TrackBar) must be completely removed
                    var trackBars = FindAllControls<TrackBar>(form);
                    AssertTrue(trackBars.Count == 0,
                        $"expected 0 TrackBar (NOTE SIZE removed), found {trackBars.Count}");

                    int collapsedHeight = form.Controls.OfType<Panel>().First().Height;

                    form.ToggleSkinsDrawer();
                    AssertTrue(form.IsSkinsDrawerExpanded && !form.IsEffectorsDrawerExpanded,
                        "ToggleSkinsDrawer should expand Skins only");

                    form.ToggleEffectorsDrawer();
                    AssertTrue(form.IsSkinsDrawerExpanded && form.IsEffectorsDrawerExpanded,
                        "ToggleEffectorsDrawer should expand Effectors");

                    form.ToggleSkinsDrawer();
                    form.ToggleEffectorsDrawer();
                    AssertTrue(!form.IsSkinsDrawerExpanded && !form.IsEffectorsDrawerExpanded,
                        "toggling drawers again should collapse both");
                }
            });

            Test("HorizontalTrackRoleResolver_ResolvesVsrgAndTechnikaRoles", () =>
            {
                // EZ2ON 6K VSRG chart
                var ezModel = new PlayerData
                {
                    SourceFormat = ChartFormat.Ez2OnEzff,
                    Tempo = 140,
                    TickPerMinute = 192
                };
                for (uint i = 0; i < 10; i++)
                {
                    var t = new TrackData(i) { TrackName = $"Track_{i + 1:00}" };
                    if (i >= 2 && i <= 7)
                    {
                        t.AddEvent(new EventData { EventType = EventType.Note, TrackId = i, Tick = 48, Duration = 6 });
                    }
                    ezModel.Tracks.AddTrack(t);
                }

                HorizontalTrackRoleMap ezMap = HorizontalTrackRoleMap.Build(ezModel);
                AssertTrue(ezMap.IsVsrgChart && !ezMap.IsTechnikaChart, "EZFF 6K should resolve as VSRG chart");
                int playableCount = 0;
                for (uint i = 0; i < 10; i++)
                {
                    TrackRoleDescriptor desc = ezMap.GetForTrack(i);
                    AssertTrue(!string.IsNullOrEmpty(desc.Badge), $"track {i} missing badge");
                    if (desc.IsPlayableLane) playableCount++;
                }
                AssertTrue(playableCount >= 4, $"expected playable lanes for EZFF 6K, got {playableCount}");

                // Technika PTFF chart
                var techModel = new PlayerData
                {
                    SourceFormat = ChartFormat.PtffDecrypted,
                    Tempo = 130,
                    TickPerMinute = 192
                };
                for (uint i = 0; i < 12; i++)
                {
                    techModel.Tracks.AddTrack(new TrackData(i) { TrackName = $"Track {i}" });
                }

                HorizontalTrackRoleMap techMap = HorizontalTrackRoleMap.Build(techModel);
                AssertTrue(techMap.IsTechnikaChart && !techMap.IsVsrgChart, "PTFF should resolve as Technika chart");
                AssertTrue(techMap.GetForTrack(0).Badge == "L1" && techMap.GetForTrack(0).IsPlayableLane,
                    $"expected Technika track 0 to be L1, got {techMap.GetForTrack(0).Badge}");
                AssertTrue(techMap.GetForTrack(3).Badge == "L4",
                    $"expected Technika track 3 to be L4, got {techMap.GetForTrack(3).Badge}");
            });

            Test("NullThemeRenderer_ResolveNoteCaption_ShowsInstrumentIdOnVsrgAndAttrOnTechnika", () =>
            {
                var vsrgModel = new PlayerData { SourceFormat = ChartFormat.Ez2OnEzff };
                vsrgModel.Tracks.AddTrack(new TrackData(0));
                HorizontalTrackRoleMap vsrgMap = HorizontalTrackRoleMap.Build(vsrgModel);

                var techModel = new PlayerData { SourceFormat = ChartFormat.PtffDecrypted };
                techModel.Tracks.AddTrack(new TrackData(0));
                HorizontalTrackRoleMap techMap = HorizontalTrackRoleMap.Build(techModel);

                var ins42 = new InstrumentData { InsNum = 42, Name = "kick.ogg" };
                var normalNote = new EventData { EventType = EventType.Note, Attribute = 0, Instrument = ins42 };
                var specialNote = new EventData { EventType = EventType.Note, Attribute = 12, Instrument = ins42 };

                // VSRG Attribute=0 shows instrument number (42), never "Attr 000"
                string vsrgCaption = NullThemeRenderer.ResolveNoteCaption(normalNote, EventDisplayMode.Attribute, vsrgMap);
                AssertTrue(vsrgCaption == "42", $"expected VSRG caption '42', got '{vsrgCaption}'");

                // VSRG Attribute=0 without instrument returns empty rather than "Attr 000"
                var noInsNote = new EventData { EventType = EventType.Note, Attribute = 0, Instrument = null };
                string noInsCaption = NullThemeRenderer.ResolveNoteCaption(noInsNote, EventDisplayMode.Attribute, vsrgMap);
                AssertTrue(noInsCaption == string.Empty, $"expected empty caption without instrument, got '{noInsCaption}'");

                // Technika chart keeps A00 / A12 attribute caption
                string techZero = NullThemeRenderer.ResolveNoteCaption(normalNote, EventDisplayMode.Attribute, techMap);
                string techSpecial = NullThemeRenderer.ResolveNoteCaption(specialNote, EventDisplayMode.Attribute, techMap);
                AssertTrue(techZero == "A00", $"expected Technika caption 'A00', got '{techZero}'");
                AssertTrue(techSpecial == "A12", $"expected Technika caption 'A12', got '{techSpecial}'");
            });

            Test("EditorControl_TrackHeaderHitTestAndMixerToggle", () =>
            {
                PlayerData model = Fixtures.SyntheticChartFactory.Create(6, 20, 24);
                using (var editor = new EditorControl())
                {
                    editor.Size = new Size(900, 480);
                    editor.Initialize(model);

                    // Track 0 sits at Y=0..VirtualTrackheight*Zoom. On tall rows (>=40px),
                    // M/S chips sit on the top bar (Y = 6..24); on compact rows they center vertically.
                    int rowHeightPx = (int)(DJMaxEditor.Controls.Editor.Renderers.TracksRenderer.VirtualTrackheight * editor.GetZoom());
                    int chipMidY = rowHeightPx >= 40 ? 15 : Math.Max(4, rowHeightPx / 2);

                    // Mute button is around X = TrackHeaderWidth - 44 + 9 = 117
                    int muteX = EditorControl.TrackHeaderWidth - 44 + 9;
                    // Solo button is around X = TrackHeaderWidth - 23 + 9 = 138
                    int soloX = EditorControl.TrackHeaderWidth - 23 + 9;

                    int trackIdx;
                    bool isMute;
                    bool isSolo;

                    AssertTrue(editor.TryHitTestTrackHeaderButton(new Point(muteX, chipMidY), out trackIdx, out isMute, out isSolo),
                        "hit test on row 0 mute button failed");
                    AssertTrue(trackIdx == 0 && isMute && !isSolo,
                        $"expected track 0 mute hit, got track={trackIdx} M={isMute} S={isSolo}");

                    AssertTrue(editor.TryHitTestTrackHeaderButton(new Point(soloX, chipMidY), out trackIdx, out isMute, out isSolo),
                        "hit test on row 0 solo button failed");
                    AssertTrue(trackIdx == 0 && !isMute && isSolo,
                        $"expected track 0 solo hit, got track={trackIdx} M={isMute} S={isSolo}");

                    AssertTrue(editor.TryHitTestTrackHeaderButton(new Point(24, chipMidY), out trackIdx, out isMute, out isSolo),
                        "hit test on row 0 label area failed");
                    AssertTrue(trackIdx == 0 && !isMute && !isSolo,
                        $"expected track 0 non-button hit, got track={trackIdx} M={isMute} S={isSolo}");
                }
            });

            Test("EditorControl_TrackHeaderRepaintsOnVerticalScrollWhileFollowingPlayback", () =>
            {
                PlayerData model = Fixtures.SyntheticChartFactory.Create(24, 40, 24);
                model.CurrentTick = 10;
                using (var editor = new EditorControl())
                {
                    editor.Size = new Size(920, 480);
                    editor.CreateControl();
                    editor.Initialize(model);
                    editor.IsPlayerPlaying = true;
                    editor.FollowTracksProgressWhilePlaying = true;

                    var headerPanel = (Control)typeof(EditorControl)
                        .GetField("_trackHeaderPanel", BindingFlags.Instance | BindingFlags.NonPublic)
                        .GetValue(editor);
                    AssertTrue(headerPanel != null, "_trackHeaderPanel not found");

                    int invalidateCount = 0;
                    headerPanel.Invalidated += (s, e) => invalidateCount++;

                    editor.ScrollEditorPixel(null, 240);
                    AssertTrue(invalidateCount > 0,
                        "vertical scrolling during follow-playback did not invalidate _trackHeaderPanel");

                    int hitTrack;
                    bool hitM, hitS;
                    AssertTrue(editor.TryHitTestTrackHeaderButton(new Point(24, 15), out hitTrack, out hitM, out hitS),
                        "hit test after scrolling failed");
                    AssertTrue(hitTrack > 0,
                        $"expected scrolled top track > 0 during follow-playback, got {hitTrack}");

                    // Also verify upper pane vertical scroll in split view while following playback
                    editor.SplitViewEnabled = true;
                    int beforeUpper = invalidateCount;
                    var upperBar = (StudioScrollBar)typeof(EditorControl)
                        .GetField("_vScrollBarUpper", BindingFlags.Instance | BindingFlags.NonPublic)
                        .GetValue(editor);
                    AssertTrue(upperBar != null, "_vScrollBarUpper not found");
                    upperBar.Value = Math.Min(upperBar.Maximum, 120);
                    AssertTrue(invalidateCount > beforeUpper,
                        "upper split-pane vertical scrolling during follow-playback did not invalidate _trackHeaderPanel");
                }
            });

            Test("AudioListForm_SetInstrumentsAndLiveSearchFilter", () =>
            {
                using (var form = new AudioListForm())
                {
                    form.CreateControl();
                    var instruments = new BindingList<InstrumentData>
                    {
                        new InstrumentData { InsNum = 1, Name = "kick_01.ogg" },
                        new InstrumentData { InsNum = 2, Name = "snare_hard.ogg" },
                        new InstrumentData { InsNum = 42, Name = "synth_lead.ogg" }
                    };

                    form.SetInstruments(instruments);
                    AssertTrue(form.List.DataSource != null, "SetInstruments did not bind DataSource");
                    AssertTrue(((IList<InstrumentData>)form.List.DataSource).Count == 3,
                        "initial instrument count should be 3");

                    // Trigger search filter via internal _searchBox
                    var searchBox = (TextBox)typeof(AudioListForm)
                        .GetField("_searchBox", BindingFlags.Instance | BindingFlags.NonPublic)
                        .GetValue(form);
                    AssertTrue(searchBox != null, "AudioListForm missing search box");

                    searchBox.Text = "synth";
                    var filteredByName = (IList<InstrumentData>)form.List.DataSource;
                    AssertTrue(filteredByName.Count == 1 && filteredByName[0].InsNum == 42,
                        $"expected 1 match for 'synth', got {filteredByName.Count}");

                    searchBox.Text = "42";
                    var filteredByNum = (IList<InstrumentData>)form.List.DataSource;
                    AssertTrue(filteredByNum.Count == 1 && filteredByNum[0].Name == "synth_lead.ogg",
                        $"expected 1 match for '42', got {filteredByNum.Count}");

                    searchBox.Text = string.Empty;
                    AssertTrue(((IList<InstrumentData>)form.List.DataSource).Count == 3,
                        "clearing search filter must restore full list");
                }
            });

            Test("DebugOutput_WarningBadgeIncrementsAndClears", () =>
            {
                StudioLanguage original = StudioLocale.Current;
                try
                {
                    StudioLocale.SetLanguage(StudioLanguage.English, persist: false);
                    using (var output = new DebugOutput())
                    {
                        AssertTrue(output.TabText == "Output", $"initial output title unexpected: {output.TabText}");
                        output.ReportWarnings(3);
                        AssertTrue(output.TabText == "Output (!3)", $"expected badge 'Output (!3)', got '{output.TabText}'");
                        output.ClearWarnings();
                        AssertTrue(output.TabText == "Output", $"ClearWarnings should remove badge, got '{output.TabText}'");
                    }
                }
                finally
                {
                    StudioLocale.SetLanguage(original, persist: false);
                }
            });

            Test("StudioTheme_DropdownContrastAndAllMenuIconsRender", () =>
            {
                foreach (StudioMenuIcon icon in Enum.GetValues(typeof(StudioMenuIcon)))
                {
                    using (Bitmap bmp = StudioTheme.CreateMenuIcon(icon))
                    {
                        AssertTrue(bmp.Width == 16 && bmp.Height == 16, $"menu icon {icon} must be 16x16");
                        int visible = 0;
                        for (int y = 0; y < bmp.Height; y++)
                        {
                            for (int x = 0; x < bmp.Width; x++)
                            {
                                if (bmp.GetPixel(x, y).A > 40) visible++;
                            }
                        }
                        AssertTrue(visible >= 16, $"menu icon {icon} rendered too few visible pixels ({visible})");
                    }
                }

                using (var dd = new ToolStripDropDownMenu())
                {
                    var item1 = new ToolStripMenuItem("Split Chart Panes") { CheckOnClick = true, Checked = true };
                    var item2 = new ToolStripMenuItem("Dual Chart View");
                    dd.Items.Add(item1);
                    dd.Items.Add(new ToolStripSeparator());
                    dd.Items.Add(item2);

                    StudioTheme.StyleDropDown(dd);
                    AssertTrue(dd.BackColor == StudioTheme.PanelGraphite, "dropdown BackColor must be dark graphite");
                    AssertTrue(dd.ForeColor == StudioTheme.PrimaryText, "dropdown ForeColor must be bright frost");
                    AssertTrue(dd.Renderer is StudioToolStripRenderer, "dropdown must use StudioToolStripRenderer");
                    AssertTrue(item1.ForeColor == StudioTheme.PrimaryText && item2.ForeColor == StudioTheme.PrimaryText,
                        "dropdown items must have bright readable text color");
                }
            });
        }

        private static List<T> FindAllControls<T>(Control root) where T : Control
        {
            var result = new List<T>();
            if (root == null) return result;
            foreach (Control child in root.Controls)
            {
                if (child is T typed)
                {
                    result.Add(typed);
                }
                result.AddRange(FindAllControls<T>(child));
            }
            return result;
        }
    }
}
