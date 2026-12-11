using System;
using System.IO;
using DJMaxEditor.DJMax;
using DJMaxEditor.Editor;
using DJMaxEditor.Files;
using DJMaxEditor.Files.Tech;

namespace DJMaxEditor.Video
{
    /// <summary>
    /// Shared safe BGA discovery and offset calculation used by both the standalone
    /// BGA preview dock and the gameplay preview backdrop.
    /// </summary>
    internal static class BgaAttachmentHelper
    {
        private const double MaxBgaOffsetSeconds = 86400.0;

        public static string DiscoverBgaPath(EditorDocumentContext document)
        {
            if (document == null)
            {
                return null;
            }

            PlayerData model = document.Model;
            TechMetadata tech = model != null ? model.TechMetadata : null;
            if (tech != null && !string.IsNullOrEmpty(tech.Bga) &&
                !string.IsNullOrEmpty(document.SourcePath))
            {
                try
                {
                    string folder = Path.GetDirectoryName(document.SourcePath);
                    if (SafeChartPath.TryResolveContainedPath(folder, tech.Bga, out string candidate) &&
                        File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (Exception)
                {
                }
            }

            return BgaSourceResolver.FindForChart(document.SourcePath);
        }

        public static TimeSpan ResolveBgaOffset(PlayerData model, BgaClockMap clock)
        {
            if (clock != null && clock.HasVideoStartMarker)
            {
                return TimeSpan.Zero;
            }

            if (model == null || model.TechMetadata == null)
            {
                return TimeSpan.Zero;
            }

            double seconds = model.TechMetadata.BgaOffset;
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds == 0.0)
            {
                return TimeSpan.Zero;
            }

            if (seconds > MaxBgaOffsetSeconds)
            {
                seconds = MaxBgaOffsetSeconds;
            }
            else if (seconds < -MaxBgaOffsetSeconds)
            {
                seconds = -MaxBgaOffsetSeconds;
            }

            // TimeForVirtualTick adds Offset; positive bgaOffset must delay -> negate.
            return TimeSpan.FromSeconds(-seconds);
        }
    }
}
