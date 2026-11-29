using System;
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
    ///   · 正文复用既有 <c>config.template</c> 渲染器（<see cref="AppendService.RenderNote"/>），
    ///     不另写一套模板引擎；日期类占位符按目标日钉住，时间类仍取当前时刻；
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
        /// 正文 = 标题行 + 模板渲染结果。模板占位符里的 <c>%date%</c> / <c>%datetime%</c>
        /// 按**目标日**钉住（否则补昨天的日记会写成今天），<c>%time%</c> 留给渲染器取当前时刻。
        /// </summary>
        internal static string BuildContent(string template, string date, DateTime day)
        {
            string tpl = string.IsNullOrWhiteSpace(template) ? AppendService.DefaultTemplate : template;

            string nowTime = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            tpl = tpl.Replace("%datetime%", date + " " + nowTime)
                     .Replace("%date%", date);

            string body = AppendService.RenderNote(tpl, string.Empty, null, null, null);

            string weekday = "周" + "日一二三四五六"[(int)day.DayOfWeek];
            return "# " + date + " " + weekday + "\n\n" + body;
        }
    }

    /// <summary><see cref="DailyNoteService.EnsureAsync"/> 的结果。</summary>
    internal sealed class DailyNoteResult
    {
        /// <summary>相对 store 根的路径（就是写进绑定表的 path）。</summary>
        public string Path { get; set; }
        public bool Created { get; set; }
        public string Text { get; set; }
    }
}
