using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DJMaxEditor
{
    struct AudioPlayerFmodExDebugInfo
    {
        public float Dsp, Stream, Geometry, Update, Total;
    }

    class AudioPlayerFmodEx : IAudioPlayer
    {
        public AudioPlayerFmodEx()
        {
            FMODEX.RESULT result = Initialize();
            if (result != FMODEX.RESULT.OK)
            {
                Logs.Write("FMOD initialization failed ({0} - {1}); audio playback disabled.",
                    result, FMODEX.Error.String(result));
                ReleaseSystemObjects();
                return;
            }

            m_updateTimer.Tick += UpdateTimer_Tick;
            // FMOD reclaims finished channels and manages virtual voices from update();
            // during active playback the dedicated sequencer thread also pumps UpdateSystem(),
            // so the UI-thread timer only needs a light 25 ms cadence for idle audition cleanup.
            m_updateTimer.Interval = 25;
            m_updateTimer.Enabled = true;
        }

        private void UpdateTimer_Tick(object sender, EventArgs e)
        {
            UpdateSystem();
        }

        public void UpdateSystem()
        {
            lock (_audioLock)
            {
                if (!_disposed && m_system != null)
                {
                    m_system.update();
                }
            }
        }

        public object GetDebugInfo()
        {
            AudioPlayerFmodExDebugInfo debugInfo = new AudioPlayerFmodExDebugInfo();
            lock (_audioLock)
            {
                if (!_disposed && m_system != null)
                {
                    m_system.getCPUUsage(ref debugInfo.Dsp, ref debugInfo.Stream, ref debugInfo.Geometry, ref debugInfo.Update, ref debugInfo.Total);
                }
            }
            return debugInfo;
        }

        public string ActiveOutputMode { get; private set; } = "NONE";

        public int ActiveSampleRate { get; private set; }

        public uint ActiveDspBufferLength { get; private set; }

        public int ActiveDspBufferCount { get; private set; }

        public double EstimatedLatencyMilliseconds { get; private set; }

        // Sounds live in per-document tables so switching charts never reloads samples.
        private sealed class SoundTable
        {
            public readonly FMODEX.Sound[] Sounds = new FMODEX.Sound[MAX_SOUND];
            public bool FullyLoaded;
        }

        private readonly Dictionary<string, SoundTable> _soundTables =
            new Dictionary<string, SoundTable>(StringComparer.OrdinalIgnoreCase);

        private string _soundContextKey = string.Empty;

        private SoundTable CurrentTable
        {
            get
            {
                SoundTable table;
                if (!_soundTables.TryGetValue(_soundContextKey, out table))
                {
                    table = new SoundTable();
                    _soundTables[_soundContextKey] = table;
                }
                return table;
            }
        }

        public void SetSoundContext(string key)
        {
            lock (_audioLock)
            {
                _soundContextKey = key ?? string.Empty;
            }
        }

        public bool IsSoundContextLoaded(string key)
        {
            lock (_audioLock)
            {
                SoundTable table;
                return _soundTables.TryGetValue(key ?? string.Empty, out table) && table.FullyLoaded;
            }
        }

        public void MarkSoundContextLoaded(string key)
        {
            lock (_audioLock)
            {
                string normalizedKey = key ?? string.Empty;
                if (!_soundTables.TryGetValue(normalizedKey, out SoundTable table))
                {
                    table = new SoundTable();
                    _soundTables[normalizedKey] = table;
                }
                table.FullyLoaded = true;
            }
        }

        public void ReleaseSoundContext(string key)
        {
            lock (_audioLock)
            {
                string normalizedKey = key ?? string.Empty;
                if (!_soundTables.TryGetValue(normalizedKey, out SoundTable table))
                {
                    return;
                }
                ReleaseSoundTable(table);
                _soundTables.Remove(normalizedKey);
            }
        }

        public void RenameSoundContext(string oldKey, string newKey)
        {
            lock (_audioLock)
            {
                string from = oldKey ?? string.Empty;
                string to = newKey ?? string.Empty;
                if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (_soundTables.TryGetValue(from, out SoundTable table))
                {
                    if (_soundTables.TryGetValue(to, out SoundTable existing) && !ReferenceEquals(existing, table))
                    {
                        ReleaseSoundTable(existing);
                    }
                    _soundTables.Remove(from);
                    _soundTables[to] = table;
                }

                if (string.Equals(_soundContextKey, from, StringComparison.OrdinalIgnoreCase))
                {
                    _soundContextKey = to;
                }
            }
        }

        private static void ReleaseSoundTable(SoundTable table)
        {
            if (table == null)
            {
                return;
            }

            for (int i = 0; i < table.Sounds.Length; i++)
            {
                if (table.Sounds[i] != null)
                {
                    table.Sounds[i].release();
                    table.Sounds[i] = null;
                }
            }
        }

        public bool LoadSound(uint index, string name, int mode = 0)
        {
            lock (_audioLock)
            {
                if (_disposed || m_system == null || index >= MAX_SOUND)
                {
                    return false;
                }

                FMODEX.Sound[] sounds = CurrentTable.Sounds;
                if (sounds[index] != null)
                {
                    sounds[index].release();
                    sounds[index] = null;
                }

                FMODEX.MODE fmodMode = mode == 0 ? FMODEX.MODE.CREATESAMPLE : FMODEX.MODE.CREATESTREAM;

                FMODEX.RESULT result =
                    m_system.createSound(
                        name,
                        fmodMode |
                        FMODEX.MODE._2D |
                        FMODEX.MODE.SOFTWARE |
                        FMODEX.MODE.LOOP_OFF |
                        FMODEX.MODE.ACCURATETIME
                        /*| (FMODEX.MODE._2D | FMODEX.MODE.HARDWARE | FMODEX.MODE.CREATESTREAM)*/,
                        ref sounds[index]
                    );

                // FMOD Ex's file reader rejects some valid small Ogg Vorbis files (where the
                // setup header spans two pages and audio fits in a single EOS page) with
                // ERR_FILE_COULDNOTSEEK, and ANSI path marshaling can fail on Unicode paths.
                // Decoding from memory via OPENMEMORY | CREATESAMPLE resolves both cleanly
                // without modifying the source file on disk.
                if (result != FMODEX.RESULT.OK && !string.IsNullOrEmpty(name) && File.Exists(name))
                {
                    result = LoadSoundFromMemory(name, ref sounds[index]);
                }

                if (result != FMODEX.RESULT.OK)
                {
                    sounds[index] = null;
                    Logs.Write("FMOD LoadSound error ({0} - {1}): {2}",
                        result, FMODEX.Error.String(result), Path.GetFileName(name ?? string.Empty));
                }

                return result == FMODEX.RESULT.OK;
            }
        }

        private const long MaxMemorySoundBytes = 256L * 1024L * 1024L;

        private FMODEX.RESULT LoadSoundFromMemory(string path, ref FMODEX.Sound sound)
        {
            byte[] data;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    return FMODEX.RESULT.ERR_FILE_NOTFOUND;
                }
                if (info.Length <= 0 || info.Length > MaxMemorySoundBytes)
                {
                    return FMODEX.RESULT.ERR_MEMORY;
                }
                data = File.ReadAllBytes(path);
            }
            catch
            {
                return FMODEX.RESULT.ERR_FILE_NOTFOUND;
            }

            if (data == null || data.Length == 0)
            {
                return FMODEX.RESULT.ERR_FORMAT;
            }

            FMODEX.RESULT result = CreateSoundFromMemoryBuffer(data, ref sound);
            if (result != FMODEX.RESULT.OK && IsMissingVorbisBosOgg(data))
            {
                FMODEX.RESULT repairedResult = TryLoadRepairedVorbisFromMemory(path, data, ref sound);
                if (repairedResult == FMODEX.RESULT.OK)
                {
                    return FMODEX.RESULT.OK;
                }
            }
            return result;
        }

        private FMODEX.RESULT CreateSoundFromMemoryBuffer(byte[] data, ref FMODEX.Sound sound)
        {
            FMODEX.CREATESOUNDEXINFO exinfo = new FMODEX.CREATESOUNDEXINFO();
            exinfo.cbsize = Marshal.SizeOf(exinfo);
            exinfo.length = (uint)data.Length;

            // Always use CREATESAMPLE (never CREATESTREAM) with OPENMEMORY so FMOD decodes
            // the PCM buffer immediately and does not hold a pointer to the managed byte[].
            return m_system.createSound(
                data,
                FMODEX.MODE.OPENMEMORY |
                FMODEX.MODE.CREATESAMPLE |
                FMODEX.MODE._2D |
                FMODEX.MODE.SOFTWARE |
                FMODEX.MODE.LOOP_OFF |
                FMODEX.MODE.ACCURATETIME,
                ref exinfo,
                ref sound
            );
        }

        private static bool IsMissingVorbisBosOgg(byte[] data)
        {
            if (data == null || data.Length < 40)
            {
                return false;
            }
            if (data[0] != (byte)'O' || data[1] != (byte)'g' || data[2] != (byte)'g' || data[3] != (byte)'S')
            {
                return false;
            }
            // BOS flag (0x02) must be absent and sequence number should be 1 (Page 1: comment+setup).
            if ((data[5] & 0x02) != 0)
            {
                return false;
            }
            uint seq = BitConverter.ToUInt32(data, 18);
            if (seq != 1)
            {
                return false;
            }
            int payloadOffset = 27 + data[26];
            if (payloadOffset + 7 > data.Length)
            {
                return false;
            }
            return data[payloadOffset] == 0x03 &&
                data[payloadOffset + 1] == (byte)'v' &&
                data[payloadOffset + 2] == (byte)'o' &&
                data[payloadOffset + 3] == (byte)'r' &&
                data[payloadOffset + 4] == (byte)'b' &&
                data[payloadOffset + 5] == (byte)'i' &&
                data[payloadOffset + 6] == (byte)'s';
        }

        private FMODEX.RESULT TryLoadRepairedVorbisFromMemory(string path, byte[] page1AndRest, ref FMODEX.Sound sound)
        {
            uint serial = BitConverter.ToUInt32(page1AndRest, 14);
            List<byte[]> candidates = CollectCandidateVorbisIdents(path);
            byte[] combined = null;

            for (int i = 0; i < candidates.Count; i++)
            {
                byte[] page0 = BuildVorbisBosPage(serial, candidates[i]);
                int totalLen = page0.Length + page1AndRest.Length;
                if (combined == null || combined.Length != totalLen)
                {
                    combined = new byte[totalLen];
                    Buffer.BlockCopy(page1AndRest, 0, combined, page0.Length, page1AndRest.Length);
                }
                Buffer.BlockCopy(page0, 0, combined, 0, page0.Length);

                FMODEX.Sound probe = null;
                FMODEX.RESULT res = CreateSoundFromMemoryBuffer(combined, ref probe);
                if (res == FMODEX.RESULT.OK && probe != null)
                {
                    sound = probe;
                    return FMODEX.RESULT.OK;
                }
                if (probe != null)
                {
                    probe.release();
                }
            }
            return FMODEX.RESULT.ERR_FORMAT;
        }

        private static List<byte[]> CollectCandidateVorbisIdents(string path)
        {
            var results = new List<byte[]>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            Action<byte[]> addUnique = ident =>
            {
                if (ident == null || ident.Length != 30) return;
                string key = Convert.ToBase64String(ident);
                if (seen.Add(key))
                {
                    results.Add(ident);
                }
            };

            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    int inspected = 0;
                    foreach (string sibling in Directory.EnumerateFiles(dir, "*.ogg"))
                    {
                        if (sibling.EndsWith("_preview.ogg", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        if (++inspected > 32)
                        {
                            break;
                        }
                        try
                        {
                            byte[] head = new byte[58];
                            using (var fs = new FileStream(sibling, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                            {
                                if (fs.Read(head, 0, 58) == 58 &&
                                    head[0] == (byte)'O' && head[1] == (byte)'g' && head[2] == (byte)'g' && head[3] == (byte)'S' &&
                                    (head[5] & 0x02) != 0 &&
                                    head[28] == 0x01 && head[29] == (byte)'v' && head[30] == (byte)'o' &&
                                    head[31] == (byte)'r' && head[32] == (byte)'b' && head[33] == (byte)'i' && head[34] == (byte)'s')
                                {
                                    byte[] ident = new byte[30];
                                    Buffer.BlockCopy(head, 28, ident, 0, 30);
                                    addUnique(ident);
                                }
                            }
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }

            // Standard Vorbis ident fallbacks (blocksize 256/2048 = 0xB8, or 256/1024 = 0xA9 for 22kHz).
            addUnique(CreateVorbisIdentPayload(2, 44100, 160000, 0xB8));
            addUnique(CreateVorbisIdentPayload(1, 44100, 96000, 0xB8));
            addUnique(CreateVorbisIdentPayload(2, 48000, 160000, 0xB8));
            addUnique(CreateVorbisIdentPayload(2, 32000, 120000, 0xB8));
            addUnique(CreateVorbisIdentPayload(1, 32000, 86000, 0xB8));
            addUnique(CreateVorbisIdentPayload(2, 22050, 77334, 0xA9));
            addUnique(CreateVorbisIdentPayload(1, 22050, 45111, 0xA9));
            return results;
        }

        private static byte[] CreateVorbisIdentPayload(byte channels, uint sampleRate, int nominalBitrate, byte blocksizeByte)
        {
            byte[] p = new byte[30];
            p[0] = 0x01;
            p[1] = (byte)'v'; p[2] = (byte)'o'; p[3] = (byte)'r';
            p[4] = (byte)'b'; p[5] = (byte)'i'; p[6] = (byte)'s';
            // vorbis_version = 0 (bytes 7..10)
            p[11] = channels;
            Buffer.BlockCopy(BitConverter.GetBytes(sampleRate), 0, p, 12, 4);
            // bitrate_max = 0 (16..19), bitrate_nominal (20..23), bitrate_min = 0 (24..27)
            Buffer.BlockCopy(BitConverter.GetBytes(nominalBitrate), 0, p, 20, 4);
            p[28] = blocksizeByte;
            p[29] = 0x01; // framing flag
            return p;
        }

        private static byte[] BuildVorbisBosPage(uint serial, byte[] identPayload)
        {
            byte[] page = new byte[58];
            page[0] = (byte)'O'; page[1] = (byte)'g'; page[2] = (byte)'g'; page[3] = (byte)'S';
            page[4] = 0x00; // version
            page[5] = 0x02; // BOS
            // granule_position = 0 (bytes 6..13)
            Buffer.BlockCopy(BitConverter.GetBytes(serial), 0, page, 14, 4);
            // page_sequence_number = 0 (bytes 18..21)
            // crc_checksum placeholder = 0 (bytes 22..25)
            page[26] = 1;  // page_segments
            page[27] = 30; // segment_table[0] = 30 bytes
            Buffer.BlockCopy(identPayload, 0, page, 28, 30);

            uint crc = ComputeOggCrc32(page);
            Buffer.BlockCopy(BitConverter.GetBytes(crc), 0, page, 22, 4);
            return page;
        }

        private static uint ComputeOggCrc32(byte[] data)
        {
            uint crc = 0;
            for (int i = 0; i < data.Length; i++)
            {
                crc ^= (uint)data[i] << 24;
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((crc & 0x80000000u) != 0)
                    {
                        crc = (crc << 1) ^ 0x04C11DB7u;
                    }
                    else
                    {
                        crc <<= 1;
                    }
                }
            }
            return crc;
        }

        public bool PauseSound(uint channelIndex)
        {
            lock (_audioLock)
            {
                if (_disposed || m_system == null)
                {
                    return false;
                }

                List<TrackVoice> list;
                if (!_trackChannels.TryGetValue(channelIndex, out list) || list.Count == 0)
                {
                    return false;
                }

                PruneStoppedChannelsLocked(list);
                bool anyOk = false;
                for (int i = 0; i < list.Count; i++)
                {
                    bool paused = false;
                    FMODEX.RESULT iresult = list[i].Channel.getPaused(ref paused);
                    if (iresult == FMODEX.RESULT.OK)
                    {
                        list[i].Channel.setPaused(!paused);
                        anyOk = true;
                    }
                }
                return anyOk;
            }
        }

        public bool SetTrackMuted(uint channelIndex, bool muted)
        {
            lock (_audioLock)
            {
                if (_disposed || m_system == null)
                {
                    return false;
                }

                if (muted)
                {
                    _mutedTracks.Add(channelIndex);
                }
                else
                {
                    _mutedTracks.Remove(channelIndex);
                }

                List<TrackVoice> list;
                if (!_trackChannels.TryGetValue(channelIndex, out list) || list.Count == 0)
                {
                    return true;
                }

                PruneStoppedChannelsLocked(list);
                for (int i = 0; i < list.Count; i++)
                {
                    list[i].Channel.setMute(muted);
                }
                return true;
            }
        }

        public bool IsSoundPlayingOnTrack(uint channelIndex, uint soundIndex)
        {
            lock (_audioLock)
            {
                if (_disposed || m_system == null)
                {
                    return false;
                }

                List<TrackVoice> list;
                if (!_trackChannels.TryGetValue(channelIndex, out list) || list.Count == 0)
                {
                    return false;
                }

                PruneStoppedChannelsLocked(list);
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].SoundIndex == soundIndex)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        public bool StopSound(uint channelIndex)
        {
            lock (_audioLock)
            {
                if (_disposed || m_system == null)
                {
                    return false;
                }

                bool anyStopped = false;
                if (channelIndex == AuditionReservedChannel && _auditionChannel != null)
                {
                    _auditionChannel.stop();
                    _auditionChannel = null;
                    anyStopped = true;
                }

                List<TrackVoice> list;
                if (_trackChannels.TryGetValue(channelIndex, out list) && list.Count > 0)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        FMODEX.Channel ch = list[i].Channel;
                        if (ch == null) continue;
                        bool isPlaying = false;
                        if (ch.isPlaying(ref isPlaying) == FMODEX.RESULT.OK && isPlaying)
                        {
                            if (ch.stop() == FMODEX.RESULT.OK) anyStopped = true;
                        }
                    }
                    list.Clear();
                }

                return anyStopped;
            }
        }

        public void StopAllSounds()
        {
            lock (_audioLock)
            {
                StopAllSoundsLocked();
            }
        }

        private void StopAllSoundsLocked()
        {
            if (m_playbackGroup != null)
            {
                m_playbackGroup.stop();
                m_playbackGroup.setPaused(false);
            }
            // Auditioned sounds live outside the playback group; stop them explicitly.
            if (_auditionChannel != null)
            {
                _auditionChannel.stop();
                _auditionChannel = null;
            }
            foreach (List<TrackVoice> list in _trackChannels.Values)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    list[i].Channel?.stop();
                }
                list.Clear();
            }
            _trackChannels.Clear();
            _mutedTracks.Clear();
        }

        private static void PruneStoppedChannelsLocked(List<TrackVoice> list)
        {
            int write = 0;
            for (int read = 0; read < list.Count; read++)
            {
                TrackVoice voice = list[read];
                FMODEX.Channel ch = voice.Channel;
                if (ch == null) continue;
                bool isPlaying = false;
                if (ch.isPlaying(ref isPlaying) == FMODEX.RESULT.OK && isPlaying)
                {
                    list[write++] = voice;
                }
            }
            if (write < list.Count)
            {
                list.RemoveRange(write, list.Count - write);
            }
        }

        public bool PlaySound(uint channelIndex, uint soundIndex, float volume, byte pan, uint offsetMilliseconds = 0, bool audition = false)
        {
            lock (_audioLock)
            {
                if (_disposed || m_system == null || soundIndex >= MAX_SOUND)
                {
                    return false;
                }

                FMODEX.Sound sound = CurrentTable.Sounds[soundIndex];
                if (sound == null)
                {
                    return false;
                }

                // Audition channels live outside m_playbackGroup in a dedicated slot so they
                // can never collide with or orphan voices on track 99 of >=100-track charts.
                if (audition && _auditionChannel != null)
                {
                    _auditionChannel.stop();
                    _auditionChannel = null;
                }

                // convert pan settings
                float fpan = 0;
                if (64 < (int)pan)
                {
                    fpan = (float)(((double)pan - 64.0) / 63.0);
                }
                else
                {
                    fpan = (float)(((double)pan - 64.0) / 64.0);
                }

                FMODEX.Channel chan = null;
                FMODEX.RESULT result = m_system.playSound(FMODEX.CHANNELINDEX.FREE, sound, true, ref chan);
                if (result == FMODEX.RESULT.OK && chan != null)
                {
                    // A paused group mutes its channels no matter the channel's own paused
                    // state, so auditioned sounds stay out of the transport group.
                    if (m_playbackGroup != null && !audition)
                    {
                        chan.setChannelGroup(m_playbackGroup);
                    }
                    chan.setVolume(volume);
                    chan.setPan(fpan);

                    // Seek while still paused so the first audible buffer is already mid-sample
                    // (BGM restore on mid-chart play). If the offset is past EOF, stop rather
                    // than erroneously starting from 0 ms.
                    if (offsetMilliseconds != 0)
                    {
                        FMODEX.RESULT seekResult = chan.setPosition(offsetMilliseconds, FMODEX.TIMEUNIT.MS);
                        if (seekResult != FMODEX.RESULT.OK)
                        {
                            chan.stop();
                            return false;
                        }
                    }

                    if (audition)
                    {
                        _auditionChannel = chan;
                    }
                    else
                    {
                        if (_mutedTracks.Contains(channelIndex))
                        {
                            chan.setMute(true);
                        }
                        List<TrackVoice> list;
                        if (!_trackChannels.TryGetValue(channelIndex, out list))
                        {
                            list = new List<TrackVoice>(4);
                            _trackChannels[channelIndex] = list;
                        }
                        else if (list.Count >= 4)
                        {
                            PruneStoppedChannelsLocked(list);
                        }
                        list.Add(new TrackVoice { Channel = chan, SoundIndex = soundIndex });
                    }

                    chan.setPaused(false);
                }

                return result == FMODEX.RESULT.OK;
            }
        }

        public uint GetSoundLengthMilliseconds(uint soundIndex)
        {
            lock (_audioLock)
            {
                if (_disposed || m_system == null || soundIndex >= MAX_SOUND)
                {
                    return 0;
                }
                FMODEX.Sound sound = CurrentTable.Sounds[soundIndex];
                if (sound == null)
                {
                    return 0;
                }
                uint length = 0;
                if (sound.getLength(ref length, FMODEX.TIMEUNIT.MS) != FMODEX.RESULT.OK)
                {
                    return 0;
                }
                return length;
            }
        }

        public bool SetVolume(uint channelIndex, float volume)
        {
            lock (_audioLock)
            {
                if (_disposed || m_system == null)
                {
                    return false;
                }

                List<TrackVoice> list;
                if (!_trackChannels.TryGetValue(channelIndex, out list) || list.Count == 0)
                {
                    return false;
                }

                PruneStoppedChannelsLocked(list);
                bool anyOk = false;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].Channel.setVolume(volume) == FMODEX.RESULT.OK)
                    {
                        anyOk = true;
                    }
                }
                return anyOk;
            }
        }

        public bool TryExtractSoundWaveformPeaks(
            string soundContextKey,
            uint soundIndex,
            int bucketsPerSecond,
            out float[] peaks,
            out double durationMs)
        {
            peaks = null;
            durationMs = 0.0;

            if (soundIndex >= MAX_SOUND || bucketsPerSecond <= 0)
            {
                return false;
            }

            string resolvedKey;
            FMODEX.Sound targetSound;
            FMODEX.SOUND_FORMAT sFormat = FMODEX.SOUND_FORMAT.NONE;
            int channels = 0;
            int bits = 0;
            uint lenMs = 0;
            uint pcmBytes = 0;

            lock (_audioLock)
            {
                if (_disposed || m_system == null)
                {
                    return false;
                }

                resolvedKey = (soundContextKey ?? _soundContextKey) ?? string.Empty;
                SoundTable table;
                if (!_soundTables.TryGetValue(resolvedKey, out table) || table == null)
                {
                    return false;
                }

                targetSound = table.Sounds[soundIndex];
                if (targetSound == null)
                {
                    return false;
                }

                FMODEX.SOUND_TYPE sType = FMODEX.SOUND_TYPE.UNKNOWN;
                if (targetSound.getFormat(ref sType, ref sFormat, ref channels, ref bits) != FMODEX.RESULT.OK ||
                    channels <= 0 || bits < 8)
                {
                    return false;
                }

                if (sFormat != FMODEX.SOUND_FORMAT.PCM8 &&
                    sFormat != FMODEX.SOUND_FORMAT.PCM16 &&
                    sFormat != FMODEX.SOUND_FORMAT.PCM24 &&
                    sFormat != FMODEX.SOUND_FORMAT.PCM32 &&
                    sFormat != FMODEX.SOUND_FORMAT.PCMFLOAT)
                {
                    return false;
                }

                if (targetSound.getLength(ref lenMs, FMODEX.TIMEUNIT.MS) != FMODEX.RESULT.OK ||
                    targetSound.getLength(ref pcmBytes, FMODEX.TIMEUNIT.PCMBYTES) != FMODEX.RESULT.OK ||
                    lenMs == 0 || pcmBytes == 0)
                {
                    return false;
                }
            }

            int bytesPerSample = bits / 8;
            int bytesPerFrame = bytesPerSample * channels;
            if (bytesPerFrame <= 0)
            {
                return false;
            }

            long totalFrames = pcmBytes / bytesPerFrame;
            if (totalFrames <= 0)
            {
                return false;
            }

            int bucketCount = Math.Max(1, Math.Min(120000, (int)Math.Ceiling((lenMs * (double)bucketsPerSecond) / 1000.0)));
            var result = new float[bucketCount];
            double framesPerBucket = totalFrames / (double)bucketCount;
            int frameStride = framesPerBucket > 256.0 ? 4 : (framesPerBucket > 64.0 ? 2 : 1);
            const int chunkBytesTarget = 262144; // 256 KB per short lock slice (<0.05 ms memcpy)
            int chunkFrames = Math.Max(1, chunkBytesTarget / bytesPerFrame);
            byte[] chunk = new byte[chunkFrames * bytesPerFrame];
            double frameToBucket = bucketCount / (double)Math.Max(1L, totalFrames);

            uint byteOffset = 0;
            uint maxAlignedBytes = pcmBytes - (pcmBytes % (uint)bytesPerFrame);
            long globalFrame = 0;

            while (byteOffset < maxAlignedBytes)
            {
                uint sliceBytes = (uint)Math.Min((long)chunk.Length, (long)(maxAlignedBytes - byteOffset));
                sliceBytes -= sliceBytes % (uint)bytesPerFrame;
                if (sliceBytes == 0) break;

                int copied = 0;
                lock (_audioLock)
                {
                    if (_disposed || m_system == null)
                    {
                        return false;
                    }
                    SoundTable table;
                    if (!_soundTables.TryGetValue(resolvedKey, out table) ||
                        table == null ||
                        !ReferenceEquals(table.Sounds[soundIndex], targetSound))
                    {
                        return false;
                    }

                    IntPtr ptr1 = IntPtr.Zero;
                    IntPtr ptr2 = IntPtr.Zero;
                    uint len1 = 0;
                    uint len2 = 0;
                    if (targetSound.@lock(byteOffset, sliceBytes, ref ptr1, ref ptr2, ref len1, ref len2) != FMODEX.RESULT.OK)
                    {
                        return false;
                    }
                    try
                    {
                        if (ptr1 != IntPtr.Zero && len1 > 0)
                        {
                            int n1 = (int)Math.Min(len1, (uint)chunk.Length);
                            Marshal.Copy(ptr1, chunk, 0, n1);
                            copied += n1;
                        }
                        if (ptr2 != IntPtr.Zero && len2 > 0 && copied < chunk.Length)
                        {
                            int n2 = (int)Math.Min(len2, (uint)(chunk.Length - copied));
                            Marshal.Copy(ptr2, chunk, copied, n2);
                            copied += n2;
                        }
                    }
                    finally
                    {
                        targetSound.unlock(ptr1, ptr2, len1, len2);
                    }
                }

                // Decode samples and accumulate peaks completely outside _audioLock so
                // PlaybackSequencer and UI timers never contend on PCM scanning.
                int framesInChunk = copied / bytesPerFrame;
                for (int f = 0; f < framesInChunk; f += frameStride)
                {
                    int frameByte = f * bytesPerFrame;
                    float framePeak = 0f;
                    for (int ch = 0; ch < channels; ch++)
                    {
                        int sOff = frameByte + (ch * bytesPerSample);
                        float amp = DecodeSampleAmplitude(chunk, sOff, sFormat);
                        if (amp > framePeak) framePeak = amp;
                    }

                    int bucket = (int)((globalFrame + f) * frameToBucket);
                    if (bucket >= 0 && bucket < bucketCount && framePeak > result[bucket])
                    {
                        result[bucket] = framePeak;
                    }
                }

                globalFrame += framesInChunk;
                byteOffset += sliceBytes;
            }

            peaks = result;
            durationMs = lenMs;
            return true;
        }

        internal FMODEX.Channel GetLatestChannel(uint channelIndex)
        {
            lock (_audioLock)
            {
                if (_trackChannels.TryGetValue(channelIndex, out List<TrackVoice> list) && list.Count > 0)
                {
                    return list[list.Count - 1].Channel;
                }
                return channelIndex == AuditionReservedChannel ? _auditionChannel : null;
            }
        }

        private static float DecodeSampleAmplitude(byte[] buf, int off, FMODEX.SOUND_FORMAT format)
        {
            switch (format)
            {
                case FMODEX.SOUND_FORMAT.PCM8:
                    return Math.Abs((buf[off] - 128) / 128f);

                case FMODEX.SOUND_FORMAT.PCM16:
                {
                    short s = (short)(buf[off] | (buf[off + 1] << 8));
                    int abs = s == short.MinValue ? 32768 : Math.Abs((int)s);
                    return abs / 32768f;
                }

                case FMODEX.SOUND_FORMAT.PCM24:
                {
                    int raw = buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16);
                    if ((raw & 0x800000) != 0) raw |= unchecked((int)0xFF000000);
                    return Math.Min(1f, Math.Abs(raw) / 8388608f);
                }

                case FMODEX.SOUND_FORMAT.PCM32:
                {
                    int raw = BitConverter.ToInt32(buf, off);
                    return (float)Math.Min(1.0, Math.Abs((double)raw) / 2147483648.0);
                }

                case FMODEX.SOUND_FORMAT.PCMFLOAT:
                {
                    float val = BitConverter.ToSingle(buf, off);
                    if (float.IsNaN(val) || float.IsInfinity(val)) return 0f;
                    float abs = Math.Abs(val);
                    return abs > 1f ? 1f : abs;
                }

                default:
                    return 0f;
            }
        }

        public uint GetPosition(uint channelIndex)
        {
            lock (_audioLock)
            {
                if (_disposed || m_system == null)
                {
                    return 0;
                }

                uint result = 0;
                FMODEX.Channel channel = null;
                if (_trackChannels.TryGetValue(channelIndex, out List<TrackVoice> list) && list.Count > 0)
                {
                    channel = list[list.Count - 1].Channel;
                }
                else if (channelIndex == AuditionReservedChannel)
                {
                    channel = _auditionChannel;
                }

                if (channel != null)
                {
                    channel.getPosition(ref result, FMODEX.TIMEUNIT.PCM);
                }

                return result;
            }
        }

        public void PauseAllSounds()
        {
            lock (_audioLock)
            {
                if (_disposed || m_playbackGroup == null)
                {
                    return;
                }

                bool paused = false;
                if (m_playbackGroup.getPaused(ref paused) == FMODEX.RESULT.OK)
                {
                    m_playbackGroup.setPaused(!paused);
                }
            }
        }

        public void Dispose()
        {
            Timer timer = m_updateTimer;
            m_updateTimer = null;
            if (timer != null)
            {
                timer.Stop();
                timer.Tick -= UpdateTimer_Tick;
                timer.Dispose();
            }

            lock (_audioLock)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;

                StopAllSoundsLocked();

                foreach (SoundTable table in _soundTables.Values)
                {
                    ReleaseSoundTable(table);
                }
                _soundTables.Clear();

                ReleaseSystemObjects();
            }
        }

        private void ReleaseSystemObjects()
        {
            if (m_playbackGroup != null)
            {
                try { m_playbackGroup.release(); } catch { }
                m_playbackGroup = null;
            }

            if (m_system != null)
            {
                try { m_system.close(); } catch { }
                try { m_system.release(); } catch { }
                m_system = null;
            }
        }

        private readonly object _audioLock = new object();

        private bool _disposed;

        private Timer m_updateTimer = new Timer(); 

        private FMODEX.System m_system = null;

        private FMODEX.ChannelGroup m_playbackGroup = null;

        private const uint AuditionReservedChannel = 99;

        private struct TrackVoice
        {
            public FMODEX.Channel Channel;
            public uint SoundIndex;
        }

        private FMODEX.Channel _auditionChannel;

        private readonly Dictionary<uint, List<TrackVoice>> _trackChannels =
            new Dictionary<uint, List<TrackVoice>>();

        private readonly HashSet<uint> _mutedTracks = new HashSet<uint>();

        public const int MAX_CHANNEL = 100;

        public const int MAX_SOUND = 2000;

        private int n_numdrivers;

        private int m_controlpaneloutput;

        private FMODEX.SPEAKERMODE _speakermode;

        private FMODEX.CAPS m_caps;

        private FMODEX.RESULT Initialize()
        {
            // Prefer WASAPI with a tight 256x3 DSP buffer (~16 ms at 48 kHz) over legacy
            // DirectSound (512x4 @ 44.1 kHz + DSound mix latency ~75-80 ms). Fall back
            // gracefully through AUTODETECT and NOSOUND on headless or older audio stacks.
            FMODEX.RESULT result = TryInitializeOutput(FMODEX.OUTPUTTYPE.WASAPI, 256, 3, 48000);
            if (result != FMODEX.RESULT.OK)
            {
                Logs.Write("FMOD WASAPI init failed ({0}); trying AUTODETECT low-latency.", result);
                result = TryInitializeOutput(FMODEX.OUTPUTTYPE.AUTODETECT, 256, 4, 48000);
            }
            if (result != FMODEX.RESULT.OK)
            {
                Logs.Write("FMOD AUTODETECT low-latency init failed ({0}); trying AUTODETECT 512x4.", result);
                result = TryInitializeOutput(FMODEX.OUTPUTTYPE.AUTODETECT, 512, 4, 44100);
            }
            if (result != FMODEX.RESULT.OK)
            {
                Logs.Write("FMOD hardware init failed ({0}); falling back to NOSOUND.", result);
                result = TryInitializeOutput(FMODEX.OUTPUTTYPE.NOSOUND, 512, 4, 44100);
            }
            if (result != FMODEX.RESULT.OK)
            {
                return result;
            }

            RecordActiveAudioMetrics();
            return m_system.createChannelGroup("DJMax Editor playback", ref m_playbackGroup);
        }

        private FMODEX.RESULT TryInitializeOutput(
            FMODEX.OUTPUTTYPE outputType,
            uint dspBufferLength,
            int dspNumBuffers,
            int fallbackSampleRate)
        {
            ReleaseSystemObjects();

            FMODEX.RESULT result = FMODEX.Factory.System_Create(ref m_system);
            if (result != FMODEX.RESULT.OK || m_system == null)
            {
                return result == FMODEX.RESULT.OK ? FMODEX.RESULT.ERR_INITIALIZATION : result;
            }

            if ((result = m_system.setOutput(outputType)) != FMODEX.RESULT.OK)
            {
                return result;
            }

            if ((result = m_system.getNumDrivers(ref n_numdrivers)) != FMODEX.RESULT.OK)
            {
                return result;
            }

            int sampleRate = fallbackSampleRate;
            if (outputType == FMODEX.OUTPUTTYPE.NOSOUND)
            {
                m_system.setDSPBufferSize(dspBufferLength, dspNumBuffers);
            }
            else
            {
                if (n_numdrivers <= 0)
                {
                    return FMODEX.RESULT.ERR_OUTPUT_INIT;
                }

                if ((result = m_system.getDriverCaps(0, ref m_caps, ref m_controlpaneloutput, ref _speakermode)) != FMODEX.RESULT.OK)
                {
                    return result;
                }

                if ((result = m_system.setSpeakerMode(_speakermode)) != FMODEX.RESULT.OK)
                {
                    return result;
                }

                if (m_controlpaneloutput >= 44100 && m_controlpaneloutput <= 96000)
                {
                    sampleRate = m_controlpaneloutput;
                }

                if ((m_caps & FMODEX.CAPS.HARDWARE_EMULATED) != 0)
                {
                    m_system.setDSPBufferSize(1024, 8);
                }
                else
                {
                    m_system.setDSPBufferSize(dspBufferLength, dspNumBuffers);
                }
            }

            m_system.setSoftwareFormat(sampleRate, FMODEX.SOUND_FORMAT.PCMFLOAT, 0, 0, FMODEX.DSP_RESAMPLER.LINEAR);

            // Keysound-dense charts can keep dozens of samples sounding at once
            // (long cymbal/song tails), so 32 voices is not enough.
            return m_system.init(256, FMODEX.INITFLAGS.NORMAL, (IntPtr)null);
        }

        private void RecordActiveAudioMetrics()
        {
            if (m_system == null)
            {
                return;
            }

            FMODEX.OUTPUTTYPE activeOutput = FMODEX.OUTPUTTYPE.UNKNOWN;
            m_system.getOutput(ref activeOutput);
            ActiveOutputMode = activeOutput.ToString();

            uint dspLen = 0;
            int dspCount = 0;
            m_system.getDSPBufferSize(ref dspLen, ref dspCount);
            ActiveDspBufferLength = dspLen;
            ActiveDspBufferCount = dspCount;

            int rate = 0;
            FMODEX.SOUND_FORMAT fmt = FMODEX.SOUND_FORMAT.NONE;
            int numOutputChannels = 0;
            int maxInputChannels = 0;
            FMODEX.DSP_RESAMPLER resample = FMODEX.DSP_RESAMPLER.LINEAR;
            int bits = 0;
            m_system.getSoftwareFormat(ref rate, ref fmt, ref numOutputChannels, ref maxInputChannels, ref resample, ref bits);
            ActiveSampleRate = rate;

            EstimatedLatencyMilliseconds = rate > 0
                ? (dspLen * (double)dspCount * 1000.0) / rate
                : 0.0;

            Logs.Write("FMOD initialized: {0}, {1} Hz, DSP {2}x{3} ({4:F1} ms)",
                ActiveOutputMode,
                ActiveSampleRate,
                ActiveDspBufferLength,
                ActiveDspBufferCount,
                EstimatedLatencyMilliseconds);
        }
    }
}
