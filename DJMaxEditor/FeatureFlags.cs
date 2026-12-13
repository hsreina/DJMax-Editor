using System;
using DJMaxEditor.Preview;

namespace DJMaxEditor
{
    /// <summary>
    /// Central access to persisted editor preferences and feature toggles.
    /// </summary>
    public static class FeatureFlags
    {
        public static string UiLanguage
        {
            get
            {
                string value = Properties.Settings.Default.UiLanguage;
                return string.Equals(value, "zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";
            }
        }

        public static void SetUiLanguage(string langCode)
        {
            Properties.Settings.Default.UiLanguage =
                string.Equals(langCode, "zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";
            Properties.Settings.Default.Save();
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
                string value = Properties.Settings.Default.PreviewSpriteStyle;
                return string.IsNullOrWhiteSpace(value)
                    ? TechnikaSpriteStyle.AutoId
                    : value;
            }
        }

        public static void SetPreviewSpriteStyleId(string id)
        {
            Properties.Settings.Default.PreviewSpriteStyle =
                string.IsNullOrWhiteSpace(id) ? TechnikaSpriteStyle.AutoId : id;
            Properties.Settings.Default.Save();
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
                return Properties.Settings.Default.Technika3AssetPath ?? string.Empty;
            }
        }

        public static void SetTechnika3AssetPath(string path)
        {
            Properties.Settings.Default.Technika3AssetPath = path ?? string.Empty;
            Properties.Settings.Default.Save();
        }

        public static string PreviewTechnikaThemeId
        {
            get
            {
                string value = Properties.Settings.Default.PreviewTechnikaTheme;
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
            Properties.Settings.Default.PreviewTechnikaTheme =
                (string.IsNullOrWhiteSpace(id) ||
                 string.Equals(id, TechnikaStageThemeDescriptor.DefaultId, StringComparison.OrdinalIgnoreCase))
                    ? TechnikaStageThemeDescriptor.DefaultPopId
                    : id;
            Properties.Settings.Default.Save();
        }

        public static string PreviewVsrgGearSkinId
        {
            get
            {
                string value = Properties.Settings.Default.PreviewVsrgGearSkin;
                return string.IsNullOrWhiteSpace(value) ? "auto" : value;
            }
        }

        public static void SetPreviewVsrgGearSkinId(string id)
        {
            Properties.Settings.Default.PreviewVsrgGearSkin =
                string.IsNullOrWhiteSpace(id) ? "auto" : id;
            Properties.Settings.Default.Save();
        }

        public static string PreviewVsrgNoteSkinId
        {
            get
            {
                string value = Properties.Settings.Default.PreviewVsrgNoteSkin;
                return string.IsNullOrWhiteSpace(value) ? "auto" : value;
            }
        }

        public static void SetPreviewVsrgNoteSkinId(string id)
        {
            Properties.Settings.Default.PreviewVsrgNoteSkin =
                string.IsNullOrWhiteSpace(id) ? "auto" : id;
            Properties.Settings.Default.Save();
        }

        public static string PreviewVsrgCoolbombSkinId
        {
            get
            {
                string value = Properties.Settings.Default.PreviewVsrgCoolbombSkin;
                return string.IsNullOrWhiteSpace(value) ? "auto" : value;
            }
        }

        public static void SetPreviewVsrgCoolbombSkinId(string id)
        {
            Properties.Settings.Default.PreviewVsrgCoolbombSkin =
                string.IsNullOrWhiteSpace(id) ? "auto" : id;
            Properties.Settings.Default.Save();
        }

        public static string PreviewVsrgJudgementSkinId
        {
            get
            {
                string value = Properties.Settings.Default.PreviewVsrgJudgementSkin;
                return string.IsNullOrWhiteSpace(value) ? "auto" : value;
            }
        }

        public static void SetPreviewVsrgJudgementSkinId(string id)
        {
            Properties.Settings.Default.PreviewVsrgJudgementSkin =
                string.IsNullOrWhiteSpace(id) ? "auto" : id;
            Properties.Settings.Default.Save();
        }

        public static string PreviewVsrgComboSkinId
        {
            get
            {
                string value = Properties.Settings.Default.PreviewVsrgComboSkin;
                return string.IsNullOrWhiteSpace(value) ? "auto" : value;
            }
        }

        public static void SetPreviewVsrgComboSkinId(string id)
        {
            Properties.Settings.Default.PreviewVsrgComboSkin =
                string.IsNullOrWhiteSpace(id) ? "auto" : id;
            Properties.Settings.Default.Save();
        }

        public static string EditorNoteSkin
        {
            get
            {
                return Properties.Settings.Default.EditorNoteSkin ?? string.Empty;
            }
        }

        public static void SetEditorNoteSkin(string name)
        {
            Properties.Settings.Default.EditorNoteSkin = name ?? string.Empty;
            Properties.Settings.Default.Save();
        }
    }
}
