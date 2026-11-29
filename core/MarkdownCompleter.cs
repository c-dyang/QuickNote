using System;
using System.Text.RegularExpressions;

namespace QuickNote.Core
{
    /// <summary>
    /// 一次补全动作的编辑指令。UI 层只负责执行（删 N 个、插一串、定位光标），
    /// 不含任何控件知识 —— 这样纯逻辑可单测，AvalonEdit 那层只剩接线。
    /// </summary>
    public readonly struct CompletionEdit
    {
        public static readonly CompletionEdit None = new CompletionEdit(false, 0, "", 0);

        public CompletionEdit(bool handled, int backspaces, string insertText, int caretOffset)
        {
            Handled = handled;
            Backspaces = backspaces;
            InsertText = insertText ?? "";
            CaretOffset = caretOffset;
        }

        /// <summary>是否接管这次按键（对应 py 的 <c>return "break"</c>）。</summary>
        public bool Handled { get; }

        /// <summary>从光标左侧删掉几个字符（= 触发串长度）。</summary>
        public int Backspaces { get; }

        /// <summary>要插入的文本。</summary>
        public string InsertText { get; }

        /// <summary>光标相对 <see cref="InsertText"/> 起点的位置。</summary>
        public int CaretOffset { get; }

        public override string ToString()
            => Handled ? $"bs={Backspaces} ins='{InsertText}' caret={CaretOffset}" : "none";
    }

    /// <summary>
    /// Markdown 自动补全 —— 对齐 py 版 <c>_md_on_keypress</c> / <c>_md_on_enter</c> 的**字面语义**。
    ///
    /// ⚠ 三处按字面实现、但疑为 py 版缺陷的地方（已标注，真机对齐时逐条确认）：
    ///   1. <c>**</c> / <c>~~</c>：检测的是「光标前**已经**是 `**`」，所以必须**已经有两个 `*`**
    ///      再输入第三个才会展开。直觉上的「打两个就闭合」不会发生。
    ///   2. <c>- [</c>：成对规则先于模式规则拦截 `[`，且模式又要求光标前已含 `- [`，
    ///      实际触发窗口极窄，很可能从未生效。
    ///   3. <c>`</c> 与 <c>```</c> 靠 skip 规则共存（前者跳过"前面已是三连"的情况）。
    /// 对齐原则：**先照 py 字面，不"顺手修正"**；真机实测确认后再决定是否改。
    /// </summary>
    public static class MarkdownCompleter
    {
        /// <summary>成对标点（py <c>_MD_PAIRS</c>）。</summary>
        private static readonly (char Open, char Close)[] Pairs =
        {
            ('(', ')'), ('{', '}'), ('[', ']'), ('"', '"'), ('\'', '\''),
        };

        /// <summary>展开条件的右邻白名单（py: <c>" \t\n)]}"</c>）。</summary>
        private const string ExpandTrailingOk = " \t\n)]}\"";

        /// <summary>
        /// 模式表（py <c>_MD_PATTERNS</c> 原序）。第三项 = 光标从插入文本末尾往回数几位。
        /// </summary>
        private static readonly (string Trigger, string Insert, int CaretFromEnd)[] Patterns =
        {
            ("**",  "****",        2),
            ("~~",  "~~~~",        2),
            ("![",  "![]()",       3),
            ("`",   "``",          1),
            ("```", "```\n\n```",  4),
            ("- [", "- [ ] ",      0),
        };

        private static readonly Regex NumListLine = new Regex(@"^(\s*)(\d+)\.\s+(.+)$", RegexOptions.Compiled);
        private static readonly Regex NumEmptyLine = new Regex(@"^(\s*)(\d+)\.\s*$", RegexOptions.Compiled);
        private static readonly Regex BulletLine = new Regex(@"^(\s*)([-*+])\s+(.+)$", RegexOptions.Compiled);

        /// <summary>
        /// 输入一个可打印字符之前的判断。
        /// </summary>
        /// <param name="lineBefore">光标左侧、同一行内的文本（**不含**即将输入的字符）。</param>
        /// <param name="lineAfter">光标右侧、同一行内的文本。</param>
        /// <param name="ch">即将输入的字符。</param>
        public static CompletionEdit OnCharacterTyped(string lineBefore, string lineAfter, char ch)
        {
            lineBefore = lineBefore ?? "";
            lineAfter = lineAfter ?? "";

            if (ch == '\0' || ch == '\r' || ch == '\n') return CompletionEdit.None;

            // ---- 1. 成对标点（py 在模式之前检查）----
            foreach (var p in Pairs)
            {
                if (p.Open != ch) continue;

                var nextOk = lineAfter.Length == 0 || ExpandTrailingOk.IndexOf(lineAfter[0]) >= 0;
                if (!nextOk) return CompletionEdit.None;

                // 插入 ch + close，光标落在两个字符中间
                return new CompletionEdit(true, 0, new string(new[] { ch, p.Close }), 1);
            }

            // ---- 2. 模式触发 ----
            for (var i = 0; i < Patterns.Length; i++)
            {
                var pat = Patterns[i];
                if (!EndsWith(lineBefore, pat.Trigger)) continue;
                if (ShouldSkip(i, lineBefore, lineAfter)) continue;

                var insert = pat.Insert;
                var caret = insert.Length - pat.CaretFromEnd;
                if (caret < 0) caret = 0;
                if (caret > insert.Length) caret = insert.Length;

                return new CompletionEdit(true, pat.Trigger.Length, insert, caret);
            }

            return CompletionEdit.None;
        }

        /// <summary>
        /// 回车前的判断（列表延续）。返回的 <see cref="CompletionEdit.InsertText"/> 含前导 <c>\n</c>。
        /// </summary>
        /// <param name="currentLine">当前行全文（不含换行）。</param>
        public static CompletionEdit OnEnter(string currentLine)
        {
            currentLine = currentLine ?? "";

            // ---- 空标识符行 → 删掉该行（中断列表）----
            var trimmed = currentLine.Trim();
            if (trimmed == "-" || trimmed == "*" || trimmed == "+")
            {
                return new CompletionEdit(true, currentLine.Length, "", 0);
            }

            // ---- 空序数行 → 删掉该行 ----
            if (NumEmptyLine.IsMatch(currentLine))
            {
                return new CompletionEdit(true, currentLine.Length, "", 0);
            }

            // ---- 续编号列表：1. xxx → 2. ----
            var m = NumListLine.Match(currentLine);
            if (m.Success)
            {
                var indent = m.Groups[1].Value;
                if (int.TryParse(m.Groups[2].Value, out var num) && num < int.MaxValue)
                {
                    var text = "\n" + indent + (num + 1) + ". ";
                    return new CompletionEdit(true, 0, text, text.Length);
                }
            }

            // ---- 续无序列表：- xxx → - ----
            var b = BulletLine.Match(currentLine);
            if (b.Success)
            {
                var indent = b.Groups[1].Value;
                var marker = b.Groups[2].Value;
                var text = "\n" + indent + marker + " ";
                return new CompletionEdit(true, 0, text, text.Length);
            }

            return CompletionEdit.None;
        }

        // ---------------------------------------------------------------- 跳过规则

        private static bool ShouldSkip(int patternIndex, string lineBefore, string lineAfter)
        {
            var trigger = Patterns[patternIndex].Trigger;

            // ** / ~~：右邻已是同样闭符 → 不重复展开
            if (trigger == "**" && StartsWith(lineAfter, "**")) return true;
            if (trigger == "~~" && StartsWith(lineAfter, "~~")) return true;

            // 单反引号：右邻已是 ` → skip；光标前已是三连反引号 → 交给 ``` 处理
            if (trigger == "`")
            {
                if (lineAfter.Length > 0 && lineAfter[0] == '`') return true;
                if (EndsWith(lineBefore, "```")) return true;
                // 当前光标前恰好是三连（lineBefore 以 ``` 结尾）时已上跳；
                // py 原判据是 line[col-3:col]，此处等价。
                if (lineBefore.Length >= 3 && lineBefore.EndsWith("```", StringComparison.Ordinal)) return true;
            }

            // 三反引号：右邻已是 ``` → skip
            if (trigger == "```" && StartsWith(lineAfter, "```")) return true;

            return false;
        }

        private static bool EndsWith(string s, string suffix)
            => s.Length >= suffix.Length && s.EndsWith(suffix, StringComparison.Ordinal);

        private static bool StartsWith(string s, string prefix)
            => s.Length >= prefix.Length && s.StartsWith(prefix, StringComparison.Ordinal);
    }
}
