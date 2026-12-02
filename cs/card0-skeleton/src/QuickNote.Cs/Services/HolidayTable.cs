// ============================================================
// QuickNote.Cs · 法定节假日 / 调休表（Assets\holidays.json，内嵌）
//
// 为什么内嵌而不读 data\：
//   · stage-repo.ps1 的 $xd 把整个 data\ 排除 ⇒ 放那儿进不了 GitHub；
//   · package.ps1 只白名单拷 data\preview-themes\*.css ⇒ 放那儿也进不了 zip
//     （2026-11-29 那版漏 css 就是同一个坑）。
//   内嵌进程序集后两边天然都满足，运行时零外部文件依赖。
//
// 数据来源与校验：tools\gen-holidays.ps1（三源交叉校验：holiday-cn / chinese-days /
//   timor.tech，任一年两集合不一致就拒绝写盘）。
//
// 语义（与 a5_calendar\data.py 的 HOLIDAY_TABLE 同构）：
//   1 = 休（法定放假）  2 = 班（调休补班）
//   注意「与周末连休」的普通周末**不在表里** —— 周末由日历自身判定，补班日要盖过周末。
//
// 失败一律软降级：资源缺失/JSON 坏 ⇒ 空表（面板只少「休/班」标记，不白屏不报错）。
// ============================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace QuickNote.Cs.Services
{
    /// <summary>法定节假日 / 调休补班表（只读，进程内缓存一次）。</summary>
    internal static class HolidayTable
    {
        /// <summary>法定放假。</summary>
        public const int Rest = 1;

        /// <summary>调休补班（上班）。</summary>
        public const int Work = 2;

        private const string ResourceSuffix = "Assets.holidays.json";
        private const string PackUri = "pack://application:,,,/Assets/holidays.json";

        private static readonly object Gate = new object();
        private static Dictionary<string, int> _days;      // yyyyMMdd -> 1|2
        private static Dictionary<string, string> _names;  // yyyyMMdd -> 节日名
        private static bool _loaded;
        private static string _failReason;

        /// <summary>表里有多少条（selftest / 诊断用；未加载则触发加载）。</summary>
        internal static int Count
        {
            get
            {
                EnsureLoaded();
                return _days == null ? 0 : _days.Count;
            }
        }

        /// <summary>加载失败的原因（成功时为 null）。</summary>
        internal static string FailReason
        {
            get
            {
                EnsureLoaded();
                return _failReason;
            }
        }

        /// <summary>
        /// 取某天的类型与节日名。返回 false = 这天既不是法定假日也不是补班日（含数据缺失）。
        /// </summary>
        internal static bool TryGet(DateTime day, out int type, out string name)
        {
            EnsureLoaded();
            type = 0;
            name = null;
            if (_days == null) return false;

            string key = day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            if (!_days.TryGetValue(key, out type)) return false;
            if (_names != null) _names.TryGetValue(key, out name);
            return true;
        }

        /// <summary>该年是否在表内（缺年份 ⇒ 面板按「周末红」兜底，不猜法定）。</summary>
        internal static bool HasYear(int year)
        {
            EnsureLoaded();
            if (_days == null) return false;
            string prefix = year.ToString("0000", CultureInfo.InvariantCulture);
            foreach (string k in _days.Keys)
            {
                if (k.StartsWith(prefix, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>selftest 用：清掉缓存，下次访问重新加载。</summary>
        internal static void Reset()
        {
            lock (Gate)
            {
                _days = null;
                _names = null;
                _loaded = false;
                _failReason = null;
            }
        }

        /// <summary>selftest 用：直接喂一段 JSON（走与真实资源完全相同的解析路径）。</summary>
        internal static bool LoadFromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            return Parse(json, "inline");
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            lock (Gate)
            {
                if (_loaded) return;
                _loaded = true;

                string json = ReadResource();
                if (json == null) return;
                Parse(json, "holidays.json");
            }
        }

        /// <summary>读内嵌资源；先按清单名，再按后缀兜底（LogicalName 变了也不至于失据）。</summary>
        private static string ReadResource()
        {
            try
            {
                Assembly asm = typeof(HolidayTable).Assembly;
                string name = "QuickNote.Cs." + ResourceSuffix;
                Stream s = asm.GetManifestResourceStream(name);

                if (s == null)
                {
                    foreach (string candidate in asm.GetManifestResourceNames())
                    {
                        if (candidate.EndsWith(ResourceSuffix, StringComparison.OrdinalIgnoreCase))
                        {
                            s = asm.GetManifestResourceStream(candidate);
                            break;
                        }
                    }
                }

                if (s == null)
                {
                    // 万一以后改成 WPF Resource（pack URI）也能用。
                    var info = System.Windows.Application.GetResourceStream(new Uri(PackUri, UriKind.Absolute));
                    s = info == null ? null : info.Stream;
                }

                if (s == null)
                {
                    _failReason = "找不到内嵌资源 " + ResourceSuffix;
                    Log.Warn("节假日表：" + _failReason + "（面板不显示休/班标记）");
                    return null;
                }

                using (s)
                using (var reader = new StreamReader(s, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
            catch (Exception ex)
            {
                _failReason = ex.GetType().Name + ": " + ex.Message;
                Log.Warn("节假日表：读内嵌资源失败 —— " + _failReason);
                return null;
            }
        }

        private static bool Parse(string json, string origin)
        {
            try
            {
                var settings = new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true };
                var ser = new DataContractJsonSerializer(typeof(HolidayFileDto), settings);

                HolidayFileDto dto;
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                {
                    dto = ser.ReadObject(ms) as HolidayFileDto;
                }

                if (dto == null || dto.Days == null || dto.Days.Count == 0)
                {
                    _failReason = origin + " 解析出 0 条";
                    Log.Warn("节假日表：" + _failReason);
                    return false;
                }

                var days = new Dictionary<string, int>(dto.Days.Count, StringComparer.Ordinal);
                foreach (KeyValuePair<string, int> kv in dto.Days)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Key.Length != 8) continue;
                    if (kv.Value != Rest && kv.Value != Work) continue;
                    days[kv.Key] = kv.Value;
                }

                var names = new Dictionary<string, string>(StringComparer.Ordinal);
                if (dto.Names != null)
                {
                    foreach (KeyValuePair<string, string> kv in dto.Names)
                    {
                        if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value)) names[kv.Key] = kv.Value;
                    }
                }

                _days = days;
                _names = names;
                _failReason = null;
                // ★ 必须同时置 _loaded：Reset() 后直接 LoadFromJson（selftest 的解析路径自证）
                //   若只填表不置位，下一次 TryGet 会走 EnsureLoaded 把内嵌资源重新灌进来，
                //   喂进去的 inline 表当场被覆盖 —— 断言就会看到「解析成功但读不到」。
                _loaded = true;
                Log.Info("节假日表：已加载 " + days.Count + " 条（schema=" + dto.Schema + "，源 " + origin + "）");
                return true;
            }
            catch (Exception ex)
            {
                _failReason = ex.GetType().Name + ": " + ex.Message;
                Log.Warn("节假日表：解析失败 —— " + _failReason);
                return false;
            }
        }

        [DataContract]
        private sealed class HolidayFileDto
        {
            [DataMember(Name = "schema")]
            public int Schema { get; set; }

            [DataMember(Name = "days")]
            public Dictionary<string, int> Days { get; set; }

            [DataMember(Name = "names")]
            public Dictionary<string, string> Names { get; set; }
        }
    }
}
