using System;
using System.IO;
using System.Text;
using QuickNote.Cs.Services;
using WpfApplication = System.Windows.Application;

namespace QuickNote.Cs
{
    internal static class Program
    {
        /// <summary>2026-11-28：本次进程是否真的落在软件呈现（由 Main 里判定后置 true）。</summary>
        internal static bool SoftwareRenderActive { get; private set; }

        /// <summary>当前是否运行在远程桌面（RDP）会话：SM_REMOTESESSION = 0x1000。</summary>
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private static bool IsRemoteSession()
        {
            try { return GetSystemMetrics(0x1000) != 0; }
            catch { return false; }
        }
        [STAThread]
        private static int Main(string[] args)
        {
            // 2026-11-28：把 QuickNote 的日志口挂到 CalDAV 库的诊断出口上（库不能反向依赖 UI 层）。
            // ⚠ 必须走反射：直接写 CalDavService.CalDavDiagnostics.xxx 会在「exe 与 dll 版本不齐」
            // 时于 Main 里抛 TypeLoadException，进程静默退出、连一行日志都留不下（PC 上实测踩过）。
            try
            {
                System.Type diag = System.Type.GetType(
                    "CalDavService.CalDavDiagnostics, CalDavService", false);
                if (diag != null)
                {
                    System.Reflection.PropertyInfo info = diag.GetProperty("Info");
                    System.Reflection.PropertyInfo err = diag.GetProperty("Error");
                    if (info != null) info.SetValue(null, new System.Action<string>(delegate(string m) { Log.Info(m); }), null);
                    if (err != null) err.SetValue(null, new System.Action<string>(delegate(string m) { Log.Error(m); }), null);
                }
                else
                {
                    Log.Warn("CalDAV 诊断：CalDavService.dll 里没有 CalDavDiagnostics（版本不齐），本进程跳过挂接");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("CalDAV 诊断：挂接失败（不影响启动）：" + ex.Message);
            }
            var opts = StartupOptions.Parse(args);
            Log.Info("==== 启动 ==== args=[" + string.Join(" ", args) + "] selftest=" + opts.SelfTest
                     + " paths=" + opts.Paths.Length);

            // 卡R0：--version / -v。分发里最便宜的一条，放最前面 —— 不建 WPF、不抢单实例、
            // 不改呈现，安装器/脚本可以直接读 stdout。
            if (opts.VersionFlag)
            {
                string banner = AppVersion.Banner;   // "QuickNote.Cs 3.0.0 (net48)"，版本号来自程序集
                Stdout(banner);
                Log.Info(banner);
                return 0;
            }

            // 卡R0：--check-update。同样是无窗口路径；退出码 0=有新版 / 1=已是最新 / 2=查询失败。
            if (opts.CheckUpdate)
            {
                int checkRc = RunCheckUpdateCommand();
                return checkRc;
            }

            // D17-11 / register_md：纯注册表动作 —— 不建 WPF、不抢单实例、不改呈现，
            // 做完就返回。放在最前面是因为它可能由安装包（Inno Setup）在无桌面会话下调用。
            if (opts.RegisterMd || opts.UnregisterMd)
            {
                int assocRc = opts.RegisterMd ? MdAssociation.Register() : MdAssociation.Unregister();
                Log.Info("register_md：结束 rc=" + assocRc + " cmd=" + (opts.RegisterMd ? "register" : "unregister"));
                Console.Out.Flush();
                return assocRc;
            }

            // 必须在任何窗口建出来之前定下：Acrylic 是否跳过（见 StartupOptions.NoAcrylic 注释）
            EditorWindow.DisableAcrylic = opts.NoAcrylic;

            // 同上：WPF 呈现模式。本机 Intel 显卡驱动下硬件呈现会整块不上屏，
            // 三条来源任一为真就走软件呈现（排障开关，默认不变）：
            //   --software-render / QN_SOFTWARE_RENDER=1 / 配置 software_render=true
            // config 那一路只读一个键（StartupOptions.PeekSoftwareRender），绝不在这里
            // QuickNoteConfig.Load() —— 那会建 store、可能触网、把启动拖慢。
            string renderSource = null;
            if (opts.SoftwareRender)
            {
                renderSource = opts.SoftwareRenderSource ?? "cli";
            }
            else if (StartupOptions.PeekSoftwareRender())
            {
                renderSource = "config";
            }
            else if (IsRemoteSession() && StartupOptions.PeekAutoSoftwareRender())
            {
                // 2026-11-28：远程桌面会话没有 DXGI/GPU 呈现通道，WPF 只能走 WARP。
                // 这台 HTPC（Intel N150 / 24EU / 驱动 32.0.101.7088 状态 OK）的"白窗 + 拖动慢"
                // 曾被误判为显卡坏，实际原因是**所有测试都在 RDP 会话里做的**。
                // 会话判定放在 Tier 之前：RDP 下 Tier 可能仍自报 0x20000（谎报满血），不可信。
                renderSource = "rdp";
            }
            else if (System.Windows.Media.RenderCapability.Tier == 0
                     && StartupOptions.PeekAutoSoftwareRender())
            {
                // 卡K1 §3：本机实测过「窗口框架在、客户区不上屏，Tier 仍报 0x20000」的显卡驱动坑；
                // 也见过 Tier 真掉到 0 的场次（用户 22:26 的日志）。Tier==0 表示 WPF 拿不到任何
                // 硬件渲染层，继续走硬件通道只会画出残帧/白带，所以在**用户没显式选呈现模式**时
                // 自动降级，并留一条日志。写 "auto_software_render": false 可关闭。
                renderSource = "tier0";
            }

            if (renderSource != null)
            {
                // 必须在建 Application / 任何窗口之前设，晚了完全不生效
                System.Windows.Media.RenderOptions.ProcessRenderMode =
                    System.Windows.Interop.RenderMode.SoftwareOnly;
                // 2026-11-28：软件呈现时自动改用**系统标题栏**（老式 chrome）。
                // 自定义 chrome（ExtendsContentIntoTitleBar）会禁掉 DWM 的「只移动不重绘」优化，
                // 软渲染下拖动就是每帧整窗 CPU 重绘 —— 用户实测"窗口落在鼠标后面"。
                // 原生标题栏把拖动交回 DWM，代价是放弃框架标题栏观感。
                SoftwareRenderActive = true;
                // 2026-11-28 回退：构造期关掉扩展标题栏会让主窗 Show 后 HWND 仍不可见（ISSUE 待查），
                // 暂时恢复框架标题栏；拖动卡顿改由 EditorWindow 的位图缓存缓解。
                AppFlags.UseFrameworkChrome = true;
                Log.Info("WPF 呈现：软件呈现（来源=" + renderSource + "）→ 窗口改用系统标题栏");
                if (renderSource == "tier0")
                {
                    Log.Info("WPF 呈现：检测到 RenderCapability.Tier == 0，已自动切软件呈现"
                             + "（配置 auto_software_render=false 可关闭）");
                }
            }
            else
            {
                Log.Info("WPF 呈现：硬件呈现（来源=默认）");
            }
            Log.Info("WPF 呈现分层 RenderCapability.Tier = "
                + System.Windows.Media.RenderCapability.Tier + "（0x"
                + System.Windows.Media.RenderCapability.Tier.ToString("X") + "）");

            // --selftest：不显示主窗口，六段结果全打到 stdout，然后按退出码收场
            // --mem-probe：内存探针（2026-11-28）。跑固定序列、打内存快照、退出，不做交互。
        if (opts.MemProbe)
        {
            return MemProbeRunner.Run(opts);
        }

        if (opts.SelfTest)
            {
                int code = SelfTestRunner.Run(opts);
                Console.Out.Flush();
                Console.Error.Flush();
                Environment.Exit(code);
                return code;
            }

            // 卡I：单实例投递必须在建 Application 之前 —— 主实例已在跑时，第二实例
            // 立刻把路径发出去（pipe 为主 / 文件队列兜底）然后静默退出：不建 WPF、不弹框。
            // selftest 已在上面 return，绝不会走到这里抢主实例的 pipe 名。
            if (AppShell.DeliverToExistingInstance(opts.Paths))
            {
                Log.Info("第二实例：已静默退出");
                return 0;
            }

            // WinForms 托盘菜单的现代绘制（必须在建任何 WinForms 控件之前）
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

            var app = new WpfApplication
            {
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
            };

            // WPF-UI（Fluent）全局样式。必须在任何窗口创建之前装载，否则首窗拿不到模板。
            UiTheme.Install(app);

            app.DispatcherUnhandledException += OnDispatcherUnhandledException;

            var shell = new AppShell(opts);
            app.Startup += delegate { shell.Start(); };
            app.Exit += delegate { shell.Dispose(); };

            return app.Run();
        }

        /// <summary>
        /// 进程级 UI 异常兜底：常驻工具不该因为一次窗口生命周期异常整进程消失。
        /// 卡Z（2026-11-29）：Window.Show() 对已关闭窗口抛 InvalidOperationException → 吞掉留痕。
        /// 2027-01-01：Wpf.Ui TitleBar.OnWindowContentRendered 在窗口 Show 后立刻 Close 时
        /// 会因 Hwnd 已失效抛 ArgumentException「Hwnd 无效」→ 同属窗口生命周期类，窄判据吞掉。
        /// 其余异常维持原行为（照常崩、留证据）。自检路径（SelfTestRunner）也复用本方法。
        /// </summary>
        internal static void OnDispatcherUnhandledException(
            object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Error("未处理异常: " + e.Exception);

            bool lifecycle = e.Exception is InvalidOperationException
                             || (e.Exception is ArgumentException
                                 && e.Exception.Message != null
                                 && e.Exception.Message.IndexOf("Hwnd", StringComparison.OrdinalIgnoreCase) >= 0);
            if (lifecycle)
            {
                e.Handled = true;
                Log.Warn("未处理异常：已按窗口生命周期类异常吞掉（不退出），请查上一条堆栈");
            }
            else
            {
                e.Handled = false;   // 照常崩溃，但日志里要留证据
            }
        }

        /// <summary>
        /// --check-update：与设置页「检查更新」共用 <see cref="UpdateCheck"/>，结果打到 stdout + 日志。
        /// 退出码：0=有新版 / 1=已是最新 / 2=查询失败。
        /// 失败**绝不能**伪装成「已是最新」—— 那会让安装器永远不提示升级。
        /// </summary>
        private static int RunCheckUpdateCommand()
        {
            string local = AppVersion.Informational;
            LatestRelease release = null;

            try
            {
                // 此处还没有 WPF 消息循环（Application 还没建），GetResult 不会死锁。
                release = UpdateCheck.FetchLatestAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Error("--check-update 异常：" + ex);
            }

            if (release == null)
            {
                string reason = UpdateCheck.LastError ?? "未知原因";
                Stdout("检查更新失败：" + reason);
                Log.Warn("--check-update：失败 — " + reason);
                return 2;
            }

            if (UpdateCheck.IsNewer(release.TagName, local))
            {
                Stdout("发现新版本 " + release.TagName + "（当前 " + local + "）");
                Stdout(release.HtmlUrl);
                string summary = release.Summary(300);
                if (summary.Length > 0) Stdout(summary);
                Log.Info("--check-update：有新版 " + release.TagName + "（当前 " + local
                         + "）url=" + release.HtmlUrl);
                return 0;
            }

            Stdout("已是最新（" + local + "）");
            Log.Info("--check-update：已是最新（" + local + "）");
            return 1;
        }

        /// <summary>
        /// 往 stdout 写一行 UTF-8。控制台默认代码页（936）会把中文编码成 A1 FA 一类的字节，
        /// 重定向后按 UTF-8 读就是乱码 —— 纯 ASCII 行（--version）两种编码等价，
        /// 但 --check-update 有中文，所以统一走这个出口（与 SelfTestRunner.Say 同一做法）。
        /// </summary>
        private static void Stdout(string line)
        {
            try
            {
                Console.Out.Flush();
                byte[] bytes = new UTF8Encoding(false).GetBytes(line + "\r\n");
                Stream stdout = Console.OpenStandardOutput();
                stdout.Write(bytes, 0, bytes.Length);
                stdout.Flush();
            }
            catch
            {
                Console.Out.WriteLine(line);
                Console.Out.Flush();
            }
        }
    }
}
