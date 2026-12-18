using System;
using System.Collections.Generic;
using System.IO;
using DJMaxEditor.Modes;
using Newtonsoft.Json.Linq;

namespace DJMaxEditor.Preview
{
    public enum RespectVSkinKind
    {
        Gear = 0,
        Note = 1,
        Coolbomb = 2,
        Judgement = 3,
        Combo = 4
    }

    /// <summary>
    /// Catalog entry for one Respect V skin component (Gear, Note, Coolbomb, Judgement, or Combo).
    /// </summary>
    public sealed class RespectVSkinDescriptor
    {
        public const string AutoId = "auto";
        public const string VectorId = "vector";

        public const string SourceRespectV = "Respect V";
        public const string SourceTrilogy = "Trilogy";
        public const string SourceEz2On = "EZ2ON";

        public static readonly RespectVSkinDescriptor Auto =
            new RespectVSkinDescriptor(AutoId, "AUTO (MATCH MODE)", null, null, null);

        public static readonly RespectVSkinDescriptor Vector =
            new RespectVSkinDescriptor(VectorId, "VECTOR (BUILT-IN)", null, null, null);

        public RespectVSkinDescriptor(
            string id,
            string displayName,
            string directoryPath,
            string accentColorHex)
            : this(id, displayName, directoryPath, accentColorHex, SourceRespectV)
        {
        }

        public RespectVSkinDescriptor(
            string id,
            string displayName,
            string directoryPath,
            string accentColorHex,
            string sourceGame)
        {
            Id = string.IsNullOrWhiteSpace(id) ? AutoId : id;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Id : displayName;
            DirectoryPath = string.IsNullOrWhiteSpace(directoryPath) ? null : directoryPath;
            AccentColorHex = accentColorHex;
            SourceGame = string.IsNullOrWhiteSpace(sourceGame) ? SourceRespectV : sourceGame;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public string DirectoryPath { get; }
        public string AccentColorHex { get; }
        public string SourceGame { get; }

        public bool IsAuto => string.Equals(Id, AutoId, StringComparison.OrdinalIgnoreCase);
        public bool IsVector => string.Equals(Id, VectorId, StringComparison.OrdinalIgnoreCase);
        public bool IsTrilogy => string.Equals(SourceGame, SourceTrilogy, StringComparison.OrdinalIgnoreCase);
        public bool IsEz2On => string.Equals(SourceGame, SourceEz2On, StringComparison.OrdinalIgnoreCase);
        public bool HasAssetDirectory => !IsAuto && !IsVector && !string.IsNullOrEmpty(DirectoryPath);
        public string PickerDisplayName
        {
            get
            {
                if (!HasAssetDirectory)
                {
                    return DisplayName;
                }
                if (IsEz2On)
                {
                    return "EZ2ON: " + DisplayName;
                }
                if (IsTrilogy)
                {
                    return "Trilogy: " + DisplayName;
                }
                string rvName = DisplayName;
                if (rvName.StartsWith("RESPECT ", StringComparison.OrdinalIgnoreCase))
                {
                    rvName = rvName.Substring("RESPECT ".Length).Trim();
                }
                return "Respect V: " + rvName;
            }
        }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    /// <summary>
    /// Discovers unpacked DJMAX RESPECT V skin catalogs under <c>&lt;exe&gt;\LocalAssets\RespectV</c>.
    /// </summary>
    public sealed class RespectVSkinCatalog
    {
        private RespectVSkinCatalog(
            string respectVRoot,
            string trilogyRoot,
            string ez2OnRoot,
            IList<RespectVSkinDescriptor> gears,
            IList<RespectVSkinDescriptor> notes,
            IList<RespectVSkinDescriptor> coolbombs,
            IList<RespectVSkinDescriptor> judgements,
            IList<RespectVSkinDescriptor> combos)
        {
            RespectVRoot = respectVRoot;
            TrilogyRoot = trilogyRoot;
            Ez2OnRoot = ez2OnRoot;
            Gears = gears;
            Notes = notes;
            Coolbombs = coolbombs;
            Judgements = judgements;
            Combos = combos;
        }

        public string RespectVRoot { get; }
        public string TrilogyRoot { get; }
        public string Ez2OnRoot { get; }
        public IList<RespectVSkinDescriptor> Gears { get; }
        public IList<RespectVSkinDescriptor> Notes { get; }
        public IList<RespectVSkinDescriptor> Coolbombs { get; }
        public IList<RespectVSkinDescriptor> Judgements { get; }
        public IList<RespectVSkinDescriptor> Combos { get; }

        public bool HasAnyOfficialSkins =>
            Gears.Count > 2 || Notes.Count > 2 || Coolbombs.Count > 2 ||
            Judgements.Count > 2 || Combos.Count > 2;

        public IList<RespectVSkinDescriptor> ListFor(RespectVSkinKind kind)
        {
            switch (kind)
            {
                case RespectVSkinKind.Gear: return Gears;
                case RespectVSkinKind.Note: return Notes;
                case RespectVSkinKind.Coolbomb: return Coolbombs;
                case RespectVSkinKind.Judgement: return Judgements;
                case RespectVSkinKind.Combo: return Combos;
                default: return Gears;
            }
        }

        public static RespectVSkinCatalog Build()
        {
            return Build(TechnikaStageThemeCatalog.DefaultLocalAssetsDirectory());
        }

        internal static RespectVSkinCatalog Build(string localAssetsDirectory)
        {
            string respectRoot = string.IsNullOrWhiteSpace(localAssetsDirectory)
                ? null
                : Path.Combine(localAssetsDirectory, "RespectV");
            string trilogyRoot = string.IsNullOrWhiteSpace(localAssetsDirectory)
                ? null
                : Path.Combine(localAssetsDirectory, "Trilogy");
            string ez2OnRoot = string.IsNullOrWhiteSpace(localAssetsDirectory)
                ? null
                : Path.Combine(localAssetsDirectory, "Ez2On");

            var gears = CreateBaseList();
            var notes = CreateBaseList();
            var coolbombs = CreateBaseList();
            var judgements = CreateBaseList();
            var combos = CreateBaseList();

            var seenGears = CreateBaseSeenSet();
            var seenNotes = CreateBaseSeenSet();
            var seenCoolbombs = CreateBaseSeenSet();
            var seenJudgements = CreateBaseSeenSet();
            var seenCombos = CreateBaseSeenSet();

            LoadSkinRoot(respectRoot, RespectVSkinDescriptor.SourceRespectV,
                gears, notes, coolbombs, judgements, combos,
                seenGears, seenNotes, seenCoolbombs, seenJudgements, seenCombos);

            LoadSkinRoot(trilogyRoot, RespectVSkinDescriptor.SourceTrilogy,
                gears, notes, coolbombs, judgements, combos,
                seenGears, seenNotes, seenCoolbombs, seenJudgements, seenCombos);

            LoadSkinRoot(ez2OnRoot, RespectVSkinDescriptor.SourceEz2On,
                gears, notes, coolbombs, judgements, combos,
                seenGears, seenNotes, seenCoolbombs, seenJudgements, seenCombos);

            return new RespectVSkinCatalog(respectRoot, trilogyRoot, ez2OnRoot, gears, notes, coolbombs, judgements, combos);
        }

        private static HashSet<string> CreateBaseSeenSet()
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                RespectVSkinDescriptor.AutoId,
                RespectVSkinDescriptor.VectorId
            };
        }

        private static void LoadSkinRoot(
            string rootDir,
            string defaultSourceGame,
            List<RespectVSkinDescriptor> gears,
            List<RespectVSkinDescriptor> notes,
            List<RespectVSkinDescriptor> coolbombs,
            List<RespectVSkinDescriptor> judgements,
            List<RespectVSkinDescriptor> combos,
            HashSet<string> seenGears,
            HashSet<string> seenNotes,
            HashSet<string> seenCoolbombs,
            HashSet<string> seenJudgements,
            HashSet<string> seenCombos)
        {
            if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir))
            {
                return;
            }

            string catalogPath = Path.Combine(rootDir, "catalog.json");
            JObject catalogObj = null;
            if (File.Exists(catalogPath))
            {
                try
                {
                    catalogObj = JObject.Parse(File.ReadAllText(catalogPath));
                }
                catch (Exception)
                {
                }
            }

            PopulateCategory(gears, seenGears, rootDir, "Gears", defaultSourceGame, catalogObj != null ? catalogObj["gears"] as JArray : null);
            PopulateCategory(notes, seenNotes, rootDir, "Notes", defaultSourceGame, catalogObj != null ? catalogObj["notes"] as JArray : null);
            PopulateCategory(coolbombs, seenCoolbombs, rootDir, "Coolbombs", defaultSourceGame, catalogObj != null ? catalogObj["coolbombs"] as JArray : null);
            PopulateCategory(judgements, seenJudgements, rootDir, "Judgements", defaultSourceGame, catalogObj != null ? catalogObj["judgements"] as JArray : null);
            PopulateCategory(combos, seenCombos, rootDir, "Combos", defaultSourceGame, catalogObj != null ? catalogObj["combos"] as JArray : null);
        }

        /// <summary>
        /// Resolves a persisted or selected skin id into a concrete descriptor.
        /// <see cref="RespectVSkinDescriptor.VectorId"/> returns Vector;
        /// <see cref="RespectVSkinDescriptor.AutoId"/> picks a mode-appropriate official skin when installed,
        /// or Vector when no unpacked skins are present.
        /// </summary>
        public RespectVSkinDescriptor ResolveConcrete(
            RespectVSkinKind kind,
            string id,
            VsrgGameStyle style)
        {
            IList<RespectVSkinDescriptor> list = ListFor(kind);
            if (string.Equals(id, RespectVSkinDescriptor.VectorId, StringComparison.OrdinalIgnoreCase))
            {
                return RespectVSkinDescriptor.Vector;
            }

            if (!string.IsNullOrWhiteSpace(id) &&
                !string.Equals(id, RespectVSkinDescriptor.AutoId, StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (string.Equals(list[i].Id, id, StringComparison.OrdinalIgnoreCase) &&
                        list[i].HasAssetDirectory)
                    {
                        return list[i];
                    }
                }
            }

            // AUTO (or missing persisted id): choose a style-appropriate official skin if installed.
            string[] preferred = PreferredAutoIds(kind, style);
            for (int p = 0; p < preferred.Length; p++)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (string.Equals(list[i].Id, preferred[p], StringComparison.OrdinalIgnoreCase) &&
                        list[i].HasAssetDirectory)
                    {
                        return list[i];
                    }
                }
            }

            // Fallback to first available official asset in this category, else Vector.
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].HasAssetDirectory)
                {
                    return list[i];
                }
            }

            return RespectVSkinDescriptor.Vector;
        }

        public int IndexOfId(RespectVSkinKind kind, string id)
        {
            IList<RespectVSkinDescriptor> list = ListFor(kind);
            if (string.IsNullOrWhiteSpace(id))
            {
                return 0;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return 0;
        }

        public sealed class FullSkinSetSelection
        {
            public string GearId;
            public string NoteId;
            public string CoolbombId;
            public string JudgementId;
            public string ComboId;
            public string TechnikaStageThemeId;
        }

        /// <summary>
        /// Resolves a top-bar Skin theme key (e.g. "NoteArcaea", "NoteDefault", "NoteS11",
        /// "Trilogy", "Technika", "Default") into a coordinated full skin set for all 5 VSRG
        /// preview slots (Gear, Note, Coolbomb, Judgement, Combo) plus optional Technika stage theme.
        /// Slots without a theme-specific asset cleanly reset to the default asset so no leftover
        /// component from a previously selected theme remains active.
        /// </summary>
        public FullSkinSetSelection ResolveFullSetForTheme(string themeKey)
        {
            string key = (themeKey ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(key) ||
                string.Equals(key, "Default", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "Cyclon", StringComparison.OrdinalIgnoreCase))
            {
                return new FullSkinSetSelection
                {
                    GearId = RespectVSkinDescriptor.AutoId,
                    NoteId = RespectVSkinDescriptor.AutoId,
                    CoolbombId = RespectVSkinDescriptor.AutoId,
                    JudgementId = RespectVSkinDescriptor.AutoId,
                    ComboId = RespectVSkinDescriptor.AutoId
                };
            }

            if (string.Equals(key, "Trilogy", StringComparison.OrdinalIgnoreCase) ||
                IsTrilogySkinKey(key))
            {
                return ResolveFullSetForTrilogyTheme(key);
            }

            if (string.Equals(key, "Technika", StringComparison.OrdinalIgnoreCase))
            {
                // Built-in Technika is the Technika arcade touch-circle theme: set the Technika stage
                // theme without overriding VSRG preview slots with Respect V's Technika 3 DLC skin.
                return new FullSkinSetSelection
                {
                    GearId = RespectVSkinDescriptor.AutoId,
                    NoteId = RespectVSkinDescriptor.AutoId,
                    CoolbombId = RespectVSkinDescriptor.AutoId,
                    JudgementId = RespectVSkinDescriptor.AutoId,
                    ComboId = RespectVSkinDescriptor.AutoId,
                    TechnikaStageThemeId = "Technika3"
                };
            }

            if (IsEz2OnSkinKey(key))
            {
                return ResolveFullSetForEz2OnTheme(key);
            }

            string stem = NormalizeThemeStem(key);
            string gearOverride = null;
            string noteOverride = null;
            string cbOverride = null;
            string judgeOverride = null;
            string comboOverride = null;
            string technikaStage = null;

            switch (stem)
            {
                case "default":
                    gearOverride = "GearSteam01";
                    noteOverride = "NoteDefault";
                    cbOverride = "CoolbombDefault";
                    judgeOverride = "JudgementDefault";
                    comboOverride = "ComboDefault";
                    break;
                case "ez2onc":
                    gearOverride = "GearEz2On";
                    noteOverride = "NoteEz2OnC";
                    cbOverride = "CoolbombEz2OnC";
                    judgeOverride = "JudgementEz2On";
                    comboOverride = "ComboEz2On";
                    break;
                case "legacy":
                    gearOverride = "GearLgc";
                    noteOverride = "NoteLegacy";
                    cbOverride = "CoolbombLegacy";
                    break;
                case "tapsonic":
                    gearOverride = "GearTapsonic1";
                    noteOverride = "NoteTapsonic";
                    cbOverride = "CoolbombTapsonic";
                    break;
                case "s11":
                    gearOverride = "GearS11";
                    noteOverride = "NoteS11";
                    cbOverride = "CoolbombS11";
                    judgeOverride = "JudgementDiein";
                    comboOverride = "GearFontDiein";
                    break;
                case "p1":
                    gearOverride = "GearP1";
                    noteOverride = "NoteP1";
                    cbOverride = "CoolbombP1";
                    comboOverride = "ComboPortable1";
                    break;
                case "p2":
                    gearOverride = "GearP2";
                    judgeOverride = "JudgementPortable2";
                    comboOverride = "ComboPortable2";
                    break;
                case "p3":
                    gearOverride = "GearP3";
                    judgeOverride = "JudgementPortable3";
                    comboOverride = "ComboPortable3";
                    break;
                case "technika3":
                    technikaStage = "Technika3";
                    break;
            }

            string defaultGear = PickIfInstalled(Gears, "GearSteam01", RespectVSkinDescriptor.AutoId);
            string defaultNote = PickIfInstalled(Notes, "NoteDefault", RespectVSkinDescriptor.AutoId);
            string defaultCb = PickIfInstalled(Coolbombs, "CoolbombDefault", RespectVSkinDescriptor.AutoId);
            string defaultJudge = PickIfInstalled(Judgements, "JudgementDefault", RespectVSkinDescriptor.AutoId);
            string defaultCombo = PickIfInstalled(Combos, "ComboDefault", RespectVSkinDescriptor.AutoId);

            return new FullSkinSetSelection
            {
                GearId = ResolveCategoryMatch(Gears, gearOverride, stem, defaultGear),
                NoteId = ResolveCategoryMatch(Notes, noteOverride ?? key, stem, defaultNote),
                CoolbombId = ResolveCategoryMatch(Coolbombs, cbOverride, stem, defaultCb),
                JudgementId = ResolveCategoryMatch(Judgements, judgeOverride, stem, defaultJudge),
                ComboId = ResolveCategoryMatch(Combos, comboOverride, stem, defaultCombo),
                TechnikaStageThemeId = technikaStage
            };
        }

        private static string PickIfInstalled(
            IList<RespectVSkinDescriptor> list,
            string id,
            string fallback)
        {
            if (list != null && !string.IsNullOrWhiteSpace(id))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (string.Equals(list[i].Id, id, StringComparison.OrdinalIgnoreCase) &&
                        list[i].HasAssetDirectory)
                    {
                        return list[i].Id;
                    }
                }
            }
            return fallback;
        }

        private static string ResolveCategoryMatch(
            IList<RespectVSkinDescriptor> list,
            string explicitId,
            string normalizedStem,
            string fallbackId)
        {
            if (list != null && !string.IsNullOrWhiteSpace(explicitId))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (string.Equals(list[i].Id, explicitId, StringComparison.OrdinalIgnoreCase) &&
                        list[i].HasAssetDirectory)
                    {
                        return list[i].Id;
                    }
                }
            }

            if (list != null && !string.IsNullOrEmpty(normalizedStem))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (!list[i].HasAssetDirectory) continue;
                    if (string.Equals(NormalizeThemeStem(list[i].Id), normalizedStem, StringComparison.OrdinalIgnoreCase))
                    {
                        return list[i].Id;
                    }
                }
            }

            return fallbackId;
        }

        private static string NormalizeThemeStem(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return string.Empty;
            string low = id.Trim().ToLowerInvariant();
            string[] prefixes = { "coolbomb", "judgement", "gearfont", "combo_", "combo", "gear", "note" };
            for (int p = 0; p < prefixes.Length; p++)
            {
                if (low.StartsWith(prefixes[p], StringComparison.Ordinal) && low.Length > prefixes[p].Length)
                {
                    low = low.Substring(prefixes[p].Length);
                    break;
                }
            }

            var chars = new char[low.Length];
            int count = 0;
            for (int i = 0; i < low.Length; i++)
            {
                char ch = low[i];
                if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
                {
                    chars[count++] = ch;
                }
            }
            return new string(chars, 0, count);
        }

        private static bool IsTrilogySkinKey(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            return id.StartsWith("TrilogyGear_", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("TrilogyNote_", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("TrilogyCoolbomb_", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("TrilogyJudgement_", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("TrilogyCombo_", StringComparison.OrdinalIgnoreCase);
        }

        private FullSkinSetSelection ResolveFullSetForTrilogyTheme(string key)
        {
            string defaultGear = PickIfInstalled(Gears, "TrilogyGear_01",
                PickIfInstalled(Gears, "GearTrilogy", RespectVSkinDescriptor.AutoId));
            string defaultNote = PickIfInstalled(Notes, "TrilogyNote_01",
                PickIfInstalled(Notes, "NoteDefault", RespectVSkinDescriptor.AutoId));
            string defaultCb = PickIfInstalled(Coolbombs, "TrilogyCoolbomb_01",
                PickIfInstalled(Coolbombs, "CoolbombDefault", RespectVSkinDescriptor.AutoId));
            string defaultJudge = PickIfInstalled(Judgements, "TrilogyJudgement_default",
                PickIfInstalled(Judgements, "JudgementDefault", RespectVSkinDescriptor.AutoId));
            string defaultCombo = PickIfInstalled(Combos, "TrilogyCombo_default",
                PickIfInstalled(Combos, "ComboDefault", RespectVSkinDescriptor.AutoId));

            if (string.Equals(key, "Trilogy", StringComparison.OrdinalIgnoreCase))
            {
                return new FullSkinSetSelection
                {
                    GearId = defaultGear,
                    NoteId = defaultNote,
                    CoolbombId = defaultCb,
                    JudgementId = defaultJudge,
                    ComboId = defaultCombo
                };
            }

            int under = key.IndexOf('_');
            string suffix = (under >= 0 && under + 1 < key.Length)
                ? key.Substring(under + 1).Trim()
                : "01";

            string gearId = defaultGear;
            string noteId = defaultNote;
            string cbId = defaultCb;

            if (key.StartsWith("TrilogyGear_", StringComparison.OrdinalIgnoreCase))
            {
                gearId = PickIfInstalled(Gears, "TrilogyGear_" + suffix, defaultGear);
            }
            else
            {
                noteId = PickIfInstalled(Notes, "TrilogyNote_" + suffix, defaultNote);
                cbId = PickIfInstalled(Coolbombs, "TrilogyCoolbomb_" + suffix, defaultCb);
                string pairedGearSuffix = null;
                switch (suffix)
                {
                    case "05": pairedGearSuffix = "10"; break; // Aqua -> Aquaspinel
                    case "10": pairedGearSuffix = "20"; break; // Astro -> Astro
                    case "16": pairedGearSuffix = "05"; break; // Masai -> Masai
                    case "17": pairedGearSuffix = "08"; break; // Shootingstar -> Shootingstar
                    case "20": pairedGearSuffix = "03"; break; // Red -> Red
                    case "28": pairedGearSuffix = "15"; break; // Candy -> Candygirl
                }
                if (pairedGearSuffix != null)
                {
                    gearId = PickIfInstalled(Gears, "TrilogyGear_" + pairedGearSuffix, defaultGear);
                }
            }

            return new FullSkinSetSelection
            {
                GearId = gearId,
                NoteId = noteId,
                CoolbombId = cbId,
                JudgementId = defaultJudge,
                ComboId = defaultCombo
            };
        }

        private static bool IsEz2OnSkinKey(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            return id.StartsWith("Ez2OnGear_", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("Ez2OnNote_", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("Ez2OnCoolbomb_", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("Ez2OnJudgement_", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("Ez2OnCombo_", StringComparison.OrdinalIgnoreCase);
        }

        private FullSkinSetSelection ResolveFullSetForEz2OnTheme(string key)
        {
            int under = key.IndexOf('_');
            string ezKey = (under >= 0 && under + 1 < key.Length)
                ? key.Substring(under + 1).Trim().ToLowerInvariant()
                : "ez2on";

            string themeAlias = ezKey;
            switch (ezKey)
            {
                case "azure3x":
                case "azurehexa":
                    themeAlias = "azureexpression";
                    break;
                case "fortress2laser":
                case "fortress2missile":
                    themeAlias = "fortress2";
                    break;
                case "fortress3cannon":
                    themeAlias = "fortress3gear";
                    break;
                case "cv":
                    themeAlias = "cvcraft";
                    break;
                case "hxcircle":
                    themeAlias = "hxstandard";
                    break;
                case "shcircle":
                    themeAlias = "sh512";
                    break;
                case "tanoccircle":
                    themeAlias = "tanoc";
                    break;
                case "piu2":
                    themeAlias = "piu";
                    break;
                case "o2b":
                case "o2d":
                    themeAlias = "o2jam";
                    break;
                case "o2a9100":
                    themeAlias = "o2ea05";
                    break;
                case "qtd1a":
                    themeAlias = "qtz01";
                    break;
                case "timeorbis":
                    themeAlias = "timetraveler";
                    break;
                case "nightpass":
                    themeAlias = "nighttraveler";
                    break;
                case "lucenteclat":
                    themeAlias = "celestelumiere";
                    break;
                case "endlesslune":
                    themeAlias = "nightfall";
                    break;
                case "prestigechip":
                case "prestigeingot":
                    themeAlias = "platinum";
                    break;
                case "classic":
                case "newclassic":
                case "circle":
                case "disc":
                case "beans":
                case "steel":
                case "aqua":
                case "dooms":
                case "kaffifoss":
                case "scarlet":
                    themeAlias = "ez2on";
                    break;
            }

            string defaultGear = PickIfInstalled(Gears, "Ez2OnGear_ez2on",
                PickIfInstalled(Gears, "GearEz2On", RespectVSkinDescriptor.AutoId));
            string defaultNote = PickIfInstalled(Notes, "Ez2OnNote_ez2on",
                PickIfInstalled(Notes, "NoteEz2On", RespectVSkinDescriptor.AutoId));
            string defaultCb = PickIfInstalled(Coolbombs, "Ez2OnCoolbomb_ez2on",
                PickIfInstalled(Coolbombs, "CoolbombEz2On", RespectVSkinDescriptor.AutoId));
            string defaultJudge = PickIfInstalled(Judgements, "Ez2OnJudgement_ez2on",
                PickIfInstalled(Judgements, "JudgementEz2On", RespectVSkinDescriptor.AutoId));
            string defaultCombo = PickIfInstalled(Combos, "Ez2OnCombo_ez2on",
                PickIfInstalled(Combos, "ComboEz2On", RespectVSkinDescriptor.AutoId));

            return new FullSkinSetSelection
            {
                GearId = PickIfInstalled(Gears, "Ez2OnGear_" + ezKey,
                    PickIfInstalled(Gears, "Ez2OnGear_" + themeAlias, defaultGear)),
                NoteId = PickIfInstalled(Notes, "Ez2OnNote_" + ezKey,
                    PickIfInstalled(Notes, "Ez2OnNote_" + themeAlias, defaultNote)),
                CoolbombId = PickIfInstalled(Coolbombs, "Ez2OnCoolbomb_" + ezKey,
                    PickIfInstalled(Coolbombs, "Ez2OnCoolbomb_" + themeAlias, defaultCb)),
                JudgementId = PickIfInstalled(Judgements, "Ez2OnJudgement_" + ezKey,
                    PickIfInstalled(Judgements, "Ez2OnJudgement_" + themeAlias, defaultJudge)),
                ComboId = PickIfInstalled(Combos, "Ez2OnCombo_" + ezKey,
                    PickIfInstalled(Combos, "Ez2OnCombo_" + themeAlias, defaultCombo))
            };
        }

        private static string[] PreferredAutoIds(RespectVSkinKind kind, VsrgGameStyle style)
        {
            switch (kind)
            {
                case RespectVSkinKind.Gear:
                    if (style == VsrgGameStyle.DjmaxTrilogy)
                        return new[] { "TrilogyGear_01", "GearTrilogy", "GearSteam01", "GearGlory" };
                    if (style == VsrgGameStyle.Ez2OnReboot)
                        return new[] { "Ez2OnGear_ez2on", "GearEz2On", "GearSteam01", "GearGlory" };
                    return new[] { "GearSteam01", "GearGlory", "GearVex5" };

                case RespectVSkinKind.Note:
                    if (style == VsrgGameStyle.DjmaxTrilogy)
                        return new[] { "TrilogyNote_01", "NoteTrilogy", "NoteDefault", "NoteGlory" };
                    if (style == VsrgGameStyle.Ez2OnReboot)
                        return new[] { "Ez2OnNote_ez2on", "NoteEz2On", "NoteDefault", "NoteGlory" };
                    return new[] { "NoteDefault", "NoteGlory", "NoteVex5" };

                case RespectVSkinKind.Coolbomb:
                    if (style == VsrgGameStyle.DjmaxTrilogy)
                        return new[] { "TrilogyCoolbomb_01", "CoolbombTrilogy", "CoolbombDefault", "CoolbombGlory" };
                    if (style == VsrgGameStyle.Ez2OnReboot)
                        return new[] { "Ez2OnCoolbomb_ez2on", "CoolbombEz2On", "CoolbombDefault", "CoolbombGlory" };
                    return new[] { "CoolbombDefault", "CoolbombGlory" };

                case RespectVSkinKind.Judgement:
                    if (style == VsrgGameStyle.DjmaxTrilogy)
                        return new[] { "TrilogyJudgement_default", "JudgementDefault", "JudgementGlory" };
                    if (style == VsrgGameStyle.Ez2OnReboot)
                        return new[] { "Ez2OnJudgement_ez2on", "JudgementEz2On", "JudgementDefault" };
                    return new[] { "JudgementDefault", "JudgementGlory" };

                case RespectVSkinKind.Combo:
                    if (style == VsrgGameStyle.DjmaxTrilogy)
                        return new[] { "TrilogyCombo_default", "ComboDefault", "ComboGlory" };
                    if (style == VsrgGameStyle.Ez2OnReboot)
                        return new[] { "Ez2OnCombo_ez2on", "ComboEz2On", "ComboDefault" };
                    return new[] { "ComboDefault", "ComboGlory" };

                default:
                    return new string[0];
            }
        }

        private static List<RespectVSkinDescriptor> CreateBaseList()
        {
            return new List<RespectVSkinDescriptor>
            {
                RespectVSkinDescriptor.Auto,
                RespectVSkinDescriptor.Vector
            };
        }

        private static void PopulateCategory(
            List<RespectVSkinDescriptor> target,
            HashSet<string> seen,
            string skinRoot,
            string subFolder,
            string defaultSourceGame,
            JArray catalogEntries)
        {
            string catDir = Path.Combine(skinRoot, subFolder);
            if (!Directory.Exists(catDir))
            {
                return;
            }

            if (catalogEntries != null)
            {
                foreach (JToken token in catalogEntries)
                {
                    JObject obj = token as JObject;
                    if (obj == null) continue;
                    string id = (string)obj["id"];
                    if (string.IsNullOrWhiteSpace(id) || seen.Contains(id)) continue;
                    string itemDir;
                    if (!Files.SafeChartPath.TryResolveContainedPath(catDir, id, out itemDir)) continue;
                    if (!File.Exists(Path.Combine(itemDir, "manifest.json"))) continue;

                    string display = (string)obj["displayName"];
                    string accent = (string)obj["accentColor"];
                    string source = (string)obj["source"] ?? defaultSourceGame;
                    seen.Add(id);
                    target.Add(new RespectVSkinDescriptor(
                        id,
                        string.IsNullOrWhiteSpace(display) ? id : display,
                        Path.GetFullPath(itemDir),
                        accent,
                        source));
                }
            }

            try
            {
                string[] dirs = Directory.GetDirectories(catDir);
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                foreach (string dir in dirs)
                {
                    string name = Path.GetFileName(dir);
                    if (string.IsNullOrWhiteSpace(name) ||
                        name.StartsWith("_", StringComparison.Ordinal) ||
                        seen.Contains(name))
                    {
                        continue;
                    }
                    string manifestPath = Path.Combine(dir, "manifest.json");
                    if (!File.Exists(manifestPath)) continue;

                    seen.Add(name);
                    target.Add(new RespectVSkinDescriptor(
                        name, name, Path.GetFullPath(dir), null, defaultSourceGame));
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
