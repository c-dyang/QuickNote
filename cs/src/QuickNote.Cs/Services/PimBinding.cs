using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// md 与日历条目的绑定状态（卡T）。
    ///   · <see cref="Bound"/>：日历条目 ↔ md 文件都对得上；
    ///   · <see cref="Missing"/>：日历有条目，但 md 文件不在（内容真源丢了，面板仍要显示这条）；
    ///   · <see cref="Orphan"/>：md 有锚/文件，但日历里没有对应条目（不丢内容，标 orphan 带出来）。
    /// 绑定只靠「路径 + uid」两样既有信息，**不新建任何索引文件**。
    ///
    /// 卡P-bindings：绑定语义改为**日期级**（一天可绑多个 md），新增三个值：
    ///   · <see cref="HasDocs"/>     —— 该天至少一条 docs 且都存在；
    ///   · <see cref="DocsMissing"/> —— 该天有 docs，但至少一条 path 不存在；
    ///   · <see cref="NoDocs"/>      —— 该天 0 条 docs（只有事件）。
    /// 上面三个旧值是条目级语义，保留为别名（既有 selftest 仍按 bound/missing/orphan 断言）。
    /// </summary>
    internal enum BindingState
    {
        Bound,
        Missing,
        Orphan,

        // ---- 日期级（卡P-bindings）----
        HasDocs,
        DocsMissing,
        NoDocs
    }

    /// <summary>
    /// 卡T：md ↔ 日历条目的绑定解析 / 窄回写（纯文本变换，不碰 IO）。
    ///
    /// 约定（用户 2026-11-28 拍板）：
    ///   · md 是内容真源：正文只在 md 里，日历层只给时间 / 标题 / 日历归属；
    ///   · 绑定只靠一个路径（外加既有 uid）：日历条目的 Description 里出现 md 路径，
    ///     或者 md 头里的 <c>&lt;!-- qn-journal: uid=... --&gt;</c> 锚与条目 uid 相同；
    ///   · 窄回写只改元信息块的两处（<c>- 时间：</c> 与标题行），正文与备注节逐字节不动。
    /// </summary>
    internal static class PimBinding
    {
        /// <summary>Description 里的 md 路径候选（到 <c>.md</c> 为止，容忍中文正文里的标点）。</summary>
        private static readonly Regex MdPathPattern = new Regex(
            @"[^\s""'<>()\[\]{}，。、；：！？]+\.md",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// 标题行：<c># 2026-11-27 周五 · 例会</c>。日期 / 星期 / 分隔符都可能被用户改掉，
        /// 所以要能分开取：组1 = <c># </c>，组2 = 日期，组3 = 星期（含前导空白），组4 = 标题。
        /// </summary>
        private static readonly Regex TitleLinePattern = new Regex(
            @"^(#[\t ]*)(?:(\d{4}-\d{2}-\d{2})([\t ]*(?:周[日一二三四五六]))?[\t ]*(?:·|-|—)[\t ]*)?(.*)$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>元信息里的时间行：<c>- 时间：全天</c> / <c>- 时间：09:00-10:00</c>。</summary>
        private static readonly Regex TimeLinePattern = new Regex(
            @"^([\t ]*-[\t ]*时间[\t ]*[:：][\t ]*)(.*)$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>md 头里的锚 → uid（与 <see cref="MdJournalSource"/> 同一份解析，不另造一套）。</summary>
        internal static string ReadUid(string mdText)
        {
            return MdJournalSource.ReadUid(mdText);
        }

        /// <summary>
        /// 从日历条目的 Description 里抽 md 路径。接受：
        ///   · 绝对路径（<c>C:\...\journal\2026-11-27-例会.md</c>）；
        ///   · 相对 <c>journal_dir</c> 的 <c>YYYY-MM-DD-slug.md</c>；
        ///   · <c>file:///...</c>；
        ///   · <c>http(s)://&lt;webdav&gt;/&lt;root&gt;/&lt;journal_dir&gt;/...</c>（取 journal_dir 之后那一段）。
        /// 调用方用 <see cref="System.IO.Path.IsPathRooted"/> 判断拿到的是绝对还是相对。
        /// </summary>
        internal static bool TryGetMdPath(string description, string journalDir, out string relativePath)
        {
            relativePath = null;
            if (string.IsNullOrEmpty(description)) return false;

            string dir = MdJournalSource.NormalizeDir(journalDir);
            Match match = MdPathPattern.Match(description);
            while (match.Success)
            {
                string candidate = CleanCandidate(match.Value, dir);
                if (!string.IsNullOrEmpty(candidate))
                {
                    relativePath = candidate;
                    return true;
                }
                match = match.NextMatch();
            }
            return false;
        }

        /// <summary>绝对链接（相对路径剥不掉时按 kind:"url" 处理，走系统浏览器）。</summary>
        private static readonly Regex HttpUrlPattern = new Regex(
            @"https?://[^\s""'<>()\[\]{}，。、；：！？]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// 卡Q：用 <c>calendar_link_base</c> 做前缀剥离，把事件 DESCRIPTION 里的**完整绝对 URL**
        /// 还原成 journal 相对路径（走 WebDAV 打开）。
        /// 剥不掉 ⇒ 返回 false —— 调用方按 <c>kind:"url"</c> 处理，**不许猜路径**。
        /// </summary>
        internal static bool TryStripLinkBase(string description, string linkBase, out string relativePath)
        {
            relativePath = null;
            if (string.IsNullOrEmpty(description) || string.IsNullOrEmpty(linkBase)) return false;

            string prefix = linkBase.Trim().TrimEnd('/') + "/";
            if (prefix.Length <= 1) return false;

            int at = description.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return false;

            int start = at + prefix.Length;
            int end = description.IndexOfAny(
                new[] { ' ', '\r', '\n', '\t', '"', '\'', '<', '>', '(', ')', '，', '。', '；' }, start);
            string tail = end < 0 ? description.Substring(start) : description.Substring(start, end - start);
            tail = (tail ?? string.Empty).Trim().TrimEnd('.', ',', ';', '、');

            if (!tail.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) return false;
            tail = tail.TrimStart('/');
            if (tail.Length == 0) return false;

            relativePath = tail;
            return true;
        }

        /// <summary>卡Q：DESCRIPTION 里第一条 http(s) 绝对链接（没有 ⇒ false）。</summary>
        internal static bool TryGetHttpUrl(string description, out string url)
        {
            url = null;
            if (string.IsNullOrEmpty(description)) return false;

            Match match = HttpUrlPattern.Match(description);
            if (!match.Success) return false;

            url = match.Value.Trim().TrimEnd('.', ',', ';', '、');
            return url.Length > 0;
        }

        /// <summary>绑定状态：md 在不在 × 日历有没有条目。</summary>
        internal static BindingState Classify(bool mdExists, bool calHasEntry)
        {
            if (!calHasEntry) return BindingState.Orphan;
            return mdExists ? BindingState.Bound : BindingState.Missing;
        }

        /// <summary>
        /// 日期级状态（卡P-bindings）：一天可以绑多个 md，所以状态按「这一天的 docs」算，
        /// 不再按单条目算。<paramref name="existingCount"/> = 这些 docs 里 path 真存在的条数。
        /// </summary>
        internal static BindingState ClassifyDay(int docCount, int existingCount)
        {
            if (docCount <= 0) return BindingState.NoDocs;
            if (existingCount >= docCount) return BindingState.HasDocs;
            return BindingState.DocsMissing;
        }

        /// <summary>绑定状态的对外文本（bound / missing / orphan / has-docs / docs-missing / no-docs），写进 <see cref="PanelEventItem.Binding"/>。</summary>
        internal static string TextOf(BindingState state)
        {
            switch (state)
            {
                case BindingState.Bound: return "bound";
                case BindingState.Missing: return "missing";
                case BindingState.Orphan: return "orphan";
                case BindingState.HasDocs: return "has-docs";
                case BindingState.DocsMissing: return "docs-missing";
                case BindingState.NoDocs: return "no-docs";
                default: return "missing";
            }
        }

        /// <summary>
        /// 窄回写：只改「标题行」与「- 时间：」两处，返回新文本；正文与其它元信息逐字节保留。
        /// <paramref name="changed"/> = 是否有字节真的变了（没变就不必写盘）。
        /// </summary>
        internal static string TouchMeta(string text, string summary, DateTimeOffset start, DateTimeOffset end,
                                         bool allDay, out bool changed)
        {
            changed = false;
            if (string.IsNullOrEmpty(text)) return text;

            string result = text;
            string title = (summary ?? string.Empty).Trim();

            if (title.Length > 0)
            {
                Match titleMatch = TitleLinePattern.Match(result);
                if (titleMatch.Success)
                {
                    string rebuilt = BuildTitleLine(titleMatch, title);
                    if (!string.Equals(titleMatch.Value, rebuilt, StringComparison.Ordinal))
                    {
                        result = result.Substring(0, titleMatch.Index)
                                 + rebuilt
                                 + result.Substring(titleMatch.Index + titleMatch.Length);
                        changed = true;
                    }
                }
            }

            string timeText = allDay ? "全天" : FormatRange(start, end);
            Match timeMatch = TimeLinePattern.Match(result);
            if (timeMatch.Success)
            {
                string rebuilt = timeMatch.Groups[1].Value + timeText;
                if (!string.Equals(timeMatch.Value, rebuilt, StringComparison.Ordinal))
                {
                    result = result.Substring(0, timeMatch.Index)
                             + rebuilt
                             + result.Substring(timeMatch.Index + timeMatch.Length);
                    changed = true;
                }
            }
            else
            {
                // 没有时间行：紧跟标题行补一行（仍属元信息块，正文不动）
                Match titleMatch = TitleLinePattern.Match(result);
                if (titleMatch.Success)
                {
                    int insertAt = titleMatch.Index + titleMatch.Length;
                    result = result.Substring(0, insertAt)
                             + "\n- 时间：" + timeText
                             + result.Substring(insertAt);
                    changed = true;
                }
            }

            return result;
        }

        private static string BuildTitleLine(Match titleMatch, string title)
        {
            string date = titleMatch.Groups[2].Value;
            string weekday = titleMatch.Groups[3].Value.Trim();

            if (date.Length == 0) return "# " + title;
            return "# " + date + (weekday.Length > 0 ? " " + weekday : string.Empty) + " · " + title;
        }

        internal static string FormatRange(DateTimeOffset start, DateTimeOffset end)
        {
            return start.ToString("HH:mm", CultureInfo.InvariantCulture)
                   + "-" + end.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        // ============================================================
        // 路径清洗
        // ============================================================

        private static string CleanCandidate(string raw, string dir)
        {
            string s = (raw ?? string.Empty).Trim().Trim('`', '"', '\'');
            if (s.Length == 0) return null;

            s = s.Replace('\\', '/');

            if (s.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring("file://".Length);
                if (s.StartsWith("localhost/", StringComparison.OrdinalIgnoreCase)) s = s.Substring(10);
                // file:///C:/... ⇒ C:/...（多余的盘符前导斜杠去掉）
                while (s.StartsWith("/", StringComparison.Ordinal) && s.Length > 2 && s[2] == ':')
                {
                    s = s.Substring(1);
                }
            }

            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0)
            {
                int slash = s.IndexOf('/', scheme + 3);
                s = slash < 0 ? string.Empty : s.Substring(slash);
                try { s = Uri.UnescapeDataString(s); }
                catch (Exception) { }
            }

            if (dir.Length > 0)
            {
                // <...>/<journal_dir>/<文件名> ⇒ 只留 <文件名>（webdav 前缀、绝对路径都靠这一刀）
                int at = s.LastIndexOf("/" + dir + "/", StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                {
                    s = s.Substring(at + dir.Length + 2);
                }
                else if (s.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(dir.Length + 1);
                }
            }

            s = s.Trim();
            if (s.Length == 0) return null;
            if (!s.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) return null;

            bool rooted = s.StartsWith("/", StringComparison.Ordinal)
                          || (s.Length > 1 && s[1] == ':');
            if (rooted) return s;

            while (s.StartsWith("./", StringComparison.Ordinal)) s = s.Substring(2);
            s = s.TrimStart('/');
            return s.Length == 0 ? null : s;
        }
    }
}
