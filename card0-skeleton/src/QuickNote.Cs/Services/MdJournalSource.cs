using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FileStore;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 方案 B（md 即日程）：把 <c>&lt;journal_dir&gt;/&lt;YYYY-MM-DD&gt;-&lt;slug&gt;.md</c> 当事件源。
    ///
    /// 文件格式见设计稿 §4（2026-11-27-quicknote-journal-md-pim.md）：
    /// <code>
    /// # 2026-11-27 周五 · 例会
    ///
    /// - 时间：全天
    /// - 日历：例会
    /// - UID：`qn-local:2026-11-27-例会`
    /// - 链接：http://nas:5005/Webdavmini/Notes/journal/2026-11-27-例会.md   ← backend=webdav
    /// - 本地：`C:\Users\me\Documents\journal\2026-11-27-例会.md`            ← backend=local
    ///
    /// &lt;!-- qn-journal: uid=... created=... updated=... --&gt;
    ///
    /// ## 备注
    ///
    /// 例会
    /// </code>
    ///
    /// 卡P2 两个契约开关（默认值 = 卡P 现状 ⇒ 产物逐字节不变）：
    ///   · <c>naming=event</c>（默认）一个事件一个文件；<c>naming=day</c> 一天一个
    ///     <c>&lt;YYYY-MM-DD&gt;.md</c>，同一天再记就追加，条目之间用 <c>\n\n---\n\n</c> 分隔；
    ///     文件级 <c>qn-journal</c> 锚只留一条（updated= 随每次写更新），每条自己带
    ///     <c>&lt;!-- qn-entry: uid=... created=... --&gt;</c> 小锚用于幂等。
    ///   · <c>body=note</c>（默认）内容写进「## 备注」节；<c>body=body</c> 直接作为标题下的正文。
    ///
    /// 幂等口径：
    ///   · uid = <c>qn-local:&lt;date&gt;-&lt;slug&gt;</c>（没有日历事件 uid 也稳定）；
    ///   · 同一 uid 再创建 ⇒ 不新建文件，只刷新锚点行的 <c>updated=</c>，返回原 uid；
    ///   · 锚点缺失（用户手工改过）时按文件名兜底列出，但不猜 uid。
    ///
    /// 落盘后端由配置 <c>journal_backend</c> 决定（卡P3）：
    ///   · <c>local</c>（默认）：<see cref="IFileStore"/> 的本地实现，文件写在本地根下；
    ///   · <c>webdav</c>：<see cref="FileStoreFactory.CreateWebDav"/> 建出来的远端 store，
    ///     目录 / 文件路径都相对 WebDAV 根。两个后端共用同一套读写与解析代码（本类只认
    ///     <see cref="IFileStore"/>），差别只在「给谁用」和「元信息里那行链接怎么拼」。
    ///
    /// 链接行必须指向**真实**落点（卡P3 修的就是这里）：
    ///   · webdav ⇒ <c>- 链接：&lt;webdav.url&gt;/&lt;root&gt;/&lt;journal_dir&gt;/&lt;文件名&gt;</c>；
    ///   · local  ⇒ <c>- 本地：`&lt;文件绝对路径&gt;`</c>（不再出现指向 NAS 的假 http 链接）。
    /// 两行都遵循「拼不出来就整行省略」，绝不硬写。
    /// </summary>
    internal sealed class MdJournalSource : IPanelEventSource
    {
        /// <summary>卡P3：落盘后端取值。</summary>
        internal const string BackendLocal = "local";
        internal const string BackendWebDav = "webdav";

        /// <summary>卡P2：命名口径取值（默认 event = 卡P 现状）。</summary>
        internal const string NamingEvent = "event";
        internal const string NamingDay = "day";

        /// <summary>卡P2：正文口径取值（默认 note = 卡P 现状）。</summary>
        internal const string BodyNote = "note";
        internal const string BodyBody = "body";

        /// <summary>文件名契约：<c>&lt;date&gt;-&lt;slug&gt;.md</c>。</summary>
        internal static readonly Regex FileNamePattern =
            new Regex(@"^(\d{4}-\d{2}-\d{2})-(.+)\.md$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>卡P2 一天一文件：<c>&lt;date&gt;.md</c>（不带 slug）。</summary>
        internal static readonly Regex DayFileNamePattern =
            new Regex(@"^(\d{4}-\d{2}-\d{2})\.md$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>幂等锚：<c>&lt;!-- qn-journal: uid=... created=... updated=... --&gt;</c>。</summary>
        internal static readonly Regex AnchorPattern =
            new Regex(@"<!--\s*qn-journal:[^>]*-->", RegexOptions.Compiled);

        /// <summary>卡P2 条目小锚：<c>&lt;!-- qn-entry: uid=... created=... --&gt;</c>。</summary>
        internal static readonly Regex EntryAnchorPattern =
            new Regex(@"<!--\s*qn-entry:[^>]*-->", RegexOptions.Compiled);

        /// <summary>一天一文件的条目分隔线（单独一行的 <c>---</c>）。</summary>
        private static readonly Regex SeparatorPattern =
            new Regex(@"^[ \t]*---[ \t]*$", RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex AnchorUidPattern =
            new Regex(@"\buid=([^\s>]+)", RegexOptions.Compiled);

        private static readonly Regex CreatedPattern =
            new Regex(@"\bcreated=([^\s>]+)", RegexOptions.Compiled);

        /// <summary>标题行：<c># 2026-11-27 周五 · 例会</c>（星期与分隔符都可能被用户去掉）。</summary>
        private static readonly Regex TitlePattern =
            new Regex(@"^#\s*(?:(\d{4}-\d{2}-\d{2})\s*(?:周[日一二三四五六])?\s*(?:·|-|—)?\s*)?(.*)$",
                      RegexOptions.Compiled);

        private const int SlugMaxLength = 60;
        internal const string EmptySlug = "无题";

        private readonly IFileStore _store;
        private readonly string _dir;
        private readonly string _backend;   // 2026-11-28：local / webdav —— 点击跳转要按它选 store
        private readonly string _linkBase;
        private readonly bool _dayMode;
        private readonly bool _bodyMode;
        private readonly bool _webDavBackend;

        /// <param name="store">目录所属的 IFileStore（本地或 WebDAV，两者都只认相对根的路径）。</param>
        /// <param name="journalDir">相对根的目录名（已由调用方去掉首尾斜杠）。</param>
        /// <param name="linkBase">链接前缀（webdav.url/root/journal_dir）；拼不出来传 null ⇒ 整行省略。</param>
        /// <param name="naming">卡P2 命名口径：<c>day</c> = 一天一文件；其它（含 null）= event。</param>
        /// <param name="body">卡P2 正文口径：<c>body</c> = 直接作正文；其它（含 null）= note。</param>
        /// <param name="backend">
        /// 卡P3 落盘后端：<c>webdav</c> = 元信息写 <c>- 链接：</c> 前缀行；其它（含 null）= <c>local</c>，
        /// 写 <c>- 本地：`绝对路径`</c>。只影响那一行文本，读写都走 <paramref name="store"/>。
        /// </param>
        public MdJournalSource(IFileStore store, string journalDir, string linkBase,
                               string naming = null, string body = null, string backend = null)
        {
            if (store == null) throw new ArgumentNullException("store");
            _store = store;
            _dir = NormalizeDir(journalDir);
            _backend = string.IsNullOrWhiteSpace(backend) ? "local" : backend.Trim().ToLowerInvariant();
            _linkBase = string.IsNullOrWhiteSpace(linkBase) ? null : linkBase.TrimEnd('/');
            // 非法值在配置层已经 Warn 并回落；这里只做防御性判断（不重复刷日志）
            _dayMode = string.Equals((naming ?? string.Empty).Trim(), NamingDay, StringComparison.OrdinalIgnoreCase);
            _bodyMode = string.Equals((body ?? string.Empty).Trim(), BodyBody, StringComparison.OrdinalIgnoreCase);
            _webDavBackend = string.Equals((backend ?? string.Empty).Trim(), BackendWebDav, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>本地根下的实际目录（selftest 断言文件落点用；目录名空 = 根本身）。</summary>
        internal string DirectoryRelative
        {
            get { return _dir; }
        }

        // ============================================================
        // 列表
        // ============================================================
        public async Task<PanelQueryResult> ListAsync(DateTime from, DateTime to)
        {
            var result = new PanelQueryResult { Configured = true };
            result.Calendars.Add(new PanelCalendar { Id = "journal", Name = "md 日志" });

            DateTime lo = from.Date;
            DateTime hi = to.Date;
            if (hi < lo) { DateTime t = lo; lo = hi; hi = t; }

            IReadOnlyList<FileEntry> entries = await ListDirAsync().ConfigureAwait(true);
            if (entries == null) return result;

            var events = new List<PanelEventItem>();
            for (int i = 0; i < entries.Count; i++)
            {
                FileEntry entry = entries[i];
                if (entry == null || entry.IsDirectory) continue;

                Match dayMatch = DayFileNamePattern.Match(entry.Name ?? string.Empty);
                Match nameMatch = dayMatch.Success ? null : FileNamePattern.Match(entry.Name ?? string.Empty);
                if (!dayMatch.Success && (nameMatch == null || !nameMatch.Success)) continue;

                string nameDate = dayMatch.Success ? dayMatch.Groups[1].Value : nameMatch.Groups[1].Value;
                DateTime date;
                if (!TryParseDate(nameDate, out date)) continue;
                if (date < lo || date > hi) continue;

                string text = null;
                try
                {
                    text = await _store.ReadTextAsync(entry.Path).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    // 读不到就按文件名兜底：一条坏文件不该让整月列表变空
                    Log.Warn("journal 列表：读取失败 " + entry.Path + "：" + ex.Message);
                }

                // 2026-11-28：front matter 的 qn-date 优先（「绑定到日期」入口写的就是它）。
                // 这样同一个文件可以从文件名那天挪到任意一天，而不必改名。
                string fmDate = MdFrontMatter.Read(text, "qn-date");
                if (!string.IsNullOrWhiteSpace(fmDate))
                {
                    DateTime bound;
                    if (TryParseDate(fmDate, out bound))
                    {
                        date = bound;
                        if (date < lo || date > hi) continue;
                    }
                }

                string dateText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                // 2026-11-28：条目要记住自己来自哪个 md（面板点击 → 打开它）
                string mdPath = entry.Path;

                // 卡P2 一天一文件：一个文件里可能有多条 ⇒ 按条目分别产出事件
                if (dayMatch.Success)
                {
                    int before = events.Count;
                    AddDayEntries(events, text, dateText, mdPath, _backend);
                    if (events.Count > before) continue;

                    // 没有条目小锚（用户手写/别的工具生成）⇒ 按单条兜底，uid 用文件锚
                    string dayUid = ReadUid(text);
                    if (string.IsNullOrEmpty(dayUid)) dayUid = "qn-local:" + dateText;

                    string daySummary = ReadSummary(text, dateText);
                    if (string.IsNullOrEmpty(daySummary)) daySummary = dateText;

                    events.Add(new PanelEventItem
                    {
                        Uid = dayUid,
                        CalendarId = "journal",
                        Summary = daySummary,
                        Date = dateText,
                        AllDay = true,
                        Start = null,
                        Path = mdPath,
                        Backend = _backend,
                        RelPath = mdPath
                    });
                    continue;
                }

                string slugFallback = nameMatch.Groups[2].Value;
                string uid = ReadUid(text);
                if (string.IsNullOrEmpty(uid)) uid = "qn-local:" + nameDate + "-" + slugFallback;

                string summary = ReadSummary(text, dateText);
                if (string.IsNullOrEmpty(summary)) summary = slugFallback;

                events.Add(new PanelEventItem
                {
                    Uid = uid,
                    CalendarId = "journal",
                    Summary = summary,
                    Date = dateText,
                    AllDay = true,
                    Start = null,
                    Path = mdPath,
                    Backend = _backend,
                    RelPath = mdPath
                });
            }

            events.Sort(CompareEvents);
            result.Events.AddRange(events);

            for (int i = 0; i < events.Count; i++)
            {
                string d = events[i].Date;
                int n;
                result.Dots.TryGetValue(d, out n);
                result.Dots[d] = n + 1;
            }

            return result;
        }

        private static int CompareEvents(PanelEventItem a, PanelEventItem b)
        {
            int byDate = string.CompareOrdinal(a.Date, b.Date);
            if (byDate != 0) return byDate;
            return string.Compare(a.Summary ?? string.Empty, b.Summary ?? string.Empty, StringComparison.CurrentCulture);
        }

        /// <summary>列目录；目录不存在返回 null（不是错误 —— 还没记过任何一条）。</summary>
        private async Task<IReadOnlyList<FileEntry>> ListDirAsync()
        {
            try
            {
                return await _store.ListAsync(_dir).ConfigureAwait(true);
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }

        // ============================================================
        // 新建（含幂等）
        // ============================================================
        public async Task<string> CreateAsync(string date, string summary, string calendarId)
        {
            DateTime day;
            if (!TryParseDate(date, out day))
            {
                throw new ArgumentException("date 必须是 yyyy-MM-dd：" + (date ?? "<null>"));
            }

            string title = (summary ?? string.Empty).Trim();
            if (title.Length == 0) title = EmptySlug;

            string dateText = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string slug = Slugify(title);
            string uid = "qn-local:" + dateText + "-" + slug;
            string now = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

            // 卡P2：一天一文件（文件名不带 slug，slug 只用于 uid 与标题行）
            if (_dayMode) return await CreateDayAsync(day, dateText, title, uid, now).ConfigureAwait(true);

            // 1) 同 uid 已存在（含用户改过文件名的情况）⇒ 只刷新 updated，不新建
            string existingPath = await FindByUidAsync(uid).ConfigureAwait(true);
            if (existingPath != null)
            {
                try
                {
                    string oldText = await _store.ReadTextAsync(existingPath).ConfigureAwait(true);
                    string touched = TouchAnchor(oldText, uid, now);
                    if (touched != null && !string.Equals(touched, oldText, StringComparison.Ordinal))
                    {
                        await _store.WriteTextAsync(existingPath, touched).ConfigureAwait(true);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("journal 幂等更新失败（返回原 uid）：" + existingPath + "：" + ex.Message);
                    throw;
                }
                return uid;
            }

            // 2) 新文件：先确保目录，再避让同名
            await EnsureDirAsync().ConfigureAwait(true);
            string fileName = await PickFileNameAsync(dateText, slug).ConfigureAwait(true);
            string relativePath = Combine(_dir, fileName);

            string content = BuildContent(dateText, day, title, uid, fileName, now);
            await _store.WriteTextAsync(relativePath, content).ConfigureAwait(true);

            Log.Info("journal 新建：" + relativePath + " uid=" + uid);
            return uid;
        }

        /// <summary>
        /// 卡P2 一天一文件：<c>&lt;date&gt;.md</c>。同一天第二次记就追加，
        /// 文件级 <c>qn-journal</c> 锚只留一条（updated= 刷新），每条自己带 <c>qn-entry</c> 小锚。
        /// </summary>
        private async Task<string> CreateDayAsync(DateTime day, string dateText, string title, string uid, string now)
        {
            string fileName = dateText + ".md";
            string relativePath = Combine(_dir, fileName);

            await EnsureDirAsync().ConfigureAwait(true);

            string existing = null;
            try
            {
                existing = await _store.ReadTextAsync(relativePath).ConfigureAwait(true);
            }
            catch (FileNotFoundException) { existing = null; }
            catch (DirectoryNotFoundException) { existing = null; }

            if (existing != null)
            {
                // 同一 uid 再记 ⇒ 不新增条目，只刷文件锚的 updated=
                if (ContainsUid(existing, uid))
                {
                    string touched = TouchFileAnchor(existing, now);
                    if (touched != null && !string.Equals(touched, existing, StringComparison.Ordinal))
                    {
                        await _store.WriteTextAsync(relativePath, touched).ConfigureAwait(true);
                    }
                    Log.Info("journal 幂等更新（一天一文件）：" + relativePath + " uid=" + uid);
                    return uid;
                }

                // 新条目：追加到同一个文件，条目之间用空行 + --- + 空行 分隔
                string appended = TrimTrailingNewlines(existing)
                                  + "\n\n---\n\n"
                                  + BuildDayEntry(dateText, day, title, uid, fileName, now);
                appended = TouchFileAnchor(appended, now);
                await _store.WriteTextAsync(relativePath, appended).ConfigureAwait(true);

                Log.Info("journal 追加（一天一文件）：" + relativePath + " uid=" + uid);
                return uid;
            }

            string content = BuildDayHeader(uid, now)
                             + BuildDayEntry(dateText, day, title, uid, fileName, now);
            await _store.WriteTextAsync(relativePath, content).ConfigureAwait(true);

            Log.Info("journal 新建（一天一文件）：" + relativePath + " uid=" + uid);
            return uid;
        }

        private async Task EnsureDirAsync()
        {
            bool ok;
            try
            {
                ok = await _store.MkDirAsync(_dir).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Warn("journal 目录创建失败：" + _dir + "：" + ex.Message);
                throw;
            }

            // 卡P3：WebDAV 的 MKCOL 在父目录不存在时返回 false（本地实现永不为 false）。
            // 这个失败必须报出来 —— 静默继续会让后面的 PUT 失败得莫名其妙。
            if (!ok)
            {
                throw new IOException("journal 目录创建失败（MkDir 返回 false）：" + _dir);
            }
        }

        /// <summary>在目录里找一个锚点 uid 等于 <paramref name="uid"/> 的文件（相对路径）。</summary>
        private async Task<string> FindByUidAsync(string uid)
        {
            IReadOnlyList<FileEntry> entries = await ListDirAsync().ConfigureAwait(true);
            if (entries == null) return null;

            for (int i = 0; i < entries.Count; i++)
            {
                FileEntry entry = entries[i];
                if (entry == null || entry.IsDirectory) continue;
                if (!FileNamePattern.IsMatch(entry.Name ?? string.Empty)) continue;

                try
                {
                    string text = await _store.ReadTextAsync(entry.Path).ConfigureAwait(true);
                    string found = ReadUid(text);
                    if (string.Equals(found, uid, StringComparison.Ordinal)) return entry.Path;
                }
                catch (Exception ex)
                {
                    Log.Warn("journal 查重：读取失败 " + entry.Path + "：" + ex.Message);
                }
            }
            return null;
        }

        /// <summary>同一天同 slug 撞名 ⇒ <c>-2</c>、<c>-3</c>…（不覆盖别人的文件）。</summary>
        private async Task<string> PickFileNameAsync(string dateText, string slug)
        {
            IReadOnlyList<FileEntry> entries = await ListDirAsync().ConfigureAwait(true);
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (entries != null)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i] == null || entries[i].IsDirectory) continue;
                    taken.Add(entries[i].Name ?? string.Empty);
                }
            }

            string candidate = dateText + "-" + slug + ".md";
            int n = 2;
            while (taken.Contains(candidate))
            {
                candidate = dateText + "-" + slug + "-" + n.ToString(CultureInfo.InvariantCulture) + ".md";
                n++;
            }
            return candidate;
        }

        // ============================================================
        // 文本解析 / 生成
        // ============================================================

        internal static string ReadUid(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            Match anchor = AnchorPattern.Match(text);
            if (!anchor.Success) return null;

            Match uid = AnchorUidPattern.Match(anchor.Value);
            return uid.Success ? uid.Groups[1].Value.Trim() : null;
        }

        /// <summary>首个 <c># </c> 行去掉日期前缀后的文本；没有标题行返回 null。</summary>
        internal static string ReadSummary(string text, string dateText)
        {
            if (string.IsNullOrEmpty(text)) return null;

            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0) continue;
                    if (!trimmed.StartsWith("# ", StringComparison.Ordinal)) continue;

                    Match m = TitlePattern.Match(trimmed);
                    if (!m.Success) return trimmed.Substring(2).Trim();

                    string title = m.Groups[2].Value.Trim();
                    // 兜底：万一用户写成「# 2026-11-27 例会」（没有 · 分隔）被正则整段吞进标题
                    if (title.Length > 0 && !string.IsNullOrEmpty(dateText)
                        && title.StartsWith(dateText, StringComparison.Ordinal))
                    {
                        title = title.Substring(dateText.Length).Trim(' ', '·', '-', '—');
                    }
                    return title.Length == 0 ? null : title;
                }
            }
            return null;
        }

        /// <summary>把锚点行整块重写成 <c>uid + created(原值) + updated(现在)</c>；找不到锚点返回 null。</summary>
        internal static string TouchAnchor(string text, string uid, string now)
        {
            if (string.IsNullOrEmpty(text)) return null;

            Match anchor = AnchorPattern.Match(text);
            if (!anchor.Success) return null;

            string body = anchor.Value;
            Match uidMatch = AnchorUidPattern.Match(body);
            if (!uidMatch.Success || !string.Equals(uidMatch.Groups[1].Value.Trim(), uid, StringComparison.Ordinal))
            {
                return null;
            }

            Match createdMatch = CreatedPattern.Match(body);
            string created = createdMatch.Success ? createdMatch.Groups[1].Value.Trim() : now;

            string replacement = "<!-- qn-journal: uid=" + uid + " created=" + created + " updated=" + now + " -->";
            return text.Substring(0, anchor.Index) + replacement + text.Substring(anchor.Index + anchor.Length);
        }

        /// <summary>
        /// slug 规则（设计稿 §5，逐条可测）：
        /// 去掉 <c>\ / : * ? " &lt; &gt; |</c> 与控制字符 → 空白压成 <c>-</c> → 连续 <c>-</c> 合一 →
        /// 去首尾空白/句点/横线 → 截 60 字符 → 空则 <c>无题</c>。
        /// </summary>
        internal static string Slugify(string text)
        {
            string raw = text ?? string.Empty;

            var cleaned = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c < (char)0x20 || c == (char)0x7F) continue;
                if (c == '\\' || c == '/' || c == ':' || c == '*' || c == '?' ||
                    c == '"' || c == '<' || c == '>' || c == '|') continue;
                cleaned.Append(c);
            }

            string s = Regex.Replace(cleaned.ToString(), @"\s+", "-");
            s = Regex.Replace(s, "-{2,}", "-");
            s = s.Trim(' ', '-', '.', '\t');

            if (s.Length > SlugMaxLength)
            {
                s = s.Substring(0, SlugMaxLength).TrimEnd(' ', '-', '.', '\t');
            }

            return s.Length == 0 ? EmptySlug : s;
        }

        private string BuildContent(string dateText, DateTime day, string title,
                                    string uid, string fileName, string now)
        {
            var sb = new StringBuilder();
            sb.Append("# ").Append(dateText).Append(' ').Append(Weekday(day)).Append(" · ").Append(title).Append("\n\n");
            sb.Append("- 时间：全天\n");
            sb.Append("- 日历：").Append(title).Append('\n');
            sb.Append("- UID：`").Append(uid).Append("`\n");

            AppendLinkLine(sb, fileName);

            sb.Append('\n');
            sb.Append("<!-- qn-journal: uid=").Append(uid)
              .Append(" created=").Append(now)
              .Append(" updated=").Append(now)
              .Append(" -->\n\n");
            AppendBody(sb, title);
            return sb.ToString();
        }

        /// <summary>
        /// 卡P2 正文段：<c>note</c>（默认）= <c>## 备注</c> 小节；<c>body</c> = 直接写在锚点后的正文。
        /// 默认分支与卡P 逐字节一致（<c>## 备注\n\n</c> + 标题 + <c>\n</c>）。
        /// </summary>
        private void AppendBody(StringBuilder sb, string title)
        {
            if (_bodyMode)
            {
                sb.Append(title).Append('\n');
                return;
            }

            sb.Append("## 备注\n\n");
            sb.Append(title).Append('\n');
        }

        /// <summary>
        /// 卡P2 一天一文件的文件头：文件级 <c>qn-journal</c> 锚（只此一条，uid 取首条；
        /// updated= 随每次写更新），后面紧跟首条条目。
        /// </summary>
        private static string BuildDayHeader(string uid, string now)
        {
            var sb = new StringBuilder();
            sb.Append("<!-- qn-journal: uid=").Append(uid)
              .Append(" created=").Append(now)
              .Append(" updated=").Append(now)
              .Append(" -->\n\n");
            return sb.ToString();
        }

        /// <summary>
        /// 卡P2 一天一文件里的一个条目：标题行 + 四个元信息 + 条目小锚 + 正文。
        /// 标题行保留 slug 语义的「日期 周X · 标题」，文件名不带 slug。
        /// </summary>
        private string BuildDayEntry(string dateText, DateTime day, string title,
                                     string uid, string fileName, string now)
        {
            var sb = new StringBuilder();
            sb.Append("# ").Append(dateText).Append(' ').Append(Weekday(day)).Append(" · ").Append(title).Append("\n\n");
            sb.Append("- 时间：全天\n");
            sb.Append("- 日历：").Append(title).Append('\n');
            sb.Append("- UID：`").Append(uid).Append("`\n");

            AppendLinkLine(sb, fileName);

            sb.Append('\n');
            sb.Append("<!-- qn-entry: uid=").Append(uid)
              .Append(" created=").Append(now)
              .Append(" -->\n\n");
            AppendBody(sb, title);
            return sb.ToString();
        }

        /// <summary>
        /// 卡P2 列表用：把一个 <c>&lt;date&gt;.md</c> 拆成多条事件（按 <c>---</c> 分隔 + 条目小锚定界）。
        /// 没有小锚的块直接跳过（调用方会按单条兜底）。
        /// </summary>
        private static void AddDayEntries(List<PanelEventItem> events, string text, string dateText, string mdPath, string backend)
        {
            if (events == null || string.IsNullOrEmpty(text)) return;

            string[] chunks = SeparatorPattern.Split(text);
            for (int i = 0; i < chunks.Length; i++)
            {
                string chunk = chunks[i];
                Match anchor = EntryAnchorPattern.Match(chunk);
                if (!anchor.Success) continue;

                Match uidMatch = AnchorUidPattern.Match(anchor.Value);
                if (!uidMatch.Success) continue;

                string uid = uidMatch.Groups[1].Value.Trim();
                if (uid.Length == 0) continue;

                string summary = ReadSummary(chunk, dateText);
                if (string.IsNullOrEmpty(summary)) summary = dateText;

                events.Add(new PanelEventItem
                {
                    Uid = uid,
                    CalendarId = "journal",
                    Summary = summary,
                    Date = dateText,
                    AllDay = true,
                    Start = null,
                    Path = mdPath,
                    Backend = backend,
                    RelPath = mdPath
                });
            }
        }

        /// <summary>去掉结尾的换行（追加时保证「一条条目 = 一个完整块 + 单个换行」）。</summary>
        private static string TrimTrailingNewlines(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.TrimEnd('\r', '\n');
        }

        /// <summary>
        /// 文件里是否已有该 uid：优先按 <c>qn-entry</c> 小锚判（条目级幂等）；
        /// 一个条目小锚都没有（用户手写/别的工具生成）时才退回文件级锚。
        /// </summary>
        internal static bool ContainsUid(string text, string uid)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(uid)) return false;

            bool hasEntryAnchors = false;
            Match anchor = EntryAnchorPattern.Match(text);
            while (anchor.Success)
            {
                hasEntryAnchors = true;
                Match uidMatch = AnchorUidPattern.Match(anchor.Value);
                if (uidMatch.Success
                    && string.Equals(uidMatch.Groups[1].Value.Trim(), uid, StringComparison.Ordinal))
                {
                    return true;
                }
                anchor = anchor.NextMatch();
            }

            if (hasEntryAnchors) return false;
            return string.Equals(ReadUid(text), uid, StringComparison.Ordinal);
        }

        /// <summary>无条件刷新文件级锚的 <c>updated=</c>（保留原 uid/created）；找不到锚点返回 null。</summary>
        internal static string TouchFileAnchor(string text, string now)
        {
            if (string.IsNullOrEmpty(text)) return null;

            Match anchor = AnchorPattern.Match(text);
            if (!anchor.Success) return null;

            Match uidMatch = AnchorUidPattern.Match(anchor.Value);
            if (!uidMatch.Success) return null;

            string uid = uidMatch.Groups[1].Value.Trim();
            Match createdMatch = CreatedPattern.Match(anchor.Value);
            string created = createdMatch.Success ? createdMatch.Groups[1].Value.Trim() : now;

            string replacement = "<!-- qn-journal: uid=" + uid + " created=" + created + " updated=" + now + " -->";
            return text.Substring(0, anchor.Index) + replacement + text.Substring(anchor.Index + anchor.Length);
        }

        /// <summary>
        /// 卡P3 元信息里的落点行（**按真实后端**拼，拼不出来就整行省略）：
        ///   · webdav ⇒ <c>- 链接：&lt;webdav.url&gt;/&lt;root&gt;/&lt;journal_dir&gt;/&lt;文件名&gt;</c>（此时链接是真的）；
        ///   · local  ⇒ <c>- 本地：`&lt;绝对路径&gt;`</c>（不再拼一个指向 NAS 的假 http 链接）。
        /// </summary>
        private void AppendLinkLine(StringBuilder sb, string fileName)
        {
            if (_webDavBackend)
            {
                if (_linkBase == null) return;
                sb.Append("- 链接：").Append(_linkBase).Append('/').Append(fileName).Append('\n');
                return;
            }

            string absolute = BuildLocalPath(fileName);
            if (absolute == null) return;
            sb.Append("- 本地：`").Append(absolute).Append("`\n");
        }

        /// <summary>local 后端的落点：&lt;store 根&gt;/&lt;journal_dir&gt;/&lt;文件名&gt; 的绝对路径（取不到返回 null）。</summary>
        private string BuildLocalPath(string fileName)
        {
            string root = _store == null ? null : _store.Root;
            if (string.IsNullOrWhiteSpace(root)) return null;

            try
            {
                return Path.GetFullPath(Path.Combine(root, Combine(_dir, fileName)));
            }
            catch (Exception ex)
            {
                Log.Warn("journal 绝对路径拼接失败（链接行省略）：" + fileName + "：" + ex.Message);
                return null;
            }
        }

        internal static string Weekday(DateTime day)
        {
            return "周" + "日一二三四五六".Substring((int)day.DayOfWeek, 1);
        }

        internal static bool TryParseDate(string text, out DateTime value)
        {
            return DateTime.TryParseExact((text ?? string.Empty).Trim(), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        }

        internal static string NormalizeDir(string dir)
        {
            string s = (dir ?? string.Empty).Trim().Replace('\\', '/').Trim('/');
            return s;
        }

        private static string Combine(string dir, string fileName)
        {
            return string.IsNullOrEmpty(dir) ? fileName : dir + "/" + fileName;
        }
    }
}
