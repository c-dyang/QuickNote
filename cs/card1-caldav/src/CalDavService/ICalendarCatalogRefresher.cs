using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CalDavService;

/// <summary>
/// 卡X（2026-11-29）：日历目录缓存的可刷新入口。
///
/// 目录缓存（<see cref="CalendarCatalogCache"/>）有 7 天 TTL，这期间服务器上新增/改名的日历
/// 不会被自动发现。界面上给一个「刷新」按钮：清掉内存表 + 磁盘缓存 + 在途任务，重新做一次发现。
///
/// 之所以单独开接口而不塞进 <see cref="ICalendarService"/>：不是所有实现都有缓存
/// （本地 md 源、测试假实现都没有），塞进去会逼所有实现写空方法。
/// </summary>
public interface ICalendarCatalogRefresher
{
    /// <summary>清缓存并重新发现日历列表；返回刷新后的清单。失败时抛异常（不静默吞掉）。</summary>
    Task<IReadOnlyList<CalendarInfo>> RefreshCalendarsAsync(CancellationToken ct = default);
}
