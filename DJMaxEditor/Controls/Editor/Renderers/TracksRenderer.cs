using DJMaxEditor.Controls.Editor.Renderers.Events;
using DJMaxEditor.DJMax;
using System;
using System.Drawing;

namespace DJMaxEditor.Controls.Editor.Renderers
{
    internal class TracksRenderer : IDisposable
    {
        public const int VirtualTrackheight = 120;

        /// <summary>Milliseconds spent on the row fills and grid lines.</summary>
        public double DebugFillMs { get; private set; }

        /// <summary>Milliseconds spent on everything left around the events:
        /// track names and zones.</summary>
        public double DebugChromeMs { get; private set; }

        public TracksRenderer(EventsRenderer eventsRenderer, ZonesRenderer zonesRenderer)
        {
            m_eventsRenderer = eventsRenderer;
            m_zonesRenderer = zonesRenderer;
            m_trackRectangle = new Rectangle();
            m_oddTrackBrush = new SolidBrush(ColorScheme.oddTrackColor);
            m_evenTrackBrush = new SolidBrush(ColorScheme.evenTrackColor);
            // Pre-blend grid lines against the dark track background into opaque pens so
            // grid rendering avoids per-pixel alpha compositing across the full viewport.
            m_gridColor = new Pen(BlendOver(UI.StudioDesignSystem.Border, 112, ColorScheme.evenTrackColor));
            m_gridColorBeat = new Pen(BlendOver(UI.StudioDesignSystem.PulseCyan, 176, ColorScheme.evenTrackColor));
            m_infoFont = UI.StudioDesignSystem.DisplayFont(16f);
            m_infoBrush = new SolidBrush(UI.StudioDesignSystem.Frost);
        }

        private static Color BlendOver(Color fg, int alpha, Color bg)
        {
            int inv = 255 - alpha;
            int r = (fg.R * alpha + bg.R * inv) / 255;
            int g = (fg.G * alpha + bg.G * inv) / 255;
            int b = (fg.B * alpha + bg.B * inv) / 255;
            return Color.FromArgb(255, r, g, b);
        }

        public void RenderTracskList(GraphicsWrapper g, TracksList tracksList, Rectangle bounds, int beatSize, int blockSize, int virtualMaxTick, Rectangle drawableZone, Rectangle? dirtyBounds = null)
        {
            RenderTrackBackgroundAndGrid(g, tracksList, bounds, beatSize, blockSize, virtualMaxTick, drawableZone, dirtyBounds);
            RenderTrackChrome(g, tracksList, bounds, drawableZone, dirtyBounds);
        }

        public void RenderTrackBackgroundAndGrid(GraphicsWrapper g, TracksList tracksList, Rectangle bounds, int beatSize, int blockSize, int virtualMaxTick, Rectangle drawableZone, Rectangle? dirtyBounds = null)
        {
            var phaseWatch = System.Diagnostics.Stopwatch.StartNew();

            var trackRectangle = m_trackRectangle;
            var virtualTrackheight = VirtualTrackheight;
            Rectangle fillBounds = dirtyBounds ?? bounds;
            int fillX = fillBounds.X;
            int fillY = fillBounds.Y;
            int fillWidth = fillBounds.Width;
            int fillHeight = fillBounds.Height;
            int fillRight = fillBounds.Right;
            int fillBottom = fillBounds.Bottom;

            // Single-pass opaque row fills (avoid painting even over the whole screen and
            // then repainting every odd track on top).
            int maxTrackBottom = fillY;
            int minTrackTop = fillBottom;
            int leftMarginEnd = Math.Min(fillRight, drawableZone.X);
            if (leftMarginEnd > fillX)
            {
                g.FillRectangle(m_evenTrackBrush, fillX, fillY, leftMarginEnd - fillX, fillHeight);
            }
            int rightMarginStart = Math.Max(fillX, drawableZone.Right);
            if (rightMarginStart < fillRight)
            {
                g.FillRectangle(m_evenTrackBrush, rightMarginStart, fillY, fillRight - rightMarginStart, fillHeight);
            }

            foreach (var track in tracksList)
            {
                int trackIndex = (int)track.Idx;
                trackRectangle.X = drawableZone.X;
                trackRectangle.Y = trackIndex * virtualTrackheight;
                trackRectangle.Width = drawableZone.Width;
                trackRectangle.Height = virtualTrackheight;

                var viewableTrackRectangle = Rectangle.Intersect(trackRectangle, fillBounds);
                if (viewableTrackRectangle.IsEmpty)
                {
                    continue;
                }

                if (viewableTrackRectangle.Top < minTrackTop) minTrackTop = viewableTrackRectangle.Top;
                if (viewableTrackRectangle.Bottom > maxTrackBottom) maxTrackBottom = viewableTrackRectangle.Bottom;

                Brush rowBrush = (trackIndex & 1) == 1 ? m_oddTrackBrush : m_evenTrackBrush;
                g.FillRectangle(rowBrush, viewableTrackRectangle);
            }

            if (minTrackTop > fillY && minTrackTop < fillBottom)
            {
                g.FillRectangle(m_evenTrackBrush, fillX, fillY, fillWidth, minTrackTop - fillY);
            }
            if (maxTrackBottom < fillBottom)
            {
                int trailY = Math.Max(fillY, maxTrackBottom);
                g.FillRectangle(m_evenTrackBrush, fillX, trailY, fillWidth, fillBottom - trailY);
            }

            blockSize = Math.Max(1, blockSize);
            beatSize = Math.Max(1, beatSize);

            // Skip sub-4px crowded block lines when zoomed far out; draw crisp 1px lines
            // instead of 4-edge rectangles, limited to the dirty horizontal span.
            float scaleX = g.DeviceScaleX;
            if (blockSize * scaleX >= 3.5f)
            {
                int blockFrom = (int)Math.Floor((double)fillX / blockSize) * blockSize;
                if (blockFrom < fillX) blockFrom += blockSize;
                var blockColor = m_gridColor;
                for (int i = blockFrom; i <= fillRight; i += blockSize)
                {
                    g.DrawLine(blockColor, i, fillY, i, fillBottom);
                }
            }

            if (beatSize * scaleX >= 2.0f)
            {
                int beatFrom = (int)Math.Floor((double)fillX / beatSize) * beatSize;
                if (beatFrom < fillX) beatFrom += beatSize;
                var beatColor = m_gridColorBeat;
                for (int i = beatFrom; i <= fillRight; i += beatSize)
                {
                    g.DrawLine(beatColor, i, fillY, i, fillBottom);
                }
            }

            phaseWatch.Stop();
            DebugFillMs += phaseWatch.Elapsed.TotalMilliseconds;
        }

        public void RenderTrackChrome(GraphicsWrapper g, TracksList tracksList, Rectangle bounds, Rectangle drawableZone, Rectangle? dirtyBounds = null)
        {
            var phaseWatch = System.Diagnostics.Stopwatch.StartNew();
            var trackRectangle = m_trackRectangle;
            var virtualTrackheight = VirtualTrackheight;
            Rectangle fillBounds = dirtyBounds ?? bounds;
            int boundsX = bounds.X;
            int boundsY = bounds.Y;
            bool drawLeftLabels = fillBounds.X <= boundsX + 600;

            foreach (var track in tracksList)
            {
                int trackIndex = (int)track.Idx;
                int trackX = trackRectangle.X = drawableZone.X;
                int trackY = trackRectangle.Y = trackIndex * virtualTrackheight;
                int trackWidth = trackRectangle.Width = drawableZone.Width;
                int trackHeight = trackRectangle.Height = virtualTrackheight;

                var viewableTrackRectangle = Rectangle.Intersect(trackRectangle, bounds);
                if (viewableTrackRectangle.IsEmpty)
                {
                    continue;
                }

                if (drawLeftLabels)
                {
                    int trackNamePosX = viewableTrackRectangle.X;
                    int trackNamePosY = trackY;

                    if (trackNamePosX < boundsX)
                    {
                        trackNamePosX = boundsX;
                    }

                    if (trackNamePosY < boundsY)
                    {
                        trackNamePosY = boundsY;
                    }

                    g.DrawString(
                        track.DisplayedTrackName,
                        m_infoFont,
                        m_infoBrush,
                        (float)trackNamePosX + 10,
                        (float)trackNamePosY + 3);
                }

                m_zonesRenderer.DrawZones(g, trackIndex, trackX, trackY, trackWidth, trackHeight, viewableTrackRectangle);
            }

            phaseWatch.Stop();
            DebugChromeMs += phaseWatch.Elapsed.TotalMilliseconds;
        }

        /// <summary>
        /// Draws the events of every visible track. The caller puts the wrapper in
        /// device space first (identity world transform): the events arrive
        /// ordered by virtual tick (TrackData.Events), so the visible window is
        /// culled with a scan - skip notes ending left of the clip, stop at the
        /// first note starting right of it - and each surviving note is issued as
        /// a device-space blit. Boundary cases still go through RenderEventData's
        /// own IntersectsWith.
        /// </summary>
        public void RenderTrackEvents(GraphicsWrapper g, TracksList tracksList, Rectangle bounds, Rectangle drawableZone)
        {
            var trackRectangle = m_trackRectangle;
            var virtualTrackheight = VirtualTrackheight;
            const int halfNote = EventsRenderer.VirtualNoteWidth / 2;

            // Repeat (per-lane) and Press/chain (cross-lane, tick order) under notes.
            var technikaTheme = m_eventsRenderer.Theme as TechnikaThemeRenderer;
            if (technikaTheme != null)
            {
                technikaTheme.RenderSeriesLinks(g, tracksList, bounds);
            }

            foreach (var track in tracksList)
            {
                int trackIndex = (int)track.Idx;
                trackRectangle.X = drawableZone.X;
                int trackY = trackRectangle.Y = trackIndex * virtualTrackheight;
                trackRectangle.Width = drawableZone.Width;
                trackRectangle.Height = virtualTrackheight;

                var viewableTrackRectangle = Rectangle.Intersect(trackRectangle, bounds);
                if (viewableTrackRectangle.IsEmpty)
                {
                    continue;
                }

                int clipLeft = viewableTrackRectangle.Left;
                int clipRight = viewableTrackRectangle.Right;
                int centerY = trackY + (virtualTrackheight / 2);
                int rectY = centerY - (EventsRenderer.VirtualNoteWidth / 2);

                var eventsList = track.Events as System.Collections.Generic.IList<EventData>;
                if (eventsList != null)
                {
                    int count = eventsList.Count;
                    for (int i = 0; i < count; i++)
                    {
                        EventData eventData = eventsList[i];
                        int eventX = eventData.VirtualTick;
                        int span = eventData.Duration > 6 ? eventData.VirtualDuration : 0;
                        if (eventX - halfNote > clipRight)
                        {
                            break;
                        }
                        if (eventX + span + halfNote < clipLeft)
                        {
                            continue;
                        }
                        DebugNoteDraws++;
                        var eventRect = new Rectangle(
                            eventX - halfNote,
                            rectY,
                            EventsRenderer.VirtualNoteWidth + span,
                            EventsRenderer.VirtualNoteWidth);
                        m_eventsRenderer.RenderEventDataAtInRect(g, eventData, eventRect, eventX, centerY);
                    }
                }
                else
                {
                    foreach (var eventData in track.Events)
                    {
                        int eventX = eventData.VirtualTick;
                        int span = eventData.Duration > 6 ? eventData.VirtualDuration : 0;
                        if (eventX - halfNote > clipRight)
                        {
                            break;
                        }
                        if (eventX + span + halfNote < clipLeft)
                        {
                            continue;
                        }
                        DebugNoteDraws++;
                        m_eventsRenderer.RenderEventData(g, eventData, viewableTrackRectangle, trackY);
                    }
                }
            }
        }

        /// <summary>Called by the owning surface before a frame: per-frame phase
        /// accumulators must not leak into the next paint's diagnostics.</summary>
        public void BeginFrameDiagnostics()
        {
            DebugFillMs = 0;
            DebugChromeMs = 0;
            DebugNoteDraws = 0;
        }

        /// <summary>How many event visuals the last frame issued - the hosted
        /// benchmark prints this to separate call count from per-call cost.</summary>
        public int DebugNoteDraws { get; private set; }

        public void Dispose()
        {
            if (m_disposed)
            {
                return;
            }
            m_disposed = true;
            m_oddTrackBrush?.Dispose();
            m_evenTrackBrush?.Dispose();
            m_gridColor?.Dispose();
            m_gridColorBeat?.Dispose();
            m_infoFont?.Dispose();
            m_infoBrush?.Dispose();
        }

        private bool m_disposed;

        private readonly ZonesRenderer m_zonesRenderer;

        private readonly EventsRenderer m_eventsRenderer;

        private readonly Brush m_oddTrackBrush;

        private readonly Brush m_evenTrackBrush;

        private readonly Pen m_gridColor;

        private readonly Pen m_gridColorBeat;

        private readonly Font m_infoFont;

        private readonly Brush m_infoBrush;

        private Rectangle m_trackRectangle;

        private int RoundUp(int num, int factor)
        {
            return num + factor - 1 - (num - 1) % factor;
        }
    }
}
