using System;
using System.Windows.Forms;
using DJMaxEditor.UI;

namespace DJMaxEditor.Editor.Commands
{
    [Flags]
    public enum StudioCommandContext
    {
        None = 0,
        Global = 1,
        Document = 2,
        Timeline = 4,
        Selection = 8,
        Playback = 16
    }

    public sealed class StudioCommand
    {
        private readonly Func<bool> _availability;
        private readonly Func<string> _disabledExplanation;
        private readonly Action _execute;
        private readonly string _displayNameEn;
        private readonly string _displayNameZh;
        private readonly string _categoryEn;
        private readonly string _categoryZh;

        public StudioCommand(
            string id,
            string displayName,
            string category,
            Keys defaultShortcut,
            StudioCommandContext activeContext,
            Func<bool> availability,
            Func<string> disabledExplanation,
            Action execute,
            string displayNameZh = null,
            string categoryZh = null)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("A stable command ID is required.", "id");
            if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("A display name is required.", "displayName");
            if (string.IsNullOrWhiteSpace(category)) throw new ArgumentException("A category is required.", "category");
            if (availability == null) throw new ArgumentNullException("availability");
            if (disabledExplanation == null) throw new ArgumentNullException("disabledExplanation");
            if (execute == null) throw new ArgumentNullException("execute");

            Id = id;
            _displayNameEn = displayName;
            _displayNameZh = string.IsNullOrWhiteSpace(displayNameZh) ? null : displayNameZh;
            _categoryEn = category;
            _categoryZh = string.IsNullOrWhiteSpace(categoryZh) ? null : categoryZh;
            DefaultShortcut = defaultShortcut;
            ActiveContext = activeContext;
            _availability = availability;
            _disabledExplanation = disabledExplanation;
            _execute = execute;
        }

        public string Id { get; private set; }
        public string EnglishDisplayName { get { return _displayNameEn; } }
        public string ChineseDisplayName { get { return _displayNameZh; } }
        public string EnglishCategory { get { return _categoryEn; } }
        public string ChineseCategory { get { return _categoryZh ?? TranslateCategoryFallback(_categoryEn); } }

        public string DisplayName
        {
            get
            {
                return StudioLocale.IsChinese && !string.IsNullOrEmpty(_displayNameZh)
                    ? _displayNameZh
                    : _displayNameEn;
            }
        }

        public string Category
        {
            get
            {
                return StudioLocale.IsChinese
                    ? ChineseCategory
                    : _categoryEn;
            }
        }

        public Keys DefaultShortcut { get; private set; }
        public StudioCommandContext ActiveContext { get; private set; }
        public bool IsAvailable { get { return _availability(); } }
        public string DisabledExplanation
        {
            get { return IsAvailable ? string.Empty : (_disabledExplanation() ?? string.Empty); }
        }

        public bool TryExecute(out string disabledExplanation)
        {
            if (!IsAvailable)
            {
                disabledExplanation = DisabledExplanation;
                return false;
            }

            _execute();
            disabledExplanation = string.Empty;
            return true;
        }

        private static string TranslateCategoryFallback(string categoryEn)
        {
            if (string.IsNullOrEmpty(categoryEn))
            {
                return string.Empty;
            }
            switch (categoryEn.Trim().ToLowerInvariant())
            {
                case "application": return "应用";
                case "document": return "文档";
                case "edit": return "编辑";
                case "playback": return "播放";
                case "panels": return "面板";
                case "tools": return "工具";
                case "view": return "视图";
                case "workspaces": return "工作区";
                case "selection": return "选择";
                case "navigation": return "导航";
                case "timeline": return "时间轴";
                default: return categoryEn;
            }
        }
    }
}
