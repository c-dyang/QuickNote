using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 搜索条：开/关（批B）+ 上一个/下一个/循环（批D，域 11）。
    ///
    /// 查找算法刻意不换控件、不用 AvalonEdit 的 SearchPanel：
    ///   · 目标文本 = <see cref="SearchTarget"/> 返回的编辑器里的 <c>Text</c>；
    ///   · 匹配用 <c>IndexOf(term, start, StringComparison.OrdinalIgnoreCase)</c>（大小写不敏感，结果稳定）；
    ///   · 循环 = IndexOf 到末尾返回 -1 时从 0 重来，反向则从末尾 LastIndexOf；
    ///   · 命中只做 <c>Editor.Select(offset, length)</c>，无命中**不动选区/光标**。
    ///
    /// 显隐状态继续用自身 <see cref="UIElement.Visibility"/> 表达，
    /// 这样 IsOpen 与界面上看得见看不见永远是同一件事，不会各说一套。
    /// </summary>
    public partial class SearchBar : UserControl
    {
        public SearchBar()
        {
            InitializeComponent();
            Query.PreviewKeyDown += OnQueryPreviewKeyDown;
        }

        /// <summary>宿主（EditorWindow）塞进来的状态栏出口；未设置时只写日志。</summary>
        public Action<string> StatusSink { get; set; }

        /// <summary>
        /// 当前要搜索的编辑器（宿主接 EditorPane.Manager.CurrentDocument.Editor）。
        /// 用委托而不是直接持有 CodeEditor，标签切换后自然指向新的那个，不需要重新接线。
        /// </summary>
        public Func<CodeEditor> SearchTarget { get; set; }

        /// <summary>搜索条当前是否展开。</summary>
        public bool IsOpen
        {
            get { return Visibility == Visibility.Visible; }
        }

        /// <summary>展开并把键盘焦点放进输入框（宿主再次按搜索快捷键即调用它）。</summary>
        public void Open()
        {
            Visibility = Visibility.Visible;
            if (Query.Text == null) Query.Text = string.Empty;
            Query.SelectAll();
            Query.Focus();
            Keyboard.Focus(Query);   // 窗口未激活时 Focus() 会失败，再补一次键盘焦点
        }

        /// <summary>收起搜索条（不改变已输入的文字，下次展开还在）。</summary>
        public void Close()
        {
            Visibility = Visibility.Collapsed;
        }

        // ---------------------------------------------------------------- 查找导航（域 11）

        /// <summary>F3 / Enter / 「下一个」：从当前选区末尾往后找，越过末尾回到文首。</summary>
        public bool FindNext()
        {
            return Find(1);
        }

        /// <summary>Shift+F3 / Shift+Enter / 「上一个」：从当前选区起点往前找，越过文首回到文末。</summary>
        public bool FindPrev()
        {
            return Find(-1);
        }

        /// <summary>
        /// direction &gt; 0 向后、&lt; 0 向前。返回是否命中；空查询词直接返回（什么都不做，不报错）。
        /// 无命中时只写状态栏「未找到: 词」，**不移动光标/选区**。
        /// </summary>
        public bool Find(int direction)
        {
            string term = Query.Text ?? string.Empty;
            if (term.Length == 0) return false;     // 空查询：静默，不报错也不动光标

            var editor = SearchTarget == null ? null : SearchTarget();
            if (editor == null)
            {
                SetStatus("未找到: " + term);
                return false;
            }

            string text = editor.Text ?? string.Empty;
            if (text.Length == 0)
            {
                SetStatus("未找到: " + term);
                return false;
            }

            int selStart = editor.Inner.SelectionStart;
            int selLength = editor.Inner.SelectionLength;

            int offset;
            if (direction > 0)
            {
                // 已有选区就跳过它，避免"按 F3 原地打转"
                int start = selStart + selLength;
                if (start >= text.Length) start = 0;

                offset = text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
                if (offset < 0 && start > 0)
                {
                    // 到文末没找到 → 回文首再来一遍（循环）
                    offset = text.IndexOf(term, 0, start, StringComparison.OrdinalIgnoreCase);
                }
            }
            else
            {
                int from = selStart - 1;
                if (from >= text.Length) from = text.Length - 1;

                if (from < 0)
                {
                    // 光标在文首 → 直接从文末往上找（循环）
                    offset = text.LastIndexOf(term, text.Length - 1, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    offset = text.LastIndexOf(term, from, StringComparison.OrdinalIgnoreCase);
                    if (offset < 0 && from < text.Length - 1)
                    {
                        // 到文首没找到 → 回文末再来一遍（循环）
                        offset = text.LastIndexOf(term, text.Length - 1, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }

            if (offset < 0)
            {
                SetStatus("未找到: " + term);
                Log.Info("SearchBar：未找到 " + term + "（方向 " + direction + "）");
                return false;
            }

            int total = CountMatches(text, term);
            int ordinal = CountMatches(text, term, offset) + 1;

            editor.Inner.Select(offset, term.Length);
            editor.Inner.TextArea.Caret.BringCaretToView();

            SetStatus("已找到 " + total + " 处中的第 " + ordinal + " 处");
            Log.Info("SearchBar：命中 " + term + " @" + offset + "（" + ordinal + "/" + total + "）");
            return true;
        }

        /// <summary>数 text 里 term 的出现次数；end 限定只数 offset &lt; end 的那些（算序号用）。</summary>
        private static int CountMatches(string text, string term, int end = int.MaxValue)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(term)) return 0;

            int count = 0;
            int i = 0;
            while (i < text.Length && i < end)
            {
                int at = text.IndexOf(term, i, StringComparison.OrdinalIgnoreCase);
                if (at < 0 || at >= end) break;

                count++;
                i = at + term.Length;   // 不重叠计数（"aaa" 里数 "aa" 得 1）
            }
            return count;
        }

        // ---------------------------------------------------------------- 交互

        private void OnQueryPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
                Log.Info("SearchBar：Esc → 收起");
                return;
            }

            if (e.Key != Key.Enter) return;

            e.Handled = true;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift) FindPrev();
            else FindNext();
        }

        private void OnPrevClick(object sender, RoutedEventArgs e)
        {
            FindPrev();
        }

        private void OnNextClick(object sender, RoutedEventArgs e)
        {
            FindNext();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void SetStatus(string text)
        {
            var sink = StatusSink;
            if (sink != null) sink(text);
        }
    }
}
