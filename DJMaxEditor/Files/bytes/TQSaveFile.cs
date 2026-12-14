using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using DJMaxEditor.DJMax;

namespace DJMaxEditor.Files.bytes
{
    internal class TQSaveFile : ISaveFile
    {
        public string GetName()
        {
            return "Technika Q pattern";
        }

        public string GetDescription()
        {
            return "Technika Q pattern";
        }

        public string GetExtension()
        {
            return "bytes";
        }

        public Form GetSettingsForm()
        {
            return null;
        }

        public bool Save(string filename, PlayerData playerData)
        {
            if (playerData == null || string.IsNullOrWhiteSpace(filename))
            {
                return false;
            }

            var writableInstruments = new System.Collections.Generic.List<InstrumentData>();
            if (playerData.Instruments != null)
            {
                for (int i = 0; i < playerData.Instruments.Count; i++)
                {
                    InstrumentData ins = playerData.Instruments[i];
                    if (ins == null || ins.InsNum == 0)
                    {
                        continue;
                    }
                    string name = ins.Name ?? string.Empty;
                    if (Encoding.ASCII.GetByteCount(name) > 0x40)
                    {
                        Logs.Write("Warning: File name too long for Technika Q format: {0}", name);
                        return false;
                    }
                    writableInstruments.Add(ins);
                }
            }

            if (writableInstruments.Count > ushort.MaxValue)
            {
                return false;
            }
            if (playerData.Tracks.Count > 255)
            {
                Logs.Write("Cannot save Technika Q / Trailer format: track count ({0}) exceeds 255.", playerData.Tracks.Count);
                return false;
            }

            byte[] outputBytes;
            using (MemoryStream ofs = new MemoryStream(4096))
            using (MemoryStream track = new MemoryStream(1024))
            using (MemoryStream sounds = new MemoryStream(1024))
            using (MemoryStream info = new MemoryStream(64))
            {
                // Write info
                info.Seek(0x0, SeekOrigin.Begin);
                info.Write(BitConverter.GetBytes((ushort)writableInstruments.Count), 0, 2);
                info.Write(BitConverter.GetBytes(playerData.Tracks.Count), 0, 2);
                info.Write(BitConverter.GetBytes(playerData.TickPerMinute), 0, 2);
                info.Write(BitConverter.GetBytes(playerData.Tempo), 0, 4);
                info.Write(BitConverter.GetBytes(playerData.HeaderEndTick), 0, 4);
                info.Write(BitConverter.GetBytes(playerData.TrackDuration), 0, 4);
                info.Write(BitConverter.GetBytes(playerData.HeaderEndTick), 0, 4);

                // Write sound table
                for (int i = 0; i < writableInstruments.Count; i++)
                {
                    InstrumentData ins = writableInstruments[i];
                    sounds.Write(BitConverter.GetBytes(ins.InsNum), 0, 2);
                    sounds.WriteByte(0x0);

                    byte[] fileNameBytes = new byte[0x40];
                    byte[] fileNameTemp = Encoding.ASCII.GetBytes(ins.Name ?? string.Empty);
                    Buffer.BlockCopy(fileNameTemp, 0, fileNameBytes, 0, fileNameTemp.Length);
                    sounds.Write(fileNameBytes, 0, 0x40);
                }

                // Write track
                byte[] zero4 = new byte[4];
                foreach (TrackData td in playerData.Tracks)
                {
                    // Write track header and actual track name (0x3B bytes ASCII)
                    track.WriteByte(0);
                    track.WriteByte(0);
                    byte[] nameBuf = new byte[0x3B];
                    if (!string.IsNullOrEmpty(td.TrackName))
                    {
                        byte[] encoded = Encoding.ASCII.GetBytes(td.TrackName);
                        Buffer.BlockCopy(encoded, 0, nameBuf, 0, Math.Min(encoded.Length, 0x3B));
                    }
                    track.Write(nameBuf, 0, 0x3B);
                    track.Write(zero4, 0, 4);
                    track.WriteByte(0);

                    // Only note/volume/tempo events exist in this format; anything else
                    // (e.g. beat events from pt charts) must be excluded so the declared
                    // event count matches the bytes actually written.
                    var writableEvents = td.Events
                        .Where(evnt => evnt != null && (evnt.EventType == EventType.Note ||
                            evnt.EventType == EventType.Volume ||
                            evnt.EventType == EventType.Tempo))
                        .ToList();

                    int eventsCount = writableEvents.Count;
                    track.Write(BitConverter.GetBytes(eventsCount << 4), 0, 4);
                    track.Write(BitConverter.GetBytes(eventsCount), 0, 4);

                    foreach (EventData evnt in writableEvents)
                    {
                        track.Write(BitConverter.GetBytes(evnt.Tick), 0, 4);

                        switch (evnt.EventType)
                        {
                            case EventType.Volume:
                                track.WriteByte(2);
                                track.WriteByte(evnt.Volume);
                                track.WriteByte(0);
                                track.WriteByte(0);
                                track.WriteByte(0);
                                track.Write(zero4, 0, 4);
                                break;

                            case EventType.Note:
                                track.WriteByte(1);
                                ushort insno = evnt.Instrument != null ? evnt.Instrument.InsNum : (ushort)0;
                                track.Write(BitConverter.GetBytes(insno), 0, 2);
                                track.WriteByte(evnt.Vel);
                                track.WriteByte(evnt.Pan);
                                track.WriteByte(evnt.Attribute);
                                track.Write(BitConverter.GetBytes(evnt.Duration), 0, 2);
                                track.WriteByte(0);
                                break;

                            case EventType.Tempo:
                                track.WriteByte(3);
                                track.Write(BitConverter.GetBytes(evnt.Tempo), 0, 4);
                                track.Write(zero4, 0, 4);
                                break;
                        }
                    }
                }

                ofs.Write(zero4, 0, 4);
                ofs.Write(zero4, 0, 4); // placeholder for infoOffset at 0x4
                sounds.Seek(0x0, SeekOrigin.Begin);
                sounds.CopyTo(ofs);

                track.Seek(0, SeekOrigin.Begin);
                track.CopyTo(ofs);

                // TrailerChartReader and ChartFormatDetector require trailer offset >= 12.
                while (ofs.Position < 12)
                {
                    ofs.WriteByte(0);
                }

                long infoOffset = ofs.Position;
                if (infoOffset > uint.MaxValue)
                {
                    return false;
                }

                info.Seek(0, SeekOrigin.End);
                while (info.Length < 0x1A)
                {
                    info.WriteByte(0x0);
                }
                info.Seek(0, SeekOrigin.Begin);
                info.CopyTo(ofs);

                ofs.Seek(0x4, SeekOrigin.Begin);
                ofs.Write(BitConverter.GetBytes((uint)infoOffset), 0, 4);

                outputBytes = ofs.ToArray();
            }

            string fullPath = Path.GetFullPath(filename);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            string temporary = Path.Combine(
                string.IsNullOrEmpty(directory) ? "." : directory,
                "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temporary, outputBytes);
                if (File.Exists(fullPath))
                {
                    File.Replace(temporary, fullPath, null);
                }
                else
                {
                    File.Move(temporary, fullPath);
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(temporary))
                    {
                        File.Delete(temporary);
                    }
                }
                catch
                {
                }
            }

            return true;
        }

    }
}
