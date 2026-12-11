using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;

namespace DJMaxEditor.Controls.Editor.Renderers
{
    /// <summary>
    /// Authentic DJMAX TECHNIKA 3 note sprites for the editor timeline and palette,
    /// backed by embedded Technika 3 pop/0 sheets by default and dynamically switchable
    /// to any unpacked Technika 3 skin folder selected in Gameplay Preview.
    /// </summary>
    internal static class TechnikaHdAssets
    {
        private const string Technika3ResourcePrefix = "DJMaxEditor.Technika3.";
        private const int ArcadeStripFrames = 10;

        private static readonly Bitmap DefaultBasic = LoadEmbeddedFrame0("Note_Basic");
        private static readonly Bitmap DefaultLongHead = LoadEmbeddedFrame0("longnote");
        private static readonly Bitmap DefaultPressHead = LoadEmbeddedFrame0("notepressstart");
        private static readonly Bitmap DefaultPressEnd = LoadEmbeddedFrame0("notepressnote");
        private static readonly Bitmap DefaultPressLine = LoadEmbeddedFrame0("notepressline");
        private static readonly Bitmap DefaultRepeatHead = LoadEmbeddedFrame0("noterepeat");
        private static readonly Bitmap DefaultRepeatTail = LoadEmbeddedFrame0("repeattail");
        private static readonly Bitmap DefaultRepeatLine = LoadEmbeddedFrame0("noterepeatline");
        private static readonly Bitmap DefaultRepeatHoldLine = LoadEmbeddedFrame0("long_note_line");
        private static readonly Bitmap DefaultRepeatHoldEnd = LoadEmbeddedFrame0("long_note_end");
        private static readonly Bitmap DefaultHoldHead = LoadEmbeddedFrame0("longnotehold");
        private static readonly Bitmap DefaultHoldGauge = LoadEmbeddedFrame0("longholdgauge");
        private static readonly Bitmap DefaultHoldEnd = LoadEmbeddedFrame0("line_nor_end");
        private static readonly Bitmap DefaultDragBody = LoadEmbeddedFrame0("longnoteline");

        private static readonly List<Bitmap> CustomOwnedBitmaps = new List<Bitmap>();
        private static string _activeSpriteDirectory;

        public static event EventHandler AssetsChanged;

        public static string ActiveSpriteDirectory => _activeSpriteDirectory;

        public static Bitmap Basic { get; private set; } = DefaultBasic;
        public static Bitmap LongHead { get; private set; } = DefaultLongHead;
        public static Bitmap PressHead { get; private set; } = DefaultPressHead;
        public static Bitmap PressEnd { get; private set; } = DefaultPressEnd;
        public static Bitmap PressLine { get; private set; } = DefaultPressLine;
        public static Bitmap RepeatHead { get; private set; } = DefaultRepeatHead;
        public static Bitmap RepeatTail { get; private set; } = DefaultRepeatTail;
        public static Bitmap RepeatLine { get; private set; } = DefaultRepeatLine;
        public static Bitmap RepeatHoldLine { get; private set; } = DefaultRepeatHoldLine;
        public static Bitmap RepeatHoldEnd { get; private set; } = DefaultRepeatHoldEnd;
        public static Bitmap HoldHead { get; private set; } = DefaultHoldHead;
        public static Bitmap HoldGauge { get; private set; } = DefaultHoldGauge;
        public static Bitmap HoldEnd { get; private set; } = DefaultHoldEnd;
        public static Bitmap DragBody { get; private set; } = DefaultDragBody;
        public static Bitmap LongBody => DragBody;

        /// <summary>
        /// Loads the full 10-frame animated Technika 3 pop/0 sprite strip embedded in this
        /// assembly (caller owns the returned Bitmap), used by Gameplay Preview's PACKAGED
        /// sprite set so preview and editor share identical authentic Technika 3 art.
        /// </summary>
        internal static Bitmap LoadEmbeddedSheet(string baseName)
        {
            if (string.IsNullOrWhiteSpace(baseName))
            {
                return null;
            }
            Assembly assembly = typeof(TechnikaHdAssets).Assembly;
            using (Stream stream = assembly.GetManifestResourceStream(Technika3ResourcePrefix + baseName + ".png"))
            {
                if (stream == null)
                {
                    return null;
                }
                using (var temp = new Bitmap(stream))
                {
                    return new Bitmap(temp);
                }
            }
        }

        /// <summary>
        /// Switches the editor's Technika note art to frame 0 of the PNG strips inside
        /// <paramref name="noteRoot"/> (e.g. <c>MainGame\note\pop\3</c>). Passing null or
        /// an empty/missing directory resets to the built-in Technika 3 pop/0 set.
        /// </summary>
        public static bool ApplySpriteDirectory(string noteRoot)
        {
            string normalized = null;
            if (!string.IsNullOrWhiteSpace(noteRoot) && Directory.Exists(noteRoot))
            {
                try
                {
                    normalized = Path.GetFullPath(noteRoot);
                }
                catch
                {
                    normalized = null;
                }
            }

            if (string.Equals(_activeSpriteDirectory, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var nextOwned = new List<Bitmap>();
            Bitmap nextBasic = LoadLocalOrDefault(normalized, "Note_Basic", DefaultBasic, nextOwned);
            Bitmap nextLongHead = LoadLocalOrDefault(normalized, "longnote", DefaultLongHead, nextOwned);
            Bitmap nextPressHead = LoadLocalOrDefault(normalized, "notepressstart", DefaultPressHead, nextOwned);
            Bitmap nextPressEnd = LoadLocalOrDefault(normalized, "notepressnote", DefaultPressEnd, nextOwned);
            Bitmap nextPressLine = LoadLocalOrDefault(normalized, "notepressline", DefaultPressLine, nextOwned);
            Bitmap nextRepeatHead = LoadLocalOrDefault(normalized, "noterepeat", DefaultRepeatHead, nextOwned);
            Bitmap nextRepeatTail = LoadLocalOrDefault(normalized, "repeattail", DefaultRepeatTail, nextOwned);
            Bitmap nextRepeatLine = LoadLocalOrDefault(normalized, "noterepeatline", DefaultRepeatLine, nextOwned);
            Bitmap nextRepeatHoldLine = LoadLocalOrDefault(normalized, "long_note_line", DefaultRepeatHoldLine, nextOwned);
            Bitmap nextRepeatHoldEnd = LoadLocalOrDefault(normalized, "long_note_end", DefaultRepeatHoldEnd, nextOwned);
            Bitmap nextHoldHead = LoadLocalOrDefault(normalized, "longnotehold", DefaultHoldHead, nextOwned);
            Bitmap nextHoldGauge = LoadLocalOrDefault(normalized, "longholdgauge", DefaultHoldGauge, nextOwned);
            Bitmap nextHoldEnd = LoadLocalOrDefault(normalized, "line_nor_end", DefaultHoldEnd, nextOwned);
            Bitmap nextDragBody = LoadLocalOrDefault(normalized, "longnoteline", DefaultDragBody, nextOwned);

            GraphicsWrapper.ClearCache();

            Basic = nextBasic;
            LongHead = nextLongHead;
            PressHead = nextPressHead;
            PressEnd = nextPressEnd;
            PressLine = nextPressLine;
            RepeatHead = nextRepeatHead;
            RepeatTail = nextRepeatTail;
            RepeatLine = nextRepeatLine;
            RepeatHoldLine = nextRepeatHoldLine;
            RepeatHoldEnd = nextRepeatHoldEnd;
            HoldHead = nextHoldHead;
            HoldGauge = nextHoldGauge;
            HoldEnd = nextHoldEnd;
            DragBody = nextDragBody;
            _activeSpriteDirectory = normalized;

            for (int i = 0; i < CustomOwnedBitmaps.Count; i++)
            {
                CustomOwnedBitmaps[i]?.Dispose();
            }
            CustomOwnedBitmaps.Clear();
            CustomOwnedBitmaps.AddRange(nextOwned);

            AssetsChanged?.Invoke(null, EventArgs.Empty);
            return true;
        }

        private static Bitmap LoadLocalOrDefault(
            string directory,
            string baseName,
            Bitmap fallback,
            List<Bitmap> ownedList)
        {
            if (string.IsNullOrEmpty(directory))
            {
                return fallback;
            }

            string path = Path.Combine(directory, baseName + ".png");
            if (!File.Exists(path))
            {
                return fallback;
            }

            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var raw = new Bitmap(stream))
                {
                    Bitmap frame0 = ExtractFirstFramePArgb(raw);
                    if (frame0 != null)
                    {
                        ownedList.Add(frame0);
                        return frame0;
                    }
                }
            }
            catch
            {
            }

            return fallback;
        }

        private static Bitmap LoadEmbeddedFrame0(string baseName)
        {
            using (Bitmap sheet = LoadEmbeddedSheet(baseName))
            {
                if (sheet == null)
                {
                    return null;
                }
                return ExtractFirstFramePArgb(sheet);
            }
        }

        private static Bitmap ExtractFirstFramePArgb(Bitmap sheet)
        {
            if (sheet == null || sheet.Width <= 0 || sheet.Height <= 0)
            {
                return null;
            }

            int width = sheet.Width;
            int height = sheet.Height;
            int frameWidth = width;
            if (width != height)
            {
                if (width % ArcadeStripFrames == 0 && (width / ArcadeStripFrames) <= height)
                {
                    frameWidth = width / ArcadeStripFrames;
                }
                else if (width % height == 0)
                {
                    frameWidth = height;
                }
            }

            var frame = new Bitmap(frameWidth, height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(frame))
            {
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                g.DrawImage(
                    sheet,
                    new Rectangle(0, 0, frameWidth, height),
                    new Rectangle(0, 0, frameWidth, height),
                    GraphicsUnit.Pixel);
            }
            return frame;
        }
    }
}
