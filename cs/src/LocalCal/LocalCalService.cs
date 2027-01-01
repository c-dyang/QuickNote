using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CalDavService;
using FileStore;

namespace LocalCal
{
    /// <summary>
    /// <see cref="ICalendarService"/> 的 ICS 实现：事件就是 ics 文件，存储位置由 <see cref="IFileStore"/> 决定。
    /// 本地目录（= 本机日历库）与 WebDAV（= 跨设备）跑的是同一份代码。
    ///
    /// 布局（契约）：
    ///   根/&lt;calendarId&gt;/                      每个子目录是一个日历，目录名就是 calendarId
    ///   根/&lt;calendarId&gt;/displayname.txt       首行是日历显示名（缺失则用目录名）
    ///   根/&lt;calendarId&gt;/&lt;uid&gt;.ics             一事件一文件，内容是单事件 VCALENDAR
    /// </summary>
    public sealed class LocalCalService : ICalendarService
    {
        internal const string DisplayNameFile = "displayname.txt";
        internal const string EventExtension = ".ics";
        internal const string LocalUidPrefix = "qn-local:";
        internal const string EmptySlug = "无题";

        private static readonly IReadOnlyList<FileEntry> NoEntries = new List<FileEntry>(0);

        private readonly IFileStore store;

        public LocalCalService(IFileStore store)
        {
            if (store == null)
            {
                throw new ArgumentNullException("store");
            }

            this.store = store;
        }

        /// <summary>底层存储，方便上层查看根位置/复用同一个 store。</summary>
        public IFileStore Store
        {
            get { return this.store; }
        }

        public async Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var entries = await ListDirectoryAsync(string.Empty, ct).ConfigureAwait(false);
            var result = new List<CalendarInfo>();
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (!entry.IsDirectory)
                {
                    continue;
                }

                var id = entry.Name ?? string.Empty;
                if (id.Length == 0 || id[0] == '.')
                {
                    // 「.」开头的是隐藏目录/元数据，不当日历。
                    continue;
                }

                var displayName = await ReadDisplayNameAsync(id, ct).ConfigureAwait(false);
                result.Add(new CalendarInfo(id, id, string.IsNullOrEmpty(displayName) ? id : displayName));
            }

            return result;
        }

        public async Task<IReadOnlyList<CalendarEventDto>> GetEventsAsync(
            string calendarId,
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken ct = default)
        {
            EnsureCalendarId(calendarId);
            if (to <= from)
            {
                throw new ArgumentException("时间范围的结束必须晚于开始。", "to");
            }

            ct.ThrowIfCancellationRequested();

            var entries = await ListDirectoryAsync(calendarId, ct).ConfigureAwait(false);
            var result = new List<CalendarEventDto>();
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.IsDirectory)
                {
                    continue;
                }

                if (!entry.Name.EndsWith(EventExtension, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                ct.ThrowIfCancellationRequested();

                var dto = await ReadEventAsync(calendarId, entry.Name, ct).ConfigureAwait(false);
                if (dto == null || !InRange(dto, from, to))
                {
                    continue;
                }

                result.Add(dto);
            }

            result.Sort(CompareByStart);
            return result;
        }

        public async Task<string> CreateEventAsync(string calendarId, CalendarEventDto ev, CancellationToken ct = default)
        {
            EnsureCalendarId(calendarId);
            if (ev == null)
            {
                throw new ArgumentNullException("ev");
            }

            ct.ThrowIfCancellationRequested();

            var uid = string.IsNullOrWhiteSpace(ev.Uid) ? BuildUid(ev) : ev.Uid.Trim();
            var dto = CalDtoFactory.WithUid(ev, uid);

            // 缺目录时自动建；已存在时 MkDir 也返回 true。返回 false 说明同名的是个文件，写不进去。
            var created = await this.store.MkDirAsync(calendarId, ct).ConfigureAwait(false);
            if (!created)
            {
                throw new InvalidOperationException("无法创建日历目录（同名路径已存在且不是目录）：" + calendarId);
            }

            await this.store
                .WriteTextAsync(EventPath(calendarId, uid), IcsCodec.Serialize(dto), ct)
                .ConfigureAwait(false);

            return uid;
        }

        public async Task UpdateEventAsync(string calendarId, CalendarEventDto ev, CancellationToken ct = default)
        {
            EnsureCalendarId(calendarId);
            if (ev == null)
            {
                throw new ArgumentNullException("ev");
            }

            if (string.IsNullOrWhiteSpace(ev.Uid))
            {
                throw new ArgumentException("更新事件必须带 Uid。", "ev");
            }

            ct.ThrowIfCancellationRequested();

            var uid = ev.Uid.Trim();
            if (!await ExistsAsync(calendarId, uid, ct).ConfigureAwait(false))
            {
                // 语义是「改已有的」：文件不在就是调用方的错，不能静默变新建。
                throw new InvalidOperationException(
                    "事件不存在，无法更新：" + uid + "（日历 " + calendarId + "）");
            }

            var dto = CalDtoFactory.WithUid(ev, uid);
            await this.store
                .WriteTextAsync(EventPath(calendarId, uid), IcsCodec.Serialize(dto), ct)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// 接口签名是 <see cref="Task"/>，表达不了成败，所以委托给 <see cref="TryDeleteEventAsync"/>。
        /// 契约是「删除返回成败、不抛」，因此这里不因 false 抛异常。
        /// </summary>
        public Task DeleteEventAsync(string calendarId, string uid, CancellationToken ct = default)
        {
            return TryDeleteEventAsync(calendarId, uid, ct);
        }

        /// <summary>删除事件，返回是否真的删掉了一个文件；再删同一 uid 返回 false。</summary>
        public async Task<bool> TryDeleteEventAsync(string calendarId, string uid, CancellationToken ct = default)
        {
            EnsureCalendarId(calendarId);
            if (string.IsNullOrWhiteSpace(uid))
            {
                throw new ArgumentException("删除事件必须带 Uid。", "uid");
            }

            ct.ThrowIfCancellationRequested();

            return await this.store.DeleteAsync(EventPath(calendarId, uid.Trim()), ct).ConfigureAwait(false);
        }

        // ============================================================
        // uid / 路径
        // ============================================================

        /// <summary>
        /// 无 Uid 时生成 <c>qn-local:&lt;yyyy-MM-dd&gt;-&lt;slug&gt;</c>：与卡0 的 journal 口径一致
        /// （<c>MdJournalSource</c> 也用这个前缀），这样 md 绑定与日历事件能对上同一个 uid。
        /// </summary>
        internal static string BuildUid(CalendarEventDto ev)
        {
            var date = ev.Start.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return LocalUidPrefix + date + "-" + Slugify(ev.Summary);
        }

        /// <summary>非字母数字转 <c>-</c> → 连续 <c>-</c> 合一 → 去首尾 <c>-</c> → 空则「无题」。</summary>
        internal static string Slugify(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return EmptySlug;
            }

            var buffer = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                buffer.Append(char.IsLetterOrDigit(c) ? c : '-');
            }

            var slug = Regex.Replace(buffer.ToString(), "-{2,}", "-").Trim('-');
            return slug.Length == 0 ? EmptySlug : slug;
        }

        private static string EventPath(string calendarId, string uid)
        {
            return calendarId.Trim('/') + "/" + FileNameFor(uid);
        }

        /// <summary>
        /// uid 里的 <c>qn-local:</c> 带冒号，而冒号在 NTFS 与 <c>IFileStore</c> 的路径契约里都非法，
        /// 所以落盘时把文件名非法字符统一换成 <c>_</c>。uid 本身（ics 内容与返回值）保持不变，
        /// 读回时以 ics 内容里的 UID 为准，因此映射不需要可逆。
        /// </summary>
        private static string FileNameFor(string uid)
        {
            var buffer = new StringBuilder(uid.Length);
            for (var i = 0; i < uid.Length; i++)
            {
                var c = uid[i];
                if (c < ' ' || c == '\u007F' || "\\/:*?\"<>|".IndexOf(c) >= 0)
                {
                    buffer.Append('_');
                }
                else
                {
                    buffer.Append(c);
                }
            }

            // Windows 不允许文件名以空格或句点结尾。
            var name = buffer.ToString().TrimEnd(' ', '.');
            if (name.Length == 0)
            {
                throw new ArgumentException("uid 不含任何可用作文件名的字符。", "uid");
            }

            return name + EventExtension;
        }

        // ============================================================
        // 读
        // ============================================================

        private async Task<IReadOnlyList<FileEntry>> ListDirectoryAsync(string path, CancellationToken ct)
        {
            try
            {
                return await this.store.ListAsync(path, ct).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException)
            {
                // 目录还没建：对列日历是「零个日历」，对取事件是「零条事件」，都不是错误。
                return NoEntries;
            }
            catch (FileNotFoundException)
            {
                return NoEntries;
            }
        }

        private async Task<string> ReadDisplayNameAsync(string calendarId, CancellationToken ct)
        {
            string text;
            try
            {
                text = await this.store
                    .ReadTextAsync(calendarId + "/" + DisplayNameFile, ct)
                    .ConfigureAwait(false);
            }
            catch (IOException)
            {
                // 没有 displayname.txt（或读不动）⇒ 用目录名，不是错误。
                return null;
            }

            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            var line = text;
            var newline = text.IndexOfAny(new[] { '\r', '\n' });
            if (newline >= 0)
            {
                line = text.Substring(0, newline);
            }

            // 卡P 的 journal 文件带 UTF-8 BOM 时首行会多一个 \uFEFF，顺手去掉。
            line = line.Trim().Trim('\uFEFF').Trim();
            return line.Length == 0 ? null : line;
        }

        private async Task<CalendarEventDto> ReadEventAsync(string calendarId, string fileName, CancellationToken ct)
        {
            string text;
            try
            {
                text = await this.store
                    .ReadTextAsync(calendarId.Trim('/') + "/" + fileName, ct)
                    .ConfigureAwait(false);
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }

            var dto = IcsCodec.TryDeserialize(text);
            if (dto == null)
            {
                return null;
            }

            if (string.IsNullOrEmpty(dto.Uid))
            {
                // 内容里没 UID 的坏文件：退回文件名（去 .ics），至少还能删掉它。
                var name = fileName;
                if (name.EndsWith(EventExtension, StringComparison.OrdinalIgnoreCase))
                {
                    name = name.Substring(0, name.Length - EventExtension.Length);
                }

                dto = CalDtoFactory.WithUid(dto, name);
            }

            return dto;
        }

        private async Task<bool> ExistsAsync(string calendarId, string uid, CancellationToken ct)
        {
            var fileName = FileNameFor(uid);
            var entries = await ListDirectoryAsync(calendarId, ct).ConfigureAwait(false);
            for (var i = 0; i < entries.Count; i++)
            {
                if (!entries[i].IsDirectory && string.Equals(entries[i].Name, fileName, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool InRange(CalendarEventDto dto, DateTimeOffset from, DateTimeOffset to)
        {
            if (dto.IsAllDay)
            {
                // 全天事件只有日期没有时刻：按日期落在 [from 那天的日期, to 那天的日期] 里算命中。
                var day = dto.Start.Date;
                return day >= from.Date && day <= to.Date;
            }

            return dto.Start >= from && dto.Start <= to;
        }

        private static int CompareByStart(CalendarEventDto a, CalendarEventDto b)
        {
            return a.Start.CompareTo(b.Start);
        }

        private static void EnsureCalendarId(string calendarId)
        {
            if (string.IsNullOrWhiteSpace(calendarId))
            {
                throw new ArgumentException("calendarId 不能为空。", "calendarId");
            }
        }
    }
}
