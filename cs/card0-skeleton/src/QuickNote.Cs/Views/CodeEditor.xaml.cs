using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.AvalonEdit.Document;
using QuickNote.Core;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 单个编辑器的封装（AvalonEdit）。**标签页管理不在这里**（那属 EditorPane / 批C），
    /// 本控件只负责：一个编辑区的文本、补全、草稿行内计算、换行、脏标记、光标通知。
    ///
    /// 与 py 版的对应关系：
    ///   · `_md_on_keypress`      → <see cref="OnTextEntering"/>（走 Core 的 MarkdownCompleter）
    ///   · `_md_on_enter`         → <see cref="OnPreviewKeyDown"/> 里的列表延续分支
    ///   · `_draft_calc_on_enter` → 同上里的草稿计算分支（走 Core 的 ExpressionEvaluator）
    ///   · `_toggle_word_wrap`    → <see cref="WordWrap"/>
    ///   · `update_cursor`        → <see cref="CaretChanged"/>
    ///   · 脏标记                  → <see cref="IsDirty"/> / <see cref="MarkSaved"/>
    ///
    /// ⚠ 说明（卡L 已补）：
    ///   · `calc_preview` 灰色预览 → <see cref="UpdateCalcPreview"/>（底部只读灰条，不写进正文）；
    ///     `Ctrl+Enter` 定格 → <see cref="PinCalcResult"/>（把结果重写进该行正文）。
    ///   · `_md_on_keypress` 的"按住 Ctrl 不触发"—— AvalonEdit 的 TextEntering 拿不到修饰键状态，
    ///     改在 PreviewKeyDown 前置判断，见 <see cref="OnPreviewKeyDown"/>。
    /// </summary>
    public partial class CodeEditor : UserControl
    {
        /// <summary>字号下限（Ctrl+滚轮缩放，域 5）。</summary>
        private const double MinFontSize = 8;

        /// <summary>字号上限（到边界后不再变化，不循环）。</summary>
        private const double MaxFontSize = 48;

        private readonly ExpressionEvaluator _evaluator = new ExpressionEvaluator();
        private bool _suppressDirty;
        private bool _markdownAutocomplete = true;
        private bool _draftCalculation = true;

        public CodeEditor()
        {
            InitializeComponent();

            Editor.TextArea.TextEntering += OnTextEntering;
            Editor.PreviewKeyDown += OnPreviewKeyDown;
            Editor.TextChanged += OnTextChanged;
            Editor.TextArea.Caret.PositionChanged += OnCaretPositionChanged;
            Editor.PreviewMouseWheel += OnPreviewMouseWheel;
        }

        /// <summary>
        /// 编辑区字号（域 5）。设置时钳到 8~48 并同步 <see cref="ICSharpCode.AvalonEdit.TextEditor.FontSize"/>。
        /// 刻意用 <c>new</c> 隐藏 <see cref="UserControl.FontSize"/>：后者是 WPF 字体继承用的 DP，
        /// 改它会连带影响本控件里所有子元素（含搜索条那类宿主控件），而本卡的语义是「只改这一个编辑器」。
        /// </summary>
        public new double FontSize
        {
            get { return Editor.FontSize; }
            set { ApplyFontSize(value); }
        }

        /// <summary>
        /// 按「滚轮格数」缩放：+1 = 放大 1pt，-1 = 缩小 1pt（超出边界就钳住，不循环）。
        /// 滚轮处理器与 selftest 共用这一条路径，避免测的和跑的不是同一段代码。
        /// </summary>
        public void ZoomBy(int steps)
        {
            if (steps == 0) return;
            ApplyFontSize(Editor.FontSize + steps);
        }

        private void ApplyFontSize(double size)
        {
            double clamped = size;
            if (clamped < MinFontSize) clamped = MinFontSize;
            if (clamped > MaxFontSize) clamped = MaxFontSize;

            Editor.FontSize = clamped;

            var sink = StatusRequested;
            if (sink != null)
            {
                sink("字号 " + clamped.ToString("0", CultureInfo.InvariantCulture));
            }
        }

        /// <summary>Ctrl+滚轮：只在本编辑区内缩放；不按 Ctrl 时交还给正常滚动。</summary>
        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control) return;

            e.Handled = true;                       // 吞掉滚动，避免"缩放的同时页面也滚了"
            ZoomBy(e.Delta > 0 ? 1 : -1);
        }

        /// <summary>底层 AvalonEdit 实例（批C 需要拿它做保存/重载）。</summary>
        public ICSharpCode.AvalonEdit.TextEditor Inner
        {
            get { return Editor; }
        }

        /// <summary>文本内容。赋值不会置脏（视为"加载"）。</summary>
        public string Text
        {
            get { return Editor.Text ?? string.Empty; }
            set
            {
                _suppressDirty = true;
                try
                {
                    Editor.Document.Text = value ?? string.Empty;
                    Editor.CaretOffset = 0;
                }
                finally
                {
                    _suppressDirty = false;
                }
                IsDirty = false;
                UpdateCalcPreview();
            }
        }

        /// <summary>
        /// 卡K2：外部（悬浮速记窗）写回文本。走 <c>Document.Text</c> 赋值 ⇒ 与用户键入同样置脏
        /// （<see cref="DirtyChanged"/> 照常投影到 Tab.Header），并尽量保留光标位置。
        /// 与 <see cref="Text"/> 的 setter 区别：那个是「加载」语义（抑制脏标记 + 光标归零）。
        /// </summary>
        public void SetTextFromExternal(string text)
        {
            string value = text ?? string.Empty;
            if (string.Equals(Editor.Text ?? string.Empty, value, StringComparison.Ordinal)) return;

            int caret = Editor.CaretOffset;
            Editor.Document.Text = value;       // TextChanged → IsDirty=true → DirtyChanged
            Editor.CaretOffset = Math.Min(caret, Editor.Document.TextLength);
        }

        /// <summary>是否按单词换行（注意：与 py 的 <c>word_wrap</c> 语义一致，false = 不换行）。</summary>
        public bool WordWrap
        {
            get { return Editor.WordWrap; }
            set { Editor.WordWrap = value; }
        }

        /// <summary>是否有未保存改动。</summary>
        public bool IsDirty { get; private set; }

        /// <summary>
        /// Markdown 补全总开关（配置 <c>md_autocomplete</c>，默认 true）。
        /// false 时**所有**补全入口都不触发：字符成对/列表续行都关，Tab 本来就没绑。
        /// 由 <see cref="Services.TabManager"/> 在新建/切换时下发，宿主不另存第二份。
        /// </summary>
        public bool MarkdownAutocomplete
        {
            get { return _markdownAutocomplete; }
            set { _markdownAutocomplete = value; }
        }

        /// <summary>
        /// 草稿行内计算总开关（配置 <c>draft_calc</c>，默认 true）。
        /// false 时回车与显式调用都不再求值，回车退回普通换行；灰色预览条同时整条关闭。
        /// </summary>
        public bool DraftCalculation
        {
            get { return _draftCalculation; }
            set
            {
                _draftCalculation = value;
                UpdateCalcPreview();
            }
        }

        /// <summary>卡L D14-08：灰色预览当前显示的文本（如 <c>= 3</c>；无预览为空串）。</summary>
        public string CalcPreviewText { get; private set; }

        /// <summary>卡L D14-08：灰色预览条是否可见（selftest 断言用）。</summary>
        public bool CalcPreviewVisible
        {
            get { return CalcPreviewBar != null && CalcPreviewBar.Visibility == Visibility.Visible; }
        }

        /// <summary>累计真正落地过的补全次数（selftest 用它对比开关前后，不读配置值）。</summary>
        public int CompletionCount { get; private set; }

        /// <summary>清零补全计数（selftest 对比两段用）。</summary>
        public void ResetCompletionCount()
        {
            CompletionCount = 0;
        }

        /// <summary>
        /// 模拟键入一个字符，走与真实键盘完全相同的补全路径（selftest 用：
        /// UI 自动化跑不了真键盘）。补全没接管时按普通键入把字符插进去。
        /// 返回是否真的应用了一次补全。
        /// </summary>
        public bool SimulateTyping(char ch)
        {
            bool completed = TryCompleteCharacter(ch);
            if (!completed)
            {
                int caret = Editor.CaretOffset;
                Editor.Document.Insert(caret, ch.ToString());
                Editor.CaretOffset = caret + 1;
            }
            return completed;
        }

        /// <summary>脏状态变化（true=变脏；false=保存后清）。</summary>
        public event Action<bool> DirtyChanged;

        /// <summary>光标行列变化（1 基，供状态栏）。</summary>
        public event Action<int, int> CaretChanged;

        /// <summary>卡AF：编辑区文本变化（含加载/外部写回），供宿主驱动实时预览。</summary>
        public event Action<CodeEditor> TextEdited;

        /// <summary>需要提示用户时的回调（如"计算失败：除零"），由宿主接到状态栏。</summary>
        public Action<string> StatusRequested { get; set; }

        /// <summary>标记为已保存（清脏标记）。</summary>
        public void MarkSaved()
        {
            if (!IsDirty) return;
            IsDirty = false;
            var h = DirtyChanged;
            if (h != null) h(false);
        }

        /// <summary>
        /// 直接触发一次草稿行内计算（等价于在当前行按回车）。
        /// 供 <c>--selftest --batche</c> 调用 —— UI 自动化跑不了真键盘。
        /// </summary>
        public bool RunDraftCalculation()
        {
            return TryDraftCalculation();
        }

        /// <summary>执行一次补全编辑（供显式调用与内部使用）。</summary>
        public void ApplyCompletion(CompletionEdit edit)
        {
            if (!edit.Handled) return;

            var doc = Editor.Document;
            var caret = Editor.CaretOffset;

            // 列表中断（删整行）走另一条路径
            if (edit.Backspaces > 0 && edit.InsertText.Length == 0)
            {
                var line = doc.GetLineByOffset(caret);
                var len = line.TotalLength;
                if (len > 0)
                {
                    doc.Remove(line.Offset, len);
                }
                return;
            }

            var start = caret - edit.Backspaces;
            if (start < 0) start = 0;

            // RunUpdate() 把"删 + 插 + 移光标"合成**一个撤销步**（对应 py 的 edit_separator()）
            using (doc.RunUpdate())
            {
                if (edit.Backspaces > 0)
                {
                    var del = Math.Min(edit.Backspaces, caret - start);
                    if (del > 0) doc.Remove(start, del);
                }

                if (edit.InsertText.Length > 0)
                {
                    doc.Insert(start, edit.InsertText);
                }

                var target = start + edit.CaretOffset;
                if (target < 0) target = 0;
                if (target > doc.TextLength) target = doc.TextLength;
                Editor.CaretOffset = target;
            }
        }

        // ---------------------------------------------------------------- 输入

        private void OnTextEntering(object sender, TextCompositionEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Text) || e.Text.Length != 1) return;

            var ch = e.Text[0];
            if (char.IsControl(ch)) return;

            // py 的 `event.state & 0x4`（按住 Ctrl 不触发）—— 这里靠 PreviewKeyDown 记的标志
            if (_ctrlDown) return;

            if (TryCompleteCharacter(ch)) e.Handled = true;   // 对应 py 的 return "break"
        }

        /// <summary>
        /// 单字符补全的唯一入口（真实键入与 selftest 共用）。
        /// <see cref="MarkdownAutocomplete"/> 关掉时直接返回 false，连匹配都不做。
        /// </summary>
        private bool TryCompleteCharacter(char ch)
        {
            if (!_markdownAutocomplete) return false;

            var doc = Editor.Document;
            var caret = Editor.CaretOffset;
            var line = doc.GetLineByOffset(caret);

            var before = doc.GetText(line.Offset, caret - line.Offset);
            var afterLen = line.EndOffset - caret;
            var after = afterLen > 0 ? doc.GetText(caret, afterLen) : string.Empty;

            var edit = MarkdownCompleter.OnCharacterTyped(before, after, ch);
            if (!edit.Handled) return false;

            ApplyCompletion(edit);
            CompletionCount++;
            return true;
        }

        private bool _ctrlDown;

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            _ctrlDown = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

            // 卡L D14-08：Ctrl+Enter = 把灰色预览「定格」为正文（与回车求值走同一个重写实现）
            if (e.Key == Key.Enter && _ctrlDown)
            {
                if (PinCalcResult()) e.Handled = true;
                return;
            }

            if (e.Key != Key.Enter) return;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift) return;
            if (_ctrlDown) return;

            // 1) 草稿行内计算优先（`= 1+2` 回车 → `= 1+2 = 3`）
            if (TryDraftCalculation())
            {
                e.Handled = true;
                return;
            }

            // 2) 列表延续 / 空标识符行中断（同样受 md_autocomplete 总开关控制）
            if (!_markdownAutocomplete) return;

            var doc = Editor.Document;
            var line = doc.GetLineByOffset(Editor.CaretOffset);
            var current = doc.GetText(line);
            var edit = MarkdownCompleter.OnEnter(current);
            if (edit.Handled)
            {
                e.Handled = true;
                ApplyCompletion(edit);
                CompletionCount++;
            }
        }

        private void OnTextChanged(object sender, EventArgs e)
        {
            // 卡L D14-08：预览要在「已脏」的后续键入里也刷新，所以放在脏判断之前
            UpdateCalcPreview();

            // 卡AF：文本变化通知宿主（实时预览防抖在宿主侧，CodeEditor 不持有渲染逻辑）
            var edited = TextEdited;
            if (edited != null)
            {
                try { edited(this); }
                catch (Exception ex) { Log.Warn("CodeEditor：TextEdited 处理失败：" + ex.Message); }
            }

            if (_suppressDirty) return;
            if (IsDirty) return;

            IsDirty = true;
            var h = DirtyChanged;
            if (h != null) h(true);
        }

        private void OnCaretPositionChanged(object sender, EventArgs e)
        {
            UpdateCalcPreview();

            var h = CaretChanged;
            if (h == null) return;
            h(Editor.TextArea.Caret.Line, Editor.TextArea.Caret.Column);
        }

        // ---------------------------------------------------------------- 草稿行内计算

        /// <summary>
        /// 卡L D14-08：刷新灰色计算预览。当前行形如 <c>= 1+2</c>（还没结果）时显示 <c>= 3</c>；
        /// 只更新预览条文本，**绝不写进 Document**。draft_calc=false 时整条关闭。
        /// 返回预览是否可见。
        /// </summary>
        public bool UpdateCalcPreview()
        {
            string preview;
            bool show = TryBuildCalcPreview(out preview);

            CalcPreviewText = show ? preview : string.Empty;

            if (CalcPreviewBar != null)
            {
                CalcPreviewBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
            if (CalcPreviewLabel != null)
            {
                CalcPreviewLabel.Text = show ? "计算：" + preview : string.Empty;
            }

            return show;
        }

        /// <summary>
        /// 卡L D14-08：Ctrl+Enter —— 把灰色预览「定格」为正文（复用回车求值的同一条重写路径，
        /// 所以 `= 1+2` 会变成 `= 1+2 = 3`）。返回是否真的求值并重写。
        /// </summary>
        public bool PinCalcResult()
        {
            bool ok = TryDraftCalculation();
            if (ok) UpdateCalcPreview();
            return ok;
        }

        private bool TryBuildCalcPreview(out string preview)
        {
            preview = null;

            // 配置 draft_calc=false：不求值、不显示灰条
            if (!_draftCalculation) return false;

            var doc = Editor.Document;
            if (doc == null) return false;
            if (Editor.CaretOffset < 0 || Editor.CaretOffset > doc.TextLength) return false;

            var line = doc.GetLineByOffset(Editor.CaretOffset);
            var raw = doc.GetText(line);

            var trimmed = raw.TrimStart();
            if (trimmed.Length < 2 || trimmed[0] != '=') return false;

            var body = trimmed.Substring(1).Trim();
            if (body.Length == 0) return false;

            // 已经是 `= expr = result`（已定格）→ 不再预览，避免和正文重复
            if (body.IndexOf('=') >= 0) return false;

            double value;
            try
            {
                value = _evaluator.Evaluate(body);
            }
            catch (ExpressionException)
            {
                return false;
            }

            preview = "= " + FormatNumber(value);
            return true;
        }

        /// <summary>
        /// 当前行以 `=` 开头时求值，并把整行重写成 `= expr = result`。
        /// py 版还支持"已有结果时重算"（第二个 `=` 为分隔符，因为求值器白名单不含比较运算符），这里同样支持。
        /// </summary>
        private bool TryDraftCalculation()
        {
            // 配置 draft_calc=false：不求值、不接管回车（落回普通换行）
            if (!_draftCalculation) return false;

            var doc = Editor.Document;
            var line = doc.GetLineByOffset(Editor.CaretOffset);
            var raw = doc.GetText(line);

            var trimmed = raw.TrimStart();
            if (trimmed.Length < 2 || trimmed[0] != '=') return false;

            var body = trimmed.Substring(1).Trim();
            if (body.Length == 0) return false;

            // 已成形 `expr = result` → 只取前面那段 expr 重算
            var expr = body;
            var sep = body.IndexOf('=');
            if (sep > 0) expr = body.Substring(0, sep).Trim();
            if (expr.Length == 0) return false;

            double value;
            try
            {
                value = _evaluator.Evaluate(expr);
            }
            catch (ExpressionException ex)
            {
                var s = StatusRequested;
                if (s != null) s("计算失败：" + ex.Message);
                return true;    // 已经接管这次回车，不换行
            }

            var indent = raw.Substring(0, raw.Length - trimmed.Length);
            var rebuilt = indent + "= " + expr + " = " + FormatNumber(value);

            // 已定格且结果未变（`= 1+2 = 3` 再按回车）：不再接管，交还默认回车插入换行。
            // 否则每次回车都重写同一行并 e.Handled=true → 光标被卡在这一行，永远换不了行（2026-12-24 用户报）。
            if (string.Equals(rebuilt, raw, StringComparison.Ordinal))
            {
                return false;
            }

            using (doc.RunUpdate())
            {
                doc.Replace(line.Offset, line.Length, rebuilt);
                Editor.CaretOffset = line.Offset + rebuilt.Length;
            }

            return true;
        }

        private static string FormatNumber(double v)
        {
            if (double.IsNaN(v)) return "nan";
            if (double.IsPositiveInfinity(v)) return "inf";
            if (double.IsNegativeInfinity(v)) return "-inf";

            // 整数结果不显示小数点（py 版同样是整数直出）
            if (Math.Abs(v) < 1e15 && Math.Abs(v - Math.Round(v)) < 1e-10)
            {
                return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
            }

            return v.ToString("0.############", CultureInfo.InvariantCulture);
        }
    }
}
