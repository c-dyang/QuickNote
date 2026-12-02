using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using FileStore;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 「一天一篇日记 md」的派生能力（可选，不是事件源语义）。
    ///
    /// 口径：
    ///   · 目标文件恒为 <c>&lt;journal_dir&gt;/&lt;date&gt;.md</c>；已存在 ⇒ **直接复用**（一个字节都不改）；
    ///   · 日记用自己的模板 <c>config.diary_template</c>（缺省 <see cref="AppendService.DefaultDiaryTemplate"/>），
    ///     **不复用追加模板** <c>config.template</c> —— 后者是「往笔记里塞一段」的渲染器，语义不同；
    ///     渲染仍走同一个 <see cref="AppendService.RenderNote"/>，不另写模板引擎；
    ///   · 写盘走 md 侧同一个 <see cref="IFileStore"/>（local / webdav 都一样），先建目录再写。
    ///
    /// 本类只管「文件在不在」，绑定那一天由调用方（<see cref="PanelApiBridge"/>）负责。
    /// </summary>
    internal static class DailyNoteService
    {
        /// <summary>相对 store 根的路径：<c>&lt;journal_dir&gt;/&lt;date&gt;.md</c>。</summary>
        internal static string RelativePath(string journalDir, string date)
        {
            string dir = MdJournalSource.NormalizeDir(journalDir);
            return dir.Length == 0 ? date + ".md" : dir + "/" + date + ".md";
        }

        /// <summary>
        /// 确保 <c>&lt;journal_dir&gt;/&lt;date&gt;.md</c> 存在。存在 = 原样复用，不重写。
        /// 返回（相对路径 / 是否本次新建 / 最终文件内容）。
        /// </summary>
        internal static async Task<DailyNoteResult> EnsureAsync(IFileStore store, string journalDir,
                                                               string date, string template, DateTime day)
        {
            if (store == null) throw new ArgumentNullException("store");

            string relative = RelativePath(journalDir, date);

            try
            {
                string existing = await store.ReadTextAsync(relative).ConfigureAwait(true);
                if (existing != null)
                {
                    Log.Info("日记 md：已存在，直接复用 " + relative);
                    return new DailyNoteResult { Path = relative, Created = false, Text = existing };
                }
            }
            catch (Exception)
            {
                // 不存在（契约就是抛）——继续新建
            }

            string text = BuildContent(template, date, day);

            string dir = MdJournalSource.NormalizeDir(journalDir);
            if (dir.Length > 0)
            {
                try { await store.MkDirAsync(dir).ConfigureAwait(true); }
                catch (Exception ex) { Log.Warn("日记 md：建目录失败（继续尝试写入）" + dir + "：" + ex.Message); }
            }

            await store.WriteTextAsync(relative, text).ConfigureAwait(true);
            Log.Info("日记 md：已生成 " + relative);
            return new DailyNoteResult { Path = relative, Created = true, Text = text };
        }

        /// <summary>
        /// 卡AA：按配置解析「日记落在哪」——目录 + store。
        /// 返回 false = 没配置（journal_dir 空 / store 不可用），调用方据此提示而不落盘。
        /// 后端口径与面板一致：<c>journal_backend=webdav</c> ⇒ 远端 store，其余一律本地。
        /// </summary>
        internal static bool Resolve(QuickNoteConfig cfg, out IFileStore store, out string dir, out string backend)
        {
            store = null;
            dir = string.Empty;
            backend = MdJournalSource.BackendLocal;
            if (cfg == null) return false;

            dir = MdJournalSource.NormalizeDir(cfg.JournalDir);
            if (dir.Length == 0) return false;

            backend = (cfg.JournalBackend ?? string.Empty).Trim().ToLowerInvariant();
            bool dav = backend == MdJournalSource.BackendWebDav;
            if (!dav) backend = MdJournalSource.BackendLocal;

            try
            {
                store = dav ? cfg.RemoteStore : cfg.LocalStore;
            }
            catch (Exception ex)
            {
                Log.Warn("日记：取 store 失败（" + backend + "）：" + ex.Message);
                store = null;
            }
            return store != null;
        }

        /// <summary>
        /// 卡AA：主窗「今日日记」的核心 —— 确保当日 md 存在（已存在则一个字节都不改），
        /// 结果里带上是哪个 store，调用方据此打开。未配置 ⇒ null（不建目录、不写文件）。
        /// </summary>
        internal static async Task<DailyNoteResult> EnsureForConfigAsync(QuickNoteConfig cfg, DateTime day)
        {
            IFileStore store;
            string dir, backend;
            if (!Resolve(cfg, out store, out dir, out backend)) return null;

            string dateText = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            DailyNoteResult result = await EnsureAsync(store, dir, dateText, cfg.DiaryTemplate, day).ConfigureAwait(true);
            result.Store = store;
            result.Backend = backend;
            return result;
        }

        /// <summary>
        /// 卡AA：列一遍日记目录里现有的 <c>&lt;yyyy-MM-dd&gt;.md</c>。
        /// 面板「这天有日记」标记的**唯一**数据来源 —— 纯读，不写 CalDAV、不写 bindings。
        /// 目录不存在 / 读失败 ⇒ 空集（没记过就是没有，不当错误）。
        /// </summary>
        internal static async Task<HashSet<string>> ListDaysAsync(IFileStore store, string dir)
        {
            var days = new HashSet<string>(StringComparer.Ordinal);
            if (store == null) return days;

            IReadOnlyList<FileEntry> entries;
            try
            {
                entries = await store.ListAsync(MdJournalSource.NormalizeDir(dir)).ConfigureAwait(true);
            }
            catch (Exception)
            {
                return days;
            }
            if (entries == null) return days;

            for (int i = 0; i < entries.Count; i++)
            {
                FileEntry entry = entries[i];
                if (entry == null || entry.IsDirectory) continue;
                var m = MdJournalSource.DayFileNamePattern.Match(entry.Name ?? string.Empty);
                if (m.Success) days.Add(m.Groups[1].Value);
            }
            return days;
        }

        /// <summary>
        /// 正文 = 日记模板渲染结果（模板自带日期标题与章节）。
        /// <c>{date}</c> / <c>{weekday}</c> 与 <c>%date%</c> / <c>%datetime%</c> 里的日期按**目标日**钉住
        /// （否则补昨天的日记会写成今天），其余 <c>%time%</c> 等仍由渲染器取当前时刻。
        /// </summary>
        internal static string BuildContent(string template, string date, DateTime day)
        {
            string tpl = string.IsNullOrWhiteSpace(template) ? AppendService.DefaultDiaryTemplate : template;
            string weekday = "周" + "日一二三四五六"[(int)day.DayOfWeek];

            string nowTime = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            tpl = tpl.Replace("{date}", date)
                     .Replace("{weekday}", weekday)
                     .Replace("%datetime%", date + " " + nowTime)
                     .Replace("%date%", date);

            return AppendService.RenderNote(tpl, string.Empty, null, null, null);
        }
    }

    /// <summary><see cref="DailyNoteService.EnsureAsync"/> 的结果。</summary>
    internal sealed class DailyNoteResult
    {
        /// <summary>相对 store 根的路径（就是写进绑定表的 path）。</summary>
        public string Path { get; set; }
        public bool Created { get; set; }
        public string Text { get; set; }

        /// <summary>卡AA：这个文件在哪个 store 上（local / webdav 都是这一套读写），打开时按它选。</summary>
        public IFileStore Store { get; set; }

        /// <summary>卡AA：落盘后端（<c>local</c> / <c>webdav</c>）。</summary>
        public string Backend { get; set; }
    }
}
