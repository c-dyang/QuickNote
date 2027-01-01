using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace CalDavService;

/// <summary>
/// 卡X（2026-11-29）：日历目录缓存 —— 学 Thunderbird 的 <c>offlineCachedProperties</c>。
///
/// 病因（有日志为证）：每开一次面板，4 个 <c>GetEventsAsync</c> 同时冷启动，
/// 每个都跑一遍完整发现（principal → home → 逐日历 allprops），≈28 次 PROPFIND ⇒ 4.8 s。
/// Thunderbird 把「principal / calendar-home / 日历清单」持久化下来，下次启动直接读回、零请求。
///
/// 这里只持久化「目录」（id + href + displayName）这一张表，不碰事件内容：
///   · 事件读取仍由 <see cref="CalDavCalendarService.GetEventsAsync"/> 决定；
///   · 缓存过期 / 服务器换了 / 用户改了地址 ⇒ 回落到真实发现（失败即降级，不静默黑洞）。
/// </summary>
public static class CalendarCatalogCache
{
    private const string DefaultFileName = "caldav-cache.json";

    /// <summary>
    /// 缓存根目录（宿主启动时设成 data 目录）。null / 空 = 不持久化（单元测试与 CLI 默认如此）。
    /// </summary>
    public static string Directory { get; set; }

    /// <summary>目录缓存有效期；超期就重新发现一次。</summary>
    public static TimeSpan Ttl { get; set; } = TimeSpan.FromDays(7);

    public static string FilePath
    {
        get
        {
            string dir = Directory;
            return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, DefaultFileName);
        }
    }

    [DataContract]
    private sealed class CatalogFile
    {
        [DataMember(Name = "baseUri", Order = 0)] public string BaseUri;
        [DataMember(Name = "savedAt", Order = 1)] public string SavedAt;
        [DataMember(Name = "calendars", Order = 2)] public CatalogEntry[] Calendars;
    }

    [DataContract]
    private sealed class CatalogEntry
    {
        [DataMember(Name = "id", Order = 0)] public string Id;
        [DataMember(Name = "href", Order = 1)] public string Href;
        [DataMember(Name = "displayName", Order = 2)] public string DisplayName;
    }

    private static string Normalize(Uri uri)
    {
        if (uri == null) return string.Empty;
        string s = uri.ToString();
        return s.TrimEnd('/');
    }

    /// <summary>读缓存：命中返回 true 并给出目录；任何异常/过期/地址不符都返回 false（调用方回落真实发现）。</summary>
    public static bool TryLoad(Uri baseUri, out List<CalendarInfo> calendars, DateTimeOffset? now = null)
    {
        calendars = null;
        string path = FilePath;
        if (path == null || !File.Exists(path)) return false;

        try
        {
            CatalogFile file;
            using (var fs = File.OpenRead(path))
            {
                var ser = new DataContractJsonSerializer(typeof(CatalogFile));
                file = ser.ReadObject(fs) as CatalogFile;
            }

            if (file == null || file.Calendars == null || file.Calendars.Length == 0) return false;
            if (!string.Equals(Normalize(new Uri(file.BaseUri ?? string.Empty)), Normalize(baseUri), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            DateTimeOffset saved;
            if (!DateTimeOffset.TryParse(file.SavedAt ?? string.Empty, CultureInfo.InvariantCulture,
                                          DateTimeStyles.RoundtripKind, out saved))
            {
                return false;
            }

            DateTimeOffset stamp = now ?? DateTimeOffset.Now;
            if (stamp - saved > Ttl || saved - stamp > TimeSpan.FromMinutes(5)) return false;

            var list = new List<CalendarInfo>(file.Calendars.Length);
            foreach (CatalogEntry e in file.Calendars)
            {
                if (e == null || string.IsNullOrEmpty(e.Id) || string.IsNullOrEmpty(e.Href)) continue;
                list.Add(new CalendarInfo(e.Id, e.Href, e.DisplayName ?? string.Empty));
            }

            if (list.Count == 0) return false;
            calendars = list;
            return true;
        }
        catch (Exception ex)
        {
            CalDavDiagnostics.E("CalDAV：目录缓存读取失败，回落真实发现：" + ex.Message);
            return false;
        }
    }

    /// <summary>写缓存（先写临时文件再替换，避免半截文件把下次启动带崩）。失败只告警，不影响主流程。</summary>
    public static void Save(Uri baseUri, IEnumerable<CalendarInfo> calendars, DateTimeOffset? now = null)
    {
        string path = FilePath;
        if (path == null || calendars == null) return;

        try
        {
            var entries = new List<CatalogEntry>();
            foreach (CalendarInfo c in calendars)
            {
                if (c == null || string.IsNullOrEmpty(c.Id) || string.IsNullOrEmpty(c.Href)) continue;
                entries.Add(new CatalogEntry { Id = c.Id, Href = c.Href, DisplayName = c.DisplayName ?? string.Empty });
            }

            if (entries.Count == 0) return;

            var file = new CatalogFile
            {
                BaseUri = Normalize(baseUri),
                SavedAt = (now ?? DateTimeOffset.Now).ToString("o", CultureInfo.InvariantCulture),
                Calendars = entries.ToArray(),
            };

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
            {
                System.IO.Directory.CreateDirectory(dir);
            }

            string tmp = path + ".tmp";
            using (var fs = File.Create(tmp))
            {
                var ser = new DataContractJsonSerializer(typeof(CatalogFile));
                ser.WriteObject(fs, file);
            }

            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
        catch (Exception ex)
        {
            CalDavDiagnostics.E("CalDAV：目录缓存写入失败（不影响本次加载）：" + ex.Message);
        }
    }

    /// <summary>测试与「清缓存」用：删掉缓存文件。</summary>
    public static void Clear()
    {
        string path = FilePath;
        if (path == null) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { CalDavDiagnostics.E("CalDAV：清目录缓存失败：" + ex.Message); }
    }
}
