using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace DJMaxEditor.Controls.Editor.Renderers
{
    /// <summary>
    /// Authentic BEATCRAFT CYCLON unpacked PNG sprites (notes, circular stage rings,
    /// arcade HUD gauges/digits/judgements, and hit-burst flashes) loaded from
    /// <c>LocalAssets\Cyclon</c>. Shared by the editor timeline/palette and the
    /// circular real-cabinet Gameplay Preview.
    /// </summary>
    internal static class CyclonHdAssets
    {
        private static readonly object Sync = new object();
        private static bool _initialized;
        private static string _loadedRoot;
        private static readonly List<Bitmap> OwnedBitmaps = new List<Bitmap>();

        // Notes
        public static Bitmap NormalNote { get; private set; }
        public static Bitmap NormalGroove { get; private set; }
        public static Bitmap LongNote { get; private set; }
        public static Bitmap LongNoteGroove { get; private set; }
        public static Bitmap LongLine { get; private set; }
        public static Bitmap EndTail { get; private set; }
        public static Bitmap DirNote { get; private set; }
        public static Bitmap DirNoteDown { get; private set; }
        public static Bitmap DirGroove { get; private set; }
        public static Bitmap DirGuide { get; private set; }
        public static Bitmap DirGuideDown { get; private set; }
        public static Bitmap DirGuide2 { get; private set; }
        public static Bitmap RedNote { get; private set; }
        public static Bitmap RedNoteFlipped { get; private set; }
        public static Bitmap RedNoteArrow { get; private set; }
        public static Bitmap RedNoteArrowFlipped { get; private set; }
        public static Bitmap RedNoteDir { get; private set; }
        public static Bitmap RedGroove { get; private set; }
        public static Bitmap RerEnd { get; private set; }
        public static Bitmap MoveFrontLine { get; private set; }
        public static Bitmap MovePoint { get; private set; }
        public static Bitmap NoteFail { get; private set; }

        // Stage
        public static Bitmap BackHole { get; private set; }
        public static Bitmap RingBlue { get; private set; }
        public static Bitmap RingGold { get; private set; }
        public static Bitmap RingRed { get; private set; }
        public static Bitmap RingDark { get; private set; }
        public static Bitmap RingGrey { get; private set; }

        // HUD
        public static Bitmap LifeBack { get; private set; }
        public static Bitmap LifeFill { get; private set; }
        public static Bitmap FeverBack { get; private set; }
        public static Bitmap FeverFill { get; private set; }
        public static Bitmap GaugeArcGreenOutline { get; private set; }
        public static Bitmap GaugeArcRedGloss { get; private set; }
        public static Bitmap BtnExtremeBlue { get; private set; }
        public static Bitmap BtnExtremeGold { get; private set; }
        public static Bitmap BtnFeverBlue { get; private set; }
        public static Bitmap BtnFeverRed { get; private set; }
        public static Bitmap ComboArcGreen { get; private set; }
        public static Bitmap ComboArcRed { get; private set; }
        public static Bitmap RingGoldGlow { get; private set; }
        public static Bitmap RingPink { get; private set; }
        public static Bitmap RingRedThin { get; private set; }
        public static Bitmap FeverX1 { get; private set; }
        public static Bitmap FeverX2 { get; private set; }
        public static Bitmap FeverX3 { get; private set; }
        public static Bitmap FeverX4 { get; private set; }
        public static Bitmap FeverX5 { get; private set; }
        public static Bitmap Acc100Big { get; private set; }
        public static Bitmap Acc100 { get; private set; }
        public static Bitmap Acc95 { get; private set; }
        public static Bitmap Acc90 { get; private set; }
        public static Bitmap Acc70 { get; private set; }
        public static Bitmap Acc40 { get; private set; }
        public static Bitmap JudgeSuperb { get; private set; }
        public static Bitmap JudgePerfect { get; private set; }
        public static Bitmap JudgeGreat { get; private set; }
        public static Bitmap JudgeGood { get; private set; }
        public static Bitmap JudgePoor { get; private set; }
        public static Bitmap JudgeBreak { get; private set; }
        public static Bitmap LabelScore { get; private set; }
        public static Bitmap LabelScoreBlue { get; private set; }
        public static Bitmap LabelComboCyan { get; private set; }
        public static Bitmap LabelComboGreen { get; private set; }
        public static Bitmap LabelMyBest { get; private set; }
        public static Bitmap TextHausMix { get; private set; }
        public static Bitmap TextRaveUp { get; private set; }
        public static Bitmap NumCombo { get; private set; }
        public static Bitmap NumScore { get; private set; }
        public static Bitmap NumBestScore { get; private set; }

        // Hit-burst flashes
        public static Bitmap FlashCyan1 { get; private set; }
        public static Bitmap FlashCyan2 { get; private set; }
        public static Bitmap FlashGreen1 { get; private set; }
        public static Bitmap FlashGreen2 { get; private set; }

        public static string LoadedRoot
        {
            get
            {
                EnsureLoaded();
                return _loadedRoot;
            }
        }

        public static bool HasUnpackedAssets
        {
            get
            {
                EnsureLoaded();
                return NormalNote != null && LongNote != null && DirNote != null && RedNote != null;
            }
        }

        public static bool HasStageAssets
        {
            get
            {
                EnsureLoaded();
                return BackHole != null && RingBlue != null;
            }
        }

        public static void EnsureLoaded()
        {
            if (_initialized)
            {
                return;
            }
            lock (Sync)
            {
                if (_initialized)
                {
                    return;
                }
                LoadFromDirectoryLocked(ResolveDefaultAssetRoot());
                _initialized = true;
            }
        }

        internal static bool ReloadFromDirectory(string directory)
        {
            lock (Sync)
            {
                string normalized = NormalizeExistingDir(directory);
                if (_initialized && string.Equals(_loadedRoot, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return HasUnpackedAssets;
                }
                LoadFromDirectoryLocked(normalized);
                _initialized = true;
                GraphicsWrapper.ClearCache();
                return HasUnpackedAssets;
            }
        }

        internal static string ResolveDefaultAssetRoot()
        {
            foreach (string candidate in EnumerateCandidateRoots())
            {
                if (Directory.Exists(candidate) &&
                    File.Exists(Path.Combine(candidate, "Notes", "NormalNote.png")))
                {
                    return candidate;
                }
            }
            return null;
        }

        private static IEnumerable<string> EnumerateCandidateRoots()
        {
            string asmDir = null;
            try
            {
                asmDir = Path.GetDirectoryName(typeof(CyclonHdAssets).Assembly.Location);
            }
            catch (Exception)
            {
            }

            if (!string.IsNullOrWhiteSpace(asmDir))
            {
                yield return Path.Combine(asmDir, "LocalAssets", "Cyclon");
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(baseDir) &&
                !string.Equals(baseDir, asmDir, StringComparison.OrdinalIgnoreCase))
            {
                yield return Path.Combine(baseDir, "LocalAssets", "Cyclon");
            }

            // Dev / test runner fallback: walk up up to 4 parents looking for DJMaxEditor\LocalAssets\Cyclon.
            string probe = !string.IsNullOrWhiteSpace(asmDir) ? asmDir : baseDir;
            for (int depth = 0; depth < 4 && !string.IsNullOrWhiteSpace(probe); depth++)
            {
                DirectoryInfo parent = null;
                try
                {
                    parent = Directory.GetParent(probe.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
                catch (Exception)
                {
                }
                if (parent == null || !parent.Exists)
                {
                    break;
                }
                probe = parent.FullName;
                yield return Path.Combine(probe, "LocalAssets", "Cyclon");
                yield return Path.Combine(probe, "DJMaxEditor", "LocalAssets", "Cyclon");
            }
        }

        private static string NormalizeExistingDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                return null;
            }
            try
            {
                string full = Path.GetFullPath(dir);
                return Directory.Exists(full) ? full : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void LoadFromDirectoryLocked(string root)
        {
            var nextOwned = new List<Bitmap>(80);

            Bitmap Load(string sub, string name)
            {
                if (string.IsNullOrEmpty(root))
                {
                    return null;
                }
                string path = Path.Combine(root, sub, name + ".png");
                if (!File.Exists(path))
                {
                    return null;
                }
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var raw = new Bitmap(fs))
                    {
                        var pargb = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppPArgb);
                        using (Graphics g = Graphics.FromImage(pargb))
                        {
                            g.CompositingMode = CompositingMode.SourceCopy;
                            g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
                        }
                        nextOwned.Add(pargb);
                        return pargb;
                    }
                }
                catch (Exception)
                {
                    return null;
                }
            }

            Bitmap FlipX(Bitmap src)
            {
                if (src == null)
                {
                    return null;
                }
                var copy = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(copy))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImage(src, 0, 0, src.Width, src.Height);
                }
                copy.RotateFlip(RotateFlipType.RotateNoneFlipX);
                nextOwned.Add(copy);
                return copy;
            }

            // Notes
            Bitmap normalNote = Load("Notes", "NormalNote");
            Bitmap normalGroove = Load("Notes", "NormalGroove");
            Bitmap longNote = Load("Notes", "LongNote");
            Bitmap longNoteGroove = Load("Notes", "LongNoteGroove");
            Bitmap longLine = Load("Notes", "LongLine");
            Bitmap endTail = Load("Notes", "EndTail");
            Bitmap dirNote = Load("Notes", "DirNote");
            Bitmap dirNoteDown = FlipX(dirNote);
            Bitmap dirGroove = Load("Notes", "DirGroove");
            Bitmap dirGuide = Load("Notes", "DirGuide");
            Bitmap dirGuideDown = FlipX(dirGuide);
            Bitmap dirGuide2 = Load("Notes", "DirGuide2");
            Bitmap redNote = Load("Notes", "RedNote");
            Bitmap redNoteFlipped = FlipX(redNote);
            Bitmap redNoteArrow = Load("Notes", "RedNoteArrow");
            Bitmap redNoteArrowFlipped = FlipX(redNoteArrow);
            Bitmap redNoteDir = Load("Notes", "RedNoteDir");
            Bitmap redGroove = Load("Notes", "RedGroove");
            Bitmap rerEnd = Load("Notes", "RerEnd");
            Bitmap moveFrontLine = Load("Notes", "MoveFrontLine");
            Bitmap movePoint = Load("Notes", "MovePoint");
            Bitmap noteFail = Load("Notes", "NoteFail");

            // Stage
            Bitmap backHole = Load("Stage", "BackHole");
            Bitmap ringBlue = Load("Stage", "RingBlue");
            Bitmap ringGold = Load("Stage", "RingGold");
            Bitmap ringRed = Load("Stage", "RingRed");
            Bitmap ringDark = Load("Stage", "RingDark");
            Bitmap ringGrey = Load("Stage", "RingGrey");

            // HUD
            Bitmap lifeBack = Load("Hud", "LifeBack");
            Bitmap lifeFill = Load("Hud", "LifeFill");
            Bitmap feverBack = Load("Hud", "FeverBack");
            Bitmap feverFill = Load("Hud", "FeverFill");
            Bitmap gaugeArcGreenOutline = Load("Hud", "GaugeArcGreenOutline");
            Bitmap gaugeArcRedGloss = Load("Hud", "GaugeArcRedGloss");
            Bitmap btnExtremeBlue = Load("Hud", "BtnExtremeBlue");
            Bitmap btnExtremeGold = Load("Hud", "BtnExtremeGold");
            Bitmap btnFeverBlue = Load("Hud", "BtnFeverBlue");
            Bitmap btnFeverRed = Load("Hud", "BtnFeverRed");
            Bitmap comboArcGreen = Load("Hud", "ComboArcGreen");
            Bitmap comboArcRed = Load("Hud", "ComboArcRed");
            Bitmap ringGoldGlow = Load("Hud", "RingGoldGlow");
            Bitmap ringPink = Load("Hud", "RingPink");
            Bitmap ringRedThin = Load("Hud", "RingRedThin");
            Bitmap feverX1 = Load("Hud", "FeverX1");
            Bitmap feverX2 = Load("Hud", "FeverX2");
            Bitmap feverX3 = Load("Hud", "FeverX3");
            Bitmap feverX4 = Load("Hud", "FeverX4");
            Bitmap feverX5 = Load("Hud", "FeverX5");
            Bitmap acc100Big = Load("Hud", "Acc100Big");
            Bitmap acc100 = Load("Hud", "Acc100");
            Bitmap acc95 = Load("Hud", "Acc95");
            Bitmap acc90 = Load("Hud", "Acc90");
            Bitmap acc70 = Load("Hud", "Acc70");
            Bitmap acc40 = Load("Hud", "Acc40");
            Bitmap judgeSuperb = Load("Hud", "JudgeSuperb");
            Bitmap judgePerfect = Load("Hud", "JudgePerfect");
            Bitmap judgeGreat = Load("Hud", "JudgeGreat");
            Bitmap judgeGood = Load("Hud", "JudgeGood");
            Bitmap judgePoor = Load("Hud", "JudgePoor");
            Bitmap judgeBreak = Load("Hud", "JudgeBreak");
            Bitmap labelScore = Load("Hud", "LabelScore");
            Bitmap labelScoreBlue = Load("Hud", "LabelScoreBlue");
            Bitmap labelComboCyan = Load("Hud", "LabelComboCyan");
            Bitmap labelComboGreen = Load("Hud", "LabelComboGreen");
            Bitmap labelMyBest = Load("Hud", "LabelMyBest");
            Bitmap textHausMix = Load("Hud", "TextHausMix");
            Bitmap textRaveUp = Load("Hud", "TextRaveUp");
            Bitmap numCombo = Load("Hud", "NumCombo");
            Bitmap numScore = Load("Hud", "NumScore");
            Bitmap numBestScore = Load("Hud", "NumBestScore");

            // Effects
            Bitmap flashCyan1 = Load("Effects", "FlashCyan1");
            Bitmap flashCyan2 = Load("Effects", "FlashCyan2");
            Bitmap flashGreen1 = Load("Effects", "FlashGreen1");
            Bitmap flashGreen2 = Load("Effects", "FlashGreen2");

            // Commit references before disposing previous set.
            NormalNote = normalNote;
            NormalGroove = normalGroove;
            LongNote = longNote;
            LongNoteGroove = longNoteGroove;
            LongLine = longLine;
            EndTail = endTail;
            DirNote = dirNote;
            DirNoteDown = dirNoteDown;
            DirGroove = dirGroove;
            DirGuide = dirGuide;
            DirGuideDown = dirGuideDown;
            DirGuide2 = dirGuide2;
            RedNote = redNote;
            RedNoteFlipped = redNoteFlipped;
            RedNoteArrow = redNoteArrow;
            RedNoteArrowFlipped = redNoteArrowFlipped;
            RedNoteDir = redNoteDir;
            RedGroove = redGroove;
            RerEnd = rerEnd;
            MoveFrontLine = moveFrontLine;
            MovePoint = movePoint;
            NoteFail = noteFail;

            BackHole = backHole;
            RingBlue = ringBlue;
            RingGold = ringGold;
            RingRed = ringRed;
            RingDark = ringDark;
            RingGrey = ringGrey;

            LifeBack = lifeBack;
            LifeFill = lifeFill;
            FeverBack = feverBack;
            FeverFill = feverFill;
            GaugeArcGreenOutline = gaugeArcGreenOutline;
            GaugeArcRedGloss = gaugeArcRedGloss;
            BtnExtremeBlue = btnExtremeBlue;
            BtnExtremeGold = btnExtremeGold;
            BtnFeverBlue = btnFeverBlue;
            BtnFeverRed = btnFeverRed;
            ComboArcGreen = comboArcGreen;
            ComboArcRed = comboArcRed;
            RingGoldGlow = ringGoldGlow;
            RingPink = ringPink;
            RingRedThin = ringRedThin;
            FeverX1 = feverX1;
            FeverX2 = feverX2;
            FeverX3 = feverX3;
            FeverX4 = feverX4;
            FeverX5 = feverX5;
            Acc100Big = acc100Big;
            Acc100 = acc100;
            Acc95 = acc95;
            Acc90 = acc90;
            Acc70 = acc70;
            Acc40 = acc40;
            JudgeSuperb = judgeSuperb;
            JudgePerfect = judgePerfect;
            JudgeGreat = judgeGreat;
            JudgeGood = judgeGood;
            JudgePoor = judgePoor;
            JudgeBreak = judgeBreak;
            LabelScore = labelScore;
            LabelScoreBlue = labelScoreBlue;
            LabelComboCyan = labelComboCyan;
            LabelComboGreen = labelComboGreen;
            LabelMyBest = labelMyBest;
            TextHausMix = textHausMix;
            TextRaveUp = textRaveUp;
            NumCombo = numCombo;
            NumScore = numScore;
            NumBestScore = numBestScore;

            FlashCyan1 = flashCyan1;
            FlashCyan2 = flashCyan2;
            FlashGreen1 = flashGreen1;
            FlashGreen2 = flashGreen2;

            _loadedRoot = root;

            for (int i = 0; i < OwnedBitmaps.Count; i++)
            {
                OwnedBitmaps[i]?.Dispose();
            }
            OwnedBitmaps.Clear();
            OwnedBitmaps.AddRange(nextOwned);
        }
    }
}
