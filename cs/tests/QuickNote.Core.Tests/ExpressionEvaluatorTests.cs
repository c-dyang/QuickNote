using System;
using QuickNote.Core;
using Xunit;

namespace QuickNote.Core.Tests
{
    /// <summary>
    /// 受限表达式求值器 —— 行为对齐 py 版 `_safe_eval` / `_eval_node`。
    /// 每条 InlineData 都能在 py 版里找到对应：同一串输入，两边必须给同一结果/同一类错误。
    /// </summary>
    public class ExpressionEvaluatorTests
    {
        private static double Eval(string expr) => new ExpressionEvaluator().Evaluate(expr);

        private static string Err(string expr)
        {
            var ex = Record.Exception(() => new ExpressionEvaluator().Evaluate(expr));
            Assert.NotNull(ex);
            Assert.IsType<ExpressionException>(ex);
            return ex.Message;
        }

        [Theory]
        [InlineData("1+2*3", 7)]
        [InlineData("(1+2)*3", 9)]
        [InlineData("10-2-3", 5)]            // 左结合
        [InlineData("100/5/2", 10)]          // 左结合
        [InlineData("10%3", 1)]
        [InlineData("2**10", 1024)]
        [InlineData("2**3**2", 512)]         // 幂右结合
        [InlineData("-2**2", -4)]            // 幂优先于一元负号（py: -4）
        [InlineData("2**-1", 0.5)]
        [InlineData("--3", 3)]
        [InlineData("1e3", 1000)]
        [InlineData(".5+0.25", 0.75)]
        [InlineData("1 + 2 * 3", 7)]         // 空白容忍
        [InlineData("0.5*4", 2)]
        public void Arithmetic(string expr, double expected)
        {
            Assert.Equal(expected, Eval(expr), 10);
        }

        [Theory]
        [InlineData("sqrt(16)", 4)]
        [InlineData("pow(2,10)", 1024)]
        [InlineData("max(1,5,3)", 5)]
        [InlineData("min(2,8)", 2)]
        [InlineData("abs(-7)", 7)]
        [InlineData("ceil(2.1)", 3)]
        [InlineData("floor(2.9)", 2)]
        [InlineData("int(-2.7)", -2)]        // 向零截断（py 的 int()）
        [InlineData("int(2.9)", 2)]
        [InlineData("log10(1000)", 3)]
        [InlineData("log2(8)", 3)]
        [InlineData("exp(0)", 1)]
        [InlineData("sin(0)", 0)]
        [InlineData("float(3)", 3)]
        public void Functions(string expr, double expected)
        {
            Assert.Equal(expected, Eval(expr), 10);
        }

        /// <summary>
        /// py 的 round() 是银行家舍入（round(2.5)=2、round(3.5)=4）。
        /// C# 默认 Math.Round 也是 ToEven，但用 AwayFromZero 就会错成 3 —— 这条专门钉死它。
        /// </summary>
        [Theory]
        [InlineData("round(2.5)", 2)]
        [InlineData("round(3.5)", 4)]
        [InlineData("round(-2.5)", -2)]
        [InlineData("round(2.4)", 2)]
        [InlineData("round(2.6)", 3)]
        public void RoundUsesBankersRounding(string expr, double expected)
        {
            Assert.Equal(expected, Eval(expr), 10);
        }

        [Fact]
        public void Constants_AreAvailable()
        {
            Assert.Equal(Math.PI, Eval("pi"), 10);
            Assert.Equal(Math.E, Eval("e"), 10);
            Assert.Equal(Math.PI * 2, Eval("tau"), 10);
            Assert.True(double.IsPositiveInfinity(Eval("inf")));
            Assert.True(double.IsNaN(Eval("nan")));
        }

        [Fact]
        public void Ans_UnavailableBeforeFirstResult()
        {
            var ev = new ExpressionEvaluator();
            Assert.Contains("ans", Err2(ev, "ans"));
        }

        [Fact]
        public void Ans_CarriesLastResult()
        {
            var ev = new ExpressionEvaluator();
            Assert.Equal(7, ev.Evaluate("1+2*3"), 10);
            Assert.Equal(14, ev.Evaluate("ans*2"), 10);
            Assert.Equal(14, ev.LastAnswer.Value, 10);   // ans*2 之后 LastAnswer 是 14
        }

        [Theory]
        [InlineData("1/0", "除零")]
        [InlineData("10%0", "除零")]
        [InlineData("sqrt(1,2)", "需要")]
        [InlineData("pi(1)", "未知函数")]
        [InlineData("foo", "未知名称")]
        [InlineData("foo(1)", "未知函数")]
        [InlineData("(1+2", "括号未闭合")]
        [InlineData("1+2)", "多余的符号")]
        [InlineData("1 2", "多余的符号")]
        [InlineData("", "语法错误")]
        [InlineData("   ", "语法错误")]
        [InlineData("1@2", "不支持的字符")]
        [InlineData("SQRT(16)", "未知函数")]   // 大小写敏感，与 py 一致
        public void Errors_AreChineseShortPhrases(string expr, string fragment)
        {
            Assert.Contains(fragment, Err(expr));
        }

        private static string Err2(ExpressionEvaluator ev, string expr)
        {
            var ex = Record.Exception(() => ev.Evaluate(expr));
            Assert.NotNull(ex);
            Assert.IsType<ExpressionException>(ex);
            return ex.Message;
        }

        [Fact]
        public void Throws_ExpressionException_NotOther()
        {
            var ex = Record.Exception(() => Eval("1/0"));
            Assert.IsType<ExpressionException>(ex);
        }
    }
}
