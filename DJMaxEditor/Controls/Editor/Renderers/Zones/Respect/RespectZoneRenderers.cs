using System.Drawing;

namespace DJMaxEditor.Controls.Editor.Renderers.Zones.Respect
{
    internal sealed class Respect4bZoneRenderer : ZoneRenderer
    {
        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "Side L", 2, 2);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player1Visible, "Respect V 4B", 3, 6);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "Side R", 9, 9);
        }

        public override string GetName()
        {
            return "Respect V 4B";
        }
    }

    internal sealed class Respect5bZoneRenderer : ZoneRenderer
    {
        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "Side L", 2, 2);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player1Visible, "Respect V 5B", 3, 7);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "Side R", 9, 9);
        }

        public override string GetName()
        {
            return "Respect V 5B";
        }
    }

    internal sealed class Respect6bZoneRenderer : ZoneRenderer
    {
        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "Side L", 2, 2);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player1Visible, "Respect V 6B", 3, 8);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "Side R", 9, 9);
        }

        public override string GetName()
        {
            return "Respect V 6B";
        }
    }

    internal sealed class Respect8bZoneRenderer : ZoneRenderer
    {
        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "Side L", 2, 2);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player1Visible, "Respect V 8B Keys", 3, 8);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, CustomBrushes.Player2Visible, "Side R", 9, 9);
            DrawZone(g, trackIndex, trackX, trackY, width, height, bounds, Brushes.Crimson, "8B FX Triggers", 10, 11);
        }

        public override string GetName()
        {
            return "Respect V 8B";
        }
    }
}
