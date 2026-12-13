using System;
using System.Drawing;

namespace DJMaxEditor.Preview
{
    /// <summary>
    /// Shared per-frame paint parameters passed to pluggable gameplay playfield renderers
    /// (Technika two-way playfield and vertical scrolling VSRG playfield).
    /// </summary>
    internal readonly struct GameplayPreviewRenderContext
    {
        public GameplayPreviewRenderContext(
            Graphics graphics,
            RectangleF viewport,
            double exactNativeTick,
            Bitmap bgaFrame,
            bool showBga,
            int bgaFrameVersion = 0)
        {
            Graphics = graphics;
            Viewport = viewport;
            ExactNativeTick = exactNativeTick;
            BgaFrame = bgaFrame;
            ShowBga = showBga;
            BgaFrameVersion = bgaFrameVersion;
        }

        public Graphics Graphics { get; }
        public RectangleF Viewport { get; }
        public double ExactNativeTick { get; }
        public Bitmap BgaFrame { get; }
        public bool ShowBga { get; }
        public int BgaFrameVersion { get; }
    }

    /// <summary>
    /// Common contract for read-only gameplay playfield visualizers hosted by
    /// <see cref="GameplayPreviewControl"/>.
    /// </summary>
    internal interface IGameplayPlayfieldRenderer : IDisposable
    {
        string StatusSummary { get; }
        void Paint(in GameplayPreviewRenderContext context);
    }
}
