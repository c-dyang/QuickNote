using System;
using System.Windows;
using System.Windows.Controls;

namespace QuickNote.Cs.Views.SettingsPages
{
    /// <summary>
    /// 设置 · 追加摘录（append_targets / append_target / template）。
    ///
    /// 目标列表的内容由 SettingsWindow 持有（保存时整表写盘），页面只负责显示；
    /// 「删除选中」把点击转成 <see cref="DeleteRequested"/>，由 SettingsWindow 改列表再刷新。
    /// </summary>
    public partial class AppendPage : Page
    {
        /// <summary>点「删除选中」时触发（真正删除逻辑在 SettingsWindow，列表归它所有）。</summary>
        public event Action DeleteRequested;

        public AppendPage()
        {
            InitializeComponent();
        }

        private void OnDeleteTargetClick(object sender, RoutedEventArgs e)
        {
            var sink = DeleteRequested;
            if (sink != null) sink();
        }
    }
}
