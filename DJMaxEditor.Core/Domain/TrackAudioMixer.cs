using System;
using System.Collections.Generic;

namespace DJMaxEditor.DJMax
{
    /// <summary>
    /// Thread-safe per-track Mute (M) and Solo (S) audio mixer state attached to a chart.
    /// Queried by the real-time audio sequencer thread (<c>Player.OnEvent</c>) and mutated
    /// from the UI thread when clicking track-header <c>M</c>/<c>S</c> toggles.
    /// </summary>
    public sealed class TrackAudioMixer
    {
        private readonly object _sync = new object();
        private readonly HashSet<uint> _muted = new HashSet<uint>();
        private readonly HashSet<uint> _soloed = new HashSet<uint>();

        public event EventHandler Changed;

        public int MutedCount
        {
            get { lock (_sync) { return _muted.Count; } }
        }

        public int SoloedCount
        {
            get { lock (_sync) { return _soloed.Count; } }
        }

        public bool HasAnyMute
        {
            get { lock (_sync) { return _muted.Count > 0; } }
        }

        public bool HasAnySolo
        {
            get { lock (_sync) { return _soloed.Count > 0; } }
        }

        public bool IsMuted(uint trackIdx)
        {
            lock (_sync) { return _muted.Contains(trackIdx); }
        }

        public bool IsSoloed(uint trackIdx)
        {
            lock (_sync) { return _soloed.Contains(trackIdx); }
        }

        /// <summary>
        /// True when <paramref name="trackIdx"/> should produce sound during playback:
        /// if any track is soloed, only soloed (and unmuted) tracks sound; otherwise all
        /// unmuted tracks sound.
        /// </summary>
        public bool IsAudible(uint trackIdx)
        {
            lock (_sync)
            {
                if (_muted.Contains(trackIdx))
                {
                    return false;
                }
                if (_soloed.Count > 0)
                {
                    return _soloed.Contains(trackIdx);
                }
                return true;
            }
        }

        public bool ToggleMute(uint trackIdx)
        {
            bool nowMuted;
            lock (_sync)
            {
                if (_muted.Contains(trackIdx))
                {
                    _muted.Remove(trackIdx);
                    nowMuted = false;
                }
                else
                {
                    _muted.Add(trackIdx);
                    _soloed.Remove(trackIdx);
                    nowMuted = true;
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return nowMuted;
        }

        public bool ToggleSolo(uint trackIdx)
        {
            bool nowSoloed;
            lock (_sync)
            {
                if (_soloed.Contains(trackIdx))
                {
                    _soloed.Remove(trackIdx);
                    nowSoloed = false;
                }
                else
                {
                    _soloed.Add(trackIdx);
                    _muted.Remove(trackIdx);
                    nowSoloed = true;
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return nowSoloed;
        }

        public void ClearMutes()
        {
            bool changed;
            lock (_sync)
            {
                changed = _muted.Count > 0;
                _muted.Clear();
            }
            if (changed)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public void ClearSolos()
        {
            bool changed;
            lock (_sync)
            {
                changed = _soloed.Count > 0;
                _soloed.Clear();
            }
            if (changed)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public void ClearAll()
        {
            bool changed;
            lock (_sync)
            {
                changed = _muted.Count > 0 || _soloed.Count > 0;
                _muted.Clear();
                _soloed.Clear();
            }
            if (changed)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
