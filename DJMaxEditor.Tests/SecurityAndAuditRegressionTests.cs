using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.Controls.Editor.Renderers;
using DJMaxEditor.Controls.Editor.Renderers.Events;
using DJMaxEditor.DJMax;
using DJMaxEditor.Editor;
using DJMaxEditor.Editor.Commands;
using DJMaxEditor.Files;
using DJMaxEditor.Files.bms;
using DJMaxEditor.Files.bytes;
using DJMaxEditor.Files.Cyclon;
using DJMaxEditor.Files.FormatDetection;
using DJMaxEditor.Files.pt;
using DJMaxEditor.Files.Tech;
using DJMaxEditor.Preview;
using DJMaxEditor.PropertyLayer;
using DJMaxEditor.UI;
using DJMaxEditor.Undo.Action;
using DJMaxEditor.Video;

namespace DJMaxEditor.Tests
{
    internal static partial class Program
    {
        private static void RunSecurityAndAuditRegressionTests()
        {
            Test("Audit_SafeChartPath_BlocksTraversalUncAdsAndAllowsNestedRelative", () =>
            {
                string root = Path.Combine(
                    Path.GetTempPath(), "djme_safepath_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.Combine(root, "sub"));
                try
                {
                    string resolved;
                    AssertTrue(
                        SafeChartPath.TryResolveContainedPath(root, "sub/kick.ogg", out resolved) &&
                        resolved.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase),
                        "valid nested relative path should resolve inside base directory");

                    string[] hostile = new[]
                    {
                        "../secret.ogg",
                        "..\\secret.ogg",
                        "sub/../../secret.ogg",
                        @"C:\Windows\win.ini",
                        @"C:relative.ogg",
                        @"\\evil-server\share\leak.ogg",
                        "//evil-server/share/leak.ogg",
                        "kick.ogg:hiddenstream",
                        "bad\0name.ogg",
                        "bad\nname.ogg"
                    };

                    foreach (string entry in hostile)
                    {
                        AssertTrue(
                            !SafeChartPath.TryResolveContainedPath(root, entry, out resolved),
                            "hostile path must be rejected: " + entry);
                    }
                }
                finally
                {
                    try { Directory.Delete(root, true); } catch { }
                }
            });

            Test("Audit_RenameActions_MergeSameTargetAndPreserveUndoChain", () =>
            {
                var undo = new UndoManager();
                var track = new TrackData(0) { TrackName = "Original" };
                var note = new EventData { EventType = EventType.Note, VirtualTick = 12, TrackId = 0 };
                track.AddEvent(note);

                var model = new PlayerData();
                model.Tracks.AddTrack(track);

                undo.ExecAction(new RenameTrackAction(track, "First"));
                undo.ExecAction(new RenameTrackAction(track, "Second"));
                undo.ExecAction(new MoveEventAction(model, new List<EventData> { note }, 0, 12));

                AssertTrue(track.TrackName == "Second", "merged track name should be Second");
                AssertTrue(note.VirtualTick == 24, "note should have moved to 24");

                // MoveEventAction must not have been swallowed by RenameTrackAction.CanMerge.
                undo.Undo();
                AssertTrue(note.VirtualTick == 12, "first undo must revert the move");
                AssertTrue(track.TrackName == "Second", "first undo must not revert the rename");

                // The two consecutive renames of the same track merged into one entry.
                undo.Undo();
                AssertTrue(track.TrackName == "Original", "second undo must restore Original track name");

                // Same verification for RenameInstrumentEventAction.
                var ins = new InstrumentData { InsNum = 1, Name = "kick.ogg" };
                undo.ExecAction(new RenameInstrumentEventAction(ins, "kick_a.ogg"));
                undo.ExecAction(new RenameInstrumentEventAction(ins, "kick_b.ogg"));
                undo.ExecAction(new MoveEventAction(model, new List<EventData> { note }, 0, 6));

                undo.Undo();
                AssertTrue(note.VirtualTick == 12, "move after instrument rename must undo cleanly");
                AssertTrue(ins.Name == "kick_b.ogg", "instrument rename should still be applied");

                undo.Undo();
                AssertTrue(ins.Name == "kick.ogg", "merged instrument rename must restore original name");
            });

            Test("Audit_TracksList_EmptyMaxTickEventRemovedClearAndVirtualTickOrder", () =>
            {
                var tracks = new TracksList();
                AssertTrue(tracks.MaxTick == 0, "empty TracksList.MaxTick must return 0");

                var track = new TrackData(0);
                tracks.AddTrack(track);

                int removedCount = 0;
                tracks.EventRemoved += (s, e) => removedCount++;

                var laterSubTick = new EventData { EventType = EventType.Note, VirtualTick = 15, TrackId = 0 };
                var earlierSubTick = new EventData { EventType = EventType.Note, VirtualTick = 13, TrackId = 0 };
                track.AddEvent(laterSubTick);
                track.AddEvent(earlierSubTick);

                // Both have Tick == 2, so ordering by VirtualTick must put 13 before 15.
                AssertTrue(track.Events.First() == earlierSubTick,
                    "TrackData.Events must order same-Tick notes by VirtualTick");
                AssertTrue(tracks.Events.Length == 2 && tracks.Events[0] == earlierSubTick,
                    "TracksList.Events must reflect sorted events");

                track.RemoveEvent(earlierSubTick);
                AssertTrue(removedCount == 1, "TracksList.EventRemoved must fire on removal");
                AssertTrue(tracks.Events.Length == 1, "TracksList.Events must update after removal");

                tracks.Clear();
                AssertTrue(tracks.Count == 0 && tracks.Events.Length == 0 && tracks.MaxTick == 0,
                    "TracksList.Clear must reset tracks, events cache, and MaxTick");
            });

            Test("Audit_MoveEventAction_RejectsMultiStepOutOfBoundsAtomically", () =>
            {
                var model = new PlayerData();
                model.Tracks.AddTrack(new TrackData(0));
                model.Tracks.AddTrack(new TrackData(1));

                var ev0 = new EventData { EventType = EventType.Note, VirtualTick = 12, TrackId = 0 };
                var ev1 = new EventData { EventType = EventType.Note, VirtualTick = 24, TrackId = 1 };
                model.Tracks.GetTrackAtIndex(0).AddEvent(ev0);
                model.Tracks.GetTrackAtIndex(1).AddEvent(ev1);

                var undo = new UndoManager();
                var action = new MoveEventAction(model, new List<EventData> { ev0, ev1 }, 1, 0);
                undo.ExecAction(action);
                AssertTrue(!undo.CanUndo, "moving ev1 past last track must fail atomically without polluting Undo");
                AssertTrue(ev0.TrackId == 0 && ev1.TrackId == 1,
                    "failed move must leave original track IDs untouched");
                AssertTrue(model.Tracks.GetTrackAtIndex(0).Events.Contains(ev0) &&
                    model.Tracks.GetTrackAtIndex(1).Events.Contains(ev1),
                    "failed move must not drop events from their tracks");

                var negAction = new MoveEventAction(model, new List<EventData> { ev0, ev1 }, 0, -18);
                undo.ExecAction(negAction);
                AssertTrue(!undo.CanUndo, "moving ev0 to negative VirtualTick must fail atomically without polluting Undo");
                AssertTrue(ev0.VirtualTick == 12 && ev1.VirtualTick == 24,
                    "failed negative move must not mutate any event");
            });

            Test("Audit_Clipboard_ReadOnlyRefusesWithoutMutatingInstrumentsAndUndoRemovesAddedInstruments", () =>
            {
                var srcModel = new PlayerData();
                srcModel.Tracks.AddTrack(new TrackData(0));
                var srcIns = new InstrumentData { InsNum = 1, Name = "snare.ogg" };
                srcModel.Instruments.Add(srcIns);
                var srcNote = new EventData
                {
                    EventType = EventType.Note,
                    VirtualTick = 12,
                    TrackId = 0,
                    Instrument = srcIns
                };
                srcModel.Tracks.GetTrackAtIndex(0).AddEvent(srcNote);

                var srcCtx = new EditorDocumentContext(srcModel, "src.pt");
                srcCtx.Selection.Replace(new[] { srcNote });
                AssertTrue(srcCtx.Clipboard.CopySelection(), "copy from source should succeed");

                var roModel = new PlayerData { IsReadOnly = true };
                roModel.Tracks.AddTrack(new TrackData(0));
                var roCtx = new EditorDocumentContext(roModel, "ro.pt");
                AssertTrue(roCtx.Clipboard.PasteAt(24).Count == 0,
                    "paste into read-only document must be rejected");
                AssertTrue(roModel.Instruments.Count == 0,
                    "rejected read-only paste must not pollute Instruments list");

                var dstModel = new PlayerData();
                dstModel.Tracks.AddTrack(new TrackData(0));
                var dstUndo = new UndoManager();
                var dstCtx = new EditorDocumentContext(dstModel, "dst.pt", dstUndo);
                AssertTrue(dstCtx.Clipboard.PasteAt(24).Count == 1,
                    "paste into writable document should succeed");
                AssertTrue(dstModel.Instruments.Any(i => i.Name == "snare.ogg"),
                    "paste should add missing instrument");

                dstUndo.Undo();
                AssertTrue(!dstModel.Instruments.Any(i => i.Name == "snare.ogg"),
                    "undo of paste must remove instruments newly added by that paste");
            });

            Test("Audit_Player_DrainsMaxTickWithoutRefiringTickZeroAndGuardsInvalidTempo", () =>
            {
                var model = new PlayerData
                {
                    TickPerMinute = 48,
                    Tempo = 120f
                };
                var track = new TrackData(0);
                model.Tracks.AddTrack(track);

                var ins0 = new InstrumentData { InsNum = 1, Name = "start.ogg" };
                var insEnd = new InstrumentData { InsNum = 2, Name = "end.ogg" };
                model.Instruments.Add(ins0);
                model.Instruments.Add(insEnd);

                track.AddEvent(new EventData { EventType = EventType.Note, Tick = 0, TrackId = 0, Instrument = ins0 });
                track.AddEvent(new EventData { EventType = EventType.Note, Tick = 10, TrackId = 0, Instrument = insEnd });

                var firedIds = new List<ushort>();
                var player = new Player();
                player.LoadPlayerData(model);
                player.OnEvent += (ev, trk, typ, pan) =>
                {
                    if (typ == EventType.Note && ev.Instrument != null)
                    {
                        firedIds.Add(ev.Instrument.InsNum);
                    }
                };

                player.SetTempo(0f);
                player.SetTempo(float.NaN);
                player.SetTempo(float.PositiveInfinity);
                var tempoField = typeof(Player).GetField("m_curTempo", BindingFlags.Instance | BindingFlags.NonPublic);
                float curTempo = (float)tempoField.GetValue(player);
                AssertTrue(curTempo > 0f && !float.IsNaN(curTempo) && !float.IsInfinity(curTempo),
                    "SetTempo must reject zero/NaN/Infinity and keep a positive finite tempo");

                player.Play(0);
                // Pump time past MaxTick (10 ticks at 120 BPM / 48 tpb ~= 104 ms).
                Thread.Sleep(250);
                player.Update();

                int startPlays = firedIds.Count(id => id == ins0.InsNum);
                int endPlays = firedIds.Count(id => id == insEnd.InsNum);
                AssertTrue(startPlays == 1,
                    $"tick-0 note must fire exactly once (no refire on end-of-chart reset), got {startPlays}");
                AssertTrue(endPlays == 1,
                    $"MaxTick note must be drained before Reset(), got {endPlays}");
                AssertTrue(player.IsStopped, "player should stop after reaching MaxTick");
            });

            Test("Audit_PtSaveAndOpen_RoundTripsNullLongNamesAndOfflineEncryption", () =>
            {
                string tmpPlain = Path.Combine(Path.GetTempPath(), "djme_pt_plain_" + Guid.NewGuid().ToString("N") + ".pt");
                string tmpEnc = Path.Combine(Path.GetTempPath(), "djme_pt_enc_" + Guid.NewGuid().ToString("N") + ".pt");
                try
                {
                    var model = new PlayerData { Version = 1, TickPerMinute = 192, Tempo = 135f };
                    var ins = new InstrumentData
                    {
                        InsNum = 1,
                        Name = new string('a', 90) + ".ogg" // exceeds 64-byte fixed ASCII slot
                    };
                    model.Instruments.Add(ins);
                    var track = new TrackData(0) { TrackName = null }; // null track name must not NRE
                    track.AddEvent(new EventData
                    {
                        EventType = EventType.Note,
                        Tick = 24,
                        Duration = 12,
                        TrackId = 0,
                        Instrument = ins,
                        Vel = 120,
                        Pan = 64
                    });
                    model.Tracks.AddTrack(track);

                    var saver = new PTSaveFile { EncryptFile = false };
                    AssertTrue(saver.Save(tmpPlain, model), "plaintext PT save should succeed");

                    var opener = new PTOpenFile();
                    PlayerData loaded;
                    AssertTrue(opener.Open(tmpPlain, out loaded), "plaintext PT reload should succeed");
                    AssertTrue(loaded.Instruments.Count >= 1 && loaded.Instruments[0].Name.Length <= 64,
                        "saved instrument name must fit safely within 64 bytes");
                    AssertTrue(loaded.Tracks.Events.Any(e => e.EventType == EventType.Note && e.Tick == 24),
                        "saved note event must round-trip cleanly");

                    // Offline encrypted save + PtCodec decrypt + OpenFromBytes (no network).
                    PTFile.OnlineAttemptCount = 0;
                    saver.EncryptFile = true;
                    AssertTrue(saver.Save(tmpEnc, model), "offline encrypted PT save should succeed");
                    AssertTrue(PTFile.OnlineAttemptCount == 0, "encrypted PT save must remain completely offline");

                    byte[] encryptedBytes = File.ReadAllBytes(tmpEnc);
                    AssertFormat(ChartFormatDetector.Detect(encryptedBytes, ".pt"), ChartFormat.PtffEncryptedTechnika);
                    byte[] decryptedBytes = PtCodec.Decrypt(encryptedBytes);
                    PlayerData decryptedModel;
                    AssertTrue(opener.OpenFromBytes(tmpEnc, decryptedBytes, true, out decryptedModel),
                        "offline encrypted PT must decrypt and open via OpenFromBytes");
                    AssertTrue(decryptedModel.Tracks.Events.Any(e => e.EventType == EventType.Note && e.Tick == 24),
                        "decrypted PT note must survive offline round-trip");
                }
                finally
                {
                    try { File.Delete(tmpPlain); } catch { }
                    try { File.Delete(tmpEnc); } catch { }
                }
            });

            Test("Audit_CyclonXml_RejectsDtdXxeAndOversizedTrackCount", () =>
            {
                string tmpXxe = Path.Combine(Path.GetTempPath(), "djme_xxe_" + Guid.NewGuid().ToString("N") + ".xml");
                string tmpTracks = Path.Combine(Path.GetTempPath(), "djme_tracks_" + Guid.NewGuid().ToString("N") + ".xml");
                try
                {
                    File.WriteAllText(tmpXxe,
                        "<?xml version=\"1.0\"?><!DOCTYPE root [<!ENTITY xxe SYSTEM \"file:///C:/Windows/win.ini\">]>" +
                        "<root><header><songinfo bpm=\"120\" tpm=\"192\" track_cnt=\"1\" /></header></root>",
                        Encoding.UTF8);
                    File.WriteAllText(tmpTracks,
                        "<?xml version=\"1.0\"?><root><header><songinfo bpm=\"120\" tpm=\"192\" track_cnt=\"65536\" /></header></root>",
                        Encoding.UTF8);

                    var loader = new CyclonXmlOpenFile();
                    PlayerData pd;
                    AssertThrowsAny(() => loader.Open(tmpXxe, out pd));
                    AssertThrows(ChartLoadError.InvalidCount, () => loader.Open(tmpTracks, out pd));
                }
                finally
                {
                    try { File.Delete(tmpXxe); } catch { }
                    try { File.Delete(tmpTracks); } catch { }
                }
            });

            Test("Audit_TechSerializer_PreservesEditedInitBpmAndNonRoundTripPanDragCurves", () =>
            {
                // Non-round-tripping pan (-98 -> model byte 1 -> -98.425) + curved Bezier handles
                // must survive save verbatim, and editing InitBpmTempoAttribute must update initBpm.
                const string sourceTech = @"{
                    ""version"": ""3"",
                    ""trackMetadata"": { ""guid"": ""audit-1"", ""title"": ""AuditTest"", ""artist"": ""Tester"" },
                    ""patterns"": [{
                        ""patternMetadata"": { ""guid"": ""pat-1"", ""patternName"": ""NM"", ""level"": 3, ""controlScheme"": 0, ""playableLanes"": 4, ""bps"": 4, ""initBpm"": 120.0 },
                        ""packedNotes"": [],
                        ""packedHoldNotes"": [],
                        ""packedDragNotes"": [
                            { ""packedNote"": ""E|Drag|240|0|100|-98|0|drag.ogg"", ""packedNodes"": [ ""0|0|0|0|60|0.5"", ""240|1|-60|-0.5|0|0"" ] }
                        ],
                        ""bpmEvents"": []
                    }]
                }";

                PlayerData pd = TechmaniaChartSerializer.Parse(Encoding.UTF8.GetBytes(sourceTech), 0);
                EventData initTempo = pd.Tracks.Events.FirstOrDefault(
                    e => e.EventType == EventType.Tempo &&
                         e.Attribute == TechmaniaChartSerializer.InitBpmTempoAttribute);
                AssertTrue(initTempo != null, "parsed .tech must contain InitBpmTempoAttribute event");
                initTempo.Tempo = 155.5f;

                string saved = TechmaniaChartSerializer.Serialize(pd);
                AssertTrue(saved.Contains("155.5"), "edited initBpm must be serialized into patternMetadata.initBpm");
                AssertTrue(saved.Contains("0|0|0|0|60|0.5"),
                    "curved drag Bezier handles must be preserved verbatim despite non-round-tripping pan");
            });

            Test("Audit_BmsSerializer_Measure999RoundTripAndRejectsNaNInfinity", () =>
            {
                string bms999 = "#TITLE M999\n#BPM 120\n#WAV01 kick.ogg\n#99911:01\n";
                PlayerData pd = BmsChartSerializer.Parse(bms999);
                AssertTrue(pd.Tracks.Events.Any(e => e.EventType == EventType.Note),
                    "measure 999 note must import cleanly");
                string exported = BmsChartSerializer.Serialize(pd);
                AssertTrue(exported.Contains("#999"), "measure 999 must export without off-by-one drop");

                AssertThrows(ChartLoadError.MalformedHeader, () =>
                    BmsChartSerializer.Parse("#BPM NaN\n#00111:01\n"));
                AssertThrows(ChartLoadError.MalformedHeader, () =>
                    BmsChartSerializer.Parse("#BPM 120\n#00102:Infinity\n"));
                AssertThrows(ChartLoadError.MalformedHeader, () =>
                    BmsChartSerializer.Parse("#BPM 120\n#00102:99999\n"));
            });

            Test("Audit_ChartFormatDetector_Over1MbWhitespaceDoesNotThrow", () =>
            {
                byte[] whitespace = new byte[(1024 * 1024) + 64];
                for (int i = 0; i < whitespace.Length; i++)
                {
                    whitespace[i] = (byte)' ';
                }
                FormatDetectionResult result = ChartFormatDetector.Detect(whitespace);
                AssertTrue(result != null, "detector must return a non-null result on >1MB whitespace");
            });

            Test("Audit_GameplayPreview_ClosedEndRepeatEmitsNoFalseUnclosedDiagnostic", () =>
            {
                PlayerData model = PreviewModel(ChartFormat.PtffDecrypted, 4);
                AddPreviewNote(model, 0, 24, 10, 6); // RepeatHead
                AddPreviewNote(model, 0, 48, 11, 6); // Repeat (closing marker at end of lane)

                GameplayPreviewProjection chart =
                    GameplayPreviewProjector.Project(model, GameplayPreviewProfile.Technika);
                AssertTrue(!chart.Diagnostics.Any(d => d.IndexOf("Unclosed repeat", StringComparison.OrdinalIgnoreCase) >= 0),
                    "properly closed repeat series at end of lane must not emit Unclosed repeat diagnostic");
            });

            Test("Audit_TechnikaNoteArt_NoCacheCollisionAcrossNoteKindsAndSizes", () =>
            {
                MethodInfo scaledMethod = typeof(TechnikaNoteArt).GetMethod(
                    "ScaledImageFor",
                    BindingFlags.Static | BindingFlags.NonPublic);
                AssertTrue(scaledMethod != null, "TechnikaNoteArt.ScaledImageFor should exist");

                // Previously (kind << 6) | size collided for sizes >= 64 (e.g. Basic@70 vs ChainHead@6).
                var imgBasic = (Image)scaledMethod.Invoke(null, new object[] { TechnikaNoteKind.Basic, 70 });
                var imgChain = (Image)scaledMethod.Invoke(null, new object[] { TechnikaNoteKind.ChainHead, 6 });
                AssertTrue(imgBasic != null && imgChain != null, "both scaled images should render");
                AssertTrue(!object.ReferenceEquals(imgBasic, imgChain),
                    "different note kinds/sizes must never collide in TechnikaNoteArt cache");
                AssertTrue(imgBasic.Width == 70 && imgChain.Width == 6,
                    "cached image dimensions must match requested sizes");
            });

            Test("Audit_StudioCommandRegistry_KeysNoneNeverTriggersCommand", () =>
            {
                var registry = new StudioCommandRegistry();
                bool ran = false;
                registry.Register(new StudioCommand(
                    "audit.unassigned",
                    "Unassigned Command",
                    "Audit",
                    Keys.None,
                    StudioCommandContext.Global,
                    () => true,
                    () => string.Empty,
                    () => { ran = true; }));

                string reason;
                AssertTrue(!registry.TryExecuteShortcut(Keys.None, StudioCommandContext.Global, out reason),
                    "Keys.None must never trigger a command");
                AssertTrue(!ran, "command with Keys.None shortcut must not execute");
            });

            Test("Audit_BgaSourceResolver_QuoteEscapesTrailingBackslashesAndRejectsControlChars", () =>
            {
                AssertTrue(BgaSourceResolver.Quote(@"C:\dir\") == "\"C:\\dir\\\\\"",
                    "trailing backslash before closing quote must be doubled");
                AssertTrue(BgaSourceResolver.Quote(@"a\""b") == "\"a\\\\\\\"b\"",
                    "backslashes before embedded quotes must be doubled per CommandLineToArgvW");

                bool rejectedNewline = false;
                try { BgaSourceResolver.Quote("bad\narg"); }
                catch (ArgumentException) { rejectedNewline = true; }
                AssertTrue(rejectedNewline, "Quote must reject newline control characters");

                bool rejectedNull = false;
                try { BgaSourceResolver.Quote("bad\0arg"); }
                catch (ArgumentException) { rejectedNull = true; }
                AssertTrue(rejectedNull, "Quote must reject NUL control characters");
            });

            Test("Audit_BgaFrameBuffer_ResizePreservesStateOnOverflowAndInvalidDimensions", () =>
            {
                var buf = new BgaFrameBuffer();
                buf.Resize(8, 6);
                AssertTrue(buf.Width == 8 && buf.Height == 6 && buf.Stride == 32 && buf.Pixels.Length == 192,
                    "valid Resize should allocate exact BGRA32 buffer");

                buf.Resize(-1, 10);
                buf.Resize(BgaFrameBuffer.MaxDimension + 1, 10);
                buf.Resize(int.MaxValue, int.MaxValue);
                AssertTrue(buf.Width == 8 && buf.Height == 6 && buf.Pixels.Length == 192,
                    "invalid or overflowing Resize calls must leave prior valid buffer intact");
            });

            Test("Audit_StudioDropdown_EditableToggleShowsAndHidesEditor", () =>
            {
                using (var dd = new StudioDropdown())
                {
                    dd.Items.AddRange(new object[] { "kick.ogg", "snare.ogg", "synth.ogg" });
                    dd.Editable = true;
                    var editorField = typeof(StudioDropdown).GetField("_editor", BindingFlags.Instance | BindingFlags.NonPublic);
                    var editor = (TextBox)editorField.GetValue(dd);
                    AssertTrue(editor != null && editor.Visible, "Editable = true must show embedded editor");

                    dd.Editable = false;
                    AssertTrue(!editor.Visible, "Editable = false must hide embedded editor");

                    dd.Editable = true;
                    AssertTrue(editor.Visible, "toggling Editable back to true must re-show editor");
                }
            });

            Test("Audit_PropertiesLayer_ClampsTickOverflowAndOmitsVolumeFromMultiNote", () =>
            {
                var ev = new EventData { EventType = EventType.Note, VirtualTick = 12 };
                var layer = new NoteEventPropertiesLayer(ev);
                layer.Position = int.MaxValue;
                AssertTrue(ev.Tick == PlayerData.MaxSafeTick && ev.VirtualTick > 0,
                    "Position setter must clamp large ticks instead of overflowing to negative");

                layer.Position = -50;
                AssertTrue(ev.Tick == 0 && ev.VirtualTick == 0,
                    "Position setter must clamp negative ticks to 0");

                PropertyInfo volumeProp = typeof(MultiNotePropertiesLayer).GetProperty("Volume");
                AssertTrue(volumeProp == null,
                    "MultiNotePropertiesLayer must not expose Volume (notes use Vel; Volume belongs to MultiVolumePropertiesLayer)");
            });

            Test("Audit_UndoManager_BoundedHistoryAndClear", () =>
            {
                var undo = new UndoManager { MaxHistory = 5 };
                for (int i = 1; i <= 10; i++)
                {
                    var other = new TrackData((uint)i) { TrackName = "o" + i };
                    undo.ExecAction(new RenameTrackAction(other, "r" + i));
                }

                int steps = 0;
                while (undo.CanUndo)
                {
                    undo.Undo();
                    steps++;
                }
                AssertTrue(steps == 5, $"UndoManager bounded at 5 should allow 5 undos, got {steps}");

                undo.Clear();
                AssertTrue(!undo.CanUndo && !undo.CanRedo, "UndoManager.Clear must empty both stacks");
            });

            Test("Audit_TrailerReader_CaseInsensitiveWavToOggRemap", () =>
            {
                byte[] data = BuildTrailer(new byte[] { 1 });
                byte[] needle = Encoding.ASCII.GetBytes(".wav");
                int idx = -1;
                for (int i = 0; i <= data.Length - needle.Length; i++)
                {
                    if (data[i] == needle[0] && data[i + 1] == needle[1] &&
                        data[i + 2] == needle[2] && data[i + 3] == needle[3])
                    {
                        idx = i;
                        break;
                    }
                }
                AssertTrue(idx >= 0, "fixture must contain .wav instrument");
                data[idx + 1] = (byte)'W'; // ".Wav"

                TrailerReadResult stats;
                PlayerData pd = TrailerChartReader.Read(data, true, out stats);
                AssertTrue(stats.AudioRemappedWavToOgg == 1, "mixed-case .Wav must be counted as remapped");
                AssertTrue(pd.Instruments.Any(i => i.Name != null && i.Name.EndsWith(".ogg")),
                    "mixed-case .Wav must actually be replaced with .ogg");
            });

            Test("Perf_DibBackBuffer_ScrollHorizontalAndCopyFromPreservePixels", () =>
            {
                using (var src = new DibBackBuffer())
                using (var dst = new DibBackBuffer())
                using (var outBmp = new Bitmap(64, 32))
                using (var outG = Graphics.FromImage(outBmp))
                {
                    AssertTrue(src.EnsureSize(64, 32), "src DIB creation failed");
                    AssertTrue(dst.EnsureSize(64, 32), "dst DIB creation failed");

                    using (var red = new SolidBrush(Color.FromArgb(255, 220, 40, 30)))
                    using (var blue = new SolidBrush(Color.FromArgb(255, 20, 90, 230)))
                    {
                        src.Graphics.FillRectangle(red, 0, 0, 32, 32);
                        src.Graphics.FillRectangle(blue, 32, 0, 32, 32);
                    }

                    // Positive shift moves content left by 10 px; exposed strip is [54, 0, 10, 32].
                    Rectangle exposedRight = src.ScrollHorizontal(10);
                    AssertTrue(exposedRight == new Rectangle(54, 0, 10, 32),
                        $"unexpected positive shift exposed strip: {exposedRight}");
                    dst.CopyFrom(src, new Rectangle(0, 0, 64, 32));
                    dst.Present(outG, new Rectangle(0, 0, 64, 32));
                    AssertTrue(outBmp.GetPixel(21, 16).R > 200 && outBmp.GetPixel(21, 16).B < 60,
                        "red region did not shift cleanly to x=21");
                    AssertTrue(outBmp.GetPixel(23, 16).B > 200 && outBmp.GetPixel(23, 16).R < 60,
                        "blue region did not shift cleanly to x=23");

                    // Negative shift moves content right by 6 px; exposed strip is [0, 0, 6, 32].
                    Rectangle exposedLeft = src.ScrollHorizontal(-6);
                    AssertTrue(exposedLeft == new Rectangle(0, 0, 6, 32),
                        $"unexpected negative shift exposed strip: {exposedLeft}");
                    src.Present(outG, new Rectangle(0, 0, 64, 32));
                    AssertTrue(outBmp.GetPixel(29, 16).B > 200,
                        "blue region did not shift back right cleanly to x=29");
                }
            });

            Test("Perf_AudioPlayerFmodEx_LowLatencyInitAndThreadSafeUpdate", () =>
            {
                using (var audio = new AudioPlayerFmodEx())
                {
                    AssertTrue(!string.Equals(audio.ActiveOutputMode, "NONE", StringComparison.Ordinal),
                        "AudioPlayerFmodEx failed to initialize any output mode");
                    AssertTrue(audio.ActiveSampleRate >= 44100,
                        $"unexpected sample rate: {audio.ActiveSampleRate}");
                    AssertTrue(audio.ActiveDspBufferLength > 0 && audio.ActiveDspBufferCount > 0,
                        "FMOD DSP buffer parameters must be recorded");
                    if (string.Equals(audio.ActiveOutputMode, "WASAPI", StringComparison.OrdinalIgnoreCase))
                    {
                        AssertTrue(audio.EstimatedLatencyMilliseconds > 0.0 && audio.EstimatedLatencyMilliseconds <= 25.0,
                            $"WASAPI latency should be <= 25ms, got {audio.EstimatedLatencyMilliseconds:F1}ms");
                    }

                    // Concurrent UpdateSystem / StopAllSounds across threads must never throw or deadlock.
                    Exception workerError = null;
                    var t = new Thread(() =>
                    {
                        try
                        {
                            for (int i = 0; i < 40; i++)
                            {
                                audio.UpdateSystem();
                                audio.SetVolume(0, 0.5f);
                                Thread.Sleep(1);
                            }
                        }
                        catch (Exception ex) { workerError = ex; }
                    }) { IsBackground = true };
                    t.Start();
                    for (int i = 0; i < 20; i++)
                    {
                        audio.GetDebugInfo();
                        audio.StopAllSounds();
                        Thread.Sleep(1);
                    }
                    AssertTrue(t.Join(2000), "concurrent FMOD worker thread hung");
                    AssertTrue(workerError == null, "concurrent FMOD access threw: " + workerError);
                }
            });

            Test("Perf_Player_ThreadSafePreciseClockAndSubTickInterpolation", () =>
            {
                var pd = new PlayerData { Tempo = 120.0f, TickPerMinute = 192, HeaderEndTick = 1000 };
                var track = new TrackData(0);
                pd.Tracks.AddTrack(track);
                track.AddEvent(new EventData { EventType = EventType.Note, VirtualTick = 0, TrackId = 0 });
                track.AddEvent(new EventData { EventType = EventType.Note, VirtualTick = 500 * EventData.VirtualTickSize, TrackId = 0 });

                var player = new Player();
                player.LoadPlayerData(pd);
                player.Play(0);

                int running = 1;
                Exception workerError = null;
                var seq = new Thread(() =>
                {
                    try
                    {
                        while (Volatile.Read(ref running) != 0)
                        {
                            player.Update();
                            Thread.Sleep(1);
                        }
                    }
                    catch (Exception ex) { workerError = ex; }
                }) { IsBackground = true };
                seq.Start();

                bool sawSubTickFraction = false;
                double prevExact = -1.0;
                for (int i = 0; i < 60; i++)
                {
                    double exact = player.GetCurrentTickExact();
                    AssertTrue(exact >= prevExact - 0.001, $"exact tick went backward: {prevExact} -> {exact}");
                    if (exact - Math.Floor(exact) > 0.01)
                    {
                        sawSubTickFraction = true;
                    }
                    prevExact = exact;
                    Thread.Sleep(1);
                }

                Volatile.Write(ref running, 0);
                AssertTrue(seq.Join(1000), "sequencer thread failed to stop");
                AssertTrue(workerError == null, "sequencer threw: " + workerError);
                AssertTrue(sawSubTickFraction, "GetCurrentTickExact never produced sub-tick interpolation");
                player.Pause();
                AssertTrue(player.IsPaused && !player.IsPlaying, "Pause state mismatch");
                player.Reset();
                AssertTrue(player.IsStopped && player.GetCurrentTick() == 0, "Reset state mismatch");
            });

            Test("Perf_GameplayPreviewProjector_BinarySearchMatchesFullScan", () =>
            {
                var pd = new PlayerData
                {
                    Tempo = 150.0f,
                    TickPerMinute = 192,
                    HeaderEndTick = 4000,
                    SourceFormat = ChartFormat.PtffDecrypted
                };
                var lanes = new TrackData[4];
                for (uint t = 0; t < 4; t++)
                {
                    lanes[t] = new TrackData(t);
                    pd.Tracks.AddTrack(lanes[t]);
                }
                // Populate > 120 notes including long holds spanning multiple scans and repeat series.
                for (int i = 0; i < 120; i++)
                {
                    int tick = i * 24;
                    uint lane = (uint)(i % 4);
                    byte attr = 0;
                    ushort dur = 0;
                    if (i % 15 == 0) { attr = 12; dur = 384; } // 2-scan hold
                    else if (i % 20 == 5) { attr = 10; dur = 0; } // repeat head
                    else if (i % 20 == 6 || i % 20 == 7) { attr = 11; dur = 0; } // repeat notes
                    lanes[lane].AddEvent(new EventData
                    {
                        EventType = EventType.Note,
                        TrackId = lane,
                        VirtualTick = tick * EventData.VirtualTickSize,
                        Duration = dur,
                        Attribute = attr
                    });
                }

                var proj = GameplayPreviewProjector.Project(pd, GameplayPreviewProfile.Technika);
                AssertTrue(proj.Notes.Count >= 120, "projection should have >= 120 notes to trigger binary search");

                double[] speeds = new[] { 0.5, 1.0, 2.0 };
                int[] sampleTicks = new[] { 0, 96, 384, 768, 1500, 2600, 3200 };
                foreach (double speed in speeds)
                {
                    foreach (int tick in sampleTicks)
                    {
                        GameplayPreviewFrame full = proj.CreateFrame(tick);
                        GameplayPreviewFrame window = proj.CreateRenderableFrame(tick, speed);
                        GameplayPreviewFrame exact = proj.CreateRenderableFrameExact(tick + 0.5, tick, speed);

                        // Compute reference window from full scan using the exact same window semantics.
                        int expectedCount = 0;
                        double pulsesPerScan = 240.0 * proj.BeatsPerScan;
                        double hitFlashScans = TechnikaHitFlash.ScansFor(proj.ScanSeconds);
                        int curIntScan = (int)Math.Floor(((4.0 * tick) / (192.0 * proj.BeatsPerScan)) * speed);
                        foreach (ProjectedGameplayNote n in full.Notes)
                        {
                            double head = n.Pulse / pulsesPerScan;
                            double tail = GameplayPreviewNoteKinds.HasHoldTrail(n.Kind)
                                ? (n.Pulse + n.DurationPulse) / pulsesPerScan
                                : head;
                            if (n.ResolveThroughPulse > n.Pulse)
                            {
                                tail = Math.Max(tail, n.ResolveThroughPulse / pulsesPerScan);
                            }
                            if (hitFlashScans > 0.0)
                            {
                                double life = hitFlashScans * TechnikaHitEffectProfile.For(n.Kind).Life;
                                if (life > 0.0) tail = Math.Max(tail, head + life);
                            }
                            if (tail >= curIntScan && head < curIntScan + 2)
                            {
                                expectedCount++;
                            }
                        }

                        AssertTrue(window.Notes.Count == expectedCount,
                            $"binary search mismatch at tick={tick} speed={speed}: got {window.Notes.Count}, expected {expectedCount}");
                        AssertTrue(exact.CurrentTick == tick && exact.CurrentScan >= window.CurrentScan,
                            $"exact frame scan did not advance monotonically at tick={tick} speed={speed}");
                    }
                }
            });

            Test("Perf_HorizontalEditor_RendersWithHeadersAndSupportsSmoothPlayhead", () =>
            {
                PlayerData model = Fixtures.SyntheticChartFactory.Create(8, 200, 24);
                using (var editor = new EditorControl())
                using (var bitmap = new Bitmap(920, 480))
                {
                    editor.Size = bitmap.Size;
                    editor.Initialize(model);
                    editor.IsPlayerPlaying = true;
                    editor.FollowTracksProgressWhilePlaying = false;
                    editor.SetPlayheadPosition(120.5);
                    AssertTrue(Math.Abs(editor.PlayheadPositionVirtualTick - 120.5) < 0.0001,
                        $"smooth playhead should retain fractional value, got {editor.PlayheadPositionVirtualTick}");
                    editor.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));

                    AssertTrue(bitmap.GetPixel(EditorControl.TrackHeaderWidth / 2, EditorControl.RulerHeight + 12) != Color.Empty,
                        "horizontal editor did not paint track header panel");
                    AssertTrue(bitmap.GetPixel(EditorControl.TrackHeaderWidth + 40, EditorControl.RulerHeight / 2) != Color.Empty,
                        "horizontal editor did not paint top ruler panel");
                }
            });

            Test("Perf_MainForm_OpenFirstDocumentAndPlayStopWithoutNullReference", () =>
            {
                var pd = new PlayerData { Tempo = 120f, TickPerMinute = 192, HeaderEndTick = 384 };
                var tr = new TrackData(0);
                pd.Tracks.AddTrack(tr);
                tr.AddEvent(new EventData { EventType = EventType.Note, VirtualTick = 0, TrackId = 0 });

                MethodInfo openComplete = typeof(MainForm).GetMethod(
                    "OpenFileComplete", BindingFlags.Instance | BindingFlags.NonPublic);
                FieldInfo playerField = typeof(MainForm).GetField(
                    "m_player", BindingFlags.Instance | BindingFlags.NonPublic);
                AssertTrue(openComplete != null && playerField != null, "MainForm members missing");

                using (var main = new MainForm())
                {
                    // Ensure handle exists so Form_Load wires m_player.OnStatusChange and
                    // StartPlaybackLoops/StopPlaybackLoops execute the full runtime path.
                    main.ShowInTaskbar = false;
                    main.Opacity = 0.0;
                    main.Show();
                    Application.DoEvents();

                    // First-document transition nulls m_homeForm before SetActiveDocument.
                    openComplete.Invoke(main, new object[] { pd, "first_chart.bms", true });
                    Application.DoEvents();

                    var player = (Player)playerField.GetValue(main);
                    player.Play(0);
                    Thread.Sleep(25);
                    Application.DoEvents();
                    player.Pause();
                    Application.DoEvents();
                    player.Reset();
                    Application.DoEvents();
                    main.Close();
                }
            });

            Test("Technika_EditorTheme_RepeatIntermediateIsDiamondAndPressAbsorbsImplicitNodes", () =>
            {
                AssertTrue(TechnikaHdAssets.Basic != null &&
                    TechnikaHdAssets.LongHead != null &&
                    TechnikaHdAssets.PressHead != null &&
                    TechnikaHdAssets.PressEnd != null &&
                    TechnikaHdAssets.PressLine != null &&
                    TechnikaHdAssets.RepeatHead != null &&
                    TechnikaHdAssets.RepeatTail != null &&
                    TechnikaHdAssets.RepeatLine != null &&
                    TechnikaHdAssets.RepeatHoldLine != null &&
                    TechnikaHdAssets.RepeatHoldEnd != null &&
                    TechnikaHdAssets.HoldHead != null &&
                    TechnikaHdAssets.HoldGauge != null &&
                    TechnikaHdAssets.HoldEnd != null &&
                    TechnikaHdAssets.DragBody != null,
                    "All 14 embedded Technika 3 note/trail/line assets must load non-null");

                var pd = new PlayerData { Tempo = 120f, TickPerMinute = 192, HeaderEndTick = 1000 };
                var tracks = new TrackData[5];
                for (uint t = 0; t < 4; t++)
                {
                    tracks[t] = new TrackData(t);
                    pd.Tracks.AddTrack(tracks[t]);
                }
                var bgmTrack = new TrackData(20);
                pd.Tracks.AddTrack(bgmTrack);

                // Repeat series on Track 2: Attr=10 head -> Attr=10 intermediate -> Attr=11 hold end.
                var repHead = new EventData { EventType = EventType.Note, TrackId = 2, VirtualTick = 100, Attribute = (byte)EventAttribute.RepeatNote };
                var repMid = new EventData { EventType = EventType.Note, TrackId = 2, VirtualTick = 220, Attribute = (byte)EventAttribute.RepeatNote };
                var repEnd = new EventData { EventType = EventType.Note, TrackId = 2, VirtualTick = 340, Attribute = (byte)EventAttribute.RepeatNoteEnd, Duration = 24 };
                tracks[2].AddEvent(repHead);
                tracks[2].AddEvent(repMid);
                tracks[2].AddEvent(repEnd);

                // Press/Chain across Tracks 0 -> 1 -> 2: Attr=5 head -> implicit Attr=0 waypoint -> Attr=6 end.
                var pressHead = new EventData { EventType = EventType.Note, TrackId = 0, VirtualTick = 500, Attribute = (byte)EventAttribute.PressNote };
                var pressMid = new EventData { EventType = EventType.Note, TrackId = 1, VirtualTick = 620, Attribute = (byte)EventAttribute.BasicNote };
                var pressEnd = new EventData { EventType = EventType.Note, TrackId = 2, VirtualTick = 740, Attribute = (byte)EventAttribute.PressNoteEnd };
                var bgmSimultaneous = new EventData { EventType = EventType.Note, TrackId = 20, VirtualTick = 620, Attribute = (byte)EventAttribute.BasicNote };
                tracks[0].AddEvent(pressHead);
                tracks[1].AddEvent(pressMid);
                tracks[2].AddEvent(pressEnd);
                bgmTrack.AddEvent(bgmSimultaneous);

                var theme = new TechnikaThemeRenderer();
                theme.EnsureSeriesCache(pd.Tracks);

                AssertTrue(!theme.IsIntermediateRepeatNote(repHead), "first repeat note must remain RepeatHead");
                AssertTrue(theme.IsIntermediateRepeatNote(repMid), "intermediate Attr=10 repeat note must render as RepeatTail diamond");
                AssertTrue(theme.CachedRepeatSpanCount == 1, $"expected 1 repeat span, got {theme.CachedRepeatSpanCount}");

                AssertTrue(theme.IsImplicitChainNode(pressMid), "Attr=0 note inside P1 Press span must be absorbed as implicit PressEnd orb");
                AssertTrue(!theme.IsImplicitChainNode(bgmSimultaneous), "BGM track > 3 note must never be absorbed into P1 chain");
                AssertTrue(theme.CachedPressSegmentCount == 2, $"expected 2 chain segments (head->mid->end), got {theme.CachedPressSegmentCount}");

                AssertTrue(theme.TryGetPressHeadAngle(pressHead, out float angle),
                    "PressHead inside a chain must have a computed rotation angle");
                // From (500, 60) to (620, 180): dx=+120, dy=+120 -> bearing +45 deg, minus 180 = -135 deg.
                AssertTrue(Math.Abs(angle - (-135f)) < 1f, $"expected PressHead angle near -135 deg, got {angle}");
            });

            Test("Technika_SpriteCatalog_ResolveMainGameRootDescendsIntoResourceAndMainGame", () =>
            {
                string root = Path.Combine(
                    Path.GetTempPath(), "djme_t3root_" + Guid.NewGuid().ToString("N"));
                try
                {
                    string setDir = Path.Combine(root, "Resource", "MainGame", "note", "pop", "0");
                    Directory.CreateDirectory(setDir);
                    using (var bmp = new Bitmap(4, 4))
                    {
                        bmp.Save(Path.Combine(setDir, "Note_Basic.png"), System.Drawing.Imaging.ImageFormat.Png);
                    }

                    string expected = Path.GetFullPath(Path.Combine(root, "Resource", "MainGame"));
                    AssertTrue(TechnikaSpriteCatalog.ResolveMainGameRoot(Path.Combine(root, "Resource")) == expected,
                        "ResolveMainGameRoot must descend from Resource into Resource\\MainGame");
                    AssertTrue(TechnikaSpriteCatalog.ResolveMainGameRoot(root) == expected,
                        "ResolveMainGameRoot must descend from parent into Resource\\MainGame");
                }
                finally
                {
                    if (Directory.Exists(root))
                    {
                        Directory.Delete(root, true);
                    }
                }
            });

            Test("Technika_StretchedTrails_RenderContinuouslyWithoutHalfCutoff", () =>
            {
                var theme = new TechnikaThemeRenderer();
                var pd = new PlayerData { Tempo = 120f, TickPerMinute = 192, HeaderEndTick = 1000 };
                var tracks = new TrackData[4];
                for (uint t = 0; t < 4; t++)
                {
                    tracks[t] = new TrackData(t);
                    pd.Tracks.AddTrack(tracks[t]);
                }

                // Track 0: Drag (Attr=0, Duration=40 -> VirtualDuration=240)
                var drag = new EventData { EventType = EventType.Note, TrackId = 0, VirtualTick = 100, Attribute = (byte)EventAttribute.BasicNote, Duration = 40 };
                // Track 1: Repeat span (100 -> 460)
                var repHead = new EventData { EventType = EventType.Note, TrackId = 1, VirtualTick = 100, Attribute = (byte)EventAttribute.RepeatNote };
                var repEnd = new EventData { EventType = EventType.Note, TrackId = 1, VirtualTick = 460, Attribute = (byte)EventAttribute.RepeatNoteEnd };
                // Track 2: Long Hold (Attr=12, Duration=40 -> VirtualDuration=240)
                var hold = new EventData { EventType = EventType.Note, TrackId = 2, VirtualTick = 100, Attribute = (byte)EventAttribute.LongHoldNote, Duration = 40 };

                tracks[0].AddEvent(drag);
                tracks[1].AddEvent(repHead);
                tracks[1].AddEvent(repEnd);
                tracks[2].AddEvent(hold);
                theme.EnsureSeriesCache(pd.Tracks);

                var modes = new[] { System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor, System.Drawing.Drawing2D.InterpolationMode.Low, System.Drawing.Drawing2D.InterpolationMode.Bilinear };
                const float scale = 0.55f;
                foreach (var mode in modes)
                {
                    GraphicsWrapper.ClearCache();
                    using (var bmp = new Bitmap(360, 240, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Black);
                        g.InterpolationMode = mode;
                        var gw = new GraphicsWrapper();
                        gw.UpdateGraphics(g);
                        gw.BeginDeviceSpace(scale, scale, 0f, 0f);

                        theme.RenderSeriesLinks(gw, pd.Tracks, new Rectangle(0, 0, 600, 480));
                        theme.RenderEventData(gw, drag, new Rectangle(100, 0, 240, 120), 100, 60);
                        theme.RenderEventData(gw, repHead, new Rectangle(100, 120, 96, 120), 100, 180);
                        theme.RenderEventData(gw, repEnd, new Rectangle(460, 120, 96, 120), 460, 180);
                        theme.RenderEventData(gw, hold, new Rectangle(100, 240, 240, 120), 100, 300);
                        gw.EndDeviceSpace();

                        Func<int, int, int> maxColumnLuma = (px, cy) =>
                        {
                            int best = 0;
                            for (int dy = -20; dy <= 20; dy++)
                            {
                                int py = cy + dy;
                                if (py < 0 || py >= bmp.Height) continue;
                                Color c = bmp.GetPixel(px, py);
                                int luma = Math.Max(c.R, Math.Max(c.G, c.B));
                                if (luma > best) best = luma;
                            }
                            return best;
                        };

                        // Check 25%, 50%, 75%, 88% along each stretched bar (well past head radius 48).
                        double[] fracs = { 0.30, 0.50, 0.75, 0.88 };
                        foreach (double f in fracs)
                        {
                            int dragPx = (int)Math.Round((100 + 240 * f) * scale);
                            int dragLuma = maxColumnLuma(dragPx, (int)Math.Round(60 * scale));
                            AssertTrue(dragLuma >= 120,
                                $"Drag body cut off at {f:P0} under {mode}: luma={dragLuma}");

                            int repPx = (int)Math.Round((100 + 360 * f) * scale);
                            int repLuma = maxColumnLuma(repPx, (int)Math.Round(180 * scale));
                            AssertTrue(repLuma >= 80,
                                $"Repeat rail cut off at {f:P0} under {mode}: luma={repLuma}");

                            int holdPx = (int)Math.Round((100 + 210 * f) * scale);
                            int holdLuma = maxColumnLuma(holdPx, (int)Math.Round(300 * scale));
                            AssertTrue(holdLuma >= 100,
                                $"LongHold tube cut off at {f:P0} under {mode}: luma={holdLuma}");
                        }
                    }
                }
            });

            Test("Vsrg_TempoTimeMap_HandlesMultiBpmRoundTripAndMidBeatPrecision", () =>
            {
                var pd = new PlayerData { Tempo = 120f, TickPerMinute = 192 };
                var tempoTrack = new TrackData(0);
                pd.Tracks.AddTrack(tempoTrack);
                // Measure 0..1 (ticks 0..192): 120 BPM => 4 beats * 500ms = 2000ms
                // Measure 1..2 (ticks 192..384): 240 BPM => 4 beats * 250ms = 1000ms (total 3000ms)
                // Measure 2+   (ticks 384+): 60 BPM => 1000ms per beat
                tempoTrack.AddEvent(new EventData { EventType = EventType.Tempo, TrackId = 0, Tick = 192, Tempo = 240f });
                tempoTrack.AddEvent(new EventData { EventType = EventType.Tempo, TrackId = 0, Tick = 384, Tempo = 60f });

                var map = DJMaxEditor.Modes.TempoTimeMap.Build(pd);
                AssertTrue(map.SegmentCount == 3, $"expected 3 tempo segments, got {map.SegmentCount}");
                AssertTrue(Math.Abs(map.TickToMs(0.0) - 0.0) < 1e-6, "tick 0 must be 0ms");
                AssertTrue(Math.Abs(map.TickToMs(48.0) - 500.0) < 1e-6, "1 beat at 120 BPM must be 500ms");
                AssertTrue(Math.Abs(map.TickToMs(192.0) - 2000.0) < 1e-6, "measure 1 start must be 2000ms");
                AssertTrue(Math.Abs(map.TickToMs(288.0) - 2500.0) < 1e-6, "2 beats at 240 BPM must add 500ms");
                AssertTrue(Math.Abs(map.TickToMs(384.0) - 3000.0) < 1e-6, "measure 2 start must be 3000ms");
                AssertTrue(Math.Abs(map.TickToMs(432.0) - 4000.0) < 1e-6, "1 beat at 60 BPM must add 1000ms");
                AssertTrue(Math.Abs(map.MsToTick(2500.0) - 288.0) < 1e-6, "inverse MsToTick(2500) must equal 288");
                AssertTrue(Math.Abs(map.BpmAtTick(200.0) - 240.0) < 1e-6, "BpmAtTick(200) must be 240");
                AssertTrue(Math.Abs(map.BpmAtTick(400.0) - 60.0) < 1e-6, "BpmAtTick(400) must be 60");
            });

            Test("Vsrg_ModeResolver_RespectV4B5B6B8BWithSideAndFxOverlays", () =>
            {
                var pd = new PlayerData
                {
                    Tempo = 135f,
                    TickPerMinute = 192,
                    SourceFormat = ChartFormat.TrailerRespectV
                };
                var tracks = new TrackData[12];
                for (uint t = 0; t < 12; t++)
                {
                    tracks[t] = new TrackData(t);
                    pd.Tracks.AddTrack(tracks[t]);
                }
                tracks[0].AddEvent(new EventData { EventType = EventType.Tempo, TrackId = 0, Tick = 0, Tempo = 135f });
                // Side L (T2), Side R (T9), Main keys (T3..T8), FX L/R (T10, T11)
                tracks[2].AddEvent(new EventData { EventType = EventType.Note, TrackId = 2, Tick = 96, Duration = 96 });
                for (uint t = 3; t <= 8; t++)
                {
                    tracks[t].AddEvent(new EventData { EventType = EventType.Note, TrackId = t, Tick = 48 + (int)t * 12, Duration = 6 });
                }
                tracks[9].AddEvent(new EventData { EventType = EventType.Note, TrackId = 9, Tick = 192, Duration = 96 });
                tracks[10].AddEvent(new EventData { EventType = EventType.Note, TrackId = 10, Tick = 144, Duration = 6 });
                tracks[11].AddEvent(new EventData { EventType = EventType.Note, TrackId = 11, Tick = 168, Duration = 48 });

                AssertTrue(DJMaxEditor.Modes.VsrgModeResolver.IsRespectVVsrgChart(pd),
                    "Respect V 8B trailer chart must be identified as VSRG");
                AssertTrue(GameplayPreviewProfileResolver.Suggest(pd).Profile == GameplayPreviewProfile.Vsrg,
                    "GameplayPreviewProfileResolver must route Respect V .bytes to Vsrg");

                var profile = DJMaxEditor.Modes.VsrgModeResolver.Resolve(pd);
                AssertTrue(profile.GameStyle == DJMaxEditor.Modes.VsrgGameStyle.DjmaxRespectV, "must resolve DjmaxRespectV");
                AssertTrue(profile.KeyCount == 8 && profile.VisualColumnCount == 6,
                    $"8B overlay should use 6 visual columns, got {profile.KeyCount}B / {profile.VisualColumnCount} cols");
                AssertTrue(profile.HasSideTracks && profile.HasFxTriggers, "must detect both Side Tracks and 8B FX triggers");
                AssertTrue(profile.TryGetLaneByTrack(10, out var fxL) && fxL.ColumnStart == 0 && fxL.ColumnSpan == 3 && fxL.IsOverlay,
                    "Track 10 must be L-FX spanning columns 0..2");
                AssertTrue(profile.TryGetLaneByTrack(11, out var fxR) && fxR.ColumnStart == 3 && fxR.ColumnSpan == 3 && fxR.IsOverlay,
                    "Track 11 must be R-FX spanning columns 3..5");
                AssertTrue(profile.TryGetLaneByTrack(2, out var sideL) && sideL.ColumnStart == 0 && sideL.ColumnSpan == 3,
                    "Track 2 must be Side L spanning left half");
                AssertTrue(profile.TryGetLaneByTrack(9, out var sideR) && sideR.ColumnStart == 3 && sideR.ColumnSpan == 3,
                    "Track 9 must be Side R spanning right half");
                AssertTrue(!profile.IsLongNote(new EventData { Duration = 6 }), "Respect V Duration=6 must be Tap, not LN");
                AssertTrue(profile.IsLongNote(new EventData { Duration = 24 }), "Respect V Duration=24 must be LN");

                // Technika Q .bytes with notes on Track 0 / Attr=10 must stay Technika!
                var tq = new PlayerData { Tempo = 120f, TickPerMinute = 192, SourceFormat = ChartFormat.TrailerRespectV };
                var t0 = new TrackData(0);
                t0.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 48, Attribute = 10 });
                tq.Tracks.AddTrack(t0);
                AssertTrue(!DJMaxEditor.Modes.VsrgModeResolver.IsRespectVVsrgChart(tq),
                    "Technika Q .bytes must not be misclassified as Respect V VSRG");
                AssertTrue(GameplayPreviewProfileResolver.Suggest(tq).Profile == GameplayPreviewProfile.Technika,
                    "Technika Q .bytes must remain Technika");
            });

            Test("Vsrg_ModeResolver_Ez2OnBms4K5K6K8KPreservesPhysicalChannelOrder", () =>
            {
                string bms8k =
                    "#BPM 140\n" +
                    "#WAV01 a.ogg\n" +
                    "#00116:0100\n" +
                    "#00111:0100\n" +
                    "#00112:0100\n" +
                    "#00113:0100\n" +
                    "#00114:0100\n" +
                    "#00115:0100\n" +
                    "#00118:0100\n" +
                    "#00119:0100\n" +
                    "#00251:0101\n";

                PlayerData pd = BmsChartSerializer.Parse(bms8k);
                AssertTrue(DJMaxEditor.Modes.VsrgModeResolver.IsBmsVsrgChart(pd), "parsed BMS must be VSRG");
                AssertTrue(GameplayPreviewProfileResolver.Suggest(pd).Profile == GameplayPreviewProfile.Vsrg,
                    "parsed BMS must auto-route to Vsrg preview");

                var profile = DJMaxEditor.Modes.VsrgModeResolver.Resolve(pd);
                AssertTrue(profile.GameStyle == DJMaxEditor.Modes.VsrgGameStyle.Ez2OnReboot, "BMS default style must be Ez2OnReboot");
                AssertTrue(profile.KeyCount == 8 && profile.VisualColumnCount == 8, "EZ2ON 8K must have 8 visual columns");
                AssertTrue(profile.Lanes[0].SourceBmsChannel == "16" && profile.Lanes[0].Role == DJMaxEditor.Modes.VsrgLaneRole.SideKey,
                    "Channel 16 must be placed at leftmost column 0 (L side key)");
                AssertTrue(profile.Lanes[1].SourceBmsChannel == "11", "Channel 11 must be at column 1");
                AssertTrue(profile.Lanes[6].SourceBmsChannel == "18", "Channel 18 must be at column 6");
                AssertTrue(profile.Lanes[7].SourceBmsChannel == "19" && profile.Lanes[7].Role == DJMaxEditor.Modes.VsrgLaneRole.SideKey,
                    "Channel 19 must be placed at rightmost column 7 (R side key)");
                AssertTrue(profile.IsLongNote(new EventData { Duration = 12 }), "BMS Duration>6 must be LN");
                AssertTrue(!profile.IsLongNote(new EventData { Duration = 6 }), "BMS default Duration==6 must be Tap");
            });

            Test("Vsrg_PlayfieldRenderer_PaintsRespectVTrilogyEz2OnWithAllEffectors", () =>
            {
                var pd = new PlayerData { Tempo = 130f, TickPerMinute = 192, SourceFormat = ChartFormat.TrailerRespectV };
                for (uint t = 0; t < 12; t++) pd.Tracks.AddTrack(new TrackData(t));
                pd.Tracks.First(x => x.Idx == 2).AddEvent(new EventData { EventType = EventType.Note, TrackId = 2, Tick = 48, Duration = 96 });
                for (uint t = 3; t <= 8; t++)
                {
                    var tr = pd.Tracks.First(x => x.Idx == t);
                    tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = t, Tick = 48 + (int)(t - 3) * 12, Duration = 6 });
                    tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = t, Tick = 120, Duration = 48 });
                }
                pd.Tracks.First(x => x.Idx == 10).AddEvent(new EventData { EventType = EventType.Note, TrackId = 10, Tick = 72, Duration = 6 });
                pd.Tracks.First(x => x.Idx == 11).AddEvent(new EventData { EventType = EventType.Note, TrackId = 11, Tick = 96, Duration = 36 });

                var styles = new[]
                {
                    DJMaxEditor.Modes.VsrgGameStyle.DjmaxRespectV,
                    DJMaxEditor.Modes.VsrgGameStyle.DjmaxTrilogy,
                    DJMaxEditor.Modes.VsrgGameStyle.Ez2OnReboot
                };

                using (var renderer = new VsrgPlayfieldRenderer())
                {
                    foreach (var style in styles)
                    {
                        var proj = VsrgPlayfieldProjection.Build(pd, style);
                        renderer.SetProjection(proj);
                        renderer.HiSpeed = 3.5;
                        renderer.ScrollMode = style == DJMaxEditor.Modes.VsrgGameStyle.DjmaxTrilogy
                            ? DJMaxEditor.Modes.VsrgScrollMode.CModConstant
                            : DJMaxEditor.Modes.VsrgScrollMode.XModBpm;
                        renderer.LaneCover = style == DJMaxEditor.Modes.VsrgGameStyle.Ez2OnReboot
                            ? DJMaxEditor.Modes.VsrgLaneCoverMode.Sudden20
                            : DJMaxEditor.Modes.VsrgLaneCoverMode.Off;
                        renderer.Mirror = style == DJMaxEditor.Modes.VsrgGameStyle.DjmaxTrilogy;

                        using (var bmp = new Bitmap(420, 540, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.Clear(Color.Black);
                            renderer.Paint(new GameplayPreviewRenderContext(
                                g, new RectangleF(0, 0, 420, 540), 60.0, null, false));

                            int litPixels = 0;
                            for (int y = 40; y < 500; y += 4)
                            {
                                for (int x = 80; x < 340; x += 4)
                                {
                                    Color c = bmp.GetPixel(x, y);
                                    if (c.R > 35 || c.G > 35 || c.B > 35) litPixels++;
                                }
                            }
                            AssertTrue(litPixels > 120,
                                $"VSRG renderer produced too few visible pixels ({litPixels}) for {style}");
                        }
                    }
                }
            });

            Test("VerticalEditor_Layout_BottomUpCoordinatesSnapAndOverlayResolution", () =>
            {
                var pd = new PlayerData { Tempo = 130f, TickPerMinute = 192, SourceFormat = ChartFormat.TrailerRespectV };
                for (uint t = 0; t < 24; t++) pd.Tracks.AddTrack(new TrackData(t));
                pd.Tracks.First(x => x.Idx == 2).AddEvent(new EventData { EventType = EventType.Note, TrackId = 2, Tick = 48, Duration = 96 });
                for (uint t = 3; t <= 8; t++)
                    pd.Tracks.First(x => x.Idx == t).AddEvent(new EventData { EventType = EventType.Note, TrackId = t, Tick = 48, Duration = 6 });
                pd.Tracks.First(x => x.Idx == 9).AddEvent(new EventData { EventType = EventType.Note, TrackId = 9, Tick = 96, Duration = 48 });
                pd.Tracks.First(x => x.Idx == 10).AddEvent(new EventData { EventType = EventType.Note, TrackId = 10, Tick = 48, Duration = 6 });
                pd.Tracks.First(x => x.Idx == 11).AddEvent(new EventData { EventType = EventType.Note, TrackId = 11, Tick = 96, Duration = 6 });

                var profile = DJMaxEditor.Modes.VsrgModeResolver.Resolve(pd);
                var aux = new[] { new DJMaxEditor.Controls.VerticalEditor.VerticalAuxColumn(0, 22, "B1", false) };
                var layout = new DJMaxEditor.Controls.VerticalEditor.VerticalEditorLayout();
                layout.Update(new Rectangle(0, 0, 800, 600), profile, aux);

                // Bottom-up time: higher virtual ticks have smaller screen Y.
                float y0 = layout.TickToY(0);
                float y1 = layout.TickToY(192 * EventData.VirtualTickSize);
                AssertTrue(y1 < y0, $"bottom-up time violated: y(0)={y0}, y(1bar)={y1}");
                AssertTrue(Math.Abs(layout.YToTick(y1) - (192 * EventData.VirtualTickSize)) < 0.01,
                    "YToTick must invert TickToY");

                // Snap math for 1/8 and 1/16 grid.
                int measure = 192 * EventData.VirtualTickSize; // 1152
                AssertTrue(DJMaxEditor.Controls.VerticalEditor.VerticalEditorLayout.SnapVirtualTick(140, 8, measure) == 144,
                    "1/8 snap must align to 144 virtual ticks");
                AssertTrue(DJMaxEditor.Controls.VerticalEditor.VerticalEditorLayout.SnapVirtualTick(70, 16, measure) == 72,
                    "1/16 snap must align to 72 virtual ticks");

                // Overlay layer targeting on col 0 (left) and col 4 (right).
                float leftColMid = (layout.KeyColumnLeft(0) + layout.KeyColumnRight(0)) * 0.5f;
                float rightColMid = (layout.KeyColumnLeft(4) + layout.KeyColumnRight(4)) * 0.5f;
                AssertTrue(layout.TryResolveTargetTrackAtX(leftColMid, DJMaxEditor.Controls.VerticalEditor.VerticalEditLayer.Keys, out uint tKeyL, out _, out _, out _) && tKeyL == 3,
                    "Keys layer col 0 must target Track 3");
                AssertTrue(layout.TryResolveTargetTrackAtX(leftColMid, DJMaxEditor.Controls.VerticalEditor.VerticalEditLayer.FxTriggers, out uint tFxL, out _, out _, out _) && tFxL == 10,
                    "FX layer left half must target Track 10");
                AssertTrue(layout.TryResolveTargetTrackAtX(rightColMid, DJMaxEditor.Controls.VerticalEditor.VerticalEditLayer.FxTriggers, out uint tFxR, out _, out _, out _) && tFxR == 11,
                    "FX layer right half must target Track 11");
                AssertTrue(layout.TryResolveTargetTrackAtX(leftColMid, DJMaxEditor.Controls.VerticalEditor.VerticalEditLayer.SideTracks, out uint tSideL, out _, out _, out _) && tSideL == 2,
                    "Side layer left half must target Track 2");
                AssertTrue(layout.TryResolveTargetTrackAtX(rightColMid, DJMaxEditor.Controls.VerticalEditor.VerticalEditLayer.SideTracks, out uint tSideR, out _, out _, out _) && tSideR == 9,
                    "Side layer right half must target Track 9");
            });

            Test("VerticalEditor_Surface_EditingMirrorAndUndoRoundTrip", () =>
            {
                string bms8k =
                    "#BPM 150\n" +
                    "#WAV01 a.ogg\n" +
                    "#00116:0100\n" +
                    "#00111:0100\n" +
                    "#00112:0000\n" +
                    "#00113:0000\n" +
                    "#00114:0000\n" +
                    "#00115:0000\n" +
                    "#00118:0000\n" +
                    "#00119:0001\n";
                PlayerData pd = BmsChartSerializer.Parse(bms8k);
                var doc = new EditorDocumentContext(pd, "ez8k.bms");

                using (var form = new EditorForm())
                {
                    form.Bind(doc);
                    form.SwitchSurface(EditorSurfaceKind.VerticalVsrg);
                    AssertTrue(form.IsVerticalSurfaceActive && form.ActiveSurface.SupportsEditing,
                        "Vertical surface must activate and report SupportsEditing=true");

                    var surface = form.VerticalSurface;
                    uint track16 = surface.ActiveProfile.Lanes[0].SourceTrackIdx;
                    uint track19 = surface.ActiveProfile.Lanes[7].SourceTrackIdx;
                    EventData noteOn16 = pd.Tracks.First(t => t.Idx == track16).Events.First(e => e.EventType == EventType.Note);
                    EventData noteOn19 = pd.Tracks.First(t => t.Idx == track19).Events.First(e => e.EventType == EventType.Note);

                    surface.SelectAll();
                    AssertTrue(doc.Selection.Count == 3, $"expected 3 selected playable notes, got {doc.Selection.Count}");
                    AssertTrue(surface.MirrorSelection(), "MirrorSelection must succeed on editable BMS");
                    AssertTrue(noteOn16.TrackId == track19 && noteOn19.TrackId == track16,
                        "MirrorSelection must swap EZ2ON 8K L(16) and R(19) across non-contiguous tracks");

                    // Single undo must restore exact original tracks.
                    doc.UndoManager.Undo();
                    AssertTrue(noteOn16.TrackId == track16 && noteOn19.TrackId == track19,
                        "Undo after MirrorSelection must restore exact original tracks");

                    // Offscreen render smoke test.
                    using (var bmp = new Bitmap(920, 600, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        surface.RenderToGraphics(g, new Rectangle(0, 0, 920, 600));
                        int lit = 0;
                        for (int y = 30; y < 560; y += 6)
                            for (int x = 60; x < 600; x += 6)
                            {
                                Color c = bmp.GetPixel(x, y);
                                if (c.R > 35 || c.G > 35 || c.B > 35) lit++;
                            }
                        AssertTrue(lit > 200, $"VerticalChartSurface painted too few visible pixels ({lit})");
                    }
                }

                // StudioDocumentRail supports Horizontal and VerticalVsrg cleanly.
                using (var rail = new DJMaxEditor.UI.StudioDocumentRail())
                {
                    rail.SetActiveSurface(EditorSurfaceKind.VerticalVsrg);
                    AssertTrue(rail.SurfaceName == "VERTICAL VSRG", $"unexpected rail surface name: {rail.SurfaceName}");
                    rail.SetActiveSurface(EditorSurfaceKind.Horizontal);
                    AssertTrue(rail.SurfaceName == "HORIZONTAL", "rail failed to switch back to HORIZONTAL");
                }
            });

            Test("Audit_SafeChartPath_DiscoversSiblingAudioAndPackDirsWithoutAllowingTraversal", () =>
            {
                string root = Path.Combine(Path.GetTempPath(), "djme_audio_" + Guid.NewGuid().ToString("N"));
                try
                {
                    // Layout 1: DJMax Respect V (charts\*.bytes + sibling audio\*.ogg)
                    string rvCharts = Path.Combine(root, "rv", "charts");
                    string rvAudio = Path.Combine(root, "rv", "audio");
                    Directory.CreateDirectory(rvCharts);
                    Directory.CreateDirectory(rvAudio);
                    string kickOgg = Path.Combine(rvAudio, "1-kick-01.ogg");
                    File.WriteAllBytes(kickOgg, new byte[] { 1, 2, 3, 4 });

                    var rvDirs = DJMaxEditor.Files.SafeChartPath.DiscoverAudioDirectories(rvCharts);
                    int pref = 0;
                    AssertTrue(
                        DJMaxEditor.Files.SafeChartPath.TryResolveSoundFile(rvDirs, "1-kick-01.wav", ref pref, out string resolvedRv, out bool blockedRv) &&
                        !blockedRv &&
                        string.Equals(resolvedRv, kickOgg, StringComparison.OrdinalIgnoreCase),
                        "Respect V charts\\ must resolve sibling audio\\ with .wav->.ogg fallback");

                    // Unsafe traversal must still be strictly blocked!
                    AssertTrue(
                        !DJMaxEditor.Files.SafeChartPath.TryResolveSoundFile(rvDirs, "..\\..\\secret.ogg", ref pref, out _, out bool blockedTrav) &&
                        blockedTrav,
                        "path traversal in instrument name must remain blocked");

                    // Layout 2: EZ2ON exported bundle (chart\*.bms + sibling pack_01_abc\audio\*.ogg)
                    string ezChart = Path.Combine(root, "ez", "chart");
                    string ezPackAudio = Path.Combine(root, "ez", "pack_01_abc", "audio");
                    Directory.CreateDirectory(ezChart);
                    Directory.CreateDirectory(ezPackAudio);
                    string bassOgg = Path.Combine(ezPackAudio, "0-bass-01.ogg");
                    File.WriteAllBytes(bassOgg, new byte[] { 1, 2, 3, 4 });

                    var ezDirs = DJMaxEditor.Files.SafeChartPath.DiscoverAudioDirectories(ezChart);
                    int ezPref = 0;
                    AssertTrue(
                        DJMaxEditor.Files.SafeChartPath.TryResolveSoundFile(ezDirs, "0-bass-01.ogg", ref ezPref, out string resolvedEz, out bool blockedEz) &&
                        !blockedEz &&
                        string.Equals(resolvedEz, bassOgg, StringComparison.OrdinalIgnoreCase),
                        "EZ2ON chart\\ must resolve sibling pack_01_*\\audio\\");
                }
                finally
                {
                    if (Directory.Exists(root))
                    {
                        Directory.Delete(root, true);
                    }
                }
            });

            Test("Phase3_BmsStop_ParseSerializeTempoTimeMapAndPlayerFreeze", () =>
            {
                string bms =
                    "#PLAYER 1\n" +
                    "#TITLE Stop Test\n" +
                    "#BPM 120\n" +
                    "#BPM01 240\n" +
                    "#STOP01 48\n" +
                    "#STOP02 96\n" +
                    "#WAV01 hit.ogg\n" +
                    "#00011:01010101\n" +
                    "#00009:00010000\n" +
                    "#00108:01\n" +
                    "#00109:02\n" +
                    "#00111:0101\n";

                PlayerData parsed = DJMaxEditor.Files.bms.BmsChartSerializer.Parse(bms);
                AssertTrue(parsed.Stops.Count == 2, $"expected 2 stops, got {parsed.Stops.Count}");
                AssertTrue(parsed.Stops[0].Tick == 48 && Math.Abs(parsed.Stops[0].DurationNativeTicks - 48.0) < 0.01,
                    "first stop must sit at tick 48 for 48 native ticks (1 beat)");
                AssertTrue(parsed.Stops[1].Tick == 192 && Math.Abs(parsed.Stops[1].DurationNativeTicks - 96.0) < 0.01,
                    "second stop must sit at tick 192 for 96 native ticks");

                var timeMap = DJMaxEditor.Modes.TempoTimeMap.Build(parsed);
                AssertTrue(timeMap.HasStops && timeMap.Stops.Count == 2, "TempoTimeMap must expose both stops");
                // Tick 48 at 120 BPM arrives at 500ms, freezes 500ms until 1000ms.
                AssertTrue(Math.Abs(timeMap.TickToMs(48.0) - 500.0) < 0.5, $"TickToMs(48)={timeMap.TickToMs(48.0)}");
                AssertTrue(Math.Abs(timeMap.MsToTick(750.0) - 48.0) < 0.01, $"MsToTick(750)={timeMap.MsToTick(750.0)} must freeze at 48");
                // Tick 96 = 48 ticks after stop -> 1000ms + 500ms = 1500ms.
                AssertTrue(Math.Abs(timeMap.TickToMs(96.0) - 1500.0) < 0.5, $"TickToMs(96)={timeMap.TickToMs(96.0)}");
                // Tick 192 arrives at 2500ms; BPM changes to 240 on same tick, so STOP02 (96 ticks @ 240 BPM) = 500ms -> departs 3000ms.
                AssertTrue(Math.Abs(timeMap.TickToMs(192.0) - 2500.0) < 0.5, $"TickToMs(192)={timeMap.TickToMs(192.0)}");
                AssertTrue(Math.Abs(timeMap.TickToMs(288.0) - 3500.0) < 0.5, $"TickToMs(288)={timeMap.TickToMs(288.0)}");

                // Player seek past first stop must integrate the 500ms stop duration into GetCurrentMsTime().
                var player = new Player();
                player.LoadPlayerData(parsed);
                player.Play(96);
                long seekMs = player.GetCurrentMsTime();
                AssertTrue(Math.Abs(seekMs - 1500) <= 5, $"Player seek past stop expected ~1500ms, got {seekMs}ms");
                player.Reset();

                // Round-trip BMS serialization preserves #STOPxx and #mmm09: losslessly.
                string exported = DJMaxEditor.Files.bms.BmsChartSerializer.Serialize(parsed);
                AssertTrue(exported.Contains("#STOP01 48") && exported.Contains("#STOP02 96"),
                    "BMS export must emit #STOP definitions");
                PlayerData reparsed = DJMaxEditor.Files.bms.BmsChartSerializer.Parse(exported);
                AssertTrue(reparsed.Stops.Count == 2 &&
                    reparsed.Stops[0].Tick == 48 && reparsed.Stops[1].Tick == 192,
                    "BMS #STOP round-trip must preserve stop positions and durations");
            });

            Test("Phase3_Ezff_DetectParseSerializeRoundTripAndZeroKeysoundRemap", () =>
            {
                // Build a synthetic 8K EZFF chart with ksId=0 (MR.wav), LN, BPM change, and StopTime.
                var src = new PlayerData
                {
                    SourceFormat = ChartFormat.Ez2OnEzff,
                    Tempo = 150f,
                    TickPerMinute = 192,
                    EzffMetadata = new DJMaxEditor.Files.Ez2On.EzffMetadata
                    {
                        Title = "EZFF Test 8K",
                        OriginalTrackCount = 64,
                        ZeroKeysoundMappedInsNum = 1
                    }
                };
                var none = new InstrumentData { InsNum = 0, Name = "none" };
                var mr = new InstrumentData { InsNum = 1, Name = "MR.wav" };
                var kick = new InstrumentData { InsNum = 2, Name = "KICK.wav" };
                src.Instruments.Add(none);
                src.Instruments.Add(mr);
                src.Instruments.Add(kick);

                var tr0 = new TrackData(0) { TrackName = "Track_00" };
                src.Tracks.AddTrack(tr0);
                tr0.AddEvent(new EventData { EventType = EventType.Tempo, TrackId = 0, Tick = 192, Tempo = 180f });
                src.Stops.Add(new ChartStopEvent(96 * EventData.VirtualTickSize, 0.0, 0.5));

                var tr3 = new TrackData(3) { TrackName = "Track_03" }; // Left Side in 8K
                src.Tracks.AddTrack(tr3);
                tr3.AddEvent(new EventData { EventType = EventType.Note, TrackId = 3, Tick = 0, Instrument = kick, Duration = 6 });

                var tr10 = new TrackData(10) { TrackName = "Track_10" }; // Right Side in 8K (LN)
                src.Tracks.AddTrack(tr10);
                tr10.AddEvent(new EventData { EventType = EventType.Note, TrackId = 10, Tick = 48, Instrument = kick, Duration = 48 });

                var tr22 = new TrackData(22) { TrackName = "Track_22" }; // BGM using ksId=0 (MR.wav)
                src.Tracks.AddTrack(tr22);
                tr22.AddEvent(new EventData { EventType = EventType.Note, TrackId = 22, Tick = 0, Instrument = mr, Duration = 6 });

                string eziText;
                byte[] ezBytes = DJMaxEditor.Files.Ez2On.EzffChartSerializer.Serialize(src, out eziText, "EZFF Test 8K");
                AssertTrue(eziText.Contains("0 0 MR.wav") && eziText.Contains("2 0 KICK.wav"),
                    $"expected remapped ksId=0 in .ezi, got:\n{eziText}");

                var det = ChartFormatDetector.Detect(ezBytes, ".ez");
                AssertTrue(det.Format == ChartFormat.Ez2OnEzff && det.IsOpenable && !det.IsReadOnly,
                    $"ChartFormatDetector failed on valid EZFF: {det}");

                var badDet = ChartFormatDetector.Detect(new byte[] { (byte)'E', (byte)'Z', (byte)'F', (byte)'F', 0, 8 }, ".ez");
                AssertTrue(badDet.Format == ChartFormat.Malformed && !badDet.IsOpenable,
                    "truncated EZFF must classify as Malformed");

                PlayerData parsed = DJMaxEditor.Files.Ez2On.EzffChartSerializer.Parse(ezBytes, eziText, "fallback");
                AssertTrue(parsed.SourceFormat == ChartFormat.Ez2OnEzff, "parsed format must be Ez2OnEzff");
                AssertTrue(parsed.EzffMetadata != null && parsed.EzffMetadata.ZeroKeysoundMappedInsNum == 1,
                    "ksId=0 in .ezi must remap to free non-zero InsNum=1");
                AssertTrue(parsed.Stops.Count == 1 && Math.Abs(parsed.Stops[0].DurationSecondsOverride - 0.5) < 0.001,
                    "EZFF StopTime must round-trip into PlayerData.Stops");

                var profile = DJMaxEditor.Modes.VsrgModeResolver.Resolve(parsed);
                AssertTrue(profile.GameStyle == DJMaxEditor.Modes.VsrgGameStyle.Ez2OnReboot && profile.KeyCount == 8,
                    $"expected EZ2ON 8K profile, got {profile.DisplayName}");
                AssertTrue(profile.Lanes[0].SourceTrackIdx == 3 && profile.Lanes[0].Role == DJMaxEditor.Modes.VsrgLaneRole.SideKey &&
                    profile.Lanes[7].SourceTrackIdx == 10 && profile.Lanes[7].Role == DJMaxEditor.Modes.VsrgLaneRole.SideKey,
                    "EZFF 8K must map Track 3 -> L SideKey and Track 10 -> R SideKey");

                var previewSuggestion = DJMaxEditor.Preview.GameplayPreviewProfileResolver.Suggest(parsed);
                AssertTrue(previewSuggestion.Profile == DJMaxEditor.Preview.GameplayPreviewProfile.Vsrg,
                    "EZFF must suggest VSRG Gameplay Preview");

                // Export EZFF -> BMS must map 8K tracks onto EZ2ON channels 16, 11..15, 18, 19 and emit #STOP.
                string exportedBms = DJMaxEditor.Files.bms.BmsChartSerializer.Serialize(parsed);
                AssertTrue(exportedBms.Contains("#00016:") && exportedBms.Contains("#00059:") && exportedBms.Contains("#STOP01"),
                    "EZFF -> BMS export must map 8K L(16), R-LN(59), and #STOP01");
            });

            Test("Ezff_FileAssociation_OpenFilter_And_PairedOrStandaloneEziOpen", () =>
            {
                // 1. Both .ez and .ezi must be registered in FileAssociations.
                AssertTrue(Array.IndexOf(FileAssociations.SupportedExtensions, ".ez") >= 0 &&
                           Array.IndexOf(FileAssociations.SupportedExtensions, ".ezi") >= 0,
                    "FileAssociations.SupportedExtensions must include .ez and .ezi");
                AssertTrue(Array.IndexOf(FileAssociations.DedicatedDefaultExtensions, ".ez") >= 0 &&
                           Array.IndexOf(FileAssociations.DedicatedDefaultExtensions, ".ezi") >= 0,
                    "FileAssociations.DedicatedDefaultExtensions must include .ez and .ezi");

                // 2. LoadHandler open filter must expose *.ez;*.ezi both in All Supported Charts and EZ2ON entry.
                var loader = new DJMaxEditor.Files.LoadHandler();
                loader.Register(new PTOpenFile());
                loader.Register(new DJMaxEditor.Files.Ez2On.EzffOpenFile());
                string openFilter = loader.GetOpenFilter("All Supported Charts");
                AssertTrue(openFilter.StartsWith("All Supported Charts|", StringComparison.Ordinal) &&
                           openFilter.Contains("*.ez") && openFilter.Contains("*.ezi"),
                    $"expected GetOpenFilter to include *.ez and *.ezi, got: {openFilter}");
                AssertTrue(loader.GetHandlerForExtension(".ez") is DJMaxEditor.Files.Ez2On.EzffOpenFile &&
                           loader.GetHandlerForExtension(".ezi") is DJMaxEditor.Files.Ez2On.EzffOpenFile,
                    "LoadHandler must map both .ez and .ezi to EzffOpenFile");

                // 3. ChartFormatDetector must positively detect .ezi keysound tables without false positives.
                string eziSample = "0 0 00-MR.wav\r\n2 0 KICK.wav\r\n5 0 SNARE.ogg\r\n";
                byte[] eziBytes = Encoding.UTF8.GetBytes(eziSample);
                var eziDet = ChartFormatDetector.Detect(eziBytes, ".ezi");
                AssertTrue(eziDet.Format == ChartFormat.Ez2OnEzff && eziDet.IsOpenable,
                    $"ChartFormatDetector failed on valid .ezi: {eziDet}");
                var randomTextDet = ChartFormatDetector.Detect(Encoding.UTF8.GetBytes("hello world\nnot an ezi file\n"), ".txt");
                AssertTrue(randomTextDet.Format == ChartFormat.Unknown,
                    $"random text must not misclassify as .ezi: {randomTextDet}");

                // 4. Paired .ezi + .ez opens full editable chart; standalone .ezi opens read-only with all keysounds.
                string tmpDir = Path.Combine(Path.GetTempPath(), "djme_ezi_test_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmpDir);
                try
                {
                    var src = new PlayerData
                    {
                        SourceFormat = ChartFormat.Ez2OnEzff,
                        TickPerMinute = 192,
                        Tempo = 140f,
                        EzffMetadata = new DJMaxEditor.Files.Ez2On.EzffMetadata
                        {
                            Title = "EZI Pair Test",
                            MajorVersion = 0,
                            MinorVersion = 8,
                            OriginalResolution = 192,
                            OriginalTrackCount = 6,
                            ZeroKeysoundMappedInsNum = 1
                        }
                    };
                    var mr = new InstrumentData { InsNum = 1, Name = "00-MR.wav" };
                    var kick = new InstrumentData { InsNum = 2, Name = "KICK.wav" };
                    src.Instruments.Add(new InstrumentData { InsNum = 0, Name = "none" });
                    src.Instruments.Add(mr);
                    src.Instruments.Add(kick);
                    for (uint t = 0; t < 6; t++) src.Tracks.AddTrack(new TrackData(t));
                    src.Tracks.GetTrackAtIndex(4).AddEvent(new EventData
                    {
                        EventType = EventType.Note,
                        Tick = 48,
                        Duration = 6,
                        Instrument = kick
                    });

                    string serializedEzi;
                    byte[] ezBytes = DJMaxEditor.Files.Ez2On.EzffChartSerializer.Serialize(src, out serializedEzi, "EZI Pair Test");

                    string pairedEzPath = Path.Combine(tmpDir, "pair.ez");
                    string pairedEziPath = Path.Combine(tmpDir, "pair.ezi");
                    File.WriteAllBytes(pairedEzPath, ezBytes);
                    File.WriteAllText(pairedEziPath, serializedEzi, new UTF8Encoding(false));

                    var opener = new DJMaxEditor.Files.Ez2On.EzffOpenFile();
                    AssertTrue(DJMaxEditor.Files.Ez2On.EzffOpenFile.TryResolveCompanionEz(pairedEziPath, out string resolvedEz) &&
                               string.Equals(resolvedEz, pairedEzPath, StringComparison.OrdinalIgnoreCase),
                        "TryResolveCompanionEz must locate sibling pair.ez");
                    AssertTrue(opener.Open(pairedEziPath, out PlayerData pairedChart) && pairedChart != null,
                        "EzffOpenFile.Open on paired .ezi failed");
                    AssertTrue(!pairedChart.IsReadOnly && pairedChart.Tracks.Events.Any(e => e.EventType == EventType.Note && e.Tick == 48),
                        "paired .ezi must open the full editable companion .ez chart");

                    // 0-byte empty .ezi paired with a valid .ez must also open the companion .ez cleanly.
                    string emptyPairEz = Path.Combine(tmpDir, "emptypair.ez");
                    string emptyPairEzi = Path.Combine(tmpDir, "emptypair.ezi");
                    File.WriteAllBytes(emptyPairEz, ezBytes);
                    File.WriteAllBytes(emptyPairEzi, Array.Empty<byte>());
                    AssertTrue(opener.Open(emptyPairEzi, out PlayerData emptyPairChart) && emptyPairChart != null &&
                               !emptyPairChart.IsReadOnly &&
                               emptyPairChart.Tracks.Events.Any(e => e.EventType == EventType.Note && e.Tick == 48),
                        "0-byte .ezi with companion .ez must still open companion .ez");

                    string orphanEziPath = Path.Combine(tmpDir, "orphan.ezi");
                    File.WriteAllBytes(orphanEziPath, eziBytes);
                    AssertTrue(!DJMaxEditor.Files.Ez2On.EzffOpenFile.TryResolveCompanionEz(orphanEziPath, out _),
                        "orphan .ezi must not resolve a non-existent .ez");
                    AssertTrue(opener.Open(orphanEziPath, out PlayerData orphanChart) && orphanChart != null,
                        "EzffOpenFile.Open on standalone .ezi failed");
                    AssertTrue(orphanChart.IsReadOnly && orphanChart.SourceFormat == ChartFormat.Ez2OnEzff,
                        "standalone .ezi must open read-only as Ez2OnEzff");
                    AssertTrue(orphanChart.Instruments.Count == 4 &&
                               orphanChart.Instruments.Any(i => i.Name == "00-MR.wav" && i.InsNum > 0) &&
                               orphanChart.Instruments.Any(i => i.Name == "KICK.wav" && i.InsNum == 2) &&
                               orphanChart.Instruments.Any(i => i.Name == "SNARE.ogg" && i.InsNum == 5),
                        $"standalone .ezi must register all keysounds (including remapped ksId=0), count={orphanChart.Instruments.Count}");
                    AssertTrue(orphanChart.Tracks.Count == 1,
                        "standalone .ezi must expose a safe placeholder track");
                }
                finally
                {
                    if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
                }
            });

            Test("Phase3_VsrgPatternTransforms_RotateHalfMirrorShuffleQuantizeStretchLnAndUndo", () =>
            {
                string bms =
                    "#PLAYER 1\n" +
                    "#TITLE Transform 8K\n" +
                    "#BPM 120\n" +
                    "#WAV01 hit.ogg\n" +
                    "#00016:01000000\n" +
                    "#00011:00010000\n" +
                    "#00012:00000000\n" +
                    "#00013:00000000\n" +
                    "#00014:00000000\n" +
                    "#00015:00000000\n" +
                    "#00018:00000100\n" +
                    "#00019:00000001\n";
                PlayerData model = DJMaxEditor.Files.bms.BmsChartSerializer.Parse(bms);
                var doc = new EditorDocumentContext(model, "transform_8k.bms");
                var profile = DJMaxEditor.Modes.VsrgModeResolver.Resolve(model, DJMaxEditor.Modes.VsrgGameStyle.Ez2OnReboot);

                uint track16 = model.BmsMetadata.TrackChannels.First(kv => kv.Value == "16").Key;
                uint track11 = model.BmsMetadata.TrackChannels.First(kv => kv.Value == "11").Key;
                uint track18 = model.BmsMetadata.TrackChannels.First(kv => kv.Value == "18").Key;
                uint track19 = model.BmsMetadata.TrackChannels.First(kv => kv.Value == "19").Key;
                EventData n16 = model.Tracks.First(t => t.Idx == track16).Events.First();
                EventData n11 = model.Tracks.First(t => t.Idx == track11).Events.First();
                EventData n18 = model.Tracks.First(t => t.Idx == track18).Events.First();
                EventData n19 = model.Tracks.First(t => t.Idx == track19).Events.First();

                using (var surface = new DJMaxEditor.Controls.VerticalEditor.VerticalChartSurface())
                {
                    surface.Bind(doc);
                    surface.QuantizeDivision = 8;
                    surface.SelectAll();

                    // 1. Rotate right (+1): col 0 (track16) -> col 1 (track11), col 7 (track19) -> col 0 (track16).
                    AssertTrue(surface.RotateSelectionLanes(1), "RotateSelectionLanes(+1) must succeed");
                    AssertTrue(n16.TrackId == track11 && n19.TrackId == track16,
                        "Rotate +1 must wrap R(19)->L(16) and shift L(16)->K1(11)");
                    doc.UndoManager.Undo();
                    AssertTrue(n16.TrackId == track16 && n19.TrackId == track19, "Undo rotate must restore tracks");

                    // 2. Half-mirror right half only (cols 4..7): leaves left-half notes untouched.
                    AssertTrue(surface.MirrorHalfSelection(rightHalf: true), "MirrorHalfSelection(right) must succeed");
                    AssertTrue(n16.TrackId == track16 && n11.TrackId == track11, "Right-half mirror must not touch left half");
                    AssertTrue(n19.TrackId != track19, "Right-half mirror must flip R(19)");
                    doc.UndoManager.Undo();
                    AssertTrue(n19.TrackId == track19, "Undo right-half mirror must restore R(19)");

                    // 3. Quantize off-grid note + LN atomically in one undo step.
                    int origTick = n16.VirtualTick;
                    ushort origDur = n16.VirtualDuration;
                    n16.VirtualTick = 135; // off 1/8 grid (step = 144)
                    n16.VirtualDuration = 295; // LN, slightly off grid
                    doc.Selection.Replace(new[] { n16 });
                    AssertTrue(surface.QuantizeSelection(), "QuantizeSelection must succeed");
                    AssertTrue(n16.VirtualTick == 144 && n16.VirtualDuration == 288,
                        $"Quantize expected tick=144 dur=288, got tick={n16.VirtualTick} dur={n16.VirtualDuration}");
                    doc.UndoManager.Undo();
                    AssertTrue(n16.VirtualTick == 135 && n16.VirtualDuration == 295,
                        "Single Undo after Quantize must restore BOTH tick and duration");
                    n16.VirtualTick = origTick;
                    n16.VirtualDuration = origDur;

                    // 4. Time stretch 2x + Undo.
                    doc.Selection.Replace(new[] { n16, n11 });
                    int distBefore = n11.VirtualTick - n16.VirtualTick;
                    AssertTrue(surface.TimeStretchSelection(2.0), "TimeStretchSelection(2.0) must succeed");
                    AssertTrue(n11.VirtualTick - n16.VirtualTick == distBefore * 2,
                        "TimeStretch 2x must double spacing from anchor note");
                    doc.UndoManager.Undo();
                    AssertTrue(n11.VirtualTick - n16.VirtualTick == distBefore, "Undo TimeStretch must restore spacing");

                    // 5. Convert Tap -> LN -> Overlap Trim -> Tap.
                    var extra = new EventData
                    {
                        EventType = EventType.Note,
                        TrackId = track16,
                        VirtualTick = n16.VirtualTick + 200,
                        Instrument = n16.Instrument,
                        Duration = 6
                    };
                    model.Tracks.First(t => t.Idx == track16).AddEvent(extra);
                    doc.Selection.Replace(new[] { n16, extra });
                    AssertTrue(surface.ConvertSelectionToLongNote(), "ConvertSelectionToLongNote must extend taps to LNs");
                    AssertTrue(profile.IsLongNote(extra), "unobstructed tap must become LN");

                    // Force overlap on n16 past extra, then TrimLongNoteOverlaps must trim cleanly.
                    n16.VirtualDuration = 500;
                    AssertTrue(surface.TrimLongNoteOverlaps(), "TrimLongNoteOverlaps must resolve overlapping LN");
                    AssertTrue(n16.VirtualTick + n16.VirtualDuration < extra.VirtualTick,
                        "TrimLongNoteOverlaps must trim tail before next note on same lane");
                    AssertTrue(surface.ConvertSelectionToTap(), "ConvertSelectionToTap must revert LNs to taps");
                    AssertTrue(!profile.IsLongNote(n16) && !profile.IsLongNote(extra), "notes must be taps again");

                    // 6. Shuffle lanes + Stats check.
                    surface.SelectAll();
                    AssertTrue(surface.ShuffleSelectionLanes(seed: 42), "ShuffleSelectionLanes must produce a permutation");
                    doc.UndoManager.Undo();

                    var stats = surface.GetCurrentStats();
                    AssertTrue(stats.PlayableNotes >= 5 && stats.PeakNps >= 4.0,
                        $"ComputeStats unexpected values: notes={stats.PlayableNotes} peakNps={stats.PeakNps}");
                }
            });

            Test("Phase3_WaveformExtraction_FmodPcmAndVerticalSurfaceUnderlayRender", () =>
            {
                string tmpWav = Path.Combine(Path.GetTempPath(), "djme_wf_" + Guid.NewGuid().ToString("N") + ".wav");
                try
                {
                    // Synthesize a 0.5s 44.1kHz mono 16-bit WAV: loud 440Hz burst [0..250ms], silence [250..500ms].
                    const int sampleRate = 44100;
                    const int totalSamples = sampleRate / 2;
                    byte[] wavBytes = new byte[44 + totalSamples * 2];
                    System.Text.Encoding.ASCII.GetBytes("RIFF").CopyTo(wavBytes, 0);
                    BitConverter.GetBytes(wavBytes.Length - 8).CopyTo(wavBytes, 4);
                    System.Text.Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(wavBytes, 8);
                    BitConverter.GetBytes(16).CopyTo(wavBytes, 16);
                    BitConverter.GetBytes((short)1).CopyTo(wavBytes, 20);
                    BitConverter.GetBytes((short)1).CopyTo(wavBytes, 22);
                    BitConverter.GetBytes(sampleRate).CopyTo(wavBytes, 24);
                    BitConverter.GetBytes(sampleRate * 2).CopyTo(wavBytes, 28);
                    BitConverter.GetBytes((short)2).CopyTo(wavBytes, 32);
                    BitConverter.GetBytes((short)16).CopyTo(wavBytes, 34);
                    System.Text.Encoding.ASCII.GetBytes("data").CopyTo(wavBytes, 36);
                    BitConverter.GetBytes(totalSamples * 2).CopyTo(wavBytes, 40);
                    for (int i = 0; i < totalSamples / 2; i++)
                    {
                        short sample = (short)(Math.Sin(2.0 * Math.PI * 440.0 * i / sampleRate) * 28000.0);
                        wavBytes[44 + i * 2] = (byte)(sample & 0xFF);
                        wavBytes[44 + i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
                    }
                    File.WriteAllBytes(tmpWav, wavBytes);

                    using (var audio = new AudioPlayerFmodEx())
                    {
                        const string ctx = "wf_test_ctx";
                        audio.SetSoundContext(ctx);
                        AssertTrue(audio.LoadSound(1, tmpWav, 0), "FMOD must load synthesized PCM16 WAV");
                        audio.MarkSoundContextLoaded(ctx);

                        float[] peaks;
                        double durMs;
                        AssertTrue(audio.TryExtractSoundWaveformPeaks(ctx, 1, 80, out peaks, out durMs),
                            "TryExtractSoundWaveformPeaks must succeed on loaded FMOD sound");
                        AssertTrue(durMs >= 450.0 && peaks.Length >= 36, $"unexpected duration/peaks: {durMs}ms, len={peaks.Length}");
                        AssertTrue(peaks[5] > 0.65f, $"burst region peak too low: {peaks[5]}");
                        AssertTrue(peaks[peaks.Length - 5] < 0.05f, $"silence region peak too high: {peaks[peaks.Length - 5]}");

                        var model = new PlayerData { Tempo = 120f, TickPerMinute = 192, SourceFormat = ChartFormat.TrailerRespectV };
                        var inst = new InstrumentData { InsNum = 1, Name = "burst.wav" };
                        model.Instruments.Add(new InstrumentData { InsNum = 0, Name = "none" });
                        model.Instruments.Add(inst);
                        for (uint ti = 0; ti <= 10; ti++) model.Tracks.AddTrack(new TrackData(ti) { TrackName = "T" + ti });
                        model.Tracks.First(t => t.Idx == 3).AddEvent(new EventData { EventType = EventType.Note, TrackId = 3, Tick = 0, Instrument = inst, Duration = 6 });
                        model.Tracks.First(t => t.Idx == 4).AddEvent(new EventData { EventType = EventType.Note, TrackId = 4, Tick = 48, Instrument = inst, Duration = 6 });

                        var doc = new EditorDocumentContext(model, "wf_test.bytes");
                        using (var surface = new DJMaxEditor.Controls.VerticalEditor.VerticalChartSurface())
                        {
                            surface.AudioPlayerProvider = () => audio;
                            surface.SoundContextKeyProvider = () => ctx;
                            surface.Bind(doc);
                            var snap = surface.RebuildWaveformSync();
                            AssertTrue(snap != null && snap.HasAudio, "VerticalWaveformBuilder must produce a valid snapshot");

                            using (var bmpOff = new Bitmap(700, 500, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                            using (var bmpOn = new Bitmap(700, 500, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                            using (var gOff = Graphics.FromImage(bmpOff))
                            using (var gOn = Graphics.FromImage(bmpOn))
                            {
                                surface.ShowWaveform = false;
                                surface.RenderToGraphics(gOff, new Rectangle(0, 0, 700, 500));
                                surface.ShowWaveform = true;
                                surface.RenderToGraphics(gOn, new Rectangle(0, 0, 700, 500));

                                int diffPixels = 0;
                                for (int y = 40; y < 460; y += 2)
                                    for (int x = 60; x < 340; x += 4)
                                    {
                                        if (bmpOff.GetPixel(x, y) != bmpOn.GetPixel(x, y)) diffPixels++;
                                    }
                                AssertTrue(diffPixels > 120, $"waveform underlay produced too few visible pixels ({diffPixels})");
                            }
                        }
                    }
                }
                finally
                {
                    if (File.Exists(tmpWav))
                    {
                        try { File.Delete(tmpWav); } catch { }
                    }
                }
            });

            Test("UiFix_ScrolledTrackLabelNoOverlap_And_PlayTickDialogTimeSync", () =>
            {
                // 1. Verify PlayTickDialog time formatting & parsing across all supported formats.
                AssertTrue(PlayTickDialog.FormatTimeMs(0) == "00:00.000", "0ms format");
                AssertTrue(PlayTickDialog.FormatTimeMs(62345) == "01:02.345", "mm:ss.fff format");
                AssertTrue(PlayTickDialog.FormatTimeMs(3661500) == "01:01:01.500", "hh:mm:ss.fff format");

                double parsedMs;
                AssertTrue(PlayTickDialog.TryParseTimeToMs("01:02.345", out parsedMs) && Math.Abs(parsedMs - 62345.0) < 0.5, "parse mm:ss.fff");
                AssertTrue(PlayTickDialog.TryParseTimeToMs("00:02:302", out parsedMs) && Math.Abs(parsedMs - 2302.0) < 0.5, "parse legacy mm:ss:fff");
                AssertTrue(PlayTickDialog.TryParseTimeToMs("28.5", out parsedMs) && Math.Abs(parsedMs - 28500.0) < 0.5, "parse raw seconds");
                AssertTrue(!PlayTickDialog.TryParseTimeToMs("abc", out _), "invalid time must fail");

                // 2. Verify PlayTickDialog dark theme, title, and two-way Time <-> Tick sync on multi-BPM chart.
                var model = new PlayerData { Tempo = 120f, TickPerMinute = 192 };
                var tr0 = new TrackData(0) { TrackName = "Track_00" };
                var tr1 = new TrackData(1) { TrackName = "Track_01" };
                model.Tracks.AddTrack(tr0);
                model.Tracks.AddTrack(tr1);
                tr0.AddEvent(new EventData { EventType = EventType.Tempo, TrackId = 0, Tick = 192, Tempo = 240f });

                using (var dlg = new PlayTickDialog(96, model, PlayPositionFocus.Time))
                {
                    AssertTrue(dlg.TargetTick == 96, "initial tick preserved");
                    AssertTrue(dlg.Text == "Jump to Time", $"unexpected Time dialog title: {dlg.Text}");
                    AssertTrue(dlg.FormBorderStyle == FormBorderStyle.FixedDialog && !dlg.MaximizeBox && !dlg.MinimizeBox,
                        "PlayTickDialog must be a clean FixedDialog without min/max buttons");
                    AssertTrue(dlg.BackColor.R < 40 && dlg.BackColor.G < 50 && dlg.BackColor.B < 65,
                        "PlayTickDialog must use dark Studio theme background");
                    dlg.SetTick = "288";
                    AssertTrue(dlg.TargetTick == 288, "SetTick updates TargetTick");
                }

                // 3. Verify TracksRenderer does not clamp exiting Track 0 label down onto Track 1 when scrolled to y=116.
                var evRenderer = new DJMaxEditor.Controls.Editor.Renderers.EventsRenderer();
                var znRenderer = new DJMaxEditor.Controls.Editor.Renderers.ZonesRenderer();
                using (var tracksRenderer = new DJMaxEditor.Controls.Editor.Renderers.TracksRenderer(evRenderer, znRenderer))
                using (var bmpBoth = new Bitmap(420, 200, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (var bmpOnlyTrack1 = new Bitmap(420, 200, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    // Render both Track 0 and Track 1 scrolled to boundsY=116 (only 4 virtual units of Track 0 remain visible).
                    var bounds = new Rectangle(0, 116, 420, 200);
                    var drawable = new Rectangle(0, 0, 2000, 240);
                    var gw = new DJMaxEditor.Controls.Editor.GraphicsWrapper();

                    using (var g = Graphics.FromImage(bmpBoth))
                    {
                        g.Clear(Color.Black);
                        gw.UpdateGraphics(g);
                        gw.BeginDeviceSpace(1f, 1f, 0f, -116f);
                        tracksRenderer.RenderTrackChrome(gw, model.Tracks, bounds, drawable);
                        gw.EndDeviceSpace();
                    }

                    // Reference: render ONLY Track 1 at the exact same scroll offset.
                    var onlyT1 = new TracksList();
                    onlyT1.AddTrack(new TrackData(1) { TrackName = "Track_01" });
                    using (var g = Graphics.FromImage(bmpOnlyTrack1))
                    {
                        g.Clear(Color.Black);
                        gw.UpdateGraphics(g);
                        gw.BeginDeviceSpace(1f, 1f, 0f, -116f);
                        tracksRenderer.RenderTrackChrome(gw, onlyT1, bounds, drawable);
                        gw.EndDeviceSpace();
                    }

                    int diffs = 0;
                    for (int y = 0; y < 40; y++)
                        for (int x = 0; x < 300; x++)
                        {
                            if (bmpBoth.GetPixel(x, y) != bmpOnlyTrack1.GetPixel(x, y)) diffs++;
                        }
                    AssertTrue(diffs == 0,
                        $"Scrolled-off Track 0 label bled {diffs} pixels onto Track 1 label area!");
                }
            });

            Test("Audit2_PtCodec_EncryptsPtV0ZeroInstrumentAndHighInsNumV1", () =>
            {
                // 1. PT v1 with first InsNum = 50 (> 10) must still encrypt properly and round-trip.
                var modelV1 = new PlayerData { Version = 1, Tempo = 135f, TickPerMinute = 192 };
                var inst50 = new InstrumentData { InsNum = 50, Name = "kick50.ogg" };
                modelV1.Instruments.Add(inst50);
                var tr = new TrackData(0) { TrackName = "T0" };
                tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 48, Instrument = inst50, Duration = 6 });
                modelV1.Tracks.AddTrack(tr);

                string tmpPt = Path.Combine(Path.GetTempPath(), "djme_ptv1_" + Guid.NewGuid().ToString("N") + ".pt");
                try
                {
                    var saver = new PTSaveFile();
                    AssertTrue(saver.Save(tmpPt, modelV1), "PTSaveFile must save PT v1");
                    byte[] plain = File.ReadAllBytes(tmpPt);
                    byte[] enc = PtCodec.Encrypt(plain);
                    AssertTrue(!plain.SequenceEqual(enc), "PtCodec.Encrypt must transform PT v1 with InsNum=50");
                    byte[] dec = PtCodec.Decrypt(enc);
                    AssertTrue(plain.SequenceEqual(dec), "PtCodec.Decrypt must restore exact PT v1 bytes");
                }
                finally
                {
                    if (File.Exists(tmpPt)) File.Delete(tmpPt);
                }

                // 2. 0-instrument PT v1 (first body dword = "EZTR" > 10) must also encrypt & round-trip.
                var modelZeroIns = new PlayerData { Version = 1, Tempo = 120f, TickPerMinute = 192 };
                modelZeroIns.Tracks.AddTrack(new TrackData(0) { TrackName = "T0" });
                string tmpZero = Path.Combine(Path.GetTempPath(), "djme_ptzero_" + Guid.NewGuid().ToString("N") + ".pt");
                try
                {
                    AssertTrue(new PTSaveFile().Save(tmpZero, modelZeroIns), "PTSaveFile must save 0-instrument chart");
                    byte[] plain = File.ReadAllBytes(tmpZero);
                    byte[] enc = PtCodec.Encrypt(plain);
                    AssertTrue(!plain.SequenceEqual(enc), "PtCodec.Encrypt must encrypt 0-instrument chart");
                    byte[] dec = PtCodec.Decrypt(enc);
                    AssertTrue(plain.SequenceEqual(dec), "PtCodec.Decrypt must restore 0-instrument chart");
                }
                finally
                {
                    if (File.Exists(tmpZero)) File.Delete(tmpZero);
                }

                // 3. PT v0 chart must encrypt & round-trip cleanly.
                var modelV0 = new PlayerData { Version = 0, Tempo = 128f, TickPerMinute = 192 };
                var inst20 = new InstrumentData { InsNum = 20, Name = "snare.wav" };
                modelV0.Instruments.Add(inst20);
                var tr0 = new TrackData(0) { TrackName = "T0" };
                tr0.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 12, Instrument = inst20, Duration = 6 });
                modelV0.Tracks.AddTrack(tr0);
                string tmpV0 = Path.Combine(Path.GetTempPath(), "djme_ptv0_" + Guid.NewGuid().ToString("N") + ".pt");
                try
                {
                    AssertTrue(new PTSaveFile().Save(tmpV0, modelV0), "PTSaveFile must save PT v0");
                    byte[] plain = File.ReadAllBytes(tmpV0);
                    byte[] enc = PtCodec.Encrypt(plain);
                    AssertTrue(!plain.SequenceEqual(enc), "PtCodec.Encrypt must encrypt PT v0");
                    byte[] dec = PtCodec.Decrypt(enc);
                    AssertTrue(plain.SequenceEqual(dec), "PtCodec.Decrypt must restore PT v0");
                }
                finally
                {
                    if (File.Exists(tmpV0)) File.Delete(tmpV0);
                }
            });

            Test("Audit2_TrackDataAndTracksList_ConcurrentReadersAndWritersSafe", () =>
            {
                var tracks = new TracksList();
                var track = new TrackData(0) { TrackName = "T0" };
                tracks.AddTrack(track);

                Exception workerError = null;
                bool stop = false;

                var reader = new Thread(() =>
                {
                    try
                    {
                        while (!Volatile.Read(ref stop))
                        {
                            foreach (var t in tracks)
                            {
                                foreach (var ev in t.Events)
                                {
                                    var _ = ev.VirtualTick;
                                }
                            }
                            var flat = tracks.Events;
                            var __ = tracks.MaxTick + flat.Length;
                        }
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref workerError, ex, null);
                    }
                });

                reader.Start();
                try
                {
                    var added = new List<EventData>();
                    for (int i = 0; i < 400 && Volatile.Read(ref workerError) == null; i++)
                    {
                        var ev = new EventData { EventType = EventType.Note, TrackId = 0, Tick = i * 4, Duration = 6 };
                        track.AddEvent(ev);
                        added.Add(ev);
                        if ((i & 7) == 0 && added.Count > 4)
                        {
                            track.RemoveEvent(added[0]);
                            added.RemoveAt(0);
                        }
                        track.Volume = (byte)(i & 127);
                    }
                }
                finally
                {
                    Volatile.Write(ref stop, true);
                    AssertTrue(reader.Join(3000), "concurrent reader thread hung");
                }
                AssertTrue(workerError == null, "concurrent TrackData/TracksList threw: " + workerError);
            });

            Test("Audit2_SelectionPrunesOnUndo_And_VirtualDurationUndoPreservesSubTick", () =>
            {
                var model = new PlayerData { Tempo = 120f, TickPerMinute = 192 };
                var tr0 = new TrackData(0) { TrackName = "T0" };
                var tr1 = new TrackData(1) { TrackName = "T1" };
                model.Tracks.AddTrack(tr0);
                model.Tracks.AddTrack(tr1);
                var doc = new EditorDocumentContext(model, "undo_test.pt");

                var template = new EventData { EventType = EventType.Note, TrackId = 0, VirtualTick = 24, VirtualDuration = 15 };
                EventData created = doc.Edits.CreateEvent(template, 0, 24);
                AssertTrue(created != null, "CreateEvent must succeed");
                doc.Selection.Replace(new[] { created });
                AssertTrue(doc.Selection.Contains(created), "created note selected");

                // Undoing creation must prune the deleted note from Selection so ghost notes cannot resurrect.
                doc.UndoManager.Undo();
                AssertTrue(!doc.Selection.Contains(created) && doc.Selection.Count == 0,
                    "Undo of CreateEvent must prune removed note from Selection");

                // Redo restores the note; test sub-tick VirtualDuration undo preservation.
                doc.UndoManager.Redo();
                created.VirtualDuration = 15; // 2.5 native ticks
                var change = new SetEventPropertiesAction.EventPropertyChange(
                    created, SetEventPropertiesAction.EventPropertyKind.VirtualDuration, 15, 27);
                var propAction = new SetEventPropertiesAction(new[] { change });
                doc.UndoManager.ExecAction(propAction);
                AssertTrue(created.VirtualDuration == 27, "ExecAction must set VirtualDuration=27");
                doc.UndoManager.Undo();
                AssertTrue(created.VirtualDuration == 15, $"Undo must restore exact sub-tick VirtualDuration=15, got {created.VirtualDuration}");

                // MoveEventAction must deduplicate duplicate EventData references.
                var dupMove = new MoveEventAction(model, new List<EventData> { created, created }, 0, 12);
                dupMove.Redo();
                AssertTrue(created.VirtualTick == 36, $"deduplicated move should advance once to 36, got {created.VirtualTick}");
                dupMove.Undo();
                AssertTrue(created.VirtualTick == 24, "deduplicated move undo should return to 24");

                // MoveEventsExplicit must reject invalid SourceTrack.
                bool invalidMove = doc.Edits.MoveEventsExplicit(new[]
                {
                    new MoveEventsAction.EventMove(created, sourceTrack: 99, sourceTick: 24, destinationTrack: 1, destinationTick: 48)
                });
                AssertTrue(!invalidMove, "MoveEventsExplicit must reject mismatched SourceTrack");
                AssertTrue(created.TrackId == 0 && created.VirtualTick == 24, "failed move must leave event untouched");
            });

            Test("Audit2_Clipboard_DuplicatePreservesClipboard_And_NameFirstRemap", () =>
            {
                var modelA = new PlayerData { Tempo = 120f, TickPerMinute = 192 };
                var instA1 = new InstrumentData { InsNum = 1, Name = "kick.ogg" };
                var instA2 = new InstrumentData { InsNum = 2, Name = "snare.ogg" };
                modelA.Instruments.Add(instA1);
                modelA.Instruments.Add(instA2);
                var trA = new TrackData(0) { TrackName = "T0" };
                var noteA1 = new EventData { EventType = EventType.Note, TrackId = 0, VirtualTick = 0, Instrument = instA1, Duration = 6 };
                var noteA2 = new EventData { EventType = EventType.Note, TrackId = 0, VirtualTick = 24, Instrument = instA2, Duration = 6 };
                trA.AddEvent(noteA1);
                trA.AddEvent(noteA2);
                modelA.Tracks.AddTrack(trA);

                var docA = new EditorDocumentContext(modelA, "a.pt");
                docA.Selection.Replace(new[] { noteA1 });
                AssertTrue(docA.Clipboard.CopySelection(), "CopySelection must succeed");

                // DuplicateSelection of noteA2 must NOT overwrite clipboard (which still holds noteA1/kick.ogg).
                docA.Selection.Replace(new[] { noteA2 });
                var duplicated = docA.Clipboard.DuplicateSelection(24);
                AssertTrue(duplicated != null && duplicated.Count == 1, "DuplicateSelection must succeed");
                AssertTrue(trA.Events.Count() == 3, "DuplicateSelection must insert a duplicate note");

                // Paste into docB where "kick.ogg" has InsNum=7 (different InsNum, same Name).
                var modelB = new PlayerData { Tempo = 120f, TickPerMinute = 192 };
                var instB1 = new InstrumentData { InsNum = 1, Name = "hihat.ogg" };
                var instB7 = new InstrumentData { InsNum = 7, Name = "kick.ogg" };
                modelB.Instruments.Add(instB1);
                modelB.Instruments.Add(instB7);
                var trB = new TrackData(0) { TrackName = "T0" };
                modelB.Tracks.AddTrack(trB);

                var docB = new EditorDocumentContext(modelB, "b.pt");
                var pasted = docB.Clipboard.PasteAt(48);
                AssertTrue(pasted != null && pasted.Count == 1, "PasteAt must succeed");
                EventData pastedNote = trB.Events.First();
                AssertTrue(ReferenceEquals(pastedNote.Instrument, instB7),
                    $"paste must keep kick.ogg on clipboard and match by Name to InsNum=7, got InsNum={pastedNote.Instrument?.InsNum}");
            });

            Test("Audit2_SafeChartPath_DriveRootReservedNamesAndSkinManifestTraversal", () =>
            {
                string resolved;
                AssertTrue(SafeChartPath.TryResolveContainedPath("D:\\", "audio/song.ogg", out resolved),
                    "drive-root base directory D:\\ must resolve normal relative paths");
                AssertTrue(resolved.StartsWith("D:\\", StringComparison.OrdinalIgnoreCase),
                    "drive-root resolved path must remain rooted at D:\\");

                AssertTrue(!SafeChartPath.TryResolveContainedPath("D:\\charts", "CON.wav", out _),
                    "Windows reserved device name CON.wav must be rejected");
                AssertTrue(!SafeChartPath.TryResolveContainedPath("D:\\charts", "sub/NUL", out _),
                    "Windows reserved device name NUL must be rejected");
                AssertTrue(!SafeChartPath.TryResolveContainedPath("D:\\charts", "COM1.ogg", out _),
                    "Windows reserved device name COM1.ogg must be rejected");

                // Skin manifest with ..\ traversal must be rejected / not load outside directory.
                string tmpSkinRoot = Path.Combine(Path.GetTempPath(), "djme_skinsec_" + Guid.NewGuid().ToString("N"));
                string skinDir = Path.Combine(tmpSkinRoot, "malicious_theme");
                Directory.CreateDirectory(skinDir);
                string outsidePng = Path.Combine(tmpSkinRoot, "secret.png");
                try
                {
                    using (var bmp = new Bitmap(8, 8))
                    {
                        bmp.Save(outsidePng, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    File.WriteAllText(Path.Combine(skinDir, "theme.json"),
                        "{\"id\":\"mal\",\"displayName\":\"Mal\",\"files\":{\"topBg\":\"../secret.png\"}}");
                    var desc = new TechnikaStageThemeDescriptor("mal", "Mal", skinDir);
                    using (TechnikaStageTheme theme = TechnikaStageTheme.Load(desc))
                    {
                        AssertTrue(theme == null || theme.TopBg == null,
                            "TechnikaStageTheme must block ../ path traversal in theme.json");
                    }
                }
                finally
                {
                    try { Directory.Delete(tmpSkinRoot, true); } catch { }
                }
            });

            Test("Audit2_ByteArrayStream_ClearsStaleBytesAndGuardsOverflow", () =>
            {
                var stream = new ByteArrayStream(new byte[] { 1, 2, 3, 4, 5, 6 });
                stream.SetLength(2);
                stream.SetLength(6);
                stream.Position = 0;
                var buf = new byte[6];
                AssertTrue(stream.Read(buf, 0, 6) == 6, "read after shrink+grow");
                AssertTrue(buf[0] == 1 && buf[1] == 2 && buf[2] == 0 && buf[3] == 0 && buf[4] == 0 && buf[5] == 0,
                    "SetLength shrink+grow must zero stale bytes");

                // Overflow check on offset + count.
                bool threw = false;
                try
                {
                    stream.Read(buf, int.MaxValue - 2, 10);
                }
                catch (ArgumentException)
                {
                    threw = true;
                }
                AssertTrue(threw, "ByteArrayStream.Read must throw ArgumentException on offset+count overflow");
            });

            Test("Audit2_BmsAndBmson_TouchingLNs_StopEvents_ScratchLane_And_BomDetection", () =>
            {
                // 1. UTF-8 BOM classic BMS must be detected as BmsClassic.
                byte[] bmsWithBom = Encoding.UTF8.GetPreamble().Concat(
                    Encoding.UTF8.GetBytes("#TITLE Test\r\n#BPM 130\r\n#WAV01 kick.ogg\r\n#00111:0100\r\n")).ToArray();
                var det = ChartFormatDetector.Detect(bmsWithBom, ".bms");
                AssertTrue(det.Format == ChartFormat.BmsClassic, $"UTF-8 BOM BMS must detect as BmsClassic, got {det.Format}");

                // 2. Touching LN tail and next LN head at same tick + Infinity BPM filtering.
                var model = new PlayerData { Tempo = 140f, TickPerMinute = 192, SourceFormat = ChartFormat.BmsClassic };
                model.BmsMetadata = new BmsMetadata();
                model.BmsMetadata.TrackChannels[0] = "11";
                var inst = new InstrumentData { InsNum = 1, Name = "lead.ogg" };
                model.Instruments.Add(inst);
                var tr = new TrackData(0) { TrackName = "1P Key 1" };
                tr.AddEvent(new EventData { EventType = EventType.Tempo, TrackId = 0, Tick = 0, Tempo = float.PositiveInfinity });
                tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 0, Instrument = inst, Duration = 48 });
                tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 48, Instrument = inst, Duration = 48 });
                model.Tracks.AddTrack(tr);

                string bmsText = BmsChartSerializer.Serialize(model);
                AssertTrue(!bmsText.Contains("Infinity"), "BmsChartSerializer must skip NaN/Infinity BPM");
                var reparsed = BmsChartSerializer.Parse(bmsText);
                int lnCount = reparsed.Tracks.Events.Count(e => e.EventType == EventType.Note && e.Duration > 6);
                AssertTrue(lnCount == 2, $"touching LNs must both survive round-trip, got {lnCount}");

                // 3. BMSON stop_events + scratch channel "16" -> x=8.
                var bmsonModel = new PlayerData { Tempo = 120f, TickPerMinute = 192, SourceFormat = ChartFormat.BmsClassic };
                bmsonModel.BmsMetadata = new BmsMetadata();
                bmsonModel.BmsMetadata.TrackChannels[0] = "16";
                bmsonModel.Instruments.Add(inst);
                var trScratch = new TrackData(0) { TrackName = "Scratch" };
                trScratch.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 48, Instrument = inst, Duration = 0 });
                bmsonModel.Tracks.AddTrack(trScratch);
                bmsonModel.Stops.Add(new ChartStopEvent(96 * EventData.VirtualTickSize, 24.0));

                string bmsonJson = BmsonChartSerializer.Serialize(bmsonModel);
                AssertTrue(bmsonJson.Contains("\"stop_events\""), "BMSON export must emit stop_events from PlayerData.Stops");
                AssertTrue(bmsonJson.Contains("\"x\": 8") || bmsonJson.Contains("\"x\":8"),
                    "BMSON export must map BMS scratch channel 16 to x=8");
            });

            Test("Audit2_Techmania_ShortDragRepeatHold_StopsSync_And_NegativePulseRejected", () =>
            {
                // 1. Short Drag & RepeatHold (<= 30 pulses) must remain Drag/RepeatHold when serialized from Techmania source.
                var model = new PlayerData { Tempo = 120f, TickPerMinute = 192, SourceFormat = ChartFormat.TechmaniaTrack };
                var inst = new InstrumentData { InsNum = 1, Name = "hit.ogg" };
                model.Instruments.Add(inst);
                var tr0 = new TrackData(0) { TrackName = "Lane 0" };
                // VirtualDuration = 18 (3 native ticks -> <= 30 pulses) on BasicNote (Drag) and RepeatNote (RepeatHold).
                tr0.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 0, Duration = 3, VirtualDuration = 18, Attribute = (byte)EventAttribute.BasicNote, Instrument = inst });
                tr0.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 24, Duration = 3, VirtualDuration = 18, Attribute = (byte)EventAttribute.RepeatNote, Instrument = inst });
                tr0.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 48, Duration = 0, Attribute = (byte)EventAttribute.RepeatNoteEnd, Instrument = inst });
                model.Tracks.AddTrack(tr0);
                model.Stops.Add(new ChartStopEvent(96 * EventData.VirtualTickSize, 48.0));

                string techJson = TechmaniaChartSerializer.Serialize(model);
                AssertTrue(techJson.Contains("\"packedDragNotes\"") && techJson.Contains("\"packedNodes\""),
                    "short .tech Drag (VirtualDuration>0) must stay Drag in packedDragNotes");
                AssertTrue(techJson.Contains("RepeatHeadHold"),
                    "short .tech RepeatNote (VirtualDuration>0) must stay RepeatHeadHold");
                AssertTrue(techJson.Contains("\"timeStops\""), "Techmania writer must serialize PlayerData.Stops to timeStops");

                var loaded = TechmaniaChartSerializer.Parse(Encoding.UTF8.GetBytes(techJson), 0);
                AssertTrue(loaded.Stops.Count == 1, $"Techmania parser must load timeStops into PlayerData.Stops, got {loaded.Stops.Count}");

                // 2. Negative pulse must be rejected with ChartLoadException.
                string badTech = "{\"version\":\"3\",\"trackMetadata\":{\"title\":\"Bad\"},\"patterns\":[{\"patternMetadata\":{\"initBpm\":120,\"playableLanes\":4},\"packedNotes\":[\"0,-10,0,hit.ogg,100,0\"]}]}";
                bool rejected = false;
                try
                {
                    TechmaniaChartSerializer.Parse(Encoding.UTF8.GetBytes(badTech), 0);
                }
                catch (ChartLoadException)
                {
                    rejected = true;
                }
                AssertTrue(rejected, "TechmaniaChartSerializer must reject negative note pulses");
            });

            Test("Audit2_Ezff_TitlePreserved_ZeroKsSilentNote_And_Utf8BoundaryTruncation", () =>
            {
                var model = new PlayerData
                {
                    Tempo = 128f,
                    TickPerMinute = 192,
                    SourceFormat = ChartFormat.Ez2OnEzff,
                    EzffMetadata = new DJMaxEditor.Files.Ez2On.EzffMetadata
                    {
                        Title = "你好世界_VeryLongChartTitle_测试多字节截断安全性_1234567890_ExtraBytes_填充超长标题边界测试",
                        ZeroKeysoundMappedInsNum = 1
                    }
                };
                var inst0 = new InstrumentData { InsNum = 1, Name = "zero_ks.ogg" }; // mapped to ksId 0 when ZeroKeysoundMappedInsNum == 1
                model.Instruments.Add(inst0);
                var tr = new TrackData(0) { TrackName = "Key 1" };
                // Silent note (Instrument == null) must NOT collide with ksId 0.
                tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 12, Instrument = null, Duration = 6 });
                tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 24, Instrument = inst0, Duration = 6 });
                model.Tracks.AddTrack(tr);

                string eziOut;
                byte[] ezBytes = DJMaxEditor.Files.Ez2On.EzffChartSerializer.Serialize(model, out eziOut);
                var reparsed = DJMaxEditor.Files.Ez2On.EzffChartSerializer.Parse(ezBytes, eziOut);
                AssertTrue(reparsed.EzffMetadata != null && !string.IsNullOrEmpty(reparsed.EzffMetadata.Title),
                    "EzffChartSerializer must preserve EzffMetadata.Title");
                AssertTrue(!reparsed.EzffMetadata.Title.Contains("\uFFFD"),
                    "UTF-8 fixed-width truncation must never split multi-byte characters (no U+FFFD)");
                var reparsedNotes = reparsed.Tracks.Events.Where(e => e.EventType == EventType.Note).ToList();
                AssertTrue(reparsedNotes.Count == 2 &&
                    (reparsedNotes[0].Instrument == null || reparsedNotes[0].Instrument.InsNum == 0) &&
                    reparsedNotes[1].Instrument != null &&
                    string.Equals(reparsedNotes[1].Instrument.Name, "zero_ks.ogg", StringComparison.OrdinalIgnoreCase),
                    "silent note must not collide with keysound ID 0 when ZeroKeysoundMappedInsNum is set");
            });

            Test("Audit2_TQTrailer_TrackNameEmptyChartAndInvalidTempoGuards", () =>
            {
                // Empty chart must pad cleanly and reopen without malformed offset error.
                var emptyModel = new PlayerData { Tempo = 132f, TickPerMinute = 192, SourceFormat = ChartFormat.TrailerRespectV };
                emptyModel.Tracks.AddTrack(new TrackData(0) { TrackName = "CustomLaneAlpha" });
                string tmpBytes = Path.Combine(Path.GetTempPath(), "djme_tq_" + Guid.NewGuid().ToString("N") + ".bytes");
                try
                {
                    AssertTrue(new TQSaveFile().Save(tmpBytes, emptyModel), "TQSaveFile must save empty chart with custom track name");
                    byte[] raw = File.ReadAllBytes(tmpBytes);
                    TrailerReadResult stats;
                    PlayerData loaded = TrailerChartReader.Read(raw, false, out stats);
                    AssertTrue(loaded.Tracks.Count == 1, "empty chart reopened with 1 track");
                    AssertTrue(loaded.Tracks.First().TrackName == "CustomLaneAlpha",
                        $"TQSaveFile must preserve TrackName, got '{loaded.Tracks.First().TrackName}'");
                }
                finally
                {
                    if (File.Exists(tmpBytes)) File.Delete(tmpBytes);
                }
            });

            Test("Audit2_VsrgProfileUniqueTracks_And_PatternTransformsOverflowGuards", () =>
            {
                var model = new PlayerData { Tempo = 120f, TickPerMinute = 192, SourceFormat = ChartFormat.PtffDecrypted };
                var inst = new InstrumentData { InsNum = 1, Name = "k.ogg" };
                model.Instruments.Add(inst);
                // Sparse tracks: 0, 2, 5, 6
                foreach (uint idx in new uint[] { 0, 2, 5, 6 })
                {
                    var t = new TrackData(idx) { TrackName = "T" + idx };
                    t.AddEvent(new EventData { EventType = EventType.Note, TrackId = idx, Tick = 12, Instrument = inst, Duration = 6 });
                    model.Tracks.AddTrack(t);
                }
                var profile = DJMaxEditor.Modes.VsrgModeResolver.Resolve(model, keyCountOverride: 4);
                var uniqueTracks = new HashSet<uint>(profile.Lanes.Select(l => l.SourceTrackIdx));
                AssertTrue(uniqueTracks.Count == profile.Lanes.Count,
                    "VsrgModeProfile must never assign duplicate SourceTrackIdx across lanes");

                // Pattern transform overflow guards (huge stretch factor & near-ushort-max LN duration).
                var noteA = new EventData { EventType = EventType.Note, TrackId = 0, VirtualTick = 1000, VirtualDuration = 65000 };
                var noteB = new EventData { EventType = EventType.Note, TrackId = 0, VirtualTick = 100000, VirtualDuration = 65000 };
                var stretched = DJMaxEditor.Modes.VsrgPatternTransforms.BuildTimeStretch(new[] { noteA, noteB }, profile, 1e12);
                AssertTrue(stretched.Moves.Count == 0 && stretched.Resizes.Count == 0,
                    "BuildTimeStretch must abort safely to Empty on extreme tick overflow");
                var quantized = DJMaxEditor.Modes.VsrgPatternTransforms.BuildQuantize(new[] { noteA }, profile, 4, 192 * EventData.VirtualTickSize);
                AssertTrue(quantized.Resizes.All(r => r.DestinationDuration <= ushort.MaxValue && r.DestinationDuration >= 36),
                    "BuildQuantize must clamp VirtualDuration cleanly without ushort wraparound");
            });

            Test("Audit2_BgaClockMap_HonorsStopsAndExtremeBpmOverflow", () =>
            {
                var model = new PlayerData { Tempo = 120f, TickPerMinute = 192 };
                var tr = new TrackData(0) { TrackName = "T0" };
                tr.AddEvent(new EventData { EventType = EventType.Tempo, TrackId = 0, Tick = 0, Tempo = 120f });
                model.Tracks.AddTrack(tr);
                // Add a 1-beat (48 native ticks = 500ms at 120 BPM) stop at native tick 48.
                model.Stops.Add(new ChartStopEvent(48 * EventData.VirtualTickSize, 48.0));

                var clock = new BgaClockMap();
                clock.Load(model);
                // At 120 BPM, 96 native ticks = 2 beats = 1000ms + 500ms stop = 1500ms.
                double msAt96 = clock.TimeForVirtualTick(96 * EventData.VirtualTickSize).TotalMilliseconds;
                AssertTrue(Math.Abs(msAt96 - 1500.0) < 5.0,
                    $"BgaClockMap must include stop duration (expected ~1500ms, got {msAt96:F1}ms)");

                // Extreme BPM / tick must never throw OverflowException.
                var extremeModel = new PlayerData { Tempo = float.PositiveInfinity, TickPerMinute = 192 };
                extremeModel.Tracks.AddTrack(new TrackData(0));
                clock.Load(extremeModel);
                TimeSpan tExtreme = clock.TimeForVirtualTick(int.MaxValue);
                AssertTrue(tExtreme >= TimeSpan.Zero, "BgaClockMap must clamp extreme BPM/tick cleanly");
            });

            Test("Audit2_StudioDesignSystemFontCache_PlayTickOverflow_And_TechnikaChainSameTickTieBreak", () =>
            {
                // 1. StudioDesignSystem caches shared Font instances.
                Font f1 = StudioDesignSystem.BodyFont(9f, FontStyle.Regular);
                Font f2 = StudioDesignSystem.BodyFont(9f, FontStyle.Regular);
                AssertTrue(ReferenceEquals(f1, f2), "StudioDesignSystem.BodyFont must return cached Font instance");
                Font u1 = StudioDesignSystem.UtilityFont(8.5f, FontStyle.Bold);
                Font u2 = StudioDesignSystem.UtilityFont(8.5f, FontStyle.Bold);
                AssertTrue(ReferenceEquals(u1, u2), "StudioDesignSystem.UtilityFont must return cached Font instance");

                // 2. PlayTickDialog overflow & Infinity guards.
                string hugeFmt = PlayTickDialog.FormatTimeMs(1e30);
                AssertTrue(!string.IsNullOrEmpty(hugeFmt) && !hugeFmt.StartsWith("-"),
                    $"FormatTimeMs must clamp huge double without overflow, got '{hugeFmt}'");
                AssertTrue(!PlayTickDialog.TryParseTimeToMs("1e308", out _),
                    "TryParseTimeToMs must reject values that overflow to Infinity");

                // 3. TechnikaChainTopology same-tick tie-break: PressNoteEnd closes first span before PressNote starts next.
                var tracks = new TracksList();
                var l0 = new TrackData(0);
                var l1 = new TrackData(1);
                var l2 = new TrackData(2);
                tracks.AddTrack(l0);
                tracks.AddTrack(l1);
                tracks.AddTrack(l2);

                l0.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 10, Attribute = (byte)EventAttribute.PressNote, Duration = 6 });
                var mid1 = new EventData { EventType = EventType.Note, TrackId = 1, Tick = 20, Attribute = (byte)EventAttribute.BasicNote, Duration = 6 };
                l1.AddEvent(mid1);
                // At tick 30: lane 2 has PressNoteEnd closing span 1, lane 0 starts span 2 (PressNote)!
                l2.AddEvent(new EventData { EventType = EventType.Note, TrackId = 2, Tick = 30, Attribute = (byte)EventAttribute.PressNoteEnd, Duration = 6 });
                l0.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 30, Attribute = (byte)EventAttribute.PressNote, Duration = 6 });
                l1.AddEvent(new EventData { EventType = EventType.Note, TrackId = 1, Tick = 40, Attribute = (byte)EventAttribute.PressNoteEnd, Duration = 6 });

                var implicitNodes = TechnikaChainTopology.FindImplicitChainNodes(tracks);
                AssertTrue(implicitNodes.Contains(mid1),
                    "same-tick PressNoteEnd must close span 1 before lane-0 PressNote opens span 2");
            });

            Test("Bugfix_BgmTrackMuteUnmute_PreservesRunningVoiceAndRestoresPreMutedBgm", () =>
            {
                string tmpWav = Path.Combine(Path.GetTempPath(), "djme_bgm_mute_" + Guid.NewGuid().ToString("N") + ".wav");
                try
                {
                    const int sampleRate = 22050;
                    const int totalSamples = sampleRate * 2; // 2 seconds
                    byte[] wavBytes = new byte[44 + totalSamples * 2];
                    System.Text.Encoding.ASCII.GetBytes("RIFF").CopyTo(wavBytes, 0);
                    BitConverter.GetBytes(wavBytes.Length - 8).CopyTo(wavBytes, 4);
                    System.Text.Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(wavBytes, 8);
                    BitConverter.GetBytes(16).CopyTo(wavBytes, 16);
                    BitConverter.GetBytes((short)1).CopyTo(wavBytes, 20);
                    BitConverter.GetBytes((short)1).CopyTo(wavBytes, 22);
                    BitConverter.GetBytes(sampleRate).CopyTo(wavBytes, 24);
                    BitConverter.GetBytes(sampleRate * 2).CopyTo(wavBytes, 28);
                    BitConverter.GetBytes((short)2).CopyTo(wavBytes, 32);
                    BitConverter.GetBytes((short)16).CopyTo(wavBytes, 34);
                    System.Text.Encoding.ASCII.GetBytes("data").CopyTo(wavBytes, 36);
                    BitConverter.GetBytes(totalSamples * 2).CopyTo(wavBytes, 40);
                    File.WriteAllBytes(tmpWav, wavBytes);

                    using (var audio = new AudioPlayerFmodEx())
                    {
                        audio.SetSoundContext("bgm_mute_test");
                        AssertTrue(audio.LoadSound(1, tmpWav, 0), "FMOD must load 2s WAV");
                        AssertTrue(audio.PlaySound(7, 1, 1.0f, 64), "PlaySound on BGM track 7 must succeed");
                        AssertTrue(audio.IsSoundPlayingOnTrack(7, 1), "IsSoundPlayingOnTrack must report live BGM voice");

                        // Muting track 7 must mute the FMOD channel in-place without stopping it.
                        AssertTrue(audio.SetTrackMuted(7, true), "SetTrackMuted(true) must succeed");
                        FMODEX.Channel ch = audio.GetLatestChannel(7);
                        AssertTrue(ch != null, "BGM channel must remain tracked after mute");
                        bool isPlaying = false;
                        bool isMuted = false;
                        AssertTrue(ch.isPlaying(ref isPlaying) == FMODEX.RESULT.OK && isPlaying,
                            "Muted BGM channel must stay alive/playing so unmute resumes seamlessly");
                        AssertTrue(ch.getMute(ref isMuted) == FMODEX.RESULT.OK && isMuted,
                            "Muted BGM channel must have FMOD mute=true");
                        AssertTrue(audio.IsSoundPlayingOnTrack(7, 1),
                            "Muted BGM voice must still report as playing to avoid double-trigger on unmute");

                        // Unmuting track 7 must restore audible output on the same running voice.
                        AssertTrue(audio.SetTrackMuted(7, false), "SetTrackMuted(false) must succeed");
                        AssertTrue(ch.getMute(ref isMuted) == FMODEX.RESULT.OK && !isMuted,
                            "Unmuted BGM channel must have FMOD mute=false");
                        AssertTrue(ch.isPlaying(ref isPlaying) == FMODEX.RESULT.OK && isPlaying,
                            "Unmuted BGM channel must still be playing");

                        // StopAllSounds clears track voices and mute state.
                        audio.StopAllSounds();
                        AssertTrue(!audio.IsSoundPlayingOnTrack(7, 1), "StopAllSounds must clear live voices");
                    }

                    // Pre-muted BGM unmuted mid-song: CollectSoundingVoices with trackFilter + exact tick.
                    var model = new PlayerData { Tempo = 120f, TickPerMinute = 192 };
                    var inst = new InstrumentData { InsNum = 1, Name = "bgm.wav" };
                    model.Instruments.Add(new InstrumentData { InsNum = 0, Name = "none" });
                    model.Instruments.Add(inst);
                    var keyTrack = new TrackData(0) { TrackName = "Key 1" };
                    keyTrack.AddEvent(new EventData { EventType = EventType.Note, TrackId = 0, Tick = 0, Instrument = inst, Duration = 6 });
                    var bgmTrack = new TrackData(7) { TrackName = "BGM" };
                    bgmTrack.AddEvent(new EventData { EventType = EventType.Note, TrackId = 7, Tick = 0, Instrument = inst, Duration = 6 });
                    model.Tracks.AddTrack(keyTrack);
                    model.Tracks.AddTrack(bgmTrack);

                    var restored = MainForm.CollectSoundingVoices(
                        model,
                        nativeTick: 48,
                        getSoundLengthMilliseconds: _ => 120000u,
                        exactNativeTick: 48.5,
                        includeCurrentTick: true,
                        trackFilter: new HashSet<uint> { 7u });
                    AssertTrue(restored.Count == 1 && restored[0].TrackIndex == 7 && restored[0].SoundIndex == 1,
                        $"CollectSoundingVoices must restore only filtered BGM track 7, count={restored.Count}");
                    AssertTrue(restored[0].OffsetMilliseconds >= 500 && restored[0].OffsetMilliseconds <= 512,
                        $"Expected ~505ms mid-sample offset at exact tick 48.5 (120 BPM), got {restored[0].OffsetMilliseconds}ms");
                }
                finally
                {
                    if (File.Exists(tmpWav)) File.Delete(tmpWav);
                }
            });

            Test("Bugfix_DibBackBuffer_ScrollVertical_ShiftsPixelsAndReturnsExposedBand", () =>
            {
                using (var dib = new DJMaxEditor.Controls.Editor.DibBackBuffer())
                using (var probe = new Bitmap(40, 60, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    AssertTrue(dib.EnsureSize(40, 60), "DibBackBuffer.EnsureSize must succeed");
                    dib.Graphics.FillRectangle(Brushes.Red, 0, 0, 40, 30);
                    dib.Graphics.FillRectangle(Brushes.Blue, 0, 30, 40, 30);

                    Rectangle exposedDown = dib.ScrollVertical(10);
                    AssertTrue(exposedDown == new Rectangle(0, 50, 40, 10),
                        $"ScrollVertical(+10) expected exposed (0,50,40,10), got {exposedDown}");
                    dib.Graphics.FillRectangle(Brushes.Green, exposedDown);

                    using (Graphics g = Graphics.FromImage(probe))
                    {
                        dib.Present(g, new Rectangle(0, 0, 40, 60));
                    }
                    AssertTrue(probe.GetPixel(10, 10).R > 200 && probe.GetPixel(10, 10).B < 20,
                        "Row 10 must remain red after scrolling down by 10px");
                    AssertTrue(probe.GetPixel(10, 25).B > 200 && probe.GetPixel(10, 25).R < 20,
                        "Row 25 must now contain shifted blue band (previously row 35)");
                    AssertTrue(probe.GetPixel(10, 55).G > 100 && probe.GetPixel(10, 55).R < 20,
                        "Newly exposed bottom band must show green");

                    Rectangle exposedUp = dib.ScrollVertical(-10);
                    AssertTrue(exposedUp == new Rectangle(0, 0, 40, 10),
                        $"ScrollVertical(-10) expected exposed (0,0,40,10), got {exposedUp}");
                    using (Graphics g = Graphics.FromImage(probe))
                    {
                        dib.Present(g, new Rectangle(0, 0, 40, 60));
                    }
                    AssertTrue(probe.GetPixel(10, 35).B > 200 && probe.GetPixel(10, 35).R < 20,
                        "Row 35 must shift back to blue after ScrollVertical(-10)");
                }
            });

            Test("Bugfix_StudioPopupListBox_UsesNonModalStudioScrollBarInsteadOfNativeListBox", () =>
            {
                using (var popup = new StudioPopupListBox())
                {
                    AssertTrue(!typeof(ListBox).IsAssignableFrom(typeof(StudioPopupListBox)),
                        "StudioPopupListBox must not inherit native WinForms ListBox (avoids modal SBTrackLoop stutter)");
                    var entries = new List<StudioPopupListBox.Entry>();
                    for (int i = 0; i < 30; i++)
                    {
                        entries.Add(new StudioPopupListBox.Entry("Skin " + i, i, isSeparator: i == 5));
                    }
                    popup.SetEntries(entries, activeIndex: 2);
                    popup.Size = new Size(240, popup.ComputeHeight(10));
                    popup.CreateControl();

                    AssertTrue(popup.ItemCount == 30, "ItemCount must match entries");
                    AssertTrue(popup.VerticalScrollBar != null && popup.VerticalScrollBar.Visible,
                        "Custom StudioScrollBar must be visible when entries exceed viewport");

                    popup.ScrollByWheelDelta(-120);
                    AssertTrue(popup.ScrollOffsetPx > 0 && popup.VerticalScrollBar.Value == popup.ScrollOffsetPx,
                        "Wheel scroll must advance ScrollOffsetPx and sync StudioScrollBar.Value");

                    int activated = -1;
                    popup.EntryActivated += (s, ev) => activated = (int)ev.Entry.Tag;
                    popup.ActivateIndex(5); // separator must not activate
                    AssertTrue(activated == -1, "Separator entry must not fire EntryActivated");
                    popup.ActivateIndex(7);
                    AssertTrue(activated == 7 && popup.ActiveIndex == 7,
                        "Activating regular entry must fire EntryActivated and update ActiveIndex");

                    // Offscreen paint + incremental DibBackBuffer vertical scroll sanity check.
                    using (var bmp = new Bitmap(popup.Width, popup.Height))
                    {
                        popup.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                        popup.ScrollByWheelDelta(-120);
                        popup.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    }
                }
            });

            Test("Bugfix_VerticalChartSurface_MirrorButton_MirrorsEntireChartWhenSelectionEmpty", () =>
            {
                var model = new PlayerData { Tempo = 120f, TickPerMinute = 192, SourceFormat = ChartFormat.PtffDecrypted };
                var inst = new InstrumentData { InsNum = 1, Name = "hit.wav" };
                model.Instruments.Add(new InstrumentData { InsNum = 0, Name = "none" });
                model.Instruments.Add(inst);
                for (uint i = 0; i < 14; i++)
                {
                    model.Tracks.AddTrack(new TrackData(i) { TrackName = "Track " + i });
                }

                // Trilogy 4K .pt layout: Track 0 = tempo, Tracks 3..6 = playable 4K lanes, Track 12 = BGM.
                model.Tracks.GetTrackAtIndex(0).AddEvent(new EventData { EventType = EventType.Tempo, TrackId = 0, Tick = 0, Tempo = 120f });
                var nLane1 = new EventData { EventType = EventType.Note, TrackId = 3, Tick = 48, Instrument = inst, Duration = 6 };
                var nLane2 = new EventData { EventType = EventType.Note, TrackId = 4, Tick = 96, Instrument = inst, Duration = 6 };
                var nLane3 = new EventData { EventType = EventType.Note, TrackId = 5, Tick = 120, Instrument = inst, Duration = 6 };
                var nLane4 = new EventData { EventType = EventType.Note, TrackId = 6, Tick = 144, Instrument = inst, Duration = 6 };
                var nBgm = new EventData { EventType = EventType.Note, TrackId = 12, Tick = 0, Instrument = inst, Duration = 6 };
                model.Tracks.GetTrackAtIndex(3).AddEvent(nLane1);
                model.Tracks.GetTrackAtIndex(4).AddEvent(nLane2);
                model.Tracks.GetTrackAtIndex(5).AddEvent(nLane3);
                model.Tracks.GetTrackAtIndex(6).AddEvent(nLane4);
                model.Tracks.GetTrackAtIndex(12).AddEvent(nBgm);

                var doc = new EditorDocumentContext(model, "mirror_4k.pt");
                using (var surface = new DJMaxEditor.Controls.VerticalEditor.VerticalChartSurface())
                {
                    surface.Bind(doc);
                    AssertTrue(doc.Selection.Count == 0, "Selection must start empty");

                    FieldInfo mirrorBtnField = typeof(DJMaxEditor.Controls.VerticalEditor.VerticalChartSurface)
                        .GetField("_mirrorButton", BindingFlags.Instance | BindingFlags.NonPublic);
                    AssertTrue(mirrorBtnField != null, "_mirrorButton field must exist");
                    var mirrorButton = mirrorBtnField.GetValue(surface) as Button;
                    AssertTrue(mirrorButton != null, "_mirrorButton must be a Button");

                    // Clicking MIRROR with empty selection must mirror ALL playable notes (3<->6, 4<->5) and leave BGM untouched.
                    mirrorButton.PerformClick();
                    AssertTrue(nLane1.TrackId == 6 && nLane2.TrackId == 5 && nLane3.TrackId == 4 && nLane4.TrackId == 3,
                        $"Empty-selection MIRROR click must flip 4K lanes (got {nLane1.TrackId},{nLane2.TrackId},{nLane3.TrackId},{nLane4.TrackId})");
                    AssertTrue(nBgm.TrackId == 12, "MIRROR must never move BGM track notes");
                    AssertTrue(!string.IsNullOrEmpty(surface.ActiveActionToastText) && surface.ActiveActionToastText.Contains("4"),
                        $"MIRROR must show active status toast with affected note count, got '{surface.ActiveActionToastText}'");

                    // Offscreen render with active toast must succeed cleanly.
                    using (var toastBmp = new Bitmap(640, 480))
                    using (Graphics tg = Graphics.FromImage(toastBmp))
                    {
                        surface.RenderToGraphics(tg, new Rectangle(0, 0, 640, 480));
                    }

                    // TOOLS transform (rotate) and no-op (trim with no overlaps) must both report status feedback.
                    AssertTrue(surface.RotateSelectionLanes(1, allowAllWhenEmpty: true), "RotateSelectionLanes(+1) must succeed");
                    AssertTrue(!string.IsNullOrEmpty(surface.ActiveActionToastText) && surface.ActiveActionToastText.Contains("4"),
                        $"Rotate tool must show status feedback, got '{surface.ActiveActionToastText}'");
                    doc.UndoManager.Undo();

                    AssertTrue(!surface.TrimLongNoteOverlaps(allowAllWhenEmpty: true), "Trim LNs should be no-op when no LNs exist");
                    AssertTrue(!string.IsNullOrEmpty(surface.ActiveActionToastText),
                        "No-op TOOLS action must still show user-visible status toast");

                    // Single Undo must restore original lanes cleanly.
                    doc.UndoManager.Undo();
                    AssertTrue(nLane1.TrackId == 3 && nLane2.TrackId == 4 && nLane3.TrackId == 5 && nLane4.TrackId == 6,
                        "Single Undo after empty-selection MIRROR must restore all lanes");

                    // With a non-empty selection, clicking MIRROR must flip ONLY the selected note.
                    doc.Selection.Replace(new[] { nLane1 });
                    mirrorButton.PerformClick();
                    AssertTrue(nLane1.TrackId == 6 && nLane2.TrackId == 4 && nLane3.TrackId == 5 && nLane4.TrackId == 6,
                        "Selected MIRROR click must only mirror the selected note");
                    AssertTrue(!string.IsNullOrEmpty(surface.ActiveActionToastText) && surface.ActiveActionToastText.Contains("1"),
                        $"Selected MIRROR must show status feedback for 1 note, got '{surface.ActiveActionToastText}'");
                }
            });

            Test("Bugfix_RespectVRenderer_AdditiveScreenMaskSliceFlipRotTint_NoOpaqueBlackArtifact", () =>
            {
                string tmpRoot = Path.Combine(Path.GetTempPath(), "djme_rv_skin_test_" + Guid.NewGuid().ToString("N"));
                string gearDir = Path.Combine(tmpRoot, "RespectV", "Gears", "GearSynthetic");
                Directory.CreateDirectory(gearDir);
                try
                {
                    // 1. Blue opaque background PNG (16x16)
                    using (var bmp = new Bitmap(16, 16, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(bmp)) g.Clear(Color.FromArgb(255, 20, 60, 140));
                        bmp.Save(Path.Combine(gearDir, "bg.png"), ImageFormat.Png);
                    }
                    // 2. Opaque-black Additive PNG (32x32): black surround with pure green center dot
                    using (var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(bmp))
                        {
                            g.Clear(Color.FromArgb(255, 0, 0, 0));
                            using (var br = new SolidBrush(Color.FromArgb(255, 0, 220, 0)))
                                g.FillRectangle(br, 10, 10, 12, 12);
                        }
                        bmp.Save(Path.Combine(gearDir, "add_glow.png"), ImageFormat.Png);
                    }
                    // 3. White 16x16 PNG used for 9-slice, RGB tint, flipX-pivot, and mask test
                    using (var bmp = new Bitmap(16, 16, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(bmp)) g.Clear(Color.White);
                        bmp.Save(Path.Combine(gearDir, "white.png"), ImageFormat.Png);
                    }
                    // 4. Mask PNG (16x16): left half opaque white, right half transparent
                    using (var bmp = new Bitmap(16, 16, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(bmp))
                        {
                            g.Clear(Color.Transparent);
                            g.FillRectangle(Brushes.White, 0, 0, 8, 16);
                        }
                        bmp.Save(Path.Combine(gearDir, "half_mask.png"), ImageFormat.Png);
                    }

                    string manifestJson = @"{
  ""judgmentY"": -246.0,
  ""accentColor"": ""#36D4FF"",
  ""bg"": { ""name"": ""BG"", ""file"": ""bg.png"", ""x"": 0, ""y"": 0, ""w"": 506, ""h"": 1082, ""drawMode"": 1, ""pivotX"": 0.5, ""pivotY"": 0.5, ""order"": 1, ""color"": [1,1,1,1] },
  ""masks"": [
    { ""id"": 0, ""name"": ""HalfMask"", ""file"": ""half_mask.png"", ""x"": 0, ""y"": -350, ""w"": 200, ""h"": 100, ""pivotX"": 0.5, ""pivotY"": 0.5, ""customRange"": true, ""backOrder"": 309, ""frontOrder"": 311 }
  ],
  ""frameLayers"": [
    { ""name"": ""AddGlow"", ""file"": ""add_glow.png"", ""x"": 0, ""y"": 100, ""w"": 200, ""h"": 200, ""pivotX"": 0.5, ""pivotY"": 0.5, ""order"": 305, ""blend"": ""additive"", ""color"": [1,1,1,1] },
    { ""name"": ""MaskedRed"", ""file"": ""white.png"", ""x"": 0, ""y"": -350, ""w"": 200, ""h"": 100, ""pivotX"": 0.5, ""pivotY"": 0.5, ""order"": 310, ""maskInteraction"": 1, ""maskIds"": [0], ""color"": [1,0,0,1] },
    { ""name"": ""SlicedBar"", ""file"": ""white.png"", ""x"": 0, ""y"": -460, ""w"": 400, ""h"": 40, ""drawMode"": 1, ""border"": [4,4,4,4], ""pivotX"": 0.5, ""pivotY"": 0.5, ""order"": 315, ""color"": [0,1,0,1] },
    { ""name"": ""FlipLeft"", ""file"": ""white.png"", ""x"": 0, ""y"": 320, ""w"": 160, ""h"": 40, ""flipX"": true, ""pivotX"": 0.0, ""pivotY"": 0.5, ""order"": 320, ""color"": [1,1,0,1] },
    { ""name"": ""OffscreenFever"", ""file"": ""white.png"", ""x"": 0, ""y"": -600, ""w"": 240, ""h"": 80, ""pivotX"": 0.5, ""pivotY"": 0.5, ""order"": 500, ""color"": [1,0,1,1] }
  ],
  ""modes"": { ""4B"": { ""buttons"": {}, ""extras"": [] } }
}";
                    File.WriteAllText(Path.Combine(gearDir, "manifest.json"), manifestJson);

                    var desc = new DJMaxEditor.Preview.RespectVSkinDescriptor(
                        "GearSynthetic",
                        "Synthetic",
                        gearDir,
                        "#36D4FF");
                    var proj = DJMaxEditor.Preview.VsrgPlayfieldProjection.Build(null, DJMaxEditor.Modes.VsrgGameStyle.DjmaxRespectV, 4);
                    using (var renderer = new DJMaxEditor.Preview.VsrgPlayfieldRenderer())
                    {
                        renderer.SetProjection(proj);
                        AssertTrue(renderer.Skins.SetGear(desc), "Synthetic gear skin must load");
                        AssertTrue(renderer.Skins.Gear != null && renderer.Skins.Gear.Masks.Count == 1,
                            "Synthetic gear must parse 1 SpriteMask");

                        using (var bmp = new Bitmap(360, 540, PixelFormat.Format32bppArgb))
                        {
                            using (Graphics g = Graphics.FromImage(bmp))
                            {
                                g.Clear(Color.FromArgb(12, 14, 20));
                                var ctx = new DJMaxEditor.Preview.GameplayPreviewRenderContext(g, new RectangleF(0, 0, 360, 540), 0.0, null, false);
                                renderer.Paint(in ctx);
                            }

                            // Center of playfield is x=180, y=270, scale ~= 0.5 (540 / 1080).
                            // 1. Additive opaque-black border corner at Unity (x=+70, y=+170) -> screen (215, 185):
                            //    must STILL be blue BG (B > 100), NOT black (0,0,0)!
                            Color addCorner = bmp.GetPixel(215, 185);
                            AssertTrue(addCorner.B > 80, $"Additive opaque-black surround must not black out BG, got {addCorner}");
                            //    Additive green center at Unity (0, +100) -> screen (180, 220): must have bright green!
                            Color addCenter = bmp.GetPixel(180, 220);
                            AssertTrue(addCenter.G > 180, $"Additive center must brighten green channel, got {addCenter}");

                            // 2. MaskedRed at Unity y=-350 (screen y=445): left half (x=150) must be red, right half (x=210) must NOT be red!
                            Color maskInside = bmp.GetPixel(150, 445);
                            Color maskOutside = bmp.GetPixel(210, 445);
                            AssertTrue(maskInside.R > 180 && maskInside.G < 60, $"Inside SpriteMask must show tinted red, got {maskInside}");
                            AssertTrue(maskOutside.R < 80 && maskOutside.B > 80, $"Outside SpriteMask must remain clipped to blue BG, got {maskOutside}");

                            // 3. SlicedBar (400px wide green bar at Unity y=-460 -> screen y=500): must span wide x=100..260!
                            Color sliceLeft = bmp.GetPixel(100, 500);
                            Color sliceRight = bmp.GetPixel(260, 500);
                            AssertTrue(sliceLeft.G > 180 && sliceRight.G > 180,
                                $"9-slice wide bar must span full m_Size width, got L={sliceLeft} R={sliceRight}");

                            // 4. FlipLeft (pivotX=0, flipX=true at Unity x=0, y=+320 -> screen y=110): must mirror to LEFT (x=140), NOT right (x=220)!
                            Color flipLeftPx = bmp.GetPixel(140, 110);
                            Color flipRightPx = bmp.GetPixel(220, 110);
                            AssertTrue(flipLeftPx.R > 180 && flipLeftPx.G > 180 && flipLeftPx.B < 60,
                                $"FlipX with pivotX=0 must render yellow on LEFT of pivot, got {flipLeftPx}");
                            AssertTrue(flipRightPx.B > 80 && flipRightPx.R < 80,
                                $"FlipX with pivotX=0 must NOT render on RIGHT of pivot, got {flipRightPx}");
                        }

                        // 5. Narrow letterboxed viewport: off-screen layer parked at Unity y=-600 (below -540)
                        //    must be clipped to the 1080p camera band and NEVER bleed into the bottom margin.
                        using (var narrowBmp = new Bitmap(220, 540, PixelFormat.Format32bppArgb))
                        {
                            using (Graphics g = Graphics.FromImage(narrowBmp))
                            {
                                g.Clear(Color.FromArgb(12, 14, 20));
                                var ctx = new DJMaxEditor.Preview.GameplayPreviewRenderContext(g, new RectangleF(0, 0, 220, 540), 0.0, null, false);
                                renderer.Paint(in ctx);
                            }
                            Color belowGear = narrowBmp.GetPixel(110, 520);
                            AssertTrue(belowGear.R < 50 && belowGear.B < 60,
                                $"Off-screen layer below y=-540 must be vertically clipped, got {belowGear}");
                        }
                    }
                }
                finally
                {
                    if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true);
                }
            });

            Test("Bugfix_RespectVAllGearsAndNotes_LoadAndRenderCleanly", () =>
            {
                string repoLocalAssets = Path.GetFullPath(Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "DJMaxEditor", "LocalAssets"));
                string rvDir = Path.Combine(repoLocalAssets, "RespectV");
                if (!Directory.Exists(Path.Combine(rvDir, "Gears")))
                {
                    return; // Skip silently on clean CI checkouts without machine-local unpacked skins
                }

                var catalog = DJMaxEditor.Preview.RespectVSkinCatalog.Build(repoLocalAssets);
                var proj = DJMaxEditor.Preview.VsrgPlayfieldProjection.Build(null, DJMaxEditor.Modes.VsrgGameStyle.DjmaxRespectV, 8);
                string dumpDir = Environment.GetEnvironmentVariable("DJMAX_TEST_DUMP_GEARS_DIR");
                if (!string.IsNullOrWhiteSpace(dumpDir)) Directory.CreateDirectory(dumpDir);

                var noteBySuffix = new Dictionary<string, DJMaxEditor.Preview.RespectVSkinDescriptor>(StringComparer.OrdinalIgnoreCase);
                foreach (var nd in catalog.Notes)
                {
                    if (nd.Id.StartsWith("Note", StringComparison.OrdinalIgnoreCase) &&
                        nd.DirectoryPath != null &&
                        nd.DirectoryPath.IndexOf(@"\RespectV\", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        noteBySuffix[nd.Id.Substring(4)] = nd;
                    }
                }

                int rvGearCount = 0;
                using (var renderer = new DJMaxEditor.Preview.VsrgPlayfieldRenderer())
                {
                    renderer.SetProjection(proj);
                    foreach (var gd in catalog.Gears)
                    {
                        if (!gd.HasAssetDirectory || gd.DirectoryPath == null ||
                            gd.DirectoryPath.IndexOf(@"\RespectV\", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }
                        rvGearCount++;
                        AssertTrue(renderer.Skins.SetGear(gd) && renderer.Skins.Gear != null,
                            $"Failed to load Respect V gear '{gd.Id}'");

                        string suf = gd.Id.StartsWith("Gear", StringComparison.OrdinalIgnoreCase) ? gd.Id.Substring(4) : gd.Id;
                        DJMaxEditor.Preview.RespectVSkinDescriptor matchedNote;
                        if (noteBySuffix.TryGetValue(suf, out matchedNote))
                        {
                            renderer.Skins.SetNote(matchedNote);
                        }

                        var layout8 = renderer.Skins.Gear.GetModeLayout(8, 6);
                        AssertTrue(layout8 != null && (layout8.UnderNoteLayers.Count + layout8.OverNoteLayers.Count) >= 2,
                            $"Gear '{gd.Id}' has insufficient visible layers");

                        if (string.Equals(gd.Id, "GearNb", StringComparison.OrdinalIgnoreCase))
                        {
                            bool hasLeft = layout8.OverNoteLayers.Any(l => l.Name == "GearLeft") || layout8.UnderNoteLayers.Any(l => l.Name == "GearLeft");
                            bool hasRight = layout8.OverNoteLayers.Any(l => l.Name == "GearRight") || layout8.UnderNoteLayers.Any(l => l.Name == "GearRight");
                            AssertTrue(hasLeft && hasRight, "GearNb must include FgPanel GearLeft & GearRight side frames");
                        }
                        if (string.Equals(gd.Id, "GearBlueArchive", StringComparison.OrdinalIgnoreCase))
                        {
                            bool hasWidePad = layout8.OverNoteLayers.Any(l => l.File == "padBG.png" && l.DrawMode == 1 && l.W > 400f);
                            AssertTrue(hasWidePad, "GearBlueArchive padBG must use drawMode=1 with full 472px width");
                        }
                        if (string.Equals(gd.Id, "GearMusedash", StringComparison.OrdinalIgnoreCase))
                        {
                            AssertTrue(renderer.Skins.Gear.Masks.Count >= 2, "GearMusedash must load MapMask SpriteMasks");
                        }

                        using (var bmp = new Bitmap(360, 540, PixelFormat.Format32bppArgb))
                        {
                            using (Graphics g = Graphics.FromImage(bmp))
                            {
                                g.Clear(Color.FromArgb(18, 22, 32));
                                var ctx = new DJMaxEditor.Preview.GameplayPreviewRenderContext(g, new RectangleF(0, 0, 360, 540), 0.0, null, false);
                                renderer.Paint(in ctx);
                            }
                            if (!string.IsNullOrWhiteSpace(dumpDir))
                            {
                                bmp.Save(Path.Combine(dumpDir, gd.Id + ".png"), ImageFormat.Png);
                            }
                        }
                    }
                }
                AssertTrue(rvGearCount >= 90, $"Expected all 92 Respect V gears to load and render, got {rvGearCount}");

                // Also load & render all unpacked EZ2ON gears in native 8K mode.
                string ezDumpDir = Environment.GetEnvironmentVariable("DJMAX_TEST_DUMP_EZ2ON_GEARS_DIR");
                if (!string.IsNullOrWhiteSpace(ezDumpDir)) Directory.CreateDirectory(ezDumpDir);
                var ezProj = DJMaxEditor.Preview.VsrgPlayfieldProjection.Build(null, DJMaxEditor.Modes.VsrgGameStyle.Ez2OnReboot, 8);
                int ezGearCount = 0;
                using (var ezRenderer = new DJMaxEditor.Preview.VsrgPlayfieldRenderer())
                {
                    ezRenderer.SetProjection(ezProj);
                    foreach (var gd in catalog.Gears)
                    {
                        if (!gd.HasAssetDirectory || !gd.IsEz2On) continue;
                        ezGearCount++;
                        AssertTrue(ezRenderer.Skins.SetGear(gd) && ezRenderer.Skins.Gear != null,
                            $"Failed to load EZ2ON gear '{gd.Id}'");
                        var layout8 = ezRenderer.Skins.Gear.GetModeLayout(8, 8);
                        AssertTrue(layout8 != null && (layout8.UnderNoteLayers.Count + layout8.OverNoteLayers.Count) >= 1,
                            $"EZ2ON gear '{gd.Id}' has insufficient visible layers");

                        if (string.Equals(gd.Id, "Ez2OnGear_turtle", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(gd.Id, "Ez2OnGear_star", StringComparison.OrdinalIgnoreCase))
                        {
                            bool hasChar = layout8.OverNoteLayers.Any(l => l.Name == "Gear-MainPanel-Character");
                            AssertTrue(hasChar, $"EZ2ON gear '{gd.Id}' must include Gear-MainPanel-Character");
                            var layout4 = ezRenderer.Skins.Gear.GetModeLayout(4, 4);
                            var layout6 = ezRenderer.Skins.Gear.GetModeLayout(8, 6);
                            AssertTrue(layout4.JudgmentLine != null && layout6.JudgmentLine != null && layout8.JudgmentLine != null &&
                                !string.Equals(layout4.JudgmentLine.File, layout6.JudgmentLine.File, StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(layout6.JudgmentLine.File, layout8.JudgmentLine.File, StringComparison.OrdinalIgnoreCase),
                                $"EZ2ON gear '{gd.Id}' must have distinct per-mode 4B/6B/8B JudgmentLines");
                        }
                        if (string.Equals(gd.Id, "Ez2OnGear_kings", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(gd.Id, "Ez2OnGear_variousways", StringComparison.OrdinalIgnoreCase))
                        {
                            bool hasChar = layout8.OverNoteLayers.Any(l => l.Name == "Gear-MainPanel-Character");
                            AssertTrue(hasChar, $"EZ2ON gear '{gd.Id}' must include Gear-MainPanel-Character");
                        }
                        if (string.Equals(gd.Id, "Ez2OnGear_6th", StringComparison.OrdinalIgnoreCase))
                        {
                            var gl = layout8.OverNoteLayers.FirstOrDefault(l => l.Name == "GrooveLight");
                            AssertTrue(gl != null && gl.DrawMode == 1 && gl.BlendMode == DJMaxEditor.Preview.RespectVSpriteBlendMode.Additive,
                                "Ez2OnGear_6th GrooveLight must use drawMode=1 and Additive blend");
                        }
                        if (string.Equals(gd.Id, "Ez2OnGear_4th", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(gd.Id, "Ez2OnGear_nightfall", StringComparison.OrdinalIgnoreCase))
                        {
                            AssertTrue(ezRenderer.Skins.Gear.OuterMaxX < 305f,
                                $"EZ2ON gear '{gd.Id}' OuterMaxX should not be bloated by stray dust/bloom, got {ezRenderer.Skins.Gear.OuterMaxX}");
                        }

                        using (var bmp = new Bitmap(360, 540, PixelFormat.Format32bppArgb))
                        {
                            using (Graphics g = Graphics.FromImage(bmp))
                            {
                                g.Clear(Color.FromArgb(18, 22, 32));
                                var ctx = new DJMaxEditor.Preview.GameplayPreviewRenderContext(g, new RectangleF(0, 0, 360, 540), 0.0, null, false);
                                ezRenderer.Paint(in ctx);
                            }
                            if (!string.IsNullOrWhiteSpace(ezDumpDir))
                            {
                                bmp.Save(Path.Combine(ezDumpDir, gd.Id + ".png"), ImageFormat.Png);
                            }
                        }
                    }
                }
                if (Directory.Exists(Path.Combine(repoLocalAssets, "Ez2On", "gears")))
                {
                    AssertTrue(ezGearCount >= 50, $"Expected all 51 EZ2ON gears to load and render, got {ezGearCount}");
                }
            });

            Test("Bugfix_LongNoteVerticalNineSlice_NoBlackTransparentEdgeBleed", () =>
            {
                // Reproduce EZ2ON O2 B / thin Respect V long notes (e.g., 50x16 with border=[0,5,0,5])
                // stretched vertically to 180px: without WrapMode.TileFlipXY, GDI+ bilinear filtering
                // blends the bottom 25-50% of strips.Mid with out-of-bounds transparent black (0,0,0,0).
                string tmpRoot = Path.Combine(Path.GetTempPath(), "djme_ln_bleed_" + Guid.NewGuid().ToString("N"));
                string noteDir = Path.Combine(tmpRoot, "Ez2On", "notes", "Ez2OnNote_TestThin");
                Directory.CreateDirectory(noteDir);
                try
                {
                    using (var bmp = new Bitmap(50, 16, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(bmp))
                            g.Clear(Color.FromArgb(255, 110, 230, 255)); // bright solid cyan
                        bmp.Save(Path.Combine(noteDir, "cyan.png"), ImageFormat.Png);
                    }
                    string manifestJson = @"{
  ""id"": ""Ez2OnNote_TestThin"",
  ""displayName"": ""TestThin"",
  ""source"": ""EZ2ON"",
  ""modes"": {
    ""4B"": {
      ""Track1"": { ""single"": { ""file"": ""cyan.png"", ""w"": 50, ""h"": 16, ""border"": [0,0,0,0] }, ""long"": { ""file"": ""cyan.png"", ""w"": 50, ""h"": 16, ""border"": [0,5,0,5] } },
      ""Track2"": { ""single"": { ""file"": ""cyan.png"", ""w"": 50, ""h"": 16, ""border"": [0,0,0,0] }, ""long"": { ""file"": ""cyan.png"", ""w"": 50, ""h"": 16, ""border"": [0,5,0,5] } },
      ""Track3"": { ""single"": { ""file"": ""cyan.png"", ""w"": 50, ""h"": 16, ""border"": [0,0,0,0] }, ""long"": { ""file"": ""cyan.png"", ""w"": 50, ""h"": 16, ""border"": [0,5,0,5] } },
      ""Track4"": { ""single"": { ""file"": ""cyan.png"", ""w"": 50, ""h"": 16, ""border"": [0,0,0,0] }, ""long"": { ""file"": ""cyan.png"", ""w"": 50, ""h"": 16, ""border"": [0,5,0,5] } }
    }
  }
}";
                    File.WriteAllText(Path.Combine(noteDir, "manifest.json"), manifestJson);

                    var model = new PlayerData { Tempo = 120f, TickPerMinute = 192 };
                    var ins = new InstrumentData { InsNum = 1, Name = "hit.wav" };
                    model.Instruments.Add(new InstrumentData { InsNum = 0, Name = "none" });
                    model.Instruments.Add(ins);
                    var tr0 = new TrackData(0);
                    model.Tracks.AddTrack(tr0);
                    var tr3 = new TrackData(3);
                    // One long note spanning ticks 48..240 (rendered tall in upper playfield at tick 0)
                    tr3.AddEvent(new EventData { EventType = EventType.Note, TrackId = 3, Tick = 48, Duration = 192, Instrument = ins });
                    model.Tracks.AddTrack(tr3);

                    var proj = DJMaxEditor.Preview.VsrgPlayfieldProjection.Build(model, DJMaxEditor.Modes.VsrgGameStyle.DjmaxRespectV, 4);
                    var noteDesc = new DJMaxEditor.Preview.RespectVSkinDescriptor("Ez2OnNote_TestThin", "TestThin", noteDir, "#6EE6FF", "EZ2ON");
                    using (var renderer = new DJMaxEditor.Preview.VsrgPlayfieldRenderer())
                    {
                        renderer.SetProjection(proj);
                        AssertTrue(renderer.Skins.SetNote(noteDesc), "Synthetic thin note skin must load");

                        using (var bmp = new Bitmap(320, 540, PixelFormat.Format32bppArgb))
                        {
                            using (Graphics g = Graphics.FromImage(bmp))
                            {
                                g.Clear(Color.Black);
                                var ctx = new DJMaxEditor.Preview.GameplayPreviewRenderContext(g, new RectangleF(0, 0, 320, 540), 0.0, null, false);
                                renderer.Paint(in ctx);
                            }

                            // Locate column 1 center horizontally (stay strictly above the vector judgment line at y~464)
                            // and verify EVERY row of the stretched long note body stays uniformly bright cyan with ZERO dark fade.
                            int colX = -1;
                            int minY = int.MaxValue, maxY = int.MinValue;
                            for (int x = 40; x < 200; x++)
                            {
                                int cyanRows = 0;
                                for (int y = 40; y < 400; y++)
                                {
                                    Color c = bmp.GetPixel(x, y);
                                    if (c.B > 200 && c.G > 180 && c.R > 80) cyanRows++;
                                }
                                if (cyanRows > 100)
                                {
                                    colX = x + 6; // step safely inside column interior
                                    break;
                                }
                            }
                            AssertTrue(colX > 0, "Expected long note column to render bright cyan pixels");
                            for (int y = 40; y < 400; y++)
                            {
                                Color c = bmp.GetPixel(colX, y);
                                if (c.B > 200 && c.G > 180)
                                {
                                    if (y < minY) minY = y;
                                    if (y > maxY) maxY = y;
                                }
                            }
                            int spanH = maxY - minY;
                            AssertTrue(spanH >= 120, $"Expected tall stretched long note (>=120px), got {spanH}px");
                            for (int y = minY + 4; y <= maxY - 4; y++)
                            {
                                Color c = bmp.GetPixel(colX, y);
                                AssertTrue(c.B > 190 && c.G > 170,
                                    $"Long note must not fade to black at y={y} (span {minY}..{maxY}), got {c}");
                            }
                        }
                    }

                    // Also render real EZ2ON O2 B long note if unpacked local assets exist.
                    string repoLocalAssets = Path.GetFullPath(Path.Combine(
                        AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "DJMaxEditor", "LocalAssets"));
                    string o2bDir = Path.Combine(repoLocalAssets, "Ez2On", "notes", "Ez2OnNote_o2b");
                    string o2jamGearDir = Path.Combine(repoLocalAssets, "Ez2On", "gears", "Ez2OnGear_o2jam");
                    if (Directory.Exists(o2bDir) && Directory.Exists(o2jamGearDir))
                    {
                        var ezModel = new PlayerData { Tempo = 120f, TickPerMinute = 192 };
                        var ins2 = new InstrumentData { InsNum = 1, Name = "hit.wav" };
                        ezModel.Instruments.Add(new InstrumentData { InsNum = 0, Name = "none" });
                        ezModel.Instruments.Add(ins2);
                        ezModel.Tracks.AddTrack(new TrackData(0));
                        for (uint tid = 3; tid <= 10; tid++)
                        {
                            var tr = new TrackData(tid);
                            if (tid == 6 || tid == 7)
                                tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = tid, Tick = 48, Duration = 240, Instrument = ins2 });
                            ezModel.Tracks.AddTrack(tr);
                        }
                        var ezProj = DJMaxEditor.Preview.VsrgPlayfieldProjection.Build(ezModel, DJMaxEditor.Modes.VsrgGameStyle.Ez2OnReboot, 8);
                        var o2bDesc = new DJMaxEditor.Preview.RespectVSkinDescriptor("Ez2OnNote_o2b", "O2 B", o2bDir, "#6EE6FF", "EZ2ON");
                        var o2gDesc = new DJMaxEditor.Preview.RespectVSkinDescriptor("Ez2OnGear_o2jam", "O2Jam", o2jamGearDir, "#6EE6FF", "EZ2ON");
                        using (var ezRen = new DJMaxEditor.Preview.VsrgPlayfieldRenderer())
                        {
                            ezRen.SetProjection(ezProj);
                            AssertTrue(ezRen.Skins.SetGear(o2gDesc), "O2Jam gear must load");
                            AssertTrue(ezRen.Skins.SetNote(o2bDesc), "O2 B note must load");
                            using (var bmp = new Bitmap(360, 540, PixelFormat.Format32bppArgb))
                            {
                                using (Graphics g = Graphics.FromImage(bmp))
                                {
                                    g.Clear(Color.FromArgb(14, 16, 22));
                                    var ctx = new DJMaxEditor.Preview.GameplayPreviewRenderContext(g, new RectangleF(0, 0, 360, 540), 0.0, null, false);
                                    ezRen.Paint(in ctx);
                                }
                                string dumpLn = Environment.GetEnvironmentVariable("DJMAX_TEST_DUMP_LN_PNG");
                                if (!string.IsNullOrWhiteSpace(dumpLn))
                                {
                                    bmp.Save(dumpLn, ImageFormat.Png);
                                }
                                // Find the cyan O2 B long note column (Track 7 -> col 4) and assert no black fade in its lower 30%
                                int bx = -1, yTop = int.MaxValue, yBot = int.MinValue;
                                for (int x = 140; x < 230; x++)
                                {
                                    int hits = 0;
                                    for (int y = 40; y < 340; y++)
                                    {
                                        Color c = bmp.GetPixel(x, y);
                                        if (c.B > 180 && c.G > 140 && c.R < 150) hits++;
                                    }
                                    if (hits > 80) { bx = x + 3; break; }
                                }
                                AssertTrue(bx > 0, "Expected O2 B cyan long note column to render");
                                for (int y = 40; y < 340; y++)
                                {
                                    Color c = bmp.GetPixel(bx, y);
                                    if (c.B > 160 && c.G > 120)
                                    {
                                        if (y < yTop) yTop = y;
                                        if (y > yBot) yBot = y;
                                    }
                                }
                                AssertTrue(yBot - yTop >= 100, $"Expected tall O2 B long note, got {yBot - yTop}px");
                                for (int y = yTop + 6; y <= yBot - 6; y++)
                                {
                                    Color c = bmp.GetPixel(bx, y);
                                    AssertTrue(c.B > 120 || c.R > 120 || c.G > 120,
                                        $"O2 B long note must not fade to black at y={y} ({yTop}..{yBot}), got {c}");
                                }
                            }
                        }
                    }
                }
                finally
                {
                    if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true);
                }
            });

            Test("LaneGuide_Ez2On4k5k6k8k_AutoDetectsAndDrawsKeySideAndTrack22BgmZones", () =>
            {
                var zr = new DJMaxEditor.Controls.Editor.Renderers.ZonesRenderer();
                string[] themeNames = zr.Themes.Select(t => t.GetName()).ToArray();
                foreach (string expected in new[] { "EZ2ON 4K", "EZ2ON 5K", "EZ2ON 6K", "EZ2ON 8K" })
                {
                    AssertTrue(themeNames.Contains(expected),
                        $"ZonesRenderer must register '{expected}' Lane Guide theme");
                }

                Func<int, PlayerData> makeEzChart = keyCount =>
                {
                    var m = new PlayerData
                    {
                        Tempo = 130f,
                        TickPerMinute = 192,
                        SourceFormat = ChartFormat.Ez2OnEzff
                    };
                    var ins = new InstrumentData { InsNum = 1, Name = "hit.wav" };
                    m.Instruments.Add(new InstrumentData { InsNum = 0, Name = "none" });
                    m.Instruments.Add(ins);
                    for (uint t = 0; t < 24; t++)
                    {
                        var tr = new TrackData(t) { TrackName = "Track_" + t.ToString("00") };
                        if (t >= 3 && t < 3 + (uint)keyCount)
                        {
                            tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = t, Tick = 48, Duration = 6, Instrument = ins });
                        }
                        m.Tracks.AddTrack(tr);
                    }
                    return m;
                };

                AssertTrue(DJMaxEditor.Controls.Editor.Renderers.ZonesRenderer.ResolveAutoZoneName(makeEzChart(4)) == "EZ2ON 4K",
                    "EZ2ON 4K chart must auto-select EZ2ON 4K");
                AssertTrue(DJMaxEditor.Controls.Editor.Renderers.ZonesRenderer.ResolveAutoZoneName(makeEzChart(5)) == "EZ2ON 5K",
                    "EZ2ON 5K chart must auto-select EZ2ON 5K");
                AssertTrue(DJMaxEditor.Controls.Editor.Renderers.ZonesRenderer.ResolveAutoZoneName(makeEzChart(6)) == "EZ2ON 6K",
                    "EZ2ON 6K chart must auto-select EZ2ON 6K");
                AssertTrue(DJMaxEditor.Controls.Editor.Renderers.ZonesRenderer.ResolveAutoZoneName(makeEzChart(8)) == "EZ2ON 8K",
                    "EZ2ON 8K chart must auto-select EZ2ON 8K");

                // Empty .ez chart falls back to EzffMetadata.DetectedKeyCount.
                var emptyEz8 = new PlayerData
                {
                    Tempo = 120f,
                    TickPerMinute = 192,
                    SourceFormat = ChartFormat.Ez2OnEzff,
                    EzffMetadata = new DJMaxEditor.Files.Ez2On.EzffMetadata { DetectedKeyCount = 8 }
                };
                AssertTrue(DJMaxEditor.Controls.Editor.Renderers.ZonesRenderer.ResolveAutoZoneName(emptyEz8) == "EZ2ON 8K",
                    "Empty EZ2ON chart with DetectedKeyCount=8 must auto-select EZ2ON 8K");

                // Render EZ2ON 8K across tracks 0..63 and verify Side L (3), Keys (4..9), Side R (10), and Track 22..63 BGM top label + borders.
                var ez8Renderer = zr.Themes.First(t => t.GetName() == "EZ2ON 8K");
                const int trackH = 120;
                const int canvasW = 500;
                var gw = new DJMaxEditor.Controls.Editor.GraphicsWrapper();

                Func<int, Bitmap> renderSingleTrack = trackIdx =>
                {
                    var bmp = new Bitmap(canvasW, trackH, PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.FromArgb(16, 22, 32));
                        gw.UpdateGraphics(g);
                        ez8Renderer.DrawZones(gw, trackIdx, 0, 0, canvasW, trackH, new Rectangle(0, 0, canvasW, trackH));
                        gw.UpdateGraphics(null);
                    }
                    return bmp;
                };

                Color sideColor = Color.FromArgb(0xFF, 0xCB, 0xF3, 0xF0);
                Color keyColor = Color.FromArgb(0xFF, 0xFF, 0x9F, 0x1C);
                Color bgmColor = Color.CornflowerBlue;

                using (Bitmap t3 = renderSingleTrack(3))
                {
                    AssertTrue(t3.GetPixel(10, 1).ToArgb() == sideColor.ToArgb(), "EZ2ON 8K Track 3 (Side L) top border must be Player2Visible");
                    AssertTrue(t3.GetPixel(10, trackH - 2).ToArgb() == sideColor.ToArgb(), "EZ2ON 8K Track 3 (Side L) bottom border must be Player2Visible");
                }
                using (Bitmap t4 = renderSingleTrack(4))
                {
                    AssertTrue(t4.GetPixel(10, 1).ToArgb() == keyColor.ToArgb(), "EZ2ON 8K Track 4 (Keys start) top border must be Player1Visible");
                }
                using (Bitmap t9 = renderSingleTrack(9))
                {
                    AssertTrue(t9.GetPixel(10, trackH - 2).ToArgb() == keyColor.ToArgb(), "EZ2ON 8K Track 9 (Keys end) bottom border must be Player1Visible");
                }
                using (Bitmap t10 = renderSingleTrack(10))
                {
                    AssertTrue(t10.GetPixel(10, 1).ToArgb() == sideColor.ToArgb(), "EZ2ON 8K Track 10 (Side R) top border must be Player2Visible");
                    AssertTrue(t10.GetPixel(10, trackH - 2).ToArgb() == sideColor.ToArgb(), "EZ2ON 8K Track 10 (Side R) bottom border must be Player2Visible");
                }
                using (Bitmap t15 = renderSingleTrack(15))
                {
                    Color bg = Color.FromArgb(16, 22, 32);
                    AssertTrue(t15.GetPixel(10, 1).ToArgb() == bg.ToArgb() && t15.GetPixel(10, trackH - 2).ToArgb() == bg.ToArgb(),
                        "EZ2ON 8K reserved Track 15 must not draw zone borders");
                }
                using (Bitmap t22 = renderSingleTrack(22))
                {
                    AssertTrue(t22.GetPixel(10, 1).ToArgb() == bgmColor.ToArgb(),
                        "EZ2ON 8K Track 22 (BGM start) top border must be CornflowerBlue");
                    int labelPixels = 0;
                    for (int y = 10; y < 60; y++)
                    {
                        for (int x = 35; x < 360; x++)
                        {
                            Color c = t22.GetPixel(x, y);
                            if (c.B > 150 && c.R < 150) labelPixels++;
                        }
                    }
                    AssertTrue(labelPixels > 50,
                        $"EZ2ON BGM label must render at top of Track 22 (found {labelPixels} pixels)");
                }
                using (Bitmap t63 = renderSingleTrack(63))
                {
                    AssertTrue(t63.GetPixel(10, trackH - 2).ToArgb() == bgmColor.ToArgb(),
                        "EZ2ON 8K Track 63 (BGM end) bottom border must be CornflowerBlue");
                }
            });

            Test("Bugfix_SurfaceSwitchPreservesZoom_And_FractionalZoomHasNoUnpaintedRowGap", () =>
            {
                // 1. Switching Horizontal -> Vertical -> Horizontal must preserve Horizontal zoom (not apply Vertical's 0.22 px/vtick -> 44%).
                var model = new PlayerData { Tempo = 130f, TickPerMinute = 192, SourceFormat = ChartFormat.Ez2OnEzff };
                var ins = new InstrumentData { InsNum = 1, Name = "hit.wav" };
                model.Instruments.Add(new InstrumentData { InsNum = 0, Name = "none" });
                model.Instruments.Add(ins);
                for (uint t = 0; t < 32; t++)
                {
                    var tr = new TrackData(t) { TrackName = "Track_" + t.ToString("00") };
                    if (t >= 3 && t <= 6)
                    {
                        tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = t, Tick = 48, Duration = 6, Instrument = ins });
                    }
                    model.Tracks.AddTrack(tr);
                }
                var doc = new EditorDocumentContext(model, "Airwave_4K_SHD.ez");
                using (var form = new EditorForm())
                {
                    form.Bind(doc);
                    AssertTrue(Math.Abs(form.Editor.GetZoom() - EditorControl.DefaultZoom) < 0.0001f,
                        $"Initial horizontal zoom must be {EditorControl.DefaultZoom}, got {form.Editor.GetZoom()}");

                    form.Editor.SetZoom(0.75f);
                    form.SwitchSurface(EditorSurfaceKind.VerticalVsrg);
                    form.ActiveSurface.PlayheadVirtualTick = 2304;
                    form.SwitchSurface(EditorSurfaceKind.Horizontal);

                    AssertTrue(Math.Abs(form.Editor.GetZoom() - 0.75f) < 0.0001f,
                        $"Switching Vertical->Horizontal must preserve horizontal zoom 0.75, got {form.Editor.GetZoom()}");
                    AssertTrue(form.ActiveSurface.PlayheadVirtualTick == 2304,
                        $"Switching Vertical->Horizontal must preserve playhead tick 2304, got {form.ActiveSurface.PlayheadVirtualTick}");
                }

                // 2. Even at fractional zoom 0.22f (44%, where 120 * 0.22 = 26.4px), TracksRenderer must leave
                // ZERO unpainted 1px row gaps and ZERO stale cyan horizontal smear trails across scrolled redraws.
                const float fracZoom = 0.22f;
                const int w = 480;
                const int h = 760;
                var eventsRenderer = new DJMaxEditor.Controls.Editor.Renderers.EventsRenderer();
                var zonesRenderer = new DJMaxEditor.Controls.Editor.Renderers.ZonesRenderer();
                using (var tracksRenderer = new DJMaxEditor.Controls.Editor.Renderers.TracksRenderer(eventsRenderer, zonesRenderer))
                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.None;
                    g.Clear(Color.Magenta); // Sentinel color: MUST be 100% overwritten without prior Clear()

                    var gw = new DJMaxEditor.Controls.Editor.GraphicsWrapper();
                    gw.UpdateGraphics(g);
                    var drawableZone = new Rectangle(0, 0, 20000, 32 * 120);
                    int beatSize = EventData.VirtualTickSize * 192;
                    int blockSize = beatSize / 8;

                    // Render 8 shifted frames directly over the same buffer (no g.Clear between frames) to catch any unpainted 1px row gap.
                    for (int step = 0; step < 8; step++)
                    {
                        int originX = step * 15;
                        int vW = (int)Math.Ceiling(w / (double)fracZoom) + 12;
                        int vH = (int)Math.Ceiling(h / (double)fracZoom) + 12;
                        var bounds = new Rectangle(originX, 0, vW, vH);
                        gw.BeginDeviceSpace(fracZoom, fracZoom, -originX * fracZoom, 0f);
                        tracksRenderer.RenderTrackBackgroundAndGrid(gw, model.Tracks, bounds, beatSize, blockSize, 20000, drawableZone, bounds);
                        gw.EndDeviceSpace();
                    }

                    int magentaLeaks = 0;
                    for (int y = 0; y < h; y++)
                    {
                        for (int x = 0; x < w; x += 4)
                        {
                            Color c = bmp.GetPixel(x, y);
                            if (c.R == 255 && c.G == 0 && c.B == 255)
                            {
                                magentaLeaks++;
                            }
                        }
                    }
                    AssertTrue(magentaLeaks == 0,
                        $"Fractional zoom 0.22f left {magentaLeaks} unpainted sentinel pixels between tracks");

                    // Verify previously-buggy gap rows (52, 184, 316, 448, 580, 712) have no horizontal cyan smear trails
                    // (at most 3 cyan vertical beat lines across width 480 at beat spacing 253.4px).
                    foreach (int gapY in new[] { 52, 184, 316, 448, 580, 712 })
                    {
                        int cyanCount = 0;
                        for (int x = 0; x < w; x++)
                        {
                            Color c = bmp.GetPixel(x, gapY);
                            if (c.B > 130 && c.G > 110 && c.R < 80)
                            {
                                cyanCount++;
                            }
                        }
                        AssertTrue(cyanCount <= 4,
                            $"Row y={gapY} at zoom 0.22f must not accumulate horizontal cyan smear (found {cyanCount} cyan pixels)");
                    }
                }
            });

            Test("Shortcuts_HorizontalAndVerticalParity_WheelCtrlDNavigationShiftArrowAndTransforms", () =>
            {
                // Build an editable EZ2ON 4K chart (tracks 3..6 playable + 22..26 BGM) long enough for scrolling.
                var model = new PlayerData { Tempo = 130f, TickPerMinute = 192, SourceFormat = ChartFormat.Ez2OnEzff };
                var ins = new InstrumentData { InsNum = 1, Name = "hit.wav" };
                model.Instruments.Add(new InstrumentData { InsNum = 0, Name = "none" });
                model.Instruments.Add(ins);
                for (uint t = 0; t < 28; t++)
                {
                    var tr = new TrackData(t) { TrackName = "Track_" + t.ToString("00") };
                    if (t == 3)
                    {
                        // Off-grid note at tick 51 (virtual 306) for Quantize test, plus far note for scrollbar range.
                        tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = t, Tick = 51, Duration = 6, Instrument = ins });
                        tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = t, Tick = 4800, Duration = 6, Instrument = ins });
                    }
                    else if (t >= 22 && t <= 27)
                    {
                        tr.AddEvent(new EventData { EventType = EventType.Note, TrackId = t, Tick = 96, Duration = 6, Instrument = ins });
                    }
                    model.Tracks.AddTrack(tr);
                }

                var doc = new EditorDocumentContext(model, "parity_4k.ez");
                using (var form = new EditorForm())
                {
                    form.Size = new Size(900, 600);
                    form.Bind(doc);

                    EditorControl h = form.Editor;
                    var v = form.VerticalSurface;
                    h.NoteValue = 8; // quantize step = 24 native ticks = 144 virtual ticks

                    // 1. Wheel parity: Ctrl+Wheel and Alt+Wheel zoom on BOTH Horizontal and Vertical.
                    float hZoom0 = h.GetZoom();
                    h.HandleMouseWheelInput(120, Keys.Control, 100);
                    AssertTrue(h.GetZoom() > hZoom0, "Horizontal Ctrl+Wheel up must zoom in");
                    float hZoom1 = h.GetZoom();
                    h.HandleMouseWheelInput(-120, Keys.Alt, 100);
                    AssertTrue(h.GetZoom() < hZoom1, "Horizontal Alt+Wheel down must zoom out");

                    // Horizontal Shift+Wheel scrolls horizontally.
                    var hBarField = typeof(EditorControl).GetField("hScrollBar", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var hBar = (DJMaxEditor.UI.StudioScrollBar)hBarField.GetValue(h);
                    h.UpdateScrollbars();
                    int hScroll0 = hBar.Value;
                    h.HandleMouseWheelInput(-120, Keys.Shift, 100);
                    AssertTrue(hBar.Value > hScroll0, "Horizontal Shift+Wheel down must scroll timeline right");

                    // Horizontal End / Home / PageDown / PageUp navigation.
                    AssertTrue(h.HandleEditorShortcut(Keys.End), "Horizontal End must be handled");
                    AssertTrue(hBar.Value > hScroll0, "Horizontal End must jump toward timeline end");
                    AssertTrue(h.HandleEditorShortcut(Keys.Home), "Horizontal Home must be handled");
                    AssertTrue(hBar.Value == hBar.Minimum, "Horizontal Home must jump to timeline start");
                    AssertTrue(h.HandleEditorShortcut(Keys.PageDown), "Horizontal PageDown must be handled");
                    int afterPgDn = hBar.Value;
                    AssertTrue(afterPgDn > 0, "Horizontal PageDown must advance timeline");
                    AssertTrue(h.HandleEditorShortcut(Keys.PageUp), "Horizontal PageUp must be handled");
                    AssertTrue(hBar.Value < afterPgDn, "Horizontal PageUp must rewind timeline");

                    // Horizontal Ctrl+D duplicates selection; Esc deselects.
                    EventData note0 = model.Tracks.GetTrackAtIndex(3).Events.First();
                    doc.Selection.Replace(new[] { note0 });
                    int beforeDup = model.Tracks.Events.Length;
                    AssertTrue(h.HandleEditorShortcut(Keys.Control | Keys.D), "Horizontal Ctrl+D must be handled");
                    AssertTrue(model.Tracks.Events.Length == beforeDup + 1, "Horizontal Ctrl+D must duplicate selection");
                    doc.UndoManager.Undo();
                    AssertTrue(model.Tracks.Events.Length == beforeDup, "Undo must revert Horizontal Ctrl+D");

                    // Horizontal Ctrl+M (Mirror), Ctrl+] (Rotate), Ctrl+Q (Quantize).
                    doc.Selection.Replace(new[] { note0 });
                    AssertTrue(h.HandleEditorShortcut(Keys.Control | Keys.M), "Horizontal Ctrl+M must be handled");
                    AssertTrue(note0.TrackId == 6, $"Horizontal Ctrl+M must mirror 4K Track 3 -> 6, got {note0.TrackId}");
                    AssertTrue(h.HandleEditorShortcut(Keys.Control | Keys.OemCloseBrackets), "Horizontal Ctrl+] must rotate right");
                    AssertTrue(note0.TrackId == 3, $"Horizontal Ctrl+] must rotate 4K Track 6 -> 3, got {note0.TrackId}");
                    AssertTrue(h.HandleEditorShortcut(Keys.Control | Keys.Q), "Horizontal Ctrl+Q must quantize");
                    AssertTrue(note0.VirtualTick == 288, $"Horizontal Ctrl+Q must snap vtick 306 -> 288 (1/8 grid), got {note0.VirtualTick}");
                    AssertTrue(h.HandleEditorShortcut(Keys.Escape), "Horizontal Esc must deselect");
                    AssertTrue(doc.Selection.Count == 0, "Horizontal Esc must clear selection");

                    // 2. Vertical parity: Ctrl+Wheel, Alt+Wheel, Ctrl+D, Shift+Up (4x), Ctrl+M, Ctrl+].
                    form.SwitchSurface(EditorSurfaceKind.VerticalVsrg);
                    double vZoom0 = v.TimeZoom;
                    v.HandleMouseWheelInput(120, Keys.Control, 200);
                    AssertTrue(v.TimeZoom > vZoom0, "Vertical Ctrl+Wheel up must zoom in");
                    double vZoom1 = v.TimeZoom;
                    v.HandleMouseWheelInput(-120, Keys.Alt, 200);
                    AssertTrue(v.TimeZoom < vZoom1, "Vertical Alt+Wheel down must zoom out");

                    // Vertical Shift+Up nudges by 4x quantize step (4 * 144 = 576 vticks).
                    doc.Selection.Replace(new[] { note0 });
                    int vtickBefore = note0.VirtualTick;
                    AssertTrue(v.HandleCanvasKeyDown(Keys.Shift | Keys.Up), "Vertical Shift+Up must be handled");
                    AssertTrue(note0.VirtualTick == vtickBefore + 144 * 4,
                        $"Vertical Shift+Up must nudge 4x step (+576), got +{note0.VirtualTick - vtickBefore}");

                    // Vertical Ctrl+D duplicates selection.
                    int vBeforeDup = model.Tracks.Events.Length;
                    AssertTrue(v.HandleCanvasKeyDown(Keys.Control | Keys.D), "Vertical Ctrl+D must be handled");
                    AssertTrue(model.Tracks.Events.Length == vBeforeDup + 1, "Vertical Ctrl+D must duplicate selection");

                    // Vertical Ctrl+M mirrors with empty selection too.
                    doc.Selection.Clear();
                    AssertTrue(v.HandleCanvasKeyDown(Keys.Control | Keys.M), "Vertical Ctrl+M must be handled");
                    AssertTrue(note0.TrackId == 6, $"Vertical Ctrl+M must mirror 4K Track 3 -> 6, got {note0.TrackId}");

                    // 3. MainForm deselect menu must NOT steal Ctrl+D (DisplayString = "Esc", ShortcutKeys = None),
                    //    and Ctrl+NumPad0 must reset zoom identically to Ctrl+D0 in both Horizontal and Vertical views.
                    using (var main = new MainForm())
                    {
                        var deselectItem = typeof(MainForm)
                            .GetField("deselectToolStripMenuItem", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                            ?.GetValue(main) as ToolStripMenuItem;
                        AssertTrue(deselectItem != null, "MainForm must have deselectToolStripMenuItem");
                        AssertTrue(deselectItem.ShortcutKeys == Keys.None,
                            $"deselectToolStripMenuItem must not bind Ctrl+D, got {deselectItem.ShortcutKeys}");
                        AssertTrue(deselectItem.ShortcutKeyDisplayString == "Esc",
                            $"deselectToolStripMenuItem display string must be 'Esc', got '{deselectItem.ShortcutKeyDisplayString}'");

                        var homeFormField = typeof(MainForm).GetField("m_homeForm", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        var processCmdKey = typeof(MainForm).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                        AssertTrue(homeFormField != null && processCmdKey != null, "MainForm must expose m_homeForm and ProcessCmdKey");

                        object prevHome = homeFormField.GetValue(main);
                        homeFormField.SetValue(main, form);
                        try
                        {
                            form.SwitchSurface(EditorSurfaceKind.Horizontal);
                            form.Editor.SetZoom(0.75f);
                            object[] argsH = { new Message(), Keys.Control | Keys.NumPad0 };
                            AssertTrue((bool)processCmdKey.Invoke(main, argsH), "Ctrl+NumPad0 must be handled in Horizontal view");
                            AssertTrue(Math.Abs(form.Editor.GetZoom() - EditorControl.DefaultZoom) < 0.0001f,
                                $"Ctrl+NumPad0 must reset Horizontal zoom to {EditorControl.DefaultZoom}, got {form.Editor.GetZoom()}");

                            form.SwitchSurface(EditorSurfaceKind.VerticalVsrg);
                            form.VerticalSurface.TrySetTimeZoom(0.45f);
                            object[] argsV = { new Message(), Keys.Control | Keys.NumPad0 };
                            AssertTrue((bool)processCmdKey.Invoke(main, argsV), "Ctrl+NumPad0 must be handled in Vertical view");
                            AssertTrue(Math.Abs(form.VerticalSurface.TimeZoom - DJMaxEditor.Controls.VerticalEditor.VerticalEditorLayout.DefaultPixelsPerVirtualTick) < 0.001,
                                $"Ctrl+NumPad0 must reset Vertical zoom to default, got {form.VerticalSurface.TimeZoom}");
                        }
                        finally
                        {
                            homeFormField.SetValue(main, prevHome);
                        }
                    }
                }
            });
        }
    }
}
