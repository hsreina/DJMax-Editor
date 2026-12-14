using DJMaxEditor.DJMax;
using System;
using System.Collections.Generic;
using System.Drawing;

namespace DJMaxEditor.Controls.Editor.Renderers.Events
{
    internal class NullThemeRenderer : EventRenderer, IDisposable
    {
        private readonly Dictionary<int, SolidBrush> _brushCache = new Dictionary<int, SolidBrush>();
        private readonly Dictionary<int, Pen> _penCache = new Dictionary<int, Pen>();
        private bool _disposed;

        internal HorizontalTrackRoleMap RoleMap { get; set; }

        public NullThemeRenderer()
        {
        }

        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
        }

        public override string GetName()
        {
            return "Default";
        }

        public override IEnumerable<KeyValuePair<string, EventData>> GetTemplates()
        {
            var list = new List<KeyValuePair<string, EventData>>();

            list.Add(this.CreateNoteFromEventData(
                "Basic note",
                new EventData()
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.BasicNote,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Tempo",
                new EventData()
                {
                    EventType = EventType.Tempo,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Volume",
                new EventData()
                {
                    EventType = EventType.Volume,
                }
            ));

            list.Add(this.CreateNoteFromEventData(
                "Beat",
                new EventData()
                {
                    EventType = EventType.Beat,
                }
            ));

            return list;
        }

        public override void RenderEventData(GraphicsWrapper g, EventData eventData, Rectangle eventRectangle, int centerX, int centerY)
        {
            switch (eventData.EventType)
            {
                case EventType.Note:
                    RenderNote(g, eventData, eventRectangle, centerX, centerY);
                    break;
                case EventType.Tempo:
                    DrawImage(g, DJMRessources.metronome, centerX - (90 / 2), centerY - (90 / 2), 90, 90);
                    break;
                case EventType.Volume:
                    DrawImage(g, DJMRessources.volume, centerX - (64 / 2), centerY - (64 / 2), 64, 64);
                    break;
                case EventType.Beat:
                    DrawImage(g, DJMRessources.beat, centerX - (90 / 2), centerY - (90 / 2), 90, 90);
                    break;
                default:
                    DrawImage(g, DJMRessources.unknowNote, eventRectangle.X, eventRectangle.Y, 90, 90);
                    break;
            }
        }

        public override void RenderNote(GraphicsWrapper g, EventData eventData, Rectangle eventRectangle, int centerX, int centerY)
        {
            TrackRoleDescriptor role = RoleMap != null ? RoleMap.GetForTrack(eventData.TrackId) : null;
            Color fillColor = role != null ? role.NoteFillColor : Color.FromArgb(139, 194, 255);
            Color holdColor = role != null ? role.NoteHoldColor : Color.FromArgb(52, 88, 136);

            int headX = centerX - (RECTANGLE_WIDTH / 2);
            int headY = centerY - (RECTANGLE_HEIGHT / 2);
            bool isLong = eventData.Duration > 6 && eventData.VirtualDuration > 0;

            if (isLong)
            {
                int holdY = centerY - (HOLD_HEIGHT / 2);
                int holdWidth = eventData.VirtualDuration + (RECTANGLE_WIDTH / 2);
                g.FillRectangle(GetBrush(holdColor), centerX, holdY, holdWidth, HOLD_HEIGHT);
                g.DrawRectangle(GetPen(fillColor), centerX, holdY, holdWidth, HOLD_HEIGHT);

                // Crisp tail end-cap
                int endCapX = centerX + eventData.VirtualDuration + (RECTANGLE_WIDTH / 2) - 10;
                g.FillRectangle(GetBrush(fillColor), endCapX, holdY, 10, HOLD_HEIGHT);
            }

            // Solid note head with subtle top bevel highlight and dark border
            g.FillRectangle(GetBrush(fillColor), headX, headY, RECTANGLE_WIDTH, RECTANGLE_HEIGHT);
            Color topHighlight = Brighten(fillColor, 36);
            g.FillRectangle(GetBrush(topHighlight), headX + 2, headY + 2, RECTANGLE_WIDTH - 4, 6);
            g.DrawRectangle(DarkOutlinePen, headX, headY, RECTANGLE_WIDTH, RECTANGLE_HEIGHT);

            string text = ResolveNoteCaption(eventData, EventDisplayMode, RoleMap);
            if (!string.IsNullOrEmpty(text))
            {
                bool brightFill = GetPerceivedLuminance(fillColor) > 150;
                Brush fgBrush = brightFill ? DarkInkBrush : LightInkBrush;
                if (!brightFill)
                {
                    g.DrawString(text, TextFont, ShadowBrush, centerX + SHADOW_DISTANCE, centerY + SHADOW_DISTANCE, CenteredFormat);
                }
                g.DrawString(text, TextFont, fgBrush, centerX, centerY, CenteredFormat);
            }
        }

        internal static string ResolveNoteCaption(EventData eventData, EventDisplayMode displayMode, HorizontalTrackRoleMap roleMap)
        {
            if (eventData == null)
            {
                return string.Empty;
            }

            switch (displayMode)
            {
                case EventDisplayMode.Attribute:
                    // In VSRG charts (EZFF/BMS/Respect V/Trilogy), normal notes have Attribute == 0.
                    // Show the actual Sound/Instrument ID instead of noisy "Attr 000".
                    if (eventData.Attribute == 0 && (roleMap == null || !roleMap.IsTechnikaChart))
                    {
                        int insNo = eventData.Instrument != null ? eventData.Instrument.InsNum : 0;
                        return insNo > 0 ? insNo.ToString() : string.Empty;
                    }
                    return string.Format("A{0:00}", eventData.Attribute);

                case EventDisplayMode.Instrument:
                    int ins = eventData.Instrument != null ? eventData.Instrument.InsNum : 0;
                    return ins > 0 ? ins.ToString() : "0";

                case EventDisplayMode.Duration:
                    return string.Format("D{0}", eventData.Duration);

                case EventDisplayMode.Pan:
                    return string.Format("P{0}", eventData.Pan);

                case EventDisplayMode.Velocity:
                    return string.Format("V{0}", eventData.Vel);

                default:
                    return string.Empty;
            }
        }

        private SolidBrush GetBrush(Color color)
        {
            int key = color.ToArgb();
            SolidBrush brush;
            if (!_brushCache.TryGetValue(key, out brush))
            {
                brush = new SolidBrush(color);
                _brushCache[key] = brush;
            }
            return brush;
        }

        private Pen GetPen(Color color)
        {
            int key = color.ToArgb();
            Pen pen;
            if (!_penCache.TryGetValue(key, out pen))
            {
                pen = new Pen(color, 2f);
                _penCache[key] = pen;
            }
            return pen;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            foreach (var brush in _brushCache.Values)
            {
                brush?.Dispose();
            }
            _brushCache.Clear();
            foreach (var pen in _penCache.Values)
            {
                pen?.Dispose();
            }
            _penCache.Clear();
        }

        private static Color Brighten(Color c, int delta)
        {
            return Color.FromArgb(
                c.A,
                Math.Min(255, c.R + delta),
                Math.Min(255, c.G + delta),
                Math.Min(255, c.B + delta));
        }

        private static int GetPerceivedLuminance(Color c)
        {
            return (c.R * 299 + c.G * 587 + c.B * 114) / 1000;
        }

        private static readonly Font TextFont = new Font("Consolas", 19f, FontStyle.Bold);
        private static readonly SolidBrush DarkInkBrush = new SolidBrush(Color.FromArgb(12, 18, 30));
        private static readonly SolidBrush LightInkBrush = new SolidBrush(Color.FromArgb(245, 249, 255));
        private static readonly SolidBrush ShadowBrush = new SolidBrush(Color.FromArgb(170, 0, 0, 0));
        private static readonly Pen DarkOutlinePen = new Pen(Color.FromArgb(220, 8, 12, 20), 2f);

        private static readonly StringFormat CenteredFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };

        private const int RECTANGLE_WIDTH = 104;
        private const int RECTANGLE_HEIGHT = 48;
        private const int HOLD_HEIGHT = 34;
        private const int SHADOW_DISTANCE = 2;
    }
}
