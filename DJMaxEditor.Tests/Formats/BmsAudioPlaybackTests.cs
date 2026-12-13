using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using DJMaxEditor.DJMax;
using DJMaxEditor.Files.bms;

namespace DJMaxEditor.Tests
{
    internal static partial class Program
    {
        private static void RunBmsAudioTests()
        {
            Test("Bms_AudioPauseFreezesEveryOverlappingLongSample", () =>
            {
                string fmodDirectory = FindReleaseFmodDirectory();
                AssertTrue(fmodDirectory != null,
                    "FMOD test runtime was not built (build the solution in Release)");
                SetDllDirectory(fmodDirectory);
                string previousDirectory = Environment.CurrentDirectory;
                Environment.CurrentDirectory = Path.GetFullPath(Path.Combine(fmodDirectory, @"..\.."));

                string wavePath = Path.Combine(Path.GetTempPath(),
                    "djmax-editor-pause-" + Guid.NewGuid().ToString("N") + ".wav");
                WriteSilentWave(wavePath, 44100 * 2);

                var audio = new AudioPlayerFmodEx();
                try
                {
                    AssertTrue(audio.LoadSound(1, wavePath), "silent test sound did not load");
                    AssertTrue(audio.PlaySound(0, 1, 1.0f, 64), "first long sample did not start");
                    Thread.Sleep(40);
                    FMODEX.Channel first = GetActiveChannel(audio, 0);
                    uint firstMovingBefore = GetPcmPosition(first);
                    Thread.Sleep(80);
                    UpdateFmod(audio);
                    uint firstMovingAfter = GetPcmPosition(first);
                    AssertTrue(firstMovingAfter - firstMovingBefore > 1024,
                        "FMOD test sample was not advancing before pause");

                    AssertTrue(audio.PlaySound(0, 1, 1.0f, 64), "overlapping long sample did not start");
                    FMODEX.Channel second = GetActiveChannel(audio, 0);
                    Thread.Sleep(80);
                    UpdateFmod(audio);

                    audio.PauseAllSounds();
                    uint firstBefore = GetPcmPosition(first);
                    uint secondBefore = GetPcmPosition(second);
                    Thread.Sleep(120);
                    UpdateFmod(audio);
                    uint firstAfter = GetPcmPosition(first);
                    uint secondAfter = GetPcmPosition(second);

                    AssertTrue(firstAfter - firstBefore < 1024,
                        "the older overlapping sample advanced while paused");
                    AssertTrue(secondAfter - secondBefore < 1024,
                        "the newest overlapping sample advanced while paused");

                    audio.StopAllSounds();
                    AssertTrue(audio.PlaySound(0, 1, 1.0f, 64),
                        "sample did not restart after stopping from pause");
                    FMODEX.Channel restarted = GetActiveChannel(audio, 0);
                    uint restartBefore = GetPcmPosition(restarted);
                    Thread.Sleep(80);
                    UpdateFmod(audio);
                    uint restartAfter = GetPcmPosition(restarted);
                    AssertTrue(restartAfter - restartBefore > 1024,
                        "stopping while paused left future playback muted");
                }
                finally
                {
                    audio.StopAllSounds();
                    Environment.CurrentDirectory = previousDirectory;
                    File.Delete(wavePath);
                }
            });

            Test("Bms_PlayDoesNotSkipNotesAtExactStartOrSeekTick", () =>
            {
                const string source =
                    "#BPM 120\r\n" +
                    "#BPM01 180\r\n" +
                    "#WAV01 start.wav\r\n" +
                    "#WAV02 bgm_a.wav\r\n" +
                    "#WAV03 bgm_b.wav\r\n" +
                    "#WAV04 lane.wav\r\n" +
                    "#00011:0100\r\n" +
                    "#00101:0200\r\n" +
                    "#00101:0300\r\n" +
                    "#00111:0400\r\n" +
                    "#00108:0100\r\n" +
                    "#00201:0200\r\n";

                PlayerData chart = BmsChartSerializer.Parse(source);
                var player = new Player();
                var fired = new List<Tuple<int, ushort>>();
                player.OnEvent = (ev, track, type, pan) =>
                {
                    if (type == EventType.Note && ev.Instrument != null)
                    {
                        fired.Add(Tuple.Create(ev.Tick, ev.Instrument.InsNum));
                    }
                };
                player.LoadPlayerData(chart);

                // Starting at tick 0 must still fire notes at tick 0 on the first Update().
                player.Play(0);
                player.Update();
                AssertTrue(fired.Any(x => x.Item1 == 0 && x.Item2 == 1),
                    "Play(0) skipped note located at tick 0");

                // Seeking directly onto measure 1 (tick 192) must skip tick 0 but fire all
                // three simultaneous notes sitting at tick 192 (two BGM layers + lane note).
                fired.Clear();
                player.Play(192);
                player.Update();
                AssertTrue(!fired.Any(x => x.Item1 < 192),
                    "Play(192) fired a note strictly before the seek point");
                AssertTrue(fired.Any(x => x.Item1 == 192 && x.Item2 == 2),
                    "Play(192) skipped first BGM note at exact seek tick");
                AssertTrue(fired.Any(x => x.Item1 == 192 && x.Item2 == 3),
                    "Play(192) skipped second simultaneous BGM note at exact seek tick");
                AssertTrue(fired.Any(x => x.Item1 == 192 && x.Item2 == 4),
                    "Play(192) skipped playable lane note at exact seek tick");
            });

            Test("Bms_CollectSoundingVoicesRestoresLongBgmBehindShorterBgmNotes", () =>
            {
                const string source =
                    "#BPM 120\r\n" +
                    "#WAV01 mr_full.ogg\r\n" +
                    "#WAV02 short_a.ogg\r\n" +
                    "#WAV03 short_b.ogg\r\n" +
                    "#WAV04 long_pad.ogg\r\n" +
                    "#00101:01000200\r\n" +
                    "#00201:0300\r\n" +
                    "#00201:0400\r\n" +
                    "#00301:0200\r\n";

                PlayerData chart = BmsChartSerializer.Parse(source);
                var lengths = new Dictionary<uint, uint>
                {
                    { 1, 104000 }, // mr_full.ogg at tick 192 (2000ms) -> still playing at tick 576 (6000ms), offset 4000ms
                    { 2, 300 },    // short_a.ogg at tick 288 (3000ms) -> already finished at 6000ms
                    { 3, 200 },    // short_b.ogg at tick 384 (4000ms) -> already finished at 6000ms
                    { 4, 5000 }    // long_pad.ogg at tick 384 (4000ms) -> still playing at 6000ms, offset 2000ms
                };

                List<MainForm.RestoredVoice> voices = MainForm.CollectSoundingVoices(
                    chart,
                    576,
                    id => lengths.ContainsKey(id) ? lengths[id] : 0);

                AssertTrue(voices.Count == 2,
                    "expected 2 still-sounding voices on BMS BGM track, got " + voices.Count);

                MainForm.RestoredVoice mr = voices.Single(v => v.SoundIndex == 1);
                AssertTrue(Math.Abs((int)mr.OffsetMilliseconds - 4000) <= 2,
                    "expected mr_full offset ~4000ms, got " + mr.OffsetMilliseconds);

                MainForm.RestoredVoice pad = voices.Single(v => v.SoundIndex == 4);
                AssertTrue(Math.Abs((int)pad.OffsetMilliseconds - 2000) <= 2,
                    "expected long_pad offset ~2000ms, got " + pad.OffsetMilliseconds);
            });

            Test("Bms_AudioLoadSoundFallsBackToOpenMemoryOnNonAnsiPath", () =>
            {
                string fmodDirectory = FindReleaseFmodDirectory();
                AssertTrue(fmodDirectory != null,
                    "FMOD test runtime was not built (build the solution in Release)");
                SetDllDirectory(fmodDirectory);
                string previousDirectory = Environment.CurrentDirectory;
                Environment.CurrentDirectory = Path.GetFullPath(Path.Combine(fmodDirectory, @"..\.."));

                // Include characters unrepresentable in Windows ANSI code pages so FMOD's
                // narrow-string path open fails and exercises the OPENMEMORY fallback.
                string wavePath = Path.Combine(Path.GetTempPath(),
                    "djmax-openmem-\uD83C\uDFB5-" + Guid.NewGuid().ToString("N") + ".wav");
                WriteSilentWave(wavePath, 44100 * 2);

                var audio = new AudioPlayerFmodEx();
                try
                {
                    AssertTrue(audio.LoadSound(1, wavePath),
                        "OPENMEMORY fallback did not load valid audio at non-ANSI path");
                    uint lengthMs = audio.GetSoundLengthMilliseconds(1);
                    AssertTrue(Math.Abs((int)lengthMs - 2000) <= 20,
                        "expected decoded length ~2000ms, got " + lengthMs);
                }
                finally
                {
                    audio.StopAllSounds();
                    Environment.CurrentDirectory = previousDirectory;
                    if (File.Exists(wavePath)) File.Delete(wavePath);
                }
            });

            Test("Bms_LongNoteEndAndLoadedAudioTailExtendMaxTickAndPlayback", () =>
            {
                // Mirrors Airwave_8K_SHD.bms: long notes on channels 56/59 end at measure 63 (tick 12096),
                // past the last tap note at measure 62+14/16 (tick 12072), while MR backing audio (#00001:0001,
                // tick 96) runs 119.130s to tick 12486.
                const string source =
                    "#BPM 130\r\n" +
                    "#LNTYPE 1\r\n" +
                    "#WAV01 00-MR.flac\r\n" +
                    "#WAV02 lead_ln.flac\r\n" +
                    "#WAV03 pluck_tail.flac\r\n" +
                    "#00001:0001\r\n" +
                    "#06056:00000002\r\n" +
                    "#06215:00000000000000000000000000000300\r\n" +
                    "#06356:02\r\n";

                PlayerData chart = BmsChartSerializer.Parse(source);
                AssertTrue(chart.MaxTick == 12096,
                    $"expected long note end tick 12096 (not tap start 12072), got {chart.MaxTick}");
                AssertTrue(chart.HeaderEndTick == 12096,
                    $"expected authored HeaderEndTick 12096, got {chart.HeaderEndTick}");

                // In-place Duration edit on the long note must immediately update TrackData/PlayerData.MaxTick.
                EventData lnEvent = chart.Tracks.Events.Single(e => e.EventType == EventType.Note && e.Duration > 6);
                ushort origDur = lnEvent.Duration;
                lnEvent.Duration = (ushort)(origDur + 48);
                AssertTrue(chart.MaxTick == 12144,
                    $"expected MaxTick 12144 after in-place LN resize, got {chart.MaxTick}");
                lnEvent.Duration = origDur;
                AssertTrue(chart.MaxTick == 12096,
                    $"expected MaxTick restored to 12096, got {chart.MaxTick}");

                var lengths = new Dictionary<uint, uint>
                {
                    { 1, 119130 }, // MR at tick 96 -> ends at 120053.08 ms -> tick 12486
                    { 2, 4385 },   // LN synth at tick 11664 -> ends at tick 12120
                    { 3, 2077 }    // Pluck tail at tick 12072 -> ends at tick 12288
                };

                int audioEndTick = MainForm.ComputeAudioEndTick(chart, id => lengths.TryGetValue(id, out uint ms) ? ms : 0U);
                AssertTrue(audioEndTick == 12486,
                    $"expected ComputeAudioEndTick == 12486, got {audioEndTick}");

                chart.AudioEndTick = audioEndTick;
                AssertTrue(chart.MaxTick == 12486,
                    $"expected MaxTick == 12486 with AudioEndTick, got {chart.MaxTick}");
                AssertTrue(chart.HeaderEndTick == 12096,
                    $"expected authored HeaderEndTick to remain 12096, got {chart.HeaderEndTick}");

                // Playback starting near tick 12065 must continue past tap 12072 and LN end 12096.
                var player = new Player();
                player.LoadPlayerData(chart);
                player.Play(12065);
                Thread.Sleep(420); // ~43 ticks at 130 BPM -> reaches ~12108 (> 12096, < 12486)
                player.Update();
                AssertTrue(player.IsPlaying && player.GetCurrentTick() > 12096,
                    $"expected playback to continue past LN end 12096 into audio tail, playing={player.IsPlaying}, tick={player.GetCurrentTick()}");

                // Seeking right before AudioEndTick and advancing past it must stop cleanly.
                player.Play(12480);
                Thread.Sleep(180);
                player.Update();
                AssertTrue(player.IsStopped,
                    "expected playback to stop cleanly after passing AudioEndTick 12486");
            });

            Test("Bms_ComputeAudioEndTick_RespectsTempoChangesAndStops", () =>
            {
                // Measure 0 (192 ticks) at 120 BPM = 2000ms.
                // At measure 1 (tick 192): #STOP01 = 48 (1 beat at 240 BPM = 250ms freeze) + #BPM01 = 240 (4 beats/s = 192 ticks/s).
                // Backing sound #01 starts at tick 0 with duration 3250ms:
                //   2000ms (m0) + 250ms (stop) = 2250ms upon departing tick 192;
                //   remaining 1000ms at 240 BPM = 192 ticks -> ends at tick 384!
                const string source =
                    "#BPM 120\r\n" +
                    "#BPM01 240\r\n" +
                    "#STOP01 48\r\n" +
                    "#WAV01 mr.flac\r\n" +
                    "#00001:01\r\n" +
                    "#00108:01\r\n" +
                    "#00109:01\r\n";

                PlayerData chart = BmsChartSerializer.Parse(source);
                int audioEnd = MainForm.ComputeAudioEndTick(chart, id => id == 1 ? 3250U : 0U);
                AssertTrue(audioEnd == 384,
                    $"expected tempo+stop integrated AudioEndTick == 384, got {audioEnd}");
            });
        }

        // Checks the test output's own libs\fmod copy first so Debug and Release runs
        // both work without requiring a separate Release build; falls back to walking up
        // to the repo's Release/Debug output folders.
        private static string FindReleaseFmodDirectory()
        {
            string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "libs", "fmod");
            if (File.Exists(Path.Combine(local, "fmodex.dll")))
            {
                return local;
            }

            var directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (directory != null)
            {
                string releaseCandidate = Path.Combine(
                    directory.FullName, "DJMaxEditor", "bin", "Release", "libs", "fmod");
                if (File.Exists(Path.Combine(releaseCandidate, "fmodex.dll")))
                {
                    return releaseCandidate;
                }
                string debugCandidate = Path.Combine(
                    directory.FullName, "DJMaxEditor", "bin", "Debug", "libs", "fmod");
                if (File.Exists(Path.Combine(debugCandidate, "fmodex.dll")))
                {
                    return debugCandidate;
                }
                directory = directory.Parent;
            }
            return null;
        }

        private static FMODEX.Channel GetActiveChannel(AudioPlayerFmodEx audio, int index)
        {
            var field = typeof(AudioPlayerFmodEx).GetField("_channels",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var channels = (FMODEX.Channel[])field.GetValue(audio);
            var snapshot = new FMODEX.Channel();
            snapshot.setRaw(channels[index].getRaw());
            return snapshot;
        }

        private static uint GetPcmPosition(FMODEX.Channel channel)
        {
            uint position = 0;
            var result = channel.getPosition(ref position, FMODEX.TIMEUNIT.PCM);
            AssertTrue(result == FMODEX.RESULT.OK, "FMOD could not read sample position");
            return position;
        }

        private static void UpdateFmod(AudioPlayerFmodEx audio)
        {
            var field = typeof(AudioPlayerFmodEx).GetField("m_system",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var system = (FMODEX.System)field.GetValue(audio);
            AssertTrue(system.update() == FMODEX.RESULT.OK, "FMOD update failed");
        }

        private static void WriteSilentWave(string path, int sampleCount)
        {
            const int sampleRate = 44100;
            const short channels = 1;
            const short bitsPerSample = 16;
            int dataLength = sampleCount * channels * (bitsPerSample / 8);
            using (var stream = File.Create(path))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(new[] { 'R', 'I', 'F', 'F' });
                writer.Write(36 + dataLength);
                writer.Write(new[] { 'W', 'A', 'V', 'E' });
                writer.Write(new[] { 'f', 'm', 't', ' ' });
                writer.Write(16);
                writer.Write((short)1);
                writer.Write(channels);
                writer.Write(sampleRate);
                writer.Write(sampleRate * channels * (bitsPerSample / 8));
                writer.Write((short)(channels * (bitsPerSample / 8)));
                writer.Write(bitsPerSample);
                writer.Write(new[] { 'd', 'a', 't', 'a' });
                writer.Write(dataLength);
                writer.Write(new byte[dataLength]);
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string path);
    }
}
