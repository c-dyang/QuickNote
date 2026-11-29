using QuickNote.Core;
using Xunit;

namespace QuickNote.Core.Tests
{
    /// <summary>
    /// Markdown 自动补全 —— 断言按 py 版**字面语义**写。
    /// 其中有两条是"疑为 py 缺陷"的行为证据（见 <see cref="Suspected_py_quirk"/>），
    /// 它们现在必须通过，因为对齐阶段要的是"一模一样"，不是"更好"。
    /// </summary>
    public class MarkdownCompleterTests
    {
        // ---------------------------------------------------------------- 成对标点

        [Theory]
        [InlineData('(', "", "()", 1)]
        [InlineData('[', "", "[]", 1)]
        [InlineData('{', "", "{}", 1)]
        [InlineData('"', "", "\"\"", 1)]
        [InlineData('(', " 后续", "()", 1)]     // 右邻是空格 → 展开
        [InlineData('[', ")", "[]", 1)]         // 右邻是 ) → 展开
        [InlineData('(', "]", "()", 1)]
        public void Pairs_ExpandWhenRightNeighbourIsBlank(char ch, string after, string insert, int caret)
        {
            var e = MarkdownCompleter.OnCharacterTyped("abc", after, ch);
            Assert.True(e.Handled);
            Assert.Equal(0, e.Backspaces);
            Assert.Equal(insert, e.InsertText);
            Assert.Equal(caret, e.CaretOffset);
        }

        [Theory]
        [InlineData('(', "abc")]      // 右邻是字母 → 不展开，避免打断正常输入
        [InlineData('[', "1")]
        [InlineData('{', "x")]
        public void Pairs_DoNotExpandWhenRightNeighbourHasContent(char ch, string after)
        {
            var e = MarkdownCompleter.OnCharacterTyped("", after, ch);
            Assert.False(e.Handled);
        }

        [Theory]
        [InlineData('a')]
        [InlineData('1')]
        [InlineData('，')]
        [InlineData('\0')]
        public void OrdinaryChars_AreNotHandled(char ch)
        {
            Assert.False(MarkdownCompleter.OnCharacterTyped("text", "", ch).Handled);
        }

        // ---------------------------------------------------------------- 模式展开

        [Fact]
        public void Bold_ExpandsOnlyWhenTwoStarsAlreadyPresent()
        {
            // 光标前已有 `**`，再输入一个 * → 展开成 ****，光标居中
            var e = MarkdownCompleter.OnCharacterTyped("x**", "", '*');
            Assert.True(e.Handled);
            Assert.Equal(2, e.Backspaces);
            Assert.Equal("****", e.InsertText);
            Assert.Equal(2, e.CaretOffset);
        }

        [Fact]
        public void Strikethrough_Expands()
        {
            var e = MarkdownCompleter.OnCharacterTyped("~~", "", '~');
            Assert.True(e.Handled);
            Assert.Equal("~~~~", e.InsertText);
            Assert.Equal(2, e.CaretOffset);
        }

        [Fact]
        public void Image_Expands()
        {
            var e = MarkdownCompleter.OnCharacterTyped("![", "", 'a');   // 触发串是 `![`，字符任意
            Assert.True(e.Handled);
            Assert.Equal(2, e.Backspaces);
            Assert.Equal("![]()", e.InsertText);
            Assert.Equal(2, e.CaretOffset);   // 光标落在 [ ] 之间
        }

        [Fact]
        public void InlineCode_Expands()
        {
            var e = MarkdownCompleter.OnCharacterTyped("x`", "", '`');
            Assert.True(e.Handled);
            Assert.Equal(1, e.Backspaces);
            Assert.Equal("``", e.InsertText);
            Assert.Equal(1, e.CaretOffset);
        }

        [Fact]
        public void FencedCode_ExpandsAndSkipsSingleBacktickPath()
        {
            // 光标前已是三连 → 单引号规则让位，走 ``` 规则
            var e = MarkdownCompleter.OnCharacterTyped("```", "", '`');
            Assert.True(e.Handled);
            Assert.Equal(3, e.Backspaces);
            Assert.Equal("```\n\n```", e.InsertText);
            Assert.Equal(4, e.CaretOffset);    // 光标落在第一行 ``` 之后（8 - 4 = 4）
        }

        // ---------------------------------------------------------------- 跳过规则

        [Fact]
        public void Bold_SkipsWhenClosingAlreadyPresent()
        {
            var e = MarkdownCompleter.OnCharacterTyped("x**", "**tail", '*');
            Assert.False(e.Handled);
        }

        [Fact]
        public void Strikethrough_SkipsWhenClosingAlreadyPresent()
        {
            var e = MarkdownCompleter.OnCharacterTyped("~~", "~~", '~');
            Assert.False(e.Handled);
        }

        [Fact]
        public void InlineCode_SkipsWhenNextIsBacktick()
        {
            var e = MarkdownCompleter.OnCharacterTyped("x`", "`y", '`');
            Assert.False(e.Handled);
        }

        [Fact]
        public void FencedCode_SkipsWhenClosingAlreadyPresent()
        {
            var e = MarkdownCompleter.OnCharacterTyped("```", "```", '`');
            Assert.False(e.Handled);
        }

        // ---------------------------------------------------------------- 疑点证据（必须通过）

        /// <summary>
        /// 这两条是"py 版字面行为"的证据，不是我们想要的目标行为：
        /// 打**两个** `*` 不会闭合，必须已经有 `**` 再打第三个才会展开。
        /// 真机对齐时若发现 py 实际是"打两个就闭合"，说明模型算错了，改这里 + 改实现。
        /// </summary>
        public class Suspected_py_quirk
        {
            [Fact]
            public void TwoStarsAlone_DoNotTrigger()
            {
                var e = MarkdownCompleter.OnCharacterTyped("x*", "", '*');
                Assert.False(e.Handled);
            }

            [Fact]
            public void ChecklistPattern_IsEffectivelyUnreachable()
            {
                // 输入 '[' 时成对规则先拦截（右邻为空 → 插入 []）
                var e = MarkdownCompleter.OnCharacterTyped("- ", "", '[');
                Assert.True(e.Handled);
                Assert.Equal("[]", e.InsertText);

                // 要走 `- [` 模式，光标前必须**已经**是 `- [`，而那时 '[' 已输入过
                var e2 = MarkdownCompleter.OnCharacterTyped("- [", "", 'x');
                Assert.True(e2.Handled);
                Assert.Equal("- [ ] ", e2.InsertText);
                Assert.Equal(6, e2.CaretOffset);
            }
        }

        // ---------------------------------------------------------------- 列表延续

        [Theory]
        [InlineData("- item", "\n- ", 3)]
        [InlineData("* item", "\n* ", 3)]
        [InlineData("+ item", "\n+ ", 3)]
        [InlineData("  - item", "\n  - ", 5)]
        [InlineData("1. item", "\n2. ", 4)]
        [InlineData(" 12. item", "\n 13. ", 6)]
        [InlineData("9. x", "\n10. ", 5)]
        public void Enter_ContinuesLists(string line, string insert, int caret)
        {
            var e = MarkdownCompleter.OnEnter(line);
            Assert.True(e.Handled);
            Assert.Equal(0, e.Backspaces);
            Assert.Equal(insert, e.InsertText);
            Assert.Equal(caret, e.CaretOffset);
        }

        [Theory]
        [InlineData("-")]
        [InlineData("*")]
        [InlineData("+")]
        [InlineData("  -")]
        [InlineData("1.")]
        [InlineData("  3.")]
        public void Enter_OnEmptyMarker_DeletesTheLine(string line)
        {
            var e = MarkdownCompleter.OnEnter(line);
            Assert.True(e.Handled);
            Assert.Equal(line.Length, e.Backspaces);
            Assert.Equal("", e.InsertText);
        }

        [Theory]
        [InlineData("plain text")]
        [InlineData("")]
        [InlineData("# 标题")]
        [InlineData("> 引用")]
        public void Enter_OnOrdinaryText_DoesNothing(string line)
        {
            Assert.False(MarkdownCompleter.OnEnter(line).Handled);
        }

        [Fact]
        public void Enter_DoesNotConfuseIndentedNumberedWithPlainText()
        {
            var e = MarkdownCompleter.OnEnter("   5. 第五项");
            Assert.True(e.Handled);
            Assert.Equal("\n   6. ", e.InsertText);
        }
    }
}
