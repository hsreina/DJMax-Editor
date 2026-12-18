using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DJMaxEditor.DJMax;
using DJMaxEditor.Files.FormatDetection;
using DJMaxEditor.Modes;

namespace DJMaxEditor.Files.Ez2On
{
    /// <summary>
    /// Bounds-checked reader and writer for plaintext EZ2ON REBOOT: R / EZ2DJ native
    /// <c>.ez</c> (EZFF v0.7/v0.8) charts and companion <c>.ezi</c> keysound tables.
    /// Performs no decryption and no network I/O.
    /// </summary>
    public static class EzffChartSerializer
    {
        public const int HeaderSize = 150; // 4 ("EZFF") + 2 (ver) + 128 (title) + 8 (res/bpm/tcnt) + 8 (reserved) = 0x96
        public const int TrackHeaderSize = 78; // 4 ("EZTR") + 70 (name) + 4 (byteLen)
        public const int EventStride = 13; // tick(i32) + typeId(u8) + payload(8)
        public const int MaxTracks = 64;
        private const int MaxEventsPerTrack = 1000000;

        private const byte EzTypeNote = 1;
        private const byte EzTypeVolume = 2;
        private const byte EzTypeTempo = 3;
        private const byte EzTypeBeat = 4;
        private const byte EzTypeStopTime = 7;

        public static PlayerData Parse(byte[] ezData, string eziText = null, string fallbackTitle = null)
        {
            if (ezData == null || ezData.Length < HeaderSize)
            {
                throw new ChartLoadException(ChartLoadError.MalformedHeader,
                    "EZFF file is truncated before the 150-byte header.", 0);
            }

            if (ezData[0] != (byte)'E' || ezData[1] != (byte)'Z' ||
                ezData[2] != (byte)'F' || ezData[3] != (byte)'F')
            {
                throw new ChartLoadException(ChartLoadError.MalformedHeader,
                    "Missing EZFF magic header.", 0);
            }

            byte major = ezData[4];
            byte minor = ezData[5];
            if (major != 0 || (minor != 7 && minor != 8))
            {
                throw new ChartLoadException(ChartLoadError.UnsupportedFormat,
                    $"Unsupported EZFF version {major}.{minor} (expected 0.7 or 0.8).", 4);
            }

            string title = ReadNullTerminatedUtf8(ezData, 6, 128);
            if (string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(fallbackTitle))
            {
                title = fallbackTitle;
            }

            ushort resolution = BitConverter.ToUInt16(ezData, 0x86);
            float bpm = BitConverter.ToSingle(ezData, 0x88);
            ushort trackCount = BitConverter.ToUInt16(ezData, 0x8C);

            if (trackCount == 0 || trackCount > MaxTracks)
            {
                throw new ChartLoadException(ChartLoadError.InvalidCount,
                    $"EZFF track count {trackCount} is outside the valid 1..{MaxTracks} range.", 0x8C);
            }

            ushort effectiveRes = resolution > 0 ? resolution : (ushort)192;
            double tickScale = effectiveRes == 192 ? 1.0 : (192.0 / effectiveRes);
            float safeBpm = (float.IsNaN(bpm) || float.IsInfinity(bpm) || bpm <= 0f) ? 120f : bpm;

            var metadata = new EzffMetadata
            {
                Title = title ?? string.Empty,
                MajorVersion = major,
                MinorVersion = minor,
                OriginalResolution = effectiveRes,
                OriginalTrackCount = trackCount
            };

            var player = new PlayerData
            {
                Encrypted = false,
                IsReadOnly = false,
                Version = minor,
                TickPerMinute = 192,
                Tempo = safeBpm,
                SourceFormat = ChartFormat.Ez2OnEzff,
                EzffMetadata = metadata
            };

            // Parse companion .ezi keysound table (if available) and map raw ksId -> InstrumentData.
            var eziEntries = ParseEzi(eziText, metadata);
            var usedInsNums = new HashSet<ushort>();
            InstrumentData noneInstrument;
            var instrumentsByRawKsId = RegisterEziInstruments(player, metadata, eziEntries, usedInsNums, out noneInstrument);

            Func<ushort, InstrumentData> resolveInstrument = rawKsId =>
            {
                InstrumentData existing;
                if (instrumentsByRawKsId.TryGetValue(rawKsId, out existing))
                {
                    return existing;
                }
                if (rawKsId == 0 || rawKsId == ushort.MaxValue)
                {
                    return noneInstrument;
                }

                ushort assigned = usedInsNums.Contains(rawKsId) ? AllocateFreeInsNum(usedInsNums) : rawKsId;
                usedInsNums.Add(assigned);
                var placeholder = new InstrumentData
                {
                    InsNum = assigned,
                    Name = "ks_" + rawKsId.ToString(CultureInfo.InvariantCulture) + ".wav"
                };
                player.Instruments.Add(placeholder);
                instrumentsByRawKsId[rawKsId] = placeholder;
                return placeholder;
            };

            int pos = HeaderSize;
            int maxObservedTick = 0;
            int highestPlayerTrack = -1;

            for (int ti = 0; ti < trackCount; ti++)
            {
                if (pos + TrackHeaderSize > ezData.Length)
                {
                    throw new ChartLoadException(ChartLoadError.TruncatedTrack,
                        $"EZFF track {ti} header is truncated at offset 0x{pos:X}.", pos);
                }

                if (ezData[pos] != (byte)'E' || ezData[pos + 1] != (byte)'Z' ||
                    ezData[pos + 2] != (byte)'T' || ezData[pos + 3] != (byte)'R')
                {
                    throw new ChartLoadException(ChartLoadError.MalformedHeader,
                        $"Missing EZTR magic for track {ti} at offset 0x{pos:X}.", pos);
                }

                string trackName = ReadNullTerminatedUtf8(ezData, pos + 4, 0x46);
                if (string.IsNullOrWhiteSpace(trackName))
                {
                    trackName = "Track_" + ti.ToString("00", CultureInfo.InvariantCulture);
                }

                int byteLen = BitConverter.ToInt32(ezData, pos + 0x4A);
                pos += TrackHeaderSize;

                if (byteLen < 0 || (byteLen % EventStride) != 0)
                {
                    throw new ChartLoadException(ChartLoadError.MalformedHeader,
                        $"Track {ti} has invalid event byte length {byteLen}.", pos - 4);
                }

                int eventCount = byteLen / EventStride;
                if (eventCount > MaxEventsPerTrack || (long)pos + byteLen > ezData.Length)
                {
                    throw new ChartLoadException(ChartLoadError.TruncatedTrack,
                        $"Track {ti} declares {eventCount} events ({byteLen} bytes) exceeding file size.", pos - 4);
                }

                var track = new TrackData((uint)ti) { TrackName = trackName };
                var trackEvents = new List<EventData>(eventCount);

                for (int ei = 0; ei < eventCount; ei++)
                {
                    int rawTick = BitConverter.ToInt32(ezData, pos);
                    byte typeId = ezData[pos + 4];
                    int p0 = pos + 5;
                    pos += EventStride;

                    int safeRawTick = Math.Max(0, rawTick);
                    int scaledTick;
                    if (effectiveRes == 192)
                    {
                        scaledTick = safeRawTick > PlayerData.MaxSafeTick ? PlayerData.MaxSafeTick : safeRawTick;
                    }
                    else
                    {
                        double scaled = Math.Round(safeRawTick * tickScale);
                        scaledTick = (double.IsNaN(scaled) || double.IsInfinity(scaled) || scaled >= PlayerData.MaxSafeTick)
                            ? PlayerData.MaxSafeTick
                            : Math.Max(0, (int)scaled);
                    }
                    int vtick = scaledTick * EventData.VirtualTickSize;

                    switch (typeId)
                    {
                        case EzTypeNote:
                        {
                            ushort ksId = BitConverter.ToUInt16(ezData, p0);
                            byte vol = ezData[p0 + 2];
                            byte pan = ezData[p0 + 3];
                            byte attr = ezData[p0 + 4];
                            ushort rawDur = BitConverter.ToUInt16(ezData, p0 + 5);

                            int scaledDur = effectiveRes == 192
                                ? rawDur
                                : (int)Math.Round(rawDur * tickScale);
                            if (scaledDur < 0) scaledDur = 0;
                            ushort durNative = (ushort)Math.Min(ushort.MaxValue / EventData.VirtualTickSize, scaledDur);
                            if (durNative == 0) durNative = 6;

                            var ev = new EventData
                            {
                                EventType = EventType.Note,
                                TrackId = (uint)ti,
                                VirtualTick = vtick,
                                Instrument = resolveInstrument(ksId),
                                Volume = vol,
                                Pan = pan,
                                Vel = vol,
                                Attribute = attr,
                                Duration = durNative
                            };
                            trackEvents.Add(ev);

                            int endTick = scaledTick + (durNative > 6 ? durNative : 0);
                            if (endTick > maxObservedTick) maxObservedTick = endTick;
                            if (ti >= 3 && ti <= 21 && ti > highestPlayerTrack)
                            {
                                highestPlayerTrack = ti;
                            }
                            break;
                        }

                        case EzTypeTempo:
                        {
                            float tempoVal = BitConverter.ToSingle(ezData, p0);
                            if (!float.IsNaN(tempoVal) && !float.IsInfinity(tempoVal) && tempoVal > 0f)
                            {
                                trackEvents.Add(new EventData
                                {
                                    EventType = EventType.Tempo,
                                    TrackId = (uint)ti,
                                    VirtualTick = vtick,
                                    Tempo = tempoVal
                                });
                                if (scaledTick > maxObservedTick) maxObservedTick = scaledTick;
                            }
                            break;
                        }

                        case EzTypeVolume:
                        {
                            byte volVal = ezData[p0];
                            trackEvents.Add(new EventData
                            {
                                EventType = EventType.Volume,
                                TrackId = (uint)ti,
                                VirtualTick = vtick,
                                Volume = volVal
                            });
                            break;
                        }

                        case EzTypeBeat:
                        {
                            byte beatVal = ezData[p0];
                            trackEvents.Add(new EventData
                            {
                                EventType = EventType.Beat,
                                TrackId = (uint)ti,
                                VirtualTick = vtick,
                                Beat = beatVal
                            });
                            break;
                        }

                        case EzTypeStopTime:
                        {
                            float stopSec = BitConverter.ToSingle(ezData, p0);
                            if (!float.IsNaN(stopSec) && !float.IsInfinity(stopSec) && stopSec > 0f)
                            {
                                player.Stops.Add(new ChartStopEvent(vtick, 0.0, stopSec));
                                if (scaledTick > maxObservedTick) maxObservedTick = scaledTick;
                            }
                            break;
                        }
                    }
                }

                player.Tracks.AddTrack(track);
                if (trackEvents.Count > 0)
                {
                    track.AddEvents(trackEvents);
                }
            }

            int highestLane = highestPlayerTrack >= 3 ? (highestPlayerTrack - 3 + 1) : 4;
            if (highestLane <= 4) metadata.DetectedKeyCount = 4;
            else if (highestLane == 5) metadata.DetectedKeyCount = 5;
            else if (highestLane == 6) metadata.DetectedKeyCount = 6;
            else metadata.DetectedKeyCount = 8;

            player.HeaderEndTick = (uint)Math.Max(0, maxObservedTick);
            if (player.Tracks.Count == 0)
            {
                player.Tracks.AddTrack(new TrackData(0) { TrackName = "Track_00" });
            }

            return player;
        }

        public static byte[] Serialize(PlayerData player, out string eziText, string titleOverride = null)
        {
            if (player == null) throw new ArgumentNullException(nameof(player));

            var meta = player.EzffMetadata;
            string title = !string.IsNullOrWhiteSpace(titleOverride)
                ? titleOverride
                : (meta != null && !string.IsNullOrWhiteSpace(meta.Title) ? meta.Title : "EZ2ON");
            float bpm = (player.Tempo > 0f && !float.IsNaN(player.Tempo) && !float.IsInfinity(player.Tempo))
                ? player.Tempo
                : 120f;

            uint maxTrackIdx = 0;
            int droppedTracks = 0;
            foreach (TrackData tr in player.Tracks)
            {
                if (tr != null)
                {
                    if (tr.Idx > maxTrackIdx) maxTrackIdx = tr.Idx;
                    if (tr.Idx >= MaxTracks) droppedTracks++;
                }
            }
            if (droppedTracks > 0)
            {
                Logs.Write("Warning: EZFF supports at most {0} tracks; {1} track(s) with index >= {0} will be omitted.", MaxTracks, droppedTracks);
            }
            int requestedTracks = meta != null && meta.OriginalTrackCount > 0 ? meta.OriginalTrackCount : 64;
            int clampedMaxIdx = maxTrackIdx >= MaxTracks ? MaxTracks - 1 : (int)maxTrackIdx;
            ushort trackCount = (ushort)Math.Max(1, Math.Min(MaxTracks, Math.Max(clampedMaxIdx + 1, requestedTracks)));

            ushort? zeroMapped = meta != null ? meta.ZeroKeysoundMappedInsNum : null;

            // Build .ezi keysound map (editor InsNum -> EZFF ksId).
            var insToKsId = new Dictionary<ushort, ushort>();
            var usedKsIds = new HashSet<ushort>();
            var eziRows = new SortedDictionary<int, KeyValuePair<int, string>>();
            foreach (InstrumentData inst in player.Instruments)
            {
                if (inst == null || inst.InsNum == 0) continue;
                ushort rawId = (zeroMapped.HasValue && inst.InsNum == zeroMapped.Value)
                    ? (ushort)0
                    : inst.InsNum;
                insToKsId[inst.InsNum] = rawId;
                usedKsIds.Add(rawId);
                int flags = 0;
                if (meta != null && meta.KeysoundFlags.TryGetValue(rawId, out int savedFlags))
                {
                    flags = savedFlags;
                }
                string name = string.IsNullOrWhiteSpace(inst.Name)
                    ? ("ks_" + rawId.ToString(CultureInfo.InvariantCulture) + ".wav")
                    : inst.Name;
                eziRows[rawId] = new KeyValuePair<int, string>(flags, name);
            }
            // When .ezi claims ksId == 0 (e.g., "0 0 MR.wav"), silent/none notes must NOT
            // serialize with ksId == 0 or they will trigger MR.wav on reload.
            ushort silentKsId = 0;
            if (usedKsIds.Contains(0))
            {
                for (int candidate = ushort.MaxValue; candidate >= 1; candidate--)
                {
                    if (!usedKsIds.Contains((ushort)candidate))
                    {
                        silentKsId = (ushort)candidate;
                        break;
                    }
                }
            }

            var eziSb = new StringBuilder();
            foreach (var row in eziRows)
            {
                eziSb.Append(row.Key.ToString(CultureInfo.InvariantCulture))
                    .Append(' ')
                    .Append(row.Value.Key.ToString(CultureInfo.InvariantCulture))
                    .Append(' ')
                    .Append(row.Value.Value)
                    .Append("\r\n");
            }
            eziText = eziSb.ToString();

            var tracksByIdx = new Dictionary<int, TrackData>();
            foreach (TrackData tr in player.Tracks)
            {
                if (tr != null && tr.Idx < trackCount && !tracksByIdx.ContainsKey((int)tr.Idx))
                {
                    tracksByIdx[(int)tr.Idx] = tr;
                }
            }

            TempoTimeMap timeMap = player.Stops != null && player.Stops.Count > 0
                ? TempoTimeMap.Build(player)
                : null;

            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                // Header (150 bytes)
                bw.Write((byte)'E');
                bw.Write((byte)'Z');
                bw.Write((byte)'F');
                bw.Write((byte)'F');
                bw.Write((byte)0);
                bw.Write((byte)8);

                bw.Write(EncodeFixedUtf8(title, 128));

                bw.Write((ushort)192);
                bw.Write(bpm);
                bw.Write(trackCount);
                bw.Write(new byte[8]);

                for (int ti = 0; ti < trackCount; ti++)
                {
                    TrackData tr;
                    tracksByIdx.TryGetValue(ti, out tr);
                    string tname = (tr != null && !string.IsNullOrWhiteSpace(tr.TrackName))
                        ? tr.TrackName
                        : "Track_" + ti.ToString("00", CultureInfo.InvariantCulture);

                    var serializedEvents = new List<Tuple<int, byte, byte[]>>();
                    if (tr != null && tr.Events != null)
                    {
                        foreach (EventData ev in tr.Events)
                        {
                            if (ev == null) continue;
                            int tick = Math.Max(0, ev.Tick);
                            byte[] payload = new byte[8];
                            switch (ev.EventType)
                            {
                                case EventType.Note:
                                {
                                    ushort ksId = silentKsId;
                                    if (ev.Instrument != null && insToKsId.TryGetValue(ev.Instrument.InsNum, out ushort mapped))
                                    {
                                        ksId = mapped;
                                    }
                                    ushort dur = ev.Duration > 0 ? ev.Duration : (ushort)6;
                                    Buffer.BlockCopy(BitConverter.GetBytes(ksId), 0, payload, 0, 2);
                                    payload[2] = ev.Volume;
                                    payload[3] = ev.Pan;
                                    payload[4] = ev.Attribute;
                                    Buffer.BlockCopy(BitConverter.GetBytes(dur), 0, payload, 5, 2);
                                    payload[7] = 0;
                                    serializedEvents.Add(Tuple.Create(tick, EzTypeNote, payload));
                                    break;
                                }
                                case EventType.Tempo:
                                    if (ev.Tempo > 0f && !float.IsNaN(ev.Tempo) && !float.IsInfinity(ev.Tempo))
                                    {
                                        Buffer.BlockCopy(BitConverter.GetBytes(ev.Tempo), 0, payload, 0, 4);
                                        serializedEvents.Add(Tuple.Create(tick, EzTypeTempo, payload));
                                    }
                                    break;
                                case EventType.Volume:
                                    payload[0] = ev.Volume;
                                    serializedEvents.Add(Tuple.Create(tick, EzTypeVolume, payload));
                                    break;
                                case EventType.Beat:
                                    payload[0] = (byte)Math.Min(255, (int)ev.Beat);
                                    serializedEvents.Add(Tuple.Create(tick, EzTypeBeat, payload));
                                    break;
                            }
                        }
                    }

                    // Emit chart stops onto Track 0 as EZFF StopTime (type 7, float seconds).
                    if (ti == 0 && player.Stops != null && player.Stops.Count > 0)
                    {
                        foreach (ChartStopEvent stop in player.Stops)
                        {
                            if (stop == null || !stop.HasPositiveDuration) continue;
                            double bpmAtStop = timeMap != null ? timeMap.BpmAtTick(stop.Tick) : bpm;
                            float sec = (float)(stop.ResolveDurationMs(bpmAtStop) / 1000.0);
                            if (sec <= 0f || float.IsNaN(sec) || float.IsInfinity(sec)) continue;
                            byte[] payload = new byte[8];
                            Buffer.BlockCopy(BitConverter.GetBytes(sec), 0, payload, 0, 4);
                            serializedEvents.Add(Tuple.Create(Math.Max(0, stop.Tick), EzTypeStopTime, payload));
                        }
                    }

                    serializedEvents.Sort((a, b) => a.Item1.CompareTo(b.Item1));

                    bw.Write((byte)'E');
                    bw.Write((byte)'Z');
                    bw.Write((byte)'T');
                    bw.Write((byte)'R');

                    bw.Write(EncodeFixedUtf8(tname, 0x46));

                    bw.Write(serializedEvents.Count * EventStride);
                    for (int i = 0; i < serializedEvents.Count; i++)
                    {
                        var item = serializedEvents[i];
                        bw.Write(item.Item1);
                        bw.Write(item.Item2);
                        bw.Write(item.Item3);
                    }
                }

                bw.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Opens a standalone <c>.ezi</c> keysound table when no companion <c>.ez</c> chart sits
        /// next to it, exposing all keysounds in the Sounds panel (read-only so Ctrl+S cannot
        /// overwrite the text <c>.ezi</c> with binary EZFF data).
        /// </summary>
        public static PlayerData ParseStandaloneEzi(string eziText, string fallbackTitle = null)
        {
            var metadata = new EzffMetadata
            {
                Title = fallbackTitle ?? string.Empty,
                MajorVersion = 0,
                MinorVersion = 8,
                OriginalResolution = 192,
                OriginalTrackCount = 1
            };

            var eziEntries = ParseEzi(eziText, metadata);
            if (eziEntries.Count == 0)
            {
                throw new ChartLoadException(ChartLoadError.MalformedHeader,
                    "EZ2ON .ezi keysound table contains no valid entries.", 0);
            }

            var player = new PlayerData
            {
                Encrypted = false,
                IsReadOnly = true,
                Version = 8,
                TickPerMinute = 192,
                Tempo = 120f,
                SourceFormat = ChartFormat.Ez2OnEzff,
                EzffMetadata = metadata
            };

            var usedInsNums = new HashSet<ushort>();
            RegisterEziInstruments(player, metadata, eziEntries, usedInsNums, out _);
            player.Tracks.AddTrack(new TrackData(0) { TrackName = "EZI Keysound Table" });
            return player;
        }

        private static Dictionary<int, InstrumentData> RegisterEziInstruments(
            PlayerData player,
            EzffMetadata metadata,
            Dictionary<int, string> eziEntries,
            HashSet<ushort> usedInsNums,
            out InstrumentData noneInstrument)
        {
            var instrumentsByRawKsId = new Dictionary<int, InstrumentData>(eziEntries.Count + 8);
            noneInstrument = new InstrumentData { InsNum = 0, Name = "none" };
            player.Instruments.Add(noneInstrument);
            usedInsNums.Add(0);

            // First register all non-zero .ezi keysounds with their native IDs.
            foreach (var kv in eziEntries.OrderBy(p => p.Key))
            {
                if (kv.Key <= 0 || kv.Key > ushort.MaxValue) continue;
                ushort insNum = (ushort)kv.Key;
                var inst = new InstrumentData { InsNum = insNum, Name = kv.Value };
                player.Instruments.Add(inst);
                instrumentsByRawKsId[kv.Key] = inst;
                usedInsNums.Add(insNum);
            }

            // If .ezi defines ksId == 0 (e.g. "0 0 MR.wav"), remap it to the lowest free non-zero InsNum
            // because InsNum == 0 is reserved for "none" in the editor's audio engine.
            if (eziEntries.TryGetValue(0, out string zeroSampleName))
            {
                ushort mapped = AllocateFreeInsNum(usedInsNums);
                metadata.ZeroKeysoundMappedInsNum = mapped;
                var inst = new InstrumentData { InsNum = mapped, Name = zeroSampleName };
                player.Instruments.Insert(1, inst);
                instrumentsByRawKsId[0] = inst;
                usedInsNums.Add(mapped);
            }

            return instrumentsByRawKsId;
        }

        public static Dictionary<int, string> ParseEzi(string eziText, EzffMetadata metadata = null)
        {
            var result = new Dictionary<int, string>();
            if (string.IsNullOrWhiteSpace(eziText))
            {
                return result;
            }

            string[] lines = eziText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;

                int sp1 = IndexOfWhitespace(line, 0);
                if (sp1 <= 0) continue;
                int start2 = SkipWhitespace(line, sp1);
                if (start2 >= line.Length) continue;
                int sp2 = IndexOfWhitespace(line, start2);
                if (sp2 <= start2) continue;
                int start3 = SkipWhitespace(line, sp2);
                if (start3 >= line.Length) continue;

                int id;
                if (!int.TryParse(line.Substring(0, sp1), NumberStyles.Integer, CultureInfo.InvariantCulture, out id) ||
                    id < 0 || id > ushort.MaxValue)
                {
                    continue;
                }

                int flags;
                int.TryParse(line.Substring(start2, sp2 - start2), NumberStyles.Integer, CultureInfo.InvariantCulture, out flags);
                string fileName = line.Substring(start3).Trim();
                if (fileName.Length == 0) continue;

                result[id] = fileName;
                if (metadata != null)
                {
                    metadata.KeysoundFlags[id] = flags;
                }
            }

            return result;
        }

        private static ushort AllocateFreeInsNum(HashSet<ushort> used)
        {
            for (int i = 1; i <= ushort.MaxValue; i++)
            {
                ushort candidate = (ushort)i;
                if (!used.Contains(candidate))
                {
                    return candidate;
                }
            }
            return ushort.MaxValue;
        }

        private static byte[] EncodeFixedUtf8(string value, int fieldBytes)
        {
            byte[] buf = new byte[fieldBytes];
            if (string.IsNullOrEmpty(value) || fieldBytes <= 1)
            {
                return buf;
            }
            int maxContentBytes = fieldBytes - 1;
            int byteOffset = 0;
            char[] chars = value.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                int charLen = char.IsHighSurrogate(chars[i]) && i + 1 < chars.Length && char.IsLowSurrogate(chars[i + 1]) ? 2 : 1;
                int encodedLen = Encoding.UTF8.GetByteCount(chars, i, charLen);
                if (byteOffset + encodedLen > maxContentBytes)
                {
                    break;
                }
                byteOffset += Encoding.UTF8.GetBytes(chars, i, charLen, buf, byteOffset);
                if (charLen == 2) i++;
            }
            return buf;
        }

        private static string ReadNullTerminatedUtf8(byte[] data, int offset, int maxLen)
        {
            int len = 0;
            while (len < maxLen && offset + len < data.Length && data[offset + len] != 0)
            {
                len++;
            }
            return len == 0 ? string.Empty : Encoding.UTF8.GetString(data, offset, len).Trim();
        }

        private static int IndexOfWhitespace(string s, int start)
        {
            for (int i = start; i < s.Length; i++)
            {
                if (char.IsWhiteSpace(s[i])) return i;
            }
            return -1;
        }

        private static int SkipWhitespace(string s, int start)
        {
            int i = start;
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            return i;
        }
    }
}
