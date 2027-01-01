using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace QuickNote.Core
{
    /// <summary>
    /// 受限表达式求值器 —— 对齐 py 版 <c>_safe_eval</c> / <c>_eval_node</c> 的行为。
    ///
    /// 存在的理由：py 版用一个 AST 白名单做行内计算（草稿里 `= 1+2*3` 回车得 7）。
    /// C# 没有 <c>ast</c> 模块，而 <c>DataView.Compute</c> 语义不等价、
    /// 反射/Eval 允许任意代码执行（安全倒退）。所以这里手写
    /// **词法 → 递归下降 → 求值** 三段，白名单是"运算符 + 函数 + 常量"三张表。
    ///
    /// 刻意不做的事：不赋值、不比较、不字符串、不属性访问、不循环。表达式里出现
    /// 这些一律 <see cref="ExpressionException"/>。
    /// </summary>
    public sealed class ExpressionEvaluator
    {
        /// <summary>上一次结果，供 <c>ans</c> 引用（对应 py 的 <c>_last_ans</c>）。</summary>
        public double? LastAnswer { get; set; }

        /// <summary>求值。失败抛 <see cref="ExpressionException"/>，消息为中文短句（与 py 版文案对齐）。</summary>
        public double Evaluate(string expression)
        {
            if (expression == null) throw new ExpressionException("语法错误");
            var src = expression.Trim();
            if (src.Length == 0) throw new ExpressionException("语法错误");

            var parser = new Parser(Tokenize(src), LastAnswer);
            var value = parser.ParseAll();
            LastAnswer = value;
            return value;
        }

        // ---------------------------------------------------------------- 词法

        private enum Kind { Number, Identifier, Operator, LParen, RParen, Comma, End }

        private struct Token
        {
            public Kind Kind;
            public string Text;
            public double Number;
            public int Pos;
        }

        private static List<Token> Tokenize(string s)
        {
            var list = new List<Token>(16);
            var i = 0;
            while (i < s.Length)
            {
                var c = s[i];

                if (char.IsWhiteSpace(c)) { i++; continue; }

                if (c == '(') { list.Add(Tok(Kind.LParen, "(", i)); i++; continue; }
                if (c == ')') { list.Add(Tok(Kind.RParen, ")", i)); i++; continue; }
                if (c == ',') { list.Add(Tok(Kind.Comma, ",", i)); i++; continue; }

                // 数字：123 / 1.5 / .5 / 1e-3 / 2.5E+10
                if (char.IsDigit(c) || (c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
                {
                    var start = i;
                    while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
                    if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
                    {
                        var save = i;
                        i++;
                        if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                        if (i < s.Length && char.IsDigit(s[i]))
                        {
                            while (i < s.Length && char.IsDigit(s[i])) i++;
                        }
                        else
                        {
                            i = save; // 不是指数，退回去（如 `2e` 视为 2 后跟未知名）
                        }
                    }

                    var span = s.Substring(start, i - start);
                    if (!double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                        throw new ExpressionException("数字格式错误: " + span);
                    list.Add(new Token { Kind = Kind.Number, Text = span, Number = num, Pos = start });
                    continue;
                }

                // 标识符：字母/下划线开头
                if (char.IsLetter(c) || c == '_')
                {
                    var start = i;
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                    list.Add(Tok(Kind.Identifier, s.Substring(start, i - start), start));
                    continue;
                }

                // 运算符：** 优先于 *
                if (c == '*' && i + 1 < s.Length && s[i + 1] == '*')
                {
                    list.Add(Tok(Kind.Operator, "**", i)); i += 2; continue;
                }
                if (c == '+' || c == '-' || c == '*' || c == '/' || c == '%')
                {
                    list.Add(Tok(Kind.Operator, c.ToString(), i)); i++; continue;
                }

                throw new ExpressionException("不支持的字符: " + c);
            }

            list.Add(Tok(Kind.End, "", s.Length));
            return list;

            Token Tok(Kind k, string t, int p) => new Token { Kind = k, Text = t, Pos = p };
        }

        // ---------------------------------------------------------------- 语法

        private sealed class Parser
        {
            private readonly List<Token> _tokens;
            private readonly double? _lastAnswer;
            private int _i;

            public Parser(List<Token> tokens, double? lastAnswer)
            {
                _tokens = tokens;
                _lastAnswer = lastAnswer;
            }

            private Token Cur => _tokens[_i];

            public double ParseAll()
            {
                var v = ParseExpr();
                if (Cur.Kind != Kind.End)
                    throw new ExpressionException("多余的符号: " + (Cur.Text.Length > 0 ? Cur.Text : "<end>"));
                return v;
            }

            // 加减（左结合）
            private double ParseExpr()
            {
                var left = ParseTerm();
                while (Cur.Kind == Kind.Operator && (Cur.Text == "+" || Cur.Text == "-"))
                {
                    var op = Cur.Text; _i++;
                    var right = ParseTerm();
                    if (op == "+")
                    {
                        left += right;
                    }
                    else
                    {
                        left -= right;
                    }
                }
                return left;
            }

            // 乘除取模（左结合）
            private double ParseTerm()
            {
                var left = ParseUnary();
                while (Cur.Kind == Kind.Operator && (Cur.Text == "*" || Cur.Text == "/" || Cur.Text == "%"))
                {
                    var op = Cur.Text; _i++;
                    var right = ParseUnary();
                    if (op == "*")
                    {
                        left *= right;
                    }
                    else if (op == "/")
                    {
                        if (right == 0) throw new ExpressionException("除零");
                        left /= right;
                    }
                    else
                    {
                        if (right == 0) throw new ExpressionException("除零");
                        left %= right;
                    }
                }
                return left;
            }

            // 单目 +/-
            private double ParseUnary()
            {
                if (Cur.Kind == Kind.Operator && (Cur.Text == "+" || Cur.Text == "-"))
                {
                    var op = Cur.Text; _i++;
                    var v = ParseUnary();
                    return op == "-" ? -v : v;
                }
                return ParsePower();
            }

            // 幂（右结合，** 优先级高于一元负号在数学上通常相反，这里对齐 py：-2**2 = -4）
            private double ParsePower()
            {
                var baseVal = ParseAtom();
                if (Cur.Kind == Kind.Operator && Cur.Text == "**")
                {
                    _i++;
                    var exp = ParseUnary(); // 右结合
                    return Math.Pow(baseVal, exp);
                }
                return baseVal;
            }

            private double ParseAtom()
            {
                var t = Cur;

                if (t.Kind == Kind.Number) { _i++; return t.Number; }

                if (t.Kind == Kind.LParen)
                {
                    _i++;
                    var v = ParseExpr();
                    if (Cur.Kind != Kind.RParen) throw new ExpressionException("括号未闭合");
                    _i++;
                    return v;
                }

                if (t.Kind == Kind.Identifier)
                {
                    _i++;

                    // 函数调用
                    if (Cur.Kind == Kind.LParen)
                    {
                        _i++;
                        var args = new List<double>();
                        if (Cur.Kind != Kind.RParen)
                        {
                            args.Add(ParseExpr());
                            while (Cur.Kind == Kind.Comma)
                            {
                                _i++;
                                args.Add(ParseExpr());
                            }
                        }
                        if (Cur.Kind != Kind.RParen) throw new ExpressionException("括号未闭合");
                        _i++;
                        return CallFunction(t.Text, args);
                    }

                    // 常量 / 变量
                    return ResolveName(t.Text);
                }

                throw new ExpressionException("语法错误" + (t.Text.Length > 0 ? "：" + t.Text : ""));
            }

            private double ResolveName(string name)
            {
                if (name == "ans")
                {
                    if (_lastAnswer.HasValue) return _lastAnswer.Value;
                    throw new ExpressionException("ans 尚不可用（此前没有计算结果）");
                }

                switch (name)
                {
                    case "pi": return Math.PI;
                    case "e": return Math.E;
                    case "tau": return Math.PI * 2;
                    case "inf": return double.PositiveInfinity;
                    case "nan": return double.NaN;
                }

                throw new ExpressionException("未知名称: " + name);
            }

            private static double CallFunction(string name, List<double> a)
            {
                switch (name)
                {
                    case "sqrt": Need(name, a, 1); return Math.Sqrt(a[0]);
                    case "pow": Need(name, a, 2); return Math.Pow(a[0], a[1]);
                    case "sin": Need(name, a, 1); return Math.Sin(a[0]);
                    case "cos": Need(name, a, 1); return Math.Cos(a[0]);
                    case "tan": Need(name, a, 1); return Math.Tan(a[0]);
                    case "asin": Need(name, a, 1); return Math.Asin(a[0]);
                    case "acos": Need(name, a, 1); return Math.Acos(a[0]);
                    case "atan": Need(name, a, 1); return Math.Atan(a[0]);
                    case "log": Need(name, a, 1); return Math.Log(a[0]);
                    case "log10": Need(name, a, 1); return Math.Log10(a[0]);
                    case "log2": Need(name, a, 1); return Math.Log(a[0], 2);
                    case "exp": Need(name, a, 1); return Math.Exp(a[0]);
                    case "ceil": Need(name, a, 1); return Math.Ceiling(a[0]);
                    case "floor": Need(name, a, 1); return Math.Floor(a[0]);
                    case "abs": Need(name, a, 1); return Math.Abs(a[0]);
                    // 注意：必须用 ToEven（银行家舍入）—— py 版的 round() 就是它。
                    // 用 AwayFromZero 会出现 round(2.5)=3，而 py 给 2，这就是行为对齐的坑。
                    case "round": Need(name, a, 1); return Math.Round(a[0], MidpointRounding.ToEven);
                    case "min": NeedAtLeast(name, a, 1); return MinMax(a, takeMin: true);
                    case "max": NeedAtLeast(name, a, 1); return MinMax(a, takeMin: false);
                    case "int": Need(name, a, 1); return Truncate(a[0]);
                    case "float": Need(name, a, 1); return a[0];
                }

                throw new ExpressionException("未知函数: " + name);
            }

            private static void Need(string name, List<double> a, int n)
            {
                if (a.Count != n) throw new ExpressionException($"{name}() 需要 {n} 个参数，实际 {a.Count} 个");
            }

            private static void NeedAtLeast(string name, List<double> a, int n)
            {
                if (a.Count < n) throw new ExpressionException($"{name}() 至少需要 {n} 个参数");
            }

            private static double MinMax(List<double> a, bool takeMin)
            {
                var v = a[0];
                for (var i = 1; i < a.Count; i++)
                {
                    v = takeMin ? Math.Min(v, a[i]) : Math.Max(v, a[i]);
                }
                return v;
            }

            private static double Truncate(double v)
            {
                if (double.IsNaN(v) || double.IsInfinity(v)) throw new ExpressionException("无法转换: " + v);
                return Math.Truncate(v);
            }
        }
    }

    /// <summary>求值失败。消息为中文短句，UI 层直接展示。</summary>
    public sealed class ExpressionException : Exception
    {
        public ExpressionException(string message) : base(message) { }
    }
}
