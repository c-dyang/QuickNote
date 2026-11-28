using System;
using System.Windows;
using System.Windows.Input;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 菜单栏事件集中点（批B）。
    ///
    /// 全部 7 个命令项 + 3 个加速键的行为都从这里出去，窗口 code-behind 只留一层薄转发，
    /// 这样下一批把某个菜单项接到真实现时，改的是同一个文件，不用翻 EditorWindow。
    ///
    /// 本卡的规矩：**除「退出 / 关于 / 自动换行 / 搜索文件」外，一律只往状态栏写一行
    /// "菜单：&lt;label&gt;（待接入）"** —— 打开/保存/预览真正要 AvalonEdit，归批E，这里不假装能做。
    /// </summary>
    internal sealed class MenuCommands
    {
        private readonly EditorWindow _window;

        public MenuCommands(EditorWindow window)
        {
            _window = window;
        }

        // ---- 供 Window.InputBindings 用的加速键命令（与菜单 Click 走同一批方法）----
        public ICommand OpenFileCommand { get { return new Relay(OpenFile); } }
        public ICommand SearchCommand { get { return new Relay(SearchFile); } }
        public ICommand PreviewCommand { get { return new Relay(PreviewCurrentTab); } }

        // ---------------------------------------------------------------- 文件

        /// <summary>打开文件...（Ctrl+O）—— 本卡占位。</summary>
        public void OpenFile()
        {
            Placeholder("打开文件...");
        }

        /// <summary>设置... —— 设置窗口归后续批次。</summary>
        public void Settings()
        {
            Placeholder("设置...");
        }

        /// <summary>
        /// 退出 —— **真退出**（卡J D4-04）。以前只 RequestClose 关窗，托盘图标与进程还在；
        /// 现在与托盘「退出」共用同一条收尾链：落盘草稿 → FlushExitState → 关窗 →
        /// Application.Shutdown（App.Exit → AppShell.Dispose 撤托盘）。
        /// 窗口的 × 仍然是「隐藏到托盘」（OnClosing 的 Hide 分支），不走这里。
        /// </summary>
        public void Exit()
        {
            Log.Info("MenuCommands：退出（真退出：落盘 → 关窗 → Shutdown）");
            _window.RequestApplicationExit();
        }

        // ---------------------------------------------------------------- 视图

        /// <summary>搜索文件...（F3 / Ctrl+F）—— 本卡只负责开关搜索条。</summary>
        public void SearchFile()
        {
            Log.Info("MenuCommands：搜索文件（展开/收起搜索条）");
            _window.ToggleSearchBar();
        }

        /// <summary>预览当前标签（Ctrl+P）—— 预览窗归后续批次。</summary>
        public void PreviewCurrentTab()
        {
            Placeholder("预览当前标签");
        }

        /// <summary>自动换行（按单词）—— 复选项，切换时同步编辑区并回报状态。</summary>
        public void ToggleWordWrap(bool on)
        {
            _window.ApplyWordWrap(on);
        }

        // ---------------------------------------------------------------- 帮助

        /// <summary>关于 —— 内容逐字照 py 版的 messagebox.showinfo。</summary>
        public void About()
        {
            const string text =
                "QuickNote 2.1.2\n" +
                "本地/WebDAV 双栈速记工具\n" +
                "全局热键呼出快捷追加窗口，预填选中文本+来源，确认后追加\n" +
                "追加目标: 文件树右键 → 设为追加目标";

            Log.Info("MenuCommands：关于");
            MessageBox.Show(_window, text, "关于", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ---------------------------------------------------------------- 内部

        private void Placeholder(string label)
        {
            Log.Info("MenuCommands：菜单 " + label + "（待接入）");
            _window.SetStatus("菜单：" + label + "（待接入）");
        }

        /// <summary>最小 ICommand 包装：只为让 KeyBinding 能挂到上面，没有 CanExecute 逻辑。</summary>
        private sealed class Relay : ICommand
        {
            private readonly Action _action;

            public Relay(Action action) { _action = action; }

            public event EventHandler CanExecuteChanged { add { } remove { } }

            public bool CanExecute(object parameter) { return true; }

            public void Execute(object parameter) { _action(); }
        }
    }
}
