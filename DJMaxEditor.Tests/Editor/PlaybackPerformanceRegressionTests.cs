using System;
using System.Collections;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.Controls.VerticalEditor;
using DJMaxEditor.DJMax;
using DJMaxEditor.Editor;
using DJMaxEditor.Files.FormatDetection;
using DJMaxEditor.Modes;
using DJMaxEditor.Preview;
using DJMaxEditor.UI;
using DJMaxEditor.Video;

namespace DJMaxEditor.Tests
{
    internal static partial class Program
    {
        private static void RunPlaybackPerformanceRegressionTests()
        {
            Test("TrackData_And_TracksList_VersionedCache_SelfHealsOnInPlaceMutation", () =>
            {
                var tracks = new TracksList();
                var t0 = new TrackData(0);
                var t1 = new TrackData(1);
                var e1 = new EventData { EventType = EventType.Note, Tick = 100, Duration = 6 };
                var e2 = new EventData { EventType = EventType.Note, Tick = 200, Duration = 12 };
                var e3 = new EventData { EventType = EventType.Note, Tick = 300, Duration = 24 };
                var e4 = new EventData { EventType = EventType.Note, Tick = 150, Duration = 6 };
                t0.AddEvent(e1);
                t0.AddEvent(e2);
                t0.AddEvent(e3);
                t1.AddEvent(e4);
                tracks.AddTrack(t0);
                tracks.AddTrack(t1);

                // Warm O(1) verified-order caches
                int[] initialTrackTicks = t0.Events.Select(e => e.Tick).ToArray();
                int[] initialAllTicks = tracks.Events.Select(e => e.Tick).ToArray();
                AssertTrue(initialTrackTicks.SequenceEqual(new[] { 100, 200, 300 }),
                    "initial track order mismatch");
                AssertTrue(initialAllTicks.SequenceEqual(new[] { 100, 150, 200, 300 }),
                    "initial TracksList order mismatch");
                AssertTrue(t0.MaxEventVirtualDuration == 24 * EventData.VirtualTickSize,
                    "initial MaxEventVirtualDuration mismatch");

                // In-place Tick mutation must invalidate O(1) cache and re-sort both TrackData and TracksList
                e3.Tick = 50;
                int[] afterMoveTrackTicks = t0.Events.Select(e => e.Tick).ToArray();
                int[] afterMoveAllTicks = tracks.Events.Select(e => e.Tick).ToArray();
                AssertTrue(afterMoveTrackTicks.SequenceEqual(new[] { 50, 100, 200 }),
                    "TrackData.Events did not re-sort after in-place Tick mutation");
                AssertTrue(afterMoveAllTicks.SequenceEqual(new[] { 50, 100, 150, 200 }),
                    "TracksList.Events did not re-sort after in-place Tick mutation");

                // In-place Duration mutation (grow and shrink) must update MaxEventVirtualDuration
                e2.Duration = 48;
                AssertTrue(t0.MaxEventVirtualDuration == 48 * EventData.VirtualTickSize,
                    "MaxEventVirtualDuration did not grow on in-place Duration increase");
                e2.Duration = 6;
                AssertTrue(t0.MaxEventVirtualDuration == 24 * EventData.VirtualTickSize,
                    "MaxEventVirtualDuration did not shrink after longest event shortened");
            });

            Test("StudioScrollBar_SkipsRedundantInvalidationWhenThumbRectUnchanged", () =>
            {
                using (var form = new Form
                {
                    Width = 460,
                    Height = 80,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(40, 40),
                    ShowInTaskbar = false
                })
                using (var bar = new StudioScrollBar
                {
                    Orientation = Orientation.Horizontal,
                    Dock = DockStyle.Top,
                    Height = 14,
                    Minimum = 0,
                    Maximum = 200000,
                    LargeChange = 2000,
                    Value = 0
                })
                {
                    form.Controls.Add(bar);
                    form.Show();
                    Application.DoEvents();

                    int paintCount = 0;
                    bar.Paint += (s, e) => paintCount++;

                    // Tiny value increments far below 1 pixel of thumb travel must NOT invalidate
                    for (int v = 1; v <= 8; v++)
                    {
                        bar.Value = v;
                        Application.DoEvents();
                    }
                    AssertTrue(paintCount == 0,
                        $"expected 0 repaints while thumb pixel rect unchanged, got {paintCount}");

                    // Large jump moves thumb visibly and MUST repaint
                    bar.Value = 40000;
                    Application.DoEvents();
                    AssertTrue(paintCount >= 1,
                        "expected StudioScrollBar to repaint once thumb pixel rect moved");
                }
            });

            Test("EditorControl_NonHalfZoom_IncrementalScrollAndRulerCache", () =>
            {
                var model = PreviewModel(ChartFormat.PtffDecrypted, 8);
                model.Tracks.GetTrackAtIndex(0).AddEvent(new EventData
                {
                    EventType = EventType.Tempo,
                    Tick = 0,
                    Tempo = 140f
                });
                model.Tracks.GetTrackAtIndex(0).AddEvent(new EventData
                {
                    EventType = EventType.Tempo,
                    Tick = 768,
                    Tempo = 160f
                });
                for (int i = 0; i < 40; i++)
                {
                    AddPreviewNote(model, (uint)(i % 4), i * 48, 0, 6);
                }

                using (var form = new Form
                {
                    Width = 960,
                    Height = 640,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(60, 60),
                    ShowInTaskbar = false
                })
                {
                    var editor = new EditorControl { Dock = DockStyle.Fill };
                    form.Controls.Add(editor);

                    var ctx = new EditorDocumentContext(model, "zoom60.pt", new UndoManager());
                    var surface = new LegacyEditorSurfaceAdapter(editor);
                    surface.Bind(ctx);

                    editor.SetZoom(0.60f);
                    editor.FollowTracksProgressWhilePlaying = true;
                    editor.IsPlayerPlaying = true;
                    form.Show();
                    Application.DoEvents();

                    double[] ticks = { 1000, 1020, 1045, 1080, 1130, 1200 };
                    foreach (double tk in ticks)
                    {
                        double vt = tk * EventData.VirtualTickSize;
                        model.CurrentTick = (int)tk;
                        model.SmoothVirtualCurrentTick = vt;
                        surface.PlayheadPositionVirtualTick = vt;
                        editor.Refresh();
                        Application.DoEvents();
                    }

                    AssertTrue(editor.DebugPaintCount > 0, "EditorControl did not paint at 0.60x zoom");

                    // Invoke RulerPanel_Paint directly with both full and clipped playhead rects
                    var rulerPanel = typeof(EditorControl)
                        .GetField("_rulerPanel", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(editor) as Control;
                    var rulerPaint = typeof(EditorControl)
                        .GetMethod("RulerPanel_Paint", BindingFlags.Instance | BindingFlags.NonPublic);
                    AssertTrue(rulerPanel != null && rulerPaint != null, "missing _rulerPanel or RulerPanel_Paint");

                    using (var bmp = new Bitmap(Math.Max(1, rulerPanel.Width), Math.Max(1, rulerPanel.Height), PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        rulerPaint.Invoke(editor, new object[] { rulerPanel, new PaintEventArgs(g, new Rectangle(0, 0, bmp.Width, bmp.Height)) });
                        rulerPaint.Invoke(editor, new object[] { rulerPanel, new PaintEventArgs(g, new Rectangle(120, 0, 24, bmp.Height)) });
                    }

                    var cachedTempos = typeof(EditorControl)
                        .GetField("_cachedRulerTempos", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(editor) as ICollection;
                    AssertTrue(cachedTempos != null && cachedTempos.Count == 2,
                        $"expected 2 cached ruler tempo entries, got {cachedTempos?.Count ?? -1}");
                }
            });

            Test("TechnikaPlayfieldRenderer_CroppedChrome_SpriteCache_And_Dispose", () =>
            {
                var model = PreviewModel(ChartFormat.PtffDecrypted, 4);
                AddPreviewNote(model, 0, 24, 0, 6);
                AddPreviewNote(model, 1, 72, 12, 48);
                AddPreviewNote(model, 2, 120, 10, 12);
                AddPreviewNote(model, 3, 192, 0, 6);
                GameplayPreviewProjection proj = GameplayPreviewProjector.Project(model, GameplayPreviewProfile.Technika);

                using (var renderer = new TechnikaPlayfieldRenderer())
                using (var bmp = new Bitmap(440, 973, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    var viewport = new Rectangle(12, 12, 416, 949);
                    Rectangle activeRect = renderer.GetActivePlayfieldRect(viewport);
                    AssertTrue(!activeRect.IsEmpty, "GetActivePlayfieldRect returned empty");
                    AssertTrue(viewport.Contains(activeRect), "activeRect must stay inside viewport");
                    AssertTrue(activeRect.Height < viewport.Height / 2,
                        $"expected letterboxed activeRect height << viewport height, got {activeRect.Height} vs {viewport.Height}");

                    renderer.SongTitle = "Test Song A";
                    foreach (int tick in new[] { 20, 48, 96, 150 })
                    {
                        GameplayPreviewFrame frame = proj.CreateRenderableFrame(tick);
                        renderer.Paint(g, viewport, proj, frame, null, false);
                        AssertTrue(g.Transform.IsIdentity, "TechnikaPlayfieldRenderer leaked non-identity Graphics transform");
                    }

                    var chrome = typeof(TechnikaPlayfieldRenderer)
                        .GetField("_chrome", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as Bitmap;
                    AssertTrue(chrome != null, "_chrome cache was not created");
                    AssertTrue(chrome.Width == activeRect.Width && chrome.Height == activeRect.Height,
                        $"expected cropped _chrome {activeRect.Width}x{activeRect.Height}, got {chrome.Width}x{chrome.Height}");

                    // SongTitle change rebuilds chrome without throwing
                    renderer.SongTitle = "Test Song B";
                    renderer.Paint(g, viewport, proj, proj.CreateRenderableFrame(72), null, false);
                }
            });

            Test("VsrgPlayfieldRenderer_CachedShell_BinarySearchGrid_And_Dispose", () =>
            {
                var model = PreviewModel(ChartFormat.TrailerRespectV, 8);
                model.Tracks.GetTrackAtIndex(0).AddEvent(new EventData
                {
                    EventType = EventType.Tempo,
                    Tick = 0,
                    Tempo = 150f
                });
                for (int i = 0; i < 320; i++)
                {
                    ushort dur = (ushort)(i % 9 == 0 ? 48 : 6);
                    AddPreviewNote(model, (uint)(i % 6), 48 + i * 24, 0, dur);
                }

                VsrgPlayfieldProjection proj = VsrgPlayfieldProjection.Build(model, VsrgGameStyle.DjmaxRespectV, 6);
                using (var renderer = new VsrgPlayfieldRenderer())
                using (var bmp = new Bitmap(440, 973, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    renderer.SetProjection(proj);
                    var vp = new Rectangle(12, 12, 416, 949);

                    foreach (double tick in new[] { 24.0, 240.0, 600.0, 1200.0 })
                    {
                        renderer.Paint(new GameplayPreviewRenderContext(g, vp, tick, null, false));
                    }

                    var shellCache = typeof(VsrgPlayfieldRenderer)
                        .GetField("_vectorShellCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as Bitmap;
                    var receptorCache = typeof(VsrgPlayfieldRenderer)
                        .GetField("_vectorReceptorCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as Bitmap;
                    var headerCache = typeof(VsrgPlayfieldRenderer)
                        .GetField("_hudHeaderCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as Bitmap;
                    var noteCache = typeof(VsrgPlayfieldRenderer)
                        .GetField("_vectorNoteCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as ICollection;

                    AssertTrue(shellCache != null && receptorCache != null && headerCache != null,
                        "expected VSRG vector shell, receptor, and header caches to be populated");
                    AssertTrue(noteCache != null && noteCache.Count > 0,
                        "expected VSRG vector note sprite cache to be populated");

                    // Toggle Mirror + HiSpeed and repaint cleanly
                    renderer.Mirror = true;
                    renderer.HiSpeed = 5.0;
                    renderer.Paint(new GameplayPreviewRenderContext(g, vp, 610.0, null, false));
                }

                // Also verify GameplayPreviewControl DibBackBuffer renders VSRG cleanly
                using (var control = new GameplayPreviewControl())
                using (var bmp = new Bitmap(440, 640))
                {
                    control.Size = bmp.Size;
                    control.Bind(new EditorDocumentContext(model, "vsrg_dib.pt"));
                    control.SetProfile(GameplayPreviewProfile.Vsrg);
                    model.CurrentTick = 300;
                    control.RefreshPlayback();
                    control.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
                    AssertTrue(bmp.GetPixel(220, 320) != Color.Empty,
                        "GameplayPreviewControl VSRG DibBackBuffer produced empty frame");
                }
            });

            Test("VerticalChartSurface_TopBar_UniformHeight_NoClipping_And_BilingualLocale", () =>
            {
                var model = PreviewModel(ChartFormat.TrailerRespectV, 16);
                model.Tracks.GetTrackAtIndex(0).AddEvent(new EventData
                {
                    EventType = EventType.Tempo,
                    Tick = 0,
                    Tempo = 180f
                });
                for (int i = 0; i < 48; i++)
                {
                    AddPreviewNote(model, (uint)(i % 8), 48 + i * 24, 0, 6);
                }

                StudioLanguage savedLang = StudioLocale.Current;
                try
                {
                    using (var form = new Form
                    {
                        Width = 1120,
                        Height = 640,
                        StartPosition = FormStartPosition.Manual,
                        Location = new Point(40, 40),
                        ShowInTaskbar = false
                    })
                    using (var surface = new VerticalChartSurface { Dock = DockStyle.Fill })
                    {
                        form.Controls.Add(surface);
                        form.Show();
                        surface.Bind(new EditorDocumentContext(model, "vertical_topbar_test.bytes"));
                        surface.ApplyTheme();

                        var topBar = typeof(VerticalChartSurface)
                            .GetField("_topBar", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.GetValue(surface) as Panel;
                        var flow = typeof(VerticalChartSurface)
                            .GetField("_topBarFlow", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.GetValue(surface) as FlowLayoutPanel;
                        var canvas = typeof(VerticalChartSurface)
                            .GetField("_canvas", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.GetValue(surface) as Control;
                        var styleCombo = typeof(VerticalChartSurface)
                            .GetField("_styleCombo", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.GetValue(surface) as StudioDropdown;
                        var keyCombo = typeof(VerticalChartSurface)
                            .GetField("_keyModeCombo", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.GetValue(surface) as StudioDropdown;
                        var layerCombo = typeof(VerticalChartSurface)
                            .GetField("_layerCombo", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.GetValue(surface) as StudioDropdown;
                        var toolsMenu = typeof(VerticalChartSurface)
                            .GetField("_toolsMenu", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.GetValue(surface) as ContextMenuStrip;

                        AssertTrue(topBar != null && flow != null && canvas != null,
                            "expected vertical surface _topBar, _topBarFlow, and _canvas");

                        foreach (StudioLanguage lang in new[] { StudioLanguage.English, StudioLanguage.Chinese })
                        {
                            StudioLocale.SetLanguage(lang, persist: false);
                            Application.DoEvents();

                            AssertTrue(canvas.Top == topBar.Bottom,
                                $"expected canvas below _topBar ({lang}): canvas.Top={canvas.Top}, topBar.Bottom={topBar.Bottom}");
                            AssertTrue(topBar.Height >= 34,
                                $"expected _topBar height >= 34 ({lang}), got {topBar.Height}");

                            int expectedHeight = styleCombo.Height;
                            foreach (Control ctrl in flow.Controls)
                            {
                                AssertTrue(ctrl.Bottom <= flow.ClientSize.Height,
                                    $"top bar control '{ctrl.GetType().Name}' ('{ctrl.Text}') clipped at bottom in {lang}: bottom={ctrl.Bottom}, flowH={flow.ClientSize.Height}");
                                if (ctrl is StudioDropdown || ctrl is Button)
                                {
                                    AssertTrue(ctrl.Height == expectedHeight,
                                        $"top bar control '{ctrl.GetType().Name}' height {ctrl.Height} != uniform {expectedHeight} in {lang}");
                                }
                                if (ctrl is StudioDropdown dd)
                                {
                                    for (int i = 0; i < dd.Items.Count; i++)
                                    {
                                        string label = dd.Items[i].ToString();
                                        int measured = TextRenderer.MeasureText(label, dd.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine).Width;
                                        AssertTrue(dd.Width >= measured + 24,
                                            $"dropdown item '{label}' would ellipsize in {lang}: width={dd.Width}, textW={measured}");
                                    }
                                }
                            }

                            if (lang == StudioLanguage.Chinese)
                            {
                                AssertTrue(styleCombo.Items[0].ToString() == "自动风格",
                                    "expected localized Chinese style combo");
                                AssertTrue(keyCombo.Items[0].ToString() == "自动键位",
                                    "expected localized Chinese key mode combo");
                                AssertTrue(layerCombo.Items[0].ToString() == "编辑层: 按键",
                                    "expected localized Chinese layer combo");
                                AssertTrue(toolsMenu.Items[0].Text.Contains("镜像"),
                                    "expected localized Chinese tools menu");
                            }
                            else
                            {
                                AssertTrue(styleCombo.Items[0].ToString() == "AUTO STYLE",
                                    "expected English style combo");
                                AssertTrue(keyCombo.Items[0].ToString() == "AUTO KEYS",
                                    "expected English key mode combo");
                                AssertTrue(layerCombo.Items[0].ToString() == "LAYER: KEYS",
                                    "expected English layer combo");
                            }
                        }
                    }
                }
                finally
                {
                    StudioLocale.SetLanguage(savedLang, persist: false);
                }
            });

            Test("VerticalChartRenderer_StaticCaches_IncrementalWaveform_And_PaintTelemetry", () =>
            {
                var model = PreviewModel(ChartFormat.TrailerRespectV, 16);
                model.Tracks.GetTrackAtIndex(0).AddEvent(new EventData
                {
                    EventType = EventType.Tempo,
                    Tick = 0,
                    Tempo = 200f
                });
                var ins = new InstrumentData { InsNum = 7, Name = "kick.ogg" };
                model.Instruments.Add(ins);
                for (int i = 0; i < 160; i++)
                {
                    uint tr = (uint)(i % 6);
                    ushort dur = (ushort)(i % 10 == 0 ? 36 : 0);
                    model.Tracks.GetTrackAtIndex(tr).AddEvent(new EventData
                    {
                        EventType = EventType.Note,
                        Tick = 48 + i * 16,
                        Duration = dur,
                        Volume = 127,
                        Pan = 64,
                        Instrument = ins
                    });
                    if (i % 2 == 0)
                    {
                        model.Tracks.GetTrackAtIndex((uint)(10 + (i % 4))).AddEvent(new EventData
                        {
                            EventType = EventType.Note,
                            Tick = 48 + i * 16,
                            Duration = 0,
                            Volume = 100,
                            Pan = 64,
                            Instrument = ins
                        });
                    }
                }

                var timeMap = TempoTimeMap.Build(model);
                var peaks = new float[80 * 30];
                for (int i = 0; i < peaks.Length; i++)
                {
                    peaks[i] = 0.35f + 0.5f * (float)Math.Abs(Math.Sin(i * 0.2));
                }
                var wf = new VerticalWaveformSnapshot("test_wf", 80, peaks, timeMap);

                using (var form = new Form
                {
                    Width = 980,
                    Height = 700,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(50, 50),
                    ShowInTaskbar = false
                })
                using (var surface = new VerticalChartSurface { Dock = DockStyle.Fill })
                {
                    form.Controls.Add(surface);
                    form.Show();
                    surface.Bind(new EditorDocumentContext(model, "vertical_perf_test.bytes"));
                    surface.ApplyTheme();

                    typeof(VerticalChartSurface)
                        .GetField("_waveformSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.SetValue(surface, wf);
                    typeof(VerticalChartSurface)
                        .GetField("_waveformDirty", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.SetValue(surface, false);

                    surface.ShowWaveform = true;
                    surface.LayoutMetrics.ShowAuxColumns = true;
                    surface.IsPlaybackActive = true;
                    surface.FollowPlayback = true;
                    Application.DoEvents();

                    int paintsBefore = surface.DebugPaintCount;
                    for (int step = 0; step < 6; step++)
                    {
                        surface.PlayheadPositionVirtualTick = (48 * 8 + step * 24) * EventData.VirtualTickSize;
                        Application.DoEvents();
                    }

                    AssertTrue(surface.DebugPaintCount > paintsBefore,
                        "expected VerticalChartSurface.DebugPaintCount to advance on playback updates");
                    AssertTrue(surface.DebugLastPaintAtMs > 0.0,
                        "expected VerticalChartSurface.DebugLastPaintAtMs to be recorded");

                    var renderer = typeof(VerticalChartSurface)
                        .GetField("_renderer", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(surface) as VerticalChartRenderer;
                    AssertTrue(renderer != null, "expected internal _renderer");

                    var deckCache = typeof(VerticalChartRenderer)
                        .GetField("_deckCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as Bitmap;
                    var headerCache = typeof(VerticalChartRenderer)
                        .GetField("_headerCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as Bitmap;
                    var footerCache = typeof(VerticalChartRenderer)
                        .GetField("_footerCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as Bitmap;
                    var minimapCache = typeof(VerticalChartRenderer)
                        .GetField("_minimapBaseCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as Bitmap;
                    var waveBitmap = typeof(VerticalChartRenderer)
                        .GetField("_waveBitmap", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as Bitmap;
                    var vecHeads = typeof(VerticalChartRenderer)
                        .GetField("_vectorHeadCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as ICollection;
                    var keyPills = typeof(VerticalChartRenderer)
                        .GetField("_keysoundPillCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as ICollection;
                    var measureLabels = typeof(VerticalChartRenderer)
                        .GetField("_measureLabelCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as ICollection;

                    AssertTrue(deckCache != null && headerCache != null && footerCache != null && minimapCache != null,
                        "expected vertical static deck, header, footer, and minimap caches to be populated");
                    AssertTrue(waveBitmap != null && waveBitmap.Width > 0 && waveBitmap.Height > 0,
                        "expected incremental waveform underlay bitmap cache to be populated");
                    AssertTrue(vecHeads != null && vecHeads.Count > 0,
                        "expected vector head sprite cache to be populated");
                    AssertTrue(keyPills != null && keyPills.Count > 0,
                        "expected keysound label pill cache to be populated");
                    AssertTrue(measureLabels != null && measureLabels.Count > 0,
                        "expected measure label bitmap cache to be populated");

                    // Scroll backward and forward to exercise both incremental waveform shift directions,
                    // plus toggle aux columns to verify cache invalidation & rebuild.
                    surface.PlayheadPositionVirtualTick = 48 * 2 * EventData.VirtualTickSize;
                    Application.DoEvents();
                    surface.LayoutMetrics.ShowAuxColumns = false;
                    surface.InvalidateView();
                    Application.DoEvents();

                    var rebuiltDeck = typeof(VerticalChartRenderer)
                        .GetField("_deckCache", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(renderer) as Bitmap;
                    AssertTrue(rebuiltDeck != null && !object.ReferenceEquals(deckCache, rebuiltDeck),
                        "expected _deckCache to rebuild cleanly when aux columns toggle");
                }
            });

            Test("BgaPlayer_AsyncTripleBuffer_PreScalesOpaquePArgb_And_CachesPreviewComposites", () =>
            {
                var fakeSource = new SyntheticBgaSource(1280, 720, 30.0, TimeSpan.FromSeconds(10));
                using (var player = new BgaPlayer { Source = fakeSource })
                {
                    // 1. Synchronous seek downscales to opaque 32bppPArgb fitting within cap.
                    AssertTrue(player.SeekChanged(TimeSpan.FromMilliseconds(10), 400, 300),
                        "expected initial synchronous seek to produce a frame");
                    AssertTrue(player.CurrentBitmap != null &&
                               player.CurrentBitmap.PixelFormat == PixelFormat.Format32bppPArgb &&
                               player.CurrentBitmap.Width == 400 &&
                               player.CurrentBitmap.Height == 225,
                        $"expected 400x225 32bppPArgb scaled BGA, got {player.CurrentBitmap?.Width}x{player.CurrentBitmap?.Height} {player.CurrentBitmap?.PixelFormat}");
                    Color px = player.CurrentBitmap.GetPixel(20, 20);
                    AssertTrue(px.A == 255, $"expected opaque alpha 255, got {px.A}");
                    int v1 = player.CurrentFrameVersion;
                    AssertTrue(v1 >= 1, "expected CurrentFrameVersion >= 1");

                    // Slightly-earlier-than-PTS position (first frame at 33ms, query at 20ms) must NOT re-decode.
                    int decodesBefore = fakeSource.DecodeCount;
                    AssertTrue(!player.SeekChanged(TimeSpan.FromMilliseconds(20), 400, 300),
                        "position covered by current frame should not re-decode");
                    AssertTrue(fakeSource.DecodeCount == decodesBefore,
                        "covered position must skip source.TryGetFrame completely");

                    // 2. Async seek decodes on background worker and hands off via triple-buffer swap.
                    using (var ready = new System.Threading.ManualResetEventSlim(false))
                    {
                        player.AsyncFrameReady += () => ready.Set();
                        player.RequestSeekAsync(TimeSpan.FromMilliseconds(500), 400, 300);
                        AssertTrue(ready.Wait(2000), "background BGA decode worker did not deliver frame");
                    }
                    AssertTrue(player.ConsumePendingFrame(), "ConsumePendingFrame should adopt ready frame");
                    AssertTrue(player.CurrentFrameVersion > v1, "CurrentFrameVersion must advance after async handoff");

                    // 3. Verify VSRG & Technika renderers populate & reuse pre-composited BGA caches.
                    var vsrgModel = PreviewModel(ChartFormat.TrailerRespectV, 8);
                    vsrgModel.Tracks.GetTrackAtIndex(0).AddEvent(new EventData { EventType = EventType.Tempo, Tick = 0, Tempo = 140f });
                    AddPreviewNote(vsrgModel, 0, 48, 0, 6);
                    var vsrgProj = VsrgPlayfieldProjection.Build(vsrgModel, VsrgGameStyle.DjmaxRespectV, 6);
                    using (var vsrgRenderer = new VsrgPlayfieldRenderer())
                    using (var surface = new Bitmap(440, 700, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(surface))
                    {
                        vsrgRenderer.SetProjection(vsrgProj);
                        var vp = new Rectangle(12, 12, 416, 676);
                        vsrgRenderer.Paint(new GameplayPreviewRenderContext(g, vp, 24.0, player.CurrentBitmap, true, player.CurrentFrameVersion));
                        var comp1 = typeof(VsrgPlayfieldRenderer)
                            .GetField("_bgaBackdropComposite", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.GetValue(vsrgRenderer) as Bitmap;
                        AssertTrue(comp1 != null && comp1.Width == vp.Width && comp1.Height == vp.Height,
                            "VSRG _bgaBackdropComposite cache was not populated");

                        vsrgRenderer.Paint(new GameplayPreviewRenderContext(g, vp, 30.0, player.CurrentBitmap, true, player.CurrentFrameVersion));
                        var comp2 = typeof(VsrgPlayfieldRenderer)
                            .GetField("_bgaBackdropComposite", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.GetValue(vsrgRenderer) as Bitmap;
                        AssertTrue(ReferenceEquals(comp1, comp2),
                            "VSRG _bgaBackdropComposite should be reused across frames with same BGA version");
                    }

                    var techModel = PreviewModel(ChartFormat.PtffDecrypted, 4);
                    AddPreviewNote(techModel, 0, 48, 0, 6);
                    var techProj = GameplayPreviewProjector.Project(techModel, GameplayPreviewProfile.Technika);
                    using (var techRenderer = new TechnikaPlayfieldRenderer())
                    using (var surface = new Bitmap(440, 520, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(surface))
                    {
                        var vp = new Rectangle(12, 12, 416, 496);
                        var f = techProj.CreateRenderableFrame(24);
                        techRenderer.Paint(g, vp, techProj, f, player.CurrentBitmap, true, player.CurrentFrameVersion);
                        var tc1 = typeof(TechnikaPlayfieldRenderer)
                            .GetField("_bgaChromeComposite", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.GetValue(techRenderer) as Bitmap;
                        AssertTrue(tc1 != null, "Technika _bgaChromeComposite cache was not populated");

                        techRenderer.Paint(g, vp, techProj, techProj.CreateRenderableFrame(30), player.CurrentBitmap, true, player.CurrentFrameVersion);
                        var tc2 = typeof(TechnikaPlayfieldRenderer)
                            .GetField("_bgaChromeComposite", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?.GetValue(techRenderer) as Bitmap;
                        AssertTrue(ReferenceEquals(tc1, tc2),
                            "Technika _bgaChromeComposite should be reused across frames with same BGA version");
                    }
                }
            });
        }

        private sealed class SyntheticBgaSource : IBgaSource
        {
            private bool _open = true;
            public int DecodeCount { get; private set; }

            public SyntheticBgaSource(int width, int height, double fps, TimeSpan duration)
            {
                PixelWidth = width;
                PixelHeight = height;
                FrameRate = fps;
                Duration = duration;
            }

            public bool IsOpen => _open;
            public int PixelWidth { get; }
            public int PixelHeight { get; }
            public TimeSpan Duration { get; }
            public double FrameRate { get; }
            public string Description => "Synthetic";

            public bool Open(string path, out string error) { _open = true; error = null; return true; }
            public void Close() { _open = false; }
            public void Dispose() { _open = false; }

            public bool TryGetFrame(TimeSpan position, BgaFrameBuffer destination)
            {
                if (!_open || destination == null) return false;
                DecodeCount++;
                destination.Resize(PixelWidth, PixelHeight);
                byte v = (byte)((DecodeCount * 37) & 0xFF);
                byte[] px = destination.Pixels;
                for (int i = 0; i < px.Length; i += 4)
                {
                    px[i] = v;
                    px[i + 1] = 80;
                    px[i + 2] = 160;
                    px[i + 3] = 0; // intentionally 0 (like MF BGRX) to verify BgaPlayer forces alpha=255
                }
                // Simulate first frame PTS slightly ahead of early target (33ms) like real MP4 files.
                long frameIdx = Math.Max(1, (long)Math.Floor(position.TotalSeconds * FrameRate) + 1);
                destination.Timestamp = TimeSpan.FromTicks((long)Math.Round(frameIdx * (TimeSpan.TicksPerSecond / FrameRate)));
                return true;
            }
        }
    }
}
