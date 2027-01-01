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
    /// 面板「md 后端」的**只读**事件源：把 <c>&lt;journal_dir&gt;</c> 下的 md 读成日历条目。
    ///
    /// 卡AA（2026-11-29）定调：**md → 事件只有一个方向**。
    ///   · 日记是「一天一个 md」，由主窗「今日日记」按钮按需创建（<see cref="DailyNoteService"/>）；
    ///   · 日历事件归日历（CalDAV / 本机 ICS），原生事件**不再**落到 md 上 ——
    ///     这条链（naming=event 的一事件一文件、naming=day 的追加写、qn-journal / qn-entry
    ///     锚写入、正文 note/body 两种口径）已整体删除，见卡AA 的 VERIFY；
    ///   · 历史 `&lt;date&gt;-&lt;标题&gt;.md` 与 `<date>.md` 仍然**能被读出来**（下面的解析全保留），
    ///     只是不再新增。
    ///
    /// 读法（与删除前逐字节一致，两个文件名形态都认）：
    ///   · <c>&lt;date&gt;-&lt;slug&gt;.md</c> ⇒ 一个文件一条；
    ///   · <c>&lt;date&gt;.md</c> ⇒ 按 <c>---</c> 分隔 + <c>qn-entry</c> 小锚拆成多条；没有小锚则按单条兜底。
    /// front matter 的 <c>qn-date</c> 优先于文件名日期（「绑定到日期」入口写的）。
    /// </summary>
    internal sealed class MdJournalSource : IPanelEventSource
    {
        /// <summary>落盘后端取值（只用于给条目填 <c>Backend</c>，决定点击时选哪个 store）。</summary>
        internal const string BackendLocal = "local";
        internal const string BackendWebDav = "webdav";

        /// <summary>文件名契约：<c>&lt;date&gt;-&lt;slug&gt;.md</c>（历史产物，只读）。</summary>
        internal static readonly Regex FileNamePattern =
            new Regex(@"^(\d{4}-\d{2}-\d{2})-(.+)\.md$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>一天一文件：<c>&lt;date&gt;.md</c>（日记本体的形态）。</summary>
        internal static readonly Regex DayFileNamePattern =
            new Regex(@"^(\d{4}-\d{2}-\d{2})\.md$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>幂等锚（历史文件里可能还有）：<c>&lt;!-- qn-journal: uid=... --&gt;</c>。</summary>
        internal static readonly Regex AnchorPattern =
            new Regex(@"<!--\s*qn-journal:[^>]*-->", RegexOptions.Compiled);

        /// <summary>条目小锚（历史文件里可能还有）：<c>&lt;!-- qn-entry: uid=... --&gt;</c>。</summary>
        internal static readonly Regex EntryAnchorPattern =
            new Regex(@"<!--\s*qn-entry:[^>]*-->", RegexOptions.Compiled);

        /// <summary>一天一文件的条目分隔线（单独一行的 <c>---</c>）。</summary>
        private static readonly Regex SeparatorPattern =
            new Regex(@"^[ \t]*---[ \t]*$", RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex AnchorUidPattern =
            new Regex(@"\buid=([^\s>]+)", RegexOptions.Compiled);

        /// <summary>标题行：<c># 2026-11-27 周五 · 例会</c>（星期与分隔符都可能被用户去掉）。</summary>
        private static readonly Regex TitlePattern =
            new Regex(@"^#\s*(?:(\d{4}-\d{2}-\d{2})\s*(?:周[日一二三四五六])?\s*(?:·|-|—)?\s*)?(.*)$",
                      RegexOptions.Compiled);

        private const int SlugMaxLength = 60;
        internal const string EmptySlug = "无题";

        /// <summary>
        /// 2026-11-30（卡 qn-panel A4）：目录列举的缓存时长（毫秒）。
        /// 与 <c>CalDavSource</c> 的 5 min 目录缓存对称 —— 面板每开一次都重扫一遍公网 WebDAV
        /// 既慢又正是「挂住 100 s」的入口，5 min 内的重复调用直接给上一次的结果。
        /// </summary>
        internal const int DirCacheTtlMs = 5 * 60 * 1000;

        private readonly IFileStore _store;
        private readonly string _dir;
        private readonly string _backend;

        // A4：目录缓存（null = 没缓存）。只在 ListDirAsync 里读写，读多写少；
        // 没有锁也不会错 —— 并发首扫最多多扫一次，结果等价。配置变化时由 InvalidateCache 清掉。
        private IReadOnlyList<FileEntry> _dirCache;
        private DateTime _dirCacheAtUtc = DateTime.MinValue;

        /// <param name="store">目录所属的 IFileStore（本地或 WebDAV，两者都只认相对根的路径）。</param>
        /// <param name="journalDir">相对根的目录名（已由调用方去掉首尾斜杠）。</param>
        /// <param name="linkBase">已废弃（原「- 链接：」行的前缀），保留参数只为不动调用方。</param>
        /// <param name="naming">已废弃（journal_naming）：日记恒为一天一文件，读侧不看它。</param>
        /// <param name="body">已废弃（journal_body）：读侧不看它。</param>
        /// <param name="backend">落盘后端，只影响条目 <c>Backend</c> 字段（点击时选哪个 store）。</param>
        public MdJournalSource(IFileStore store, string journalDir, string linkBase,
                               string naming = null, string body = null, string backend = null)
        {
            if (store == null) throw new ArgumentNullException("store");
            _store = store;
            _dir = NormalizeDir(journalDir);
            _backend = string.IsNullOrWhiteSpace(backend) ? "local" : backend.Trim().ToLowerInvariant();
        }

        /// <summary>本地根下的实际目录（selftest 断言文件落点用；目录名空 = 根本身）。</summary>
        internal string DirectoryRelative
        {
            get { return _dir; }
        }

        // ============================================================
        // 列表（md → 事件）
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

                // front matter 的 qn-date 优先（「绑定到日期」入口写的就是它）。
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
                // 条目要记住自己来自哪个 md（面板点击 → 打开它）
                string mdPath = entry.Path;

                // 一天一文件：一个文件里可能有多条 ⇒ 按条目分别产出事件
                if (dayMatch.Success)
                {
                    int before = events.Count;
                    AddDayEntries(events, text, dateText, mdPath, _backend);
                    if (events.Count > before) continue;

                    // 没有条目小锚（日记本体 / 用户手写 / 别的工具生成）⇒ 按单条兜底，uid 用文件锚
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

        /// <summary>
        /// 列目录；目录不存在返回 null（不是错误 —— 还没记过任何一条）。
        /// A4：<see cref="DirCacheTtlMs"/> 内复用上一次的结果（不重扫）。
        /// </summary>
        private async Task<IReadOnlyList<FileEntry>> ListDirAsync()
        {
            IReadOnlyList<FileEntry> cached = _dirCache;
            if (cached != null
                && (DateTime.UtcNow - _dirCacheAtUtc).TotalMilliseconds < DirCacheTtlMs)
            {
                return cached;
            }

            try
            {
                IReadOnlyList<FileEntry> entries = await _store.ListAsync(_dir).ConfigureAwait(true);
                if (entries != null)
                {
                    _dirCache = entries;
                    _dirCacheAtUtc = DateTime.UtcNow;
                }
                return entries;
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

        /// <summary>
        /// A4：丢掉目录缓存，下一次 <see cref="ListAsync"/> 重扫。
        /// 目前的调用点只有「日记配置变了」这一条（<see cref="PanelCalendarSource.InvalidateMdCache"/> ←
        /// 面板的 ConfigureDiary）；不调也不会错，只是最多滞后 <see cref="DirCacheTtlMs"/>。
        /// </summary>
        internal void InvalidateCache()
        {
            _dirCache = null;
            _dirCacheAtUtc = DateTime.MinValue;
        }

        // ============================================================
        // 新建：**不再落盘**
        // ============================================================

        /// <summary>
        /// 卡AA：事件 → md 的落盘已整体删除。这里保留一个**明确不写盘**的兼容壳：
        /// <see cref="IPanelEventSource"/> 要求这个方法，日历层（<see cref="PanelCalendarSource"/>）
        /// 也仍用它拿 uid 去建日历事件 —— 那条路是对的（事件归日历），错的只是"顺手写一个 md"。
        ///
        /// 返回的仍是历史口径的 <c>qn-local:&lt;date&gt;-&lt;slug&gt;</c>（uid 稳定，跨设备同一天同标题一致），
        /// 但**一个字节都不写**：日记只由主窗「今日日记」按钮按天创建。
        /// </summary>
        public Task<string> CreateAsync(string date, string summary, string calendarId)
        {
            DateTime day;
            if (!TryParseDate(date, out day))
            {
                throw new ArgumentException("date 必须是 yyyy-MM-dd：" + (date ?? "<null>"));
            }

            string title = (summary ?? string.Empty).Trim();
            if (title.Length == 0) title = EmptySlug;

            string dateText = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string uid = "qn-local:" + dateText + "-" + Slugify(title);

            Log.Warn("journal：事件不再落盘（md 写侧已删除），仅返回 uid=" + uid
                     + "；日记请用主窗「今日日记」按钮（一天一个 <date>.md）");
            return Task.FromResult(uid);
        }

        // ============================================================
        // 文本解析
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

        /// <summary>
        /// slug 规则（设计稿 §5，逐条可测）：
        /// 去掉 <c>\ / : * ? " &lt; &gt; |</c> 与控制字符 → 空白压成 <c>-</c> → 连续 <c>-</c> 合一 →
        /// 去首尾空白/句点/横线 → 截 60 字符 → 空则 <c>无题</c>。
        ///
        /// 卡AA：写侧删除后它仍有两处读侧用途 —— 历史 <c>-&lt;slug&gt;.md</c> 的路径推导
        /// （<see cref="PanelCalendarSource"/>）与日历事件 DESCRIPTION 里指向的那个 md 文件名；
        /// 两边必须同源，否则旧文件的链接会指错。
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
                // 2026-11-30（卡 20261130-fix-qn low5）：60 是 UTF-16 单元数，直接 Substring 会把
                // emoji 的代理对切成半个 ⇒ 文件名里出现孤立代理项（Windows 上写盘/比较都不稳）。
                // 落在代理对中间就退一格，按码点边界截断（文本元素边界同理被代理判断覆盖）。
                int cut = SlugMaxLength;
                if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
                s = s.Substring(0, cut).TrimEnd(' ', '-', '.', '\t');
            }

            return s.Length == 0 ? EmptySlug : s;
        }

        /// <summary>
        /// 列表用：把一个 <c>&lt;date&gt;.md</c> 拆成多条事件（按 <c>---</c> 分隔 + 条目小锚定界）。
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
