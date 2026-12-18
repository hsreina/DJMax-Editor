using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;
using DJMaxEditor.DJMax;

namespace DJMaxEditor.Files.pt
{
    internal class PTSaveFile : PTFile, ISaveFile
    {
        private bool _encryptFile;

        internal bool EncryptFile
        {
            get => _encryptFile;
            set => _encryptFile = value;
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
            var dialog = new SaveSettingsDialog
            {
                EncryptFile = _encryptFile
            };
            dialog.FormClosed += (sender, args) =>
            {
                if (dialog.DialogResult == DialogResult.OK)
                {
                    _encryptFile = dialog.EncryptFile;
                }
            };
            return dialog;
        }

        public bool Save(string filename, PlayerData playerData)
        {
            if (playerData == null || string.IsNullOrWhiteSpace(filename))
            {
                return false;
            }

            // PTFF supports only v0 (1-byte instrument IDs) and v1 (2-byte instrument IDs).
            // Charts imported from non-PT formats (e.g., EZFF version 7/8) normalize to PT v1.
            byte version = playerData.Version == 0 ? (byte)0 : (byte)1;

            var writableInstruments = new List<InstrumentData>();
            if (playerData.Instruments != null)
            {
                for (int i = 0; i < playerData.Instruments.Count; i++)
                {
                    InstrumentData ins = playerData.Instruments[i];
                    if (ins == null || ins.InsNum == 0)
                    {
                        continue;
                    }
                    if (version != 1 && ins.InsNum > byte.MaxValue)
                    {
                        Logs.Write("Cannot save PT v0: instrument ID {0} exceeds 255", ins.InsNum);
                        return false;
                    }
                    writableInstruments.Add(ins);
                }
            }

            if (writableInstruments.Count > ushort.MaxValue)
            {
                Logs.Write("Cannot save PT: too many instruments ({0})", writableInstruments.Count);
                return false;
            }

            int eventSize = version == 1 ? 0x10 : 0x0B;
            byte[] ptffData;

            using (var ms = new MemoryStream(4096))
            using (var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
            {
                WriteFixedAscii(bw, "PTFF", 4);
                bw.Write(version);
                bw.Write((byte)0);
                bw.Write(playerData.TickPerMinute);
                bw.Write(playerData.Tempo);
                bw.Write(playerData.Tracks.Count);
                bw.Write(playerData.HeaderEndTick);
                bw.Write(playerData.TrackDuration);
                bw.Write((ushort)writableInstruments.Count);

                for (int i = 0; i < writableInstruments.Count; i++)
                {
                    InstrumentData ins = writableInstruments[i];
                    if (version == 1)
                    {
                        bw.Write(ins.InsNum);
                        bw.Write((ushort)0);
                    }
                    else
                    {
                        bw.Write((byte)ins.InsNum);
                        bw.Write((byte)0);
                    }

                    WriteFixedAscii(bw, ins.Name, 0x40);
                }

                foreach (TrackData track in playerData.Tracks)
                {
                    var writableEvents = new List<EventData>();
                    int endTick = 0;
                    foreach (EventData evnt in track.Events)
                    {
                        if (evnt == null)
                        {
                            continue;
                        }
                        if (evnt.EventType != EventType.Note &&
                            evnt.EventType != EventType.Volume &&
                            evnt.EventType != EventType.Tempo &&
                            evnt.EventType != EventType.Beat)
                        {
                            continue;
                        }
                        if (version != 1 && evnt.EventType == EventType.Note &&
                            evnt.Instrument != null && evnt.Instrument.InsNum > byte.MaxValue)
                        {
                            Logs.Write("Cannot save PT v0: note references instrument ID {0} > 255", evnt.Instrument.InsNum);
                            return false;
                        }
                        writableEvents.Add(evnt);
                        if (evnt.Tick > endTick)
                        {
                            endTick = evnt.Tick;
                        }
                    }

                    uint blockSize = checked((uint)(writableEvents.Count * eventSize));

                    bw.Write(EZTR);
                    bw.Write((ushort)0); // unknown
                    WriteFixedAscii(bw, track.TrackName, 0x40);
                    bw.Write(endTick);
                    bw.Write(blockSize);

                    if (version == 1)
                    {
                        bw.Write((ushort)0); // unknown
                    }

                    for (int i = 0; i < writableEvents.Count; i++)
                    {
                        EventData evnt = writableEvents[i];
                        bw.Write(evnt.Tick);
                        bw.Write((byte)evnt.EventType);

                        switch (evnt.EventType)
                        {
                            case EventType.Volume:
                                if (version == 1)
                                {
                                    bw.Write((byte)0);
                                    bw.Write((byte)0);
                                    bw.Write((byte)0);
                                }
                                bw.Write(evnt.Volume);
                                bw.Write((byte)0);
                                bw.Write((byte)0);
                                bw.Write((byte)0);
                                bw.Write((byte)0);
                                bw.Write((byte)0);
                                if (version == 1)
                                {
                                    bw.Write((byte)0);
                                    bw.Write((byte)0);
                                }
                                break;

                            case EventType.Note:
                                if (version == 1)
                                {
                                    bw.Write((byte)0);
                                    bw.Write((byte)0);
                                    bw.Write((byte)0);
                                }
                                ushort insno = evnt.Instrument != null ? evnt.Instrument.InsNum : (ushort)0;
                                if (version == 1)
                                {
                                    bw.Write(insno);
                                }
                                else
                                {
                                    bw.Write((byte)insno);
                                }
                                bw.Write(evnt.Vel);
                                bw.Write(evnt.Pan);
                                bw.Write(evnt.Attribute);
                                bw.Write(evnt.Duration);
                                if (version == 1)
                                {
                                    bw.Write((byte)0);
                                }
                                break;

                            case EventType.Tempo:
                                if (version == 1)
                                {
                                    bw.Write((byte)0);
                                    bw.Write((byte)0);
                                    bw.Write((byte)0);
                                }
                                bw.Write(evnt.Tempo);
                                bw.Write((byte)0);
                                bw.Write((byte)0);
                                if (version == 1)
                                {
                                    bw.Write((byte)0);
                                    bw.Write((byte)0);
                                }
                                break;

                            case EventType.Beat:
                                if (version == 1)
                                {
                                    bw.Write((byte)0);
                                    bw.Write((byte)0);
                                    bw.Write((byte)0);
                                }
                                bw.Write(evnt.Beat);
                                bw.Write((byte)0);
                                bw.Write((byte)0);
                                bw.Write((byte)0);
                                bw.Write((byte)0);
                                if (version == 1)
                                {
                                    bw.Write((byte)0);
                                    bw.Write((byte)0);
                                }
                                break;
                        }
                    }
                }

                bw.Flush();
                ptffData = ms.ToArray();
            }

            if (_encryptFile)
            {
                try
                {
                    if (ptffData.Length < PtCodec.HeaderSize + 4)
                    {
                        Logs.Write("Cannot encrypt PT: payload too short ({0} bytes)", ptffData.Length);
                        return false;
                    }
                    ptffData = PtCodec.Encrypt(ptffData);
                }
                catch (Exception ex)
                {
                    Logs.Write("Offline PT encryption failed: {0}", ex.Message);
                    return false;
                }
            }

            WriteBytesAtomically(filename, ptffData);
            return true;
        }

        private static void WriteFixedAscii(BinaryWriter bw, string value, int fixedLength)
        {
            byte[] buffer = new byte[fixedLength];
            if (!string.IsNullOrEmpty(value))
            {
                byte[] encoded = Encoding.ASCII.GetBytes(value);
                int count = Math.Min(encoded.Length, fixedLength);
                Buffer.BlockCopy(encoded, 0, buffer, 0, count);
            }
            bw.Write(buffer, 0, fixedLength);
        }

        private static void WriteBytesAtomically(string filename, byte[] data)
        {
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
                File.WriteAllBytes(temporary, data);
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
        }
    }
}
