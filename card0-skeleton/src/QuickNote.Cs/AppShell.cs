using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using QuickNote.Cs.Services;
using QuickNote.Cs.Views;
using WpfApplication = System.Windows.Application;
using WpfMessageBox = System.Windows.MessageBox;

namespace QuickNote.Cs
{
    /// <summary>
    /// 常驻壳：托盘 + 热键 + Web 宿主三个服务的装配与生命周期。
    /// 热键接线进展：
    ///   · ctrl+alt+q = 快捷追加摘录（批F2）
    ///   · ctrl+alt+c = 日历面板（批F2 从 ctrl+alt+q 让位后改绑）
    ///   · ctrl+alt+f1 = 唤醒、ctrl+shift+t = 打开悬浮速记窗（卡H；置顶改到「视图」菜单）
    ///   · ctrl+p = 预览当前标签（批G2 从「暂停」抢回；暂停只留托盘菜单项）
    ///   · ctrl+shift+f = 文件搜索（卡K1；缺键回落默认，可在设置→热键改）
    ///
    /// 启动分工（块1 定案）：默认**只出托盘**，不自动弹任何窗口；
    /// 托盘「显示主窗口」负责打开/激活 <see cref="EditorWindow"/>，
    /// 日历面板（PanelWindow）由 Ctrl+Alt+C 热键调出。
    /// </summary>
    internal sealed class AppShell : IDisposable
    {
        /// <summary>
        /// 单实例 Mutex 的基名。卡J D1-03：**优先 <c>Global\</c>**（同一台机器的所有登录会话共用
        /// 一个实例，py 版就是这个语义），没权限（<see cref="UnauthorizedAccessException"/>）或
        /// 资源类错误（<see cref="IOException"/>）时回落 <c>Local\</c>（只在本会话内互斥）。
        /// 回落时日志会写清实际用了哪个域，<see cref="LastMutexScope"/> 留作自检断言。
        /// </summary>
        internal const string MutexBaseName = "QuickNote_Cs_SingleInstance";
        internal const string GlobalMutexName = @"Global\" + MutexBaseName;
        internal const string LocalMutexName = @"Local\" + MutexBaseName;

        /// <summary>最近一次建 Mutex 实际用的域："Global" / "Local"（自检断言用）。</summary>
        internal static string LastMutexScope { get; private set; }

        // 热键字符串是契约（批F2 handoff §3/§8），集中成常量，selftest 与注册共用同一份。
        internal const string ExtractHotkey = "ctrl+alt+q";
        internal const string PanelHotkey = "ctrl+alt+c";
        internal const string WakeHotkey = "ctrl+alt+f1";
        /// <summary>批G2：ctrl+p 归预览。暂停不再占全局热键（py 版也无暂停热键），只留托盘菜单项。</summary>
        internal const string PreviewHotkey = "ctrl+p";
        internal const string FloatHotkey = "ctrl+shift+t";

        /// <summary>
        /// 卡K1 §1：文件搜索（Everything 弹窗）热键。此前只在 EditorWindow 的 InputBindings 里
        /// 挂了 Ctrl+Shift+F，会被 AvalonEdit 吞掉（用户实测按不了），也没有进配置/设置页。
        /// 现在与其余五个同族：可配置、可重注册、缺键回落此默认。
        /// </summary>
        internal const string SearchHotkey = "ctrl+shift+f";

        private Mutex _mutex;
        private bool _ownsMutex;
        private TrayService _tray;
        private HotkeyService _hotkeys;
        private WebHostService _web;
        private EditorWindow _editor;
        private QuickNoteConfig _config;
        private AppendService _append;
        private OpenPipeServer _openPipe;
        private System.Windows.Threading.DispatcherTimer _openQueueTimer;
        private readonly StartupOptions _opts;
        private bool _disposed;

        /// <summary>
        /// 卡L D17-09：进程内**当前生效**的热键服务。设置窗打开期间要暂停全局热键
        /// （录热键时摘录小窗仍可能盖上来），EditorWindow 拿不到 AppShell 实例，
        /// 通过这个静态出口取；未启动壳时为 null，调用方必须容忍。
        /// </summary>
        internal static HotkeyService CurrentHotkeys { get; private set; }

        public AppShell(StartupOptions opts)
        {
            _opts = opts ?? new StartupOptions();
        }

        public void Start()
        {
            try
            {
                bool createdNew = true;
                string scope;
                _mutex = CreateInstanceMutex(out createdNew, out scope);

                if (_mutex != null && !createdNew)
                {
                    // 卡I：第二实例静默退出 —— 绝不弹「已在运行」对话框（pipe 不通才回落提示框，
                    // 见 DeliverToRunningInstance）。
                    // 正常情况下 Program 已在建 WPF 前拦掉；这里只兜「两个实例同时启动」的竞态。
                    // ⚠ 路径只认 Program 解析好的那一份：Environment.GetCommandLineArgs()[0]
                    //   是 exe 自身路径，重新 Parse 会把它当成待打开文件。
                    DeliverToRunningInstance(_opts.Paths);
                    WpfApplication.Current.Shutdown();
                    return;
                }
                // 连 Mutex 都建不出来（极端环境）：宁可多开一个，也不把用户挡在门外
                _ownsMutex = _mutex != null;
                if (_mutex == null) Log.Error("壳：单实例 Mutex 不可用，本次不做单实例保护");

                // 卡I：pipe 服务端 + 文件队列轮询尽量早起（窗口还没建也能收，见 DeliverOpenPaths）
                StartOpenChannel();

                _tray = new TrayService();
                _tray.ShowMainRequested += ShowEditorWindow;
                // 卡J D2-04：托盘「设置…」与主窗菜单「设置…」走**同一个**入口
                // （EditorWindow.OpenSettings），并先唤醒 + 置前主窗，避免设置窗弹在后台。
                _tray.SettingsRequested += delegate { OpenSettingsFromTray(); };
                _tray.ExitRequested += delegate
                {
                    // 卡J D4-04：与主窗菜单「退出」同一条收尾链 —— 落盘草稿 / FlushExitState /
                    // 撤托盘（AppShell.Dispose）/ Application.Shutdown，不再各写一套。
                    EditorWindow editor = _editor;
                    if (editor != null)
                    {
                        editor.RequestApplicationExit();
                        return;
                    }
                    WpfApplication.Current.Shutdown();
                };

                _hotkeys = new HotkeyService();
                CurrentHotkeys = _hotkeys;
                _hotkeys.RegisterFailed += delegate (string spec, string reason)
                {
                    _tray.ShowInfo("热键注册失败", spec + "：" + reason);
                };

                _web = new WebHostService();

                // 追加摘录（域 15）：壳自己读一份配置，摘录热键不依赖 EditorWindow 是否已建。
                _config = QuickNoteConfig.Load();
                _append = new AppendService(_config.LocalStore, _config.RemoteStore, _config.Template);
                // 卡P：日历面板后端（journal_dir 空 ⇒ 面板行为与改造前完全一致）
                // 卡N：接上本机日历库（calendar_backend=local 时 ICS 落 local_root/calendar_dir 或 WebDAV）
                PanelApiBridge.InstallLocalCalendarFactory();
                // 2026-11-28：这里必须传「取值函数」而不是 _config 实例 ——
            // EditorWindow 自己还有一份 QuickNoteConfig（设置窗改那份并写盘），
            // 传实例会让面板永远读启动快照：CalDAV 明明配好了却回落到 webdav.*。
            _web.Bridge = new PanelApiBridge(
                (Func<QuickNoteConfig>)(() => _editor != null && _editor.Config != null ? _editor.Config : _config));
            // 2026-11-28：面板里点事件 → 打开对应 md（路径由 bridge 用 uid / journal_dir 推出）
            _web.Bridge.OpenMdRequested = delegate(string path)
            {
                try
                {
                    if (_editor == null) { Log.Warn("面板跳 md：主窗还没建，忽略 " + path); return; }
                    _editor.OpenPath(path);
                }
                catch (Exception ex) { Log.Error("面板跳 md：打开异常 " + path + "：" + ex); }
            };

                RegisterHotkeys();

                // 批G：--autostart（启动文件夹快捷方式带进来）只出托盘，不弹主窗、不抢焦点。
                // 卡I：启动参数统一由 Program 解析后传进来，不再二次解析 argv（argv[0] 是 exe 路径，
                //      会被当成待打开路径）。
                bool autostart = _opts.Autostart;
                string[] startupPaths = _opts.Paths;
                if (ShouldShowEditorOnStartup(autostart))
                {
                    // 与 py 版一致：启动即显示主窗口；点 × 只隐藏到托盘（OnClosing 里 Cancel + Hide）
                    Log.Info("进入常驻模式（启动即显示主窗口，点 × 只隐藏）");
                    ShowEditorWindow();
                }
                else
                {
                    // 开机自启：托盘图标在，热键已注册，主窗按需由托盘/热键唤起
                    Log.Info("进入常驻模式（autostart：只出托盘）");
                }

                // 卡I：本进程是主实例且命令行带了文件 ⇒ 直接打开（第二实例已被上面拦掉）
                if (startupPaths.Length > 0)
                {
                    Log.Info("启动参数：主实例直接打开 " + startupPaths.Length + " 条路径");
                    DeliverOpenPaths(startupPaths);
                }

                _tray.ShowInfo("QuickNote 已启动",
                    "点 × 只隐藏到托盘；Ctrl+P 预览；Ctrl+Shift+F 搜索文件；Ctrl+Alt+Q 摘录；Ctrl+Alt+C 日历面板；Ctrl+Alt+F1 唤醒；Ctrl+Shift+T 悬浮速记。");
            }
            catch (Exception ex)
            {
                Log.Error("壳启动失败: " + ex);
                WpfMessageBox.Show("QuickNote 启动失败，详见日志：\n" + Log.FilePath,
                    "QuickNote", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                WpfApplication.Current.Shutdown();
            }
        }

        /// <summary>
        /// 启动时是否显示主窗口：<c>--autostart</c> 只出托盘（开机不抢焦点）。
        /// selftest 直接调这个函数断言，生产路径也用它，避免自检和真机走两套判断。
        /// </summary>
        internal static bool ShouldShowEditorOnStartup(bool autostart)
        {
            return !autostart;
        }

        // ---------------------------------------------------------------- 卡J：单实例 / 唤醒 / 设置入口

        /// <summary>
        /// 建（并尝试持有）单实例 Mutex：**先 Global\，失败回落 Local\**（卡J D1-03）。
        /// 两个入口——<see cref="Start"/> 与 <see cref="DeliverToExistingInstance"/>——都用这一个函数，
        /// 保证「主实例持有哪个域」和「第二实例探测哪个域」永远一致（同用户同会话判定结果相同）。
        /// 返回 null 表示两个域都建不出来（调用方按「不做单实例保护」继续启动）。
        /// </summary>
        private static Mutex CreateInstanceMutex(out bool createdNew, out string scope)
        {
            createdNew = false;
            scope = "Local";   // 先按回落值记，成功建成 Global 时再改写

            try
            {
                var mutex = new Mutex(true, GlobalMutexName, out createdNew);
                scope = "Global";
                LastMutexScope = scope;
                Log.Info("单实例：mutex 域=Global name=" + GlobalMutexName + " createdNew=" + createdNew);
                return mutex;
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Warn("单实例：Global\\ 不可用（" + ex.GetType().Name + "），回落 Local\\：" + ex.Message);
            }
            catch (IOException ex)
            {
                Log.Warn("单实例：Global\\ 建不出来（" + ex.GetType().Name + "），回落 Local\\：" + ex.Message);
            }

            try
            {
                var mutex = new Mutex(true, LocalMutexName, out createdNew);
                LastMutexScope = scope;
                Log.Info("单实例：mutex 域=Local name=" + LocalMutexName + " createdNew=" + createdNew);
                return mutex;
            }
            catch (Exception ex)
            {
                Log.Error("单实例：Local\\ 也建不出来（放弃单实例保护）：" + ex);
                return null;
            }
        }

        /// <summary>
        /// 自检用：真建一次 Mutex（与生产同一条解析链），立刻释放/释放句柄，返回实际用的域。
        /// 断言 <c>single-instance-scope ok=true scope=Global|Local</c> 读的就是这个值。
        /// </summary>
        internal static string ResolveSingleInstanceScopeForTest()
        {
            bool createdNew;
            string scope;
            Mutex mutex = CreateInstanceMutex(out createdNew, out scope);
            if (mutex != null)
            {
                try { if (createdNew) mutex.ReleaseMutex(); } catch { }
                mutex.Dispose();
            }
            return scope;
        }

        /// <summary>
        /// Program 在建 Application 之前调用：主实例已在跑 ⇒ 投递（有路径）或唤醒（无路径）+ 返回 true
        /// （调用方直接退出）。**探测失败时返回 false**，让调用方照常启动（宁可多开一个，也不能把用户挡在门外）。
        /// </summary>
        internal static bool DeliverToExistingInstance(string[] paths)
        {
            bool createdNew;
            string scope;
            Mutex probe = null;
            try
            {
                probe = CreateInstanceMutex(out createdNew, out scope);
                if (probe == null) return false;

                if (createdNew)
                {
                    // 没有主实例：立刻放开，交给 AppShell.Start 正式持有
                    try { probe.ReleaseMutex(); } catch { }
                    return false;
                }

                DeliverToRunningInstance(paths);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("第二实例：单实例探测失败（按无主实例继续启动）：" + ex.Message);
                return false;
            }
            finally
            {
                if (probe != null) { try { probe.Dispose(); } catch { } }
            }
        }

        /// <summary>
        /// 第二实例的投递动作（卡I + 卡J D1-04）：
        ///   · 带路径 ⇒ pipe 投路径（连不上回落文件队列），全程不弹窗；
        ///   · 不带路径 ⇒ 发 <c>{"v":1,"wake":true}</c> 让主实例「唤醒 + 置前」，拿到 ACK 就静默退出；
        ///   · **pipe 不通**（主实例在跑但通道没起）才回落到老行为：MessageBox「已在运行」。
        /// </summary>
        private static void DeliverToRunningInstance(string[] paths)
        {
            if (paths != null && paths.Length > 0)
            {
                string mode, error;
                bool ok = OpenChannel.Deliver(paths, OpenChannel.DefaultDataDir(),
                    OpenChannel.DefaultTimeoutMs, out mode, out error);

                string line = "第二实例：投递 " + paths.Length + " 条路径 mode=" + mode + " ok=" + ok;
                if (!string.IsNullOrEmpty(error)) line += " err=" + error;
                if (ok) Log.Info(line); else Log.Error(line);
                return;
            }

            string ack;
            bool woke = OpenChannel.TrySendWake(OpenChannel.DefaultTimeoutMs, out ack);
            if (woke)
            {
                Log.Info("第二实例：已唤醒主实例（wake ack=" + ack + "），静默退出");
                return;
            }

            // 兜底：主实例明明在跑却唤不醒，只能告诉用户，别让双击 exe 静默失败
            Log.Warn("第二实例：pipe 唤醒失败，回落提示框");
            try
            {
                WpfMessageBox.Show("QuickNote 已在运行（托盘图标）。\n唤醒通道不可用，请从托盘「显示主窗口」打开。",
                    "QuickNote", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Log.Warn("第二实例：提示框也弹不出来：" + ex.Message);
            }
        }

        /// <summary>
        /// 卡J D2-04：托盘「设置…」的唯一实现 —— 先唤醒/置前主窗，再打开设置窗。
        /// 打开动作复用 <see cref="EditorWindow.OpenSettings"/>（主窗菜单「设置…」用的也是它）。
        /// </summary>
        private void OpenSettingsFromTray()
        {
            EditorWindow editor = EnsureEditor();
            string error;
            bool ok = InvokeSettingsEntry(
                delegate { if (editor != null) editor.BringToFront(); },
                delegate { if (editor != null) editor.OpenSettings(); },
                out error);
            if (!ok) Log.Warn("壳：托盘「设置」失败：" + error);
        }

        /// <summary>
        /// 卡J D2-04：托盘与主窗菜单共用的「打开设置」入口（两步：唤醒 → 打开）。
        /// 两个委托都可注入，自检用计数桩替换，不真开模态窗、不抢焦点。
        /// </summary>
        internal static bool InvokeSettingsEntry(Action bringToFront, Action openSettings, out string error)
        {
            error = null;

            try
            {
                if (bringToFront != null) bringToFront();
            }
            catch (Exception ex)
            {
                error = "唤醒主窗失败：" + ex.Message;
                Log.Warn("设置入口：" + error);
                return false;
            }

            // 先记日志再开窗：OpenSettings 是模态 ShowDialog，返回要等用户关窗，
            // 后置日志在「窗开着」的时候是看不到的（真机取证要能立刻读到这条）。
            Log.Info("设置入口：唤醒主窗并打开设置窗");
            try
            {
                if (openSettings != null) openSettings();
            }
            catch (Exception ex)
            {
                error = "打开设置窗失败：" + ex.Message;
                Log.Warn("设置入口：" + error);
                return false;
            }

            Log.Info("设置入口：设置窗已关闭（调用返回）");
            return true;
        }

        /// <summary>
        /// 起 pipe 服务端 + 文件队列轮询。必须在 UI 线程上调用（定时器要 Dispatcher），
        /// 但服务端本身在后台 Task 里异步等连接，**不会卡主窗**。
        /// </summary>
        private void StartOpenChannel()
        {
            try
            {
                _openPipe = new OpenPipeServer(OpenChannel.PipeName, OnOpenPathsFromPipe, OnWakeFromPipe);
                _openPipe.Start();
            }
            catch (Exception ex)
            {
                Log.Error("壳：pipe 服务端启动失败（文件队列仍可用）：" + ex);
            }

            try
            {
                _openQueueTimer = new System.Windows.Threading.DispatcherTimer(
                    System.Windows.Threading.DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromSeconds(1)
                };
                _openQueueTimer.Tick += OnOpenQueueTick;
                _openQueueTimer.Start();

                // 启动即消费一次：py 版 / 上个进程留下的队列不用等 1 秒
                OnOpenQueueTick(null, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Log.Error("壳：文件队列轮询启动失败：" + ex);
            }
        }

        private void StopOpenChannel()
        {
            try
            {
                if (_openQueueTimer != null)
                {
                    _openQueueTimer.Stop();
                    _openQueueTimer.Tick -= OnOpenQueueTick;
                    _openQueueTimer = null;
                }
            }
            catch { }

            try
            {
                if (_openPipe != null)
                {
                    _openPipe.Dispose();
                    _openPipe = null;
                }
            }
            catch { }
        }

        /// <summary>pipe 回调在后台线程 —— 一律 BeginInvoke 到 UI 线程再碰窗口。</summary>
        private void OnOpenPathsFromPipe(string[] paths)
        {
            if (_disposed || paths == null || paths.Length == 0) return;

            WpfApplication app = WpfApplication.Current;
            if (app == null) return;

            try
            {
                app.Dispatcher.BeginInvoke(new Action(delegate { DeliverOpenPaths(paths); }));
            }
            catch (Exception ex)
            {
                Log.Warn("壳：pipe 路径转投 UI 线程失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 卡J D1-04：第二实例不带参数启动 ⇒ 收到 <c>{"v":1,"wake":true}</c> ⇒ 唤醒 + 置前已有主窗。
        /// 复用 <see cref="ShowEditorWindow"/> → <see cref="EditorWindow.BringToFront"/> 那条实现
        /// （AttachThreadInput 绕前台锁 + 60ms 重试），不另写一套。
        /// </summary>
        private void OnWakeFromPipe()
        {
            if (_disposed) return;

            WpfApplication app = WpfApplication.Current;
            if (app == null) return;

            try
            {
                app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    Log.Info("壳：收到第二实例的唤醒请求 → 置前主窗口");
                    ShowEditorWindow();
                }));
            }
            catch (Exception ex)
            {
                Log.Warn("壳：唤醒请求转投 UI 线程失败：" + ex.Message);
            }
        }

        /// <summary>1 秒一次：先改名再读（<see cref="OpenChannel.ConsumeQueue"/>），失败不丢消息。</summary>
        private void OnOpenQueueTick(object sender, EventArgs e)
        {
            if (_disposed) return;

            string error;
            string[] paths = OpenChannel.ConsumeQueue(OpenChannel.DefaultDataDir(), out error);
            if (!string.IsNullOrEmpty(error))
            {
                Log.Warn("壳：文件队列消费失败：" + error);
            }
            if (paths == null || paths.Length == 0) return;

            Log.Info("壳：文件队列收到 " + paths.Length + " 条路径");
            DeliverOpenPaths(paths);
        }

        /// <summary>
        /// 把一批绝对路径送到编辑器。窗口还没建就现建一个（用户双击文件时窗口必须露面）；
        /// 已建但还没 Loaded 的，路径压在 EditorWindow 的待处理列表里，Loaded 后统一消费。
        /// </summary>
        private void DeliverOpenPaths(string[] paths)
        {
            if (_disposed || paths == null || paths.Length == 0) return;

            EditorWindow editor = EnsureEditor();
            if (editor == null) return;

            bool wasVisible = editor.IsVisible;
            int delivered = 0;
            for (int i = 0; i < paths.Length; i++)
            {
                try
                {
                    editor.OpenPathDeferred(paths[i]);
                    delivered++;
                }
                catch (Exception ex)
                {
                    Log.Error("壳：投递路径失败 " + paths[i] + "：" + ex);
                }
            }

            Log.Info("壳：投递 " + delivered + " 条路径（窗口此前可见=" + wasVisible + "）");
            if (!wasVisible) editor.BringToFront();
        }

        private void RegisterHotkeys()
        {
            // 域 17：唤醒/预览/置顶三个键也跟随配置（设置窗保存后下次启动读到这里）；
            // 配置为空则回落到契约常量，保持旧行为不变。
            string wake = _config == null || string.IsNullOrWhiteSpace(_config.WakeHotkey)
                ? WakeHotkey : _config.WakeHotkey;
            string preview = _config == null || string.IsNullOrWhiteSpace(_config.PreviewHotkey)
                ? PreviewHotkey : _config.PreviewHotkey;
            string floatKey = _config == null || string.IsNullOrWhiteSpace(_config.FloatHotkey)
                ? FloatHotkey : _config.FloatHotkey;

            // 摘录（域 15）：ctrl+alt+q 从日历面板抢回；面板让位到 ctrl+alt+c。
            _hotkeys.Register("extract", ResolveExtractSpec(_config == null ? null : _config.Hotkey), TriggerExtract);

            // 面板（C# 侧扩展 panel_hotkey）：配置留空 = 用户主动禁用，**不回落默认**，直接跳过注册。
            string panel = ResolvePanelSpec(_config == null ? null : _config.PanelHotkey);
            if (string.IsNullOrWhiteSpace(panel))
            {
                Log.Info("热键跳过 name=panel（配置留空）");
            }
            else
            {
                _hotkeys.Register("panel", panel, ShowPanel);
            }

            // 唤醒（域 16）：显示 / 从最小化恢复 / 置前 / 激活 —— 复用 ShowEditorWindow，
            // 它内部走 EditorWindow.BringToFront()，不重新 Create 窗口。
            _hotkeys.Register("wake", wake, ShowEditorWindow);

            // 预览（域 12）：ctrl+p 从「暂停」抢回。**必须先删掉旧的 pause 注册** ——
            // RegisterHotKey 对同一个键只能成功一次，留着它这条会静默失败。
            // 「暂停」保留在托盘菜单（TrayService.SetPaused），py 版也没有暂停热键。
            // 2026-11-28：preview 改为**窗口级**（只在主窗内生效），不再占全局热键
            // _hotkeys.Register(\"preview\", preview, ShowPreview);   // 窗口级：见 EditorWindow.InputBindings

            // 悬浮速记（卡H）：ctrl+shift+t 从「切换主窗置顶」改绑到**另开的速记小窗**。
            // 置顶能力保留在「视图 → 置顶」菜单，不再占全局热键。
            // 旧注册必须彻底删掉 —— RegisterHotKey 对同一个键只能成功一次，留着会静默失败。
            // 2026-11-28：float 改为**窗口级**（只在主窗内生效），不再占全局热键
            // _hotkeys.Register(\"float\", floatKey, OpenFloatNote);   // 窗口级：见 EditorWindow.InputBindings

            // 文件搜索（卡K1 §1）：默认 ctrl+shift+f；配置非法时 ResolveSearchSpec 回落默认并 Warn。
            string search = ResolveSearchSpec(_config == null ? null : _config.SearchHotkey);
            // 2026-11-28：search 改为**窗口级**（只在主窗内生效），不再占全局热键
            // _hotkeys.Register(\"search\", search, OpenFileSearchHotkey);   // 窗口级：见 EditorWindow.InputBindings
        }

        /// <summary>
        /// 卡K1 §1：文件搜索热键 —— 缺键 / 空串回落默认；格式非法也回落默认并 Log.Warn
        /// （与 panel_hotkey 的「空串=禁用」语义不同：搜索框必须有入口，不能留空成哑键）。
        /// </summary>
        internal static string ResolveSearchSpec(string configured)
        {
            if (string.IsNullOrWhiteSpace(configured)) return SearchHotkey;

            Native.HotkeySpec parsed;
            string error;
            if (!Native.HotkeySpec.TryParse(configured, out parsed, out error))
            {
                Log.Warn("热键：search_hotkey 配置非法（" + configured + "，原因：" + error
                         + "），回落默认 " + SearchHotkey);
                return SearchHotkey;
            }
            return configured.Trim();
        }

        /// <summary>
        /// 卡K1 §1：搜索热键的动作 = 唤醒主窗 + 打开「搜索文件（Everything）」弹窗。
        /// 主窗还没建时先 EnsureEditor（与托盘/唤醒同一条懒建路径）。
        /// </summary>
        private void OpenFileSearchHotkey()
        {
            EditorWindow editor = EnsureEditor();
            if (editor == null) return;

            try
            {
                editor.BringToFront();
                editor.OpenFileSearch();
            }
            catch (Exception ex)
            {
                Log.Error("壳：打开文件搜索失败: " + ex);
            }
        }

        /// <summary>摘录热键：配置给了就用配置，否则用契约默认 ctrl+alt+q。</summary>
        internal static string ResolveExtractSpec(string configured)
        {
            return string.IsNullOrWhiteSpace(configured) ? ExtractHotkey : configured;
        }

        /// <summary>
        /// 面板热键：null = 读不到配置，用契约默认 ctrl+alt+c；空串 = 用户主动禁用，
        /// **原样返回空**（这里不做「空→默认」的回落，否则清空就没法禁用了）。
        /// </summary>
        internal static string ResolvePanelSpec(string configured)
        {
            return configured == null ? PanelHotkey : configured;
        }

        /// <summary>
        /// 热键映射的「可断言视图」：name=spec 逐条列出，selftest 用它一次验完
        /// 「摘录 / 面板 / 唤醒 / 预览 / 速记 / 文件搜索」六条归属；注册用的也是同一份常量。
        /// configuredPanel 省略（null）= 面板走契约默认；给了空串则如实列出 panel=（表示禁用不注册）。
        /// configuredSearch 省略（null）= 搜索走默认 ctrl+shift+f。
        /// </summary>
        internal static string[] DescribeHotkeyMap(string configuredExtract, string configuredPanel = null,
                                                   string configuredSearch = null)
        {
            return new[]
            {
                "extract=" + ResolveExtractSpec(configuredExtract),
                "panel=" + ResolvePanelSpec(configuredPanel),
                "wake=" + WakeHotkey,
                "preview=" + PreviewHotkey,
                "float=" + FloatHotkey,
                "search=" + ResolveSearchSpec(configuredSearch)
            };
        }

        /// <summary>
        /// ctrl+alt+q：后台采集选中文本 → 弹快捷追加窗。
        /// 采集约 100~300ms，走 await 不阻塞 UI 线程；没抓到就只写状态/日志，不弹窗。
        /// </summary>
        private async void TriggerExtract()
        {
            try
            {
                if (_append == null)
                {
                    Log.Error("摘录：AppendService 未初始化");
                    return;
                }

                CaptureResult capture = await _append.CaptureAsync().ConfigureAwait(true);
                if (capture == null || !capture.Ok)
                {
                    // 2026-11-28：规格要求「抓不到就弹空窗手写」，而不是静默什么都不发生
                    // （用户视角就是「追加没反应」）。这里继续往下开窗，只是内容为空、来源标注缺失。
                    string reason = capture == null ? "采集结果为空" : capture.Error;
                    Log.Info("摘录：未获取到选中文本（" + reason + "），改为手写模式");
                    if (_editor != null) _editor.SetStatus("未获取到选中文本（可手动输入）");
                    capture = new CaptureResult { Ok = false, Content = string.Empty, Error = reason };
                }

                var dialog = new QuickAppendDialog(
                    _append, capture,
                    _config == null ? null : _config.AppendTargets,
                    _config == null ? null : _config.AppendTarget,
                    NotifyAppendSucceeded);
                dialog.Show();
            }
            catch (Exception ex)
            {
                Log.Error("摘录失败: " + ex);
            }
        }

        /// <summary>
        /// 卡F：追加成功后的提示。读配置 <c>toast_append</c>：false 时**什么都不弹**
        /// （状态栏文字不归这里管）；true 时有主窗就出 Snackbar，没主窗（纯热键场景）退回托盘气泡。
        /// </summary>
        private void NotifyAppendSucceeded(string targetName)
        {
            if (_config != null && !_config.ToastAppend)
            {
                Log.Info("壳：追加提示已关闭（toast_append=false）");
                return;
            }

            if (_editor != null)
            {
                _editor.NotifyAppend(targetName);
                return;
            }

            if (_tray != null) _tray.ShowInfo("已追加", targetName ?? string.Empty);
        }

        /// <summary>
        /// 卡H：ctrl+shift+t 打开悬浮速记窗。窗口还没建就先走唤醒路径把主窗建出来
        /// （速记窗的数据源是主窗当前标签），再开速记窗；单例由 FloatNoteWindow 自己保证。
        /// </summary>
        private void OpenFloatNote()
        {
            EditorWindow editor = EnsureEditor();
            if (editor == null) return;

            try { editor.OpenFloatNoteWindow(); }
            catch (Exception ex) { Log.Error("壳：打开悬浮速记窗失败: " + ex); }
        }

        /// <summary>
        /// 热键归属的「可断言视图」：float 指向速记窗（<see cref="FloatNoteWindow.HotkeyTarget"/>），
        /// 不再指向主窗置顶。selftest 的 floatwin-hotkey 直接读这一行。
        /// </summary>
        internal static string DescribeFloatBinding()
        {
            return "float=" + FloatHotkey + " bound=" + FloatNoteWindow.HotkeyTarget;
        }

        /// <summary>
        /// ctrl+p（域 12）：预览当前标签。**不主动弹主窗口** —— py 版的预览就是直接出预览窗，
        /// 把编辑器一起拉到前台会打断用户当前操作。
        /// </summary>
        private void ShowPreview()
        {
            EditorWindow editor = EnsureEditor();
            if (editor == null) return;

            try { editor.PreviewCurrentTab(); }
            catch (Exception ex) { Log.Error("壳：预览失败: " + ex); }
        }

        /// <summary>
        /// 托盘「显示主窗口」/ ctrl+alt+f1：懒建 <see cref="EditorWindow"/> 并复用同一实例
        /// （不重复造窗、不丢状态）。用户点 × 只是隐藏，下次从这里再 Show + Activate。
        /// </summary>
        private void ShowEditorWindow()
        {
            EditorWindow editor = EnsureEditor();
            if (editor != null) editor.BringToFront();
        }

        /// <summary>懒建编辑器主窗口（预览热键只建不显示）。</summary>
        private EditorWindow EnsureEditor()
        {
            if (_editor == null)
            {
                _editor = new EditorWindow();
                // 卡L D17-09：把热键服务交给主窗，开设置窗时暂停 / 关窗恢复
                _editor.Hotkeys = _hotkeys;
                _editor.Closed += delegate { _editor = null; };
                // 2026-11-28：面板是**独立窗口**（自己失焦收 / 自己拖拽），主窗不再插手它的生死。
            }
            return _editor;
        }

        /// <summary>日历面板（Ctrl+Alt+C）：块0 起的 WebView2 面板弹窗，形态不变。</summary>
        private void ShowPanel()
        {
            // 2026-11-28：面板打不开时先看这行 —— 能区分「热键没触发」与「进了但中途失败」
            Log.Info("面板热键：进入 ShowPanel");
            if (_web == null) return;

            string html = PlaceholderHtml;
            string path = PanelLocator.Resolve(null);
            if (path != null)
            {
                try
                {
                    html = File.ReadAllText(path, Encoding.UTF8);
                    Log.Info("加载面板: " + path);
                }
                catch (Exception ex)
                {
                    Log.Error("读取 panel.html 失败，改用占位页: " + ex.Message);
                }
            }
            // 2026-11-28：面板改 WPF 原生绘制 —— 先把当前事件源装配进去（配置可能已变），再显示窗口。
            try
            {
                IPanelEventSource panelSource = null;
                string srcError = null, srcHint = null;
                if (_web.Bridge != null && _web.Bridge.TryResolveSourceForPanel(out panelSource, out srcError, out srcHint))
                {
                    _web.AttachPanelSource(panelSource,
                        (_config == null ? "?" : (_config.CalendarBackend ?? "?")),
                        delegate(string backend, string relPath)
                        {
                            if (_editor == null) { Log.Warn("日历面板：主窗未建，忽略 " + relPath); return; }
                            // 2026-11-28：按后端分派 —— 远端 md 必须用 RemoteStore 打开，
                            // 之前统一走 OpenPath(本地绝对路径) 导致 WebDAV 上的 md 打不开。
                            if (string.Equals(backend, "webdav", StringComparison.OrdinalIgnoreCase))
                            {
                                if (_config.RemoteStore == null)
                                {
                                    Log.Warn("日历面板：md 在 WebDAV 上但远端未配置，忽略 rel=" + relPath);
                                    return;
                                }
                                _editor.OpenStorePath(_config.RemoteStore, relPath);
                            }
                            else
                            {
                                _editor.OpenStorePath(_config.LocalStore, relPath);
                            }
                        },
                        delegate(string fileName)
                        {
                            if (_editor == null) { Log.Warn("日历面板：主窗未建，忽略按名打开 " + fileName); return; }
                            _editor.OpenByFileNameAsync(fileName);
                        });
                }
                else
                {
                    _web.AttachPanelSource(null, "none", null);
                    Log.Warn("日历面板：事件源未装配 —— " + (srcError ?? srcHint ?? "未配置"));
                }
            }
            catch (Exception ex) { Log.Error("日历面板：装配失败 " + ex); }

            _web.ShowPanel(html);
        }

        private const string PlaceholderHtml =
            "<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">" +
            "<style>body{margin:0;font-family:'Segoe UI','Microsoft YaHei',sans-serif;" +
            "background:#fbfbfc;color:#1b1b1f;padding:20px}" +
            "h2{margin:0 0 12px;font-size:16px}p{margin:6px 0;font-size:13px;color:#4a4a55}" +
            "code{background:#f1f2f6;padding:2px 6px;border-radius:4px;font-size:12px}</style></head><body>" +
            "<h2>QuickNote 骨架就绪</h2>" +
            "<p>没找到 <code>card3-panel/panel.html</code>，这里显示占位页。</p>" +
            "<p>Ctrl+Alt+Q 摘录 · Ctrl+Alt+C 面板 · Ctrl+Alt+F1 唤醒 · Ctrl+Shift+T 悬浮速记</p>" +
            "</body></html>";

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 先停通道：避免收尾过程中又有路径进来
            StopOpenChannel();

            try { if (_web != null) _web.Dispose(); } catch { }
            try { if (_hotkeys != null) _hotkeys.Dispose(); } catch { }
            if (ReferenceEquals(CurrentHotkeys, _hotkeys)) CurrentHotkeys = null;
            try { if (_tray != null) _tray.Dispose(); } catch { }
            // B1+B2：进程正常退出这条路径也要落盘（托盘没走 ExitRequested 时兜底）
            try { if (_editor != null) _editor.FlushExitState(); } catch { }
            try { if (_editor != null) _editor.RequestClose(); } catch { }

            try
            {
                if (_mutex != null)
                {
                    if (_ownsMutex)
                    {
                        try { _mutex.ReleaseMutex(); } catch { }
                    }
                    _mutex.Dispose();
                    _mutex = null;
                    _ownsMutex = false;
                }
            }
            catch { }

            Log.Info("==== QuickNote.Cs 退出 ====");
        }
    }

    /// <summary>
    /// 开机自启（批G）：只在用户级启动文件夹里写/删 <c>QuickNote.Cs.lnk</c>，
    /// **不碰注册表、不装服务、不建计划任务**。
    ///
    /// 路径由 <see cref="Environment.SpecialFolder.Startup"/> 展开（等价于
    /// %APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup），不手拼环境变量；
    /// 快捷方式用 <c>WScript.Shell</c> COM 创建，参数固定 <c>--autostart</c>，
    /// 失败只 Log.Warn + 返回 false（调用方负责在设置页提示，绝不抛到保存流程里）。
    /// 操作幂等：重复保存覆盖同一个 .lnk，取消勾选直接删（不存在也不报错）。
    /// </summary>
    internal static class AutostartShortcut
    {
        internal const string FileName = "QuickNote.Cs.lnk";
        internal const string Argument = "--autostart";

        /// <summary>用户级启动文件夹（由系统 API 展开，不手拼 %APPDATA%）。</summary>
        internal static string DefaultDirectory
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.Startup); }
        }

        internal static string DefaultPath
        {
            get { return Path.Combine(DefaultDirectory, FileName); }
        }

        /// <summary>当前 exe 全路径（快捷方式 TargetPath）。</summary>
        internal static string CurrentExePath
        {
            get
            {
                try
                {
                    var module = System.Diagnostics.Process.GetCurrentProcess().MainModule;
                    if (module != null && !string.IsNullOrEmpty(module.FileName)) return module.FileName;
                }
                catch { }
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "QuickNote.Cs.exe");
            }
        }

        /// <summary>按 <paramref name="enabled"/> 写/删真实启动文件夹里的快捷方式。</summary>
        internal static bool Apply(bool enabled, out string error)
        {
            return Apply(enabled, null, out error);
        }

        /// <summary>
        /// 可指定目录的版本（selftest 用临时目录，避免动用户的真实启动项）。
        /// <paramref name="directoryOverride"/> 为 null 且处于自检模式时直接返回成功、不碰磁盘。
        /// </summary>
        internal static bool Apply(bool enabled, string directoryOverride, out string error)
        {
            error = null;

            // selftest 的其它批次会走设置窗保存（autostart 默认 false），绝不能删掉用户真实的自启项
            if (directoryOverride == null && EditorWindow.SelfTestMode) return true;

            string dir = string.IsNullOrWhiteSpace(directoryOverride) ? DefaultDirectory : directoryOverride;
            string path = Path.Combine(dir, FileName);

            try
            {
                if (!enabled)
                {
                    if (File.Exists(path)) File.Delete(path);
                    Log.Info("自启：已移除启动文件夹快捷方式 " + path);
                    return true;
                }

                Directory.CreateDirectory(dir);
                CreateShortcut(path);
                Log.Info("自启：已写入启动文件夹快捷方式 " + path
                         + "（target=" + CurrentExePath + " args=" + Argument + "）");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Warn("自启：快捷方式" + (enabled ? "创建" : "删除") + "失败（" + path + "）：" + ex.Message);
                return false;
            }
        }

        /// <summary>读回快捷方式的 TargetPath / Arguments / WorkingDirectory（selftest 验内容用）。</summary>
        internal static bool TryReadShortcut(string lnkPath, out string target,
                                             out string arguments, out string workingDirectory)
        {
            target = null;
            arguments = null;
            workingDirectory = null;
            if (string.IsNullOrEmpty(lnkPath) || !File.Exists(lnkPath)) return false;

            object shell = null;
            object shortcut = null;
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return false;

                shell = Activator.CreateInstance(shellType);
                shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                    null, shell, new object[] { lnkPath });
                if (shortcut == null) return false;

                Type st = shortcut.GetType();
                target = st.InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null) as string;
                arguments = st.InvokeMember("Arguments", BindingFlags.GetProperty, null, shortcut, null) as string;
                workingDirectory = st.InvokeMember("WorkingDirectory", BindingFlags.GetProperty,
                    null, shortcut, null) as string;
                return !string.IsNullOrEmpty(target);
            }
            catch (Exception ex)
            {
                Log.Warn("自启：读回快捷方式失败（" + lnkPath + "）：" + ex.Message);
                return false;
            }
            finally
            {
                ReleaseCom(shortcut);
                ReleaseCom(shell);
            }
        }

        private static void CreateShortcut(string lnkPath)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) throw new InvalidOperationException("WScript.Shell COM 不可用");

            object shell = null;
            object shortcut = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                    null, shell, new object[] { lnkPath });
                if (shortcut == null) throw new InvalidOperationException("CreateShortcut 返回空");

                Type st = shortcut.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut,
                    new object[] { CurrentExePath });
                st.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut,
                    new object[] { Argument });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut,
                    new object[] { AppDomain.CurrentDomain.BaseDirectory.TrimEnd(
                        Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) });
                st.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut,
                    new object[] { "QuickNote 开机自启" });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            finally
            {
                ReleaseCom(shortcut);
                ReleaseCom(shell);
            }
        }

        private static void ReleaseCom(object comObject)
        {
            if (comObject == null) return;
            try { Marshal.FinalReleaseComObject(comObject); } catch { }
        }
    }
}
