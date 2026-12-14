using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.Controls.Editor.Renderers;
using DJMaxEditor.Controls.Editor.Renderers.Events;
using DJMaxEditor.DJMax;
using DJMaxEditor.Editor;
using DJMaxEditor.Files;
using DJMaxEditor.Files.FormatDetection;
using DJMaxEditor.Preview;
using DJMaxEditor.Video;

namespace DJMaxEditor.Tests
{
    internal static partial class Program
    {
        private static void RunCyclonIntegrationTests()
        {
            Test("Cyclon_ProfileResolverAndTrackRoles_AutoSelectCyclonWheelLayout", () =>
            {
                var model = BuildSyntheticCyclonChart();
                GameplayPreviewProfileSuggestion suggestion = GameplayPreviewProfileResolver.Suggest(model);
                AssertTrue(suggestion.Profile == GameplayPreviewProfile.Cyclon,
                    $"Expected Cyclon preview profile, got {suggestion.Profile}");
                AssertTrue(!suggestion.RequiresConfirmation,
                    "Cyclon XML profile should not require manual confirmation");

                AssertTrue(ZonesRenderer.ResolveAutoZoneName(model) == "Cyclon",
                    "Cyclon XML should auto-select Cyclon lane guide");

                HorizontalTrackRoleMap roles = HorizontalTrackRoleMap.Build(model);
                AssertTrue(roles.IsCyclonChart, "RoleMap must flag IsCyclonChart");
                AssertTrue(roles.GetForTrack(0).Badge == "L1", "Track 0 must be L1");
                AssertTrue(roles.GetForTrack(5).Badge == "L6", "Track 5 must be L6");
                AssertTrue(roles.GetForTrack(6).Badge == "R1", "Track 6 must be R1");
                AssertTrue(roles.GetForTrack(11).Badge == "R6", "Track 11 must be R6");
                AssertTrue(roles.GetForTrack(31).Badge == "BGM", "Track 31 must be BGM");
            });

            Test("Cyclon_Projection_ExactLogTimeSpokeGeometryMoveChainsAndChords", () =>
            {
                // Exact GameData.GetLogTime curve checks
                AssertTrue(Math.Abs(CyclonPlayfieldProjection.GetLogTime(0f)) < 1e-5f, "GetLogTime(0) == 0");
                AssertTrue(Math.Abs(CyclonPlayfieldProjection.GetLogTime(1f) - 1f) < 1e-5f, "GetLogTime(1) == 1");
                AssertTrue(Math.Abs(CyclonPlayfieldProjection.GetLogTime(0.5f) - (1f - (float)Math.Log10(5.0))) < 1e-4f,
                    "GetLogTime(0.5) must match 1 - log10(5)");

                CyclonPlayfieldProjection.EvaluatePerspective(1f, out _, out float rSpawn, out float sSpawn);
                CyclonPlayfieldProjection.EvaluatePerspective(0f, out _, out float rHit, out float sHit);
                AssertTrue(Math.Abs(rSpawn) < 1e-4f && sSpawn < 0.2f, "Spawn must start small at center");
                AssertTrue(Math.Abs(rHit - 1f) < 1e-4f && Math.Abs(sHit - 1f) < 1e-4f, "Hit must land at full scale on ring");

                // 12-spoke clock geometry & mirror symmetry
                CyclonPlayfieldProjection.AngleToScreenUnit(CyclonPlayfieldProjection.SpokeAnglesDeg[5], out float x6, out float y6);
                AssertTrue(Math.Abs(x6) < 1e-4f && Math.Abs(y6 - 1f) < 1e-4f, "Track 5 must be 6 o'clock (0, +1)");
                CyclonPlayfieldProjection.AngleToScreenUnit(CyclonPlayfieldProjection.SpokeAnglesDeg[11], out float x12, out float y12);
                AssertTrue(Math.Abs(x12) < 1e-4f && Math.Abs(y12 + 1f) < 1e-4f, "Track 11 must be 12 o'clock (0, -1)");
                CyclonPlayfieldProjection.AngleToScreenUnit(CyclonPlayfieldProjection.SpokeAnglesDeg[2], out float x9, out float y9);
                AssertTrue(Math.Abs(x9 + 1f) < 1e-4f && Math.Abs(y9) < 1e-4f, "Track 2 must be 9 o'clock (-1, 0)");
                CyclonPlayfieldProjection.AngleToScreenUnit(CyclonPlayfieldProjection.SpokeAnglesDeg[8], out float x3, out float y3);
                AssertTrue(Math.Abs(x3 - 1f) < 1e-4f && Math.Abs(y3) < 1e-4f, "Track 8 must be 3 o'clock (+1, 0)");

                AssertTrue(CyclonPlayfieldProjection.MapTrack(5, true) == 5, "Mirror keeps 6 o'clock fixed");
                AssertTrue(CyclonPlayfieldProjection.MapTrack(11, true) == 11, "Mirror keeps 12 o'clock fixed");
                AssertTrue(CyclonPlayfieldProjection.MapTrack(0, true) == 10, "Mirror swaps 11h <-> 1h");
                AssertTrue(CyclonPlayfieldProjection.MapTrack(2, true) == 8, "Mirror swaps 9h <-> 3h");

                PlayerData model = BuildSyntheticCyclonChart();
                CyclonPlayfieldProjection proj = CyclonPlayfieldProjection.Build(model);

                // BGM track 31 (attr=100) must be excluded; two-channel Move chains must each collapse to 1 Move note.
                AssertTrue(proj.Notes.Any(n => n.Kind == CyclonNoteKind.Normal), "Normal note expected");
                AssertTrue(proj.Notes.Any(n => n.Kind == CyclonNoteKind.Long && n.EndMs > n.StartMs), "Long note expected");
                AssertTrue(proj.Notes.Any(n => n.Kind == CyclonNoteKind.DirUp), "DirUp note expected");
                AssertTrue(proj.Notes.Any(n => n.Kind == CyclonNoteKind.DirDown), "DirDown note expected");

                var moves = proj.Notes.Where(n => n.Kind == CyclonNoteKind.Move).ToList();
                AssertTrue(moves.Count == 2, $"Expected 2 Move chains (A & B), got {moves.Count}");
                AssertTrue(moves.All(m => m.MoveWaypoints != null && m.MoveWaypoints.Length == 2),
                    "Each Move chain should preserve its 2 waypoints");

                // Mid-slide interpolation check for Channel A: track 4 (-30°) -> track 2 (-90°) via attr 3 (CW = -60°)
                CyclonProjectedNote moveA = moves.First(m => m.Track == 4);
                double midMs = (moveA.StartMs + moveA.EndMs) * 0.5;
                double midDeg = CyclonPlayfieldProjection.EvaluateMoveAngleDeg(moveA, midMs, false, out bool ccwA);
                AssertTrue(!ccwA && Math.Abs(midDeg - (-60.0)) < 1e-3,
                    $"Expected mid-slide at -60 deg CW, got {midDeg} (ccw={ccwA})");

                AssertTrue(proj.Chords.Length >= 2, $"Expected simultaneous chord groups, got {proj.Chords.Length}");
            });

            Test("Cyclon_HdAssetsAndThemeRenderer_RenderAllNoteKindsFullCircleWithoutQuarterCrop", () =>
            {
                CyclonHdAssets.EnsureLoaded();
                AssertTrue(CyclonHdAssets.HasUnpackedAssets,
                    "LocalAssets\\Cyclon note sprites should be deployed alongside build output");
                AssertTrue(CyclonHdAssets.HasStageAssets,
                    "LocalAssets\\Cyclon stage ring & hub sprites should be deployed");

                var model = BuildSyntheticCyclonChart();
                var renderer = new CyclonThemeRenderer();
                var templates = renderer.GetTemplates().ToList();
                AssertTrue(templates.Count >= 10, "Cyclon palette should provide full Cyclon note templates");

                using (var bmp = new Bitmap(800, 500))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.FromArgb(12, 16, 26));
                    var gw = new GraphicsWrapper();
                    gw.UpdateGraphics(g);
                    gw.BeginDeviceSpace(0.5f, 0.5f, 20f, 10f);

                    var bounds = new Rectangle(0, 0, 1600, 1000);
                    renderer.RenderSeriesLinks(gw, model.Tracks, bounds);

                    // Draw Normal (tick=192 -> vx=192*4=768? use actual VirtualTick)
                    EventData normalEv = model.Tracks.GetTrackAtIndex(0).Events.First(e => e.EventType == EventType.Note && e.Attribute == 0 && e.Duration <= 6);
                    int vx = normalEv.VirtualTick;
                    int cy = 60;
                    renderer.RenderEventData(gw, normalEv, new Rectangle(vx - 60, cy - 60, 120, 120), vx, cy);

                    // Draw Long, DirUp, DirDown, MoveStart, MoveEnd
                    foreach (TrackData tr in model.Tracks)
                    {
                        if (tr.Idx >= 12) continue;
                        int y = (int)tr.Idx * EventsRenderer.VirtualTrackheight + 60;
                        foreach (EventData ev in tr.Events)
                        {
                            if (ev.EventType != EventType.Note) continue;
                            int x = ev.VirtualTick;
                            renderer.RenderEventData(gw, ev, new Rectangle(x - 60, y - 60, 120, 120), x, y);
                        }
                    }

                    gw.EndDeviceSpace();

                    // Verify the Normal note at screen (vx*0.5 + 20, cy*0.5 + 10) has bright pixels in ALL 4 quadrants
                    // (regression guard against Renderer.DrawImage cropping 96x96 out of 284x284).
                    int sx = (int)Math.Round(vx * 0.5f + 20f);
                    int sy = (int)Math.Round(cy * 0.5f + 10f);
                    bool qTL = HasBrightPixel(bmp, sx - 20, sy - 20, 16, 16);
                    bool qTR = HasBrightPixel(bmp, sx + 4, sy - 20, 16, 16);
                    bool qBL = HasBrightPixel(bmp, sx - 20, sy + 4, 16, 16);
                    bool qBR = HasBrightPixel(bmp, sx + 4, sy + 4, 16, 16);
                    AssertTrue(qTL && qTR && qBL && qBR,
                        $"NormalNote must render full orb in all 4 quadrants (TL={qTL}, TR={qTR}, BL={qBL}, BR={qBR})");
                }
            });

            Test("Cyclon_PlayfieldRenderer_PaintsAllThreeStageRingsEffectorsAndMirror", () =>
            {
                PlayerData model = BuildSyntheticCyclonChart();
                CyclonPlayfieldProjection proj = CyclonPlayfieldProjection.Build(model);

                using (var renderer = new CyclonPlayfieldRenderer())
                {
                    renderer.SetProjection(proj);
                    renderer.SongTitle = "Cyclon Test";

                    CyclonStageTheme[] themes =
                    {
                        CyclonStageTheme.AutoFever,
                        CyclonStageTheme.ClassicBlue,
                        CyclonStageTheme.FeverGold,
                        CyclonStageTheme.ExtremeRed
                    };
                    CyclonNoteEffector[] effectors =
                    {
                        CyclonNoteEffector.Off,
                        CyclonNoteEffector.FadeIn,
                        CyclonNoteEffector.FadeOut,
                        CyclonNoteEffector.Blink
                    };

                    foreach (CyclonStageTheme theme in themes)
                    {
                        renderer.StageTheme = theme;
                        foreach (CyclonNoteEffector eff in effectors)
                        {
                            renderer.NoteEffector = eff;
                            renderer.Mirror = eff == CyclonNoteEffector.Blink;
                            using (var bmp = new Bitmap(640, 384))
                            using (var g = Graphics.FromImage(bmp))
                            {
                                g.Clear(Color.Black);
                                var ctx = new GameplayPreviewRenderContext(
                                    g, new RectangleF(0, 0, 640, 384), 210.0, null, false, 0);
                                renderer.Paint(ctx);

                                // Verify the circular ring region has vivid non-black rendered content.
                                bool hasRingPixels = HasBrightPixel(bmp, 300, 18, 40, 40);
                                AssertTrue(hasRingPixels,
                                    $"Cyclon renderer produced empty ring for theme={theme}, effector={eff}");
                            }
                        }
                    }

                    AssertTrue(renderer.StatusSummary.Contains("BEATCRAFT CYCLON"),
                        $"Unexpected Cyclon status summary: {renderer.StatusSummary}");
                }
            });

            Test("Cyclon_GameplayPreviewForm_ModeSelectorAndAutoBindSwitchToCyclonControls", () =>
            {
                PlayerData model = BuildSyntheticCyclonChart();
                var doc = new EditorDocumentContext(model, "test_5.xml");

                using (var form = new GameplayPreviewForm())
                {
                    form.ShowInTaskbar = false;
                    form.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                    form.Location = new Point(-20000, -20000);
                    form.Show();
                    form.Bind(doc);
                    AssertTrue(form.Profile == GameplayPreviewProfile.Cyclon,
                        $"Binding CyclonXml document must activate Cyclon preview profile (got {form.Profile})");

                    var cyclonSpeedUnit = typeof(GameplayPreviewForm)
                        .GetField("_cyclonSpeedUnit", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(form) as System.Windows.Forms.Control;
                    var vsrgHiSpeedUnit = typeof(GameplayPreviewForm)
                        .GetField("_vsrgHiSpeedUnit", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(form) as System.Windows.Forms.Control;
                    var technikaSpeedUnit = typeof(GameplayPreviewForm)
                        .GetField("_speedUnit", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(form) as System.Windows.Forms.Control;

                    AssertTrue(cyclonSpeedUnit != null && cyclonSpeedUnit.Visible, "Cyclon speed control must be visible");
                    AssertTrue(vsrgHiSpeedUnit != null && !vsrgHiSpeedUnit.Visible, "VSRG control must be hidden in Cyclon mode");
                    AssertTrue(technikaSpeedUnit != null && !technikaSpeedUnit.Visible, "Technika control must be hidden in Cyclon mode");
                    form.Close();
                }
            });

            Test("Cyclon_FileAssociationAndOpenFilter_RegistersXmlFormat", () =>
            {
                AssertTrue(Array.IndexOf(FileAssociations.SupportedExtensions, ".xml") >= 0,
                    "FileAssociations.SupportedExtensions must include .xml");
                AssertTrue(Array.IndexOf(FileAssociations.DedicatedDefaultExtensions, ".xml") < 0,
                    "FileAssociations.DedicatedDefaultExtensions must not hijack generic .xml files");

                var loader = new LoadHandler();
                loader.Register(new PTOpenFile());
                loader.Register(new DJMaxEditor.Files.Cyclon.CyclonXmlOpenFile());
                string filter = loader.GetOpenFilter("All Supported Charts");
                AssertTrue(filter.StartsWith("All Supported Charts|", StringComparison.Ordinal) &&
                           filter.Contains("*.xml"),
                    $"expected GetOpenFilter to include *.xml, got: {filter}");
                AssertTrue(loader.GetHandlerForExtension(".xml") is DJMaxEditor.Files.Cyclon.CyclonXmlOpenFile,
                    "LoadHandler must map .xml to CyclonXmlOpenFile");
            });

            Test("Cyclon_SafeAudioAndBgaDiscovery_FindsSiblingSongWavAndMovieInGameMp4", () =>
            {
                string root = Path.Combine(Path.GetTempPath(), "djmax_cyclon_test_" + Guid.NewGuid().ToString("N"));
                try
                {
                    string ptDir = Path.Combine(root, "Data", "Pt");
                    string songDir = Path.Combine(root, "Data", "Song");
                    string movieDir = Path.Combine(root, "Movie", "InGame");
                    Directory.CreateDirectory(ptDir);
                    Directory.CreateDirectory(songDir);
                    Directory.CreateDirectory(movieDir);

                    string chartPath = Path.Combine(ptDir, "allnight_5.xml");
                    string wavPath = Path.Combine(songDir, "allnight.wav");
                    string mp4Path = Path.Combine(movieDir, "allnight.mp4");
                    File.WriteAllText(chartPath, "<root />");
                    File.WriteAllBytes(wavPath, new byte[] { 0x52, 0x49, 0x46, 0x46 });
                    File.WriteAllBytes(mp4Path, new byte[] { 0x00, 0x00, 0x00, 0x18 });

                    IReadOnlyList<string> audioDirs = SafeChartPath.DiscoverAudioDirectories(ptDir);
                    int pref = 0;
                    bool audioOk = SafeChartPath.TryResolveSoundFile(
                        audioDirs, "allnight.ogg", ref pref, out string resolvedAudio, out bool blocked);
                    AssertTrue(audioOk && !blocked &&
                        string.Equals(Path.GetFullPath(resolvedAudio), Path.GetFullPath(wavPath), StringComparison.OrdinalIgnoreCase),
                        $"Expected Data\\Song\\allnight.wav, got {resolvedAudio}");

                    string resolvedBga = BgaSourceResolver.FindForChart(chartPath);
                    AssertTrue(string.Equals(Path.GetFullPath(resolvedBga ?? string.Empty), Path.GetFullPath(mp4Path), StringComparison.OrdinalIgnoreCase),
                        $"Expected Movie\\InGame\\allnight.mp4, got {resolvedBga}");
                }
                finally
                {
                    try { Directory.Delete(root, true); } catch { }
                }
            });
        }

        private static PlayerData BuildSyntheticCyclonChart()
        {
            var model = new PlayerData
            {
                SourceFormat = ChartFormat.CyclonXml,
                TickPerMinute = 192,
                Tempo = 130f,
                HeaderEndTick = 1200
            };

            for (uint i = 0; i < 32; i++)
            {
                model.Tracks.AddTrack(new TrackData(i));
            }

            // Track 0: Normal tap + DirUp
            model.Tracks.GetTrackAtIndex(0).AddEvent(new EventData { TrackId = 0, Tick = 192, EventType = EventType.Note, Attribute = 0 });
            model.Tracks.GetTrackAtIndex(0).AddEvent(new EventData { TrackId = 0, Tick = 288, EventType = EventType.Note, Attribute = 10 });
            // Track 10: Simultaneous chord partner + DirDown
            model.Tracks.GetTrackAtIndex(10).AddEvent(new EventData { TrackId = 10, Tick = 192, EventType = EventType.Note, Attribute = 0 });
            model.Tracks.GetTrackAtIndex(10).AddEvent(new EventData { TrackId = 10, Tick = 288, EventType = EventType.Note, Attribute = 11 });
            // Track 2: Long hold note + Move A end (attr=3)
            model.Tracks.GetTrackAtIndex(2).AddEvent(new EventData { TrackId = 2, Tick = 240, Duration = 48, EventType = EventType.Note, Attribute = 0 });
            model.Tracks.GetTrackAtIndex(2).AddEvent(new EventData { TrackId = 2, Tick = 480, EventType = EventType.Note, Attribute = 3 });
            // Track 4: Move A start (attr=1)
            model.Tracks.GetTrackAtIndex(4).AddEvent(new EventData { TrackId = 4, Tick = 384, EventType = EventType.Note, Attribute = 1 });
            // Track 6: Move B start (attr=5)
            model.Tracks.GetTrackAtIndex(6).AddEvent(new EventData { TrackId = 6, Tick = 384, EventType = EventType.Note, Attribute = 5 });
            // Track 8: Move B end (attr=6)
            model.Tracks.GetTrackAtIndex(8).AddEvent(new EventData { TrackId = 8, Tick = 480, EventType = EventType.Note, Attribute = 6 });
            // Track 31: BGM trigger (attr=100)
            model.Tracks.GetTrackAtIndex(31).AddEvent(new EventData { TrackId = 31, Tick = 0, EventType = EventType.Note, Attribute = 100 });

            return model;
        }

        private static bool HasBrightPixel(Bitmap bmp, int x0, int y0, int w, int h)
        {
            int x1 = Math.Min(bmp.Width - 1, Math.Max(0, x0 + w));
            int y1 = Math.Min(bmp.Height - 1, Math.Max(0, y0 + h));
            x0 = Math.Max(0, x0);
            y0 = Math.Max(0, y0);
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (c.R > 60 || c.G > 60 || c.B > 60)
                    {
                        return true;
                    }
                }
            }
            return false;
        }
    }
}
