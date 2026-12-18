using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using DJMaxEditor.DJMax;

namespace DJMaxEditor.Files.bms
{
    /// <summary>
    /// Lossless keysound-capacity export for charts which exceed classic BMS's 01..ZZ object IDs.
    /// BMSON identifies audio by filename instead of a two-character object ID.
    /// </summary>
    internal static class BmsonChartSerializer
    {
        private const int Resolution = 1440;
        private const int PulsePerVirtualTick = 5;
        // BMSON beat-7k / beat-14k spec: x = 1..7 are keys 1..7 (11..15, 18, 19) and x = 8 is scratch (16).
        private static readonly string[] DefaultChannels =
            { "11", "12", "13", "14", "15", "18", "19", "16" };
        private static readonly string[] SecondPlayerChannels =
            { "21", "22", "23", "24", "25", "28", "29", "26" };

        public static bool ShouldUseForClassicBmsOverflow(PlayerData player)
        {
            return player != null && BmsChartSerializer.CountRequiredKeysounds(player) > 1295;
        }

        public static string Serialize(PlayerData player)
        {
            if (player == null) throw new ArgumentNullException(nameof(player));

            BmsMetadata metadata = player.BmsMetadata ?? new BmsMetadata();
            Dictionary<uint, string> channels = ResolveTrackChannels(player);
            int playableLaneCount = channels.Values.Select(ChannelToLane)
                .Where(x => x > 0).DefaultIfEmpty(0).Max();
            string modeHint = playableLaneCount > 8
                ? "beat-14k"
                : (playableLaneCount <= 5 ? "beat-5k" : "beat-7k");

            var notesByName = new Dictionary<string, List<BmsonNote>>(StringComparer.OrdinalIgnoreCase);
            var orderedNames = new List<string>();
            var tempoEvents = new List<EventData>();
            double tickScale = (player.TickPerMinute > 0 && player.TickPerMinute != 192)
                ? (192.0 / player.TickPerMinute)
                : 1.0;
            long maxPulse = 0;

            foreach (TrackData track in player.Tracks)
            {
                string channel;
                if (!channels.TryGetValue(track.Idx, out channel)) channel = "01";
                int lane = ChannelToLane(channel);

                foreach (EventData ev in track.Events)
                {
                    if (ev == null) continue;
                    long scaledStart = tickScale == 1.0
                        ? Math.Max(0L, ev.VirtualTick)
                        : Math.Max(0L, (long)Math.Round(Math.Max(0L, ev.VirtualTick) * tickScale));
                    long scaledDur = tickScale == 1.0
                        ? Math.Max(0L, ev.VirtualDuration)
                        : Math.Max(0L, (long)Math.Round(Math.Max(0L, ev.VirtualDuration) * tickScale));
                    long pulse = CheckedPulseLong(scaledStart);
                    maxPulse = Math.Max(maxPulse, CheckedPulseLong(scaledStart + scaledDur));
                    if (ev.EventType == EventType.Tempo && ev.Tempo > 0 &&
                        !float.IsNaN(ev.Tempo) && !float.IsInfinity(ev.Tempo))
                    {
                        tempoEvents.Add(ev);
                        continue;
                    }
                    if (ev.EventType != EventType.Note || ev.Instrument == null ||
                        ev.Instrument.InsNum == 0) continue;

                    string name = string.IsNullOrWhiteSpace(ev.Instrument.Name)
                        ? "missing_" + ev.Instrument.InsNum.ToString(CultureInfo.InvariantCulture) + ".wav"
                        : ev.Instrument.Name;
                    List<BmsonNote> notes;
                    if (!notesByName.TryGetValue(name, out notes))
                    {
                        notes = new List<BmsonNote>();
                        notesByName[name] = notes;
                        orderedNames.Add(name);
                    }

                    long length = lane > 0 && ev.VirtualDuration > 6 * EventData.VirtualTickSize
                        ? CheckedPulseLong(scaledDur)
                        : 0;
                    notes.Add(new BmsonNote(lane, pulse, length));
                }
            }

            if (player.Stops != null && player.Stops.Count > 0)
            {
                for (int i = 0; i < player.Stops.Count; i++)
                {
                    ChartStopEvent stop = player.Stops[i];
                    if (stop != null && stop.HasPositiveDuration)
                    {
                        long scaledTick = tickScale == 1.0
                            ? Math.Max(0L, stop.VirtualTick)
                            : Math.Max(0L, (long)Math.Round(Math.Max(0L, stop.VirtualTick) * tickScale));
                        maxPulse = Math.Max(maxPulse, CheckedPulseLong(scaledTick));
                    }
                }
            }

            var sb = new StringBuilder(Math.Max(4096, notesByName.Count * 96));
            sb.Append("{\"version\":\"1.0.0\",\"info\":{");
            AppendProperty(sb, "title", metadata.Title ?? "Untitled");
            sb.Append(',');
            AppendProperty(sb, "artist", metadata.Artist ?? "");
            sb.Append(',');
            AppendProperty(sb, "genre", metadata.Genre ?? "");
            sb.Append(",\"mode_hint\":\"").Append(modeHint).Append('"');
            sb.Append(",\"chart_name\":\"\"");
            sb.Append(",\"level\":").Append(Math.Max(0, metadata.PlayLevel));
            double initBpm = (player.Tempo > 0f && !float.IsNaN(player.Tempo) && !float.IsInfinity(player.Tempo))
                ? player.Tempo : 120.0;
            sb.Append(",\"init_bpm\":").Append(Number(initBpm));
            sb.Append(",\"judge_rank\":").Append(Number(metadata.Rank));
            sb.Append(",\"total\":").Append(Number(metadata.Total));
            sb.Append(",\"resolution\":").Append(Resolution);
            sb.Append("},\"lines\":[");

            long defaultMeasureLength = Resolution * 4L;
            long cursorY = 0;
            int measureIdx = 0;
            int maxRatioMeasure = metadata.MeasureLengthRatios != null && metadata.MeasureLengthRatios.Count > 0
                ? metadata.MeasureLengthRatios.Keys.Max()
                : 0;
            while (measureIdx <= 1 || cursorY <= maxPulse || measureIdx <= maxRatioMeasure)
            {
                if (measureIdx > 0) sb.Append(',');
                sb.Append("{\"y\":").Append(cursorY).Append(",\"k\":0}");
                double ratio = 1.0;
                if (metadata.MeasureLengthRatios != null &&
                    metadata.MeasureLengthRatios.TryGetValue(measureIdx, out double customRatio) &&
                    !double.IsNaN(customRatio) && !double.IsInfinity(customRatio) && customRatio > 0.0)
                {
                    ratio = customRatio;
                }
                long step = Math.Max(1L, (long)Math.Round(defaultMeasureLength * ratio, MidpointRounding.AwayFromZero));
                cursorY += step;
                measureIdx++;
                if (measureIdx > 100000) break;
            }

            sb.Append("],\"bpm_events\":[");
            EventData[] orderedTempo = tempoEvents.OrderBy(x => x.VirtualTick).ToArray();
            for (int i = 0; i < orderedTempo.Length; i++)
            {
                if (i > 0) sb.Append(',');
                long scaledTick = tickScale == 1.0
                    ? Math.Max(0L, orderedTempo[i].VirtualTick)
                    : Math.Max(0L, (long)Math.Round(Math.Max(0L, orderedTempo[i].VirtualTick) * tickScale));
                sb.Append("{\"y\":").Append(CheckedPulseLong(scaledTick))
                    .Append(",\"bpm\":").Append(Number(orderedTempo[i].Tempo)).Append('}');
            }

            sb.Append("],\"stop_events\":[");
            if (player.Stops != null && player.Stops.Count > 0)
            {
                var timeMap = DJMaxEditor.Modes.TempoTimeMap.Build(player);
                // 1 BMS stop unit = 1/192 measure = 4 * Resolution / 192 = 30 pulses at Resolution=1440.
                const double pulsesPerBmsStopUnit = (Resolution * 4.0) / 192.0;
                int emittedStops = 0;
                foreach (ChartStopEvent stop in player.Stops
                    .Where(s => s != null && s.HasPositiveDuration)
                    .OrderBy(s => s.VirtualTick))
                {
                    double bpmAtStop = timeMap.BpmAtTick(stop.Tick);
                    double bmsUnits = stop.ResolveBmsStopUnits(bpmAtStop);
                    long stopDurationPulses = (long)Math.Round(bmsUnits * pulsesPerBmsStopUnit, MidpointRounding.AwayFromZero);
                    if (stopDurationPulses <= 0) continue;

                    long scaledTick = tickScale == 1.0
                        ? Math.Max(0L, stop.VirtualTick)
                        : Math.Max(0L, (long)Math.Round(Math.Max(0L, stop.VirtualTick) * tickScale));
                    if (emittedStops > 0) sb.Append(',');
                    sb.Append("{\"y\":").Append(CheckedPulseLong(scaledTick))
                        .Append(",\"duration\":").Append(stopDurationPulses).Append('}');
                    emittedStops++;
                }
            }
            sb.Append("],\"sound_channels\":[");
            for (int i = 0; i < orderedNames.Count; i++)
            {
                if (i > 0) sb.Append(',');
                string name = orderedNames[i];
                sb.Append('{');
                AppendProperty(sb, "name", name);
                sb.Append(",\"notes\":[");
                BmsonNote[] notes = notesByName[name].OrderBy(x => x.Y).ThenBy(x => x.X).ToArray();
                for (int j = 0; j < notes.Length; j++)
                {
                    if (j > 0) sb.Append(',');
                    BmsonNote note = notes[j];
                    sb.Append("{\"x\":").Append(note.X)
                        .Append(",\"y\":").Append(note.Y)
                        .Append(",\"l\":").Append(note.Length)
                        .Append(",\"c\":false}");
                }
                sb.Append("]}");
            }
            sb.Append("],\"bga\":{\"bga_header\":[],\"bga_events\":[],\"layer_events\":[],\"poor_events\":[]}}");
            return sb.ToString();
        }

        private static Dictionary<uint, string> ResolveTrackChannels(PlayerData player)
        {
            Dictionary<uint, string> inferred =
                BmsChartSerializer.InferRespectTrackChannels(player) ??
                BmsChartSerializer.InferEzffTrackChannels(player);
            if (inferred != null) return inferred;

            var result = new Dictionary<uint, string>();
            int next = 0;
            foreach (TrackData track in player.Tracks)
            {
                string channel;
                if (player.BmsMetadata != null &&
                    player.BmsMetadata.TrackChannels.TryGetValue(track.Idx, out channel))
                    result[track.Idx] = channel;
                else
                    result[track.Idx] = next < DefaultChannels.Length ? DefaultChannels[next++] : "01";
            }
            return result;
        }

        private static int ChannelToLane(string channel)
        {
            if (string.IsNullOrWhiteSpace(channel)) return 0;
            string normalized = channel.Trim().ToUpperInvariant();
            if (normalized.Length != 2) return 0;
            if (normalized[0] == '5') normalized = "1" + normalized.Substring(1);
            if (normalized[0] == '6') normalized = "2" + normalized.Substring(1);
            if (normalized[0] == '1')
            {
                for (int i = 0; i < DefaultChannels.Length; i++)
                    if (DefaultChannels[i] == normalized) return i + 1;
            }
            else if (normalized[0] == '2')
            {
                for (int i = 0; i < SecondPlayerChannels.Length; i++)
                    if (SecondPlayerChannels[i] == normalized) return 9 + i;
            }
            return 0;
        }

        private static long CheckedPulseLong(long virtualTick)
        {
            return checked(Math.Max(0L, virtualTick) * PulsePerVirtualTick);
        }

        private static string Number(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                value = 0;
            }
            return value.ToString("0.################", CultureInfo.InvariantCulture);
        }

        private static void AppendProperty(StringBuilder sb, string name, string value)
        {
            sb.Append('"').Append(name).Append("\":\"").Append(JsonEscape(value)).Append('"');
        }

        private static string JsonEscape(string value)
        {
            var sb = new StringBuilder(value == null ? 0 : value.Length + 8);
            foreach (char c in value ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private sealed class BmsonNote
        {
            public BmsonNote(int x, long y, long length)
            {
                X = x;
                Y = y;
                Length = length;
            }

            public int X { get; }
            public long Y { get; }
            public long Length { get; }
        }
    }
}
