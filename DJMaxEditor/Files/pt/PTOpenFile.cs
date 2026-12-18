using System;
using System.Collections.Generic;
using System.IO;
using DJMaxEditor.Files;
using DJMaxEditor.DJMax;
using DJMaxEditor.Files.pt;
using System.Windows.Forms;

namespace DJMaxEditor
{
    internal class PTOpenFile : PTFile, IOpenFile
    {
        private const int PtffHeaderSize = 0x18;
        private const int MaxInstrumentCount = ushort.MaxValue;
        private const int MaxTrackCount = 1024;

        private bool m_encrypted;

        public string WorkingDir { get; private set; }

        public string Filename { get; private set; }

        /// <summary>
        /// When set, the chart is parsed from these in-memory bytes instead of reading <c>filename</c>
        /// from disk. Used to feed the parser an offline-decrypted buffer (from <see cref="PtCodec"/>)
        /// while still resolving keysounds relative to the original file path. Consumed and cleared by
        /// a single <see cref="Open"/> call.
        /// </summary>
        public byte[] SourceOverride { get; set; }

        /// <summary>True when <see cref="SourceOverride"/> came from decrypting an encrypted on-disk chart.</summary>
        public bool FromEncryptedSource { get; set; }

        public PTOpenFile(bool encrypted = true)
        {
            m_encrypted = encrypted;
        }

        public bool Open(string filename, out PlayerData playerData)
        {
            // Decrypted PTFF only. A generic parse failure here NEVER triggers decryption or a network
            // call: encrypted files are identified up front by ChartFormatDetector, decrypted offline via
            // PtCodec, and only the decrypted bytes reach this parser.
            byte[] overrideBytes = SourceOverride;
            bool fromEncrypted = FromEncryptedSource;
            SourceOverride = null;
            FromEncryptedSource = false;

            return OpenFromBytes(filename, overrideBytes, fromEncrypted, out playerData);
        }

        public bool OpenFromBytes(string filename, byte[] sourceBytes, bool fromEncryptedSource, out PlayerData playerData)
        {
            playerData = new PlayerData();

            if (string.IsNullOrEmpty(filename))
            {
                return false;
            }

            try
            {
                FileInfo fi = new FileInfo(filename);
                WorkingDir = fi.DirectoryName;
                Filename = fi.Name;
            }
            catch (Exception)
            {
                Logs.Write("Failed to get working folder");
                return false;
            }

            byte[] buff;
            try
            {
                buff = sourceBytes ?? SafeChartPath.ReadFileBytesBounded(filename);
            }
            catch (Exception ex)
            {
                Logs.Write("Failed to read PTFF file ({0}): {1}", Filename, ex.Message);
                return false;
            }
            if (buff == null || buff.Length < PtffHeaderSize)
            {
                Logs.Write("PTFF file is missing or truncated header");
                return false;
            }

            using (ByteArrayStream stream = new ByteArrayStream(buff))
            {
                string sign = stream.ReadString(4);
                if (sign != "PTFF")
                {
                    return false;
                }

                byte version = stream.ReadByte();
                byte un = stream.ReadByte();
                UInt16 tickPerMinute = stream.ReadUShort();
                float tempo2 = stream.ReadFloat();
                UInt16 tracksCount = stream.ReadUShort();
                UInt32 headerEndTick = stream.ReadUInt();
                float trackDuration = stream.ReadFloat();

                Logs.Write("tmp : {0}", tickPerMinute);
                Logs.Write("tempo2 : {0}", tempo2);
                Logs.Write("tracksCount : {0}", tracksCount);
                Logs.Write("headerEndTick : {0}", headerEndTick);
                Logs.Write("trackDuration : {0}", trackDuration);

                playerData.Version = version;
                playerData.TrackDuration = (!float.IsNaN(trackDuration) && !float.IsInfinity(trackDuration) && trackDuration >= 0f)
                    ? trackDuration
                    : 0f;
                playerData.TickPerMinute = tickPerMinute;
                playerData.Tempo = (!float.IsNaN(tempo2) && !float.IsInfinity(tempo2) && tempo2 > 0f)
                    ? tempo2
                    : 120f;

                stream.Seek(0x16);
                ushort insCnt = stream.ReadUShort();
                if (insCnt > MaxInstrumentCount)
                {
                    Logs.Write("sound count over {0}: {1}", MaxInstrumentCount, insCnt);
                    return false;
                }

                int instrumentEntrySize = version == 1 ? 0x44 : 0x42;
                stream.Seek(0x18);
                if ((long)insCnt * instrumentEntrySize > stream.Available)
                {
                    Logs.Write("PTFF instrument table truncated ({0} instruments, {1} bytes left)", insCnt, stream.Available);
                    return false;
                }

                playerData.Clear();
                // After Clear: keep the PT header end / audio length. Assign here so the authored
                // end cannot be lost relative to refill.
                playerData.HeaderEndTick = headerEndTick;

                var instrumentsById = new Dictionary<ushort, InstrumentData>(insCnt + 1);
                var noneInstrument = new InstrumentData
                {
                    InsNum = 0,
                    Name = "none"
                };
                playerData.Instruments.Add(noneInstrument);
                instrumentsById[0] = noneInstrument;

                // read ogg instruments list
                for (int i = 0; i < insCnt; i++)
                {
                    ushort insNo;
                    UInt16 unknown1;
                    UInt16 unknown2 = 0;
                    if (version == 1)
                    {
                        insNo = stream.ReadUShort();
                        unknown1 = stream.ReadByte();
                        unknown2 = stream.ReadByte();
                    }
                    else
                    {
                        insNo = stream.ReadByte();
                        unknown1 = stream.ReadByte();
                    }

                    string oggName = stream.ReadString(0x40);
                    Logs.Write("insNo : {0} - {1}; op: {2}, {3}", insNo, oggName, unknown1, unknown2);

                    if (insNo == 0)
                    {
                        // InsNum 0 is reserved for the placeholder "none" entry already added above.
                        continue;
                    }

                    var inst = new InstrumentData
                    {
                        InsNum = insNo,
                        Name = oggName
                    };
                    playerData.Instruments.Add(inst);
                    instrumentsById[insNo] = inst;
                }

                int trackHeaderSize = version == 1 ? 78 : 76;
                int eventSize = version == 1 ? 0x10 : 0x0B;

                uint trackIndex = 0;
                while (stream.Available >= 4)
                {
                    if (trackIndex >= MaxTrackCount)
                    {
                        Logs.Write("PTFF track count exceeds safety limit {0}", MaxTrackCount);
                        return false;
                    }

                    if (stream.Available < trackHeaderSize)
                    {
                        Logs.Write("PTFF track header truncated ({0} bytes left, {1} required)", stream.Available, trackHeaderSize);
                        return false;
                    }

                    uint eztr = stream.ReadUInt();
                    if (eztr != EZTR)
                    {
                        Logs.Write("invalid Magic");
                        return false;
                    }

                    stream.Skip(0x02);

                    string trackName = stream.ReadString(0x40);
                    uint endTick = stream.ReadUInt();
                    int blockSize = stream.ReadInt();

                    if (version == 1)
                    {
                        stream.ReadUShort();
                    }

                    if (blockSize < 0 || (blockSize % eventSize) != 0 || blockSize > stream.Available)
                    {
                        Logs.Write("invalid PTFF track blockSize={0} (eventSize={1}, available={2})",
                            blockSize, eventSize, stream.Available);
                        return false;
                    }

                    int eventsCount = blockSize / eventSize;

                    TrackData track = new TrackData(trackIndex)
                    {
                        TrackName = trackName
                    };
                    var trackEvents = new List<EventData>(eventsCount);

                    for (int i = 0; i < eventsCount; i++)
                    {
                        int rawTick = stream.ReadInt();
                        int tick = rawTick < 0 ? 0 : Math.Min(rawTick, PlayerData.MaxSafeTick);
                        byte id = stream.ReadByte();

                        if (version == 1)
                        {
                            byte[] extraData = stream.ReadBytes(0xB);

                            switch ((EventType)id)
                            {
                                case EventType.None:
                                    Logs.Write("NULL event");
                                    break;
                                case EventType.Note:
                                    {
                                        ushort insNo = BitConverter.ToUInt16(extraData, 3);
                                        byte vel = extraData[5];
                                        byte pan = extraData[6];
                                        byte attribute = extraData[7];
                                        ushort duration = BitConverter.ToUInt16(extraData, 8);

                                        instrumentsById.TryGetValue(insNo, out InstrumentData inst);

                                        trackEvents.Add(new EventData
                                        {
                                            TrackId = trackIndex,
                                            Tick = tick,
                                            Attribute = attribute,
                                            Duration = duration,
                                            EventType = EventType.Note,
                                            Instrument = inst,
                                            Vel = vel,
                                            Pan = pan
                                        });
                                    }
                                    break;
                                case EventType.Volume:
                                    {
                                        byte volume = extraData[3];
                                        trackEvents.Add(new EventData
                                        {
                                            TrackId = trackIndex,
                                            Tick = tick,
                                            EventType = EventType.Volume,
                                            Volume = volume
                                        });
                                    }
                                    break;
                                case EventType.Tempo:
                                    {
                                        float tempo = BitConverter.ToSingle(extraData, 3);
                                        if (!float.IsNaN(tempo) && !float.IsInfinity(tempo) && tempo > 0f)
                                        {
                                            trackEvents.Add(new EventData
                                            {
                                                TrackId = trackIndex,
                                                Tick = tick,
                                                EventType = EventType.Tempo,
                                                Tempo = tempo
                                            });
                                        }
                                    }
                                    break;
                                case EventType.Beat:
                                    {
                                        ushort beat = BitConverter.ToUInt16(extraData, 3);
                                        trackEvents.Add(new EventData
                                        {
                                            TrackId = trackIndex,
                                            Tick = tick,
                                            EventType = EventType.Beat,
                                            Beat = beat
                                        });
                                    }
                                    break;
                                default:
                                    Logs.Write("Unknown event : {0}", id);
                                    break;
                            }
                        }
                        else
                        {
                            byte[] extraData = stream.ReadBytes(0x6);

                            switch ((EventType)id)
                            {
                                case EventType.None:
                                    Logs.Write("NULL event");
                                    break;
                                case EventType.Note:
                                    {
                                        byte insNo = extraData[0];
                                        byte vel = extraData[1];
                                        byte pan = extraData[2];
                                        byte attribute = extraData[3];
                                        ushort duration = BitConverter.ToUInt16(extraData, 4);

                                        instrumentsById.TryGetValue(insNo, out InstrumentData inst);

                                        trackEvents.Add(new EventData
                                        {
                                            TrackId = trackIndex,
                                            Tick = tick,
                                            Attribute = attribute,
                                            Duration = duration,
                                            EventType = EventType.Note,
                                            Instrument = inst,
                                            Vel = vel,
                                            Pan = pan
                                        });
                                    }
                                    break;
                                case EventType.Volume:
                                    {
                                        byte volume = extraData[0];
                                        trackEvents.Add(new EventData
                                        {
                                            TrackId = trackIndex,
                                            Tick = tick,
                                            EventType = EventType.Volume,
                                            Volume = volume
                                        });
                                    }
                                    break;
                                case EventType.Tempo:
                                    {
                                        float tempo = BitConverter.ToSingle(extraData, 0);
                                        if (!float.IsNaN(tempo) && !float.IsInfinity(tempo) && tempo > 0f)
                                        {
                                            trackEvents.Add(new EventData
                                            {
                                                TrackId = trackIndex,
                                                Tick = tick,
                                                EventType = EventType.Tempo,
                                                Tempo = tempo
                                            });
                                        }
                                    }
                                    break;
                                case EventType.Beat:
                                    {
                                        ushort beat = BitConverter.ToUInt16(extraData, 0);
                                        trackEvents.Add(new EventData
                                        {
                                            TrackId = trackIndex,
                                            Tick = tick,
                                            EventType = EventType.Beat,
                                            Beat = beat
                                        });
                                    }
                                    break;
                                default:
                                    Logs.Write("Unknown event : {0}", id);
                                    break;
                            }
                        }
                    }

                    track.AddEvents(trackEvents);
                    playerData.Tracks.AddTrack(track);
                    trackIndex++;
                }
            }

            // Track whether the on-disk source was encrypted (decrypted in memory before parsing).
            playerData.Encrypted = fromEncryptedSource;

            return true;
        }

        public string GetName()
        {
            return "DJMax pattern";
        }

        public string GetDescription()
        {
            return "DJMax pattern";
        }

        public string GetExtension()
        {
            return "pt";
        }

        public Form GetSettingsForm()
        {
            return null;
        }
    }
}
