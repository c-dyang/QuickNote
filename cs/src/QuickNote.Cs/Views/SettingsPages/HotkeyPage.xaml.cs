using System.Windows.Controls;

namespace QuickNote.Cs.Views.SettingsPages
{
    /// <summary>设置 · 热键（hotkey / panel_hotkey / wake_hotkey / preview_hotkey / float_hotkey / tree_hotkey）。</summary>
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

        /// <summary>cardF4：文件树面板开关热键录入框（tree_hotkey，默认 ctrl+b；留空 = 禁用）。</summary>
        public HotkeyEntry TreeEntry
        {
            get { return TreeHotkeyEntry; }
        }
    }
}
