using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using FileStore;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// getsel-ahk.exe 的解析结果（卡R0）。<see cref="Path"/> 为 null 表示四种布局都没命中，
    /// 此时 <see cref="Message"/> 就是给用户看的那句话（带「已尝试」逐条路径）。
    /// </summary>
    public sealed class GetSelProbe
    {
        public GetSelProbe(string path, string origin, string[] tried)
        {
            Path = path;
            Origin = origin;
            Tried = tried ?? new string[0];
        }

        /// <summary>命中的绝对路径；没命中为 null。</summary>
        public string Path { get; private set; }

        /// <summary>命中来源：<c>exe-dir</c> / <c>exe-tools</c> / <c>ancestor</c>；没命中为 null。</summary>
        public string Origin { get; private set; }

        /// <summary>查过的路径（顺序即查找顺序，去重后）。</summary>
        public string[] Tried { get; private set; }

        public bool Found
        {
            get { return Path != null; }
        }

        /// <summary>给日志/自检用的一行：<c>a | b | c</c>。</summary>
        public string TriedList
        {
            get { return string.Join(" | ", Tried); }
        }

        /// <summary>没命中时的完整错误文案（调用方直接塞进 CaptureResult.Error）。</summary>
        public string Message
        {
            get
            {
                return "摘录需要 getsel-ahk.exe，安装包应随附；已尝试：" + TriedList;
            }
        }
    }

    /// <summary>
    /// 一个追加目标：配置里 append_targets 的一项，或 append_target（上次用过的）。
    /// type 为空一律按 local 处理（与 py 版一致）。
    /// </summary>
    public sealed class AppendTarget
    {
        public AppendTarget(string name, string type, string path)
        {
            Name = name;
            Type = type;
            Path = path;
        }

        public string Name { get; private set; }
        public string Type { get; private set; }
        public string Path { get; private set; }

        public bool IsWebDav
        {
            get { return string.Equals(Type, "webdav", StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>下拉框显示文本：py 版是「[WD] 文件名」或「文件名」。</summary>
        public string DisplayLabel
        {
            get
            {
                string file = Path ?? string.Empty;
                int cut = file.LastIndexOfAny(new[] { '/', '\\' });
                if (cut >= 0) file = file.Substring(cut + 1);
                if (file.Length == 0) file = Name ?? string.Empty;
                return (IsWebDav ? "[WD] " : "") + file;
            }
        }

        public override string ToString()
        {
            return DisplayLabel;
        }
    }

    /// <summary>一次摘录采集的结果：选中文本 + 可选的来源窗口信息 / URL。</summary>
    public sealed class CaptureResult
    {
        public CaptureResult()
        {
            Content = string.Empty;
        }

        public CaptureResult(string content, string source, string title, string url)
        {
            Content = content ?? string.Empty;
            Source = source ?? string.Empty;
            Title = title ?? string.Empty;
            Url = url ?? string.Empty;
            Ok = true;
        }

        public string Content { get; set; }
        public string Source { get; set; }
        public string Title { get; set; }
        public string Url { get; set; }
        public bool Ok { get; set; }
        public string Error { get; set; }

        public static CaptureResult Fail(string error)
        {
            return new CaptureResult { Ok = false, Error = error };
        }
    }

    /// <summary>
    /// 快捷追加（域 15）：采集选中文本 → render_note 渲染 → 经 IFileStore 追加。
    ///
    /// 采集器是外部 getsel-ahk.exe（契约见批F2 handoff §4）：
    ///   · RedirectStandardOutput = true 必须保留 —— 脚本会 AttachConsole(ATTACH_PARENT_PROCESS)，
    ///     若子进程继承真控制台就会 AllocConsole() 弹黑框；重定向后 stdout 是 pipe，不会弹窗。
    ///   · stdout: "&lt;选中文本&gt;\n---URL---\n&lt;url&gt;"；退出码 0=有文本、1=没抓到。
    ///
    /// 写入一律走 IFileStore（本地 / WebDAV 都是），不直接 File.AppendAllText，
    /// 这样 WebDAV 目标也能按「读全文 → 拼 → 写回」追加。
    /// </summary>
    public sealed class AppendService
    {
        /// <summary>py 版 DEFAULT_TEMPLATE 逐字对齐（不要改空白与破折号）。</summary>
        public const string DefaultTemplate = "────────── %date% %time% ──────────\n%content%%meta%";

        /// <summary>
        /// 日记骨架（一天一页）：**不是**追加模板 —— 追加模板是「时间戳 + 来源 + 摘录正文块」，
        /// 往目标笔记里塞一段；日记是一天的页面骨架（日期标题 + 章节）。两者配置键分开
        /// （<c>diary_template</c> / <c>template</c>），不要互相复用。
        /// <c>{date}</c> / <c>{weekday}</c> 由 <see cref="DailyNoteService.BuildContent"/> 替换。
        /// </summary>
        public const string DefaultDiaryTemplate = "# {date} {weekday}\n\n## 今天\n\n## 待办\n";

        private const string UrlSeparator = "\n---URL---\n";
        private const int CaptureTimeoutMs = 4000;

        private readonly IFileStore _local;
        private readonly IFileStore _remote;

        public AppendService(IFileStore local, IFileStore remote, string template)
        {
            _local = local;
            _remote = remote;
            Template = string.IsNullOrWhiteSpace(template) ? DefaultTemplate : template;
        }

        public string Template { get; private set; }

        /// <summary>selftest 注入假采集器用；非 null 时不再启动 AHK（避免抢焦点）。</summary>
        public Func<Task<CaptureResult>> CaptureOverride { get; set; }

        // ------------------------------------------------------------ 采集

        /// <summary>
        /// 2026-11-28：getsel 输出编码自适应。AHK 经 AttachConsole 写 stdout 用的是**控制台代码页**
        /// （简中机器 = GBK/936），固定按 UTF-8 解就会乱码；py 版用 text 模式其实同样有这风险。
        /// 做法：读原始字节 → 先 UTF-8 严格解，失败回落 936。
        /// </summary>
        private static string DecodeSmart(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return string.Empty;
            try
            {
                return new UTF8Encoding(false, true).GetString(raw).Trim('\uFEFF', '\r', '\n', ' ');
            }
            catch (DecoderFallbackException)
            {
                try { return Encoding.GetEncoding(936).GetString(raw).Trim('\r', '\n', ' '); }
                catch { return Encoding.UTF8.GetString(raw); }
            }
        }

        private static async Task<byte[]> ReadAllBytesAsync(Stream stream)
        {
            using (var ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms).ConfigureAwait(false);
                return ms.ToArray();
            }
        }
        /// <summary>异步采集：有覆盖委托就用它，否则后台线程跑 getsel-ahk.exe。</summary>
        public async Task<CaptureResult> CaptureAsync()
        {
            var hook = CaptureOverride;
            if (hook != null)
            {
                var injected = await hook().ConfigureAwait(false);
                return injected ?? CaptureResult.Fail("采集委托返回 null");
            }

            return await Task.Run(delegate { return CaptureCore(); }).ConfigureAwait(false);
        }

        private CaptureResult CaptureCore()
        {
            GetSelProbe probe = ResolveGetSelProbe(null);
            if (!probe.Found)
            {
                Log.Error("摘录：getsel 解析失败 — " + probe.Message);
                return CaptureResult.Fail(probe.Message);
            }

            string exe = probe.Path;
            Log.Info("摘录：getsel 解析命中（来源=" + probe.Origin + "）" + exe);

            // 热键触发时前台还是用户的窗口，先取来源信息（进程名 / 标题）
            string source, title;
            ReadForegroundInfo(out source, out title);

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                RedirectStandardOutput = true,      // ← 契约要求：拿 pipe，避免 AllocConsole 弹黑框
                CreateNoWindow = true,
                // 编码自适应：不预设 Encoding，改为读原始字节后 UTF-8→GBK 自动判定（见 DecodeSmart）
            };

            // 2026-11-28：getsel-ahk.exe 是 AutoHotkey64.exe 的改名副本，**不带参数启动时
            // AHK 会去找与自身同名的脚本**（getsel-ahk.ahk）。安装包/便携包里脚本叫 getsel.ahk，
            // 于是报「Script file not found: …\getsel-ahk.ahk」。
            // 这里显式把脚本路径传进去：优先同目录 getsel-ahk.ahk，其次 getsel.ahk。
            try
            {
                string dir = Path.GetDirectoryName(exe) ?? string.Empty;
                string script = Path.Combine(dir, "getsel-ahk.ahk");
                if (!File.Exists(script)) script = Path.Combine(dir, "getsel.ahk");
                if (File.Exists(script)) psi.Arguments = "\"" + script + "\"";
                else Log.Warn("摘录：找不到 getsel 脚本（getsel-ahk.ahk / getsel.ahk 都不在 " + dir + "）");
            }
            catch (Exception ex) { Log.Warn("摘录：拼 getsel 脚本参数失败：" + ex.Message); }

            string stdout = string.Empty;
            int exitCode = 1;

            try
            {
                using (var process = new Process { StartInfo = psi })
                {
                    process.Start();
                    Task<byte[]> read = ReadAllBytesAsync(process.StandardOutput.BaseStream);

                    if (!process.WaitForExit(CaptureTimeoutMs))
                    {
                        Log.Warn("摘录：getsel-ahk.exe 超过 " + CaptureTimeoutMs + "ms 未退出，强制结束");
                        try { process.Kill(); } catch { }
                        try { process.WaitForExit(1000); } catch { }
                    }

                    try { stdout = DecodeSmart(read.GetAwaiter().GetResult()); }
                    catch (Exception ex) { Log.Warn("摘录：读取 getsel 输出失败：" + ex.Message); }

                    exitCode = process.HasExited ? process.ExitCode : 1;
                }
            }
            catch (Exception ex)
            {
                return CaptureResult.Fail("启动 getsel-ahk.exe 失败：" + ex.Message);
            }

            var capture = ParseCapture(stdout, exitCode);
            if (capture.Ok)
            {
                capture.Source = source;
                capture.Title = title;
            }
            return capture;
        }

        /// <summary>解析 AHK 的 stdout（契约见 handoff §4）：文本 + 可选 ---URL--- 段。</summary>
        public static CaptureResult ParseCapture(string stdout, int exitCode)
        {
            if (exitCode != 0)
            {
                return CaptureResult.Fail("getsel 退出码 " + exitCode + "（没有抓到选中文本）");
            }

            string raw = (stdout ?? string.Empty).Trim();
            if (raw.Length == 0)
            {
                return CaptureResult.Fail("getsel 没有输出文本");
            }

            string text = raw;
            string url = string.Empty;

            int sep = raw.IndexOf(UrlSeparator, StringComparison.Ordinal);
            if (sep >= 0)
            {
                text = raw.Substring(0, sep);
                url = raw.Substring(sep + UrlSeparator.Length).Trim();
            }

            if (text.Length == 0)
            {
                return CaptureResult.Fail("getsel 输出里没有文本段");
            }

            return new CaptureResult(text, string.Empty, string.Empty, url);
        }

        /// <summary>
        /// 解析 getsel-ahk.exe 的路径（卡R0 改写）。**查找顺序固定**，命中即用：
        ///   1. <c>&lt;exe 目录&gt;\getsel-ahk.exe</c>          —— 安装器把 exe 平铺在程序目录时
        ///   2. <c>&lt;exe 目录&gt;\tools\getsel-ahk.exe</c>    —— 安装器放在 tools 子目录时
        ///   3. 从 exe 目录向上最多 10 层的 <c>&lt;祖先&gt;\quicknote\getsel-ahk.exe</c>
        ///      —— 开发期（本仓 quicknote\ 与 card0-skeleton\ 并存）兜底
        ///   4. 都没有 ⇒ <see cref="GetSelProbe.Path"/> = null，由调用方给出「已尝试」清单
        ///
        /// 老实现只有第 3 条，装到 %LOCALAPPDATA%\Programs\QuickNote.Cs\ 或 tools\QuickNote.Cs\
        /// 之后整条摘录功能会静默失效 —— 这就是本卡要修的东西。
        /// </summary>
        public static GetSelProbe ResolveGetSelProbe(string baseDirectory)
        {
            string dir = string.IsNullOrWhiteSpace(baseDirectory)
                ? AppDomain.CurrentDomain.BaseDirectory
                : baseDirectory;

            var tried = new List<string>();
            if (string.IsNullOrEmpty(dir))
            {
                return new GetSelProbe(null, null, tried.ToArray());
            }

            // 1. exe 同目录
            string direct = Path.Combine(dir, "getsel-ahk.exe");
            tried.Add(direct);
            if (File.Exists(direct)) return new GetSelProbe(direct, "exe-dir", tried.ToArray());

            // 2. exe 同目录的 tools 子目录
            string inTools = Path.Combine(dir, "tools", "getsel-ahk.exe");
            tried.Add(inTools);
            if (File.Exists(inTools)) return new GetSelProbe(inTools, "exe-tools", tried.ToArray());

            // 3. 祖先兜底：<祖先>\quicknote\getsel-ahk.exe（含 baseDir 自身）
            string cursor = dir;
            for (int i = 0; i < 10 && !string.IsNullOrEmpty(cursor); i++)
            {
                string candidate = Path.Combine(cursor, "quicknote", "getsel-ahk.exe");
                // 第 1/2 步已经查过的路径不再重复记，免得「已尝试」里出现同一行两遍
                if (!tried.Contains(candidate)) tried.Add(candidate);
                if (File.Exists(candidate)) return new GetSelProbe(candidate, "ancestor", tried.ToArray());

                var parent = Directory.GetParent(cursor);
                if (parent == null) break;
                cursor = parent.FullName;
            }

            return new GetSelProbe(null, null, tried.ToArray());
        }

        /// <summary>老签名（返回路径或 null），保留给既有调用方；新代码请用 <see cref="ResolveGetSelProbe"/>。</summary>
        public static string ResolveGetSelPath()
        {
            return ResolveGetSelProbe(null).Path;
        }

        // ------------------------------------------------------------ 渲染

        /// <summary>render_note 的 C# 版：替换顺序 / meta 组装 / 末尾补换行都与 py 版逐字一致。</summary>
        public static string RenderNote(string template, string content, string source, string title, string url)
        {
            DateTime now = DateTime.Now;

            string meta = string.Empty;
            if (!string.IsNullOrEmpty(source))
            {
                meta = "> 来自 " + source;
                if (!string.IsNullOrEmpty(title)) meta += " | " + title;
                meta += "\n";
                if (!string.IsNullOrEmpty(url)) meta += "> " + url + "\n";
            }

            string output = string.IsNullOrEmpty(template) ? DefaultTemplate : template;
            output = output
                .Replace("%datetime%", now.ToString("yyyy-MM-dd HH:mm:ss"))
                .Replace("%date%", now.ToString("yyyy-MM-dd"))
                .Replace("%time%", now.ToString("HH:mm:ss"))
                .Replace("%meta%", meta)
                .Replace("%source%", source ?? string.Empty)
                .Replace("%title%", title ?? string.Empty)
                .Replace("%url%", url ?? string.Empty)
                .Replace("%content%", content ?? string.Empty);

            if (!output.EndsWith("\n", StringComparison.Ordinal)) output += "\n";
            return output;
        }

        // ------------------------------------------------------------ 写入

        /// <summary>cardF3：解析实际落点 store + 相对该 store 根的路径。</summary>
        private void ResolveTarget(AppendTarget target, out IFileStore store, out string path)
        {
            if (target == null) throw new ArgumentNullException("target");

            if (target.IsWebDav)
            {
                if (_remote == null) throw new InvalidOperationException("WebDAV 后端未配置，无法追加");
                store = _remote;
                path = target.Path ?? string.Empty;
                return;
            }

            string raw = (target.Path ?? string.Empty).Trim();
            // cardF3：本地追加目标 = 绝对文件路径（不再经 local_root 拼接）
            if (LocalSavePaths.IsAbsoluteLocalPath(raw))
            {
                string full = Path.GetFullPath(raw);
                string dir = Path.GetDirectoryName(full);
                if (string.IsNullOrEmpty(dir)) dir = full;
                store = new FileStoreFactory().CreateLocal(dir);
                path = Path.GetFileName(full);
                return;
            }

            if (_local == null) throw new InvalidOperationException("本地后端不可用，无法追加");
            store = _local;
            path = raw;
        }

        public IFileStore StoreFor(AppendTarget target)
        {
            IFileStore store;
            string ignoredPath;
            ResolveTarget(target, out store, out ignoredPath);
            return store;
        }

        /// <summary>
        /// 追加一段已经渲染好的文本：
        ///   1) 先读目标文件（不存在就当空）；
        ///   2) 原文件**不以换行结尾**时在 payload 前补一个 \n（避免和上一段粘连）；
        ///   3) 走 IFileStore.AppendTextAsync（WebDAV 的实现是读全文再写回）。
        /// </summary>
        public async Task AppendAsync(AppendTarget target, string note)
        {
            if (string.IsNullOrEmpty(note)) return;

            IFileStore store;
            string path;
            ResolveTarget(target, out store, out path);
            if (path.Length == 0) throw new InvalidOperationException("追加目标没有 path");

            string parent = ParentOf(path);
            if (parent.Length > 0)
            {
                try { await store.MkDirAsync(parent).ConfigureAwait(false); }
                catch (Exception ex) { Log.Warn("追加：创建目录失败（继续尝试写入）：" + ex.Message); }
            }

            string existing = null;
            try
            {
                existing = await store.ReadTextAsync(path).ConfigureAwait(false);
            }
            catch (FileNotFoundException) { existing = null; }
            catch (DirectoryNotFoundException) { existing = null; }
            catch (Exception ex)
            {
                // WebDAV 的 404 可能是别的异常类型；读不到就按新建处理，真写不进去时下面会抛。
                Log.Warn("追加：读取目标失败（按空文件处理）：" + ex.Message);
                existing = null;
            }

            string payload = note;
            if (!string.IsNullOrEmpty(existing) && !existing.EndsWith("\n", StringComparison.Ordinal))
            {
                payload = "\n" + note;
            }

            await store.AppendTextAsync(path, payload).ConfigureAwait(false);
            Log.Info("追加：已写入 " + path + "（" + payload.Length + " 字符，目标类型 "
                     + (target.IsWebDav ? "webdav" : "local") + "）");
        }

        // ------------------------------------------------------------ 前台窗口信息

        private static string ParentOf(string path)
        {
            string normalized = (path ?? string.Empty).Replace('\\', '/');
            int cut = normalized.LastIndexOf('/');
            return cut > 0 ? normalized.Substring(0, cut) : string.Empty;
        }

        private static void ReadForegroundInfo(out string source, out string title)
        {
            source = string.Empty;
            title = string.Empty;

            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return;

                var buffer = new StringBuilder(512);
                if (GetWindowText(hwnd, buffer, buffer.Capacity) > 0) title = buffer.ToString();

                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return;

                using (var process = Process.GetProcessById((int)pid))
                {
                    try
                    {
                        source = Path.GetFileName(process.MainModule.FileName);
                    }
                    catch
                    {
                        source = process.ProcessName + ".exe";
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("摘录：读取前台窗口信息失败：" + ex.Message);
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    }
}
