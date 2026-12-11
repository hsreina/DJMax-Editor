using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using DJMaxEditor.Controls.Editor;
using DJMaxEditor.Controls.Editor.Renderers;
using DJMaxEditor.Controls.Editor.Renderers.Events;
using DJMaxEditor.Controls.TimelineV2;
using DJMaxEditor.Controls.TimelineV2.Renderers;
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

            Test("Perf_TimelineV2_StaticCacheSkipsRebuildsAndSupportsSmoothPlayhead", () =>
            {
                PlayerData model = Fixtures.SyntheticChartFactory.Create(8, 200, 24);
                var doc = new EditorDocumentContext(model, "cache_test.pt");
                using (var surface = new TimelineV2Control())
                {
                    surface.Bind(doc);
                    surface.IsPlaybackActive = true;
                    surface.FollowPlayback = false;

                    FieldInfo rendererField = typeof(TimelineV2Control).GetField(
                        "_renderer", BindingFlags.Instance | BindingFlags.NonPublic);
                    AssertTrue(rendererField != null, "_renderer field not found");
                    var renderer = (TimelineRenderer)rendererField.GetValue(surface);

                    using (surface.RenderSnapshot(800, 400)) { }
                    AssertTrue(renderer.StaticFrameRebuildCount == 1,
                        $"expected 1 initial static build, got {renderer.StaticFrameRebuildCount}");

                    surface.PlayheadPositionVirtualTick = 123.75;
                    AssertTrue(Math.Abs(surface.PlayheadPositionVirtualTick - 123.75) < 0.0001,
                        $"smooth playhead should preserve fractional value, got {surface.PlayheadPositionVirtualTick}");
                    using (surface.RenderSnapshot(800, 400)) { }
                    AssertTrue(renderer.StaticFrameRebuildCount == 1,
                        $"playhead-only update should hit O(1) static cache, got {renderer.StaticFrameRebuildCount} rebuilds");

                    surface.PlayheadPositionVirtualTick = 456.25;
                    using (surface.RenderSnapshot(800, 400)) { }
                    AssertTrue(renderer.StaticFrameRebuildCount == 1,
                        $"second playhead-only update rebuilt static frame ({renderer.StaticFrameRebuildCount})");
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
        }
    }
}
