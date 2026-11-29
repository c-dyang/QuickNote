using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace QuickNote.Cs.Views.SettingsPages
{
    /// <summary>
    /// 设置 · 外观（卡R §2.2 / §2.3）：界面主题（light/dark/system）+ 预览引擎 / 预览主题（CSS）
    /// + 标签配色开关（占位）。
    ///
    /// 读写归 <see cref="Views.SettingsWindow"/>（它持有配置对象），本页只提供控件、选中态换算，
    /// 以及两个「带副作用」的按钮 —— 它们只发事件，文件对话框/写盘都在窗口层。
    /// </summary>
    public partial class AppearancePage : Page
    {
        public AppearancePage()
        {
            InitializeComponent();
        }

        /// <summary>「在编辑器打开当前 CSS」：把主题名交给宿主（它去开标签页）。</summary>
        public event Action<string> OpenThemeRequested;

        /// <summary>「导入主题…」：宿主负责选文件 + 复制进 preview-custom + 刷新下拉。</summary>
        public event Action ImportThemeRequested;

        /// <summary>当前选中的界面主题（light / dark / system）；一个都没选时按 light。</summary>
        public string SelectedTheme
        {
            get
            {
                if (ThemeDarkRadio != null && ThemeDarkRadio.IsChecked == true) return "dark";
                if (ThemeSystemRadio != null && ThemeSystemRadio.IsChecked == true) return "system";
                return "light";
            }
            set
            {
                string t = (value ?? string.Empty).Trim().ToLowerInvariant();
                ThemeDarkRadio.IsChecked = t == "dark";
                ThemeSystemRadio.IsChecked = t == "system";
                ThemeLightRadio.IsChecked = t != "dark" && t != "system";
            }
        }

        /// <summary>预览引擎（native / web），索引就是取值：0 = native，1 = web。</summary>
        public string SelectedEngine
        {
            get { return PreviewEngineBox != null && PreviewEngineBox.SelectedIndex == 1 ? "web" : "native"; }
            set { if (PreviewEngineBox != null) PreviewEngineBox.SelectedIndex = string.Equals(value, "web", StringComparison.OrdinalIgnoreCase) ? 1 : 0; }
        }

        /// <summary>下拉里的主题列表（刷新时不动当前选择，除非它已经不存在）。</summary>
        public void SetThemes(IList<string> themes, string selected)
        {
            if (PreviewThemeBox == null) return;

            string keep = selected ?? string.Empty;
            PreviewThemeBox.Items.Clear();
            if (themes != null)
            {
                for (int i = 0; i < themes.Count; i++) PreviewThemeBox.Items.Add(themes[i]);
            }

            int index = -1;
            for (int i = 0; i < PreviewThemeBox.Items.Count; i++)
            {
                if (string.Equals(Convert.ToString(PreviewThemeBox.Items[i]), keep, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
            if (index < 0 && PreviewThemeBox.Items.Count > 0) index = 0;
            PreviewThemeBox.SelectedIndex = index;
        }

        /// <summary>当前选中的主题名（空 = 没得选）。</summary>
        public string SelectedThemeName
        {
            get
            {
                if (PreviewThemeBox == null || PreviewThemeBox.SelectedIndex < 0) return string.Empty;
                return Convert.ToString(PreviewThemeBox.Items[PreviewThemeBox.SelectedIndex]) ?? string.Empty;
            }
            set
            {
                if (PreviewThemeBox == null) return;
                for (int i = 0; i < PreviewThemeBox.Items.Count; i++)
                {
                    if (string.Equals(Convert.ToString(PreviewThemeBox.Items[i]), value, StringComparison.OrdinalIgnoreCase))
                    {
                        PreviewThemeBox.SelectedIndex = i;
                        return;
                    }
                }
            }
        }

        /// <summary>标签配色开关（占位）。</summary>
        public bool TabColorByKind
        {
            get { return TabColorByKindBox != null && TabColorByKindBox.IsChecked == true; }
            set { if (TabColorByKindBox != null) TabColorByKindBox.IsChecked = value; }
        }

        private void OnOpenThemeClick(object sender, RoutedEventArgs e)
        {
            var sink = OpenThemeRequested;
            if (sink != null) sink(SelectedThemeName);
        }

        private void OnImportThemeClick(object sender, RoutedEventArgs e)
        {
            var sink = ImportThemeRequested;
            if (sink != null) sink();
        }
    }
}
