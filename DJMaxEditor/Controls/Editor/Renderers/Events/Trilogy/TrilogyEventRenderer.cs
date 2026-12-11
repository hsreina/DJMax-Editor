using System.Drawing;

namespace DJMaxEditor.Controls.Editor.Renderers.Events
{
    internal class TrilogyThemeRenderer : ClassicSpriteEventRenderer
    {
        public override string GetName()
        {
            return "Trilogy";
        }

        public override void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
        }
    }
}
