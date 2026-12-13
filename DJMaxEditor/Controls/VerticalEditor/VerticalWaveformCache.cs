using System;
using System.Collections.Generic;
using DJMaxEditor.DJMax;
using DJMaxEditor.Modes;

namespace DJMaxEditor.Controls.VerticalEditor
{
    /// <summary>
    /// Immutable chart-aligned audio waveform envelope (normalized peak amplitudes in <c>[0..1]</c>
    /// sampled at fixed wall-clock intervals) paired with the <see cref="TempoTimeMap"/> used to
    /// map chart ticks to milliseconds.
    /// </summary>
    internal sealed class VerticalWaveformSnapshot
    {
        public VerticalWaveformSnapshot(
            string soundContextKey,
            int bucketsPerSecond,
            float[] peaks,
            TempoTimeMap timeMap)
        {
            SoundContextKey = soundContextKey ?? string.Empty;
            BucketsPerSecond = Math.Max(1, bucketsPerSecond);
            Peaks = peaks ?? Array.Empty<float>();
            TimeMap = timeMap;
        }

        public string SoundContextKey { get; }
        public int BucketsPerSecond { get; }
        public float[] Peaks { get; }
        public TempoTimeMap TimeMap { get; }
        public bool HasAudio => Peaks.Length > 0 && TimeMap != null;

        /// <summary>
        /// Returns the maximum peak amplitude covering <c>[startMs, endMs]</c> so sharp drum
        /// transients remain crisp even when zoomed far out vertically.
        /// </summary>
        public float SampleRangePeak(double startMs, double endMs)
        {
            if (Peaks.Length == 0) return 0f;
            if (endMs < startMs)
            {
                double t = startMs;
                startMs = endMs;
                endMs = t;
            }
            if (endMs < 0.0) return 0f;

            double scale = BucketsPerSecond / 1000.0;
            int i0 = Math.Max(0, (int)Math.Floor(startMs * scale));
            int i1 = Math.Min(Peaks.Length - 1, (int)Math.Ceiling(endMs * scale));
            if (i0 >= Peaks.Length || i1 < 0) return 0f;
            if (i1 < i0) i1 = i0;

            float peak = 0f;
            int span = i1 - i0;
            int stride = span > 16 ? (span / 16) : 1;
            for (int i = i0; i <= i1; i += stride)
            {
                float v = Peaks[i];
                if (v > peak) peak = v;
            }
            if (Peaks[i1] > peak) peak = Peaks[i1];
            return peak;
        }
    }

    /// <summary>
    /// Composites a chart's loaded audio samples (backing stems and/or keysounds) into a single
    /// lightweight peak envelope aligned with the chart's <see cref="TempoTimeMap"/>.
    /// </summary>
    internal static class VerticalWaveformBuilder
    {
        public const int DefaultBucketsPerSecond = 80;
        private const int MaxTimelineBuckets = 120000; // 25 minutes @ 80 Hz
        private const int MaxUniqueSoundsToExtract = 380;
        private const double BackingStemThresholdMs = 8000.0;

        public static VerticalWaveformSnapshot Build(
            PlayerData model,
            IAudioPlayer audioPlayer,
            string soundContextKey,
            int bucketsPerSecond = DefaultBucketsPerSecond)
        {
            if (model == null || audioPlayer == null || model.Tracks == null)
            {
                return null;
            }
            return BuildFromSnapshot(model.Tracks.Events, TempoTimeMap.Build(model), audioPlayer, soundContextKey, bucketsPerSecond);
        }

        public static VerticalWaveformSnapshot BuildFromSnapshot(
            EventData[] events,
            TempoTimeMap timeMap,
            IAudioPlayer audioPlayer,
            string soundContextKey,
            int bucketsPerSecond = DefaultBucketsPerSecond)
        {
            if (events == null || events.Length == 0 || timeMap == null || audioPlayer == null)
            {
                return null;
            }

            int rate = Math.Max(20, Math.Min(200, bucketsPerSecond));

            // 1. Collect referenced sound placements (tickMs, insNum, volumeScale).
            var placements = new List<SoundPlacement>(Math.Min(events.Length, 4096));
            var uniqueSounds = new HashSet<uint>();
            double maxEventMs = 0.0;

            for (int i = 0; i < events.Length; i++)
            {
                EventData ev = events[i];
                if (ev == null || ev.EventType != EventType.Note || ev.Instrument == null || ev.Instrument.InsNum == 0)
                {
                    continue;
                }
                double ms = timeMap.TickToMs(ev.VirtualTick / (double)EventData.VirtualTickSize);
                if (ms < 0.0 || double.IsNaN(ms) || double.IsInfinity(ms)) continue;
                if (ms > maxEventMs) maxEventMs = ms;

                float vol = ev.Volume > 0 ? Math.Min(1f, ev.Volume / 127f) : 1f;
                placements.Add(new SoundPlacement(ms, ev.Instrument.InsNum, vol));
                uniqueSounds.Add(ev.Instrument.InsNum);
            }

            if (placements.Count == 0 || uniqueSounds.Count == 0)
            {
                return null;
            }

            // 2. Extract peak envelopes for referenced sounds directly from FMOD PCM memory.
            var soundPeaks = new Dictionary<uint, float[]>(Math.Min(uniqueSounds.Count, MaxUniqueSoundsToExtract));
            var soundDurations = new Dictionary<uint, double>(Math.Min(uniqueSounds.Count, MaxUniqueSoundsToExtract));
            bool hasLongBackingStem = false;
            double maxEndMs = maxEventMs;
            int extractedCount = 0;

            foreach (uint insNum in uniqueSounds)
            {
                if (extractedCount >= MaxUniqueSoundsToExtract) break;

                float[] peaks;
                double durMs;
                if (!audioPlayer.TryExtractSoundWaveformPeaks(soundContextKey, insNum, rate, out peaks, out durMs) ||
                    peaks == null || peaks.Length == 0)
                {
                    continue;
                }

                extractedCount++;
                soundPeaks[insNum] = peaks;
                soundDurations[insNum] = durMs;
                if (durMs >= BackingStemThresholdMs)
                {
                    hasLongBackingStem = true;
                }
            }

            if (soundPeaks.Count == 0)
            {
                return null;
            }

            for (int i = 0; i < placements.Count; i++)
            {
                double durMs;
                if (soundDurations.TryGetValue(placements[i].InsNum, out durMs))
                {
                    double end = placements[i].StartMs + durMs;
                    if (end > maxEndMs) maxEndMs = end;
                }
            }

            int totalBuckets = Math.Max(1, Math.Min(MaxTimelineBuckets, (int)Math.Ceiling((maxEndMs * rate) / 1000.0) + 1));
            var timeline = new float[totalBuckets];

            // 3. Composite onto the chart timeline using envelope max-mix so transients stay sharp.
            // When full backing stems (MR/BGM >= 8s) exist, give them full weight and gently blend
            // shorter keysounds so melodic/percussive hits still stand out cleanly.
            double msToBucket = rate / 1000.0;
            float globalPeak = 0f;

            for (int i = 0; i < placements.Count; i++)
            {
                SoundPlacement p = placements[i];
                float[] src;
                if (!soundPeaks.TryGetValue(p.InsNum, out src)) continue;

                double durMs = soundDurations[p.InsNum];
                float stemGain = (!hasLongBackingStem || durMs >= 4000.0) ? 1.0f : 0.52f;
                float gain = p.Volume * stemGain;

                int dstStart = (int)Math.Round(p.StartMs * msToBucket);
                if (dstStart < 0 || dstStart >= totalBuckets) continue;

                int copyLen = Math.Min(src.Length, totalBuckets - dstStart);
                for (int k = 0; k < copyLen; k++)
                {
                    float v = src[k] * gain;
                    int dstIdx = dstStart + k;
                    if (v > timeline[dstIdx])
                    {
                        timeline[dstIdx] = v;
                        if (v > globalPeak) globalPeak = v;
                    }
                }
            }

            if (globalPeak <= 1e-4f)
            {
                return null;
            }

            // Gentle normalization so quiet charts remain clearly legible without clipping loud ones.
            float normScale = 1.0f / Math.Max(0.20f, globalPeak);
            for (int i = 0; i < timeline.Length; i++)
            {
                float v = timeline[i] * normScale;
                timeline[i] = v > 1f ? 1f : v;
            }

            return new VerticalWaveformSnapshot(soundContextKey, rate, timeline, timeMap);
        }

        private readonly struct SoundPlacement
        {
            public SoundPlacement(double startMs, uint insNum, float volume)
            {
                StartMs = startMs;
                InsNum = insNum;
                Volume = volume;
            }

            public double StartMs { get; }
            public uint InsNum { get; }
            public float Volume { get; }
        }
    }
}
