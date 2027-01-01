using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 跨进程「打开文件」通道（卡I / D9-03）。
    ///
    /// 第二实例把命令行里的路径投给主实例，主实例再走 <see cref="Views.EditorWindow.OpenPath"/>。
    /// 两条腿：
    ///   · <b>Named Pipe（主）</b>：会话内名字 <c>QuickNote.Cs.Open</c>（pipe 名保持 Local 语义，
    ///     单实例 Mutex 的 Global 化不影响它 —— 见卡J D1-03）。
    ///     消息是一行 JSON：<c>{"v":1,"paths":["abs1","abs2"]}</c>；服务端回一行 <c>{"ok":true}</c>。
    ///     卡J D1-04 起兼容第二种消息 <c>{"v":1,"wake":true}</c>：只唤醒 + 置前主窗，不带路径。
    ///     老格式（只有 paths）必须继续可用，所以解析端按「有无 wake 键」分流，两种都回 ACK。
    ///   · <b>文件队列（兜底 + 兼容 py）</b>：<c>&lt;data&gt;\_open_queue.txt</c>，一行一个绝对路径。
    ///     消费端**先 Move 成 .consuming 再读**，读完才删；读失败把原文并回，绝不「读后立刻删」。
    ///
    /// ⚠ 方向说明：交接里写的是「服务端 In / 客户端 Out 之后读 ACK」，但 Out-only 流读不了 ACK，
    ///    所以两端都用 InOut 双工（协议本身没变）。详见 NOTES.txt。
    /// </summary>
    internal static class OpenChannel
    {
        /// <summary>pipe 名（会话内语义；不用 Global\，与 Local\ Mutex 对齐）。</summary>
        public const string PipeName = "QuickNote.Cs.Open";

        /// <summary>文件队列名（沿用 py 版：data/_open_queue.txt）。</summary>
        public const string QueueFileName = "_open_queue.txt";

        /// <summary>消费中的临时名（先改名再读，崩在中途也不丢消息）。</summary>
        public const string ConsumingFileName = "_open_queue.consuming";

        /// <summary>默认超时：连不上就回落文件队列。</summary>
        public const int DefaultTimeoutMs = 1500;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static int _serverCount;

        /// <summary>当前进程是否有 pipe 服务端在跑（selftest 断言 selftest 不监听）。</summary>
        public static bool IsServerListening
        {
            get { return Volatile.Read(ref _serverCount) > 0; }
        }

        internal static void AddServer() { Interlocked.Increment(ref _serverCount); }
        internal static void RemoveServer() { Interlocked.Decrement(ref _serverCount); }

        /// <summary>默认数据目录 = 配置所在目录（与 <see cref="QuickNoteConfig.DefaultConfigPath"/> 同源）。</summary>
        public static string DefaultDataDir()
        {
            try
            {
                string dir = Path.GetDirectoryName(QuickNoteConfig.DefaultConfigPath());
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
            catch { }
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
        }

        public static string QueuePath(string dataDir)
        {
            return Path.Combine(dataDir, QueueFileName);
        }

        public static string ConsumingPath(string dataDir)
        {
            return Path.Combine(dataDir, ConsumingFileName);
        }

        // ------------------------------------------------------------ JSON（只有这一种形状，手写即可）

        /// <summary>拼一行 <c>{"v":1,"paths":[...]}</c>（不带换行）。</summary>
        public static string BuildMessage(IList<string> paths)
        {
            var sb = new StringBuilder();
            sb.Append("{\"v\":1,\"paths\":[");
            if (paths != null)
            {
                for (int i = 0; i < paths.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    AppendJsonString(sb, paths[i] ?? string.Empty);
                }
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>卡J D1-04：唤醒消息 <c>{"v":1,"wake":true}</c>（不带换行）。</summary>
        public static string BuildWakeMessage()
        {
            return "{\"v\":1,\"wake\":true}";
        }

        private static void AppendJsonString(StringBuilder sb, string text)
        {            sb.Append('"');
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>解析 <c>{"v":1,"paths":[...]}</c>；形状不对返回 null（不抛）。</summary>
        public static string[] ParseMessage(string json)
        {
            string[] paths;
            bool wake;
            if (!TryParseMessage(json, out paths, out wake)) return null;
            return paths;
        }

        /// <summary>
        /// 卡J D1-04：一条消息要么带 paths，要么是 <c>"wake":true</c>，两种都算合法。
        /// 返回 false = 形状不认识（服务端只断开、不回调、不回 ACK）。
        /// 老格式 <c>{"v":1,"paths":[...]}</c> 行为不变（wake 为 false）。
        /// </summary>
        public static bool TryParseMessage(string json, out string[] paths, out bool wake)
        {
            paths = null;
            wake = false;
            if (string.IsNullOrEmpty(json)) return false;

            // wake 只认布尔真值：`"wake":true`（服务端不解析更宽松的写法，避免误判路径文本）
            if (json.IndexOf("\"wake\"", StringComparison.Ordinal) >= 0
                && json.IndexOf("\"wake\":true", StringComparison.Ordinal) >= 0
                && json.IndexOf("\"paths\"", StringComparison.Ordinal) < 0)
            {
                wake = true;
                return true;
            }

            paths = ParsePathArray(json);
            return paths != null;
        }

        private static string[] ParsePathArray(string json)
        {
            int key = json.IndexOf("\"paths\"", StringComparison.Ordinal);
            if (key < 0) return null;

            int i = json.IndexOf('[', key);
            if (i < 0) return null;
            i++;

            var list = new List<string>();
            while (i < json.Length)
            {
                char c = json[i];
                if (c == ']') break;

                if (c == '"')
                {
                    i++;
                    var sb = new StringBuilder();
                    bool closed = false;
                    while (i < json.Length)
                    {
                        char ch = json[i++];
                        if (ch == '"') { closed = true; break; }
                        if (ch != '\\') { sb.Append(ch); continue; }

                        if (i >= json.Length) return null;
                        char esc = json[i++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (i + 4 > json.Length) return null;
                                int code;
                                if (!int.TryParse(json.Substring(i, 4),
                                        System.Globalization.NumberStyles.HexNumber,
                                        System.Globalization.CultureInfo.InvariantCulture, out code))
                                {
                                    return null;
                                }
                                sb.Append((char)code);
                                i += 4;
                                break;
                            default: return null;
                        }
                    }
                    if (!closed) return null;
                    list.Add(sb.ToString());
                    continue;
                }

                i++;
            }

            return list.ToArray();
        }

        // ------------------------------------------------------------ 客户端（第二实例）

        /// <summary>
        /// 连 pipe 投一条消息，等 ACK；失败（连不上 / 超时 / ACK 不是 ok）返回 false。
        /// </summary>
        public static bool TrySendPipe(string[] paths, int timeoutMs, out string ack, string pipeName = null)
        {
            ack = null;
            if (paths == null || paths.Length == 0) return false;
            return SendRaw(BuildMessage(paths), timeoutMs, out ack, pipeName);
        }

        /// <summary>
        /// 卡J D1-04：投一条**唤醒**消息（<c>{"v":1,"wake":true}</c>），等 ACK。
        /// 主实例收到后唤醒 + 置前已有窗口；拿不到 ACK 时调用方回落到 MessageBox。
        /// </summary>
        public static bool TrySendWake(int timeoutMs, out string ack, string pipeName = null)
        {
            return SendRaw(BuildWakeMessage(), timeoutMs, out ack, pipeName);
        }

        private static bool SendRaw(string message, int timeoutMs, out string ack, string pipeName)
        {
            ack = null;
            string name = string.IsNullOrEmpty(pipeName) ? PipeName : pipeName;
            int ms = timeoutMs > 0 ? timeoutMs : DefaultTimeoutMs;

            try
            {
                using (var client = new NamedPipeClientStream(
                    ".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    client.Connect(ms);

                    byte[] payload = Utf8NoBom.GetBytes(message + "\n");
                    client.Write(payload, 0, payload.Length);
                    client.Flush();

                    ack = ReadLine(client, ms);
                }

                bool ok = ack != null && ack.IndexOf("\"ok\":true", StringComparison.Ordinal) >= 0;
                if (!ok) Log.Warn("OpenChannel：pipe 无有效 ACK（name=" + name + " ack=" + (ack ?? "<null>") + "）");
                return ok;
            }
            catch (TimeoutException)
            {
                Log.Info("OpenChannel：pipe 连接超时（" + ms + "ms，name=" + name + "）");
                return false;
            }
            catch (Exception ex)
            {
                Log.Info("OpenChannel：pipe 发送失败（name=" + name + "）：" + ex.Message);
                return false;
            }
        }

        private static string ReadLine(Stream stream, int timeoutMs)
        {
            // 卡K1 §2 根因：这里原来 `sb.Append((char)buffer[i])` 是**按 Latin-1 逐字节转字符**，
            // 而客户端写的是 UTF-8 字节 ⇒ 中文路径到服务端变成 "ç¬¬äºä»½"，
            // File.Exists 判 false，OpenPath 静默走 not-exist 分支（用户看到的就是「双击没反应」）。
            // 必须按字节攒够一行再整体 UTF-8 解码（多字节字符可能跨两次 Read）。
            var bytes = new List<byte>(256);
            var buffer = new byte[256];
            var watch = Stopwatch.StartNew();

            while (true)
            {
                int remain = timeoutMs - (int)watch.ElapsedMilliseconds;
                if (remain <= 0) return null;

                Task<int> read = stream.ReadAsync(buffer, 0, buffer.Length);
                if (!read.Wait(remain))
                {
                    ObserveAbandoned(read);   // 超时后流会被 Dispose，读任务会以异常收场：顺手观察掉
                    return null;
                }

                int n = read.Result;
                if (n <= 0) return bytes.Count > 0 ? Encoding.UTF8.GetString(bytes.ToArray()) : null;

                for (int i = 0; i < n; i++)
                {
                    if (buffer[i] == (byte)'\n') return Encoding.UTF8.GetString(bytes.ToArray());
                    bytes.Add(buffer[i]);
                }
                if (bytes.Count > 64 * 1024) return null;
            }
        }

        /// <summary>不等结果的读任务：挂个 OnlyOnFaulted 续体，避免 TaskScheduler 记「未观察异常」。</summary>
        internal static void ObserveAbandoned(Task task)
        {
            if (task == null) return;
            task.ContinueWith(
                delegate (Task t) { Exception ignored = t.Exception; },
                TaskContinuationOptions.OnlyOnFaulted);
        }

        /// <summary>把路径追加到文件队列（UTF-8 无 BOM，一行一个，<c>\n</c> 结尾）。</summary>
        public static bool AppendQueue(string dataDir, string[] paths, out string error)
        {
            error = null;
            if (paths == null || paths.Length == 0)
            {
                error = "没有待写入的路径";
                return false;
            }

            try
            {
                Directory.CreateDirectory(dataDir);
                var sb = new StringBuilder();
                for (int i = 0; i < paths.Length; i++)
                {
                    string p = paths[i];
                    if (string.IsNullOrWhiteSpace(p)) continue;
                    sb.Append(p).Append('\n');
                }
                if (sb.Length == 0)
                {
                    error = "路径全部为空";
                    return false;
                }

                File.AppendAllText(QueuePath(dataDir), sb.ToString(), Utf8NoBom);
                Log.Info("OpenChannel：已写入文件队列 " + QueuePath(dataDir)
                         + "（" + paths.Length + " 条）");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Warn("OpenChannel：写文件队列失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 先 pipe，连不上再落文件队列。成功时 <paramref name="mode"/> = pipe / file。
        /// </summary>
        public static bool Deliver(string[] paths, string dataDir, int timeoutMs, out string mode, out string error)
        {
            mode = "none";
            error = null;
            if (paths == null || paths.Length == 0)
            {
                error = "没有待投递路径";
                return false;
            }

            string ack;
            if (TrySendPipe(paths, timeoutMs, out ack))
            {
                mode = "pipe";
                Log.Info("OpenChannel：已投递到主实例（pipe，ack=" + ack + "）");
                return true;
            }

            mode = "file";
            if (AppendQueue(dataDir, paths, out error)) return true;
            return false;
        }

        // ------------------------------------------------------------ 服务端（主实例）

        /// <summary>
        /// 取出文件队列的一批路径：**先 Move 成 .consuming 再读**，读完删 .consuming；
        /// 读失败把内容并回 _open_queue.txt。没有队列时返回 null。
        /// 上次残留的 .consuming（进程崩在中间）会先并回再处理，避免丢。
        /// </summary>
        public static string[] ConsumeQueue(string dataDir, out string error)
        {
            error = null;
            string queue = QueuePath(dataDir);
            string consuming = ConsumingPath(dataDir);

            try
            {
                if (!File.Exists(queue) && !File.Exists(consuming)) return null;

                // 上次崩在「已改名、未读完」：先把 .consuming 原样并回，宁可重复投递也不丢。
                if (File.Exists(consuming))
                {
                    string leftover = File.ReadAllText(consuming, Encoding.UTF8);
                    if (!string.IsNullOrEmpty(leftover))
                    {
                        File.AppendAllText(queue, leftover, Utf8NoBom);
                    }
                    File.Delete(consuming);
                    Log.Warn("OpenChannel：发现上次残留的 " + ConsumingFileName + "，已并回队列");
                }

                if (!File.Exists(queue)) return null;

                if (File.Exists(consuming)) File.Delete(consuming);
                File.Move(queue, consuming);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Warn("OpenChannel：文件队列改名失败：" + ex.Message);
                return null;
            }

            string raw;
            try
            {
                raw = File.ReadAllText(consuming, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Warn("OpenChannel：读 " + ConsumingFileName + " 失败，并回队列：" + ex.Message);
                try
                {
                    if (File.Exists(consuming))
                    {
                        string lost = File.ReadAllText(consuming, Encoding.UTF8);
                        if (!string.IsNullOrEmpty(lost)) File.AppendAllText(queue, lost, Utf8NoBom);
                        File.Delete(consuming);
                    }
                }
                catch (Exception ex2)
                {
                    Log.Error("OpenChannel：并回失败（消息可能滞留 .consuming）：" + ex2.Message);
                }
                return null;
            }

            var list = new List<string>();
            string[] lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length > 0) list.Add(line);
            }

            try { File.Delete(consuming); }
            catch (Exception ex)
            {
                // 删不掉不是致命错误：下次启动会把它并回，最多重复投递一次
                Log.Warn("OpenChannel：删除 " + ConsumingFileName + " 失败：" + ex.Message);
            }

            return list.Count == 0 ? null : list.ToArray();
        }
    }

    /// <summary>
    /// pipe 服务端：异步循环等连接 → 读一行 JSON → 回调投递 → 回 ACK。
    /// ⚠ 绝不能在 UI 线程上同步 WaitForConnection（会把主窗卡死）。
    /// </summary>
    internal sealed class OpenPipeServer : IDisposable
    {
        private readonly string _name;
        private readonly Action<string[]> _onPaths;
        private readonly Action _onWake;
        private readonly object _gate = new object();

        private NamedPipeServerStream _current;
        private Task _loop;
        private volatile bool _stopping;
        private bool _disposed;

        public OpenPipeServer(string name, Action<string[]> onPaths)
            : this(name, onPaths, null)
        {
        }

        /// <summary>卡J D1-04：多一条唤醒回调（wake-only 消息）；两种消息都回 ACK。</summary>
        public OpenPipeServer(string name, Action<string[]> onPaths, Action onWake)
        {
            _name = name;
            _onPaths = onPaths;
            _onWake = onWake;
        }

        public string Name { get { return _name; } }

        public void Start()
        {
            if (_loop != null) return;
            OpenChannel.AddServer();
            _loop = Task.Run(new Func<Task>(LoopAsync));
        }

        private async Task LoopAsync()
        {
            Log.Info("OpenChannel：pipe 服务端启动 name=" + _name);
            try
            {
                while (!_stopping)
                {
                    NamedPipeServerStream server = null;
                    try
                    {
                        // 一个实例长期复用：收完一条 Disconnect 再等下一个。
                        server = CreateServer(_name);

                        lock (_gate) { _current = server; }

                        while (!_stopping)
                        {
                            await server.WaitForConnectionAsync().ConfigureAwait(false);
                            if (_stopping) break;

                            try
                            {
                                string line = await ReadLineAsync(server, 3000).ConfigureAwait(false);

                                string[] paths;
                                bool wake;
                                if (!OpenChannel.TryParseMessage(line, out paths, out wake)) continue;

                                if (wake)
                                {
                                    // 卡J D1-04：唤醒消息 —— 回调里只做「唤醒 + 置前」，同样回 ACK
                                    try
                                    {
                                        if (_onWake != null) _onWake();
                                        else Log.Info("OpenChannel：收到唤醒消息，但本端没装唤醒回调（忽略）");
                                    }
                                    catch (Exception ex) { Log.Error("OpenChannel：唤醒回调失败：" + ex); }
                                }

                                if (paths != null && paths.Length > 0)
                                {
                                    try { _onPaths(paths); }
                                    catch (Exception ex) { Log.Error("OpenChannel：投递回调失败：" + ex); }
                                }

                                byte[] ack = Encoding.UTF8.GetBytes("{\"ok\":true}\n");
                                await server.WriteAsync(ack, 0, ack.Length).ConfigureAwait(false);
                                await server.FlushAsync().ConfigureAwait(false);

                                // 不无限等客户端把 ACK 读走：最多 500ms，然后断开
                                NamedPipeServerStream drainTarget = server;
                                Task drain = Task.Run(new Action(delegate
                                {
                                    try { drainTarget.WaitForPipeDrain(); } catch { }
                                }));
                                await Task.WhenAny(drain, Task.Delay(500)).ConfigureAwait(false);
                            }
                            finally
                            {
                                try { server.Disconnect(); } catch { }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (_stopping) break;
                        Log.Warn("OpenChannel：pipe 服务端异常，1 秒后重建：" + ex.Message);
                    }
                    finally
                    {
                        lock (_gate) { _current = null; }
                        if (server != null)
                        {
                            try { server.Dispose(); } catch { }
                        }
                    }

                    if (!_stopping)
                    {
                        try { await Task.Delay(1000).ConfigureAwait(false); }
                        catch { }
                    }
                }
            }
            finally
            {
                OpenChannel.RemoveServer();
                Log.Info("OpenChannel：pipe 服务端已停止 name=" + _name);
            }
        }

        /// <summary>
        /// 建一条**当前用户独占**的 pipe（等价于 .NET Core 的 <c>PipeOptions.CurrentUserOnly</c>）。
        ///
        /// net48 的 <c>PipeOptions</c> 里没有 CurrentUserOnly（实测 4.8.3761 的引用程序集里没有），
        /// 而托管句柄又拿不到 WRITE_DAC（<c>SetAccessControl</c> 必抛「未经授权的操作」），
        /// 所以只能用原生 <c>CreateNamedPipeW</c> + SDDL 一次建好：
        ///   <c>D:P(A;;GA;;;&lt;当前用户 SID&gt;)</c> —— DACL 受保护、只留当前用户一条 ACE。
        /// 这套失败时退回托管构造（默认 DACL = 创建者 + SYSTEM + Administrators），并记 Warn。
        /// </summary>
        private static NamedPipeServerStream CreateServer(string name)
        {
            IntPtr descriptor = IntPtr.Zero;
            IntPtr attributesPtr = IntPtr.Zero;
            SafePipeHandle handle = null;

            try
            {
                System.Security.Principal.SecurityIdentifier sid =
                    System.Security.Principal.WindowsIdentity.GetCurrent().User;
                if (sid == null) throw new InvalidOperationException("拿不到当前用户 SID");

                string sddl = "D:P(A;;GA;;;" + sid.Value + ")";
                if (!NativeMethods.ConvertStringSecurityDescriptorToSecurityDescriptorW(
                        sddl, NativeMethods.SddlRevision1, out descriptor, IntPtr.Zero))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                var attrs = new NativeMethods.SecurityAttributes();
                attrs.Length = Marshal.SizeOf(typeof(NativeMethods.SecurityAttributes));
                attrs.SecurityDescriptor = descriptor;
                attrs.InheritHandle = false;

                attributesPtr = Marshal.AllocHGlobal(attrs.Length);
                Marshal.StructureToPtr(attrs, attributesPtr, false);

                IntPtr raw = NativeMethods.CreateNamedPipeW(
                    @"\\.\pipe\" + name,
                    NativeMethods.PipeAccessDuplex | NativeMethods.FileFlagOverlapped,
                    NativeMethods.PipeTypeByte | NativeMethods.PipeReadModeByte | NativeMethods.PipeWait,
                    1, 4096, 4096, 0, attributesPtr);

                if (raw == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());

                handle = new SafePipeHandle(raw, true);
                var server = new NamedPipeServerStream(PipeDirection.InOut, true, false, handle);
                handle = null;   // 所有权交给 server

                // 回读一次 DACL 只为留证据（失败不影响收发）
                try
                {
                    System.IO.Pipes.PipeSecurity acl = server.GetAccessControl();
                    System.Security.AccessControl.AuthorizationRuleCollection rules =
                        acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));
                    Log.Info("OpenChannel：pipe DACL 规则数=" + rules.Count + "（期望 1，仅当前用户）");
                }
                catch (Exception aclEx)
                {
                    Log.Info("OpenChannel：pipe DACL 回读失败（不影响收发）：" + aclEx.Message);
                }

                Log.Info("OpenChannel：pipe 已按「当前用户独占」创建（SDDL DACL）");
                return server;
            }
            catch (Exception ex)
            {
                Log.Warn("OpenChannel：当前用户独占 pipe 创建失败，退回默认 DACL：" + ex.Message);
                if (handle != null)
                {
                    try { handle.Dispose(); } catch { }
                }
                return new NamedPipeServerStream(
                    name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            }
            finally
            {
                if (descriptor != IntPtr.Zero) NativeMethods.LocalFree(descriptor);
                if (attributesPtr != IntPtr.Zero) Marshal.FreeHGlobal(attributesPtr);
            }
        }

        /// <summary>CreateNamedPipeW + SDDL 需要用到的原生声明（只在本文件内用）。</summary>
        private static class NativeMethods
        {
            public const int SddlRevision1 = 1;
            public const uint PipeAccessDuplex = 0x00000003;
            public const uint FileFlagOverlapped = 0x40000000;
            public const uint PipeTypeByte = 0x00000000;
            public const uint PipeReadModeByte = 0x00000000;
            public const uint PipeWait = 0x00000000;

            [StructLayout(LayoutKind.Sequential)]
            public struct SecurityAttributes
            {
                public int Length;
                public IntPtr SecurityDescriptor;
                [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr CreateNamedPipeW(
                string name, uint openMode, uint pipeMode, uint maxInstances,
                uint outBufferSize, uint inBufferSize, uint defaultTimeout,
                IntPtr securityAttributes);

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
                string stringSecurityDescriptor, int stringSDRevision,
                out IntPtr securityDescriptor, IntPtr securityDescriptorSize);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern IntPtr LocalFree(IntPtr handle);
        }

        private static async Task<string> ReadLineAsync(Stream stream, int timeoutMs)
        {
            // 与客户端 ReadLine 同一条纪律：按字节攒行、整体 UTF-8 解码。
            // 逐字节 (char) 转换会把中文路径拆成 Latin-1 乱码（卡K1 §2 的真根因）。
            var bytes = new List<byte>(1024);
            var buffer = new byte[1024];
            Task deadline = Task.Delay(timeoutMs);

            while (true)
            {
                Task<int> read = stream.ReadAsync(buffer, 0, buffer.Length);
                if (await Task.WhenAny(read, deadline).ConfigureAwait(false) != read)
                {
                    OpenChannel.ObserveAbandoned(read);
                    return null;
                }

                int n = await read.ConfigureAwait(false);
                if (n <= 0) return bytes.Count > 0 ? Encoding.UTF8.GetString(bytes.ToArray()) : null;

                for (int i = 0; i < n; i++)
                {
                    if (buffer[i] == (byte)'\n') return Encoding.UTF8.GetString(bytes.ToArray());
                    bytes.Add(buffer[i]);
                }
                if (bytes.Count > 64 * 1024) return null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stopping = true;

            NamedPipeServerStream current;
            lock (_gate) { current = _current; }
            if (current != null)
            {
                // 打断挂起的 WaitForConnectionAsync
                try { current.Dispose(); } catch { }
            }

            Task loop = _loop;
            if (loop != null)
            {
                try { loop.Wait(2000); } catch { }
            }
        }
    }
}
