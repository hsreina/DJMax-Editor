using System;
using System.Collections.Generic;
using System.Drawing;
using DJMaxEditor.DJMax;
using DJMaxEditor.Preview;

namespace DJMaxEditor.Controls.Editor.Renderers.Events
{
    /// <summary>
    /// Built-in DJMax Trilogy note renderer. Uses the unpacked official Trilogy default note
    /// skin (<c>TrilogyNote_01</c>) when present under <c>LocalAssets\Trilogy</c>, and falls
    /// back to authentic DJMax Trilogy beveled horizontal bar notes (White / Blue / Red) rather
    /// than Technika round orbs.
    /// </summary>
    internal class TrilogyThemeRenderer : EventRenderer
    {
        private bool _defaultSkinResolved;
        private RespectVSkinDescriptor _defaultSkinDescriptor;

        internal HorizontalTrackRoleMap RoleMap { get; set; }

        public override string GetName()
        {
            return "Trilogy";
        }

        internal RespectVNoteSkin GetLoadedSkin()
        {
            RespectVSkinDescriptor desc = ResolveDefaultSkinDescriptor();
            return desc != null ? RespectVEditorNoteSkinCache.GetOrLoad(desc) : null;
        }

        public override IEnumerable<KeyValuePair<string, EventData>> GetTemplates()
        {
            return new List<KeyValuePair<string, EventData>>
            {
                CreateNoteFromEventData("Basic note", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.BasicNote,
                    TrackId = 3
                }),
                CreateNoteFromEventData("Long note", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.BasicNote,
                    Duration = 12,
                    TrackId = 4
                }),
                CreateNoteFromEventData("Tempo", new EventData { EventType = EventType.Tempo }),
                CreateNoteFromEventData("Volume", new EventData { EventType = EventType.Volume }),
                CreateNoteFromEventData("Beat", new EventData { EventType = EventType.Beat }),
                CreateNoteFromEventData("Video start", new EventData
                {
                    EventType = EventType.Note,
                    Attribute = (byte)EventAttribute.VideoStart
                })
            };
        }

        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
        }

        public override void RenderEventData(
            GraphicsWrapper g,
            EventData eventData,
            Rectangle eventRectangle,
            int centerX,
            int centerY)
        {
            switch (eventData.EventType)
            {
                case EventType.Note:
                    RenderNote(g, eventData, eventRectangle, centerX, centerY);
                    break;
                case EventType.Tempo:
                    DrawImage(g, DJMRessources.metronome, centerX - 45, centerY - 45, 90, 90);
                    break;
                case EventType.Volume:
                    DrawImage(g, DJMRessources.volume, centerX - 32, centerY - 32, 64, 64);
                    break;
                case EventType.Beat:
                    DrawImage(g, DJMRessources.beat, centerX - 45, centerY - 45, 90, 90);
                    break;
                default:
                    DrawImage(g, DJMRessources.unknowNote, eventRectangle.X, eventRectangle.Y, 90, 90);
                    break;
            }
        }

        public override void RenderNote(
            GraphicsWrapper g,
            EventData eventData,
            Rectangle eventRectangle,
            int centerX,
            int centerY)
        {
            if (eventData.Attribute == (byte)EventAttribute.VideoStart)
            {
                DrawImage(g, DJMRessources.videoStart, centerX - 45, centerY - 45, 90, 90);
                return;
            }

            RespectVNoteSkin skin = GetLoadedSkin();
            if (skin != null &&
                RespectVNoteEventRenderer.TryRenderSkinnedNote(
                    g,
                    skin,
                    eventData,
                    eventRectangle,
                    centerX,
                    centerY,
                    RoleMap,
                    isTrilogySkin: true))
            {
                return;
            }

            RenderVectorFallbackNote(g, eventData, eventRectangle, centerX, centerY);
        }

        private RespectVSkinDescriptor ResolveDefaultSkinDescriptor()
        {
            if (_defaultSkinResolved)
            {
                return _defaultSkinDescriptor;
            }
            _defaultSkinResolved = true;
            RespectVSkinCatalog catalog = RespectVSkinCatalog.Build();
            for (int i = 0; i < catalog.Notes.Count; i++)
            {
                RespectVSkinDescriptor d = catalog.Notes[i];
                if (d != null && d.HasAssetDirectory &&
                    string.Equals(d.Id, "TrilogyNote_01", StringComparison.OrdinalIgnoreCase))
                {
                    _defaultSkinDescriptor = d;
                    return d;
                }
            }
            for (int i = 0; i < catalog.Notes.Count; i++)
            {
                RespectVSkinDescriptor d = catalog.Notes[i];
                if (d != null && d.HasAssetDirectory && d.IsTrilogy)
                {
                    _defaultSkinDescriptor = d;
                    return d;
                }
            }
            return null;
        }

        private void RenderVectorFallbackNote(
            GraphicsWrapper g,
            EventData eventData,
            Rectangle eventRectangle,
            int centerX,
            int centerY)
        {
            Color fill;
            Color hold;
            ResolveFallbackColors(eventData.TrackId, out fill, out hold);

            bool isLong = eventData.Duration > 6 && eventData.VirtualDuration > 0;
            bool isPalettePreview =
                eventRectangle.X == 0 &&
                eventRectangle.Y == 0 &&
                eventRectangle.Width == 90 &&
                eventRectangle.Height == 90 &&
                centerX == 70 &&
                centerY == 70;

            using (var fillBrush = new SolidBrush(fill))
            using (var holdBrush = new SolidBrush(hold))
            using (var highlightBrush = new SolidBrush(Color.FromArgb(185, 255, 255, 255)))
            using (var borderPen = new Pen(Color.FromArgb(220, 18, 26, 40), 2f))
            {
                if (isPalettePreview)
                {
                    int w = 96;
                    int h = 28;
                    if (isLong)
                    {
                        g.FillRectangle(holdBrush, centerX - 36, 18, 72, 92);
                        g.FillRectangle(highlightBrush, centerX - 10, 20, 20, 88);
                        g.DrawRectangle(borderPen, centerX - 36, 18, 72, 92);
                        g.FillRectangle(fillBrush, centerX - (w / 2), 96, w, h);
                        g.FillRectangle(highlightBrush, centerX - (w / 2) + 4, 100, w - 8, 6);
                        g.DrawRectangle(borderPen, centerX - (w / 2), 96, w, h);
                    }
                    else
                    {
                        g.FillRectangle(fillBrush, centerX - (w / 2), centerY - (h / 2), w, h);
                        g.FillRectangle(highlightBrush, centerX - (w / 2) + 4, centerY - (h / 2) + 4, w - 8, 6);
                        g.DrawRectangle(borderPen, centerX - (w / 2), centerY - (h / 2), w, h);
                    }
                    return;
                }

                int noteW = 30;
                int noteH = 84;
                if (isLong)
                {
                    int bodyH = 60;
                    int bodyY = centerY - (bodyH / 2);
                    g.FillRectangle(holdBrush, centerX, bodyY, eventData.VirtualDuration, bodyH);
                    g.FillRectangle(highlightBrush, centerX, centerY - 8, eventData.VirtualDuration, 16);
                    g.DrawRectangle(borderPen, centerX, bodyY, eventData.VirtualDuration, bodyH);
                }

                int hx = centerX - (noteW / 2);
                int hy = centerY - (noteH / 2);
                g.FillRectangle(fillBrush, hx, hy, noteW, noteH);
                g.FillRectangle(highlightBrush, hx + 4, hy + 5, 7, noteH - 10);
                g.DrawRectangle(borderPen, hx, hy, noteW, noteH);
            }
        }

        private void ResolveFallbackColors(uint trackId, out Color fill, out Color hold)
        {
            if (RoleMap != null)
            {
                TrackRoleDescriptor role = RoleMap.GetForTrack(trackId);
                if (role != null && role.IsPlayableLane)
                {
                    fill = role.NoteFillColor;
                    hold = role.NoteHoldColor;
                    return;
                }
            }

            if (trackId == 10 || trackId == 11)
            {
                fill = Color.FromArgb(238, 72, 72);
                hold = Color.FromArgb(148, 36, 42);
            }
            else if (trackId == 4 || trackId == 7)
            {
                fill = Color.FromArgb(62, 178, 250);
                hold = Color.FromArgb(28, 92, 152);
            }
            else
            {
                fill = Color.FromArgb(232, 238, 248);
                hold = Color.FromArgb(118, 134, 158);
            }
        }
    }
}
