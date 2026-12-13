using System;

namespace DJMaxEditor.UI
{
    public enum StudioLanguage
    {
        English = 0,
        Chinese = 1
    }

    /// <summary>
    /// Lightweight bilingual (English / Simplified Chinese) localization service for the
    /// Studio shell, transport controls, menus, preview, and vertical/horizontal editors.
    /// Persists choice via <see cref="FeatureFlags.UiLanguage"/> and notifies open views live.
    /// </summary>
    public static class StudioLocale
    {
        private static StudioLanguage _current = LoadInitial();

        public static event EventHandler LanguageChanged;

        public static StudioLanguage Current => _current;

        public static bool IsChinese => _current == StudioLanguage.Chinese;

        public static string ShortCode => IsChinese ? "中文" : "EN";

        private static StudioLanguage LoadInitial()
        {
            try
            {
                return string.Equals(FeatureFlags.UiLanguage, "zh", StringComparison.OrdinalIgnoreCase)
                    ? StudioLanguage.Chinese
                    : StudioLanguage.English;
            }
            catch (Exception)
            {
                return StudioLanguage.English;
            }
        }

        public static void SetLanguage(StudioLanguage language, bool persist = true)
        {
            if (_current == language)
            {
                return;
            }
            _current = language;
            if (persist)
            {
                try
                {
                    FeatureFlags.SetUiLanguage(language == StudioLanguage.Chinese ? "zh" : "en");
                }
                catch (Exception)
                {
                }
            }
            LanguageChanged?.Invoke(null, EventArgs.Empty);
        }

        public static void Toggle(bool persist = true)
        {
            SetLanguage(IsChinese ? StudioLanguage.English : StudioLanguage.Chinese, persist);
        }

        /// <summary>Returns <paramref name="zh"/> in Chinese mode or <paramref name="en"/> in English mode.</summary>
        public static string T(string en, string zh)
        {
            return IsChinese ? zh : en;
        }
    }
}
