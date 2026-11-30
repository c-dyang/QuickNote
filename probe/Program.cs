using System;
using System.Linq;
using System.Threading.Tasks;
using CalDavService;
using FileStore;

namespace probe
{
    /// <summary>
    /// 真机验收探针。凭据全部从环境变量取，绝不落盘、绝不打印。
    ///   QN_CALDAV_URL  QN_CAL_USER  QN_CAL_PASS  QN_CAL_NAME
    ///   QN_WEBDAV_URL  QN_WD_USER   QN_WD_PASS   QN_WD_ROOT
    ///   QN_MODE = read | write
    /// </summary>
    internal static class Program
    {
        private static int Main() => MainAsync().GetAwaiter().GetResult();

        private static async Task<int> MainAsync()
        {
            var calUrl = Env("QN_CALDAV_URL");
            var wdUrl = Env("QN_WEBDAV_URL");
            var calUser = Env("QN_CAL_USER");
            var calPass = Env("QN_CAL_PASS");
            var wdUser = Env("QN_WD_USER");
            var wdPass = Env("QN_WD_PASS");
            var wdRoot = Env("QN_WD_ROOT") ?? "";
            var mode = (Env("QN_MODE") ?? "read").ToLowerInvariant();
            var calName = Env("QN_CAL_NAME");

            Console.WriteLine($"[PROBE] mode={mode} calUserLen={calUser?.Length ?? 0} calPassLen={calPass?.Length ?? 0} wdUserLen={wdUser?.Length ?? 0} wdPassLen={wdPass?.Length ?? 0}");
            Console.WriteLine($"[PROBE] caldav={calUrl}");
            Console.WriteLine($"[PROBE] webdav={wdUrl} root='{wdRoot}'");

            var fail = 0;
            CalendarInfo target = null;

            // ---------- 1. CalDAV: 列日历 ----------
            try
            {
                var svc = new CalDavServiceFactory().Create(calUrl, calUser, calPass);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var cals = await svc.ListCalendarsAsync().ConfigureAwait(false);
                sw.Stop();

                Console.WriteLine($"[CALDAV] calendars={cals.Count} elapsed={sw.ElapsedMilliseconds}ms");
                foreach (var c in cals)
                {
                    var mark = string.Equals(c.DisplayName, calName, StringComparison.OrdinalIgnoreCase) ? "  <== TARGET" : "";
                    Console.WriteLine($"   - id={c.Id} | name={c.DisplayName} | href={c.Href}{mark}");
                }

                if (cals.Count == 0)
                {
                    Console.WriteLine("[CALDAV] WARN 0 个日历 —— 可能是凭据错误（卡1 TODO#5：库把 401 吞成空集合），不等于服务器没有日历");
                    fail++;
                }

                target = cals.FirstOrDefault(c => string.Equals(c.DisplayName, calName, StringComparison.OrdinalIgnoreCase))
                         ?? cals.FirstOrDefault();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CALDAV] FAIL {ex.GetType().Name}: {ex.Message}");
                fail++;
            }

            // ---------- 2. WebDAV: 列根 + 中文目录下钻 ----------
            try
            {
                var store = new FileStoreFactory().CreateWebDav(wdUrl, wdUser, wdPass, wdRoot);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var items = await store.ListAsync("").ConfigureAwait(false);
                sw.Stop();

                Console.WriteLine($"[WEBDAV] items={items.Count} elapsed={sw.ElapsedMilliseconds}ms  (root='{wdRoot}')");
                foreach (var i in items.Take(12))
                {
                    Console.WriteLine($"   - {(i.IsDirectory ? "DIR " : "FILE")} {i.Name}  size={i.Size}  path={i.Path}");
                }

                var zh = items.FirstOrDefault(x => x.IsDirectory && x.Name.Any(ch => ch > 0x2E80));
                if (zh == null)
                {
                    Console.WriteLine("[WEBDAV] WARN 未找到中文命名目录，中文编码用例跳过");
                }
                else
                {
                    var sub = await store.ListAsync(zh.Path).ConfigureAwait(false);
                    Console.WriteLine($"[WEBDAV] 中文目录下钻 '{zh.Name}' (path={zh.Path}) -> {sub.Count} 项  OK");
                }

                // 读一个已知文件，验证 ReadTextAsync 下载路径
                var f = items.FirstOrDefault(x => !x.IsDirectory && x.Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
                if (f != null)
                {
                    var text = await store.ReadTextAsync(f.Path).ConfigureAwait(false);
                    Console.WriteLine($"[WEBDAV] read '{f.Name}' ok chars={text.Length}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WEBDAV] FAIL {ex.GetType().Name}: {ex.Message}");
                fail++;
            }

            // ---------- 3. 写操作（仅 mode=write）----------
            if (mode == "write")
            {
                fail += await WriteProbeAsync(calUrl, calUser, calPass, target).ConfigureAwait(false);
            }

            Console.WriteLine($"[PROBE] RESULT fail={fail}");
            return fail == 0 ? 0 : 1;
        }

        private static async Task<int> WriteProbeAsync(string calUrl, string user, string pass, CalendarInfo target)
        {
            if (target == null)
            {
                Console.WriteLine("[WRITE] SKIP 没有可用日历");
                return 1;
            }

            var svc = new CalDavServiceFactory().Create(calUrl, user, pass);
            var uid = "qnprobe-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            var today = DateTimeOffset.Now.Date;

            try
            {
                var ev = new CalendarEventDto
                {
                    Uid = uid,
                    Summary = "QN-PROBE 自检事件（可删）",
                    Start = today,
                    End = today.AddDays(1),
                    IsAllDay = true,
                    Description = "由 C# CalDAV 服务层真机验收创建",
                };
                var createdUid = await svc.CreateEventAsync(target.Id, ev).ConfigureAwait(false);
                Console.WriteLine($"[WRITE] create ok uid={createdUid} calendar={target.DisplayName}");

                var from = today.AddDays(-1);
                var to = today.AddDays(3);
                var list = await svc.GetEventsAsync(target.Id, from, to).ConfigureAwait(false);
                var got = list.FirstOrDefault(x => x.Uid == createdUid);
                if (got == null)
                {
                    Console.WriteLine($"[WRITE] FAIL 读回未找到 uid={createdUid}（范围内共 {list.Count} 条）");
                    return 1;
                }

                Console.WriteLine($"[WRITE] read-back ok summary='{got.Summary}' allDay={got.IsAllDay} start={got.Start:yyyy-MM-dd HH:mm zzz} etag={(string.IsNullOrEmpty(got.ETag) ? "<null>" : "有")}");

                var upd = got with { Summary = got.Summary + " [已改]" };
                await svc.UpdateEventAsync(target.Id, upd).ConfigureAwait(false);
                var list2 = await svc.GetEventsAsync(target.Id, from, to).ConfigureAwait(false);
                var got2 = list2.FirstOrDefault(x => x.Uid == createdUid);
                Console.WriteLine($"[WRITE] update ok summary2='{got2?.Summary}'");

                await svc.DeleteEventAsync(target.Id, createdUid).ConfigureAwait(false);
                var list3 = await svc.GetEventsAsync(target.Id, from, to).ConfigureAwait(false);
                var still = list3.Any(x => x.Uid == createdUid);
                Console.WriteLine($"[WRITE] delete ok stillPresent={still}");
                return still ? 1 : 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WRITE] FAIL {ex.GetType().Name}: {ex.Message}");
                return 1;
            }
        }

        private static string Env(string name) => Environment.GetEnvironmentVariable(name);
    }
}
