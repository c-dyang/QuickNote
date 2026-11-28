using System.Windows.Controls;

namespace QuickNote.Cs.Views.SettingsPages
{
    /// <summary>
    /// 设置 · 外观（HANDOFF C §2B）：theme = light / dark / system 三选一。
    /// 读写归 <see cref="Views.SettingsWindow"/>（它持有配置对象），本页只提供控件与选中态换算。
    /// </summary>
    public partial class AppearancePage : Page
    {
        public AppearancePage()
        {
            InitializeComponent();
        }

        /// <summary>当前选中的主题值（light / dark / system）；一个都没选时按 light。</summary>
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
    }
}
