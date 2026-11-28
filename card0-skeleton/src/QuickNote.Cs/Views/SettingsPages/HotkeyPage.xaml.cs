using System.Windows.Controls;

namespace QuickNote.Cs.Views.SettingsPages
{
    /// <summary>设置 · 热键（hotkey / panel_hotkey / wake_hotkey / preview_hotkey / float_hotkey / search_hotkey）。</summary>
    public partial class HotkeyPage : Page
    {
        public HotkeyPage()
        {
            InitializeComponent();
        }

        /// <summary>日历面板热键录入框（panel_hotkey，C# 侧扩展；留空 = 禁用）。</summary>
        public HotkeyEntry PanelEntry
        {
            get { return PanelHotkeyEntry; }
        }

        /// <summary>文件搜索热键录入框（search_hotkey，卡K1；留空回落默认 ctrl+shift+f）。</summary>
        public HotkeyEntry SearchHotkeyEntry
        {
            get { return SearchEntry; }
        }
    }
}
