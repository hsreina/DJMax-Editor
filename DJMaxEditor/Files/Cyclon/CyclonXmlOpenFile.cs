using DJMaxEditor.DJMax;
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;

namespace DJMaxEditor.Files.Cyclon
{
    internal class CyclonXmlOpenFile : IOpenFile
    {
        private const int MaxTrackCount = 256;
        private const int MaxTpm = 60000;

        public string GetDescription()
        {
            return "Cyclon xml pattern(*.xml)";
        }

        public string GetExtension()
        {
            return "xml";
        }

        public string GetName()
        {
            return "Cyclon xml pattern(*.xml)";
        }

        public Form GetSettingsForm()
        {
            return null;
        }

        public bool Open(string filename, out PlayerData playerData)
        {
            playerData = new PlayerData();

            var xmlRoot = DeserializeToObject<Root>(filename);
            var songInfo = xmlRoot?.Header?.SongInfo;
            if (songInfo == null)
            {
                throw new ChartLoadException(ChartLoadError.MalformedHeader,
                    "Cyclon XML is missing the required header/songinfo section.");
            }

            if (songInfo.Tpm <= 0 || songInfo.Tpm > MaxTpm)
            {
                throw new ChartLoadException(ChartLoadError.MalformedHeader,
                    $"Cyclon XML has invalid TPM value ({songInfo.Tpm}).");
            }

            if (songInfo.TrackCnt < 0 || songInfo.TrackCnt > MaxTrackCount)
            {
                throw new ChartLoadException(ChartLoadError.InvalidCount,
                    $"Cyclon XML track count ({songInfo.TrackCnt}) is out of range (0..{MaxTrackCount}).");
            }

            var instruments = playerData.Instruments;
            var tracks = playerData.Tracks;

            double scale = 192.0 / songInfo.Tpm;

            playerData.TickPerMinute = 192;
            playerData.Tempo = (!float.IsNaN(songInfo.Tempo) && !float.IsInfinity(songInfo.Tempo) && songInfo.Tempo > 0f)
                ? songInfo.Tempo
                : 120f;
            double scaledEndTick = Math.Round(Math.Max(0, songInfo.EndTick) * scale);
            playerData.HeaderEndTick = (uint)Math.Min(PlayerData.MaxSafeTick, Math.Max(0.0, scaledEndTick));
            playerData.TrackDuration = Math.Max(0, songInfo.Ms) / 1000f;
            playerData.Version = 1;

            var instrumentById = new Dictionary<ushort, InstrumentData>();
            var noneInstrument = new InstrumentData
            {
                InsNum = 0,
                Name = "none",
            };
            instruments.Add(noneInstrument);
            instrumentById[0] = noneInstrument;

            int trackCount = (int)songInfo.TrackCnt;
            for (int i = 0; i < trackCount; i++)
            {
                tracks.AddTrack(new TrackData((uint)i));
            }

            if (xmlRoot.Tempo?.List != null && tracks.Count > 0)
            {
                var track0 = tracks.GetTrackAtIndex(0);
                var tempoEvents = new List<EventData>(xmlRoot.Tempo.List.Count);
                foreach (var temp in xmlRoot.Tempo.List)
                {
                    if (temp == null) continue;
                    float tempo = temp.Tempo;
                    if (float.IsNaN(tempo) || float.IsInfinity(tempo) || tempo <= 0f) continue;

                    tempoEvents.Add(new EventData
                    {
                        TrackId = 0,
                        Tick = ClampTick(Math.Round(temp.Tick * scale)),
                        EventType = EventType.Tempo,
                        Tempo = tempo,
                    });
                }
                track0?.AddEvents(tempoEvents);
            }

            if (xmlRoot.Instruments?.List != null)
            {
                foreach (var xmlInstrument in xmlRoot.Instruments.List)
                {
                    if (xmlInstrument == null) continue;
                    var inst = new InstrumentData
                    {
                        InsNum = xmlInstrument.Idx,
                        Name = xmlInstrument.Name ?? string.Empty,
                    };
                    instruments.Add(inst);
                    instrumentById[xmlInstrument.Idx] = inst;
                }
            }

            if (xmlRoot.NoteList?.Tracks != null)
            {
                foreach (var xmlTrack in xmlRoot.NoteList.Tracks)
                {
                    if (xmlTrack == null || xmlTrack.Notes == null) continue;
                    var track = tracks.GetTrackAtIndex(xmlTrack.Idx);
                    if (track == null) continue;

                    var noteEvents = new List<EventData>(xmlTrack.Notes.Count);
                    foreach (var xmlNote in xmlTrack.Notes)
                    {
                        if (xmlNote == null) continue;
                        InstrumentData inst = null;
                        if (xmlNote.Ins >= 0 && xmlNote.Ins <= ushort.MaxValue)
                        {
                            instrumentById.TryGetValue((ushort)xmlNote.Ins, out inst);
                        }

                        double scaledDuration = Math.Round(Math.Max(0L, (long)xmlNote.Dur) * scale);
                        ushort duration = (ushort)Math.Max(0.0, Math.Min(ushort.MaxValue, scaledDuration));

                        noteEvents.Add(new EventData
                        {
                            TrackId = xmlTrack.Idx,
                            Tick = ClampTick(Math.Round(xmlNote.Tick * scale)),
                            EventType = EventType.Note,
                            Attribute = xmlNote.Attr,
                            Duration = duration,
                            Instrument = inst,
                        });
                    }
                    track.AddEvents(noteEvents);
                }
            }

            return true;
        }

        private static int ClampTick(double tick)
        {
            if (double.IsNaN(tick) || double.IsInfinity(tick) || tick < 0.0)
            {
                return 0;
            }
            if (tick > PlayerData.MaxSafeTick)
            {
                return PlayerData.MaxSafeTick;
            }
            return (int)tick;
        }

        public T DeserializeToObject<T>(string filepath) where T : class
        {
            XmlSerializer ser = new XmlSerializer(typeof(T));
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
                MaxCharactersInDocument = 64 * 1024 * 1024,
            };

            try
            {
                using (StreamReader sr = new StreamReader(filepath))
                using (XmlReader reader = XmlReader.Create(sr, settings))
                {
                    return (T)ser.Deserialize(reader);
                }
            }
            catch (XmlException ex)
            {
                throw new ChartLoadException(ChartLoadError.MalformedHeader,
                    "Cyclon XML failed safe XML validation: " + ex.Message, null, ex);
            }
            catch (InvalidOperationException ex)
            {
                throw new ChartLoadException(ChartLoadError.MalformedHeader,
                    "Cyclon XML could not be deserialized: " + ex.Message, null, ex);
            }
        }
    }
}
