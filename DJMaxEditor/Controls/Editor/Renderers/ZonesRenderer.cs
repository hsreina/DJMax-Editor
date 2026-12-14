using DJMaxEditor.Controls.Editor.Renderers.Zones;
using DJMaxEditor.Controls.Editor.Renderers.Zones.Cyclon;
using DJMaxEditor.Controls.Editor.Renderers.Zones.Ez2On;
using DJMaxEditor.Controls.Editor.Renderers.Zones.Null;
using DJMaxEditor.Controls.Editor.Renderers.Zones.Respect;
using DJMaxEditor.Controls.Editor.Renderers.Zones.Technika;
using DJMaxEditor.Controls.Editor.Renderers.Zones.Trilogy;
using DJMaxEditor.DJMax;
using DJMaxEditor.Files.FormatDetection;
using DJMaxEditor.Modes;
using DJMaxEditor.Preview;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace DJMaxEditor.Controls.Editor.Renderers
{
    internal class ZonesRenderer
    {
        private IList<IZoneRenderer> m_zones;

        public IEnumerable<IZoneRenderer> Themes
        {
            get
            {
                return m_zones;
            }
        }

        public IZoneRenderer Theme
        {
            get
            {
                return m_theme;
            }

            set
            {
                if (null == value)
                {
                    return;
                }
                m_theme = value;
            }
        }

        public ZonesRenderer()
        {
            m_zones = new List<IZoneRenderer>();
            RegisterZonesRenderers();
            m_theme = m_zones.FirstOrDefault();
        }

        public void DrawZones(GraphicsWrapper g, int trackIndex, int trackX, int trackY, int width, int height, Rectangle bounds)
        {
            m_theme.DrawZones(g, trackIndex, trackX, trackY, width, height, bounds);
        }

        private IZoneRenderer m_theme;

        private void RegisterZonesRenderers()
        {
            m_zones.Add(new NullZoneRenderer());
            m_zones.Add(new CyclonZoneRenderer());
            m_zones.Add(new TechnikaZoneRenderer());
            m_zones.Add(new Respect4bZoneRenderer());
            m_zones.Add(new Respect5bZoneRenderer());
            m_zones.Add(new Respect6bZoneRenderer());
            m_zones.Add(new Respect8bZoneRenderer());
            m_zones.Add(new Ez2On4kZoneRenderer());
            m_zones.Add(new Ez2On5kZoneRenderer());
            m_zones.Add(new Ez2On6kZoneRenderer());
            m_zones.Add(new Ez2On8kZoneRenderer());
            m_zones.Add(new Trilogy4kZoneRenderer());
            m_zones.Add(new Trilogy5kZoneRenderer());
            m_zones.Add(new Trilogy6kZoneRenderer());
            m_zones.Add(new Trilogy7kZoneRenderer());
            m_zones.Add(new Trilogy8kZoneRenderer());
        }

        /// <summary>
        /// Resolves the best-fitting Lane Guide (zone overlay) theme name for an opened chart
        /// based on format, track layout, and key count (Respect V 4B/5B/6B/8B, EZ2ON 4K/5K/6K/8K,
        /// Technika, Trilogy 4-8K, Cyclon, or Default for BMS/generic charts).
        /// </summary>
        public static string ResolveAutoZoneName(PlayerData model)
        {
            if (model == null)
            {
                return "Default";
            }

            if (model.SourceFormat == ChartFormat.CyclonXml)
            {
                return "Cyclon";
            }

            if (model.SourceFormat == ChartFormat.TechmaniaTrack)
            {
                return "Technika";
            }

            if (model.SourceFormat == ChartFormat.BmsClassic)
            {
                return "Default";
            }

            if (model.SourceFormat == ChartFormat.Ez2OnEzff)
            {
                VsrgModeProfile profile = VsrgModeResolver.Resolve(model, VsrgGameStyle.Ez2OnReboot);
                switch (profile.KeyCount)
                {
                    case 4: return "EZ2ON 4K";
                    case 5: return "EZ2ON 5K";
                    case 6: return "EZ2ON 6K";
                    default: return "EZ2ON 8K";
                }
            }

            if (VsrgModeResolver.IsRespectVVsrgChart(model))
            {
                VsrgModeProfile profile = VsrgModeResolver.Resolve(model, VsrgGameStyle.DjmaxRespectV);
                switch (profile.KeyCount)
                {
                    case 4: return "Respect V 4B";
                    case 5: return "Respect V 5B";
                    case 6: return "Respect V 6B";
                    default: return "Respect V 8B";
                }
            }

            if (model.SourceFormat == ChartFormat.TrailerRespectV)
            {
                // Non-VSRG TrailerRespectV (.bytes) charts are Technika Q charts.
                return "Technika";
            }

            if (model.SourceFormat == ChartFormat.PtffDecrypted ||
                model.SourceFormat == ChartFormat.PtffEncryptedTechnika)
            {
                if (VsrgModeResolver.IsTrilogyPtffChart(model))
                {
                    int k = VsrgModeResolver.DetectTrilogyKeyCount(model);
                    if (k <= 4) return "Trilogy 4 keys";
                    if (k == 5) return "Trilogy 5 keys";
                    if (k == 6) return "Trilogy 6 keys";
                    if (k == 7) return "Trilogy 7 keys";
                    return "Trilogy 8 keys";
                }
                return "Technika";
            }

            return "Default";
        }
    }
}
