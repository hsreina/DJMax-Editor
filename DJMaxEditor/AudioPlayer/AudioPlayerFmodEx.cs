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
                }

                return result == FMODEX.RESULT.OK;
            }
        }

        private FMODEX.RESULT LoadSoundFromMemory(string path, ref FMODEX.Sound sound)
        {
            byte[] data;
            try
            {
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

        public bool PauseSound(uint channelIndex)
        {
            lock (_audioLock)
            {
                if (_disposed || m_system == null)
                {
                    return false;
                }

                channelIndex %= MAX_CHANNEL;

                if (channelIndex >= MAX_CHANNEL)
                {
                    return false;
                }

                FMODEX.Channel channel = _channels[channelIndex];
                if (channel == null)
                {
                    return false;
                }

                bool paused = false;
                FMODEX.RESULT iresult = channel.getPaused(ref paused);
                if (iresult == FMODEX.RESULT.OK)
                {
                    channel.setPaused(!paused);
                }

                return iresult == FMODEX.RESULT.OK;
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

                channelIndex %= MAX_CHANNEL;

                if (channelIndex >= MAX_CHANNEL)
                {
                    return false;
                }

                FMODEX.Channel channel = _channels[channelIndex];
                if (channel == null)
                {
                    return false;
                }

                bool isPlaying = false;
                FMODEX.RESULT iresult = channel.isPlaying(ref isPlaying);
                if (iresult == FMODEX.RESULT.OK && isPlaying)
                {
                    iresult = channel.stop();
                }

                return iresult == FMODEX.RESULT.OK;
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
            foreach (FMODEX.Channel channel in _channels)
            {
                if (channel != null)
                {
                    channel.stop();
                }
            }
            Array.Clear(_channels, 0, _channels.Length);
        }

        public bool PlaySound(uint channelIndex, uint soundIndex, float volume, byte pan, uint offsetMilliseconds = 0, bool audition = false)
        {
            lock (_audioLock)
            {
                if (_disposed || m_system == null)
                {
                    return false;
                }

                channelIndex %= MAX_CHANNEL;

                if ((soundIndex >= MAX_SOUND) || (channelIndex >= MAX_CHANNEL))
                {
                    return false;
                }

                FMODEX.Sound sound = CurrentTable.Sounds[soundIndex];
                if (sound == null)
                {
                    return false;
                }

                // Audition channels live outside m_playbackGroup; stop any previous audition
                // on this slot before overwriting the handle so it can never be orphaned.
                if (audition && _channels[channelIndex] != null)
                {
                    _channels[channelIndex].stop();
                    _channels[channelIndex] = null;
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
                FMODEX.RESULT result = m_system.playSound(FMODEX.CHANNELINDEX.FREE, sound, true, ref _channels[channelIndex]);
                if (result == FMODEX.RESULT.OK)
                {
                    chan = _channels[channelIndex];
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
                            _channels[channelIndex] = null;
                            return false;
                        }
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

                channelIndex %= MAX_CHANNEL;

                FMODEX.Channel channel = _channels[channelIndex];

                if (channel == null)
                {
                    return false;
                }

                FMODEX.RESULT result = channel.setVolume(volume);

                return result == FMODEX.RESULT.OK;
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

                channelIndex %= MAX_CHANNEL;

                uint result = 0;

                FMODEX.Channel channel = _channels[channelIndex];

                if (channel != null)
                {
                    FMODEX.RESULT fmodResult =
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

        private FMODEX.Channel[] _channels = new FMODEX.Channel[MAX_CHANNEL];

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
