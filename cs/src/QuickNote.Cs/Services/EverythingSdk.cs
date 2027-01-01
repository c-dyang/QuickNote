// ============================================================
// QuickNote.Cs · Everything 文件搜索后端（域 7）
//
// 互操作部分照抄 RunEver 的 cs/Services/EverythingSdk.cs（本机已跑通），只改命名与
// 对外形状：那边是「多后端降级链」，这边只需要一个 SearchAsync + 一个可用性结论。
//
// 为什么不用静态 DllImport：
//   Everything64.dll 是可选依赖（可能没随发布包带上、位数不符、被改名）。
//   静态 DllImport 在 DLL 缺失时会抛 DllNotFoundException —— 在托盘消息循环里就是崩进程。
//   ⇒ 统一走 LoadLibraryW + GetProcAddress + 委托：加载失败只等于「后端不可用」。
//
// 探针判据（沿用 RunEver 的实测结论）：
//   query 成功且 GetLastError()==0 ⇒ 可用；
//   "能 LoadLibrary" ≠ "能用" —— 服务没起时 LoadLibrary 成功但 Query 返回 false / lastError != 0。
//   一律走 W（Unicode）入口：中文文件名必须。
// ============================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace QuickNote.Cs.Services
{
    /// <summary>一条搜索结果（文件）。</summary>
    public sealed class EverythingHit
    {
        public string FileName { get; internal set; }
        public string FullPath { get; internal set; }
    }

    /// <summary>一次搜索的产物。Available=false 时 Error 给出可读原因（界面据此提示「Everything 未运行」）。</summary>
    public sealed class EverythingSearchResult
    {
        internal EverythingSearchResult()
        {
            Hits = new List<EverythingHit>();
        }

        /// <summary>后端是否可用（DLL 可加载 + IPC 查询成功）。</summary>
        public bool Available { get; internal set; }

        /// <summary>不可用 / 查询失败的原因；可用且成功时为空串。</summary>
        public string Error { get; internal set; }

        /// <summary>命中的文件（已过滤掉目录），最多 limit 条。</summary>
        public List<EverythingHit> Hits { get; internal set; }

        /// <summary>本轮取到的文件命中总数（可能大于 Hits.Count，用于「... 还有 N 条」）。</summary>
        public int TotalFiles { get; internal set; }

        /// <summary>未显示、但确实命中的条数。</summary>
        public int MoreCount
        {
            get { int more = TotalFiles - Hits.Count; return more > 0 ? more : 0; }
        }
    }

    /// <summary>可用性结论（探针产物），供 selftest 与弹窗共用。</summary>
    public sealed class EverythingStatus
    {
        public bool Available { get; internal set; }
        public string DllPath { get; internal set; }
        public string Reason { get; internal set; }
        public bool DbLoaded { get; internal set; }
        public int ProbeHits { get; internal set; }
        public int LastError { get; internal set; }
        public string Version { get; internal set; }

        public string Describe()
        {
            var sb = new StringBuilder();
            sb.Append(Available ? "available" : "unavailable");
            if (!string.IsNullOrEmpty(DllPath)) sb.Append(" dll=").Append(DllPath);
            if (!string.IsNullOrEmpty(Version)) sb.Append(" ver=").Append(Version);
            sb.Append(" dbLoaded=").Append(DbLoaded ? "1" : "0");
            sb.Append(" hits=").Append(ProbeHits);
            sb.Append(" lastError=").Append(LastError);
            if (!string.IsNullOrEmpty(Reason)) sb.Append(" reason=").Append(Reason);
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------
    // 委托原型（名字与 Everything.h 一一对应）
    // ------------------------------------------------------------
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate void EvSetSearchW([MarshalAs(UnmanagedType.LPWStr)] string s);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate void EvSetBool([MarshalAs(UnmanagedType.Bool)] bool b);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate void EvSetUInt(uint v);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate bool EvQueryW([MarshalAs(UnmanagedType.Bool)] bool wait);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate uint EvUIntVoid();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate void EvGetFullPathW(uint idx, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder buf, uint nMax);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate IntPtr EvGetFileNameW(uint idx);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate bool EvBoolVoid();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate bool EvBoolUInt(uint idx);

    /// <summary>kernel32 入口（恒在，静态 DllImport 安全）。</summary>
    internal static class EvNative
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern IntPtr LoadLibraryW(string lpFileName);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi, BestFitMapping = false)]
        internal static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool FreeLibrary(IntPtr hModule);
    }

    /// <summary>
    /// 已加载的 Everything64.dll 实例（持有委托）。加载/绑定失败 ⇒ TryLoad 返回 false，
    /// **绝不抛异常到调用方**。可选导出缺失只降级对应能力，不整体判失败。
    /// </summary>
    internal sealed class EverythingApi : IDisposable
    {
        private IntPtr _mod = IntPtr.Zero;
        public string DllPath = "";

        internal EvSetSearchW SetSearchW;
        internal EvSetBool SetMatchPath, SetMatchCase, SetMatchWholeWord, SetRegex;
        internal EvSetUInt SetMax, SetOffset;
        internal EvQueryW QueryW;
        internal EvUIntVoid GetNumResults, GetTotResults, GetLastError, Reset, CleanUp;
        internal EvGetFullPathW GetResultFullPathNameW;
        internal EvGetFileNameW GetResultFileNameW;
        internal EvBoolVoid IsDBLoaded, IsAdmin;
        internal EvBoolUInt IsFileResult, IsFolderResult;
        internal EvUIntVoid GetMajorVersion, GetMinorVersion, GetRevision, GetBuildNumber;

        private T Bind<T>(string name, bool required) where T : class
        {
            IntPtr p = EvNative.GetProcAddress(_mod, name);
            if (p == IntPtr.Zero)
            {
                if (required) throw new MissingMemberException("missing export: " + name);
                return null;
            }
            return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        /// <summary>加载并绑定。失败时 out reason 给出可读原因（含 Win32 码 / 缺哪个导出）。</summary>
        public bool TryLoad(string path, out string reason)
        {
            reason = "";
            if (string.IsNullOrEmpty(path)) { reason = "DLL 路径为空"; return false; }
            if (!File.Exists(path)) { reason = "DLL 不存在: " + path; return false; }

            try { _mod = EvNative.LoadLibraryW(path); }
            catch (Exception ex)
            {
                reason = "LoadLibrary 异常: " + ex.Message;
                _mod = IntPtr.Zero;
                return false;
            }

            if (_mod == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                // 193 = ERROR_BAD_EXE_FORMAT（位数不符），126 = 找不到模块（依赖缺失）
                reason = "LoadLibrary 失败(win32=" + err
                         + (err == 193 ? " 位数不符" : err == 126 ? " 依赖缺失" : "") + ")";
                return false;
            }

            try
            {
                SetSearchW = Bind<EvSetSearchW>("Everything_SetSearchW", true);
                SetMatchPath = Bind<EvSetBool>("Everything_SetMatchPath", true);
                SetMatchCase = Bind<EvSetBool>("Everything_SetMatchCase", true);
                SetMatchWholeWord = Bind<EvSetBool>("Everything_SetMatchWholeWord", true);
                SetRegex = Bind<EvSetBool>("Everything_SetRegex", true);
                SetMax = Bind<EvSetUInt>("Everything_SetMax", true);
                SetOffset = Bind<EvSetUInt>("Everything_SetOffset", true);
                QueryW = Bind<EvQueryW>("Everything_QueryW", true);
                GetNumResults = Bind<EvUIntVoid>("Everything_GetNumResults", true);
                GetLastError = Bind<EvUIntVoid>("Everything_GetLastError", true);
                Reset = Bind<EvUIntVoid>("Everything_Reset", true);
                CleanUp = Bind<EvUIntVoid>("Everything_CleanUp", true);
                GetResultFullPathNameW = Bind<EvGetFullPathW>("Everything_GetResultFullPathNameW", true);
                GetTotResults = Bind<EvUIntVoid>("Everything_GetTotResults", false);
                GetResultFileNameW = Bind<EvGetFileNameW>("Everything_GetResultFileNameW", false);
                IsDBLoaded = Bind<EvBoolVoid>("Everything_IsDBLoaded", false);
                IsAdmin = Bind<EvBoolVoid>("Everything_IsAdmin", false);
                IsFileResult = Bind<EvBoolUInt>("Everything_IsFileResult", false);
                IsFolderResult = Bind<EvBoolUInt>("Everything_IsFolderResult", false);
                GetMajorVersion = Bind<EvUIntVoid>("Everything_GetMajorVersion", false);
                GetMinorVersion = Bind<EvUIntVoid>("Everything_GetMinorVersion", false);
                GetRevision = Bind<EvUIntVoid>("Everything_GetRevision", false);
                GetBuildNumber = Bind<EvUIntVoid>("Everything_GetBuildNumber", false);
            }
            catch (Exception ex)
            {
                reason = "导出绑定失败: " + ex.Message;
                Dispose();
                return false;
            }

            DllPath = path;
            return true;
        }

        public string VersionText()
        {
            try
            {
                if (GetMajorVersion == null) return "";
                return GetMajorVersion() + "." + GetMinorVersion() + "." + GetRevision() + "." + GetBuildNumber();
            }
            catch { return ""; }
        }

        public bool QueryDbLoaded()
        {
            try { return IsDBLoaded != null && IsDBLoaded(); }
            catch { return false; }
        }

        public void Cleanup()
        {
            try { if (CleanUp != null) CleanUp(); } catch { }
        }

        /// <summary>读回第 idx 条结果的全路径（失败返回 ""）。</summary>
        public string FullPathAt(uint idx)
        {
            try
            {
                var sb = new StringBuilder(1024);
                GetResultFullPathNameW(idx, sb, (uint)sb.Capacity);
                return sb.ToString();
            }
            catch { return ""; }
        }

        /// <summary>true = 目录；false = 文件；导出缺失时按「不是目录」处理。</summary>
        public bool IsFolderAt(uint idx)
        {
            try { return IsFolderResult != null && IsFolderResult(idx); }
            catch { return false; }
        }

        public void Dispose()
        {
            if (_mod != IntPtr.Zero)
            {
                try { if (CleanUp != null) CleanUp(); } catch { }
                try { EvNative.FreeLibrary(_mod); } catch { }
                _mod = IntPtr.Zero;
            }
        }
    }

    /// <summary>按进程位数选 DLL 名：x64 只认 Everything64.dll（误选 32 位必 BadImageFormat）。</summary>
    public static class EverythingDllLocator
    {
        private static string ProcessDllName()
        {
            return IntPtr.Size == 8 ? "Everything64.dll" : "Everything32.dll";
        }

        /// <summary>
        /// 候选路径（有序）：环境变量 QUICKNOTE_EVDLL 独占优先，其次 exe 目录，
        /// 再退到本机已知的 SDK 存放位置（RunEver 同款布局）。
        /// </summary>
        public static List<string> Candidates()
        {
            var list = new List<string>();

            string env = "";
            try { env = Environment.GetEnvironmentVariable("QUICKNOTE_EVDLL"); } catch { }
            if (!string.IsNullOrEmpty(env) && env.Trim().Length > 0)
            {
                list.Add(env.Trim());
                return list;
            }

            string fn = ProcessDllName();
            string home = "";
            try { home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
            string tmp = "";
            try { tmp = Path.GetTempPath(); } catch { }

            Add(list, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fn));
            if (home.Length > 0)
            {
                Add(list, Path.Combine(home, @"WorkBuddy\Claw\claw-tools\quicknote\everything_sdk\dll\" + fn));
            }
            if (tmp.Length > 0) Add(list, Path.Combine(tmp, "runany-src", fn));
            return list;
        }

        /// <summary>返回第一个真实存在的候选；都不存在返回 null，并提供已尝试列表。</summary>
        public static string Locate(out string tried)
        {
            var list = Candidates();
            tried = string.Join(" | ", list.ToArray());
            foreach (string p in list)
            {
                try { if (File.Exists(p)) return p; }
                catch { }
            }
            return null;
        }

        private static void Add(List<string> list, string p)
        {
            if (string.IsNullOrEmpty(p)) return;
            foreach (string s in list)
            {
                if (string.Equals(s, p, StringComparison.OrdinalIgnoreCase)) return;
            }
            list.Add(p);
        }
    }

    /// <summary>
    /// 文件搜索的唯一入口（域 7）。进程内单例：DLL 只加载一次，探针结论缓存。
    /// 所有 P/Invoke 都在锁内串行执行 —— Everything SDK 的搜索状态是「每线程一份」的，
    /// 并发调用会互相踩参数；串行化比让界面偶发串结果便宜。
    /// </summary>
    public static class EverythingSdk
    {
        private static readonly object Gate = new object();
        private static EverythingApi _api;
        private static EverythingStatus _status;

        /// <summary>可用性探针（结果缓存；force=true 重新加载/探测）。绝不抛异常。</summary>
        public static EverythingStatus Probe(bool force = false)
        {
            lock (Gate)
            {
                if (_status != null && !force) return _status;

                var st = new EverythingStatus { LastError = -1 };

                string tried;
                string path = EverythingDllLocator.Locate(out tried);
                if (path == null)
                {
                    st.Available = false;
                    st.Reason = "未找到 Everything 的 SDK DLL（" + EverythingDllLocatorProbeName()
                                + "）；已尝试: " + tried;
                    _status = st;
                    Log.Warn("EverythingSdk：" + st.Reason);
                    return st;
                }

                if (_api != null) { try { _api.Dispose(); } catch { } _api = null; }

                var api = new EverythingApi();
                string why;
                if (!api.TryLoad(path, out why))
                {
                    api.Dispose();
                    st.Available = false;
                    st.DllPath = path;
                    st.Reason = why;
                    _status = st;
                    Log.Warn("EverythingSdk：DLL 加载失败 " + path + "：" + why);
                    return st;
                }

                st.DllPath = path;
                st.Version = api.VersionText();
                st.DbLoaded = api.QueryDbLoaded();

                bool ok = false;
                try
                {
                    // 空查询 = 全部，Max 设 1 只为拿「服务活着」这一个事实
                    api.SetSearchW("");
                    api.SetMax(1);
                    api.SetOffset(0);
                    ok = api.QueryW(true);
                    st.ProbeHits = (int)api.GetNumResults();
                    st.LastError = (int)api.GetLastError();
                    api.Cleanup();
                }
                catch (Exception ex)
                {
                    st.Reason = "探针异常: " + ex.Message;
                    ok = false;
                }

                if (!ok || st.LastError != 0)
                {
                    api.Dispose();
                    st.Available = false;
                    if (string.IsNullOrEmpty(st.Reason))
                    {
                        st.Reason = "Everything 未运行或 IPC 失败（lastError=" + st.LastError + "）";
                    }
                    _status = st;
                    Log.Warn("EverythingSdk：后端不可用 —— " + st.Describe());
                    return st;
                }

                st.Available = true;
                st.Reason = "ok";
                _api = api;
                _status = st;
                Log.Info("EverythingSdk：后端可用 —— " + st.Describe());
                return st;
            }
        }

        /// <summary>
        /// 搜文件（目录已过滤）。服务不可用时返回 Available=false + Error，**不抛异常**。
        /// 内部按 limit 的 4 倍（下限 200、上限 2000）抓取，再截到 limit ——
        /// Everything 的结果里目录可能排在最前，抓少了会「看着有几条却一条文件都没有」。
        /// </summary>
        public static Task<EverythingSearchResult> SearchAsync(string query, int limit)
        {
            if (limit <= 0) limit = 50;
            return Task.Run(delegate { return SearchCore(query, limit); });
        }

        /// <summary>
        /// cardF3：按 scope 构造 Everything 查询串。
        ///   · rootScope 为空 = 「全部」（全盘，不加路径限定）；
        ///   · rootScope 非空 = 限定到该目录（语法 <c>"C:\dir\" 关键字</c>）。
        /// </summary>
        public static string BuildScopedQuery(string keyword, string rootScope)
        {
            string word = (keyword ?? string.Empty).Trim();
            string root = (rootScope ?? string.Empty).Trim();
            if (root.Length == 0) return word;
            return "\"" + root.TrimEnd('\\', '/') + "\\\" " + word;
        }

        /// <summary>
        /// cardF3：带 scope 参数的搜索。rootScope 空 = Everything 全盘；非空 = 限定在该本地目录下。
        /// 结果仍是完整本地路径（是否按根过滤由调用方决定）。
        /// </summary>
        public static Task<EverythingSearchResult> SearchScopedAsync(string keyword, string rootScope, int limit)
        {
            if (limit <= 0) limit = 50;
            string query = BuildScopedQuery(keyword, rootScope);
            return Task.Run(delegate { return SearchCore(query, limit); });
        }

        private static EverythingSearchResult SearchCore(string query, int limit)
        {
            var result = new EverythingSearchResult();

            var st = Probe();
            result.Available = st.Available;
            if (!st.Available)
            {
                result.Error = st.Reason;
                return result;
            }

            lock (Gate)
            {
                var api = _api;
                if (api == null)
                {
                    result.Available = false;
                    result.Error = "Everything SDK 未加载";
                    return result;
                }

                int fetch = limit * 4;
                if (fetch < 200) fetch = 200;
                if (fetch > 2000) fetch = 2000;

                try
                {
                    api.Reset();
                    api.SetSearchW(query ?? string.Empty);
                    api.SetMatchPath(false);
                    api.SetMatchCase(false);
                    api.SetMatchWholeWord(false);
                    api.SetRegex(false);
                    api.SetOffset(0);
                    api.SetMax((uint)fetch);

                    bool ok = api.QueryW(true);
                    int lastError = (int)api.GetLastError();
                    if (!ok || lastError != 0)
                    {
                        result.Available = false;
                        result.Error = "Everything 查询失败（IPC 错误 " + lastError + "）";
                        Log.Warn("EverythingSdk：查询「" + query + "」失败，lastError=" + lastError);
                        return result;
                    }

                    uint count = api.GetNumResults();
                    var all = new List<EverythingHit>((int)count);
                    for (uint i = 0; i < count; i++)
                    {
                        if (api.IsFolderAt(i)) continue;

                        string full = api.FullPathAt(i);
                        if (string.IsNullOrEmpty(full)) continue;

                        all.Add(new EverythingHit
                        {
                            FullPath = full,
                            FileName = Path.GetFileName(full)
                        });
                    }

                    result.TotalFiles = all.Count;
                    for (int i = 0; i < all.Count && result.Hits.Count < limit; i++)
                    {
                        result.Hits.Add(all[i]);
                    }

                    Log.Info("EverythingSdk：查询「" + query + "」命中文件 " + all.Count
                             + " 条，返回 " + result.Hits.Count + " 条");
                    return result;
                }
                catch (Exception ex)
                {
                    result.Available = false;
                    result.Error = "Everything 查询异常: " + ex.Message;
                    Log.Error("EverythingSdk：查询异常: " + ex);
                    return result;
                }
                finally
                {
                    try { api.Cleanup(); } catch { }
                }
            }
        }

        private static string EverythingDllLocatorProbeName()
        {
            return IntPtr.Size == 8 ? "Everything64.dll" : "Everything32.dll";
        }
    }
}
