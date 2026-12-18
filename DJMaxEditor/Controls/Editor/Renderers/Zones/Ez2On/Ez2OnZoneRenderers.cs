using System.Drawing;

namespace DJMaxEditor.Controls.Editor.Renderers.Zones.Ez2On
{
    internal sealed class Ez2On4kZoneRenderer : ZoneRenderer
    {
        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player1Visible, "EZ2ON 4K", 3, 6);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, Brushes.CornflowerBlue, "EZ2ON BGM (Track 22+)", 22, 63, drawLabelAtTop: true);
        }

        public override string GetName()
        {
            return "EZ2ON 4K";
        }
    }

    internal sealed class Ez2On5kZoneRenderer : ZoneRenderer
    {
        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player1Visible, "EZ2ON 5K", 3, 7);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, Brushes.CornflowerBlue, "EZ2ON BGM (Track 22+)", 22, 63, drawLabelAtTop: true);
        }

        public override string GetName()
        {
            return "EZ2ON 5K";
        }
    }

    internal sealed class Ez2On6kZoneRenderer : ZoneRenderer
    {
        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player1Visible, "EZ2ON 6K", 3, 8);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, Brushes.CornflowerBlue, "EZ2ON BGM (Track 22+)", 22, 63, drawLabelAtTop: true);
        }

        public override string GetName()
        {
            return "EZ2ON 6K";
        }
    }

    internal sealed class Ez2On8kZoneRenderer : ZoneRenderer
    {
        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "Side L", 3, 3);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player1Visible, "EZ2ON 8K Keys", 4, 9);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "Side R", 10, 10);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, Brushes.CornflowerBlue, "EZ2ON BGM (Track 22+)", 22, 63, drawLabelAtTop: true);
        }

        public override string GetName()
        {
            return "EZ2ON 8K";
        }
    }
}
