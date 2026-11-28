using System;
using System.Text;

namespace QuickNote.Cs.Native
{
    /// <summary>
    /// 热键规格解析：把 "ctrl+alt+q" 这类可读写法翻成 RegisterHotKey 的 (modifiers, vk)。
    ///
    /// 支持（甲方口径）：ctrl / alt / shift / win 四个修饰键 + 字母数字 + f1~f24，
    /// 大小写不敏感；解析失败返回 false 并给出原因（调用方负责写日志）。
    /// 例：ctrl+alt+q / Ctrl+Shift+T / alt+f12 / win+1
    /// </summary>
    internal sealed class HotkeySpec
    {
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_WIN = 0x0008;
        public const uint MOD_NOREPEAT = 0x4000;

        /// <summary>修饰键掩码（不含 MOD_NOREPEAT）。</summary>
        public uint Modifiers { get; private set; }

        /// <summary>虚拟键码。</summary>
        public uint Vk { get; private set; }

        /// <summary>规范化后的显示文本，如 "Ctrl+Alt+Q"。</summary>
        public string Text { get; private set; }

        public static bool TryParse(string spec, out HotkeySpec result, out string error)
        {
            result = null;
            error = "";

            if (string.IsNullOrWhiteSpace(spec))
            {
                error = "热键规格为空";
                return false;
            }

            string[] tokens = spec.Trim().Split('+');
            uint mods = 0;
            uint vk = 0;
            bool hasKey = false;
            string keyToken = null;

            for (int i = 0; i < tokens.Length; i++)
            {
                string t = (tokens[i] ?? "").Trim();
                if (t.Length == 0)
                {
                    error = "存在空的键段：" + spec;
                    return false;
                }

                bool isLast = (i == tokens.Length - 1);
                string lower = t.ToLowerInvariant();
                uint mod = ModifierOf(lower);

                if (mod != 0)
                {
                    if (isLast)
                    {
                        error = "只有修饰键、缺少主键：" + spec;
                        return false;
                    }
                    mods |= mod;
                    continue;
                }

                if (!isLast)
                {
                    error = "主键必须放在最后：" + spec;
                    return false;
                }

                if (!TryParseKey(lower, out vk))
                {
                    error = "不支持的按键：" + t + "（可用 a-z / 0-9 / f1-f24）";
                    return false;
                }

                hasKey = true;
                keyToken = t;
            }

            if (!hasKey)
            {
                error = "缺少主键：" + spec;
                return false;
            }

            result = new HotkeySpec
            {
                Modifiers = mods,
                Vk = vk,
                Text = BuildText(mods, keyToken)
            };
            return true;
        }

        private static uint ModifierOf(string lower)
        {
            switch (lower)
            {
                case "ctrl":
                case "control": return MOD_CONTROL;
                case "alt": return MOD_ALT;
                case "shift": return MOD_SHIFT;
                case "win":
                case "windows":
                case "super": return MOD_WIN;
                default: return 0;
            }
        }

        private static bool TryParseKey(string lower, out uint vk)
        {
            vk = 0;

            if (lower.Length == 1)
            {
                char c = lower[0];
                if (c >= 'a' && c <= 'z') { vk = (uint)(c - 32); return true; }  // VK_A..VK_Z
                if (c >= '0' && c <= '9') { vk = (uint)c; return true; }         // VK_0..VK_9
                return false;
            }

            if (lower.Length >= 2 && lower.Length <= 3 && lower[0] == 'f')
            {
                int n;
                if (int.TryParse(lower.Substring(1), out n) && n >= 1 && n <= 24)
                {
                    vk = (uint)(0x6F + n);   // VK_F1 = 0x70
                    return true;
                }
            }

            return false;
        }

        private static string BuildText(uint mods, string keyToken)
        {
            StringBuilder sb = new StringBuilder();
            if ((mods & MOD_CONTROL) != 0) sb.Append("Ctrl+");
            if ((mods & MOD_ALT) != 0) sb.Append("Alt+");
            if ((mods & MOD_SHIFT) != 0) sb.Append("Shift+");
            if ((mods & MOD_WIN) != 0) sb.Append("Win+");
            sb.Append(keyToken.ToUpperInvariant());
            return sb.ToString();
        }

        public override string ToString()
        {
            return Text + " [VK=0x" + Vk.ToString("X2") + " mods=0x" + Modifiers.ToString("X") + "]";
        }
    }
}
