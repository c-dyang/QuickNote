using System;
using System.Text;
using System.Text.RegularExpressions;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 2026-11-28：md ↔ 日历绑定用的 front matter 读写（只认 3 个键，不引 YAML 库）。
    /// <code>
    /// ---
    /// qn-date: 2026-11-28      # 绑定到哪一天（全天，本地时区）
    /// qn-calendar: home        # 绑到哪个日历（空 = 只绑日期，不建事件）
    /// qn-mode: event           # event = 一事件一文件；day = 归到当天汇总文件
    /// ---
    /// </code>
    /// 正文一个字都不改：写的时候只替换/插入头部这一段。
    /// </summary>
    internal static class MdFrontMatter
    {
        private const string Fence = "---";

        /// <summary>读某个键（没有 front matter / 没有该键 ⇒ 空串）。</summary>
        public static string Read(string text, string key)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(key)) return string.Empty;
            Match block = Regex.Match(text, @"\A\s*---\s*\r?\n(.*?)\r?\n---\s*(\r?\n|$)",
                RegexOptions.Singleline);
            if (!block.Success) return string.Empty;
            Match kv = Regex.Match(block.Groups[1].Value,
                "^[ \t]*" + Regex.Escape(key) + "[ \t]*:[ \t]*(.*?)[ \t]*$",
                RegexOptions.Multiline);
            return kv.Success ? kv.Groups[1].Value.Trim().Trim('"', '\'') : string.Empty;
        }

        /// <summary>写三个键（保留其它行）；没有 front matter 就在开头插一段。</summary>
        public static string Write(string text, string date, string calendar, string mode)
        {
            return Write(text, date, calendar, mode, null);
        }

        /// <summary>同上，额外写一个 qn-event（日历事件 uid，用于回跳）。</summary>
        public static string Write(string text, string date, string calendar, string mode, string eventUid)
        {
            text = text ?? string.Empty;
            var head = new StringBuilder();
            head.Append(Fence).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(date)) head.Append("qn-date: ").Append(date.Trim()).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(calendar)) head.Append("qn-calendar: ").Append(calendar.Trim()).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(mode)) head.Append("qn-mode: ").Append(mode.Trim()).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(eventUid)) head.Append("qn-event: ").Append(eventUid.Trim()).Append("\r\n");
            head.Append(Fence).Append("\r\n");

            Match block = Regex.Match(text, @"\A\s*---\s*\r?\n(.*?)\r?\n---\s*\r?\n?",
                RegexOptions.Singleline);
            if (!block.Success)
            {
                // 没有 front matter：整段插在最前（若原文以 BOM/空行开头，先去掉空行免得前面多一坨）
                return head.ToString() + text.TrimStart('\r', '\n');
            }

            // 有 front matter：保留其它键，删掉旧的三个键再合并
            string body = block.Groups[1].Value;
            body = Regex.Replace(body, "^[ \t]*qn-(date|calendar|mode|event)[ \t]*:.*\\r?\\n?", string.Empty,
                RegexOptions.Multiline);
            var merged = new StringBuilder();
            merged.Append(Fence).Append("\r\n");
            if (body.Trim().Length > 0) merged.Append(body.TrimEnd()).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(date)) merged.Append("qn-date: ").Append(date.Trim()).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(calendar)) merged.Append("qn-calendar: ").Append(calendar.Trim()).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(mode)) merged.Append("qn-mode: ").Append(mode.Trim()).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(eventUid)) merged.Append("qn-event: ").Append(eventUid.Trim()).Append("\r\n");
            merged.Append(Fence).Append("\r\n");
            return merged.ToString() + text.Substring(block.Length);
        }
    }
}
