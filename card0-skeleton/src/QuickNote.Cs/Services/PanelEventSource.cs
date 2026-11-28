using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 面板日历的一个事件（前端契约 <c>panel.html</c> 的 events[] 元素）。
    /// 日期一律用 <c>yyyy-MM-dd</c> 字符串：日历面板只按「天」渲染，不碰时区换算。
    /// </summary>
    internal sealed class PanelEventItem
    {
        public string Uid { get; set; }
        public string CalendarId { get; set; }
        public string Summary { get; set; }
        /// <summary>yyyy-MM-dd（前端按它和选中日比对）。</summary>
        public string Date { get; set; }
        public bool AllDay { get; set; }
        /// <summary>非全天事件的开始时间（本卡的 md 源恒为 null）。</summary>
        public string Start { get; set; }

        /// <summary>
        /// 卡T：条目与 md 的绑定状态（bound / missing / orphan），默认 null（= 不出这个字段）。
        /// 由日历层（<see cref="PanelCalendarSource"/>）填充；md 源不写它，所以
        /// calendar_backend=none 时 JSON 与本字段引入前逐字节一致。
        /// </summary>
        public string Binding { get; set; }

        /// <summary>
        /// 2026-11-28：条目对应的 md（本地绝对路径优先；跨设备时是 WebDAV URL）。
        /// md 源直接填；日历源按 front matter 的 qn-event 反查后填。空 = 这条没有 md。
        /// </summary>
        public string Path { get; set; }

        /// <summary>
        /// 2026-11-28：md 后端（local / webdav）。点击时按它选 store ——
        /// 之前只拼本机路径，WebDAV 上的 md 根本打不开。
        /// </summary>
        public string Backend { get; set; }

        /// <summary>store 相对路径（如 calendar/2026-11-28-测试.md），与 <see cref="Backend"/> 配对使用。</summary>
        public string RelPath { get; set; }
    }

    /// <summary>面板的日历条目（前端 calendars[]）。</summary>
    internal sealed class PanelCalendar
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }

    /// <summary>
    /// <see cref="IPanelEventSource.ListAsync"/> 的结果。
    /// <c>Configured=false</c> 表示「后端没启用」（journal_dir 为空），前端据此显示提示文案。
    /// </summary>
    internal sealed class PanelQueryResult
    {
        public PanelQueryResult()
        {
            Events = new List<PanelEventItem>();
            Dots = new Dictionary<string, int>(StringComparer.Ordinal);
            Calendars = new List<PanelCalendar>();
        }

        public bool Configured { get; set; }
        public List<PanelEventItem> Events { get; private set; }
        /// <summary>date → 当天事件数（前端日期格下面的小点）。</summary>
        public Dictionary<string, int> Dots { get; private set; }
        public List<PanelCalendar> Calendars { get; private set; }
    }

    /// <summary>
    /// 面板事件的「源」接缝（卡P）。
    ///
    /// 日历 ↔ md 的最终架构还没定：
    ///   · 方案 B（md 即日程）：<see cref="MdJournalSource"/> —— 本卡实现的唯一实现；
    ///   · 方案 A（CalDAV 为源）：将来加一个 <c>CalDavSource</c>，把 card1-caldav 的
    ///     <c>ICalendarService</c> 包进来即可，**面板后端与前端都不用改**。
    ///
    /// 本卡刻意**不**引用 <c>ICalendarService</c>：架构 A 还没拍板，接线属于那张卡。
    /// </summary>
    internal interface IPanelEventSource
    {
        /// <summary>列出 [from, to]（含端点，按天）内的事件 + 每天计数 + 日历清单。</summary>
        Task<PanelQueryResult> ListAsync(DateTime from, DateTime to);

        /// <summary>新建一条（date = yyyy-MM-dd）。返回事件 uid；失败直接抛，由后端转成 {ok:false,error}。</summary>
        Task<string> CreateAsync(string date, string summary, string calendarId);
    }

    /// <summary>
    /// 预留：架构 A（CalDAV 为源）的实现位。**本卡不实现**，只留形状与注释，
    /// 确保将来只需填这一个类，不动 <see cref="PanelApiBridge"/> 与 panel.html。
    ///
    /// 将来要做的（备忘，别现在做）：
    ///   1. 配置里加 <c>caldav { url, user, password, calendar }</c>；
    ///   2. 用 <c>CalDavServiceFactory.Create(baseUrl, user, password)</c> 建 <c>ICalendarService</c>；
    ///   3. ListAsync → <c>GetEventsAsync(calendarId, from, to)</c>；
    ///      CreateAsync → <c>CreateEventAsync</c>，再把 VEVENT 的 DESCRIPTION 写成 md 的链接；
    ///   4. 事件落 md 仍走本卡的 <see cref="MdJournalSource"/>（写文件那半截是共用的）。
    /// </summary>
    internal sealed class CalDavSource : IPanelEventSource
    {
        public Task<PanelQueryResult> ListAsync(DateTime from, DateTime to)
        {
            throw new NotSupportedException("journal_source=caldav 未实现（架构 A 待定，本卡只做 md）");
        }

        public Task<string> CreateAsync(string date, string summary, string calendarId)
        {
            throw new NotSupportedException("journal_source=caldav 未实现（架构 A 待定，本卡只做 md）");
        }
    }
}
