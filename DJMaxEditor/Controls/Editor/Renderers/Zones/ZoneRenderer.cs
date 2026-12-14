using System.Drawing;

namespace DJMaxEditor.Controls.Editor.Renderers.Zones
{
    public interface IZoneRenderer
    {
        void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds);

        string GetName();
    }

    internal abstract class ZoneRenderer : Renderer, IZoneRenderer
    {
        public abstract void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds);

        public abstract string GetName();

        protected void DrawZone(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds, Brush brush, string text, int from, int to)
        {
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, brush, text, from, to, drawLabelAtTop: false);
        }

        protected void DrawZone(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds, Brush brush, string text, int from, int to, bool drawLabelAtTop)
        {
            int lineHeight = 4;
            int vx = bounds.X;

            if (trackIndex == from)
            {
                Rectangle topLine = new Rectangle(trackX, trackY, width, lineHeight);
                topLine.Intersect(bounds);
                FillRectangle(
                    g,
                    brush,
                    topLine
                );

                if (drawLabelAtTop)
                {
                    int num2x = trackX < vx ? vx : trackX;
                    g.DrawCachedString(text, InfoFont2, brush, num2x + 40, trackY + lineHeight + 10);
                }
            }
            if (trackIndex == to)
            {
                Rectangle bottomLine = new Rectangle(trackX, trackY + height - lineHeight, width, lineHeight);
                bottomLine.Intersect(bounds);
                FillRectangle(
                    g,
                    brush,
                    bottomLine
                );

                if (!drawLabelAtTop)
                {
                    int num2x = trackX < vx ? vx : trackX;
                    g.DrawCachedString(text, InfoFont2, brush, num2x + 40, trackY + height - 50);
                }
            }
        }
    }
}
