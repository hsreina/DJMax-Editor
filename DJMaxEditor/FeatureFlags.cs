using System;
using System.Collections.Generic;
using DJMaxEditor.Diagnostics;
using DJMaxEditor.Preview;

namespace DJMaxEditor
{
    /// <summary>
    /// Central access to persisted editor preferences and feature toggles.
    /// Tolerates corrupt/unwritable user.config files by falling back to in-memory values.
    /// </summary>
    public static class FeatureFlags
    {
        private static readonly object FallbackLock = new object();
        private static readonly Dictionary<string, string> FallbackValues =
            new Dictionary<string, string>(StringComparer.Ordinal);

        private static string ReadSetting(string key, Func<string> getter)
        {
            try
            {
                return getter();
            }
            catch (Exception ex)
            {
                DiagnosticLog.Exception("settings.read." + key, ex);
                lock (FallbackLock)
                {
                    string fallback;
                    return FallbackValues.TryGetValue(key, out fallback) ? fallback : string.Empty;
                }
            }
        }

        private static void WriteSetting(string key, string value, Action<string> setter)
        {
            lock (FallbackLock)
            {
                FallbackValues[key] = value ?? string.Empty;
            }
            try
            {
                setter(value);
                Properties.Settings.Default.Save();
            }
            catch (Exception ex)
            {
                DiagnosticLog.Exception("settings.write." + key, ex);
            }
        }

        public static string UiLanguage
        {
            get
            {
                string value = ReadSetting("UiLanguage", () => Properties.Settings.Default.UiLanguage);
                return string.Equals(value, "zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";
            }
        }

        public static void SetUiLanguage(string langCode)
        {
            string normalized = string.Equals(langCode, "zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";
            WriteSetting("UiLanguage", normalized, v => Properties.Settings.Default.UiLanguage = v);
        }

        /// <summary>
        /// The persisted SPRITE SET choice for the gameplay preview, as a catalog style id
        /// (<c>auto</c>, <c>packaged</c>, <c>t2local</c>, <c>t3:star:3</c>…). Missing or
        /// blank values fall back to <c>auto</c>; an id the catalog can no longer resolve
        /// (its directory was deleted, the settings file moved machines) falls back the same
        /// way when the catalog resolves it.
        /// </summary>
        public static string PreviewSpriteStyleId
        {
            get
            {
                string value = ReadSetting("PreviewSpriteStyle", () => Properties.Settings.Default.PreviewSpriteStyle);
                return string.IsNullOrWhiteSpace(value)
                    ? TechnikaSpriteStyle.AutoId
                    : value;
            }
        }

        public static void SetPreviewSpriteStyleId(string id)
        {
            string normalized = string.IsNullOrWhiteSpace(id) ? TechnikaSpriteStyle.AutoId : id;
            WriteSetting("PreviewSpriteStyle", normalized, v => Properties.Settings.Default.PreviewSpriteStyle = v);
        }

        /// <summary>
        /// An explicit DJMax Technika 3 <c>Resource\MainGame</c> folder (or any folder inside
        /// it), taking precedence over the environment variable, the Steam-library sweep and
        /// the portable mirror when the catalog probes. Empty means "probe everything", which
        /// is the default.
        /// </summary>
        public static string Technika3AssetPath
        {
            get
            {
                return ReadSetting("Technika3AssetPath", () => Properties.Settings.Default.Technika3AssetPath) ?? string.Empty;
            }
        }

        public static void SetTechnika3AssetPath(string path)
        {
            WriteSetting("Technika3AssetPath", path ?? string.Empty, v => Properties.Settings.Default.Technika3AssetPath = v);
        }

        public static string PreviewTechnikaThemeId
        {
            get
            {
                string value = ReadSetting("PreviewTechnikaTheme", () => Properties.Settings.Default.PreviewTechnikaTheme);
                if (string.IsNullOrWhiteSpace(value) ||
                    string.Equals(value, TechnikaStageThemeDescriptor.DefaultId, StringComparison.OrdinalIgnoreCase))
                {
                    return TechnikaStageThemeDescriptor.DefaultPopId;
                }
                return value;
            }
        }

        public static void SetPreviewTechnikaThemeId(string id)
        {
            string normalized = (string.IsNullOrWhiteSpace(id) ||
                string.Equals(id, TechnikaStageThemeDescriptor.DefaultId, StringComparison.OrdinalIgnoreCase))
                    ? TechnikaStageThemeDescriptor.DefaultPopId
                    : id;
            WriteSetting("PreviewTechnikaTheme", normalized, v => Properties.Settings.Default.PreviewTechnikaTheme = v);
        }

        public static string PreviewVsrgGearSkinId
        {
            get
            {
                string value = ReadSetting("PreviewVsrgGearSkin", () => Properties.Settings.Default.PreviewVsrgGearSkin);
                return string.IsNullOrWhiteSpace(value) ? "auto" : value;
            }
        }

        public static void SetPreviewVsrgGearSkinId(string id)
        {
            string normalized = string.IsNullOrWhiteSpace(id) ? "auto" : id;
            WriteSetting("PreviewVsrgGearSkin", normalized, v => Properties.Settings.Default.PreviewVsrgGearSkin = v);
        }

        public static string PreviewVsrgNoteSkinId
        {
            get
            {
                string value = ReadSetting("PreviewVsrgNoteSkin", () => Properties.Settings.Default.PreviewVsrgNoteSkin);
                return string.IsNullOrWhiteSpace(value) ? "auto" : value;
            }
        }

        public static void SetPreviewVsrgNoteSkinId(string id)
        {
            string normalized = string.IsNullOrWhiteSpace(id) ? "auto" : id;
            WriteSetting("PreviewVsrgNoteSkin", normalized, v => Properties.Settings.Default.PreviewVsrgNoteSkin = v);
        }

        public static string PreviewVsrgCoolbombSkinId
        {
            get
            {
                string value = ReadSetting("PreviewVsrgCoolbombSkin", () => Properties.Settings.Default.PreviewVsrgCoolbombSkin);
                return string.IsNullOrWhiteSpace(value) ? "auto" : value;
            }
        }

        public static void SetPreviewVsrgCoolbombSkinId(string id)
        {
            string normalized = string.IsNullOrWhiteSpace(id) ? "auto" : id;
            WriteSetting("PreviewVsrgCoolbombSkin", normalized, v => Properties.Settings.Default.PreviewVsrgCoolbombSkin = v);
        }

        public static string PreviewVsrgJudgementSkinId
        {
            get
            {
                string value = ReadSetting("PreviewVsrgJudgementSkin", () => Properties.Settings.Default.PreviewVsrgJudgementSkin);
                return string.IsNullOrWhiteSpace(value) ? "auto" : value;
            }
        }

        public static void SetPreviewVsrgJudgementSkinId(string id)
        {
            string normalized = string.IsNullOrWhiteSpace(id) ? "auto" : id;
            WriteSetting("PreviewVsrgJudgementSkin", normalized, v => Properties.Settings.Default.PreviewVsrgJudgementSkin = v);
        }

        public static string PreviewVsrgComboSkinId
        {
            get
            {
                string value = ReadSetting("PreviewVsrgComboSkin", () => Properties.Settings.Default.PreviewVsrgComboSkin);
                return string.IsNullOrWhiteSpace(value) ? "auto" : value;
            }
        }

        public static void SetPreviewVsrgComboSkinId(string id)
        {
            string normalized = string.IsNullOrWhiteSpace(id) ? "auto" : id;
            WriteSetting("PreviewVsrgComboSkin", normalized, v => Properties.Settings.Default.PreviewVsrgComboSkin = v);
        }

        public static string EditorNoteSkin
        {
            get
            {
                return ReadSetting("EditorNoteSkin", () => Properties.Settings.Default.EditorNoteSkin) ?? string.Empty;
            }
        }

        public static void SetEditorNoteSkin(string name)
        {
            WriteSetting("EditorNoteSkin", name ?? string.Empty, v => Properties.Settings.Default.EditorNoteSkin = v);
        }
    }
}
