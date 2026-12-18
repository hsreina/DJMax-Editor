using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using Newtonsoft.Json.Linq;

namespace DJMaxEditor.Preview
{
    /// <summary>
    /// Catalog descriptor for a Technika playfield stage theme (built-in Studio Default,
    /// or unpacked Technika 1 / 2 / 3 / Q stage theme packs under LocalAssets\TechnikaThemes).
    /// </summary>
    public sealed class TechnikaStageThemeDescriptor
    {
        public const string DefaultId = "default";
        public const string DefaultPopId = "Technika3";

        public static readonly TechnikaStageThemeDescriptor Default =
            new TechnikaStageThemeDescriptor(DefaultId, "STUDIO DEFAULT", null);

        public TechnikaStageThemeDescriptor(string id, string displayName, string directoryPath)
        {
            Id = string.IsNullOrWhiteSpace(id) ? DefaultId : id;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Id : displayName;
            DirectoryPath = string.IsNullOrWhiteSpace(directoryPath) ? null : directoryPath;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public string DirectoryPath { get; }
        public bool IsDefault => string.Equals(Id, DefaultId, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(DirectoryPath);

        public override string ToString()
        {
            return DisplayName;
        }
    }

    /// <summary>
    /// Discovers Technika stage theme packs placed under <c>&lt;exe&gt;\LocalAssets\TechnikaThemes</c>.
    /// </summary>
    public static class TechnikaStageThemeCatalog
    {
        public static IList<TechnikaStageThemeDescriptor> Build()
        {
            return Build(DefaultLocalAssetsDirectory());
        }

        private static bool IsTechnika3StageThemeId(string id)
        {
            return !string.IsNullOrWhiteSpace(id) &&
                id.StartsWith("Technika3", StringComparison.OrdinalIgnoreCase);
        }

        internal static IList<TechnikaStageThemeDescriptor> Build(string localAssetsDirectory)
        {
            var list = new List<TechnikaStageThemeDescriptor>();

            if (string.IsNullOrWhiteSpace(localAssetsDirectory))
            {
                list.Add(TechnikaStageThemeDescriptor.Default);
                return list;
            }

            string themesRoot = Path.Combine(localAssetsDirectory, "TechnikaThemes");
            if (!Directory.Exists(themesRoot))
            {
                list.Add(TechnikaStageThemeDescriptor.Default);
                return list;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                TechnikaStageThemeDescriptor.DefaultId
            };

            string catalogPath = Path.Combine(themesRoot, "catalog.json");
            if (File.Exists(catalogPath))
            {
                try
                {
                    JObject root = JObject.Parse(File.ReadAllText(catalogPath));
                    JArray themes = root["themes"] as JArray;
                    if (themes != null)
                    {
                        foreach (JToken token in themes)
                        {
                            JObject item = token as JObject;
                            if (item == null) continue;
                            string id = (string)item["id"];
                            string displayName = (string)item["displayName"];
                            string relPath = (string)item["path"];
                            if (!IsTechnika3StageThemeId(id) || seen.Contains(id)) continue;

                            string candidateRel = string.IsNullOrWhiteSpace(relPath) ? id : relPath;
                            string dir;
                            if (!Files.SafeChartPath.TryResolveContainedPath(themesRoot, candidateRel, out dir)) continue;
                            if (!Directory.Exists(dir)) continue;

                            seen.Add(id);
                            list.Add(new TechnikaStageThemeDescriptor(
                                id,
                                string.IsNullOrWhiteSpace(displayName) ? id : displayName,
                                dir));
                        }
                    }
                }
                catch (Exception)
                {
                    // Fall through to folder scan if catalog.json is malformed.
                }
            }

            try
            {
                string[] dirs = Directory.GetDirectories(themesRoot);
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                foreach (string dir in dirs)
                {
                    string folderName = Path.GetFileName(dir);
                    if (string.IsNullOrWhiteSpace(folderName) || seen.Contains(folderName))
                    {
                        continue;
                    }
                    string manifestPath = Path.Combine(dir, "theme.json");
                    if (!File.Exists(manifestPath))
                    {
                        continue;
                    }
                    string displayName = folderName;
                    try
                    {
                        JObject meta = JObject.Parse(File.ReadAllText(manifestPath));
                        string idFromMeta = (string)meta["id"];
                        string nameFromMeta = (string)meta["displayName"];
                        if (!string.IsNullOrWhiteSpace(idFromMeta))
                        {
                            folderName = idFromMeta;
                        }
                        if (!string.IsNullOrWhiteSpace(nameFromMeta))
                        {
                            displayName = nameFromMeta;
                        }
                    }
                    catch (Exception)
                    {
                    }
                    if (IsTechnika3StageThemeId(folderName) && !seen.Contains(folderName))
                    {
                        seen.Add(folderName);
                        list.Add(new TechnikaStageThemeDescriptor(
                            folderName, displayName, Path.GetFullPath(dir)));
                    }
                }
            }
            catch (Exception)
            {
            }

            if (list.Count == 0)
            {
                list.Add(TechnikaStageThemeDescriptor.Default);
            }

            return list;
        }

        public static TechnikaStageThemeDescriptor Resolve(
            string id,
            IList<TechnikaStageThemeDescriptor> catalog = null)
        {
            IList<TechnikaStageThemeDescriptor> items = catalog ?? Build();
            if (!string.IsNullOrWhiteSpace(id))
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (string.Equals(items[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    {
                        return items[i];
                    }
                }
            }
            // Prefer Technika 3 (Pop) as the default stage theme whenever available.
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i].Id, TechnikaStageThemeDescriptor.DefaultPopId, StringComparison.OrdinalIgnoreCase))
                {
                    return items[i];
                }
            }
            if (items.Count > 0)
            {
                return items[0];
            }
            return TechnikaStageThemeDescriptor.Default;
        }

        internal static string DefaultLocalAssetsDirectory()
        {
            string dir = Path.GetDirectoryName(typeof(TechnikaStageThemeCatalog).Assembly.Location);
            if (string.IsNullOrWhiteSpace(dir))
            {
                dir = AppDomain.CurrentDomain.BaseDirectory;
            }
            return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, "LocalAssets");
        }
    }

    /// <summary>
    /// Loaded bitmap &amp; palette assets for an active Technika stage theme (scanline textures,
    /// arcade header plate, gauges, countdown digits, and field colors). Safe to dispose at any time.
    /// </summary>
    internal sealed class TechnikaStageTheme : IDisposable
    {
        private bool _disposed;

        private TechnikaStageTheme(string id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
            ScanlineLeadingEdgeFraction = 0.84;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public string ModeLabel { get; private set; }
        public bool IsTechnika3Arcade { get; private set; }

        public Color AccentColor { get; private set; }
        public Color SecondaryColor { get; private set; }
        public Color BackdropColor { get; private set; }
        public Color FieldUpperColor { get; private set; }
        public Color FieldLowerColor { get; private set; }
        public Color DividerColor { get; private set; }

        public Bitmap TopBg { get; private set; }
        public Bitmap ScanlineForward { get; private set; }
        public Bitmap ScanlineReverse { get; private set; }
        public Bitmap ScanlineShineForward { get; private set; }
        public Bitmap ScanlineShineReverse { get; private set; }
        public Bitmap[] ScanlineShineFrames { get; private set; }
        public double ScanlineLeadingEdgeFraction { get; private set; }

        public Bitmap Count1 { get; private set; }
        public Bitmap Count2 { get; private set; }
        public Bitmap Count3 { get; private set; }

        public Bitmap EnergyBar { get; private set; }
        public Bitmap EnergyGlow { get; private set; }
        public Bitmap FeverBg { get; private set; }
        public Bitmap FeverBar { get; private set; }

        public Bitmap[] GrooveBarFrames { get; private set; }
        public Bitmap[] SidebarFrames { get; private set; }
        public Bitmap FeverButton { get; private set; }
        public Bitmap FeverTextOff { get; private set; }
        public Bitmap FeverTextOn { get; private set; }
        public Bitmap[] ScoreHudDigits { get; private set; }
        public Bitmap[] ComboHudDigits { get; private set; }
        public Bitmap JudgeMax { get; private set; }
        public Bitmap JudgeFeverMax { get; private set; }
        public Bitmap[] ComboDigits { get; private set; }

        public bool HasHeaderArt => TopBg != null;
        public bool HasAnimatedSidebars => SidebarFrames != null && SidebarFrames.Length > 0;
        public bool HasJudgementArt => JudgeMax != null;
        public bool HasComboArt => ComboDigits != null && ComboDigits.Length == 10 && ComboDigits[0] != null;

        public Bitmap CountdownFor(int number)
        {
            switch (number)
            {
                case 1: return Count1;
                case 2: return Count2;
                case 3: return Count3;
                default: return null;
            }
        }

        /// <summary>
        /// Loads a stage theme from disk. Returns null for <see cref="TechnikaStageThemeDescriptor.Default"/>
        /// or when the directory does not exist.
        /// </summary>
        public static TechnikaStageTheme Load(TechnikaStageThemeDescriptor descriptor)
        {
            if (descriptor == null || descriptor.IsDefault || string.IsNullOrWhiteSpace(descriptor.DirectoryPath))
            {
                return null;
            }
            if (!Directory.Exists(descriptor.DirectoryPath))
            {
                return null;
            }

            TechnikaPlayfieldTheme fallback = TechnikaPlayfieldTheme.Default;
            var theme = new TechnikaStageTheme(descriptor.Id, descriptor.DisplayName)
            {
                AccentColor = Color.FromArgb(0x36, 0xD5, 0xFF),
                SecondaryColor = Color.FromArgb(0xFF, 0xB8, 0x4D),
                BackdropColor = fallback.Backdrop,
                FieldUpperColor = fallback.FieldUpper,
                FieldLowerColor = fallback.FieldLower,
                DividerColor = fallback.DividerCore
            };

            string dir = descriptor.DirectoryPath;
            JObject filesObj = null;
            string manifestPath = Path.Combine(dir, "theme.json");
            if (File.Exists(manifestPath))
            {
                try
                {
                    JObject root = JObject.Parse(File.ReadAllText(manifestPath));
                    theme.AccentColor = ParseHex((string)root["accentColor"], theme.AccentColor);
                    theme.SecondaryColor = ParseHex((string)root["secondaryColor"], theme.SecondaryColor);
                    theme.BackdropColor = ParseHex((string)root["backdropColor"], theme.BackdropColor);
                    theme.FieldUpperColor = ParseHex((string)root["fieldUpperColor"], theme.FieldUpperColor);
                    theme.FieldLowerColor = ParseHex((string)root["fieldLowerColor"], theme.FieldLowerColor);
                    theme.DividerColor = ParseHex((string)root["dividerColor"], theme.DividerColor);
                    theme.ModeLabel = (string)root["modeLabel"] ?? string.Empty;
                    theme.IsTechnika3Arcade = root["isTechnika3Arcade"] != null && (bool)root["isTechnika3Arcade"];
                    filesObj = root["files"] as JObject;
                }
                catch (Exception)
                {
                }
            }

            theme.TopBg = LoadBitmapFromMap(dir, filesObj, "topBg", "top_bg.png");
            theme.ScanlineForward = LoadBitmapFromMap(dir, filesObj, "scanlineBlue", "scanline_blue.png");
            if (theme.ScanlineForward != null)
            {
                theme.ScanlineLeadingEdgeFraction = MeasureScanlineLeadingEdge(theme.ScanlineForward);
                theme.ScanlineReverse = CloneFlippedX(theme.ScanlineForward);
            }
            theme.ScanlineShineForward = LoadBitmapFromMap(dir, filesObj, "scanlineShine", "scanline_shine.png");
            if (theme.ScanlineShineForward != null)
            {
                theme.ScanlineShineReverse = CloneFlippedX(theme.ScanlineShineForward);
            }

            theme.Count1 = LoadBitmapFromMap(dir, filesObj, "count1", "count_1.png");
            theme.Count2 = LoadBitmapFromMap(dir, filesObj, "count2", "count_2.png");
            theme.Count3 = LoadBitmapFromMap(dir, filesObj, "count3", "count_3.png");

            theme.EnergyBar = LoadBitmapFromMap(dir, filesObj, "energyBar", "energy_bar.png");
            theme.EnergyGlow = LoadBitmapFromMap(dir, filesObj, "energyGlow", "energy_glow.png");
            theme.FeverBg = LoadBitmapFromMap(dir, filesObj, "feverBg", "fever_bg.png");
            theme.FeverBar = LoadBitmapFromMap(dir, filesObj, "feverBar", "fever_bar.png");

            theme.GrooveBarFrames = LoadVerticalStrip(Path.Combine(dir, "groove_bar.png"), 18);
            theme.SidebarFrames = LoadHorizontalStrip(Path.Combine(dir, "sidebar_strip.png"), 10);
            theme.ScanlineShineFrames = LoadHorizontalStrip(Path.Combine(dir, "scanline_shine_strip.png"), 10);
            theme.FeverButton = LoadBitmapUnpinned(Path.Combine(dir, "fever_btn.png"));
            theme.FeverTextOff = LoadBitmapUnpinned(Path.Combine(dir, "fever_text_off.png"));
            theme.FeverTextOn = LoadBitmapUnpinned(Path.Combine(dir, "fever_text_on.png"));
            theme.ScoreHudDigits = LoadDigitSet(dir, "score");
            theme.ComboHudDigits = LoadDigitSet(dir, "hcombo");
            theme.JudgeMax = LoadBitmapUnpinned(Path.Combine(dir, "judge_max.png"));
            theme.JudgeFeverMax = LoadBitmapUnpinned(Path.Combine(dir, "judge_fever_max.png"));
            theme.ComboDigits = LoadDigitSet(dir, "combo");

            return theme;
        }

        private static Bitmap[] LoadVerticalStrip(string path, int frameCount)
        {
            using (Bitmap sheet = LoadBitmapUnpinned(path))
            {
                if (sheet == null || frameCount <= 0 || sheet.Height < frameCount)
                {
                    return null;
                }
                int fh = sheet.Height / frameCount;
                if (fh <= 0) return null;
                var frames = new Bitmap[frameCount];
                try
                {
                    for (int i = 0; i < frameCount; i++)
                    {
                        var cell = new Bitmap(sheet.Width, fh, PixelFormat.Format32bppPArgb);
                        try
                        {
                            using (Graphics g = Graphics.FromImage(cell))
                            {
                                g.DrawImage(sheet, new Rectangle(0, 0, sheet.Width, fh),
                                    0, i * fh, sheet.Width, fh, GraphicsUnit.Pixel);
                            }
                        }
                        catch
                        {
                            cell.Dispose();
                            throw;
                        }
                        frames[i] = cell;
                    }
                    return frames;
                }
                catch
                {
                    for (int i = 0; i < frames.Length; i++)
                    {
                        frames[i]?.Dispose();
                    }
                    return null;
                }
            }
        }

        private static Bitmap[] LoadHorizontalStrip(string path, int frameCount)
        {
            using (Bitmap sheet = LoadBitmapUnpinned(path))
            {
                if (sheet == null || frameCount <= 0 || sheet.Width < frameCount)
                {
                    return null;
                }
                int fw = sheet.Width / frameCount;
                if (fw <= 0) return null;
                var frames = new Bitmap[frameCount];
                try
                {
                    for (int i = 0; i < frameCount; i++)
                    {
                        var cell = new Bitmap(fw, sheet.Height, PixelFormat.Format32bppPArgb);
                        try
                        {
                            using (Graphics g = Graphics.FromImage(cell))
                            {
                                g.DrawImage(sheet, new Rectangle(0, 0, fw, sheet.Height),
                                    i * fw, 0, fw, sheet.Height, GraphicsUnit.Pixel);
                            }
                        }
                        catch
                        {
                            cell.Dispose();
                            throw;
                        }
                        frames[i] = cell;
                    }
                    return frames;
                }
                catch
                {
                    for (int i = 0; i < frames.Length; i++)
                    {
                        frames[i]?.Dispose();
                    }
                    return null;
                }
            }
        }

        private static Bitmap[] LoadDigitSet(string dir, string prefix)
        {
            var digits = new Bitmap[10];
            bool any = false;
            for (int d = 0; d < 10; d++)
            {
                digits[d] = LoadBitmapUnpinned(Path.Combine(dir, prefix + "_" + d + ".png"));
                if (digits[d] != null) any = true;
            }
            if (!any)
            {
                return null;
            }
            return digits;
        }

        private static Bitmap LoadBitmapFromMap(
            string dir,
            JObject filesObj,
            string key,
            string fallbackFileName)
        {
            string rel = filesObj != null ? (string)filesObj[key] : null;
            if (string.IsNullOrWhiteSpace(rel))
            {
                rel = fallbackFileName;
            }
            string fullPath;
            if (!Files.SafeChartPath.TryResolveContainedPath(dir, rel, out fullPath))
            {
                return null;
            }
            return LoadBitmapUnpinned(fullPath);
        }

        internal static Bitmap LoadBitmapUnpinned(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }
            Bitmap bmp = null;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (Image raw = Image.FromStream(fs, false, false))
                {
                    bmp = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppPArgb);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
                    }
                    Bitmap result = bmp;
                    bmp = null;
                    return result;
                }
            }
            catch (Exception)
            {
                bmp?.Dispose();
                return null;
            }
        }

        private static Bitmap CloneFlippedX(Bitmap source)
        {
            if (source == null) return null;
            var clone = (Bitmap)source.Clone();
            clone.RotateFlip(RotateFlipType.RotateNoneFlipX);
            return clone;
        }

        private static double MeasureScanlineLeadingEdge(Bitmap bitmap)
        {
            if (bitmap == null || bitmap.Width < 2 || bitmap.Height < 1)
            {
                return 0.84;
            }
            int midY = bitmap.Height / 2;
            int peakX = (int)(bitmap.Width * 0.84);
            double bestScore = -1.0;
            for (int x = 0; x < bitmap.Width; x++)
            {
                Color c = bitmap.GetPixel(x, midY);
                double score = ((c.R + c.G + c.B) / 3.0) * (c.A / 255.0);
                if (score > bestScore)
                {
                    bestScore = score;
                    peakX = x;
                }
            }
            double frac = (peakX + 0.5) / bitmap.Width;
            return Math.Max(0.15, Math.Min(0.95, frac));
        }

        internal static Color ParseHex(string hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex))
            {
                return fallback;
            }
            string s = hex.Trim();
            if (s.StartsWith("#", StringComparison.Ordinal))
            {
                s = s.Substring(1);
            }
            uint val;
            if (s.Length == 6 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val))
            {
                return Color.FromArgb(
                    255,
                    (int)((val >> 16) & 0xFF),
                    (int)((val >> 8) & 0xFF),
                    (int)(val & 0xFF));
            }
            if (s.Length == 8 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val))
            {
                return Color.FromArgb(
                    (int)((val >> 24) & 0xFF),
                    (int)((val >> 16) & 0xFF),
                    (int)((val >> 8) & 0xFF),
                    (int)(val & 0xFF));
            }
            return fallback;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DisposeImage(TopBg); TopBg = null;
            DisposeImage(ScanlineForward); ScanlineForward = null;
            DisposeImage(ScanlineReverse); ScanlineReverse = null;
            DisposeImage(ScanlineShineForward); ScanlineShineForward = null;
            DisposeImage(ScanlineShineReverse); ScanlineShineReverse = null;
            DisposeImage(Count1); Count1 = null;
            DisposeImage(Count2); Count2 = null;
            DisposeImage(Count3); Count3 = null;
            DisposeImage(EnergyBar); EnergyBar = null;
            DisposeImage(EnergyGlow); EnergyGlow = null;
            DisposeImage(FeverBg); FeverBg = null;
            DisposeImage(FeverBar); FeverBar = null;
            DisposeImageArray(GrooveBarFrames); GrooveBarFrames = null;
            DisposeImageArray(SidebarFrames); SidebarFrames = null;
            DisposeImageArray(ScanlineShineFrames); ScanlineShineFrames = null;
            DisposeImage(FeverButton); FeverButton = null;
            DisposeImage(FeverTextOff); FeverTextOff = null;
            DisposeImage(FeverTextOn); FeverTextOn = null;
            DisposeImageArray(ScoreHudDigits); ScoreHudDigits = null;
            DisposeImageArray(ComboHudDigits); ComboHudDigits = null;
            DisposeImage(JudgeMax); JudgeMax = null;
            DisposeImage(JudgeFeverMax); JudgeFeverMax = null;
            DisposeImageArray(ComboDigits); ComboDigits = null;
        }

        private static void DisposeImage(Image img)
        {
            if (img != null) img.Dispose();
        }

        private static void DisposeImageArray(Bitmap[] arr)
        {
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] != null) arr[i].Dispose();
            }
        }
    }
}
