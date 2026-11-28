using System;
using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 热键录入控件（域 17）。行为对齐 py 版 <c>HotkeyEntry</c>：
    ///   · 聚焦后**按下组合键即录入**（Ctrl+Alt+Q → "ctrl+alt+q"）；
    ///   · Backspace 清空；
    ///   · 必须含至少一个修饰键（Ctrl/Alt/Shift/Win），纯字母/数字不录；
    ///   · 单按 Esc 不吞，留给设置窗当「取消」。
    ///
    /// 捕获逻辑集中在 <see cref="CaptureKey"/>：真实按键（PreviewKeyDown）与 selftest
    /// 喂键都走同一条路径，避免"测的和跑的不是同一段代码"。
    /// </summary>
    public partial class HotkeyEntry : UserControl
    {
        /// <summary>录入被拒时抛给宿主（设置窗拿来显示一行红字提示）。</summary>
        public event Action<string> InvalidInput;

        public HotkeyEntry()
        {
            InitializeComponent();
            Input.PreviewKeyDown += OnInputPreviewKeyDown;
            Input.GotKeyboardFocus += delegate { Input.SelectAll(); };
        }

        /// <summary>当前热键文本（形如 "ctrl+alt+q"；空 = 未设置/禁用）。</summary>
        public string Text
        {
            get { return Input.Text ?? string.Empty; }
            set { Input.Text = value ?? string.Empty; }
        }

        /// <summary>最近一次录入失败的原因；成功后清空。</summary>
        public string LastError { get; private set; }

        /// <summary>把焦点交给内部的文本框（设置窗打开时用）。</summary>
        public void FocusInput()
        {
            Input.Focus();
        }

        private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Backspace：清空（这是"删除"手势，不是热键）
            if (e.Key == Key.Back)
            {
                Text = string.Empty;
                LastError = null;
                e.Handled = true;
                return;
            }

            // Tab 留给焦点切换；Esc 无修饰时留给窗口取消，都不当作热键
            if (e.Key == Key.Tab) return;
            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) return;

            // Alt 组合键在 WPF 里 e.Key == System，真实键在 SystemKey
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (IsModifierKey(key)) return;                 // 只按修饰键：等用户按完整组合

            e.Handled = true;
            if (!CaptureKey(key, Keyboard.Modifiers))
            {
                string reason = LastError ?? "无效热键";
                var sink = InvalidInput;
                if (sink != null) sink(reason);
            }
        }

        /// <summary>
        /// 录入一个组合键。含修饰键才成功并写 Text；否则返回 false 并设置 <see cref="LastError"/>。
        /// </summary>
        public bool CaptureKey(Key key, ModifierKeys modifiers)
        {
            LastError = null;

            if (key == Key.None || IsModifierKey(key)) return false;

            string spec = BuildSpec(key, modifiers);
            if (spec == null)
            {
                LastError = "热键必须包含 Ctrl/Alt/Shift/Win 中的至少一个修饰键";
                return false;
            }

            Text = spec;
            return true;
        }

        /// <summary>把 "Ctrl+Alt+Q" 这类键名串（不区分大小写）转成规范文本；无效返回 null。</summary>
        public static string NormalizeSpec(string spec)
        {
            if (string.IsNullOrWhiteSpace(spec)) return null;

            string[] parts = spec.Trim().Split('+');
            var mods = new List<string>();
            string keyName = null;

            foreach (string raw in parts)
            {
                string p = (raw ?? string.Empty).Trim().ToLowerInvariant();
                if (p.Length == 0) return null;

                if (p == "ctrl" || p == "control") { if (!mods.Contains("ctrl")) mods.Add("ctrl"); continue; }
                if (p == "alt") { if (!mods.Contains("alt")) mods.Add("alt"); continue; }
                if (p == "shift") { if (!mods.Contains("shift")) mods.Add("shift"); continue; }
                if (p == "win" || p == "windows") { if (!mods.Contains("win")) mods.Add("win"); continue; }

                if (keyName != null) return null;          // 两个主键：不是合法组合
                keyName = p;
            }

            if (mods.Count == 0) return null;              // 无修饰键 → 不录
            if (string.IsNullOrEmpty(keyName)) return null;

            return string.Join("+", mods) + "+" + keyName;
        }

        /// <summary>校验一段热键文本是否合法（空串视为"禁用"，返回 false）。</summary>
        public static bool IsValidSpec(string spec)
        {
            return NormalizeSpec(spec) != null;
        }

        private static string BuildSpec(Key key, ModifierKeys modifiers)
        {
            if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows))
                == ModifierKeys.None)
            {
                return null;
            }

            var mods = new List<string>();
            if ((modifiers & ModifierKeys.Control) != 0) mods.Add("ctrl");
            if ((modifiers & ModifierKeys.Alt) != 0) mods.Add("alt");
            if ((modifiers & ModifierKeys.Shift) != 0) mods.Add("shift");
            if ((modifiers & ModifierKeys.Windows) != 0) mods.Add("win");

            string name = KeyName(key);
            if (string.IsNullOrEmpty(name)) return null;

            return string.Join("+", mods) + "+" + name;
        }

        private static string KeyName(Key key)
        {
            if (key >= Key.A && key <= Key.Z)
            {
                return ((char)('a' + (key - Key.A))).ToString();
            }

            if (key >= Key.D0 && key <= Key.D9)
            {
                return ((char)('0' + (key - Key.D0))).ToString();
            }

            if (key >= Key.NumPad0 && key <= Key.NumPad9)
            {
                return "numpad" + (key - Key.NumPad0);
            }

            if (key >= Key.F1 && key <= Key.F24)
            {
                return "f" + (key - Key.F1 + 1);
            }

            switch (key)
            {
                case Key.Space: return "space";
                case Key.Enter: return "enter";
                case Key.Escape: return "escape";
                case Key.OemPlus: return "oem+";
                case Key.OemMinus: return "oem-";
                case Key.OemComma: return "oem,";
                case Key.OemPeriod: return "oem.";
                case Key.OemQuestion: return "oem/";
                case Key.OemSemicolon: return "oem;";
                case Key.OemQuotes: return "oem'";
                case Key.OemOpenBrackets: return "oem[";
                case Key.OemCloseBrackets: return "oem]";
                case Key.OemPipe: return "oem\\";
                case Key.OemTilde: return "oem`";
            }

            string fallback = key.ToString().ToLowerInvariant();
            return fallback.Length == 0 ? null : fallback;
        }

        private static bool IsModifierKey(Key key)
        {
            switch (key)
            {
                case Key.LeftCtrl:
                case Key.RightCtrl:
                case Key.LeftAlt:
                case Key.RightAlt:
                case Key.LeftShift:
                case Key.RightShift:
                case Key.LWin:
                case Key.RWin:
                case Key.System:
                case Key.None:
                    return true;
                default:
                    return false;
            }
        }
    }
}
