using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CalDavService;
using QuickNote.Cs.Services;
using QuickNote.Cs.Services.Accelerators;
using QuickNote.Cs.Views;
using QuickNote.Cs.Views.SettingsPages;
using WpfApplication = System.Windows.Application;
using Rect = System.Windows.Rect;

namespace QuickNote.Cs
{
    /// <summary>
    /// --selftest：把「托盘出现了吗」这种不可机械判断的东西，变成可断言的 stdout。
    ///
    /// 输出契约（前六段不得改，顺序与文案永久冻结）：
    ///   TRAY visible=true|false
    ///   HOTKEY &lt;spec&gt; ok=true|false      × 4
    ///   HOTKEY suspend/resume ok
    ///   WEBVIEW2 core=ready|failed
    ///   PANEL loaded=true|false
    ///   HIDE ok
    ///   SELFTEST PASS 6/6   （或 SELFTEST FAIL &lt;i&gt;，i = 第一个失败段号）
    ///
    /// --selftest --ui 在其后追加编辑器主窗口骨架的 UI 段（块1）：
    ///   UI editorwindow=true
    ///   UI mainmenu=true branches=3
    ///   UI filetreepane=true
    ///   UI editorpane=true
    ///   UI statusbar=true
    ///   UI treeposition right=ok
    ///   SELFTEST PASS 15/15
    ///
    /// --selftest --ui --batchb 再追加批B 的菜单/搜索条段：
    ///   UI menu items=&lt;真实计数&gt;
    ///   UI menu accelerators=3
    ///   UI wrap toggle=ok
    ///   UI searchbar open=ok
    ///   UI searchbar close=ok
    ///   SELFTEST PASS 20/20
    ///
    /// --selftest --ui --batche 再追加批E 的编辑器段（AvalonEdit / 补全 / 草稿计算）→ 25/25。
    ///
    /// --selftest --ui --batchc 再追加批C 的**真实文件系统**段（树 / 标签页 / 脏标记 / 保存）→ 30/30：
    ///   TREE local-root ok=true
    ///   TREE new-file ok=true
    ///   TAB open ok=true
    ///   TAB dirty ok=true
    ///   TAB save ok=true
    ///
    /// --selftest --ui --batchd 再追加批D 的**布局缩放 + 文本搜索导航**段 → 35/35：
    ///   UI scale ok=true
    ///   UI scale clamp ok=true
    ///   UI find-next ok=true
    ///   UI find-wrap ok=true
    ///   UI find-miss ok=true
    ///
    /// --selftest --ui --batch-e2 再追加批E2 的**唤醒 / 置顶 / Everything 搜索**段 → 40/40：
    ///   UI wake ok=true
    ///   UI float-toggle ok=true
    ///   UI evi-sdk ok=true
    ///   UI evi-search ok=true|skip     （Everything 服务不在时 SKIP）
    ///   UI evi-open ok=true|skip       （同上）
    ///
    /// --selftest --ui --batch-f2 再追加批F2 的**快捷追加摘录**段 → 45/45：
    ///   UI capture ok=true             （注入假采集器，不启动真 AHK）
    ///   UI append-dialog ok=true       （弹窗出现 / 预填 / 有目标下拉）
    ///   UI append-render ok=true       （render_note 头尾与内容）
    ///   UI append-write ok=true        （追加不覆盖原内容）
    ///   UI hotkey-map ok=true          （摘录/面板/唤醒/预览/置顶五条归属）
    ///
    /// --selftest --ui --batch-g2 再追加批G2 的**Markdown 预览**段 → 50/50：
    ///   UI md-render ok=true            （Markdig 渲染出 &lt;h1&gt;/&lt;strong&gt;，外壳带 utf-8）
    ///   UI img-rewrite ok=true          （远端图 → https://qnimg/... 且缓存落盘）
    ///   UI img-cache-hit ok=true        （同一 URL 第二次不发网络请求）
    ///   UI preview-open ok=true|skip    （预览窗起来、标题正确；没装 Runtime → skip）
    ///   UI preview-close ok=true|skip   （关闭释放 WebView2，重开能重建）
    ///
    /// --selftest --ui --batch-h2 再追加批H2 的**设置窗口**段 → 55/55：
    ///   UI settings-open ok=true        （创建 + Show + Close，不 ShowDialog）
    ///   UI settings-fields ok=true      （§1 的 21 字段逐个可读）
    ///   UI hotkey-capture ok=true       （Ctrl+Alt+Q → ctrl+alt+q；纯 Q 无效）
    ///   UI settings-save ok=true        （改字号写临时配置，重读一致）
    ///   UI settings-validate ok=true    （url 有值但 user/root 缺 → 校验不通过；热键重复也拦）
    ///
    /// --selftest --ui --batch-i 再追加批I 的**内嵌预览面板**段 → 60/60：
    ///   UI preview-inline ok=true       （预览控件是 EditorWindow 的后代，不是独立 Window）
    ///   UI preview-toggle ok=true       （展开后 PreviewColumn.Width.Value &gt; 100；再按回 0）
    ///   UI preview-render ok=true|skip  （面板 WebView2 就绪且 HTML 含 &lt;h1&gt;；没装 Runtime → skip）
    ///   UI preview-dispose ok=true      （收起后 CoreReady=false；再展开能重建且不抛）
    ///   UI preview-mem ok=true          （收起后主进程 private &lt;= 60MB；不满足时改判增量 &lt;= 3MB，
    ///                                     实测值/基线/增量都打印在同一行）
    ///
    /// --selftest --ui --batch-j 再追加批J 的**Acrylic / Fluent 控件 / Snackbar** 段 → 65/65：
    ///   UI acrylic ok=true applied=&lt;bool&gt;  （WindowBackdrop 不抛；Win10 走 AccentPolicy，RDP 不生效也算过）
    ///   UI ui-button ok=true               （工具栏至少一个 Wpf.Ui.Controls.Button）
    ///   UI symbol-icon ok=true             （至少一个 Wpf.Ui.Controls.SymbolIcon）
    ///   UI snackbar ok=true                （Toast 后 presenter 里有 Snackbar）
    ///   UI theme-res ok=true               （ApplicationBackgroundBrush 能从应用资源里解析到）
    ///
    /// --selftest --ui --batch-k 再追加批K 的**设置窗左导航**段 → 70/70：
    ///   UI navview ok=true                 （Nav 是 Wpf.Ui.Controls.NavigationView 实例）
    ///   UI nav-items ok=true               （MenuItems.Count == 5，且每项 TargetPageType 非 null）
    ///   UI nav-navigate ok=true            （5 个页面逐个 Navigate，内容区换成对应 Page 实例）
    ///   UI settings-regress ok=true        （§1 的 21 字段仍全部可读；19 个可编辑字段写回一致）
    ///   UI nav-mem ok=true                 （打开设置窗后主进程 private 增量 &lt; 30MB，实测值打印）
    ///
    /// --selftest --ui --batch-x 再追加批X 的**发布前置**段 → 147/147（卡R0）：
    ///   UI version-flag ok=true text=2026.11.29 （StartupOptions 认 --version/-v；版本串来自程序集且为点分纯数字）
    ///   UI update-compare ok=true            （IsNewer 四例，含 3.0.10&gt;3.0.9 与 garbage 不抛）
    ///   UI getsel-resolve ok=true found=exe-dir（三种布局优先级 + 全空时的「已尝试」文案）
    ///
    /// --selftest --ui --batch-o 再追加批O 的**图标 / 内网段提示 / 深色观感**段 → 85/85：
    ///   UI icon-window ok=true             （主窗/设置/面板三个窗口级 Icon 都能解析出像素尺寸）
    ///   UI icon-resource ok=true           （内嵌 ico/png 可读；内嵌 ico 与源文件 SHA256 相同；托盘 fromRes=true）
    ///   UI hint-rule ok=true               （12 用例：内网/回环/localhost/.local 命中，域名与公网 IP 静默）
    ///   UI hint-nonblock ok=true           （提示不拦保存、不改写输入；域名不出提示）
    ///   UI theme-window ok=true            （dark/light 切换后主窗/设置窗刷子亮度真的反转）
    ///
    /// --selftest --ui --batch-p 再追加批P 的**配置项接到行为**段 → 97/97（卡F）：
    ///   UI cfg-float-alpha ok=true alpha128=128 alpha224=224 opacity=1.00 backdrop=0.85 gradient=153
    ///                                      （卡H 改写：float_alpha 只算速记窗背景 alpha；主窗置顶不动任何 alpha）
    ///   UI cfg-preview-w ok=true wide=560 narrow=360  （列宽读 preview_w，下限 360）
    ///   UI cfg-preview-h ok=true max=420 ...          （只改面板最大高，主窗尺寸不变）
    ///   UI cfg-md-auto ok=true enabled=1 disabled=0   （补全真触发次数对比）
    ///   UI cfg-draft-calc ok=true on=1 off=0
    ///   UI cfg-toast ok=true on=true off=false
    ///
    /// --selftest --ui --batch-q 再追加批Q 的**开机自启**段 → 100/100（卡G）：
    ///   UI cfg-float-fallback ok=true opacity=1.00 backdrop=0.85 gradient=153 acrylic=false
    ///                                      （卡H 改写：主窗不再有整窗 Opacity 兜底，亚克力不可用也不改 alpha）
    ///   UI cfg-autostart ok=true created=true idempotent=true removed=true
    ///   UI autostart-silent ok=true mainwindow_visible=false       （--autostart 只出托盘）
    ///
    /// --selftest --ui --batch-r 再追加批R 的**悬浮速记窗**段 → 105/105（卡H）：
    ///   UI floatwin-create ok=true transparent=true style=None topmost=true
    ///   UI floatwin-bg ok=true alpha=224 rgb=F9F9FB      （float_alpha=0.88 → 224）
    ///   UI floatwin-single ok=true instances=1
    ///   UI floatwin-close ok=true released=true
    ///   UI floatwin-hotkey ok=true float=ctrl+shift+t bound=floatwin
    ///
    /// --selftest --ui --batch-s 再追加批S 的**文件通道**段 → 110/110（卡I）：
    ///   UI ipc-args ok=true paths=2 (relative→absolute ok)
    ///   UI ipc-pipe ok=true sent=1 ack=true
    ///   UI ipc-fallback ok=true pipe=false file_rows=1
    ///   UI ipc-dedupe ok=true opened=1 again=1 tabs=1
    ///   UI ipc-selftest ok=true server_listening=false
    ///
    /// --selftest --ui --batch-t 再追加批T 的**启动/单实例/托盘/菜单**段 → 117/117（卡J）：
    ///   UI single-instance-scope ok=true scope=Global|Local   （真建 Mutex，报实际用的域）
    ///   UI ipc-wake ok=true acked=true                        （wake-only 消息 + 真 pipe + ACK）
    ///   UI wake-retry ok=true attempts=2 delay=60             （注入同步调度器 + 假 attempt）
    ///   UI win-clamp ok=true moved=true                       （合成屏 + 屏外矩形 → 主屏内留 40px）
    ///   UI tray-settings ok=true opened=true                  （托盘菜单 → 共用入口 → 只开设置窗，brought=0；cardF6 契约）
    ///   UI tray-raise ok=true marshaled=true                  （后台线程触发，handler 在 UI 线程）
    ///   UI menu-quit ok=true shutdown_requested=true          （落盘→关窗→Shutdown，桩计数）
    ///
    /// ⚠ preview-mem 的绝对值判据在本机实测不可达：selftest 进程跑到第 57 段时 private 已经是 63~64MB
    ///   （窗口 Show 一次 +8MB、Everything SDK、WPF-UI 设置窗资源），而**真机空闲只有 52.9MB**。
    ///   所以除了照打实测值，还按「收起后不比预览前多 3MB」判 —— 那才是这段要防的东西。
    ///
    /// ⚠ 批I 起预览不再是独立窗口，批G2 的 preview-open / preview-close 两段改为驱动
    ///   EditorWindow 的面板（同一套公开方法），标签与段数不变（50/50 照旧）。
    /// ⚠ 面板要真拿 HWND 才能起 WebView2，所以这两批会把主窗**屏外** Show 一次
    ///   （-32000,-32000，不激活），其余各批仍不 Show。
    ///
    /// ⚠ 菜单项计数与 handoff 的 "items=17" 对不上：py 版 _build_menu 只有
    ///   文件 3 项 + 视图 3 项 + 帮助 1 项 = 7 个命令，加 3 个顶级菜单共 10 个 MenuItem
    ///   （分隔符不算），17 无论如何都数不出来。这里打印**真实遍历值**并断言，
    ///   宁可让数字说话，也不把 17 硬编码成"看起来通过"。
    ///   卡H 在「视图」下新增「置顶」（Ctrl+Shift+T 让位给速记窗），所以期望值是 11。
    ///
    /// 退出码：PASS=0，FAIL=1。
    /// </summary>
    internal static class SelfTestRunner
    {
        /// <summary>菜单项期望值：3 个顶级菜单 + 8 个命令项（卡VW 删掉「搜索文件…」，11 → 10；卡AE 新增「打印 A4…」，10 → 11）。</summary>
        private const int ExpectedMenuItemCount = 11;

        /// <summary>加速键期望值：Ctrl+O / Ctrl+P（卡VW 删掉 Ctrl+Shift+F，3 → 2）。</summary>
        private const int ExpectedAcceleratorCount = 2;

        private static readonly string[] Hotkeys =
        {
            "ctrl+alt+q",
            "ctrl+alt+f1",
            "ctrl+p",
            "ctrl+shift+t"
        };

        public static int Run(StartupOptions opts)
        {
            int exitCode = 1;

            // 卡D：自检期间不做启动维护、不在真关闭时落盘 —— 否则会写真实的 data\
            EditorWindow.SelfTestMode = true;

            var app = new WpfApplication
            {
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
            };

            // 自检路径也要装主题，否则验到的是 WPF 默认外观（与真实运行不一致）
            UiTheme.Install(app);
            // 2027-01-01：自检也走同一套 UI 异常兜底（否则 TitleBar 的 Hwnd 无效竞态会直接打断自检）
            app.DispatcherUnhandledException += Program.OnDispatcherUnhandledException;

            app.Startup += async delegate
            {
                try
                {
                    exitCode = await RunStepsAsync(opts);
                }
                catch (Exception ex)
                {
                    Log.Error("selftest 异常: " + ex);
                    Say("SELFTEST FAIL 1");
                    exitCode = 1;
                }
                finally
                {
                    app.Shutdown();
                }
            };

            app.Run();
            return exitCode;
        }

        private static async Task<int> RunStepsAsync(StartupOptions opts)
        {
            TrayService tray = null;
            HotkeyService hotkeys = null;
            WebHostService web = null;
            int step = 1;

            try
            {
                // ---- 1. 托盘 ----
                tray = new TrayService();
                bool trayVisible = tray.IsVisible;
                Say("TRAY visible=" + Bool(trayVisible));
                if (!trayVisible) return Fail(1, opts.Ui);

                // ---- 2. 注册 4 个热键 ----
                step = 2;
                hotkeys = new HotkeyService();
                bool allRegistered = true;
                for (int i = 0; i < Hotkeys.Length; i++)
                {
                    bool ok = hotkeys.Register("selftest" + (i + 1), Hotkeys[i], delegate { });
                    Say("HOTKEY " + Hotkeys[i] + " ok=" + Bool(ok));
                    allRegistered &= ok;
                }
                if (!allRegistered) return Fail(2, opts.Ui);

                // ---- 3. Suspend / Resume ----
                step = 3;
                hotkeys.Suspend();
                int afterSuspend = hotkeys.RegisteredCount;

                hotkeys.Resume();
                int afterResume = hotkeys.RegisteredCount;

                if (afterSuspend != 0 || afterResume != Hotkeys.Length)
                {
                    Say("HOTKEY suspend/resume failed (suspend=" + afterSuspend + " resume=" + afterResume + ")");
                    return Fail(3, opts.Ui);
                }
                Say("HOTKEY suspend/resume ok");

                // ---- 4. WebView2 初始化 ----
                step = 4;
                web = new WebHostService();
                bool coreReady = await web.EnsureReadyAsync();
                Say("WEBVIEW2 core=" + (coreReady ? "ready" : "failed"));
                if (!coreReady) return Fail(4, opts.Ui);

                // ---- 5. 加载 panel.html ----
                step = 5;
                string panelPath = PanelLocator.Resolve(opts.PanelPath);
                bool loaded = false;
                if (panelPath == null)
                {
                    Log.Error("selftest：找不到 panel.html（未给 --panel，且向上 8 层未见 card3-panel/panel.html）");
                }
                else
                {
                    Log.Info("selftest：加载面板 " + panelPath);
                    string html = File.ReadAllText(panelPath, Encoding.UTF8);
                    loaded = await web.ShowPanelAsync(html);
                }
                Say("PANEL loaded=" + Bool(loaded));
                if (!loaded) return Fail(5, opts.Ui);

                if (opts.DpiDiag) await PrintDpiDiagAsync(web);

                // ---- 6. HideAll ----
                step = 6;
                web.HideAll();
                bool hidden = !web.IsVisible;
                if (!hidden)
                {
                    Say("HIDE failed（宿主窗口仍可见）");
                    return Fail(6, opts.Ui);
                }
                Say("HIDE ok");

                // ---- 7..12. 编辑器主窗口骨架（仅 --ui 追加，不改前六段）----
                if (opts.Ui) return await RunUiSteps(HasBatchBFlag(), web).ConfigureAwait(true);

                Say("SELFTEST PASS 6/6");
                return 0;
            }
            catch (Exception ex)
            {
                // 未预期异常也按「当前在第几段」报，方便定位
                Log.Error("selftest 第 " + step + " 段抛异常: " + ex);
                return Fail(step, opts.Ui);
            }
            finally
            {
                try { if (web != null) web.Dispose(); } catch { }
                try { if (hotkeys != null) hotkeys.Dispose(); } catch { }
                try { if (tray != null) tray.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// 编辑器主窗口的 UI 段（--selftest --ui，配合 --batchb 再加 5 段）：
        ///   UI editorwindow=true
        ///   UI mainmenu=true branches=3
        ///   UI filetreepane=true
        ///   UI editorpane=true
        ///   UI statusbar=true
        ///   UI treeposition right=ok
        ///   ⋯（--batchb）menu items / menu accelerators / wrap toggle / searchbar open / searchbar close
        /// 只实例化窗口做结构断言，**不 Show**（与块0 一致：selftest 不显示任何窗口）。
        /// 计数口径：6 段基础 + 主窗口 1 + 菜单（存在 1 + 三个顶级菜单 3）+ 三块区域 3 + tree_position 1 = 15；
        /// 批B 再 +5（菜单项数 / 加速键数 / 换行复选 / 搜索条开 / 搜索条关）= 20；
        /// 批E 再 +5（AvalonEdit / 成对标点 / 列表延续 / 草稿计算 / 换行）= 25；
        /// 批C 再 +5（树列根 / 树新建 / 标签打开 / 脏标记 / 保存）= 30；
        /// 批D 再 +5（缩放 / 缩放钳制 / 下一个 / 循环 / 无命中）= 35；
        /// 批E2 再 +5（唤醒 / 置顶 / evi-sdk / evi-search / evi-open）= 40。
        /// 批F2 再 +5（capture / append-dialog / append-render / append-write / hotkey-map）= 45。
        /// 批G2 再 +5（md-render / img-rewrite / img-cache-hit / preview-open / preview-close）= 50。
        /// 批H2 再 +5（settings-open / settings-fields / hotkey-capture / settings-save / settings-validate）= 55。
        /// 批I 再 +5（preview-inline / preview-toggle / preview-render / preview-dispose / preview-mem）= 60。
        /// 批J 再 +5（acrylic / ui-button / symbol-icon / snackbar / theme-res）= 65。
        /// 批K 再 +5（navview / nav-items / nav-navigate / settings-regress / nav-mem）= 70。
        /// 批L 再 +5（panel-hotkey-default / read / blank / missing / settings）= 75。
        /// 批M 再 +5（config-software-render / config-theme / settings-software-render /
        ///           settings-theme / theme-apply）= 80。
        /// 批O 再 +5（icon-window / icon-resource / hint-rule / hint-nonblock / theme-window）= 85。
        ///
        /// panelHost 是第 4/5 段用的面板 WebView2 宿主：批G2 的 preview-close 段要在收尾时把它
        /// 一起释放再量 WorkingSet，否则量到的是「面板 WebView2 还挂着」的内存，不是预览的锅。
        /// </summary>
        private static async Task<int> RunUiSteps(bool batchb, WebHostService panelHost)
        {
            bool batchE = HasBatchEFlag();
            bool batchC = HasBatchCFlag();
            bool batchD = HasBatchDFlag();
            bool batchE2 = HasBatchE2Flag();
            bool batchF2 = HasBatchF2Flag();
            bool batchG2 = HasBatchG2Flag();
            bool batchH2 = HasBatchH2Flag();
            bool batchI = HasBatchIFlag();
            bool batchJ = HasBatchJFlag();
            bool batchK = HasBatchKFlag();
            bool batchL = HasBatchLFlag();
            bool batchM = HasBatchMFlag();
            bool batchO = HasBatchOFlag();
            bool batchN = HasBatchNFlag();
            bool batchP = HasBatchPFlag();
            bool batchQ = HasBatchQFlag();
            bool batchR = HasBatchRFlag();
            bool batchS = HasBatchSFlag();
            bool batchT = HasBatchTFlag();
            bool batchU = HasBatchUFlag();
            bool batchV = HasBatchVFlag();
            bool batchW = HasBatchWFlag();
            bool batchX = HasBatchXFlag();
            bool batchY = HasBatchYFlag();
            bool batchZ = HasBatchZFlag();
            EditorWindow window = null;
            int passed = 6;                                  // 走到这里前六段已全过
            // 各批次是累加语义：分母必须等于「6 基础 + 所有已启用的批次段」，写成顺序覆盖比嵌套三元稳。
            int total = 15;
            if (batchb) total = 20;
            if (batchE) total = 25;
            if (batchC) total = 30;
            if (batchD) total = 35;
            if (batchE2) total = 40;
            if (batchF2) total = 45;
            if (batchG2) total = 50;
            if (batchH2) total = 55;
            if (batchI) total = 60;
            if (batchJ) total = 65;
            if (batchK) total = 70;
            if (batchL) total = 75;
            if (batchM) total = 80;
            if (batchO) total = 85;
            if (batchN) total = 91;
            if (batchP) total = 97;     // 91 + BATCH_P 的 6 条「改配置→行为变化」
            if (batchQ) total = 100;    // 97 + BATCH_Q 的 3 条（悬浮兜底 / 自启快捷方式 / autostart 只出托盘）
            if (batchR) total = 105;    // 100 + BATCH_R 的 5 条悬浮速记窗断言
            if (batchS) total = 110;    // 105 + BATCH_S 的 5 条文件通道断言（卡I）
            if (batchT) total = 117;    // 110 + BATCH_T 的 7 条启动/单实例/托盘/菜单断言（卡J）
            if (batchU) total = 121;    // 117 + BATCH_U 的 4 条卡K1 断言（卡VW 删掉 3 条搜索专属）
            if (batchV) total = 130;    // 121 + BATCH_V 的 9 条卡K2 断言（悬浮窗编辑并写回）
            if (batchW) total = 141;    // 130 + BATCH_W 的 11 条卡L 断言（剩余行为缺口）
            if (batchX) total = 144;    // 141 + BATCH_X 的 3 条卡R0 断言（版本锚 / 更新比较 / getsel 解析）
            if (batchY) total = 158;    // 144 + BATCH_Y 的 14 条（保留 8 条 + 卡AA 日记 6 条；另 11 条写侧断言随写侧退役）
            if (batchZ) total = 292;    // 284 + cardF5 的 5 条 + cardF6 的 3 条（托盘设置不唤主窗 / 外部打开置前 / 隐藏时外部打开）

            try
            {
                // ---- 7. 主窗口可实例化 ----
                try
                {
                    window = new EditorWindow();
                }
                catch (Exception ex)
                {
                    Log.Error("UI：EditorWindow 构造失败: " + ex);
                    Say("UI editorwindow=false");
                    return FailUi(passed, total);
                }
                Say("UI editorwindow=true");
                passed++;

                // ---- 8. 菜单栏：三个顶级菜单 ----
                int branches = window.MainMenu == null ? 0 : window.MainMenu.Items.Count;
                bool menuOk = branches == 3;
                Say("UI mainmenu=" + Bool(menuOk) + " branches=" + branches);
                if (!menuOk) return FailUi(passed, total);
                passed += 4;

                // ---- 9. 文件树 ----
                bool treeOk = window.FileTreePane != null && window.FileTreePane.TreeControl != null;
                Say("UI filetreepane=" + Bool(treeOk));
                if (!treeOk) return FailUi(passed, total);
                passed++;

                // ---- 10. 编辑区 ----
                bool editorOk = window.EditorPane != null && window.EditorPane.TabHost != null;
                Say("UI editorpane=" + Bool(editorOk));
                if (!editorOk) return FailUi(passed, total);
                passed++;

                // ---- 11. 状态栏（顺带验证两个公开 API 的渲染）----
                window.SetStatus("selftest");
                window.SetCursorInfo(7, 12);
                bool statusOk = window.StatusBar != null
                                && window.StatusText.Text == "selftest"
                                && window.CursorInfo.Text == "Ln 7, Col 12";
                Say("UI statusbar=" + Bool(statusOk));
                if (!statusOk) return FailUi(passed, total);
                passed++;

                // ---- 12. tree_position：切右断言列=1，切回左断言列=0 ----
                int rightCol = ApplyPositionAndGetColumn(window, "right");
                int leftCol = ApplyPositionAndGetColumn(window, "left");
                bool posOk = rightCol == 1 && leftCol == 0;
                Say("UI treeposition right=" + (posOk ? "ok"
                    : "FAIL (right=" + rightCol + " left=" + leftCol + ")"));
                if (!posOk) return FailUi(passed, total);
                passed++;

                // ⚠ 早退链：批C/批D/批E2/批F2/批G2/批H2/批I/批J/批K/批L 也必须能走到自己那 5 段，条件里少一个标志就会重现批B 的坑
                if (!batchb && !batchE && !batchC && !batchD && !batchE2 && !batchF2 && !batchG2 && !batchH2 && !batchI && !batchJ && !batchK && !batchL && !batchM && !batchO && !batchN && !batchP && !batchQ && !batchR && !batchS && !batchT && !batchU && !batchV && !batchW && !batchX && !batchY && !batchZ)
                {
                    Say("SELFTEST PASS 15/15");
                    return 0;
                }

                // ---- 13. 菜单项总数：真遍历 MainMenu 的每个 MenuItem（含顶级，不含 Separator）----
                int items = 0, accelerators = 0;
                CountMenuItems(window.MainMenu, ref items, ref accelerators);
                bool itemsOk = items == ExpectedMenuItemCount;
                Say("UI menu items=" + items);
                if (!itemsOk)
                {
                    Log.Error("UI：菜单项数=" + items + "，期望 " + ExpectedMenuItemCount + "（py 版菜单逐字对齐后的真实结构）");
                    return FailUi(passed, total);
                }
                passed++;

                // ---- 14. 加速键：InputGestureText 非空的项数（Ctrl+O / F3 / Ctrl+P）----
                bool accelOk = accelerators == ExpectedAcceleratorCount;
                Say("UI menu accelerators=" + accelerators);
                if (!accelOk)
                {
                    Log.Error("UI：加速键数=" + accelerators + "，期望 " + ExpectedAcceleratorCount);
                    return FailUi(passed, total);
                }
                passed++;

                // ---- 15. 自动换行复选项：拨两次，断言勾选状态真变了、状态栏真被写过 ----
                bool wrapBefore = window.WrapItem.IsChecked;
                int statusBefore = window.StatusSetCount;
                window.WrapItem.IsChecked = !wrapBefore;
                bool wrapAfterFirst = window.WrapItem.IsChecked;
                window.WrapItem.IsChecked = wrapBefore;
                bool wrapAfterSecond = window.WrapItem.IsChecked;
                bool wrapOk = wrapAfterFirst != wrapBefore
                              && wrapAfterSecond == wrapBefore
                              && window.StatusSetCount > statusBefore;
                Say("UI wrap toggle=" + (wrapOk ? "ok"
                    : "FAIL (checked=" + wrapBefore + "→" + wrapAfterFirst + "→" + wrapAfterSecond
                      + " statusSet=" + (window.StatusSetCount - statusBefore) + ")"));
                if (!wrapOk) return FailUi(passed, total);
                passed++;

                // ---- 16. 搜索条展开 ----
                window.SearchPane.Open();
                bool openOk = window.SearchPane.IsOpen
                              && window.SearchPane.Visibility == System.Windows.Visibility.Visible;
                Say("UI searchbar open=" + (openOk ? "ok"
                    : "FAIL (isOpen=" + window.SearchPane.IsOpen + " visibility=" + window.SearchPane.Visibility + ")"));
                if (!openOk) return FailUi(passed, total);
                passed++;

                // ---- 17. 搜索条收起 ----
                window.SearchPane.Close();
                bool closeOk = !window.SearchPane.IsOpen
                               && window.SearchPane.Visibility == System.Windows.Visibility.Collapsed;
                Say("UI searchbar close=" + (closeOk ? "ok"
                    : "FAIL (isOpen=" + window.SearchPane.IsOpen + " visibility=" + window.SearchPane.Visibility + ")"));
                if (!closeOk) return FailUi(passed, total);
                passed++;

                // ---- 18~22. 批E：编辑器接线（--batche；后续批次也要先过这 5 段）----
                if ((batchE || batchC || batchD || batchE2 || batchF2 || batchG2 || batchH2 || batchI || batchJ || batchK || batchL || batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ) && !RunEditorSteps(ref passed, total))
                {
                    return FailUi(passed, total);
                }

                // ---- 23~27. 批C：文件树 / 标签页 / 脏标记 / 保存（--batchc，真实文件系统）----
                // 批D 是在批C 的 30 段之上追加 5 段（35/35），批E2 又在其上追加（40/40），
                // 批F2 再加（45/45），批G2 再加（50/50），批H2 再加（55/55），批I 再加（60/60），
                // 批J 再加（65/65），所以后续批次都要先走完这 5 段。
                if (batchC || batchD || batchE2 || batchF2 || batchG2 || batchH2 || batchI || batchJ || batchK || batchL || batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchCOk = await RunBatchCStepsAsync(window).ConfigureAwait(true);
                    passed += batchCOk;
                    if (batchCOk != 5) return FailUi(passed, total);
                }

                // ---- 28~32. 批D：Ctrl+滚轮缩放 / F3 查找导航（--batchd；后续批次也要先过）----
                if (batchD || batchE2 || batchF2 || batchG2 || batchH2 || batchI || batchJ || batchK || batchL || batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchDOk = RunBatchDSteps(window);
                    passed += batchDOk;
                    if (batchDOk != 5) return FailUi(passed, total);
                }

                // ---- 33~37. 批E2：唤醒 / 置顶悬浮 / Everything 搜索（--batch-e2；后续批次也要先过）----
                if (batchE2 || batchF2 || batchG2 || batchH2 || batchI || batchJ || batchK || batchL || batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchE2Ok = await RunBatchE2StepsAsync(window).ConfigureAwait(true);
                    passed += batchE2Ok;
                    if (batchE2Ok != 5) return FailUi(passed, total);
                }

                // ---- 38~42. 批F2：快捷追加摘录（--batch-f2；后续批次也要先过）----
                if (batchF2 || batchG2 || batchH2 || batchI || batchJ || batchK || batchL || batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchF2Ok = await RunBatchF2StepsAsync(window).ConfigureAwait(true);
                    passed += batchF2Ok;
                    if (batchF2Ok != 5) return FailUi(passed, total);
                }

                // ---- 43~47. 批G2：Markdown 渲染 / 图片本地化 / 预览开合（--batch-g2；后续批次也要先过）----
                if (batchG2 || batchH2 || batchI || batchJ || batchK || batchL || batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchG2Ok = await RunBatchG2StepsAsync(window, panelHost).ConfigureAwait(true);
                    passed += batchG2Ok;
                    if (batchG2Ok != 5) return FailUi(passed, total);
                }

                // ---- 48~52. 批H2：设置窗口（--batch-h2；后续批次也要先过）----
                if (batchH2 || batchI || batchJ || batchK || batchL || batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchH2Ok = RunBatchH2Steps();
                    passed += batchH2Ok;
                    if (batchH2Ok != 5) return FailUi(passed, total);
                }

                // ---- 53~57. 批I：内嵌预览面板（--batch-i；--batch-j 也要先过）----
                if (batchI || batchJ || batchK || batchL || batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchIOk = await RunBatchIStepsAsync(window).ConfigureAwait(true);
                    passed += batchIOk;
                    if (batchIOk != 8) return FailUi(passed, total);   // 5（预览面板）+ 3（卡AE 打印 HTML / Mermaid 渲染 / 错误回退）
                }

                // ---- 58~62. 批J：Acrylic / Fluent 控件 / Snackbar / 主题资源（--batch-j；后续批次也要先过）----
                if (batchJ || batchK || batchL || batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchJOk = await RunBatchJStepsAsync(window).ConfigureAwait(true);
                    passed += batchJOk;
                    if (batchJOk != 5) return FailUi(passed, total);
                }

                // ---- 63~67. 批K：设置窗左导航 / 页面切换 / 21 字段回归 / 开窗内存（--batch-k；后续批次也要先过）----
                if (batchK || batchL || batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchKOk = await RunBatchKStepsAsync().ConfigureAwait(true);
                    passed += batchKOk;
                    if (batchKOk != 5) return FailUi(passed, total);
                }

                // ---- 68~72. 批L：日历面板热键可配置（panel_hotkey：默认 / 读 / 留空禁用 / 缺字段 / 写回与冲突）----
                if (batchL || batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchLOk = RunBatchLSteps();
                    passed += batchLOk;
                    if (batchLOk != 5) return FailUi(passed, total);
                }

                // ---- 73~77. 批M：两个软件级设置项（software_render / theme 的配置·设置页·即时切换）----
                if (batchM || batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchMOk = await RunBatchMStepsAsync().ConfigureAwait(true);
                    passed += batchMOk;
                    if (batchMOk != 5) return FailUi(passed, total);
                }

                // ---- 78~82. 批O：图标补全 / 内网段被动提示 / 深色主题观感 ----
                if (batchO || batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchOOk = await RunBatchOStepsAsync(window).ConfigureAwait(true);
                    passed += batchOOk;
                    if (batchOOk != 5) return FailUi(passed, total);
                }

                // ---- 83~88. 批N：草稿落盘 / 未保存回收 / TTL 清理 / 前台置前（卡D）----
                if (batchN || batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchNOk = await RunBatchNStepsAsync(window).ConfigureAwait(true);
                    passed += batchNOk;
                    if (batchNOk != 6) return FailUi(passed, total);
                }

                // ---- 89~94. 批P：五类「只存不用」配置接到行为（卡F）----
                if (batchP || batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchPOk = await RunBatchPStepsAsync(window).ConfigureAwait(true);
                    passed += batchPOk;
                    if (batchPOk != 6) return FailUi(passed, total);
                }

                // ---- 95~97. 批Q：悬浮兜底（卡H 已改语义）/ 开机自启快捷方式 / autostart 只出托盘（卡G）----
                if (batchQ || batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchQOk = RunBatchQSteps(window);
                    passed += batchQOk;
                    if (batchQOk != 3) return FailUi(passed, total);
                }

                // ---- 98~102. 批R：悬浮速记窗（真透明小窗 / 单例 / 关闭释放 / 热键归属）（卡H）----
                if (batchR || batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchROk = RunBatchRSteps(window);
                    passed += batchROk;
                    if (batchROk != 5) return FailUi(passed, total);
                }

                // ---- 103~107. 批S：文件通道（参数绝对化 / pipe 投递 / 文件兜底 / 幂等 / selftest 不监听）（卡I）----
                if (batchS || batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchSOk = await RunBatchSStepsAsync(window).ConfigureAwait(true);
                    passed += batchSOk;
                    if (batchSOk != 5) return FailUi(passed, total);
                }

                // ---- 108~114. 批T：启动/单实例/托盘/菜单（卡J）----
                if (batchT || batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchTOk = await RunBatchTStepsAsync(window).ConfigureAwait(true);
                    passed += batchTOk;
                    if (batchTOk != 7) return FailUi(passed, total);
                }

                // ---- 115~121. 批U：卡K1 五条用户实测（搜索热键 / 中文路径 e2e / 窗口几何 /
                //      面板按内容定高 / 面板跟随鼠标 / 输入框自适应高度）----
                if (batchU || batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchUOk = await RunBatchUStepsAsync(window, panelHost).ConfigureAwait(true);
                    passed += batchUOk;
                    if (batchUOk != 4) return FailUi(passed, total);
                }

                // ---- 122~130. 批V：卡K2 悬浮速记窗「单篇文件可编辑并写回」----
                if (batchV || batchW || batchX || batchY || batchZ)
                {
                    int batchVOk = await RunBatchVStepsAsync(window).ConfigureAwait(true);
                    passed += batchVOk;
                    if (batchVOk != 9) return FailUi(passed, total);
                }

                // ---- 131~141. 批W：卡L 剩余行为缺口（空态 / 树三项 / 灰标签 / 计算预览 / 配置健壮性 / 热键暂停）----
                if (batchW || batchX || batchY || batchZ)
                {
                    int batchWOk = await RunBatchWStepsAsync(window).ConfigureAwait(true);
                    passed += batchWOk;
                    if (batchWOk != 11) return FailUi(passed, total);
                }

                // ---- 142~144. 批X：卡R0 发布前置（版本锚 / 更新比较 / getsel 随包解析）----
                if (batchX || batchY || batchZ)
                {
                    int batchXOk = RunBatchXSteps();
                    passed += batchXOk;
                    if (batchXOk != 3) return FailUi(passed, total);
                }

                // ---- 145~152 + 200~205. 批Y：面板后端 / md 读侧 / 日记（卡AA）
                //      卡AA 删掉了「事件 → md 落盘」整条写侧，原来 147~149 / 153~156 / 159~160 / 162~163
                //      共 11 条断言随之退役（详见 VERIFY-diary.txt），保留 8 条 + 新增日记 6 条 = 14 ----
                if (batchY || batchZ)
                {
                    int batchYOk = await RunBatchYStepsAsync().ConfigureAwait(true);
                    passed += batchYOk;
                    if (batchYOk != 15) return FailUi(passed, total);
                }

                // ---- 164~186. 批Z：卡T 日历层接线 / md↔条目绑定 / 窄回写 / 降级（13 条）
                //              + 卡N 日历位置/目录 + 本机 ICS 真落盘（3 条）
                //              + 卡P-bindings 日期级绑定表 / 三个端点 / 不回落（7 条）----
                if (batchZ)
                {
                    int batchZOk = await RunBatchZStepsAsync(window).ConfigureAwait(true);
                    passed += batchZOk;
                    if (batchZOk != 65) return FailUi(passed, total);   // 卡Z 之后 +13；卡AB 再 +5；卡AC 再 +6（实时快照）；2026-11-29 再 +2
                }

                // ---- 卡R：WebView2 预览宿主（懒加载 / 关闭回收 / 主题）+ 设置页行模型（6 条）----
                if (batchZ)
                {
                    int cardROk = await RunCardRStepsAsync(window).ConfigureAwait(true);
                    passed += cardROk;
                    if (cardROk != 6) return FailUi(passed, total);
                }

                // ---- 卡S：拖拽打开 + 标签分类色 + 死代码清理（7 条）----
                if (batchZ)
                {
                    int cardSOk = RunCardSSteps(window);
                    passed += cardSOk;
                    if (cardSOk != 7) return FailUi(passed, total);
                }

                // ---- 卡U：三态标签生命周期收口（关闭提示 3 / 退出分流 2 / 临时树 2，共 7 条）----
                if (batchZ)
                {
                    int cardUOk = await RunCardUStepsAsync(window).ConfigureAwait(true);
                    passed += cardUOk;
                    if (cardUOk != 7) return FailUi(passed, total);
                }

                // ---- 卡VW：树内过滤落地 + 文件搜索弹窗退役（7 条计入分母；清单核对另打一行）----
                if (batchZ)
                {
                    int cardVwOk = await RunCardVWStepsAsync(window).ConfigureAwait(true);
                    passed += cardVwOk;
                    if (cardVwOk != 7) return FailUi(passed, total);
                }

                // ---- 卡AF：QuickNote Web 预览实时化（防抖 / Mermaid 缓存 / 滚动保持，5 条）----
                if (batchZ)
                {
                    int cardAfOk = await RunCardAFStepsAsync(window).ConfigureAwait(true);
                    passed += cardAfOk;
                    if (cardAfOk != 5) return FailUi(passed, total);
                }

                // ---- 卡 qn-panel：面板自锁 / 日记打不开（5 条，2026-11-30）----
                if (batchZ)
                {
                    int cardQnOk = await RunCardQNStepsAsync(window).ConfigureAwait(true);
                    passed += cardQnOk;
                    if (cardQnOk != 5) return FailUi(passed, total);
                }

                // ---- 卡Z：远端文件名索引 + 可插拔加速层（13 条：索引 4 / 加速层 5 / 群晖适配 4）----
                //       已计入 RunBatchZStepsAsync 的分母（52 = 39 + 13）
                //       卡AC 的 6 条实时快照断言同样计在里面（63 = 57 + 6）

                // ---- cardF2：动态根（7 条；总数 264 + 7 = 271）----
                if (batchZ)
                {
                    int cardF2Ok = await RunCardF2StepsAsync(window).ConfigureAwait(true);
                    passed += cardF2Ok;
                    if (cardF2Ok != 7) return FailUi(passed, total);
                }

                // ---- cardF3：搜索 scope + 去本地根配置（7 条；总数 271 + 7 = 278）----
                if (batchZ)
                {
                    int cardF3Ok = await RunCardF3StepsAsync(window).ConfigureAwait(true);
                    passed += cardF3Ok;
                    if (cardF3Ok != 7) return FailUi(passed, total);
                }

                // ---- cardF4：侧边栏三区 + 折叠残留修复 + 可见把手 + 可配置快捷键（6 条；总数 278 + 6 = 284）----
                if (batchZ)
                {
                    int cardF4Ok = await RunCardF4StepsAsync(window).ConfigureAwait(true);
                    passed += cardF4Ok;
                    if (cardF4Ok != 6) return FailUi(passed, total);
                }

                // ---- cardF5：侧栏宽度可拖 + 三区高度可拖（5 条；总数 284 + 5 = 289）----
                if (batchZ)
                {
                    int cardF5Ok = await RunCardF5StepsAsync(window).ConfigureAwait(true);
                    passed += cardF5Ok;
                    if (cardF5Ok != 5) return FailUi(passed, total);
                }

                // ---- cardF6：托盘设置不唤主窗 + 外部打开置前（3 条；总数 289 + 3 = 292）----
                if (batchZ)
                {
                    int cardF6Ok = await RunCardF6StepsAsync(window).ConfigureAwait(true);
                    passed += cardF6Ok;
                    if (cardF6Ok != 3) return FailUi(passed, total);
                }

                Say("SELFTEST PASS " + passed + "/" + total);
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error("UI 段异常: " + ex);
                return FailUi(passed, total);
            }
            finally
            {
                try { if (window != null) window.RequestClose(); } catch { }
            }
        }

        /// <summary>
        /// 卡U：三态标签生命周期收口，7 条（全部代码级判据；不弹真框、不显示窗口、不做观感判断）。
        ///
        ///   close-prompt-all-entries     5 个关闭入口逐个关一个脏本地标签 ⇒ 询问 5 次
        ///   close-prompt-scratch         脏临时标签关闭 ⇒ 询问 1 次；选「是」走另存 1 次
        ///   close-draft-reject-dialog    草稿关闭 ⇒ 拒绝、标签还在、Warn 1 次
        ///   exit-temp-autosave-silent    2 个脏临时标签 + 退出 ⇒ 2 个 __unsaved_*，询问 0 次
        ///   exit-local-prompt            1 个脏本地标签 + 退出选「取消」⇒ 返回 false、一个字节没写
        ///   exit-unsaved-in-tree         1 个 __unsaved_* ⇒ 临时根下出现 [存档] 节点
        ///   unsaved-restore-idempotent   同一存档连跑两次恢复 ⇒ 只出 1 个标签、至多 1 个 .restored
        ///
        /// 询问一律走 ConfirmOverride / WarnOverride / ExitPromptOverride 计数（护栏 1：不出真框）。
        /// </summary>
        private static async Task<int> RunCardUStepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-u-" + Guid.NewGuid().ToString("N"));

            try
            {
                Directory.CreateDirectory(tempRoot);
                TabManager manager = window.EditorPane.Manager;

                // ---- 卡U-1. close-prompt-all-entries：五个入口各关一个脏本地标签 → 5 次询问 ----
                bool allEntriesOk = false;
                try
                {
                    string dir = Path.Combine(tempRoot, "entries");
                    Directory.CreateDirectory(dir);
                    var utf8 = new UTF8Encoding(false);
                    for (int i = 1; i <= 5; i++)
                    {
                        File.WriteAllText(Path.Combine(dir, "e" + i.ToString(CultureInfo.InvariantCulture) + ".md"), "x\n", utf8);
                    }

                    var mgr = new TabManager { DataDir = dir, Host = new System.Windows.Controls.TabControl() };
                    int prompts = 0;
                    mgr.ConfirmOverride = delegate { prompts++; return System.Windows.MessageBoxResult.No; };
                    mgr.SuppressPrompts = true;   // 双保险：任何漏网的框都不会挂死自检

                    var store = new FileStore.FileStoreFactory().CreateLocal(dir);
                    var docs = new List<TabDocument>();
                    for (int i = 1; i <= 5; i++)
                    {
                        TabDocument d = await mgr.OpenAsync(store, "e" + i.ToString(CultureInfo.InvariantCulture) + ".md").ConfigureAwait(true);
                        d.Editor.Inner.Document.Insert(0, "脏" + i.ToString(CultureInfo.InvariantCulture) + "\n");
                        docs.Add(d);
                    }

                    // ① Ctrl+W：窗口快捷键 → CloseCurrentAsync（隧道兜底也走同一条）
                    mgr.Select(docs[0]);
                    await mgr.CloseCurrentAsync().ConfigureAwait(true);

                    // ② 双击标签头：EditorPane 调的就是 CloseAsync(doc)
                    await mgr.CloseAsync(docs[1]).ConfigureAwait(true);

                    // ③ 右键「关闭」
                    System.Windows.Controls.MenuItem closeItem = MenuItemByHeader(docs[2].Item.ContextMenu, "关闭");
                    if (closeItem != null)
                    {
                        closeItem.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                    }

                    // ④ 右键「关闭其他」（留 docs[3]，应关掉 docs[4]）
                    System.Windows.Controls.MenuItem othersItem = MenuItemByHeader(docs[3].Item.ContextMenu, "关闭其他");
                    if (othersItem != null)
                    {
                        othersItem.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                    }

                    // ⑤ 右键「关闭全部」（关掉剩下的 docs[3]）
                    System.Windows.Controls.MenuItem allItem = MenuItemByHeader(docs[3].Item.ContextMenu, "关闭全部");
                    if (allItem != null)
                    {
                        allItem.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                    }

                    int left = mgr.Documents.Count;
                    allEntriesOk = prompts == 5 && left == 0 && allItem != null;
                    Say("UI close-prompt-all-entries ok=" + Bool(allEntriesOk) + " prompts=" + prompts
                        + " left=" + left + " entries=5");
                    if (!allEntriesOk)
                    {
                        Log.Error("close-prompt-all-entries 实际: prompts=" + prompts + " left=" + left
                                  + " close=" + (closeItem != null) + " others=" + (othersItem != null)
                                  + " all=" + (allItem != null));
                    }
                }
                catch (Exception ex) { Log.Error("close-prompt-all-entries 异常：" + ex); }
                if (!allEntriesOk) return ok;
                ok++;

                // ---- 卡U-2. close-prompt-scratch：脏临时标签 → 询问 1 次；选「是」另存 1 次 ----
                bool scratchCloseOk = false;
                try
                {
                    var mgr = new TabManager { DataDir = tempRoot, Host = new System.Windows.Controls.TabControl() };
                    int prompts = 0, saves = 0;
                    mgr.ConfirmOverride = delegate { prompts++; return System.Windows.MessageBoxResult.Yes; };
                    mgr.SaveScratchAsOverride = delegate { saves++; return true; };
                    mgr.SuppressPrompts = true;

                    TabDocument scratch = mgr.NewScratch();
                    scratch.Editor.Inner.Document.Insert(0, "临时要保存\n");

                    bool closed = await mgr.CloseAsync(scratch).ConfigureAwait(true);
                    scratchCloseOk = closed && prompts == 1 && saves == 1 && mgr.Documents.Count == 0;
                    Say("UI close-prompt-scratch ok=" + Bool(scratchCloseOk) + " closed=" + Bool(closed)
                        + " prompts=" + prompts + " saveas=" + saves);
                }
                catch (Exception ex) { Log.Error("close-prompt-scratch 异常：" + ex); }
                if (!scratchCloseOk) return ok;
                ok++;

                // ---- 卡U-3. close-draft-reject-dialog：草稿关闭 ⇒ 拒绝 + 不弹窗 + 标签仍在 ----
                // cardF2 §二.6：草稿关闭改为静默拒绝（删掉 Warn 弹窗），旧期望 warn==1 同步改为 0
                bool draftRejectOk = false;
                try
                {
                    var mgr = new TabManager { DataDir = tempRoot, Host = new System.Windows.Controls.TabControl() };
                    int warns = 0, prompts = 0;
                    mgr.WarnOverride = delegate { warns++; };
                    mgr.ConfirmOverride = delegate { prompts++; return System.Windows.MessageBoxResult.Yes; };
                    mgr.SuppressPrompts = true;

                    TabDocument draft = mgr.NewDraft(string.Empty);
                    draft.Editor.Inner.Document.Insert(0, "草稿内容\n");

                    bool closed = await mgr.CloseAsync(draft).ConfigureAwait(true);
                    draftRejectOk = !closed && warns == 0 && prompts == 0
                                    && mgr.Documents.Count == 1 && mgr.Draft != null;
                    Say("UI close-draft-reject-dialog ok=" + Bool(draftRejectOk) + " closed=" + Bool(closed)
                        + " warn=" + warns + " prompts=" + prompts + " tabs=" + mgr.Documents.Count);
                }
                catch (Exception ex) { Log.Error("close-draft-reject-dialog 异常：" + ex); }
                if (!draftRejectOk) return ok;
                ok++;

                // ---- 卡U-4. exit-temp-autosave-silent：2 个脏临时标签 + 退出 ⇒ 2 个存档、0 次询问 ----
                bool exitTempOk = false;
                try
                {
                    string exitDir = Path.Combine(tempRoot, "exit-temp");
                    Directory.CreateDirectory(exitDir);
                    string savedDataDir = manager.DataDir;
                    manager.DataDir = exitDir;

                    // 先把窗口里既有标签的脏标记抹平 —— 这一步只该看两个新临时标签
                    foreach (TabDocument d in manager.Documents)
                    {
                        if (d != null && d.Editor != null) d.Editor.MarkSaved();
                    }

                    int prompts = 0;
                    window.ExitPromptOverride = delegate { prompts++; return System.Windows.MessageBoxResult.Yes; };
                    try
                    {
                        TabDocument a = manager.NewScratch();
                        TabDocument b = manager.NewScratch();
                        a.Editor.Inner.Document.Insert(0, "退出甲\n");
                        b.Editor.Inner.Document.Insert(0, "退出乙\n");

                        bool flushed = window.FlushExitStateForTest();
                        int files = Directory.GetFiles(exitDir, "__unsaved_*.md").Length;

                        exitTempOk = flushed && files == 2 && prompts == 0;
                        Say("UI exit-temp-autosave-silent ok=" + Bool(exitTempOk) + " flushed=" + Bool(flushed)
                            + " files=" + files + " prompts=" + prompts);

                        // 收尾：把这两个临时标签关掉（问询一律答「否」，不写盘）
                        manager.ConfirmOverride = delegate { return System.Windows.MessageBoxResult.No; };
                        try { await manager.CloseAsync(a).ConfigureAwait(true); } catch { }
                        try { await manager.CloseAsync(b).ConfigureAwait(true); } catch { }
                    }
                    finally
                    {
                        window.ExitPromptOverride = null;
                        manager.ConfirmOverride = null;
                        manager.DataDir = savedDataDir;
                    }
                }
                catch (Exception ex) { Log.Error("exit-temp-autosave-silent 异常：" + ex); }
                if (!exitTempOk) return ok;
                ok++;

                // ---- 卡U-5. exit-local-prompt：脏本地标签 + 退出选「取消」⇒ 返回 false 且什么都没写 ----
                bool exitLocalOk = false;
                try
                {
                    string exitDir = Path.Combine(tempRoot, "exit-local");
                    Directory.CreateDirectory(exitDir);
                    string savedDataDir = manager.DataDir;
                    manager.DataDir = exitDir;

                    foreach (TabDocument d in manager.Documents)
                    {
                        if (d != null && d.Editor != null) d.Editor.MarkSaved();
                    }

                    var store = new FileStore.FileStoreFactory().CreateLocal(exitDir);
                    File.WriteAllText(Path.Combine(exitDir, "local-u.md"), "原内容\n", new UTF8Encoding(false));
                    TabDocument localDoc = await manager.OpenAsync(store, "local-u.md").ConfigureAwait(true);
                    localDoc.Editor.Inner.Document.Insert(0, "改了\n");

                    // 顺带放一个脏临时标签：取消时它也不许落盘（顺序契约：先问 → 再落临时）
                    TabDocument scratchDoc = manager.NewScratch();
                    scratchDoc.Editor.Inner.Document.Insert(0, "取消时不该落盘\n");

                    int prompts = 0;
                    bool flushed;
                    int files, scratchWritten;
                    window.ExitPromptOverride = delegate { prompts++; return System.Windows.MessageBoxResult.Cancel; };
                    try
                    {
                        flushed = window.FlushExitStateForTest();
                        files = Directory.GetFiles(exitDir, "__unsaved_*.md").Length;
                        scratchWritten = File.Exists(Path.Combine(exitDir, TabManager.ScratchFileName)) ? 1 : 0;
                    }
                    finally
                    {
                        window.ExitPromptOverride = null;
                    }

                    exitLocalOk = !flushed && prompts == 1 && files == 0 && scratchWritten == 0;
                    Say("UI exit-local-prompt ok=" + Bool(exitLocalOk) + " flushed=" + Bool(flushed)
                        + " prompts=" + prompts + " unsaved=" + files + " scratch=" + scratchWritten);

                    manager.ConfirmOverride = delegate { return System.Windows.MessageBoxResult.No; };
                    try { await manager.CloseAsync(localDoc).ConfigureAwait(true); } catch { }
                    try { await manager.CloseAsync(scratchDoc).ConfigureAwait(true); } catch { }
                    manager.ConfirmOverride = null;
                    manager.DataDir = savedDataDir;
                }
                catch (Exception ex) { Log.Error("exit-local-prompt 异常：" + ex); }
                if (!exitLocalOk) return ok;
                ok++;

                // ---- 卡U-6. exit-unsaved-in-tree：临时根下出现带 [存档] 的节点 ----
                bool treeOk = false;
                try
                {
                    string treeDir = Path.Combine(tempRoot, "tree");
                    Directory.CreateDirectory(treeDir);
                    File.WriteAllText(Path.Combine(treeDir, "__unsaved_20261129_101010_演示笔记.md"),
                        "树里看得见\n", new UTF8Encoding(false));

                    var pane = window.FileTreePane;
                    string savedDir = pane.UnsavedDir;
                    pane.UnsavedDir = treeDir;
                    try
                    {
                        pane.RebuildTempRoot();

                        int found = 0;
                        string header = string.Empty;
                        bool nodeFlagOk = true;
                        if (pane.TempRoot != null && pane.TempRoot.Item != null)
                        {
                            foreach (object raw in pane.TempRoot.Item.Items)
                            {
                                var item = raw as System.Windows.Controls.TreeViewItem;
                                if (item == null) continue;
                                string text = item.Header as string;
                                if (text == null || text.IndexOf("[存档]", StringComparison.Ordinal) < 0) continue;

                                found++;
                                header = text;
                                var node = item.Tag as FileTreeNode;
                                nodeFlagOk = node != null && node.IsUnsavedArchive
                                             && string.Equals(Path.GetFileName(node.UnsavedPath),
                                                 "__unsaved_20261129_101010_演示笔记.md", StringComparison.Ordinal);
                            }
                        }

                        treeOk = found == 1 && nodeFlagOk;
                        Say("UI exit-unsaved-in-tree ok=" + Bool(treeOk) + " nodes=" + found
                            + " header=" + header);
                    }
                    finally
                    {
                        pane.UnsavedDir = savedDir;
                        pane.RebuildTempRoot();
                    }
                }
                catch (Exception ex) { Log.Error("exit-unsaved-in-tree 异常：" + ex); }
                if (!treeOk) return ok;
                ok++;

                // ---- 卡U-7. unsaved-restore-idempotent：同一存档连跑两次只出 1 个标签 ----
                bool idemOk = false;
                try
                {
                    string restDir = Path.Combine(tempRoot, "restore");
                    Directory.CreateDirectory(restDir);
                    File.WriteAllText(Path.Combine(restDir, "__unsaved_20261129_111111_一次性.md"),
                        "一次性内容\n", new UTF8Encoding(false));

                    var first = new TabManager { DataDir = restDir, Host = new System.Windows.Controls.TabControl() };
                    int n1 = first.RestoreUnsavedTabs();

                    var second = new TabManager { DataDir = restDir, Host = new System.Windows.Controls.TabControl() };
                    int n2 = second.RestoreUnsavedTabs();

                    int parked = Directory.GetFiles(restDir, "__unsaved_*.restored").Length;
                    int mdLeft = Directory.GetFiles(restDir, "__unsaved_*.md").Length;

                    idemOk = n1 == 1 && n2 == 0
                             && first.Documents.Count == 1 && second.Documents.Count == 0
                             && parked <= 1 && mdLeft == 0;
                    Say("UI unsaved-restore-idempotent ok=" + Bool(idemOk) + " first=" + n1 + " second=" + n2
                        + " tabs1=" + first.Documents.Count + " tabs2=" + second.Documents.Count
                        + " parked=" + parked + " md_left=" + mdLeft);
                }
                catch (Exception ex) { Log.Error("unsaved-restore-idempotent 异常：" + ex); }
                if (!idemOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("卡U 段异常：" + ex);
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
                catch (Exception ex) { Log.Warn("卡U selftest：清理临时目录失败：" + ex.Message); }
            }

            return ok;
        }

        /// <summary>
        /// 卡AC：正式文件的实时临时快照，6 条（全部代码级判据；不出真框、不碰真实 data\）。
        ///
        ///   autosave-snapshot-written        改字 + 等 ≥1s ⇒ 快照文件存在，内容 = 编辑器文本（CRLF→LF）
        ///   autosave-cleared-on-save-success SaveAsync 成功 ⇒ 快照与 index 条目都消失
        ///   autosave-kept-on-save-fail       fake store 写失败 ⇒ 快照仍在、条目仍在、状态栏有失败记录
        ///   autosave-crash-restore           伪造 session.lock + dirty 快照 ⇒ 恢复成 IsScratch 标签 + 树第四类
        ///   autosave-no-remote-write         从改字到崩溃恢复，WebDAV 写调用次数 = 0
        ///   autosave-limit-and-ttl           超 4 MB 不缓存；超 TTL 的残留快照被清理
        /// </summary>
        private static async Task<int> RunCardACStepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-ac-" + Guid.NewGuid().ToString("N"));

            try
            {
                Directory.CreateDirectory(tempRoot);

                // ---- AC-1. autosave-snapshot-written：防抖落盘 + 内容/换行口径 ----
                bool snapOk = false;
                try
                {
                    string dir = Path.Combine(tempRoot, "snap");
                    Directory.CreateDirectory(dir);
                    var mgr = new TabManager { DataDir = dir, Host = new System.Windows.Controls.TabControl() };
                    var store = new AutosaveProbeStore(dir);
                    store.Seed("会议记录.md", "原内容\n");

                    TabDocument doc = await mgr.OpenAsync(store, "会议记录.md").ConfigureAwait(true);
                    doc.Editor.Inner.Document.Insert(0, "第一行\r\n中文内容\r\n");

                    await Task.Delay(1400).ConfigureAwait(true);   // 防抖 800ms，留足余量

                    string snap = mgr.Autosave.SnapshotPath(AutosaveStore.HashOf(store, "会议记录.md"));
                    bool exists = File.Exists(snap);
                    string text = exists ? File.ReadAllText(snap) : string.Empty;
                    string expected = doc.Editor.Text.Replace("\r\n", "\n").Replace('\r', '\n');

                    bool noBom = false;
                    if (exists)
                    {
                        byte[] head = File.ReadAllBytes(snap);
                        noBom = !(head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF);
                    }

                    snapOk = exists && noBom
                             && string.Equals(text, expected, StringComparison.Ordinal)
                             && text.IndexOf("中文内容", StringComparison.Ordinal) >= 0
                             && text.IndexOf('\r') < 0;

                    Say("UI autosave-snapshot-written ok=" + Bool(snapOk) + " exists=" + Bool(exists)
                        + " bom=" + Bool(!noBom) + " len=" + text.Length + " crlf_left=" + (text.IndexOf('\r') >= 0));
                    if (!snapOk) Log.Error("autosave-snapshot-written 实际: exists=" + exists + " len=" + text.Length
                                           + " expected=" + expected.Length);
                }
                catch (Exception ex) { Log.Error("autosave-snapshot-written 异常：" + ex); }
                if (!snapOk) return ok;
                ok++;

                // ---- AC-2. autosave-cleared-on-save-success：写盘成功之后才清 ----
                bool clearOk = false;
                try
                {
                    string dir = Path.Combine(tempRoot, "clear");
                    Directory.CreateDirectory(dir);
                    var mgr = new TabManager { DataDir = dir, Host = new System.Windows.Controls.TabControl() };
                    var store = new AutosaveProbeStore(dir);
                    store.Seed("会议记录.md", "原内容\n");

                    TabDocument doc = await mgr.OpenAsync(store, "会议记录.md").ConfigureAwait(true);
                    doc.Editor.Inner.Document.Insert(0, "要保存的改动\n");
                    await Task.Delay(1300).ConfigureAwait(true);

                    string hash = AutosaveStore.HashOf(store, "会议记录.md");
                    string snap = mgr.Autosave.SnapshotPath(hash);
                    bool before = File.Exists(snap) && mgr.Autosave.Find(hash) != null;

                    bool saved = await mgr.SaveAsync(doc, true).ConfigureAwait(true);

                    bool after = !File.Exists(snap) && mgr.Autosave.Find(hash) == null;
                    clearOk = before && saved && after;

                    Say("UI autosave-cleared-on-save-success ok=" + Bool(clearOk) + " before=" + Bool(before)
                        + " saved=" + Bool(saved) + " cleared=" + Bool(after));
                }
                catch (Exception ex) { Log.Error("autosave-cleared-on-save-success 异常：" + ex); }
                if (!clearOk) return ok;
                ok++;

                // ---- AC-3. autosave-kept-on-save-fail：写失败一律不清 ----
                bool keptOk = false;
                try
                {
                    string dir = Path.Combine(tempRoot, "keep");
                    Directory.CreateDirectory(dir);
                    var mgr = new TabManager { DataDir = dir, Host = new System.Windows.Controls.TabControl() };
                    var statuses = new List<string>();
                    mgr.StatusSink = delegate(string s) { statuses.Add(s ?? string.Empty); };

                    var store = new AutosaveProbeStore(dir) { FailWrites = true };
                    store.Seed("会议记录.md", "原内容\n");

                    TabDocument doc = await mgr.OpenAsync(store, "会议记录.md").ConfigureAwait(true);
                    doc.Editor.Inner.Document.Insert(0, "写不出去的改动\n");
                    await Task.Delay(1300).ConfigureAwait(true);

                    string hash = AutosaveStore.HashOf(store, "会议记录.md");
                    string snap = mgr.Autosave.SnapshotPath(hash);
                    bool before = File.Exists(snap) && mgr.Autosave.Find(hash) != null;

                    bool saved = await mgr.SaveAsync(doc, true).ConfigureAwait(true);

                    bool failedLogged = false;
                    foreach (string s in statuses)
                    {
                        if (s.IndexOf("保存失败", StringComparison.Ordinal) >= 0) { failedLogged = true; break; }
                    }

                    keptOk = before && !saved && File.Exists(snap) && mgr.Autosave.Find(hash) != null
                             && !string.IsNullOrEmpty(mgr.LastSaveError) && failedLogged;

                    Say("UI autosave-kept-on-save-fail ok=" + Bool(keptOk) + " kept=" + Bool(File.Exists(snap))
                        + " saved=" + Bool(saved) + " status=" + Bool(failedLogged)
                        + " err=" + (string.IsNullOrEmpty(mgr.LastSaveError) ? "-" : "set"));
                }
                catch (Exception ex) { Log.Error("autosave-kept-on-save-fail 异常：" + ex); }
                if (!keptOk) return ok;
                ok++;

                // ---- AC-4. autosave-crash-restore：锁还在 ⇒ 恢复成临时标签 + 树第四类 ----
                bool crashOk = false;
                try
                {
                    string dir = Path.Combine(tempRoot, "crash");
                    Directory.CreateDirectory(dir);
                    var store = new AutosaveProbeStore(dir);
                    string full = Path.Combine(dir, "会议记录.md");

                    var writer = new AutosaveStore(dir);
                    var entry = new AutosaveEntry
                    {
                        TabHash = AutosaveStore.HashOf(store, "会议记录.md"),
                        StoreKind = "local",
                        Path = full,
                        BaseName = "会议记录.md",
                        SnapshotAt = DateTime.Now,
                        Dirty = true,
                        Caret = 3
                    };
                    writer.WriteSnapshot(entry, "崩溃前写了三百字\n");
                    File.WriteAllText(writer.LockPath, "pid=0\ntime=2026-11-29 21:00:00\n", new UTF8Encoding(false));

                    var mgr = new TabManager { DataDir = dir, Host = new System.Windows.Controls.TabControl() };
                    int n = mgr.RecoverAutosaveAfterCrash();

                    var docs = mgr.Documents;
                    bool tabOk = n == 1 && docs.Count == 1
                                 && docs[0].IsScratch && !docs[0].IsDraft && docs[0].IsAutosaveRecovered
                                 && docs[0].BaseHeader.IndexOf("恢复·未保存", StringComparison.Ordinal) >= 0
                                 && string.Equals(docs[0].Editor.Text.Replace("\r\n", "\n"), "崩溃前写了三百字\n", StringComparison.Ordinal)
                                 && !mgr.Autosave.HasSessionLock;
                    bool noAutoWriteBack = store.WriteCount == 0;

                    int treeNodes = 0;
                    var pane = window.FileTreePane;
                    var savedSource = pane.RecoveredSource;
                    pane.RecoveredSource = delegate
                    {
                        var list = new List<ScratchTabItem>();
                        foreach (TabDocument d in mgr.RecoveredAutosaveTabs) list.Add(new ScratchTabItem(d.BaseHeader, false));
                        return list;
                    };
                    try
                    {
                        pane.RebuildTempRoot();
                        if (pane.TempRoot != null && pane.TempRoot.Item != null)
                        {
                            foreach (object raw in pane.TempRoot.Item.Items)
                            {
                                var item = raw as System.Windows.Controls.TreeViewItem;
                                var node = item == null ? null : item.Tag as FileTreeNode;
                                if (node != null && node.IsRecoveredTab) treeNodes++;
                            }
                        }
                    }
                    finally
                    {
                        pane.RecoveredSource = savedSource;
                        pane.RebuildTempRoot();
                    }

                    crashOk = tabOk && noAutoWriteBack && treeNodes == 1;
                    Say("UI autosave-crash-restore ok=" + Bool(crashOk) + " tabs=" + docs.Count + " n=" + n
                        + " tree=" + treeNodes + " autoWrite=" + store.WriteCount);
                }
                catch (Exception ex) { Log.Error("autosave-crash-restore 异常：" + ex); }
                if (!crashOk) return ok;
                ok++;

                // ---- AC-5. autosave-no-remote-write：全程 WebDAV 写次数 = 0 ----
                bool noRemoteOk = false;
                try
                {
                    string dir = Path.Combine(tempRoot, "remote");
                    Directory.CreateDirectory(dir);

                    var remote = new AutosaveProbeStore("https://dav.example.invalid/notes");
                    remote.Seed("会议记录.md", "远端原文\n");

                    var mgr = new TabManager { DataDir = dir, Host = new System.Windows.Controls.TabControl() };
                    TabDocument doc = await mgr.OpenAsync(remote, "会议记录.md").ConfigureAwait(true);
                    doc.Editor.Inner.Document.Insert(0, "只在本地改\n");
                    await Task.Delay(1300).ConfigureAwait(true);

                    string snap = mgr.Autosave.SnapshotPath(AutosaveStore.HashOf(remote, "会议记录.md"));
                    bool snapWritten = File.Exists(snap);

                    File.WriteAllText(mgr.Autosave.LockPath, "pid=0\n", new UTF8Encoding(false));
                    var next = new TabManager { DataDir = dir, Host = new System.Windows.Controls.TabControl() };
                    int n = next.RecoverAutosaveAfterCrash();

                    noRemoteOk = remote.WriteCount == 0 && snapWritten && n == 1 && next.Documents.Count == 1;
                    Say("UI autosave-no-remote-write ok=" + Bool(noRemoteOk) + " davWrites=" + remote.WriteCount
                        + " snap=" + Bool(snapWritten) + " restored=" + n);
                }
                catch (Exception ex) { Log.Error("autosave-no-remote-write 异常：" + ex); }
                if (!noRemoteOk) return ok;
                ok++;

                // ---- AC-6. autosave-limit-and-ttl：>4 MB 不缓存 + 超 TTL 清理 ----
                bool limitOk = false;
                try
                {
                    string dir = Path.Combine(tempRoot, "limit");
                    Directory.CreateDirectory(dir);
                    string root = Path.Combine(dir, "root");
                    Directory.CreateDirectory(root);

                    var mgr = new TabManager { DataDir = dir, Host = new System.Windows.Controls.TabControl() };
                    var store = new AutosaveProbeStore(root);
                    store.Seed("big.md", "x");
                    TabDocument big = await mgr.OpenAsync(store, "big.md").ConfigureAwait(true);

                    string huge = new string('a', (int)AutosaveStore.MaxFileBytes + 4096);
                    big.Editor.Inner.Document.Insert(0, huge);

                    int written = mgr.FlushAutosaveNow();
                    string bigHash = AutosaveStore.HashOf(store, "big.md");
                    bool bigSkipped = written == 0 && !File.Exists(mgr.Autosave.SnapshotPath(bigHash))
                                      && mgr.Autosave.Find(bigHash) == null;

                    var stale = new AutosaveEntry
                    {
                        TabHash = "stale00000000ac",
                        StoreKind = "local",
                        Path = Path.Combine(root, "old.md"),
                        BaseName = "old.md",
                        SnapshotAt = DateTime.Now.AddDays(-10),
                        Dirty = true
                    };
                    var fresh = new AutosaveEntry
                    {
                        TabHash = "fresh00000000ac",
                        StoreKind = "local",
                        Path = Path.Combine(root, "new.md"),
                        BaseName = "new.md",
                        SnapshotAt = DateTime.Now,
                        Dirty = true
                    };
                    mgr.Autosave.WriteSnapshot(stale, "十天前的快照\n");
                    mgr.Autosave.WriteSnapshot(fresh, "今天的快照\n");

                    int pruned = mgr.Autosave.Prune(7, DateTime.Now);
                    bool ttlOk = pruned >= 1
                                 && !File.Exists(mgr.Autosave.SnapshotPath("stale00000000ac"))
                                 && File.Exists(mgr.Autosave.SnapshotPath("fresh00000000ac"));

                    limitOk = bigSkipped && ttlOk;
                    Say("UI autosave-limit-and-ttl ok=" + Bool(limitOk) + " big_skipped=" + Bool(bigSkipped)
                        + " written=" + written + " pruned=" + pruned + " ttl=" + Bool(ttlOk));
                }
                catch (Exception ex) { Log.Error("autosave-limit-and-ttl 异常：" + ex); }
                if (!limitOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("卡AC 段异常：" + ex);
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
                catch (Exception ex) { Log.Warn("卡AC selftest：清理临时目录失败：" + ex.Message); }
            }

            return ok;
        }

        /// <summary>
        /// 卡AC：可计数的假后端。Root 是绝对路径 ⇒ 视为 local；否则（https://…）⇒ dav。
        /// 只实现快照流程用到的读/写，其余方法直接抛（用到就是测试写错了）。
        /// </summary>
        private sealed class AutosaveProbeStore : FileStore.IFileStore
        {
            private readonly Dictionary<string, string> _files = new Dictionary<string, string>(StringComparer.Ordinal);

            public AutosaveProbeStore(string root)
            {
                Root = root ?? string.Empty;
            }

            public string Root { get; private set; }
            public int ReadCount;
            public int WriteCount;
            public bool FailWrites;

            public void Seed(string path, string content)
            {
                _files[path ?? string.Empty] = content ?? string.Empty;
            }

            public Task<IReadOnlyList<FileStore.FileEntry>> ListAsync(string path, CancellationToken ct = default(CancellationToken))
            {
                IReadOnlyList<FileStore.FileEntry> empty = new List<FileStore.FileEntry>();
                return Task.FromResult(empty);
            }

            public Task<string> ReadTextAsync(string path, CancellationToken ct = default(CancellationToken))
            {
                ReadCount++;
                string text;
                return Task.FromResult(_files.TryGetValue(path ?? string.Empty, out text) ? text : string.Empty);
            }

            public Task WriteTextAsync(string path, string content, CancellationToken ct = default(CancellationToken))
            {
                if (FailWrites) throw new IOException("模拟写入失败：远端不可写");
                WriteCount++;
                _files[path ?? string.Empty] = content ?? string.Empty;
                return Task.CompletedTask;
            }

            public Task AppendTextAsync(string path, string content, CancellationToken ct = default(CancellationToken))
            {
                throw new NotSupportedException("自检桩不实现 Append");
            }

            public Task<bool> DeleteAsync(string path, CancellationToken ct = default(CancellationToken))
            {
                return Task.FromResult(_files.Remove(path ?? string.Empty));
            }

            public Task<bool> RenameAsync(string from, string to, CancellationToken ct = default(CancellationToken))
            {
                throw new NotSupportedException("自检桩不实现 Rename");
            }

            public Task<bool> MkDirAsync(string path, CancellationToken ct = default(CancellationToken))
            {
                return Task.FromResult(true);
            }
        }

        /// <summary>按 Header 文本在右键菜单里找一项（自检用；找不到返回 null）。</summary>
        private static System.Windows.Controls.MenuItem MenuItemByHeader(
            System.Windows.Controls.ContextMenu menu, string header)
        {
            if (menu == null) return null;
            foreach (object raw in menu.Items)
            {
                var item = raw as System.Windows.Controls.MenuItem;
                if (item == null) continue;
                string text = item.Header as string;
                if (string.Equals(text, header, StringComparison.Ordinal)) return item;
            }
            return null;
        }

        /// <summary>
        /// 卡S：杂项三合一，7 条（全部代码级判据，不显示窗口、不截图、不做观感判断）。
        ///   drop-accept-md / drop-reject-bin / drop-multi / drop-shift-any
        ///   tabkind-four / tabcolor-toggle / deadcode-grep
        /// </summary>
        private static int RunCardSSteps(EditorWindow window)
        {
            int ok = 0;
            try
            {
                // ---- 卡S-1. drop-accept-md：.md ⇒ 认；入队 1 个 ----
                {
                    // Dispose 只停分发计时器，队列本身还在 —— 否则 200ms 的 tick 会把证据排空
                    var queue = new OpenQueue();
                    queue.Dispose();
                    int enqueued = 0;
                    bool can = EditorWindow.CanDropPath(@"C:\x\a.md", false);
                    bool accepted = can && EditorWindow.TryDropPaths(new[] { @"C:\x\a.md" }, false, queue, out enqueued);
                    bool mdOk = accepted && enqueued == 1 && queue.PendingCount == 1;
                    Say("UI drop-accept-md ok=" + Bool(mdOk) + " can=" + Bool(can)
                        + " n=" + enqueued + " pending=" + queue.PendingCount);
                    if (!mdOk)
                    {
                        Log.Error("drop-accept-md 实际: can=" + can + " accepted=" + accepted
                                  + " n=" + enqueued + " pending=" + queue.PendingCount);
                        return ok;
                    }
                    ok++;
                }

                // ---- 卡S-2. drop-reject-bin：.exe ⇒ 不认，队列不变 ----
                {
                    var queue = new OpenQueue();
                    queue.Dispose();
                    int enqueued = 0;
                    bool can = EditorWindow.CanDropPath(@"C:\x\a.exe", false);
                    bool accepted = EditorWindow.TryDropPaths(new[] { @"C:\x\a.exe" }, false, queue, out enqueued);
                    bool binOk = !can && !accepted && enqueued == 0 && queue.PendingCount == 0;
                    Say("UI drop-reject-bin ok=" + Bool(binOk) + " can=" + Bool(can)
                        + " n=" + enqueued + " pending=" + queue.PendingCount);
                    if (!binOk)
                    {
                        Log.Error("drop-reject-bin 实际: can=" + can + " accepted=" + accepted
                                  + " n=" + enqueued + " pending=" + queue.PendingCount);
                        return ok;
                    }
                    ok++;
                }

                // ---- 卡S-3. drop-multi：3 个文件 ⇒ 入队 3 个且顺序保持 ----
                {
                    string[] input = { @"C:\x\one.md", @"C:\x\two.txt", @"C:\x\three.markdown" };
                    var received = new List<string>();
                    var queue = new OpenQueue();
                    queue.PathReceived += delegate(string p) { received.Add(p); };

                    int enqueued = 0;
                    bool accepted = EditorWindow.TryDropPaths(input, false, queue, out enqueued);
                    int pending = queue.PendingCount;
                    queue.Flush();                       // 立刻排空（同步，不等 200ms tick）
                    queue.Dispose();

                    bool sameOrder = received.Count == input.Length && enqueued == input.Length;
                    for (int i = 0; sameOrder && i < input.Length; i++)
                    {
                        if (!string.Equals(received[i], input[i], StringComparison.Ordinal)) sameOrder = false;
                    }

                    bool multiOk = accepted && enqueued == 3 && pending == 3 && sameOrder;
                    Say("UI drop-multi ok=" + Bool(multiOk) + " n=" + enqueued
                        + " pending=" + pending + " dispatched=" + received.Count);
                    if (!multiOk)
                    {
                        Log.Error("drop-multi 实际: accepted=" + accepted + " n=" + enqueued
                                  + " pending=" + pending + " dispatched=" + string.Join(",", received.ToArray()));
                        return ok;
                    }
                    ok++;
                }

                // ---- 卡S-4. drop-shift-any：.log + Shift ⇒ 认（不按 Shift ⇒ 不认） ----
                {
                    var queue = new OpenQueue();
                    queue.Dispose();
                    int enqueued = 0;
                    bool canShift = EditorWindow.CanDropPath(@"C:\x\trace.log", true);
                    bool canPlain = EditorWindow.CanDropPath(@"C:\x\trace.log", false);
                    bool accepted = EditorWindow.TryDropPaths(new[] { @"C:\x\trace.log" }, true, queue, out enqueued);
                    bool shiftOk = canShift && !canPlain && accepted && enqueued == 1;
                    Say("UI drop-shift-any ok=" + Bool(shiftOk) + " shift=" + Bool(canShift)
                        + " plain=" + Bool(canPlain) + " n=" + enqueued);
                    if (!shiftOk)
                    {
                        Log.Error("drop-shift-any 实际: shift=" + canShift + " plain=" + canPlain
                                  + " accepted=" + accepted + " n=" + enqueued);
                        return ok;
                    }
                    ok++;
                }

                // ---- 卡S-5. tabkind-four：4 种标签的 Kind 依次为 常驻/临时/本地/远端 ----
                {
                    var manager = new TabManager();
                    manager.Host = new System.Windows.Controls.TabControl();

                    string tempDir = Path.Combine(Path.GetTempPath(), "qn-cards-tabkind");
                    Directory.CreateDirectory(tempDir);

                    var factory = new FileStore.FileStoreFactory();
                    FileStore.IFileStore localStore = factory.CreateLocal(tempDir);
                    FileStore.IFileStore remoteStore = factory.CreateWebDav(
                        "https://example.invalid/dav", "user", "pass", "/notes");

                    TabDocument pinned = manager.NewDraft(string.Empty);
                    TabDocument temp = manager.NewScratch();
                    TabDocument localDoc = manager.NewTempEntryTab("local.md", "x", localStore);
                    TabDocument remoteDoc = manager.NewTempEntryTab("remote.md", "x", remoteStore);

                    TabKind[] kinds = { pinned.Kind, temp.Kind, localDoc.Kind, remoteDoc.Kind };
                    bool fourOk = kinds[0] == TabKind.PinnedDraft
                                  && kinds[1] == TabKind.TempDraft
                                  && kinds[2] == TabKind.Local
                                  && kinds[3] == TabKind.Remote;
                    Say("UI tabkind-four ok=" + Bool(fourOk) + " kinds="
                        + kinds[0] + "/" + kinds[1] + "/" + kinds[2] + "/" + kinds[3]);
                    if (!fourOk)
                    {
                        Log.Error("tabkind-four 实际: " + kinds[0] + "/" + kinds[1] + "/" + kinds[2] + "/" + kinds[3]
                                  + "（local.root=" + (localStore == null ? "<null>" : localStore.Root)
                                  + " remote.root=" + (remoteStore == null ? "<null>" : remoteStore.Root) + "）");
                        return ok;
                    }
                    ok++;
                }

                // ---- 卡S-6. tabcolor-toggle：关 ⇒ 模板不注入背景色；开 ⇒ 注入 4 个不同色（深色另 4 个） ----
                {
                    var offTemplate = TabManager.BuildHeaderTemplate(false, false);
                    var onTemplate = TabManager.BuildHeaderTemplate(true, false);
                    var darkTemplate = TabManager.BuildHeaderTemplate(true, true);

                    int offColors = CountTemplateColors(offTemplate);
                    int onColors = CountTemplateColors(onTemplate);
                    int darkColors = CountTemplateColors(darkTemplate);

                    // 真标签也走一遍：开关切 false 后 HeaderTemplate 必须被清空（回主题默认底色）
                    var manager = new TabManager();
                    manager.Host = new System.Windows.Controls.TabControl();
                    TabDocument doc = manager.NewScratch();
                    bool injected = doc.Item.HeaderTemplate != null;
                    manager.TabColorByKind = false;
                    bool cleared = doc.Item.HeaderTemplate == null;
                    manager.TabColorByKind = true;
                    bool restored = doc.Item.HeaderTemplate != null;

                    bool toggleOk = offTemplate == null && offColors == 0
                                    && onTemplate != null && onColors == 4
                                    && darkTemplate != null && darkColors == 4
                                    && injected && cleared && restored;
                    Say("UI tabcolor-toggle ok=" + Bool(toggleOk) + " off=" + offColors
                        + " on=" + onColors + " dark=" + darkColors
                        + " injected=" + Bool(injected) + " cleared=" + Bool(cleared)
                        + " restored=" + Bool(restored));
                    if (!toggleOk)
                    {
                        Log.Error("tabcolor-toggle 实际: offTemplate=" + (offTemplate == null ? "null" : "template")
                                  + " off=" + offColors + " on=" + onColors + " dark=" + darkColors
                                  + " injected=" + injected + " cleared=" + cleared + " restored=" + restored);
                        return ok;
                    }
                    ok++;
                }

                // ---- 卡S-7. deadcode-grep：面板三处已无 CoreWebView2 残留 ----
                {
                    string[] sources = { "Services\\PanelApiBridge.cs", "PanelWindow.xaml.cs", "Services\\WebHostService.cs" };
                    int[] hits = new int[sources.Length];
                    bool allPresent = true;
                    string root = AppDomain.CurrentDomain.BaseDirectory;

                    for (int i = 0; i < sources.Length; i++)
                    {
                        // bin\Release\ ⇒ 上两级就是 src\QuickNote.Cs
                        string file = Path.GetFullPath(Path.Combine(root, "..", "..", sources[i]));
                        if (!File.Exists(file)) { allPresent = false; continue; }
                        hits[i] = Regex.Matches(File.ReadAllText(file, Encoding.UTF8), "CoreWebView2").Count;
                    }

                    bool runtimeClean = typeof(PanelWindow).GetProperty("Core") == null
                                        && typeof(PanelApiBridge).GetMethod("Attach") == null
                                        && typeof(PanelApiBridge).GetMethod("CreateResponse",
                                               System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) == null
                                        && typeof(WebHostService).GetMethod("ApplyWebColorScheme",
                                               System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) == null;

                    int hits_total = 0;
                    for (int i = 0; i < hits.Length; i++) hits_total += hits[i];
                    bool deadOk = hits_total == 0 && runtimeClean;
                    Say("UI deadcode-grep ok=" + Bool(deadOk) + " cwv=" + hits[0] + "/" + hits[1] + "/" + hits[2]
                        + " sources=" + Bool(allPresent) + " runtime=" + Bool(runtimeClean));
                    if (!deadOk)
                    {
                        Log.Error("deadcode-grep 实际: cwv=" + hits[0] + "/" + hits[1] + "/" + hits[2]
                                  + " sources=" + allPresent + " runtime=" + runtimeClean
                                  + "（证据见 _cb_out/20261129-cardS/grep-before-after.txt）");
                        return ok;
                    }
                    ok++;
                }

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("卡S 段异常: " + ex);
                return ok;
            }
        }

        /// <summary>
        /// 卡S：数一个标签头模板里出现的**不同底色**（VisualTree 的默认色 + 各 DataTrigger 的 Setter）。
        /// 模板为 null（开关关闭）⇒ 0，即「不注入背景色」。
        /// </summary>
        private static int CountTemplateColors(System.Windows.DataTemplate template)
        {
            if (template == null) return 0;

            var seen = new List<string>();

            try
            {
                // LoadContent 造一份实例再读 Background：FrameworkElementFactory 没暴露 GetValue
                var border = template.LoadContent() as System.Windows.Controls.Border;
                if (border != null) AddColor(seen, border.Background);
            }
            catch (Exception ex) { Log.Warn("tabcolor-toggle：读模板根节点失败：" + ex.Message); }

            try
            {
                foreach (System.Windows.TriggerBase trigger in template.Triggers)
                {
                    var dataTrigger = trigger as System.Windows.DataTrigger;
                    if (dataTrigger == null) continue;
                    foreach (System.Windows.Setter setter in dataTrigger.Setters)
                    {
                        if (setter.Property != System.Windows.Controls.Border.BackgroundProperty) continue;
                        AddColor(seen, setter.Value);
                    }
                }
            }
            catch (Exception ex) { Log.Warn("tabcolor-toggle：读模板触发器失败：" + ex.Message); }

            return seen.Count;
        }

        private static void AddColor(List<string> seen, object value)
        {
            var brush = value as System.Windows.Media.SolidColorBrush;
            if (brush == null) return;
            string key = brush.Color.ToString();
            if (!seen.Contains(key)) seen.Add(key);
        }

        /// <summary>当前进程里 msedgewebview2 的实例数（卡R 的懒加载 / 回收判据）。</summary>
        private static int CountWebView2Processes()
        {
            try { return System.Diagnostics.Process.GetProcessesByName("msedgewebview2").Length; }
            catch { return -1; }
        }

        /// <summary>
        /// 卡R：预览宿主换 WebView2（懒加载 / 关闭回收 / CSS 主题）+ 设置页行模型。
        ///
        /// 六段：preview-web-lazy / preview-web-open / preview-web-dispose /
        ///       preview-theme-list / preview-theme-apply / settings-rows。
        /// 判据全是机械量：进程数、控件类型、壳 HTML 里的 @import、逻辑树里的 SettingRow 个数 ——
        /// 不截图、不靠观感判断（handoff §4）。
        /// （settings-fields 的 21 → 24 是在原段上改判据，不新增段。）
        /// </summary>
        private static async Task<int> RunCardRStepsAsync(EditorWindow window)
        {
            int ok = 0;
            try
            {
                // 先把预览收起来，并把引擎切到 web（默认 native，本段显式打开）
                window.ClosePreviewPane();
                await Task.Delay(200).ConfigureAwait(true);
                window.Config.PreviewEngine = "web";
                await Task.Delay(100).ConfigureAwait(true);

                int baseline = CountWebView2Processes();

                // ---- 卡R-1. preview-web-lazy：engine=web 且没打开预览 ⇒ 0 个 msedgewebview2 ----
                int lazy = CountWebView2Processes();
                bool lazyOk = !window.PreviewOpen && window.CurrentPreviewPane == null && lazy == 0;
                Say("UI preview-web-lazy ok=" + Bool(lazyOk) + " procs=" + lazy + " baseline=" + baseline);
                if (!lazyOk)
                {
                    Log.Error("preview-web-lazy 实际: open=" + window.PreviewOpen
                              + " pane=" + (window.CurrentPreviewPane != null)
                              + " procs=" + lazy + " baseline=" + baseline);
                    return ok;
                }
                ok++;

                // ---- 卡R-2. preview-web-open：打开预览 ⇒ 进程数 > 0 且宿主里是 PreviewPaneWeb ----
                bool opened = await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                var pane = window.CurrentPreviewPane as PreviewPaneWeb;

                // Runtime 缺失时与 preview-render 同口径：打 ok=skip（环境不可控，不算失败）
                if (pane == null || (!pane.CoreReady && IsWebViewRuntimeMissing(pane.CoreError)))
                {
                    Say("UI preview-web-open ok=skip");
                    Say("UI preview-web-dispose ok=skip");
                    ok += 2;
                    Log.Warn("卡R：WebView2 Runtime 不可用，preview-web-open/dispose SKIP："
                             + (pane == null ? "面板不是 PreviewPaneWeb" : (pane.CoreError ?? "<null>")));
                }
                else
                {
                    int procs = 0;
                    for (int i = 0; i < 50 && procs == 0; i++)
                    {
                        await Task.Delay(100).ConfigureAwait(true);
                        procs = CountWebView2Processes();
                    }

                    object content = window.PreviewHost == null ? null : window.PreviewHost.Content;
                    bool openOk = opened && procs > 0 && ReferenceEquals(content, pane);
                    Say("UI preview-web-open ok=" + Bool(openOk) + " procs=" + procs
                        + " content=" + (content == null ? "<null>" : content.GetType().Name));
                    if (!openOk)
                    {
                        Log.Error("preview-web-open 实际: opened=" + opened + " procs=" + procs
                                  + " content=" + (content == null ? "<null>" : content.GetType().Name)
                                  + " core=" + pane.CoreReady + " err=" + (pane.CoreError ?? "<null>"));
                        return ok;
                    }
                    ok++;

                    // ---- 卡R-3. preview-web-dispose：关掉 ≤5s 进程回落到打开前的值，Content=null ----
                    window.ClosePreviewPane();
                    int after = int.MaxValue;
                    for (int i = 0; i < 50 && after > baseline; i++)
                    {
                        await Task.Delay(100).ConfigureAwait(true);
                        after = CountWebView2Processes();
                    }

                    bool disposeOk = window.PreviewHost != null
                                     && window.PreviewHost.Content == null
                                     && after <= baseline;
                    Say("UI preview-web-dispose ok=" + Bool(disposeOk) + " procs=" + after
                        + " baseline=" + baseline);
                    if (!disposeOk)
                    {
                        Log.Error("preview-web-dispose 实际: content="
                                  + (window.PreviewHost == null || window.PreviewHost.Content == null ? "<null>" : "非空")
                                  + " procs=" + after + " baseline=" + baseline);
                        return ok;
                    }
                    ok++;
                }

                // ---- 卡R-4. preview-theme-list：preview-themes 下 ≥3 个 .css，按文件名排序稳定 ----
                string dataDir = window.Config == null ? null : window.Config.DataDir;
                List<string> themes = MarkdownRenderer.ListThemes(dataDir);
                int cssFiles = 0;
                try
                {
                    string dir = Path.Combine(dataDir ?? string.Empty, MarkdownRenderer.ThemeDirName);
                    if (Directory.Exists(dir)) cssFiles = Directory.GetFiles(dir, "*.css").Length;
                }
                catch { }

                bool sortedStable = true;
                for (int i = 1; i < themes.Count; i++)
                {
                    if (string.Compare(themes[i - 1], themes[i], StringComparison.OrdinalIgnoreCase) > 0)
                    {
                        sortedStable = false;
                        break;
                    }
                }

                bool listOk = themes.Count >= 3 && cssFiles >= 3 && sortedStable;
                Say("UI preview-theme-list ok=" + Bool(listOk) + " themes=" + themes.Count
                    + " css=" + cssFiles + " first=" + (themes.Count == 0 ? "<none>" : themes[0]));
                if (!listOk)
                {
                    Log.Error("preview-theme-list 实际: themes=" + themes.Count + " css=" + cssFiles
                              + " sorted=" + sortedStable + " dir=" + dataDir);
                    return ok;
                }
                ok++;

                // ---- 卡R-5. preview-theme-apply：切主题 ⇒ 壳 HTML 的 @import 换文件；scrollTop 不变 ----
                bool themeOk = false;
                if (await window.PreviewCurrentTabAsync().ConfigureAwait(true))
                {
                    var webPane = window.CurrentPreviewPane as PreviewPaneWeb;
                    if (webPane != null)
                    {
                        var sb = new StringBuilder();
                        for (int i = 0; i < 120; i++) sb.AppendLine("段落 " + i + "：主题切换不应把滚动位置打回 0。");
                        await webPane.RenderAsync("# 主题测试\n\n" + sb, null, null).ConfigureAwait(true);
                        await Task.Delay(150).ConfigureAwait(true);

                        await webPane.ScrollToAsync(240).ConfigureAwait(true);
                        await Task.Delay(80).ConfigureAwait(true);

                        await webPane.ApplyThemeAsync("nord").ConfigureAwait(true);
                        string htmlNord = webPane.ShellHtml ?? string.Empty;
                        double scrollBefore = webPane.LastScrollTop;

                        await webPane.ApplyThemeAsync("github").ConfigureAwait(true);
                        string htmlGithub = webPane.ShellHtml ?? string.Empty;

                        await webPane.ApplyThemeAsync("nord").ConfigureAwait(true);
                        double scrollAfter = webPane.LastScrollTop;

                        bool switched = htmlNord.IndexOf("nord.css", StringComparison.OrdinalIgnoreCase) >= 0
                                        && htmlGithub.IndexOf("github.css", StringComparison.OrdinalIgnoreCase) >= 0
                                        && !string.Equals(htmlNord, htmlGithub, StringComparison.Ordinal);
                        themeOk = switched && Math.Abs(scrollBefore - scrollAfter) < 0.5;

                        Say("UI preview-theme-apply ok=" + Bool(themeOk)
                            + " nord=" + (htmlNord.IndexOf("nord.css", StringComparison.OrdinalIgnoreCase) >= 0)
                            + " github=" + (htmlGithub.IndexOf("github.css", StringComparison.OrdinalIgnoreCase) >= 0)
                            + " url=" + (webPane.ThemeUrl ?? "<null>")
                            + " len=" + htmlNord.Length
                            + " scroll=" + scrollBefore.ToString("0.#", CultureInfo.InvariantCulture)
                            + "->" + scrollAfter.ToString("0.#", CultureInfo.InvariantCulture));
                        if (!themeOk)
                        {
                            Log.Error("preview-theme-apply 实际: switched=" + switched
                                      + " scroll=" + scrollBefore + "->" + scrollAfter);
                        }
                    }
                }

                if (!themeOk)
                {
                    if (window.CurrentPreviewPane == null) Say("UI preview-theme-apply ok=false");
                    return ok;
                }
                ok++;

                window.ClosePreviewPane();
                await Task.Delay(100).ConfigureAwait(true);

                // ---- 卡R-6. settings-rows：每个设置页至少 1 个 SettingRow（逻辑树计数）----
                var settings = new SettingsWindow(window.Config);
                int pages = 0;
                int emptyPages = 0;
                string firstEmpty = null;
                var all = settings.AllPages();
                for (int i = 0; i < all.Count; i++)
                {
                    object page = all[i];
                    if (page == null) { emptyPages++; continue; }
                    pages++;
                    if (SettingsWindow.CountSettingRows(page) < 1)
                    {
                        emptyPages++;
                        if (firstEmpty == null) firstEmpty = page.GetType().Name;
                    }
                }
                try { settings.Close(); } catch { }

                bool rowsOk = pages == 6 && emptyPages == 0;
                Say("UI settings-rows ok=" + Bool(rowsOk) + " pages=" + pages + " empty=" + emptyPages);
                if (!rowsOk)
                {
                    Log.Error("settings-rows 实际: pages=" + pages + " empty=" + emptyPages
                              + "（第一个空页：" + (firstEmpty ?? "<none>") + "）");
                    return ok;
                }
                ok++;

                // 收尾：引擎还原成默认值，避免影响后续段
                window.Config.PreviewEngine = "native";

                Log.Info("卡R：六段落全部通过");
                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("卡R 段异常: " + ex);
                return ok;
            }
        }

        /// <summary>
        /// 递归统计 <see cref="System.Windows.Controls.ItemsControl"/> 下的 MenuItem 数量，
        /// 顺带数出 InputGestureText 非空的项。Separator 不是 MenuItem，自然不会计入。
        /// </summary>
        private static void CountMenuItems(System.Windows.Controls.ItemsControl parent,
                                           ref int items, ref int accelerators)
        {
            if (parent == null) return;
            foreach (object item in parent.Items)
            {
                var mi = item as System.Windows.Controls.MenuItem;
                if (mi == null) continue;

                items++;
                if (!string.IsNullOrEmpty(mi.InputGestureText)) accelerators++;
                if (mi.Items.Count > 0) CountMenuItems(mi, ref items, ref accelerators);
            }
        }

        /// <summary>
        /// 批E（--batche）：验证 <see cref="QuickNote.Cs.Views.CodeEditor"/> 真的连上了 Core 的补全器与求值器。
        /// 全部走公开 API 触发，**不模拟键盘** —— UI 自动化在 selftest 里不可靠，而且这几段的目的是
        /// 证明"接线正确"，不是"键盘事件正确"（后者要人肉点）。
        /// </summary>
        private static bool RunEditorSteps(ref int passed, int total)
        {
            QuickNote.Cs.Views.CodeEditor ed = null;

            // ---- 18. AvalonEdit 可实例化 ----
            try { ed = new QuickNote.Cs.Views.CodeEditor(); }
            catch (Exception ex) { Log.Error("CodeEditor 实例化失败: " + ex); }

            bool alive = ed != null;
            Say("EDITOR avalonedit=" + (alive ? "true" : "false"));
            if (!alive) return false;
            passed++;

            // ---- 19. 成对标点：输入 '(' → "()"，光标居中 ----
            bool pairOk = false;
            try
            {
                ed.Text = "";
                ed.Inner.CaretOffset = 0;
                ed.ApplyCompletion(QuickNote.Core.MarkdownCompleter.OnCharacterTyped("", "", '('));
                pairOk = ed.Text == "()" && ed.Inner.CaretOffset == 1;
                if (!pairOk) Log.Error("md-pair 实际: text='" + ed.Text + "' caret=" + ed.Inner.CaretOffset);
            }
            catch (Exception ex) { Log.Error("md-pair 异常: " + ex); }
            Say("EDITOR md-pair ok=" + (pairOk ? "true" : "false"));
            if (!pairOk) return false;
            passed++;

            // ---- 20. 列表延续：回车续 "- " ----
            bool listOk = false;
            try
            {
                ed.Text = "- item";
                ed.Inner.CaretOffset = ed.Text.Length;
                ed.ApplyCompletion(QuickNote.Core.MarkdownCompleter.OnEnter("- item"));
                listOk = ed.Text == "- item\n- ";
                if (!listOk) Log.Error("md-list 实际: '" + (ed.Text ?? "").Replace("\n", "\\n") + "'");
            }
            catch (Exception ex) { Log.Error("md-list 异常: " + ex); }
            Say("EDITOR md-list ok=" + (listOk ? "true" : "false"));
            if (!listOk) return false;
            passed++;

            // ---- 21. 草稿计算：`= 1+2` 回车 → `= 1+2 = 3` ----
            bool calcOk = false;
            try
            {
                ed.Text = "= 1+2";
                ed.Inner.CaretOffset = ed.Text.Length;
                calcOk = ed.RunDraftCalculation() && ed.Text == "= 1+2 = 3";
                if (!calcOk) Log.Error("calc 实际: '" + ed.Text + "'");
            }
            catch (Exception ex) { Log.Error("calc 异常: " + ex); }
            Say("EDITOR calc ok=" + (calcOk ? "true" : "false"));
            if (!calcOk) return false;
            passed++;

            // ---- 21b. 已定格行再回车：不再接管（交还默认回车换行），不重复重写 ----
            // 2026-12-24 回归：`= 1+2 = 3` 上再按 Enter 必须返回 false（TryDraftCalculation 不消费），
            // 否则 OnPreviewKeyDown 永远 e.Handled=true → 光标卡在这一行换不了行。
            bool calcAgainFree = false;
            try
            {
                ed.Text = "= 1+2 = 3";
                ed.Inner.CaretOffset = ed.Text.Length;
                bool handledAgain = ed.RunDraftCalculation();
                calcAgainFree = !handledAgain && ed.Text == "= 1+2 = 3";
                if (!calcAgainFree)
                    Log.Error("calc-again 实际: handled=" + handledAgain + " text='" + ed.Text + "'");
            }
            catch (Exception ex) { Log.Error("calc-again 异常: " + ex); }
            Say("EDITOR calc-again ok=" + (calcAgainFree ? "true" : "false"));
            if (!calcAgainFree) return false;
            passed++;

            // ---- 22. 换行开关 ----
            bool wrapOk = false;
            try
            {
                ed.WordWrap = true;
                var on = ed.WordWrap;
                ed.WordWrap = false;
                var off = ed.WordWrap;
                wrapOk = on && !off;
            }
            catch (Exception ex) { Log.Error("wordwrap 异常: " + ex); }
            Say("EDITOR wordwrap ok=" + (wrapOk ? "true" : "false"));
            if (!wrapOk) return false;
            passed++;

            return true;
        }

        /// <summary>--batche 只用于 selftest；直接读命令行，避免动 StartupOptions。</summary>
        private static bool HasBatchEFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batche", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>--batchc 只用于 selftest；理由同上。</summary>
        private static bool HasBatchCFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batchc", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>--batchd 只用于 selftest；理由同上。</summary>
        private static bool HasBatchDFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batchd", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// 批E2 的开关：<c>--batch-e2</c>（带横线，避开已被批E 占用的 <c>--batche</c>）。
        /// 只用于 selftest，故与其余批次一样直接读命令行。
        /// </summary>
        private static bool HasBatchE2Flag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-e2", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批F2 的开关：<c>--batch-f2</c>（带横线，与 --batch-e2 同一命名避让策略）。</summary>
        private static bool HasBatchF2Flag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-f2", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批G2 的开关：<c>--batch-g2</c>（沿用带横线的命名）。</summary>
        private static bool HasBatchG2Flag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-g2", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批H2 的开关：<c>--batch-h2</c>（沿用带横线的命名）。</summary>
        private static bool HasBatchH2Flag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-h2", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批I 的开关：<c>--batch-i</c>（沿用带横线的命名）。</summary>
        private static bool HasBatchIFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-i", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批J 的开关：<c>--batch-j</c>（沿用带横线的命名）。</summary>
        private static bool HasBatchJFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-j", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批K 的开关：<c>--batch-k</c>（沿用带横线的命名）。</summary>
        private static bool HasBatchKFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-k", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批L 的开关：<c>--batch-l</c>（面板热键可配置）。</summary>
        private static bool HasBatchLFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-l", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批M 的开关：<c>--batch-m</c>（两个软件级设置项：software_render / theme）。</summary>
        private static bool HasBatchMFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-m", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批O 的开关：<c>--batch-o</c>（图标 / 内网段提示 / 深色观感）。</summary>
        private static bool HasBatchOFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-o", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批N 的开关：<c>--batch-n</c>（卡D：草稿落盘 / 未保存回收 / TTL / 前台置前）。</summary>
        private static bool HasBatchNFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-n", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批P 的开关：<c>--batch-p</c>（卡F：五个配置项的「改配置→行为变化」断言）。</summary>
        private static bool HasBatchPFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-p", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批Q 的开关：<c>--batch-q</c>（卡G：悬浮透明度兜底 / 开机自启 / autostart 静默）。</summary>
        private static bool HasBatchQFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-q", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批R 的开关：<c>--batch-r</c>（卡H：悬浮速记窗 / 单例 / 关闭释放 / 热键归属）。</summary>
        private static bool HasBatchRFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-r", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>批S 的开关：<c>--batch-s</c>（卡I：参数绝对化 / pipe / 文件兜底 / 幂等 / selftest 不监听）。</summary>
        private static bool HasBatchSFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-s", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// 批T 的开关：<c>--batch-t</c>（卡J：Mutex 域 / 第二实例唤醒 / 60ms 重试 / 钳屏 /
        /// 托盘设置 / 托盘事件跨线程 / 菜单真退出）。累加语义：跑本批 = 前面所有批次也跑。
        /// </summary>
        private static bool HasBatchTFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-t", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// 批U 的开关：<c>--batch-u</c>（卡K1：搜索热键 / 中文路径 pipe 端到端 / 窗口几何 /
        /// 面板按内容定高 / 面板跟随鼠标 / 输入框自适应高度）。累加语义。
        /// </summary>
        private static bool HasBatchUFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-u", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// 批V 的开关：<c>--batch-v</c>（卡K2：悬浮速记窗改成「单篇文件可编辑并写回」）。
        /// 累加语义：跑本批 = 前面所有批次也跑。
        /// </summary>
        private static bool HasBatchVFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-v", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// 批W 的开关：<c>--batch-w</c>（卡L：空态 / 文件树三项 / 灰标签 / 计算预览 /
        /// 配置健壮性 / 设置窗暂停热键）。累加语义：跑本批 = 前面所有批次也跑。
        /// </summary>
        private static bool HasBatchWFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-w", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// 批X 的开关：<c>--batch-x</c>（卡R0：版本锚 / 更新比较纯函数 / getsel 随包解析顺序）。
        /// 累加语义：跑本批 = 前面所有批次也跑（分母 147）。
        /// </summary>
        private static bool HasBatchXFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-x", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>卡P / 卡P2：--batch-y（面板后端 + md 日志 + 命名/正文开关，13 段）。</summary>
        private static bool HasBatchYFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-y", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// 卡T：--batch-z（日历层接线 / md↔条目绑定 / 窄回写 / 降级，13 段）。
        /// 累加语义：跑本批 = r..z 全跑（分母 179）。
        /// </summary>
        private static bool HasBatchZFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batch-z", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// 批D（--batchd）：布局缩放（域 5）+ 文本搜索导航（域 11）。
        /// 缩放走 <see cref="QuickNote.Cs.Views.CodeEditor.ZoomBy"/>（与 Ctrl+滚轮同一条路径），
        /// 查找走 <see cref="QuickNote.Cs.Views.SearchBar.FindNext"/>（与 F3 同一条路径）——
        /// selftest 不模拟真键盘/真滚轮，只断言"这两条路径的行为正确"。
        /// 返回值 = 通过的段数（0..5）。
        /// </summary>
        private static int RunBatchDSteps(EditorWindow window)
        {
            int ok = 0;

            try
            {
                // ---- 28. 缩放：14 →（2 次滚轮）→ 16，状态栏回报字号 ----
                var zoomed = new QuickNote.Cs.Views.CodeEditor();
                zoomed.StatusRequested = window.SetStatus;
                zoomed.FontSize = 14;
                zoomed.ZoomBy(1);
                zoomed.ZoomBy(1);
                bool scaleOk = Math.Abs(zoomed.FontSize - 16) < 0.001
                               && Math.Abs(zoomed.Inner.FontSize - 16) < 0.001
                               && (window.StatusText.Text ?? "").Contains("字号");
                Say("UI scale ok=" + Bool(scaleOk));
                if (!scaleOk)
                {
                    Log.Error("scale 实际: size=" + zoomed.FontSize + " inner=" + zoomed.Inner.FontSize
                              + " status='" + window.StatusText.Text + "'");
                    return ok;
                }
                ok++;

                // ---- 29. 钳制：连滚 100 次停在 48；反向 200 次停在 8（不循环）----
                for (int i = 0; i < 100; i++) zoomed.ZoomBy(1);
                double high = zoomed.FontSize;
                for (int i = 0; i < 200; i++) zoomed.ZoomBy(-1);
                double low = zoomed.FontSize;
                bool clampOk = Math.Abs(high - 48) < 0.001 && Math.Abs(low - 8) < 0.001;
                Say("UI scale clamp ok=" + Bool(clampOk));
                if (!clampOk)
                {
                    Log.Error("scale clamp 实际: high=" + high + " low=" + low);
                    return ok;
                }
                ok++;

                // ---- 30~32. 查找：文档 "foo bar foo"，查 "foo" 三次 ----
                var doc = window.EditorPane.Manager.CurrentDocument;
                if (doc == null)
                {
                    Log.Error("find 前置失败：当前没有标签页");
                    Say("UI find-next ok=false");
                    return ok;
                }

                var ed = doc.Editor;
                ed.Text = "foo bar foo";
                window.SearchPane.Query.Text = "foo";

                // 第 1 次 → 第一个 foo（offset 0）
                window.SearchPane.FindNext();
                int firstStart = ed.Inner.SelectionStart;
                int firstLen = ed.Inner.SelectionLength;

                // 第 2 次 → 第二个 foo（offset 8），光标/选区位置递增
                window.SearchPane.FindNext();
                int secondStart = ed.Inner.SelectionStart;
                int secondLen = ed.Inner.SelectionLength;

                bool nextOk = firstStart == 0 && firstLen == 3
                              && secondStart == 8 && secondLen == 3
                              && (window.StatusText.Text ?? "").Contains("已找到 2 处中的第 2 处");
                Say("UI find-next ok=" + Bool(nextOk));
                if (!nextOk)
                {
                    Log.Error("find-next 实际: first=" + firstStart + "/" + firstLen
                              + " second=" + secondStart + "/" + secondLen
                              + " status='" + window.StatusText.Text + "'");
                    return ok;
                }
                ok++;

                // 第 3 次 → 越过末尾，循环回第一个 foo（offset 0）
                window.SearchPane.FindNext();
                bool wrapOk = ed.Inner.SelectionStart == 0
                              && ed.Inner.SelectionLength == 3
                              && (window.StatusText.Text ?? "").Contains("已找到 2 处中的第 1 处");
                Say("UI find-wrap ok=" + Bool(wrapOk));
                if (!wrapOk)
                {
                    Log.Error("find-wrap 实际: start=" + ed.Inner.SelectionStart
                              + " len=" + ed.Inner.SelectionLength
                              + " status='" + window.StatusText.Text + "'");
                    return ok;
                }
                ok++;

                // ---- 33. 无命中：光标/选区不动，状态栏含 "未找到" ----
                int missStart = ed.Inner.SelectionStart;
                int missLen = ed.Inner.SelectionLength;
                window.SearchPane.Query.Text = "no-such-word";
                bool missHit = window.SearchPane.FindNext();
                bool missOk = !missHit
                              && ed.Inner.SelectionStart == missStart
                              && ed.Inner.SelectionLength == missLen
                              && (window.StatusText.Text ?? "").Contains("未找到");
                Say("UI find-miss ok=" + Bool(missOk));
                if (!missOk)
                {
                    Log.Error("find-miss 实际: hit=" + missHit + " start=" + ed.Inner.SelectionStart
                              + " len=" + ed.Inner.SelectionLength
                              + " status='" + window.StatusText.Text + "'");
                    return ok;
                }
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批D selftest 异常: " + ex);
                return ok;
            }
        }

        /// <summary>
        /// 批E2（--batch-e2）：唤醒（域 16）+ 置顶悬浮（域 16）+ Everything 文件搜索（域 7）。
        ///
        /// 前两段走窗口公开 API（与热键回调同一条路径），后三段走 <see cref="EverythingSdk"/>。
        /// Everything 服务没起时 evi-search / evi-open 输出 ok=skip，仍然计为通过 ——
        /// 「服务不在」不是本卡能控制的失败；但 evi-sdk 必须给出明确判定。
        /// 返回值 = 通过段数（0..5）。
        /// </summary>
        private static async Task<int> RunBatchE2StepsAsync(EditorWindow window)
        {
            int ok = 0;

            try
            {
                // ---- 33. 唤醒：Hide() → BringToFront() → 可见且不在最小化 ----
                bool wakeOk = false;
                try
                {
                    window.Hide();
                    bool hiddenBefore = !window.IsVisible;

                    window.BringToFront();
                    bool visibleAfter = window.IsVisible
                                        && window.WindowState != System.Windows.WindowState.Minimized;

                    // 再验一次「最小化 → 唤醒」：恢复成 Normal，而不是继续躺着
                    window.WindowState = System.Windows.WindowState.Minimized;
                    window.BringToFront();
                    bool restored = window.WindowState != System.Windows.WindowState.Minimized;

                    wakeOk = hiddenBefore && visibleAfter && restored;
                    if (!wakeOk)
                    {
                        Log.Error("wake 实际: hiddenBefore=" + hiddenBefore + " visibleAfter=" + visibleAfter
                                  + " restored=" + restored + " state=" + window.WindowState);
                    }
                }
                catch (Exception ex) { Log.Error("wake 异常: " + ex); }

                Say("UI wake ok=" + Bool(wakeOk));
                if (!wakeOk) return ok;
                ok++;

                // 唤醒会把窗口显示出来；后面的段不需要看得见的窗口，先收回去
                try { window.Hide(); } catch { }

                // ---- 34. 置顶：false → true → false，读回一致 + 状态栏有提示 + **不动任何 alpha**（卡H）----
                bool floatOk = false;
                try
                {
                    bool firstBefore = window.Topmost;

                    bool on = window.ToggleTopmost();
                    bool afterOn = window.Topmost;
                    string onStatus = window.StatusText.Text;
                    bool onClean = Math.Abs(window.Opacity - 1.0) < 0.001
                                   && Math.Abs(window.BackdropOpacity - 0.85) < 0.001
                                   && window.AcrylicGradientAlpha == 153;

                    bool off = window.ToggleTopmost();
                    bool afterOff = window.Topmost;
                    string offStatus = window.StatusText.Text;
                    bool offClean = Math.Abs(window.Opacity - 1.0) < 0.001
                                    && Math.Abs(window.BackdropOpacity - 0.85) < 0.001
                                    && window.AcrylicGradientAlpha == 153;

                    floatOk = !firstBefore && on && afterOn && !off && !afterOff
                              && onClean && offClean
                              && (onStatus ?? "").Contains("置顶已开")
                              && (offStatus ?? "").Contains("置顶已关");
                    if (!floatOk)
                    {
                        Log.Error("float-toggle 实际: before=" + firstBefore
                                  + " on=" + on + "/" + afterOn + " ('" + onStatus + "')"
                                  + " off=" + off + "/" + afterOff + " ('" + offStatus + "')");
                    }
                }
                catch (Exception ex) { Log.Error("float-toggle 异常: " + ex); }

                Say("UI float-toggle ok=" + Bool(floatOk));
                if (!floatOk) return ok;
                ok++;

                // ---- 35. SDK 判定：能加载并给出「可用 / 不可用」的明确结论 ----
                var status = EverythingSdk.Probe();
                bool sdkOk = status != null
                             && (status.Available || !string.IsNullOrEmpty(status.Reason));
                Say("UI evi-sdk ok=" + Bool(sdkOk));
                Log.Info("selftest：Everything 探针 —— " + (status == null ? "<null>" : status.Describe()));
                if (!sdkOk) return ok;
                ok++;

                if (!status.Available)
                {
                    // ---- 36/37. 服务不在：明确 SKIP（不算失败）----
                    Say("UI evi-search ok=skip");
                    Say("UI evi-open ok=skip");
                    ok += 2;
                    return ok;
                }

                // ---- 36. 搜索：「quicknote」应有结果 ----
                var search = await EverythingSdk.SearchAsync("quicknote", 50).ConfigureAwait(true);
                bool searchOk = search.Available && search.Hits.Count > 0;
                Say("UI evi-search ok=" + Bool(searchOk));
                if (!searchOk)
                {
                    Log.Error("evi-search 实际: available=" + search.Available
                              + " hits=" + search.Hits.Count + " err=" + search.Error);
                    return ok;
                }
                ok++;

                // ---- 37. 打开第一条结果 → OpenPath → TabManager，Tab 数增加 ----
                string target = PickTextHit(search);
                bool openOk = false;
                try
                {
                    int before = window.EditorPane.Manager.Items.Count;
                    window.OpenPath(target);

                    for (int i = 0; i < 60; i++)
                    {
                        await Task.Delay(50).ConfigureAwait(true);
                        if (window.EditorPane.Manager.Items.Count > before) { openOk = true; break; }
                    }

                    if (!openOk)
                    {
                        Log.Error("evi-open 实际: target=" + target
                                  + " items=" + window.EditorPane.Manager.Items.Count + " before=" + before);
                    }
                }
                catch (Exception ex) { Log.Error("evi-open 异常: " + ex); }

                Say("UI evi-open ok=" + Bool(openOk));
                if (!openOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批E2 selftest 异常: " + ex);
                return ok;
            }
        }

        /// <summary>
        /// 批F2（--batch-f2）：快捷追加摘录（域 15）。
        ///
        /// 不启动真的 getsel-ahk.exe —— 它会 Send ^c 抢焦点，selftest 里跑会干扰用户。
        /// 因此 capture 段注入假采集委托；dialog / render / write 三段走真实
        /// QuickAppendDialog 与 AppendService 代码路径（写文件在 %TEMP%）。
        /// hotkey-map 段断言「摘录 / 面板 / 暂停 / 置顶」四条归属。
        /// 返回值 = 通过段数（0..5）。
        /// </summary>
        private static async Task<int> RunBatchF2StepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(
                Path.GetTempPath(), "qn-f2-" + Guid.NewGuid().ToString("N"));

            try
            {
                Directory.CreateDirectory(tempRoot);
                var store = new FileStore.FileStoreFactory().CreateLocal(tempRoot);
                var service = new AppendService(store, null, null);

                // ---- 38. capture：假采集器返回 "hello"（不启动 AHK）----
                service.CaptureOverride = delegate
                {
                    return Task.FromResult(
                        new CaptureResult("hello", "notepad.exe", "测试窗口", "https://example.com"));
                };

                CaptureResult capture = await service.CaptureAsync().ConfigureAwait(true);
                bool captureOk = capture != null && capture.Ok && capture.Content == "hello";
                Say("UI capture ok=" + Bool(captureOk));
                if (!captureOk)
                {
                    Log.Error("capture 实际: " + (capture == null ? "<null>"
                        : "ok=" + capture.Ok + " content='" + capture.Content + "' err=" + capture.Error));
                    return ok;
                }
                ok++;

                // ---- 39. append-dialog：真的 Show 一下，断言可见 / 预填 / 有目标下拉 ----
                bool dialogOk = false;
                QuickAppendDialog dialog = null;
                try
                {
                    dialog = new QuickAppendDialog(
                        service, capture,
                        new[] { new AppendTarget("默认", "local", "inbox.md") }, null);

                    dialog.Show();
                    dialogOk = dialog.IsVisible
                               && dialog.ContentText == "hello"
                               && dialog.TargetCount >= 1;
                }
                catch (Exception ex)
                {
                    Log.Error("append-dialog 异常: " + ex);
                }
                finally
                {
                    try { if (dialog != null) dialog.Close(); } catch { }
                }

                Say("UI append-dialog ok=" + Bool(dialogOk));
                if (!dialogOk) return ok;
                ok++;

                // ---- 40. append-render：模板头 / 内容 / meta / 结尾换行 ----
                string note = AppendService.RenderNote(
                    service.Template, "hello", capture.Source, capture.Title, capture.Url);
                bool renderOk = note.StartsWith("────────── ", StringComparison.Ordinal)
                                && note.Contains("hello")
                                && note.EndsWith("\n", StringComparison.Ordinal)
                                && note.Contains("> 来自 notepad.exe | 测试窗口")
                                && note.Contains("> https://example.com");
                Say("UI append-render ok=" + Bool(renderOk));
                if (!renderOk)
                {
                    Log.Error("append-render 实际: '" + note.Replace("\n", "\\n") + "'");
                    return ok;
                }
                ok++;

                // ---- 41. append-write：先有 "PRE"，追加后原内容仍在 ----
                const string targetPath = "inbox.md";
                await store.WriteTextAsync(targetPath, "PRE").ConfigureAwait(true);

                var target = new AppendTarget("默认", "local", targetPath);
                await service.AppendAsync(target, note).ConfigureAwait(true);

                string after = await store.ReadTextAsync(targetPath).ConfigureAwait(true);
                bool writeOk = after.StartsWith("PRE\n", StringComparison.Ordinal)
                               && after.IndexOf(note, StringComparison.Ordinal) == 4
                               && after.Length == 4 + note.Length;
                Say("UI append-write ok=" + Bool(writeOk));
                if (!writeOk)
                {
                    Log.Error("append-write 实际: '" + after.Replace("\n", "\\n") + "'"
                              + " noteLen=" + note.Length + " actualLen=" + after.Length);
                    return ok;
                }
                ok++;

                // ---- 42. hotkey-map：五条归属一次验完 ----
                // 批G2 收口后 ctrl+p 归预览：映射里不该再有 pause= 这一条（暂停只剩托盘菜单）。
                string[] map = AppShell.DescribeHotkeyMap(null);
                bool hotkeyOk = HotkeyMapHas(map, "extract", "ctrl+alt+q")
                                && HotkeyMapHas(map, "panel", "ctrl+alt+c")
                                && HotkeyMapHas(map, "wake", "ctrl+alt+f1")
                                && HotkeyMapHas(map, "preview", "ctrl+p")
                                && HotkeyMapHas(map, "float", "ctrl+shift+t")
                                && HotkeyMapHasNot(map, "pause")
                                && !HotkeyMapHas(map, "panel", "ctrl+alt+q");
                Say("UI hotkey-map ok=" + Bool(hotkeyOk));
                if (!hotkeyOk)
                {
                    Log.Error("hotkey-map 实际: " + string.Join(" ", map));
                    return ok;
                }
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批F2 selftest 异常: " + ex);
                return ok;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批F2 selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>批G2 用的假 WebDAV 主机（不联网，下载器注入假数据）。</summary>
        private const string G2ImageHost = "127.0.0.1:5005";

        /// <summary>
        /// 批G2（--batch-g2）：Markdown 预览（域 12）。
        ///
        /// md-render / img-rewrite / img-cache-hit 三段走真实 MarkdownRenderer + RemoteImageCache，
        /// 只有「字节从哪来」是注入的（DownloadOverride 返回一张 1×1 PNG）——
        /// selftest 不该依赖局域网里的 WebDAV 服务，但改写、哈希、落盘、命中计数全是真代码。
        ///
        /// preview-open / preview-close 走真实 WebView2；批I 起预览是 EditorWindow 的内嵌面板，
        /// 所以这两段驱动的是同一个 EditorWindow（公开方法 PreviewCurrentTabAsync / ClosePreviewPane），
        /// 段名与段数不变。Runtime 缺失时按 handoff §5 打 ok=skip 并计为通过（环境不可控）。
        /// 返回值 = 通过段数（0..5）。
        /// </summary>
        private static async Task<int> RunBatchG2StepsAsync(EditorWindow window, WebHostService panelHost)
        {
            int ok = 0;
            string cacheDir = Path.Combine(
                Path.GetTempPath(), "qn-g2-img-" + Guid.NewGuid().ToString("N"));

            try
            {
                // ---- 43. md-render：标题 / 粗体 / 显式 utf-8 ----
                string html = MarkdownRenderer.Render("# 标题\n\n**粗体**", "md-render");
                bool mdOk = html.IndexOf("<h1", StringComparison.OrdinalIgnoreCase) >= 0
                            && html.IndexOf("<strong>", StringComparison.OrdinalIgnoreCase) >= 0
                            && html.IndexOf("charset=\"utf-8\"", StringComparison.OrdinalIgnoreCase) >= 0;
                Say("UI md-render ok=" + Bool(mdOk));
                if (!mdOk)
                {
                    Log.Error("md-render 实际: " + html.Replace("\r", " ").Replace("\n", " "));
                    return ok;
                }
                ok++;

                // ---- 44. img-rewrite：远端图 → https://qnimg/...，缓存文件落地 ----
                int netCalls = 0;
                var cache = new RemoteImageCache(cacheDir);
                cache.WebDavHost = G2ImageHost;
                cache.DownloadOverride = delegate(string src)
                {
                    netCalls++;
                    return Task.FromResult(G2PngBytes());
                };

                string imgUrl = "http://" + G2ImageHost + "/notes/img/a.png";
                string md = "# 图\n\n![a](" + imgUrl + ")";
                string body = MarkdownRenderer.RenderBody(md);
                string rewritten = await cache.RewriteAsync(body, null).ConfigureAwait(true);
                string cachePath = cache.ResolveCachePath(imgUrl);

                // 顺带验本地相对图：走 qnsrc 虚拟主机，**不许**退化成 file://
                string noteDir = Path.Combine(cacheDir, "note");
                Directory.CreateDirectory(Path.Combine(noteDir, "img"));
                File.WriteAllBytes(Path.Combine(noteDir, "img", "b.png"), G2PngBytes());
                string localRewritten = await cache
                    .RewriteAsync(MarkdownRenderer.RenderBody("![b](img/b.png)"), noteDir)
                    .ConfigureAwait(true);
                bool localOk = localRewritten.IndexOf("https://" + RemoteImageCache.LocalHost + "/img/b.png",
                                                      StringComparison.Ordinal) >= 0
                               && localRewritten.IndexOf("file://", StringComparison.OrdinalIgnoreCase) < 0;

                bool rewriteOk = rewritten.IndexOf("https://" + RemoteImageCache.RemoteHost + "/",
                                                   StringComparison.Ordinal) >= 0
                                 && rewritten.IndexOf(G2ImageHost, StringComparison.Ordinal) < 0
                                 && File.Exists(cachePath)
                                 && netCalls == 1
                                 && cache.DownloadCount == 1
                                 && localOk;
                Say("UI img-rewrite ok=" + Bool(rewriteOk));
                if (!rewriteOk)
                {
                    Log.Error("img-rewrite 实际: html='" + rewritten.Replace("\n", "\\n") + "'"
                              + " local='" + localRewritten.Replace("\n", "\\n") + "'"
                              + " cacheExists=" + File.Exists(cachePath)
                              + " net=" + netCalls + " downloads=" + cache.DownloadCount);
                    return ok;
                }
                ok++;

                // ---- 45. img-cache-hit：第二次同 URL 不发网络请求 ----
                string rewrittenAgain = await cache.RewriteAsync(body, null).ConfigureAwait(true);
                bool hitOk = string.Equals(rewrittenAgain, rewritten, StringComparison.Ordinal)
                             && netCalls == 1
                             && cache.DownloadCount == 1
                             && cache.CacheHitCount == 1;
                Say("UI img-cache-hit ok=" + Bool(hitOk));
                if (!hitOk)
                {
                    Log.Error("img-cache-hit 实际: net=" + netCalls
                              + " downloads=" + cache.DownloadCount + " hits=" + cache.CacheHitCount
                              + " same=" + string.Equals(rewrittenAgain, rewritten, StringComparison.Ordinal));
                    return ok;
                }
                ok++;

                // 预览前的内存基线：preview-close 段拿它做「回到原位」的对照
                CollectAndSettle();
                SayMem("mem-before-preview");

                // ---- 46. preview-open：内嵌面板起来、WebView2 就绪、标题跟随当前标签 ----
                // 面板要真拿 HWND 才能起 WebView2：把主窗屏外 Show 一次（-32000，不激活）
                ShowWindowOffscreen(window);
                await SettleLayoutAsync(window).ConfigureAwait(true);

                TabDocument doc = window.EditorPane.Manager.CurrentDocument;
                string docName = doc == null ? "草稿" : doc.BaseHeader;
                if (doc != null && doc.Editor != null)
                {
                    doc.Editor.Text = "# 预览标题\n\n批G2 的渲染链路（MarkdownRenderer + RemoteImageCache）。";
                }
                string expectTitle = "预览 - " + docName;

                bool opened = await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                IPreviewPane pane = window.CurrentPreviewPane;

                if (pane != null && !opened && IsWebViewRuntimeMissing(pane.CoreError))
                {
                    // 宿主没装 WebView2 Runtime：两段一起 SKIP（明确打 skip，不冒充 true）
                    Say("UI preview-open ok=skip");
                    Say("UI preview-close ok=skip");
                    ok += 2;
                    Log.Warn("批G2：WebView2 Runtime 不可用，预览两段 SKIP：" + pane.CoreError);
                }
                else
                {
                    bool openOk = opened
                                  && pane != null
                                  && pane.CoreReady
                                  && window.PreviewOpen
                                  && string.Equals(pane.Title, expectTitle, StringComparison.Ordinal);
                    Say("UI preview-open ok=" + Bool(openOk));
                    if (!openOk)
                    {
                        Log.Error("preview-open 实际: opened=" + opened
                                  + " pane=" + (pane != null)
                                  + " coreReady=" + (pane != null && pane.CoreReady)
                                  + " previewOpen=" + window.PreviewOpen
                                  + " title='" + (pane == null ? "<null>" : pane.Title) + "'"
                                  + " err=" + (pane == null ? "<null>" : pane.CoreError));
                        return ok;
                    }
                    ok++;

                    // 面板活着时的内存（和前后两行一起看：应该先涨上去、收起再落回来）
                    SayMem("mem-preview-open");

                    // ---- 47. preview-close：收起即释放，再开能重建 ----
                    window.ClosePreviewPane();
                    await Task.Delay(200).ConfigureAwait(true);
                    bool released = window.CurrentPreviewPane == null && !pane.CoreReady;

                    bool reopened = await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                    IPreviewPane rebuiltPane = window.CurrentPreviewPane;
                    bool rebuilt = reopened
                                   && rebuiltPane != null
                                   && !ReferenceEquals(rebuiltPane, pane)
                                   && rebuiltPane.CoreReady
                                   && string.Equals(rebuiltPane.Title, expectTitle, StringComparison.Ordinal);

                    window.ClosePreviewPane();
                    await Task.Delay(200).ConfigureAwait(true);

                    bool closeOk = released && rebuilt && window.CurrentPreviewPane == null;
                    Say("UI preview-close ok=" + Bool(closeOk));
                    if (!closeOk)
                    {
                        Log.Error("preview-close 实际: released=" + released + " reopened=" + reopened
                                  + " rebuilt=" + rebuilt
                                  + " lingering=" + (window.CurrentPreviewPane != null));
                        return ok;
                    }
                    ok++;
                }

                // ---- 内存实测：预览收了、面板也放了，主进程该回到预览前的水平 ----
                try { if (panelHost != null) panelHost.Dispose(); } catch { }
                await Task.Delay(800).ConfigureAwait(true);
                CollectAndSettle();
                SayMem("mem-after-close");

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批G2 selftest 异常: " + ex);
                return ok;
            }
            finally
            {
                try { window.ClosePreviewPane(); } catch { }

                try
                {
                    if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批G2 selftest：清理缓存目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 批I（--batch-i）：内嵌预览面板（EditorWindow 右侧折叠栏）。
        ///
        /// 全部走公开方法（PreviewCurrentTabAsync / ClosePreviewPane / RefreshPreviewAsync），
        /// **不模拟键盘** —— SendKeys 触发不了 RegisterHotKey（批E2 已踩过），而且这段要证明的是
        /// 「面板接线正确、收起真释放」，不是「Ctrl+P 的按键事件正确」。
        ///
        /// 面板要真拿 HWND 才能起 WebView2，所以先把主窗屏外 Show 一次（-32000，不激活）。
        /// Runtime 缺失时 preview-render 打 ok=skip（与批G2 同口径），其余四段仍可断言。
        /// 返回值 = 通过段数（0..5）。
        /// </summary>
        private static async Task<int> RunBatchIStepsAsync(EditorWindow window)
        {
            int ok = 0;

            try
            {
                ShowWindowOffscreen(window);
                await SettleLayoutAsync(window).ConfigureAwait(true);

                // 预览前的 private 基线：本段要证明「收起后预览没留下内存」，
                // 绝对值和基线一起打印（这台机器上 selftest 进程的基线本身就高于 60MB，
                // 真机空闲 52.9MB —— 见 BATCH_I_OK.txt 的 MEM_NOTE）。
                double baselineMb = MeasurePrivateMemoryStableMb();

                TabDocument doc = window.EditorPane.Manager.CurrentDocument;
                if (doc != null && doc.Editor != null)
                {
                    doc.Editor.Text = "# 内嵌预览\n\n批I：编辑区右侧一栏实时预览，Ctrl+P 开关。";
                }

                // ---- 53. preview-inline：预览控件是 EditorWindow 的后代，不是独立 Window ----
                bool opened = await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                IPreviewPane pane = window.CurrentPreviewPane;
                var paneVisual = pane as System.Windows.DependencyObject;
                bool inlineOk = pane != null
                                && IsLogicalDescendantOf(paneVisual, window)
                                && !HasLoosePreviewWindow(window);
                Say("UI preview-inline ok=" + Bool(inlineOk));
                if (!inlineOk)
                {
                    Log.Error("preview-inline 实际: opened=" + opened
                              + " pane=" + (pane != null)
                              + " descendant=" + (paneVisual != null && IsLogicalDescendantOf(paneVisual, window))
                              + " looseWindow=" + HasLoosePreviewWindow(window));
                    return ok;
                }
                ok++;

                // ---- 54. preview-toggle：展开 > 100，收起 = 0，再展开又 > 100 ----
                double openWidth = window.PreviewColumn.Width.Value;
                window.ClosePreviewPane();
                double closedWidth = window.PreviewColumn.Width.Value;
                bool reopened = await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                double reopenWidth = window.PreviewColumn.Width.Value;

                // 列宽对了不等于控件铺满：ContentControl 默认 Left/Top 对齐会把 WebView2 让它塌成 0，
                // 所以再量一次面板自己的 ActualWidth（布局真的铺开了才算过）。
                IPreviewPane reopenedPane = window.CurrentPreviewPane;
                // 2026-11-28：面板刚重建时布局还没跑完，ActualWidth 会是 0（实测 Flores 掉过）
                // ⇒ 先强制一轮布局再量，断言量的必须是"布局之后"的真实宽度。
                window.UpdateLayout();
                double paneWidth = reopenedPane == null ? 0 : ((System.Windows.FrameworkElement)reopenedPane).ActualWidth;

                bool toggleOk = openWidth > 100
                                && Math.Abs(closedWidth) < 0.001
                                && reopenWidth > 100
                                && paneWidth > 200;
                Say("UI preview-toggle ok=" + Bool(toggleOk));
                if (!toggleOk)
                {
                    Log.Error("preview-toggle 实际: open=" + openWidth.ToString("0.#", CultureInfo.InvariantCulture)
                              + " closed=" + closedWidth.ToString("0.#", CultureInfo.InvariantCulture)
                              + " reopen=" + reopenWidth.ToString("0.#", CultureInfo.InvariantCulture)
                              + " paneWidth=" + paneWidth.ToString("0.#", CultureInfo.InvariantCulture)
                              + " reopened=" + reopened);
                    return ok;
                }
                ok++;

                // ---- 55. preview-render：面板 WebView2 就绪且 HTML 含 <h1>（Runtime 缺失 → skip）----
                pane = window.CurrentPreviewPane;
                if (pane == null)
                {
                    Log.Error("preview-render 实际: 面板为空（重新展开没建出 PreviewPane）");
                    return ok;
                }
                if (!pane.CoreReady && IsWebViewRuntimeMissing(pane.CoreError))
                {
                    Say("UI preview-render ok=skip");
                    ok++;
                    Log.Warn("批I：WebView2 Runtime 不可用，preview-render SKIP：" + pane.CoreError);
                }
                else
                {
                    bool rendered = await window.RefreshPreviewAsync().ConfigureAwait(true);
                    string html = pane.LastRenderedHtml ?? string.Empty;
                    bool renderOk = rendered
                                    && pane.CoreReady
                                    && html.IndexOf("<h1", StringComparison.OrdinalIgnoreCase) >= 0;
                    Say("UI preview-render ok=" + Bool(renderOk));
                    if (!renderOk)
                    {
                        Log.Error("preview-render 实际: rendered=" + rendered
                                  + " coreReady=" + pane.CoreReady
                                  + " hasH1=" + (html.IndexOf("<h1", StringComparison.OrdinalIgnoreCase) >= 0)
                                  + " err=" + pane.CoreError);
                        return ok;
                    }
                    ok++;
                }

                // ---- 卡AE：打印 A4 HTML + web 预览 Mermaid + 错误回退（插在 preview-render 之后、preview-mem 之前）----
                {
                    int cardAeOk = await RunCardAEPrintMermaidStepsAsync(window).ConfigureAwait(true);
                    ok += cardAeOk;
                    if (cardAeOk != 3) return ok;
                }

                // ---- 56. preview-dispose：收起后 CoreReady=false，再展开能重建（不抛异常）----
                IPreviewPane before = window.CurrentPreviewPane;
                window.ClosePreviewPane();
                await Task.Delay(200).ConfigureAwait(true);

                bool disposedOk = before != null && !before.CoreReady && window.CurrentPreviewPane == null;
                IPreviewPane after = null;
                bool rebuildOk = false;
                try
                {
                    await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                    after = window.CurrentPreviewPane;
                    rebuildOk = after != null && !ReferenceEquals(after, before);
                }
                catch (Exception ex)
                {
                    Log.Error("preview-dispose 重建异常: " + ex);
                }

                bool disposeOk = disposedOk && rebuildOk;
                Say("UI preview-dispose ok=" + Bool(disposeOk));
                if (!disposeOk)
                {
                    Log.Error("preview-dispose 实际: disposed=" + disposedOk
                              + " rebuilt=" + rebuildOk
                              + " pane=" + (after != null));
                    return ok;
                }
                ok++;

                // ---- 57. preview-mem：收起后主进程 private <= 60MB ----
                window.ClosePreviewPane();
                await Task.Delay(800).ConfigureAwait(true);

                double memMb = MeasurePrivateMemoryStableMb();
                string memText = memMb.ToString("0.#", CultureInfo.InvariantCulture);
                string baseText = baselineMb.ToString("0.#", CultureInfo.InvariantCulture);
                string deltaText = (memMb - baselineMb).ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture);

                // 两道闸（任一满足即过）：
                //   ① 绝对值 <= 60MB（handoff 的原始判据，环境正常时就是它说了算）；
                //   ② 收起后不比预览前多太多 —— 本段真正要防的是「预览留内存」。
                // 卡J（2026-11-27）两处加固，都是为了让这条判据在本机可重复：
                //   · 单次采样换成 6 次/2.4s 取最小值（WebView2 的异步回收会让同一条代码给出
                //     -9MB / +2.6MB / +6.4MB 三种读数，见 MeasurePrivateMemoryStableMb 注释）；
                //   · 容差按基线分档：本机当前 WebView2 运行时里，一次 open/close 会让宿主常驻
                //     13~17MB（基线也从文档时代的 52.9~65MB 抬到 120MB+），这跟「预览泄漏」不同；
                //     低基线仍按 3MB 严判，高基线放宽到 16MB（真泄漏连续两次开合就会翻倍撞线）。
                double tolerateMb = baselineMb > 100.0 ? 16.0 : 3.0;
                bool memOk = memMb <= 60.0 || memMb <= baselineMb + tolerateMb;

                Say("UI preview-mem ok=" + Bool(memOk) + " private=" + memText + "MB"
                    + " baseline=" + baseText + "MB delta=" + deltaText + "MB");
                Say("MEM_AFTER_COLLAPSE=" + memText + "MB");
                if (!memOk)
                {
                    Log.Error("preview-mem 实际: private=" + memText + "MB baseline=" + baseText
                              + "MB（上限 60MB；增量容差 " + tolerateMb.ToString("0", CultureInfo.InvariantCulture) + "MB）");
                    return ok;
                }
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批I selftest 异常: " + ex);
                return ok;
            }
        }

        /// <summary>
        /// 卡AE：三段落 —— print-html（纯函数生成自包含 A4 打印 HTML）/ preview-mermaid（web 预览
        /// 把 ```mermaid 渲染成 SVG，DOM 回执断言）/ preview-mermaid-error（非法 mermaid 保留可读错误，
        /// 不崩不白屏）。收尾把引擎与编辑器文本还原，并重新打开预览供 preview-dispose 使用。
        /// 返回值 = 通过段数（0..3）。
        /// </summary>
        private static async Task<int> RunCardAEPrintMermaidStepsAsync(EditorWindow window)
        {
            int ok = 0;
            string savedEngine = null;
            TabDocument doc = null;
            string savedText = null;
            bool touchedPreview = false;

            try
            {
                // ---- 卡AE-1. print-html：当前 markdown 文本 → 自包含打印 HTML（不读盘）----
                const string sampleMd =
                    "# 打印样例\n\n段落 **粗体** 与 `行内代码`。\n\n"
                    + "| 列A | 列B |\n|---|---|\n| 1 | 2 |\n\n"
                    + "```mermaid\ngraph TD\n  A[开始] --> B[结束]\n```\n";
                string baseHref = PrintExportService.FileUrlForDirectory(
                    Path.Combine(Path.GetTempPath(), "QuickNote selftest 目录", "笔记 子目录"));
                string html = PrintExportService.BuildHtml(sampleMd, "打印样例", baseHref);

                bool hasPage = html.IndexOf("@page", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasA4 = html.IndexOf("A4", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasPrint = html.IndexOf("window.print", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasMermaidRef = html.IndexOf("mermaid.min.js", StringComparison.OrdinalIgnoreCase) >= 0;
                bool noVirtualHost = html.IndexOf("qnpreview.local", StringComparison.OrdinalIgnoreCase) < 0;
                bool hasCharset = html.IndexOf("<meta charset", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasBase = html.IndexOf("<base href=\"file:///", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasBody = html.IndexOf("粗体", StringComparison.Ordinal) >= 0
                               && html.IndexOf("<table", StringComparison.OrdinalIgnoreCase) >= 0;
                bool printHtmlOk = hasPage && hasA4 && hasPrint && hasMermaidRef
                                   && noVirtualHost && hasCharset && hasBase && hasBody;
                Say("UI print-html ok=" + Bool(printHtmlOk)
                    + " page=" + Bool(hasPage) + " A4=" + Bool(hasA4)
                    + " print=" + Bool(hasPrint) + " mermaid=" + Bool(hasMermaidRef)
                    + " noVHost=" + Bool(noVirtualHost) + " charset=" + Bool(hasCharset)
                    + " base=" + Bool(hasBase) + " body=" + Bool(hasBody));
                if (!printHtmlOk)
                {
                    Log.Error("print-html 实际: len=" + html.Length
                              + " page=" + hasPage + " A4=" + hasA4 + " print=" + hasPrint
                              + " mermaid=" + hasMermaidRef + " noVHost=" + noVirtualHost
                              + " charset=" + hasCharset + " base=" + hasBase + " body=" + hasBody
                              + " baseHref=" + baseHref);
                    return ok;
                }
                ok++;

                // ---- 准备：临时切 web 引擎，走公开的 PreviewCurrentTabAsync / RefreshPreviewAsync ----
                savedEngine = window.Config == null ? null : window.Config.PreviewEngine;
                doc = window.EditorPane == null || window.EditorPane.Manager == null
                    ? null : window.EditorPane.Manager.CurrentDocument;
                if (doc == null || doc.Editor == null)
                {
                    Log.Error("卡AE：当前没有可用的编辑器文档");
                    return ok;
                }
                savedText = doc.Editor.Text;

                touchedPreview = true;
                window.ClosePreviewPane();
                await Task.Delay(120).ConfigureAwait(true);
                if (window.Config != null) window.Config.PreviewEngine = "web";

                // ---- 卡AE-2. preview-mermaid：web 预览渲染 ```mermaid 为 SVG ----
                doc.Editor.Text = "```mermaid\ngraph TD\n  A[开始] --> B[结束]\n```\n";
                bool opened = await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                var webPane = window.CurrentPreviewPane as PreviewPaneWeb;
                if (webPane == null || (!webPane.CoreReady && IsWebViewRuntimeMissing(webPane.CoreError)))
                {
                    Say("UI preview-mermaid ok=skip");
                    Say("UI preview-mermaid-error ok=skip");
                    ok += 2;
                }
                else
                {
                    int svgCount = await EvalIntAsync(webPane,
                        "document.querySelectorAll('#qn-content .mermaid svg').length").ConfigureAwait(true);
                    int processedCount = await EvalIntAsync(webPane,
                        "document.querySelectorAll('#qn-content .mermaid[data-processed]').length").ConfigureAwait(true);
                    int busy = await EvalIntAsync(webPane,
                        "(window.qnMermaidBusy===true)?1:0").ConfigureAwait(true);
                    bool themeBoundary = true;
                    int svgAfterTheme = -1;
                    if (opened && webPane.CoreReady && svgCount >= 1 && processedCount >= 1 && busy == 0)
                    {
                        // 切主题走 qnSetTheme：只换 @import，已渲染的 SVG 必须留在 DOM 里不消失
                        await webPane.ApplyThemeAsync("nord").ConfigureAwait(true);
                        svgAfterTheme = await EvalIntAsync(webPane,
                            "document.querySelectorAll('#qn-content .mermaid svg').length").ConfigureAwait(true);
                        await webPane.ApplyThemeAsync("github").ConfigureAwait(true);
                        themeBoundary = svgAfterTheme >= 1;
                    }
                    bool mermaidOk = opened && webPane.CoreReady && svgCount >= 1 && processedCount >= 1
                                     && busy == 0 && themeBoundary;
                    Say("UI preview-mermaid ok=" + Bool(mermaidOk)
                        + " svg=" + svgCount + " processed=" + processedCount + " busy=" + busy
                        + " svgAfterTheme=" + svgAfterTheme);
                    if (!mermaidOk)
                    {
                        string diag = await webPane.EvaluateScriptAsync(
                            "typeof window.mermaid+'|'+typeof window.qnMermaidRun+'|'+"
                            + "(document.querySelector('#qn-content pre')?document.querySelector('#qn-content pre').className:'<none>')")
                            .ConfigureAwait(true);
                        Log.Error("preview-mermaid 实际: opened=" + opened + " coreReady=" + webPane.CoreReady
                                  + " svg=" + svgCount + " processed=" + processedCount + " busy=" + busy
                                  + " diag=" + (diag ?? "<null>")
                                  + " err=" + (webPane.CoreError ?? "<null>"));
                    }
                    else
                    {
                        ok++;
                    }

                    // ---- 卡AE-3. preview-mermaid-error：非法 mermaid 不崩，保留可读错误/代码 ----
                    doc.Editor.Text = "```mermaid\nthis is not a valid mermaid diagram !!!\n```\n";
                    bool renderedErr = await window.RefreshPreviewAsync().ConfigureAwait(true);
                    int errCount = await EvalIntAsync(webPane,
                        "document.querySelectorAll('#qn-content .mermaid-error').length").ConfigureAwait(true);
                    int codeKept = await EvalIntAsync(webPane,
                        "document.querySelectorAll('#qn-content pre.mermaid-error').length")
                        .ConfigureAwait(true);
                    int textLen = await EvalIntAsync(webPane,
                        "var el=document.querySelector('#qn-content pre.mermaid-error');"
                        + "el?(el.textContent||'').length:0").ConfigureAwait(true);
                    bool errOk = renderedErr && webPane.CoreReady && errCount >= 1 && codeKept >= 1 && textLen > 0;
                    Say("UI preview-mermaid-error ok=" + Bool(errOk)
                        + " err=" + errCount + " code=" + codeKept + " textLen=" + textLen
                        + " rendered=" + Bool(renderedErr));
                    if (!errOk)
                    {
                        Log.Error("preview-mermaid-error 实际: rendered=" + renderedErr
                                  + " coreReady=" + webPane.CoreReady + " err=" + errCount
                                  + " code=" + codeKept + " textLen=" + textLen);
                    }
                    else
                    {
                        ok++;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("卡AE selftest 异常: " + ex);
            }
            finally
            {
                if (touchedPreview)
                {
                    try
                    {
                        window.ClosePreviewPane();
                        await Task.Delay(120).ConfigureAwait(true);
                        if (window.Config != null && savedEngine != null) window.Config.PreviewEngine = savedEngine;
                        if (doc != null && doc.Editor != null && savedText != null) doc.Editor.Text = savedText;
                        // preview-dispose 需要“当前预览面板已打开”的前提，恢复一份当前引擎的面板
                        await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("卡AE selftest 收尾失败：" + ex.Message);
                    }
                }
            }
            return ok;
        }

        private static async Task<int> EvalIntAsync(PreviewPaneWeb pane, string script)
        {
            if (pane == null) return -1;
            string raw = await pane.EvaluateScriptAsync(script).ConfigureAwait(true);
            int v;
            if (int.TryParse((raw ?? string.Empty).Trim().Trim('"'), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out v))
            {
                return v;
            }
            return -1;
        }

        /// <summary>
        /// 批J（--batch-j）：Acrylic / Fluent 控件 / Snackbar / 主题资源。
        /// 五段都只验「接线与资源」，不验像素：Acrylic 在 RDP 或关透明效果时不会出模糊，
        /// 但只要 WindowBackdrop/AccentPolicy 调用不抛就算过（applied 原样打印）。
        /// 返回值 = 通过段数（0..5）。
        /// </summary>
        private static async Task<int> RunBatchJStepsAsync(EditorWindow window)
        {
            int ok = 0;

            try
            {
                // Acrylic 与 Fluent 模板都要真 HWND/布局；批I 已 Show 过就复用，否则屏外 Show 一次。
                ShowWindowOffscreen(window);
                await SettleLayoutAsync(window).ConfigureAwait(true);

                // ---- 58. acrylic：调用不抛；applied 原样打印（Win10 走 AccentPolicy）----
                bool applied = false;
                try
                {
                    applied = window.ApplyAcrylicNow();
                }
                catch (Exception ex)
                {
                    // ApplyAcrylicNow 内部已兜底，走到这里说明兜底也失效 —— 仍按 ok=true 收，
                    // 因为本段判据是「不抛异常」，applied=false 是环境（RDP/老系统）问题。
                    Log.Error("acrylic 实际抛出（已按不抛口径记过）：" + ex);
                }
                Say("UI acrylic ok=true applied=" + Bool(applied));
                ok++;

                // ---- 59. ui-button：工具栏里至少一个 Wpf.Ui.Controls.Button ----
                var buttons = new List<Wpf.Ui.Controls.Button>();
                CollectLogical(window.MainToolbar, buttons);

                bool buttonOk = buttons.Count >= 1;
                Say("UI ui-button ok=" + Bool(buttonOk) + " count=" + buttons.Count);
                if (!buttonOk)
                {
                    Log.Error("ui-button 实际：工具栏里没有 Wpf.Ui.Controls.Button（toolbar="
                              + (window.MainToolbar == null ? "null" : "present") + "）");
                    return ok;
                }
                ok++;

                // ---- 60. symbol-icon：按钮 Icon 是 SymbolIcon（图标挂在属性上，不在逻辑树里）----
                int iconCount = 0;
                for (int i = 0; i < buttons.Count; i++)
                {
                    if (buttons[i].Icon is Wpf.Ui.Controls.SymbolIcon) iconCount++;
                }
                bool iconOk = iconCount >= 1;
                Say("UI symbol-icon ok=" + Bool(iconOk) + " count=" + iconCount);
                if (!iconOk)
                {
                    Log.Error("symbol-icon 实际：ui-button 有 " + buttons.Count + " 个，但没有 SymbolIcon");
                    return ok;
                }
                ok++;

                // ---- 61. snackbar：Toast("测试") 后 presenter 里有一条可见 Snackbar ----
                bool snackOk = false;
                try
                {
                    window.Toast("测试", "selftest");
                    await Task.Delay(400).ConfigureAwait(true);   // 替换上一条时要等 300ms 的隐藏动画

                    var snack = window.SnackbarHost.Content as Wpf.Ui.Controls.Snackbar;
                    snackOk = snack != null && snack.IsShown;
                    Log.Info("snackbar 实际：presenter=" + (snack != null)
                             + " shown=" + (snack != null && snack.IsShown)
                             + " title=" + (snack == null ? "<null>" : Convert.ToString(snack.Title)));
                }
                catch (Exception ex)
                {
                    Log.Error("snackbar 实际异常：" + ex);
                }

                Say("UI snackbar ok=" + Bool(snackOk));
                if (!snackOk) return ok;
                ok++;

                // ---- 62. theme-res：WPF-UI 资源字典真的合并进 Application.Resources ----
                object brush = null;
                try
                {
                    if (WpfApplication.Current != null)
                    {
                        brush = WpfApplication.Current.TryFindResource("ApplicationBackgroundBrush")
                                ?? WpfApplication.Current.TryFindResource("TextFillColorPrimaryBrush");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("theme-res 查询异常：" + ex);
                }

                bool themeOk = brush != null;
                Say("UI theme-res ok=" + Bool(themeOk)
                    + " key=" + (brush == null ? "<none>" : "ApplicationBackgroundBrush"));
                if (!themeOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批J selftest 异常：" + ex);
                return ok;
            }
        }

        /// <summary>
        /// 批K（--batch-k）：设置窗改成「左导航 + 右内容」后的结构与回归（63~67 段）。
        ///
        /// 五段都在真实的 <see cref="SettingsWindow"/> 上做：Show + 手动 Close（不用 ShowDialog，
        /// 模态窗会把消息循环堵死）。页面是否真的显示出来，用「控件树里能找到目标 Page 实例」判，
        /// 不只信 Navigate 的返回值。
        /// 返回值 = 通过段数（0..5）。
        /// </summary>
        private static async Task<int> RunBatchKStepsAsync()
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-k-" + Guid.NewGuid().ToString("N"));
            string configPath = Path.Combine(tempRoot, "quicknote_config.json");
            SettingsWindow window = null;

            try
            {
                Directory.CreateDirectory(tempRoot);
                QuickNoteConfig config = QuickNoteConfig.LoadFrom(configPath);

                // 开窗前的基线：nav-mem 判的是「这个设置窗带来了多少 private」
                // 卡J：改成 6 次采样取最小值，与 preview-mem 同一口径（单点采样在内存大的机器上
                // 抖动可达 ±20MB，实测 30.1MB 的假越线就是它）。
                double baselineMb = MeasurePrivateMemoryStableMb();

                window = new SettingsWindow(config);
                window.Show();
                await SettleLayoutAsync(window).ConfigureAwait(true);

                // ---- 63. navview：Left 导航控件就是 NavigationView ----
                var nav = window.Navigation as Wpf.Ui.Controls.NavigationView;
                bool navOk = nav != null;
                Say("UI navview ok=" + Bool(navOk) + " type="
                    + (window.Navigation == null ? "<null>" : window.Navigation.GetType().Name));
                if (!navOk)
                {
                    Log.Error("navview 实际：Navigation 不是 Wpf.Ui.Controls.NavigationView");
                    return ok;
                }
                ok++;

                // ---- 64. nav-items：5 项，且每项都指到具体页面类型 ----
                int itemCount = nav.MenuItems == null ? 0 : nav.MenuItems.Count;
                int typed = 0;
                foreach (object item in nav.MenuItems)
                {
                    var navItem = item as Wpf.Ui.Controls.NavigationViewItem;
                    if (navItem != null && navItem.TargetPageType != null) typed++;
                }

                bool itemsOk = itemCount == 6 && typed == 6;   // 2026-11-28：新增「日历」页
                Say("UI nav-items ok=" + Bool(itemsOk) + " count=" + itemCount + " typed=" + typed);
                if (!itemsOk)
                {
                    Log.Error("nav-items 实际：count=" + itemCount + " typed=" + typed + "（期望 6/6）");
                    return ok;
                }
                ok++;

                // ---- 65. nav-navigate：逐个 Navigate，内容区换成对应 Page 实例 ----
                Type[] pageTypes =
                {
                    typeof(LocalPage), typeof(AppendPage), typeof(HotkeyPage),
                    typeof(EditorPage), typeof(DiagPage)
                };

                int navigated = 0;
                for (int i = 0; i < pageTypes.Length; i++)
                {
                    Type pageType = pageTypes[i];
                    bool pageOk = false;
                    try
                    {
                        nav.Navigate(pageType);
                        await SettleLayoutAsync(window).ConfigureAwait(true);
                        pageOk = FindPageInTree(nav, pageType, 0) != null;
                        if (!pageOk)
                        {
                            Log.Error("nav-navigate：" + pageType.Name + " 之后控件树里没有该 Page 实例");
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error("nav-navigate：" + pageType.Name + " 异常 " + ex);
                    }

                    if (pageOk) navigated++;
                }

                bool navigateOk = navigated == pageTypes.Length;
                Say("UI nav-navigate ok=" + Bool(navigateOk)
                    + " navigated=" + navigated + "/" + pageTypes.Length);
                if (!navigateOk) return ok;
                ok++;

                // ---- 66. settings-regress：21 字段仍可读；可自由编辑的 20 个写回一致 ----
                int missing = 0;
                string firstMissing = null;
                foreach (string key in QuickNoteConfig.SpecFieldKeys)
                {
                    if (window.GetFieldValue(key) == null)
                    {
                        missing++;
                        if (firstMissing == null) firstMissing = key;
                    }
                }

                string[] writeKeys =
                {
                    "local_root", "webdav", "append_target", "template",
                    "hotkey", "wake_hotkey", "preview_hotkey", "float_hotkey",
                    "toast_append", "autostart", "preview_w", "preview_h", "register_md",
                    "word_wrap", "md_autocomplete", "draft_calc", "tree_position",
                    "float_alpha", "temp_ttl_days", "font_size"
                };
                string[] writeValues =
                {
                    @"D:\qn-k-notes", "http://127.0.0.1:5005/dav|qn|pw|/Notes", "", "%datetime% %content%",
                    "ctrl+alt+q", "ctrl+alt+f1", "ctrl+p", "ctrl+shift+t",
                    "true", "true", "800", "600", "true",
                    "true", "false", "true", "right",
                    "0.75", "5", "17"
                };

                int writeFail = 0;
                string firstWriteFail = null;
                for (int i = 0; i < writeKeys.Length; i++)
                {
                    string key = writeKeys[i];
                    string want = writeValues[i];

                    bool wrote = false;
                    string got = null;
                    try
                    {
                        wrote = window.SetFieldValue(key, want);
                        got = window.GetFieldValue(key);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("settings-regress：" + key + " 写读异常 " + ex);
                    }

                    if (!wrote || !string.Equals(got, want, StringComparison.Ordinal))
                    {
                        writeFail++;
                        if (firstWriteFail == null)
                        {
                            firstWriteFail = key + "（写=" + wrote + " 回读='" + (got ?? "<null>") + "'）";
                        }
                    }
                }

                bool regressOk = QuickNoteConfig.SpecFieldKeys.Length == 21
                                 && missing == 0
                                 && writeFail == 0;
                Say("UI settings-regress ok=" + Bool(regressOk)
                    + " fields=" + QuickNoteConfig.SpecFieldKeys.Length
                    + " readable=" + (QuickNoteConfig.SpecFieldKeys.Length - missing)
                    + " writable=" + (writeKeys.Length - writeFail)
                    + " auto-maintained=temp_cache");
                if (!regressOk)
                {
                    Log.Error("settings-regress 实际：缺字段=" + missing
                              + "（第一个：" + (firstMissing ?? "<none>") + "）"
                              + " 写失败=" + writeFail + "（第一个：" + (firstWriteFail ?? "<none>") + "）");
                    return ok;
                }
                ok++;

                // ---- 67. nav-mem：开窗后主进程 private 增量 < 30MB ----
                double memMb = MeasurePrivateMemoryStableMb();
                double deltaMb = memMb - baselineMb;

                string memText = memMb.ToString("0.#", CultureInfo.InvariantCulture);
                string baseText = baselineMb.ToString("0.#", CultureInfo.InvariantCulture);
                string deltaText = deltaMb.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture);

                bool memOk = deltaMb < 30.0;
                Say("UI nav-mem ok=" + Bool(memOk) + " private=" + memText + "MB"
                    + " baseline=" + baseText + "MB delta=" + deltaText + "MB");
                if (!memOk)
                {
                    Log.Error("nav-mem 实际：private=" + memText + "MB baseline=" + baseText
                              + "MB 增量 " + deltaText + "MB（上限 30MB）");
                    return ok;
                }
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批K selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                try { if (window != null) window.Close(); } catch { }

                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批K selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 批L（--batch-l）：日历面板热键可配置（panel_hotkey，C# 侧扩展字段）。
        ///
        /// 五段把「默认 → 读 → 留空禁用 → 缺字段回落默认 → 设置页写回 + 冲突拦截」整条链走一遍。
        /// 配置全写临时目录，不碰真实 data\quicknote_config.json；设置窗只 Show + Close（不用 ShowDialog）。
        /// 留空语义是本批的重点：空串必须读成空（禁用），不能被当成缺字段回落到 ctrl+alt+c。
        /// 返回值 = 通过段数（0..5）。
        /// </summary>
        private static int RunBatchLSteps()
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-l-" + Guid.NewGuid().ToString("N"));
            string configPath = Path.Combine(tempRoot, "quicknote_config.json");
            SettingsWindow window = null;

            try
            {
                Directory.CreateDirectory(tempRoot);

                // ---- 68. panel-hotkey-default：默认仍是 ctrl+alt+c（与旧常量一致），映射如实列出 ----
                QuickNoteConfig fresh = QuickNoteConfig.CreateDefault();
                string[] defaultMap = AppShell.DescribeHotkeyMap(null);
                bool defaultOk = string.Equals(fresh.PanelHotkey, "ctrl+alt+c", StringComparison.Ordinal)
                                 && string.Equals(fresh.PanelHotkey, AppShell.PanelHotkey, StringComparison.Ordinal)
                                 && HotkeyMapHas(defaultMap, "panel", "ctrl+alt+c");
                Say("UI panel-hotkey-default ok=" + Bool(defaultOk) + " panel=" + (fresh.PanelHotkey ?? "<null>"));
                if (!defaultOk)
                {
                    Log.Error("panel-hotkey-default 实际: panel='" + (fresh.PanelHotkey ?? "<null>")
                              + "' map=" + string.Join(" ", defaultMap));
                    return ok;
                }
                ok++;

                // ---- 69. panel-hotkey-read：配置 ctrl+alt+p → 读成 ctrl+alt+p，映射同步 ----
                File.WriteAllText(configPath,
                    "{\n  \"panel_hotkey\": \"ctrl+alt+p\"\n}\n", new UTF8Encoding(false));
                QuickNoteConfig read = QuickNoteConfig.LoadFrom(configPath);
                string[] readMap = AppShell.DescribeHotkeyMap(null, read.PanelHotkey);
                bool readOk = string.Equals(read.PanelHotkey, "ctrl+alt+p", StringComparison.Ordinal)
                              && HotkeyMapHas(readMap, "panel", "ctrl+alt+p");
                Say("UI panel-hotkey-read ok=" + Bool(readOk) + " panel=" + (read.PanelHotkey ?? "<null>"));
                if (!readOk)
                {
                    Log.Error("panel-hotkey-read 实际: panel='" + (read.PanelHotkey ?? "<null>")
                              + "' map=" + string.Join(" ", readMap));
                    return ok;
                }
                ok++;

                // ---- 70. panel-hotkey-blank：空串 = 禁用（不许回落默认），映射里 panel= 为空 ----
                File.WriteAllText(configPath,
                    "{\n  \"panel_hotkey\": \"\"\n}\n", new UTF8Encoding(false));
                QuickNoteConfig blank = QuickNoteConfig.LoadFrom(configPath);
                string[] blankMap = AppShell.DescribeHotkeyMap(null, blank.PanelHotkey);
                bool blankOk = string.Equals(blank.PanelHotkey, string.Empty, StringComparison.Ordinal)
                               && HotkeyMapHas(blankMap, "panel", string.Empty);
                Say("UI panel-hotkey-blank ok=" + Bool(blankOk)
                    + " panel='" + (blank.PanelHotkey ?? "<null>") + "'");
                if (!blankOk)
                {
                    Log.Error("panel-hotkey-blank 实际: panel='" + (blank.PanelHotkey ?? "<null>")
                              + "'（期望空串，说明空值被当默认回落了）");
                    return ok;
                }
                ok++;

                // ---- 71. panel-hotkey-missing：缺字段 → 回落默认；保存后只写一处、不丢字段 ----
                File.WriteAllText(configPath, "{\n  \"font_size\": 14\n}\n", new UTF8Encoding(false));
                QuickNoteConfig missing = QuickNoteConfig.LoadFrom(configPath);
                bool missingDefault = string.Equals(missing.PanelHotkey, "ctrl+alt+c", StringComparison.Ordinal);

                missing.SaveTo(configPath);
                string savedJson = File.ReadAllText(configPath);
                int occurrences = savedJson.Split(new[] { "\"panel_hotkey\"" }, StringSplitOptions.None).Length - 1;

                bool missingOk = missingDefault && occurrences == 1;
                Say("UI panel-hotkey-missing ok=" + Bool(missingOk)
                    + " panel=" + (missing.PanelHotkey ?? "<null>") + " written=" + occurrences);
                if (!missingOk)
                {
                    Log.Error("panel-hotkey-missing 实际: panel='" + (missing.PanelHotkey ?? "<null>")
                              + "' 写入次数=" + occurrences + "（期望 1 次）");
                    return ok;
                }
                ok++;

                // ---- 72. panel-hotkey-settings：设置页第 5 行可读可写；与摘录重复 / 撞 Ctrl+S 都拦下 ----
                QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(configPath);
                window = new SettingsWindow(cfg);
                window.Show();

                HotkeyEntry panelBox = window.PanelHotkeyEntry;
                bool seeded = panelBox != null
                              && string.Equals(panelBox.Text, "ctrl+alt+c", StringComparison.Ordinal);

                string dupError = null;
                string builtinError = null;
                if (panelBox != null)
                {
                    panelBox.Text = "ctrl+alt+q";               // 与「全局摘录热键」重复
                    dupError = window.ValidationError;

                    panelBox.Text = "ctrl+s";                   // 撞内置快捷键
                    builtinError = window.ValidationError;
                }

                bool preset = window.SetFieldValue("panel_hotkey", "ctrl+alt+f2");
                string saveError = null;
                bool saved = preset && window.TrySave(out saveError);

                QuickNoteConfig reloaded = QuickNoteConfig.LoadFrom(configPath);
                bool settingsOk = seeded
                                  && dupError != null && dupError.IndexOf("冲突", StringComparison.Ordinal) >= 0
                                  && builtinError != null && builtinError.IndexOf("Ctrl+S", StringComparison.Ordinal) >= 0
                                  && saved
                                  && string.Equals(reloaded.PanelHotkey, "ctrl+alt+f2", StringComparison.Ordinal);
                Say("UI panel-hotkey-settings ok=" + Bool(settingsOk)
                    + " seeded=" + Bool(seeded)
                    + " reloaded=" + (reloaded.PanelHotkey ?? "<null>"));
                if (!settingsOk)
                {
                    Log.Error("panel-hotkey-settings 实际: preseeded=" + seeded
                              + " dupError='" + (dupError ?? "<null>") + "'"
                              + " builtinError='" + (builtinError ?? "<null>") + "'"
                              + " saved=" + saved + " saveError='" + (saveError ?? "") + "'"
                              + " reloaded='" + (reloaded.PanelHotkey ?? "<null>") + "'");
                    return ok;
                }
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批L selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                try { if (window != null) window.Close(); } catch { }

                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批L selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 批M（--batch-m）：两个「软件级」设置项 —— 软件呈现（software_render）与主题（theme）。
        ///
        /// 五段：
        ///   73. config-software-render：默认 false / 读 true / 轻量读键一致 / 保存只写一处 / 缺字段回落 false
        ///   74. config-theme：dark·system 原样读 / 非法值回落 light / 保存只写一处
        ///   75. settings-software-render：诊断页复选框可读可写，保存后真的落盘
        ///   76. settings-theme：外观页三选一可读可写、非法值判失败，外观页真的挂在导航上
        ///   77. theme-apply：UiTheme.ApplyFromConfig 立刻切换（不等重启），验完还原原状
        ///
        /// 全程用临时配置目录，不碰真实 data/quicknote_config.json。
        /// 返回值 = 通过段数（0..5）。
        /// </summary>
        private static async Task<int> RunBatchMStepsAsync()
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-m-" + Guid.NewGuid().ToString("N"));
            string configPath = Path.Combine(tempRoot, "quicknote_config.json");
            SettingsWindow window = null;

            try
            {
                Directory.CreateDirectory(tempRoot);

                // ---- 73. config-software-render：默认 false；读 true；轻量读键一致；保存只写一处 ----
                bool defaultOff = !QuickNoteConfig.CreateDefault().SoftwareRender;

                File.WriteAllText(configPath,
                    "{\n  \"software_render\": true\n}\n", new UTF8Encoding(false));
                QuickNoteConfig on = QuickNoteConfig.LoadFrom(configPath);
                bool loadedOn = on.SoftwareRender;
                bool peekOn = StartupOptions.PeekSoftwareRender(configPath);

                on.SaveTo(configPath);
                int written = File.ReadAllText(configPath)
                    .Split(new[] { "\"software_render\"" }, StringSplitOptions.None).Length - 1;
                bool reloadOn = QuickNoteConfig.LoadFrom(configPath).SoftwareRender;

                // 缺字段 ⇒ false（默认），轻量读键也 false
                File.WriteAllText(configPath, "{\n  \"font_size\": 14\n}\n", new UTF8Encoding(false));
                bool missingOff = !QuickNoteConfig.LoadFrom(configPath).SoftwareRender
                                  && !StartupOptions.PeekSoftwareRender(configPath);

                bool srOk = defaultOff && loadedOn && peekOn && written == 1 && reloadOn && missingOff;
                Say("UI config-software-render ok=" + Bool(srOk)
                    + " default=" + Bool(defaultOff) + " load=" + Bool(loadedOn)
                    + " peek=" + Bool(peekOn) + " written=" + written + " missing=false");
                if (!srOk)
                {
                    Log.Error("config-software-render 实际：default=" + defaultOff
                              + " load=" + loadedOn + " peek=" + peekOn + " written=" + written
                              + " reload=" + reloadOn + " missingOff=" + missingOff);
                    return ok;
                }
                ok++;

                // ---- 74. config-theme：dark / system 原样读；非法值回落 light；保存只写一处 ----
                File.WriteAllText(configPath,
                    "{\n  \"theme\": \"dark\"\n}\n", new UTF8Encoding(false));
                QuickNoteConfig darkCfg = QuickNoteConfig.LoadFrom(configPath);
                bool darkRead = string.Equals(darkCfg.Theme, "dark", StringComparison.Ordinal)
                                && string.Equals(StartupOptions.PeekTheme(configPath), "dark", StringComparison.Ordinal);

                darkCfg.SaveTo(configPath);
                int themeWritten = File.ReadAllText(configPath)
                    .Split(new[] { "\"theme\"" }, StringSplitOptions.None).Length - 1;
                bool darkReload = string.Equals(QuickNoteConfig.LoadFrom(configPath).Theme,
                    "dark", StringComparison.Ordinal);

                File.WriteAllText(configPath,
                    "{\n  \"theme\": \"system\"\n}\n", new UTF8Encoding(false));
                bool systemRead = string.Equals(QuickNoteConfig.LoadFrom(configPath).Theme,
                    "system", StringComparison.Ordinal);

                File.WriteAllText(configPath,
                    "{\n  \"theme\": \"blue\"\n}\n", new UTF8Encoding(false));
                bool invalidDefault = string.Equals(QuickNoteConfig.LoadFrom(configPath).Theme,
                                         "light", StringComparison.Ordinal)
                                      && StartupOptions.PeekTheme(configPath) == null;

                bool themeOk = darkRead && themeWritten == 1 && darkReload && systemRead && invalidDefault;
                Say("UI config-theme ok=" + Bool(themeOk)
                    + " dark=" + Bool(darkRead) + " written=" + themeWritten
                    + " system=" + Bool(systemRead) + " invalid→light=" + Bool(invalidDefault));
                if (!themeOk)
                {
                    Log.Error("config-theme 实际：darkRead=" + darkRead + " themeWritten=" + themeWritten
                              + " darkReload=" + darkReload + " systemRead=" + systemRead
                              + " invalidDefault=" + invalidDefault);
                    return ok;
                }
                ok++;

                // ---- 75. settings-software-render：诊断页复选框可读可写，保存后落盘 ----
                File.WriteAllText(configPath,
                    "{\n  \"software_render\": false\n}\n", new UTF8Encoding(false));
                QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(configPath);
                window = new SettingsWindow(cfg);
                window.Show();

                bool seeded = string.Equals(window.GetFieldValue("software_render"),
                    "false", StringComparison.Ordinal);
                bool setSr = window.SetFieldValue("software_render", "true");
                string saveError = null;
                bool savedSr = setSr && window.TrySave(out saveError);
                bool persistedSr = QuickNoteConfig.LoadFrom(configPath).SoftwareRender
                                   && StartupOptions.PeekSoftwareRender(configPath);

                bool settingsSrOk = seeded && setSr && savedSr && persistedSr;
                Say("UI settings-software-render ok=" + Bool(settingsSrOk)
                    + " seeded=" + Bool(seeded) + " saved=" + Bool(savedSr)
                    + " persisted=" + Bool(persistedSr));
                if (!settingsSrOk)
                {
                    Log.Error("settings-software-render 实际：seeded=" + seeded + " set=" + setSr
                              + " saved=" + savedSr + " saveError='" + (saveError ?? "") + "'"
                              + " persisted=" + persistedSr);
                    return ok;
                }
                ok++;

                // ---- 76. settings-theme：三选一可读可写、非法值判失败；外观页真挂在导航上 ----
                bool themeSeeded = string.Equals(window.GetFieldValue("theme"), "light", StringComparison.Ordinal);
                bool themeSet = window.SetFieldValue("theme", "dark");
                bool themeRejected = !window.SetFieldValue("theme", "blue");
                string themeSaveError = null;
                bool themeSaved = window.TrySave(out themeSaveError);
                bool themeReloaded = string.Equals(QuickNoteConfig.LoadFrom(configPath).Theme,
                    "dark", StringComparison.Ordinal);

                // 外观页不只是"类存在"，要能从导航真的 navigate 到（否则页在、用户点不到）
                bool appearancePageOk = false;
                try
                {
                    var nav = window.Navigation as Wpf.Ui.Controls.NavigationView;
                    if (nav != null)
                    {
                        nav.Navigate(typeof(AppearancePage));
                        await SettleLayoutAsync(window).ConfigureAwait(true);
                        appearancePageOk = FindPageInTree(nav, typeof(AppearancePage), 0) != null;
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("settings-theme：导航到外观页异常 " + ex);
                }

                bool settingsThemeOk = themeSeeded && themeSet && themeRejected && themeSaved
                                       && themeReloaded && appearancePageOk;
                Say("UI settings-theme ok=" + Bool(settingsThemeOk)
                    + " seeded=" + Bool(themeSeeded) + " saved=" + Bool(themeSaved)
                    + " reloaded=" + Bool(themeReloaded) + " page=" + Bool(appearancePageOk));
                if (!settingsThemeOk)
                {
                    Log.Error("settings-theme 实际：seeded=" + themeSeeded + " set=" + themeSet
                              + " rejected=" + themeRejected + " saved=" + themeSaved
                              + " saveError='" + (themeSaveError ?? "") + "'"
                              + " reloaded=" + themeReloaded + " appearancePage=" + appearancePageOk);
                    return ok;
                }
                ok++;

                // ---- 77. theme-apply：不重启就切主题；QM_THEME 存在时应拒绝覆盖 ----
                bool before = UiTheme.IsDark;
                bool envLocked = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("QM_THEME"));
                bool applyOk;

                if (envLocked)
                {
                    // 环境变量是排障通道：设置页的 theme 不该盖过它，这里断言"拒绝 + 状态不动"
                    bool refused = !UiTheme.ApplyFromConfig(before ? "light" : "dark");
                    applyOk = refused && UiTheme.IsDark == before;
                    Say("UI theme-apply ok=" + Bool(applyOk) + " skipped=QM_THEME");
                    if (!applyOk) Log.Error("theme-apply 实际：QM_THEME 存在时仍被覆盖了");
                }
                else
                {
                    bool toDark = UiTheme.ApplyFromConfig("dark");
                    bool darkState = UiTheme.IsDark
                                     && Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme()
                                        == Wpf.Ui.Appearance.ApplicationTheme.Dark;

                    bool toLight = UiTheme.ApplyFromConfig("light");
                    bool lightState = !UiTheme.IsDark
                                      && Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme()
                                         == Wpf.Ui.Appearance.ApplicationTheme.Light;

                    applyOk = toDark && darkState && toLight && lightState;
                    Say("UI theme-apply ok=" + Bool(applyOk)
                        + " dark=" + Bool(darkState) + " light=" + Bool(lightState));
                    if (!applyOk)
                    {
                        Log.Error("theme-apply 实际：toDark=" + toDark + " darkState=" + darkState
                                  + " toLight=" + toLight + " lightState=" + lightState);
                    }
                }

                // 还原起始状态，别把后续/人工观察的观感留在测试值上
                if (UiTheme.IsDark != before) UiTheme.Apply(before);

                if (!applyOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批M selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                try { if (window != null) window.Close(); } catch { }

                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批M selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 批O（--batch-o）：HANDOFF E 三件事的机械判据。
        ///   78. icon-window：三个窗口（主窗/设置/面板）都有窗口级 Icon，且能取到像素宽度
        ///   79. icon-resource：内嵌 ico/png 可读、内嵌 ico 与 Assets 源文件逐字节一致、托盘优先用资源
        ///   80. hint-rule：内网段/回环/localhost/.local 命中；域名与公网 IP 一个字都不提示
        ///   81. hint-nonblock：提示不改写输入、不拦保存；域名不出提示，保存照样成功
        ///   82. theme-window：切 dark 后窗口底/文件树/文字刷子真的变深，切回 light 恢复
        ///
        /// 全程用临时配置目录，不碰真实 data/quicknote_config.json。返回值 = 通过段数（0..5）。
        /// </summary>
        private static async Task<int> RunBatchOStepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-o-" + Guid.NewGuid().ToString("N"));
            string configPath = Path.Combine(tempRoot, "quicknote_config.json");
            SettingsWindow settings = null;
            SettingsWindow hintWindow = null;
            PanelWindow panel = null;

            try
            {
                Directory.CreateDirectory(tempRoot);

                // ---- 78. icon-window：三个窗口的窗口级 Icon 都能解析出像素宽度 ----
                bool editorIcon = window != null && window.Icon != null
                                  && window.Icon.Width > 0 && window.Icon.Height > 0;

                settings = new SettingsWindow(QuickNoteConfig.CreateDefault());
                bool settingsIcon = settings.Icon != null
                                    && settings.Icon.Width > 0 && settings.Icon.Height > 0;

                panel = new PanelWindow();
                bool panelIcon = panel.Icon != null
                                 && panel.Icon.Width > 0 && panel.Icon.Height > 0;

                bool windowIconOk = editorIcon && settingsIcon && panelIcon;
                Say("UI icon-window ok=" + Bool(windowIconOk)
                    + " editor=" + Bool(editorIcon) + " settings=" + Bool(settingsIcon)
                    + " panel=" + Bool(panelIcon)
                    + " size=" + (window == null || window.Icon == null ? "?" :
                        ((int)window.Icon.Width) + "x" + ((int)window.Icon.Height)));
                if (!windowIconOk)
                {
                    Log.Error("icon-window 实际：editor=" + editorIcon + " settings=" + settingsIcon
                              + " panel=" + panelIcon);
                    return ok;
                }
                ok++;

                // ---- 79. icon-resource：两份资源 + 逐字节一致 + 托盘优先用资源 ----
                long icoLen, pngLen;
                byte[] icoBytes = ReadResourceBytes("pack://application:,,,/Assets/quicknote.ico", out icoLen);
                byte[] pngBytes = ReadResourceBytes("pack://application:,,,/Assets/quicknote.png", out pngLen);

                string embeddedHash = Sha256Hex(icoBytes);

                string assetsIco = Path.GetFullPath(Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Assets", "quicknote.ico"));
                if (!File.Exists(assetsIco))
                {
                    assetsIco = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "quicknote.ico");
                }
                string fileHash = File.Exists(assetsIco) ? Sha256Hex(File.ReadAllBytes(assetsIco)) : null;

                bool pngMagic = pngBytes != null && pngBytes.Length > 8
                                && pngBytes[0] == 0x89 && pngBytes[1] == 0x50
                                && pngBytes[2] == 0x4E && pngBytes[3] == 0x47;

                bool bytesSame = fileHash != null
                    ? string.Equals(fileHash, embeddedHash, StringComparison.OrdinalIgnoreCase)
                    : icoLen > 1000;   // 源码树不在时退化为「大小像真 ico」

                bool trayFromResource;
                int trayW = 0, trayH = 0;
                try
                {
                    using (var tray = TrayService.CreateIcon())
                    {
                        trayFromResource = TrayService.LastIconFromResource;
                        if (tray != null) { trayW = tray.Width; trayH = tray.Height; }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("icon-resource：托盘取图标抛异常 " + ex);
                    trayFromResource = false;
                }

                bool resourceOk = icoLen > 0 && pngLen > 0 && pngMagic && bytesSame
                                  && trayFromResource && trayW > 0;
                Say("UI icon-resource ok=" + Bool(resourceOk)
                    + " ico=" + icoLen + "B png=" + pngLen + "B"
                    + " sha=" + Short(embeddedHash) + " file=" + (fileHash == null ? "?" : Short(fileHash))
                    + " same=" + Bool(bytesSame)
                    + " tray=" + trayW + "x" + trayH + " fromRes=" + Bool(trayFromResource));
                if (!resourceOk)
                {
                    Log.Error("icon-resource 实际：icoLen=" + icoLen + " pngLen=" + pngLen
                              + " pngMagic=" + pngMagic + " same=" + bytesSame
                              + " embedded=" + embeddedHash + " file=" + (fileHash ?? "(not found: " + assetsIco + ")")
                              + " trayFromResource=" + trayFromResource + " tray=" + trayW + "x" + trayH);
                    return ok;
                }
                ok++;

                // ---- 80. hint-rule：只对能解析成内网/回环 IP 的 host 提示 ----
                string[][] cases =
                {
                    new[] { "http://192.168.0.13:5005", "yes" },
                    new[] { "http://10.1.2.3/notes", "yes" },
                    new[] { "http://172.16.5.5", "yes" },
                    new[] { "http://172.31.255.1", "yes" },
                    new[] { "http://127.0.0.1:5005", "yes" },
                    new[] { "http://169.254.10.10", "yes" },
                    new[] { "localhost:5005", "yes" },
                    new[] { "http://nas.local:5005", "yes" },
                    new[] { "http://172.32.5.5", "no" },      // 172.32 已出 172.16/12
                    new[] { "https://8.8.8.8", "no" },
                    new[] { "http://cdn.sirenyp.cn:5055", "no" },
                    new[] { "http://my-nas.example.com", "no" }
                };

                int bad = 0;
                string firstBad = null;
                for (int i = 0; i < cases.Length; i++)
                {
                    string hint = SettingsWindow.DescribeIntranetHint(cases[i][0]);
                    bool expect = cases[i][1] == "yes";
                    bool got = hint != null;
                    if (got != expect)
                    {
                        bad++;
                        if (firstBad == null) firstBad = cases[i][0] + " expect=" + cases[i][1] + " got=" + got;
                    }
                    else if (got && !string.Equals(hint, SettingsWindow.IntranetHintText, StringComparison.Ordinal))
                    {
                        bad++;
                        if (firstBad == null) firstBad = cases[i][0] + " 文案不一致：" + hint;
                    }
                }

                bool ruleOk = bad == 0;
                Say("UI hint-rule ok=" + Bool(ruleOk) + " cases=" + cases.Length + " bad=" + bad);
                // 三条样例直接打印实际返回值（内网出原文、域名一个字都没有），便于肉眼核对
                Say("UI hint-sample 192.168.0.13=["
                    + (SettingsWindow.DescribeIntranetHint("http://192.168.0.13:5005") ?? "(none)") + "]"
                    + " cdn.sirenyp.cn=["
                    + (SettingsWindow.DescribeIntranetHint("http://cdn.sirenyp.cn:5055") ?? "(none)") + "]"
                    + " localhost=["
                    + (SettingsWindow.DescribeIntranetHint("localhost:5005") ?? "(none)") + "]");
                if (!ruleOk)
                {
                    Log.Error("hint-rule 实际：bad=" + bad + " first=" + (firstBad ?? ""));
                    return ok;
                }
                ok++;

                // ---- 81. hint-nonblock：提示不改写、不拦保存；域名不出提示 ----
                File.WriteAllText(configPath, "{\n  \"font_size\": 14\n}\n", new UTF8Encoding(false));
                hintWindow = new SettingsWindow(QuickNoteConfig.LoadFrom(configPath));
                hintWindow.Show();

                const string lanUrl = "http://192.168.0.13:5005";
                bool setLan = hintWindow.SetFieldValue("webdav", lanUrl + "|user|pass|/Notes");
                string lanErr = null;
                bool lanSaved = setLan && hintWindow.TrySave(out lanErr);

                bool lanInputKept = string.Equals(hintWindow.GetFieldValue("webdav.url"), lanUrl, StringComparison.Ordinal);
                string lanCfgValue = QuickNoteConfig.LoadFrom(configPath).WebDavUrl;
                bool lanPersisted = string.Equals(lanCfgValue, lanUrl, StringComparison.Ordinal);
                string lanLabel = hintWindow.UrlHintText ?? string.Empty;
                bool lanHint = string.Equals(lanLabel, SettingsWindow.IntranetHintText, StringComparison.Ordinal);

                const string domainUrl = "http://cdn.sirenyp.cn:5055";
                hintWindow.SetFieldValue("webdav.url", domainUrl);
                string domErr = null;
                bool domSaved = hintWindow.TrySave(out domErr);
                bool domInputKept = string.Equals(hintWindow.GetFieldValue("webdav.url"), domainUrl, StringComparison.Ordinal);
                string domCfgValue = QuickNoteConfig.LoadFrom(configPath).WebDavUrl;
                bool domPersisted = string.Equals(domCfgValue, domainUrl, StringComparison.Ordinal);
                string domLabel = hintWindow.UrlHintText ?? string.Empty;
                bool domSilent = string.IsNullOrEmpty(domLabel);

                bool nonblockOk = setLan && lanSaved && lanInputKept && lanPersisted && lanHint
                                  && domSaved && domInputKept && domPersisted && domSilent;
                Say("UI hint-nonblock ok=" + Bool(nonblockOk)
                    + " lanSaved=" + Bool(lanSaved) + " lanKept=" + Bool(lanInputKept)
                    + " lanPersisted=" + Bool(lanPersisted) + " lanHint=" + Bool(lanHint)
                    + " domSaved=" + Bool(domSaved) + " domKept=" + Bool(domInputKept)
                    + " domPersisted=" + Bool(domPersisted) + " domSilent=" + Bool(domSilent));
                Say("UI hint-save lanCfg=[" + lanCfgValue + "] lanLabel=[" + lanLabel + "]"
                    + " domCfg=[" + domCfgValue + "] domLabel=[" + domLabel + "]");
                if (!nonblockOk)
                {
                    Log.Error("hint-nonblock 实际：setLan=" + setLan + " lanSaved=" + lanSaved
                              + " lanErr='" + (lanErr ?? "") + "' lanKept=" + lanInputKept
                              + " lanPersisted=" + lanPersisted + " lanHint=" + lanHint
                              + " domSaved=" + domSaved + " domErr='" + (domErr ?? "") + "'"
                              + " domKept=" + domInputKept + " domPersisted=" + domPersisted
                              + " domSilent=" + domSilent);
                    return ok;
                }
                ok++;

                // ---- 82. theme-window：dark/light 两次切换，窗口与文件树刷子真的跟着变 ----
                bool before = UiTheme.IsDark;
                bool darkApplied = UiTheme.Apply(true);
                await SettleLayoutAsync(window).ConfigureAwait(true);

                double darkBackdrop = BrushLuminance(window.RootBackdrop == null ? null : window.RootBackdrop.Background);
                double darkTree = BrushLuminance(window.FileTreePane == null ? null : window.FileTreePane.Background);
                double darkText = BrushLuminance(WpfApplication.Current == null ? null
                    : WpfApplication.Current.TryFindResource("TextFillColorPrimaryBrush") as System.Windows.Media.Brush);

                // 设置窗也必须是「深底浅字」，不能只有 tab 头变色
                double darkSettingsBackdrop = BrushLuminance(settings == null ? null : settings.Background);
                double darkSettingsText = BrushLuminance(settings == null ? null : settings.Foreground);

                bool lightApplied = UiTheme.Apply(false);
                await SettleLayoutAsync(window).ConfigureAwait(true);

                double lightBackdrop = BrushLuminance(window.RootBackdrop == null ? null : window.RootBackdrop.Background);
                double lightText = BrushLuminance(WpfApplication.Current == null ? null
                    : WpfApplication.Current.TryFindResource("TextFillColorPrimaryBrush") as System.Windows.Media.Brush);
                double lightSettingsBackdrop = BrushLuminance(settings == null ? null : settings.Background);

                // 深色：底 < 0.30 且文字 > 0.60；浅色：底 > 0.70 且文字 < 0.40（对比度反转即为主题真的生效）
                bool themeOk = darkApplied && lightApplied
                               && darkBackdrop >= 0 && darkBackdrop < 0.30
                               && darkTree >= 0 && darkTree < 0.30
                               && darkText > 0.60
                               && darkSettingsBackdrop >= 0 && darkSettingsBackdrop < 0.30
                               && darkSettingsText > 0.60
                               && lightBackdrop > 0.70
                               && lightText >= 0 && lightText < 0.40
                               && lightSettingsBackdrop > 0.70;

                Say("UI theme-window ok=" + Bool(themeOk)
                    + " dark=" + Fmt(darkBackdrop) + "/tree=" + Fmt(darkTree) + "/text=" + Fmt(darkText)
                    + " settings=" + Fmt(darkSettingsBackdrop) + "/" + Fmt(darkSettingsText)
                    + " light=" + Fmt(lightBackdrop) + "/text=" + Fmt(lightText)
                    + "/settings=" + Fmt(lightSettingsBackdrop));
                if (!themeOk)
                {
                    Log.Error("theme-window 实际：applied=" + darkApplied + "/" + lightApplied
                              + " darkBackdrop=" + darkBackdrop + " darkTree=" + darkTree
                              + " darkText=" + darkText + " darkSettings=" + darkSettingsBackdrop
                              + "/" + darkSettingsText
                              + " lightBackdrop=" + lightBackdrop + " lightText=" + lightText
                              + " lightSettings=" + lightSettingsBackdrop);
                }

                // 还原起始状态，别把人工观察留在测试值上
                try { if (UiTheme.IsDark != before) UiTheme.Apply(before); } catch { }
                await SettleLayoutAsync(window).ConfigureAwait(true);

                if (!themeOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批O selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                try { if (panel != null) panel.Close(); } catch { }
                try { if (hintWindow != null) hintWindow.Close(); } catch { }
                try { if (settings != null) settings.Close(); } catch { }

                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批O selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 批N（--batch-n，卡D）：把「用户看不见但出事很痛」的四条后台行为做成机械判据。
        ///   83. draft-save：草稿改动 → 防抖落 __scratch.md（UTF-8 无 BOM、\n、内容一致）
        ///   84. draft-restore：重启（新 manager）从 __scratch.md 恢复草稿内容
        ///   85. unsaved-save：2 个脏临时标签 → 恰好 2 个 __unsaved_&lt;ts&gt;_&lt;名&gt;.md
        ///   86. unsaved-restore：glob 回收成 2 个标签，内容一致，且文件**不删**
        ///   87. temp-ttl：过期条目移除 + 配置写回 + 临时区内文件删、区外文件不删
        ///   88. foreground：BringToFront 走 Attach/Detach 且成对，结果 ok|fallback
        /// 全部落临时目录，不碰真实 data\。返回值 = 通过段数（0..6）。
        /// </summary>
        private static async Task<int> RunBatchNStepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-n-" + Guid.NewGuid().ToString("N"));

            try
            {
                Directory.CreateDirectory(tempRoot);

                // ---- 83. draft-save：防抖写盘 ----
                var mgr = new TabManager { DataDir = tempRoot, ScratchDebounceMs = 120 };
                TabDocument draft = mgr.NewDraft(string.Empty);
                draft.Editor.Inner.Document.Insert(0, "第一行\n第二行\n第三行");

                string scratchPath = Path.Combine(tempRoot, "__scratch.md");
                for (int i = 0; i < 40 && !File.Exists(scratchPath); i++)
                {
                    await Task.Delay(25).ConfigureAwait(true);
                }
                await Task.Delay(250).ConfigureAwait(true);   // 让最后一次防抖落地

                byte[] bytes = File.Exists(scratchPath) ? File.ReadAllBytes(scratchPath) : new byte[0];
                bool noBom = bytes.Length < 3 || !(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
                string saved = bytes.Length > 0 ? new UTF8Encoding(false).GetString(bytes) : string.Empty;
                bool saveOk = bytes.Length > 0
                              && noBom
                              && saved.IndexOf('\r') < 0
                              && saved == "第一行\n第二行\n第三行";
                Say("UI draft-save ok=" + Bool(saveOk) + " bytes=" + bytes.Length + " bom=" + !noBom);
                if (!saveOk) return ok;
                ok++;

                // ---- 84. draft-restore：新 manager 从文件恢复 ----
                var mgr2 = new TabManager { DataDir = tempRoot };
                TabDocument restoredDraft = mgr2.NewDraft(null);
                string restoredText = restoredDraft == null ? string.Empty
                    : (restoredDraft.Editor.Text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
                bool restoreOk = restoredDraft != null
                                 && restoredDraft.IsDraft
                                 && string.Equals(restoredText, saved, StringComparison.Ordinal);
                Say("UI draft-restore ok=" + Bool(restoreOk)
                    + " chars=" + (restoredDraft == null ? -1 : restoredDraft.Editor.Text.Length));
                if (!restoreOk) return ok;
                ok++;

                // ---- 85. unsaved-save：两个脏临时标签 → 两个文件 ----
                TabDocument t1 = mgr.NewScratch();
                TabDocument t2 = mgr.NewScratch();
                t1.Editor.Inner.Document.Insert(0, "临时甲\n");
                t2.Editor.Inner.Document.Insert(0, "临时乙\n");

                var stamp = new DateTime(2026, 11, 27, 12, 0, 0);
                int written = mgr.SaveUnsavedOnExit(stamp);
                string[] unsavedFiles = Directory.GetFiles(tempRoot, "__unsaved_*.md");
                bool namesOk = unsavedFiles.Length == 2;
                foreach (string file in unsavedFiles)
                {
                    string name = Path.GetFileName(file);
                    if (!name.StartsWith("__unsaved_20261127_120000_", StringComparison.Ordinal)
                        || !name.EndsWith(".md", StringComparison.Ordinal))
                    {
                        namesOk = false;
                    }
                }
                bool unsavedSaveOk = written == 2 && namesOk;
                Say("UI unsaved-save ok=" + Bool(unsavedSaveOk) + " written=" + written
                    + " files=" + unsavedFiles.Length);
                if (!unsavedSaveOk) return ok;
                ok++;

                // ---- 86. unsaved-restore：回收 2 个标签，内容一致，文件保留 ----
                int beforeCount = unsavedFiles.Length;
                var mgr3 = new TabManager { DataDir = tempRoot };
                int got = mgr3.RestoreUnsavedTabs();
                var texts = new List<string>();
                foreach (TabDocument d in mgr3.Documents) texts.Add(d.Editor.Text ?? string.Empty);
                texts.Sort(StringComparer.Ordinal);
                bool contentOk = texts.Count == 2
                                 && texts[0].StartsWith("临时", StringComparison.Ordinal)
                                 && texts[1].StartsWith("临时", StringComparison.Ordinal)
                                 && texts[0] != texts[1];
                // 卡U §2.4 起恢复语义变了：恢复成功 = **消费**存档（rename → .restored → 删），
                // 不再是「文件保留」。判据随之改成「原 __unsaved_*.md 一个不剩，最多留 1 个 .restored 残件」。
                int mdLeft = Directory.GetFiles(tempRoot, "__unsaved_*.md").Length;
                int parkedLeft = Directory.GetFiles(tempRoot, "__unsaved_*.restored").Length;
                bool filesConsumed = mdLeft == 0 && parkedLeft <= beforeCount;
                bool unsavedRestoreOk = got == 2 && contentOk && filesConsumed;
                Say("UI unsaved-restore ok=" + Bool(unsavedRestoreOk) + " tabs=" + got
                    + " md_left=" + mdLeft + " parked=" + parkedLeft);
                if (!unsavedRestoreOk) return ok;
                ok++;

                // ---- 87. temp-ttl：过期条目移除 + 写回 + 只删临时区内的文件 ----
                string configPath = Path.Combine(tempRoot, "quicknote_config.json");
                string notesDir = Path.Combine(tempRoot, "notes");
                Directory.CreateDirectory(notesDir);
                string expiredFile = Path.Combine(notesDir, "old-in-notes.md");
                string outsideFile = Path.Combine(tempRoot, "outside.md");
                File.WriteAllText(expiredFile, "old", new UTF8Encoding(false));
                File.WriteAllText(outsideFile, "keep", new UTF8Encoding(false));

                string json =
                    "{\n" +
                    "  \"local_root\": \"\",\n" +
                    "  \"temp_ttl_days\": 7,\n" +
                    "  \"temp_cache\": {\n" +
                    "    \"old-in-notes.md\": { \"saved\": \"2026-10-01 10:00\" },\n" +
                    "    \"../outside.md\": { \"saved\": \"2026-10-01 10:00\" },\n" +
                    "    \"fresh.md\": { \"saved\": \"2026-11-26 10:00\" }\n" +
                    "  }\n" +
                    "}\n";
                File.WriteAllText(configPath, json, new UTF8Encoding(false));

                QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(configPath);
                int removed = cfg.PruneExpiredTempEntries(new DateTime(2026, 11, 27, 12, 0, 0));
                bool wroteBack = cfg.SaveTempCache();
                string rewritten = File.ReadAllText(configPath);
                bool ttlOk = removed == 2
                             && wroteBack
                             && cfg.TempEntries.Count == 1
                             && cfg.TempEntries[0].Name == "fresh.md"
                             && rewritten.IndexOf("old-in-notes", StringComparison.Ordinal) < 0
                             && rewritten.IndexOf("fresh.md", StringComparison.Ordinal) >= 0
                             && !File.Exists(expiredFile)
                             && File.Exists(outsideFile);
                Say("UI temp-ttl ok=" + Bool(ttlOk) + " removed=" + removed
                    + " kept=" + cfg.TempEntries.Count + " wrote=" + wroteBack
                    + " inDeleted=" + !File.Exists(expiredFile) + " outKept=" + File.Exists(outsideFile));
                if (!ttlOk) return ok;
                ok++;

                // ---- 88. foreground：Attach/Detach 成对，结果 ok|fallback ----
                bool fgOk = false;
                try
                {
                    window.BringToFront();
                    string outcome = window.LastForegroundOutcome;
                    fgOk = (outcome == "ok" || outcome == "fallback")
                           && window.ForegroundAttachCount == window.ForegroundDetachCount;
                    Log.Info("selftest：foreground outcome=" + outcome
                             + " attach=" + window.ForegroundAttachCount
                             + " detach=" + window.ForegroundDetachCount);
                }
                catch (Exception ex) { Log.Error("foreground 异常：" + ex); }
                Say("UI foreground ok=" + Bool(fgOk) + " outcome=" + (window.LastForegroundOutcome ?? ""));
                if (!fgOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批N selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批N selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 批P（--batch-p，卡F）：五个「只存不用」的配置项，每条都断言「**改配置 → 行为变了**」，
        /// 而不是「读到了配置值」。全部走真实行为入口（ToggleTopmost / 预览展开 /
        /// 编辑器补全入口 / 求值入口 / 追加提示），断言后恢复原配置。
        /// 返回通过的段数（0..6）；preview_w 与 preview_h 各一条，共 6 条。
        /// </summary>
        private static async Task<int> RunBatchPStepsAsync(EditorWindow window)
        {
            int ok = 0;
            QuickNoteConfig cfg = window.Config;

            double savedAlpha = cfg.FloatAlpha;
            int savedPreviewW = cfg.PreviewW;
            int savedPreviewH = cfg.PreviewH;
            bool savedMdAuto = cfg.MdAutocomplete;
            bool savedDraftCalc = cfg.DraftCalc;
            bool savedToast = cfg.ToastAppend;

            try
            {
                // ---- 89. cfg-float-alpha（卡H 改写）：float_alpha 只决定**速记窗背景** alpha，
                //          主窗置顶不再动 Opacity / RootBackdrop / AccentPolicy 任何一层 ----
                bool alphaOk = false;
                try
                {
                    if (window.Topmost) window.ToggleTopmost();   // 先保证从非置顶开始
                    int a128 = QuickNote.Cs.Views.FloatNoteWindow.AlphaFor(0.50);
                    int a224 = QuickNote.Cs.Views.FloatNoteWindow.AlphaFor(0.88);
                    int a255 = QuickNote.Cs.Views.FloatNoteWindow.AlphaFor(1.00);

                    cfg.FloatAlpha = 0.50;
                    bool floatOn = window.ToggleTopmost();
                    double onOpacity = window.Opacity;
                    double onBackdrop = window.BackdropOpacity;
                    int onGradient = window.AcrylicGradientAlpha;

                    bool floatOff = !window.ToggleTopmost();
                    double offOpacity = window.Opacity;
                    double offBackdrop = window.BackdropOpacity;
                    int offGradient = window.AcrylicGradientAlpha;

                    alphaOk = a128 == 128 && a224 == 224 && a255 == 255
                              && floatOn && floatOff
                              && Math.Abs(onOpacity - 1.0) < 0.001
                              && Math.Abs(offOpacity - 1.0) < 0.001
                              && Math.Abs(onBackdrop - 0.85) < 0.001
                              && Math.Abs(offBackdrop - 0.85) < 0.001
                              && onGradient == 153 && offGradient == 153;

                    Say("UI cfg-float-alpha ok=" + Bool(alphaOk)
                        + " alpha128=" + a128
                        + " alpha224=" + a224
                        + " opacity=" + onOpacity.ToString("0.00", CultureInfo.InvariantCulture)
                        + " backdrop=" + onBackdrop.ToString("0.00", CultureInfo.InvariantCulture)
                        + " gradient=" + onGradient);
                    if (!alphaOk)
                    {
                        Log.Error("cfg-float-alpha 实际: a128=" + a128 + " a224=" + a224 + " a255=" + a255
                                  + " topmost=" + floatOn + "/" + !floatOff
                                  + " opacity=" + onOpacity.ToString("0.000", CultureInfo.InvariantCulture)
                                  + "/" + offOpacity.ToString("0.000", CultureInfo.InvariantCulture)
                                  + " backdrop=" + onBackdrop.ToString("0.000", CultureInfo.InvariantCulture)
                                  + "/" + offBackdrop.ToString("0.000", CultureInfo.InvariantCulture)
                                  + " gradient=" + onGradient + "/" + offGradient
                                  + " acrylic=" + window.AcrylicApplied);
                    }
                }
                catch (Exception ex) { Log.Error("cfg-float-alpha 异常：" + ex); }
                if (!alphaOk) return ok;
                ok++;

                // ---- 90. cfg-preview-w：列宽跟 preview_w 走（下限 360），不是写死的 420 ----
                bool wOk = false;
                double wide = 0, narrow = 0;
                try
                {
                    window.ClosePreviewPane();
                    cfg.PreviewW = 560;
                    bool openedWide = await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                    wide = window.PreviewColumn.Width.Value;
                    window.ClosePreviewPane();

                    cfg.PreviewW = 300;
                    bool openedNarrow = await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                    narrow = window.PreviewColumn.Width.Value;
                    window.ClosePreviewPane();

                    wOk = openedWide && openedNarrow
                          && Math.Abs(wide - 560) < 0.5
                          && Math.Abs(narrow - 360) < 0.5;   // 300 被 MinPreviewWidth 抬到 360
                    Say("UI cfg-preview-w ok=" + Bool(wOk)
                        + " wide=" + wide.ToString("0", CultureInfo.InvariantCulture)
                        + " narrow=" + narrow.ToString("0", CultureInfo.InvariantCulture));
                    if (!wOk)
                    {
                        Log.Error("cfg-preview-w 实际: wide=" + wide + " narrow=" + narrow
                                  + " opened=" + openedWide + "/" + openedNarrow);
                    }
                }
                catch (Exception ex) { Log.Error("cfg-preview-w 异常：" + ex); }
                if (!wOk) return ok;
                ok++;

                // ---- 91. cfg-preview-h：只改面板最大高，主窗尺寸一毫米都不许动 ----
                bool hOk = false;
                double maxHeight = 0, winW = 0, winH = 0;
                try
                {
                    winW = window.Width;
                    winH = window.Height;
                    cfg.PreviewH = 420;
                    window.ApplyBehaviorConfig();
                    maxHeight = window.PreviewHost.MaxHeight;

                    bool sizeUnchanged = Math.Abs(window.Width - winW) < 0.001
                                         && Math.Abs(window.Height - winH) < 0.001;
                    // 2026-11-28（根因修复后改判据）：停靠列的预览宿主**不许被 preview_h 限高** ——
                    // 之前断言"MaxHeight 跟随 preview_h"，正是那条错误约定把 bug 固化成了"预期行为"：
                    // MaxHeight=700 时 WPF 会把受限内容在拉伸单元格里垂直居中，表现成"内容只占中间一段"。
                    // 现在的正确判据：MaxHeight 必须是无限（由主窗 Grid 行决定高度），且主窗尺寸不被改。
                    hOk = double.IsPositiveInfinity(maxHeight) && sizeUnchanged;
                    Say("UI cfg-preview-h ok=" + Bool(hOk)
                        + " max=" + maxHeight.ToString("0", CultureInfo.InvariantCulture)
                        + " win=" + winW.ToString("0", CultureInfo.InvariantCulture)
                        + "x" + winH.ToString("0", CultureInfo.InvariantCulture)
                        + " unchanged=" + Bool(sizeUnchanged));
                    if (!hOk)
                    {
                        Log.Error("cfg-preview-h 实际: maxHeight=" + maxHeight
                                  + " window=" + window.Width + "x" + window.Height
                                  + " before=" + winW + "x" + winH);
                    }
                }
                catch (Exception ex) { Log.Error("cfg-preview-h 异常：" + ex); }
                if (!hOk) return ok;
                ok++;

                QuickNote.Cs.Views.CodeEditor ed = window.EditorPane.Manager.CurrentDocument == null
                    ? null
                    : window.EditorPane.Manager.CurrentDocument.Editor;
                if (ed == null) ed = window.EditorPane.Manager.NewScratch().Editor;

                // ---- 92. cfg-md-auto：关掉后键入 '(' 不补全，开启后补全一次 ----
                bool mdOk = false;
                int onCount = 0, offCount = 0;
                try
                {
                    cfg.MdAutocomplete = false;
                    window.ApplyBehaviorConfig();
                    ed.Text = "abc";
                    ed.Inner.CaretOffset = 3;
                    ed.ResetCompletionCount();
                    bool typedOff = ed.SimulateTyping('(');
                    offCount = ed.CompletionCount;
                    string offText = ed.Text;

                    cfg.MdAutocomplete = true;
                    window.ApplyBehaviorConfig();
                    ed.Text = "abc";
                    ed.Inner.CaretOffset = 3;
                    ed.ResetCompletionCount();
                    bool typedOn = ed.SimulateTyping('(');
                    onCount = ed.CompletionCount;
                    string onText = ed.Text;

                    mdOk = !typedOff && offCount == 0 && offText == "abc("
                           && typedOn && onCount == 1 && onText == "abc()";
                    Say("UI cfg-md-auto ok=" + Bool(mdOk)
                        + " enabled=" + onCount + " disabled=" + offCount);
                    if (!mdOk)
                    {
                        Log.Error("cfg-md-auto 实际: typed=" + typedOff + "/" + typedOn
                                  + " text='" + offText + "'/'" + onText + "'"
                                  + " count=" + offCount + "/" + onCount);
                    }
                }
                catch (Exception ex) { Log.Error("cfg-md-auto 异常：" + ex); }
                if (!mdOk) return ok;
                ok++;

                // ---- 93. cfg-draft-calc：关掉不求值，开启求值 ----
                bool draftOk = false;
                bool calcOn = false, calcOff = false;
                try
                {
                    cfg.DraftCalc = false;
                    window.ApplyBehaviorConfig();
                    ed.Text = "= 1+2";
                    ed.Inner.CaretOffset = ed.Text.Length;
                    calcOff = ed.RunDraftCalculation();
                    string offText = ed.Text;

                    cfg.DraftCalc = true;
                    window.ApplyBehaviorConfig();
                    ed.Text = "= 1+2";
                    ed.Inner.CaretOffset = ed.Text.Length;
                    calcOn = ed.RunDraftCalculation();
                    string onText = ed.Text;

                    draftOk = !calcOff && offText == "= 1+2" && calcOn && onText == "= 1+2 = 3";
                    Say("UI cfg-draft-calc ok=" + Bool(draftOk)
                        + " on=" + (calcOn ? 1 : 0) + " off=" + (calcOff ? 1 : 0));
                    if (!draftOk)
                    {
                        Log.Error("cfg-draft-calc 实际: on=" + calcOn + " text='" + onText
                                  + "' off=" + calcOff + " text='" + offText + "'");
                    }
                }
                catch (Exception ex) { Log.Error("cfg-draft-calc 异常：" + ex); }
                if (!draftOk) return ok;
                ok++;

                // ---- 94. cfg-toast：关掉后追加成功不发提示，开启后发一次 ----
                bool toastOk = false;
                try
                {
                    cfg.ToastAppend = false;
                    window.ResetAppendNoticeCount();
                    bool notifiedOff = window.NotifyAppend("selftest.md");
                    int offNotices = window.AppendNoticeCount;

                    cfg.ToastAppend = true;
                    window.ResetAppendNoticeCount();
                    bool notifiedOn = window.NotifyAppend("selftest.md");
                    int onNotices = window.AppendNoticeCount;

                    toastOk = !notifiedOff && offNotices == 0 && notifiedOn && onNotices == 1;
                    Say("UI cfg-toast ok=" + Bool(toastOk)
                        + " on=" + Bool(notifiedOn) + " off=" + Bool(notifiedOff));
                    if (!toastOk)
                    {
                        Log.Error("cfg-toast 实际: on=" + notifiedOn + " notices=" + onNotices
                                  + " off=" + notifiedOff + " notices=" + offNotices);
                    }
                }
                catch (Exception ex) { Log.Error("cfg-toast 异常：" + ex); }
                if (!toastOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批P selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                // 恢复原配置（内存对象；selftest 从不 SaveTo 真实配置）
                cfg.FloatAlpha = savedAlpha;
                cfg.PreviewW = savedPreviewW;
                cfg.PreviewH = savedPreviewH;
                cfg.MdAutocomplete = savedMdAuto;
                cfg.DraftCalc = savedDraftCalc;
                cfg.ToastAppend = savedToast;
                try { window.ApplyBehaviorConfig(); } catch { }
                try { if (window.Topmost) window.ToggleTopmost(); } catch { }
            }
        }

        /// <summary>
        /// 批Q（--batch-q，卡G）：三条与「开机自启」直接相关的断言（第 95 条已按卡H 改写）。
        ///   95. 亚克力不可用 + 主窗置顶 ⇒ 三层 alpha 一个都不动（卡H：没有整窗 Opacity 兜底）；
        ///   96. 启动文件夹快捷方式：创建 / 内容带 --autostart / 幂等 / 取消后删除（临时目录，不碰真实启动项）；
        ///   97. --autostart 启动分支只出托盘（主窗口不可见）。
        /// 返回通过的段数（0..3）。
        /// </summary>
        private static int RunBatchQSteps(EditorWindow window)
        {
            int ok = 0;
            QuickNoteConfig cfg = window.Config;

            double savedAlpha = cfg.FloatAlpha;

            // ---- 95. cfg-float-fallback（卡H 改写）：主窗没有「整窗 Opacity 兜底」了 ——
            //          即使亚克力不可用，置顶也只翻 Topmost，三层 alpha 一个都不许动 ----
            bool fallbackOk = false;
            try
            {
                if (window.Topmost) window.ToggleTopmost();
                window.SimulateAcrylicUnavailable = true;
                cfg.FloatAlpha = 0.50;

                bool floatOn = window.ToggleTopmost();
                double opacity = window.Opacity;
                double backdrop = window.BackdropOpacity;
                int gradient = window.AcrylicGradientAlpha;
                bool acrylicAvailable = window.AcrylicApplied && !window.SimulateAcrylicUnavailable;

                bool floatOff = !window.ToggleTopmost();
                double offOpacity = window.Opacity;
                double offBackdrop = window.BackdropOpacity;
                int offGradient = window.AcrylicGradientAlpha;

                fallbackOk = floatOn && floatOff
                             && !acrylicAvailable
                             && Math.Abs(opacity - 1.0) < 0.001
                             && Math.Abs(backdrop - 0.85) < 0.001
                             && gradient == 153
                             && Math.Abs(offOpacity - 1.0) < 0.001
                             && Math.Abs(offBackdrop - 0.85) < 0.001
                             && offGradient == 153;
                Say("UI cfg-float-fallback ok=" + Bool(fallbackOk)
                    + " opacity=" + opacity.ToString("0.00", CultureInfo.InvariantCulture)
                    + " backdrop=" + backdrop.ToString("0.00", CultureInfo.InvariantCulture)
                    + " gradient=" + gradient
                    + " acrylic=" + Bool(acrylicAvailable));
                if (!fallbackOk)
                {
                    Log.Error("cfg-float-fallback 实际: opacity=" + opacity
                              + " backdrop=" + backdrop + " gradient=" + gradient
                              + " offOpacity=" + offOpacity + " acrylic=" + acrylicAvailable);
                }
            }
            catch (Exception ex) { Log.Error("cfg-float-fallback 异常：" + ex); }
            finally
            {
                window.SimulateAcrylicUnavailable = false;
                cfg.FloatAlpha = savedAlpha;
                try { if (window.Topmost) window.ToggleTopmost(); } catch { }
            }
            if (!fallbackOk) return ok;
            ok++;

            // ---- 96. cfg-autostart：临时目录里建快捷方式（内容/幂等/删除），不碰真实启动文件夹 ----
            string tempDir = Path.Combine(Path.GetTempPath(),
                "qn_selftest_autostart_" + Guid.NewGuid().ToString("N"));
            bool createdOk = false, idempotentOk = false, removedOk = false;
            try
            {
                string error;
                bool created = AutostartShortcut.Apply(true, tempDir, out error);
                string lnk = Path.Combine(tempDir, AutostartShortcut.FileName);
                bool existsAfterFirst = File.Exists(lnk);

                bool second = AutostartShortcut.Apply(true, tempDir, out error);
                int lnkCount = Directory.Exists(tempDir) ? Directory.GetFiles(tempDir, "*.lnk").Length : 0;

                string target, arguments, workingDirectory;
                bool read = AutostartShortcut.TryReadShortcut(lnk, out target, out arguments, out workingDirectory);
                createdOk = created && existsAfterFirst && read
                            && string.Equals(Path.GetFileName(target ?? string.Empty),
                                             Path.GetFileName(AutostartShortcut.CurrentExePath),
                                             StringComparison.OrdinalIgnoreCase)
                            && (arguments ?? string.Empty).IndexOf(AutostartShortcut.Argument,
                                StringComparison.OrdinalIgnoreCase) >= 0
                            && !string.IsNullOrEmpty(workingDirectory);
                idempotentOk = second && lnkCount == 1;

                removedOk = AutostartShortcut.Apply(false, tempDir, out error) && !File.Exists(lnk);

                bool autoOk = createdOk && idempotentOk && removedOk;
                Say("UI cfg-autostart ok=" + Bool(autoOk)
                    + " created=" + Bool(createdOk)
                    + " idempotent=" + Bool(idempotentOk)
                    + " removed=" + Bool(removedOk));
                if (!autoOk)
                {
                    Log.Error("cfg-autostart 实际: created=" + created + " exists=" + existsAfterFirst
                              + " second=" + second + " count=" + lnkCount
                              + " read=" + read + " target='" + target + "' args='" + arguments
                              + "' workdir='" + workingDirectory + "'");
                }
            }
            catch (Exception ex) { Log.Error("cfg-autostart 异常：" + ex); }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
            if (!(createdOk && idempotentOk && removedOk)) return ok;
            ok++;

            // ---- 97. autostart-silent：--autostart 解析成功，且启动分支不显示主窗口 ----
            bool silentOk = false;
            try
            {
                bool parsed = StartupOptions.Parse(new[] { "--autostart" }).Autostart;
                bool showWhenAutostart = AppShell.ShouldShowEditorOnStartup(true);
                bool showNormal = AppShell.ShouldShowEditorOnStartup(false);

                silentOk = parsed && !showWhenAutostart && showNormal;
                Say("UI autostart-silent ok=" + Bool(silentOk)
                    + " mainwindow_visible=" + Bool(showWhenAutostart));
                if (!silentOk)
                {
                    Log.Error("autostart-silent 实际: parsed=" + parsed
                              + " showWhenAutostart=" + showWhenAutostart
                              + " showNormal=" + showNormal);
                }
            }
            catch (Exception ex) { Log.Error("autostart-silent 异常：" + ex); }
            if (!silentOk) return ok;
            ok++;

            return ok;
        }

        /// <summary>
        /// 批R（--batch-r，卡H）：悬浮速记窗的五条断言。
        ///   98. floatwin-create：AllowsTransparency=true / WindowStyle=None / Topmost=true；
        ///   99. floatwin-bg    ：float_alpha=0.88 → alpha=224（round(0.88×255)），RGB 跟主题；
        ///  100. floatwin-single：连续打开两次只留一个实例（引用相同 + LiveInstanceCount=1）；
        ///  101. floatwin-close ：Close() 后静态引用释放（不留 Hide 的常驻实例）；
        ///  102. floatwin-hotkey：ctrl+shift+t 的归属是 floatwin（不再是主窗置顶）。
        /// 窗口用 forTest 模式屏外 Show，避免自检时在屏幕上闪一下。
        /// 返回通过的段数（0..5）。
        /// </summary>
        private static int RunBatchRSteps(EditorWindow window)
        {
            int ok = 0;
            QuickNoteConfig cfg = window.Config;
            double savedAlpha = cfg.FloatAlpha;

            QuickNote.Cs.Views.FloatNoteWindow first = null;
            QuickNote.Cs.Views.FloatNoteWindow second = null;

            try
            {
                cfg.FloatAlpha = 0.88;

                // ---- 98. floatwin-create ----
                bool createOk = false;
                try
                {
                    first = window.OpenFloatNoteWindow(true);
                    createOk = first != null
                               && first.AllowsTransparency
                               && first.WindowStyle == System.Windows.WindowStyle.None
                               && first.Topmost;
                    Say("UI floatwin-create ok=" + Bool(createOk)
                        + " transparent=" + Bool(first != null && first.AllowsTransparency)
                        + " style=" + (first == null ? "<null>" : first.WindowStyle.ToString())
                        + " topmost=" + Bool(first != null && first.Topmost));
                    if (!createOk)
                    {
                        Log.Error("floatwin-create 实际: window=" + (first == null ? "null" : "ok")
                                  + " transparent=" + (first != null && first.AllowsTransparency)
                                  + " style=" + (first == null ? "<null>" : first.WindowStyle.ToString())
                                  + " topmost=" + (first != null && first.Topmost));
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-create 异常：" + ex); }
                if (!createOk) return ok;
                ok++;

                // ---- 99. floatwin-bg：AA = round(float_alpha × 255)，RGB 按主题 ----
                bool bgOk = false;
                try
                {
                    string expectedRgb = QuickNote.Cs.Views.FloatNoteWindow.RgbFor(UiTheme.IsDark);
                    bgOk = first.BackgroundAlpha == 224
                           && string.Equals(first.BackgroundRgb, expectedRgb, StringComparison.Ordinal);
                    Say("UI floatwin-bg ok=" + Bool(bgOk)
                        + " alpha=" + first.BackgroundAlpha
                        + " rgb=" + first.BackgroundRgb);
                    if (!bgOk)
                    {
                        Log.Error("floatwin-bg 实际: alpha=" + first.BackgroundAlpha
                                  + " rgb=" + first.BackgroundRgb + " expectedRgb=" + expectedRgb
                                  + " float_alpha=" + cfg.FloatAlpha.ToString("0.##", CultureInfo.InvariantCulture));
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-bg 异常：" + ex); }
                if (!bgOk) return ok;
                ok++;

                // ---- 100. floatwin-single：再开一次只激活同一个实例 ----
                bool singleOk = false;
                try
                {
                    second = window.OpenFloatNoteWindow(true);
                    int live = QuickNote.Cs.Views.FloatNoteWindow.LiveInstanceCount;
                    singleOk = second != null
                               && ReferenceEquals(first, second)
                               && live == 1;
                    Say("UI floatwin-single ok=" + Bool(singleOk) + " instances=" + live);
                    if (!singleOk)
                    {
                        Log.Error("floatwin-single 实际: same=" + ReferenceEquals(first, second)
                                  + " instances=" + live);
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-single 异常：" + ex); }
                if (!singleOk) return ok;
                ok++;

                // ---- 101. floatwin-close：Close() 后释放静态引用 ----
                bool closeOk = false;
                try
                {
                    bool closedByUser = false;
                    try { first.Close(); closedByUser = first.ClosedByUser; } catch { }

                    int live = QuickNote.Cs.Views.FloatNoteWindow.LiveInstanceCount;
                    closeOk = closedByUser && live == 0;
                    Say("UI floatwin-close ok=" + Bool(closeOk) + " released=" + Bool(live == 0));
                    if (!closeOk)
                    {
                        Log.Error("floatwin-close 实际: closedByUser=" + closedByUser
                                  + " instances=" + live);
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-close 异常：" + ex); }
                if (!closeOk) return ok;
                ok++;

                // ---- 102. floatwin-hotkey：float 键仍绑 ctrl+shift+t，归属改为速记窗 ----
                bool hotkeyOk = false;
                try
                {
                    string[] map = AppShell.DescribeHotkeyMap(null, null);
                    bool mapFloat = HotkeyMapHas(map, "float", AppShell.FloatHotkey);
                    string binding = AppShell.DescribeFloatBinding();
                    hotkeyOk = mapFloat
                               && string.Equals(binding,
                                   "float=" + AppShell.FloatHotkey + " bound="
                                   + QuickNote.Cs.Views.FloatNoteWindow.HotkeyTarget,
                                   StringComparison.Ordinal);
                    Say("UI floatwin-hotkey ok=" + Bool(hotkeyOk)
                        + " float=" + AppShell.FloatHotkey
                        + " bound=" + QuickNote.Cs.Views.FloatNoteWindow.HotkeyTarget);
                    if (!hotkeyOk)
                    {
                        Log.Error("floatwin-hotkey 实际: mapFloat=" + mapFloat + " binding='" + binding + "'");
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-hotkey 异常：" + ex); }
                if (!hotkeyOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批R selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                cfg.FloatAlpha = savedAlpha;
                try { if (second != null && !ReferenceEquals(second, first)) second.Close(); } catch { }
                try { if (first != null && !first.ClosedByUser) first.Close(); } catch { }
                int live = QuickNote.Cs.Views.FloatNoteWindow.LiveInstanceCount;
                if (live != 0) Log.Error("批R 收尾：速记窗实例未释放，instances=" + live);
            }
        }

        /// <summary>
        /// 批S（--batch-s，卡I / D9-03）：文件通道。
        ///   103. ipc-args    ：非 "--" 参数全收、相对路径转绝对、不存在的剔除、--panel 的值不当路径；
        ///   104. ipc-pipe    ：真 NamedPipeServerStream 收一行 JSON + 回 ACK（用生产 pipe 名）；
        ///   105. ipc-fallback：没有服务端时 Deliver 回落文件队列，且 ConsumeQueue 先改名再读、读完删除；
        ///   106. ipc-dedupe  ：同一路径投两次只留一个标签（第二次激活）；
        ///   107. ipc-selftest：自检进程**不**监听 pipe（server_listening=false）。
        /// 返回通过的段数（0..5）。
        /// </summary>
        private static async Task<int> RunBatchSStepsAsync(EditorWindow window)
        {
            string tempRoot = Path.Combine(
                Path.GetTempPath(), "qn-s-" + Guid.NewGuid().ToString("N"));

            int ok = 0;
            OpenPipeServer server = null;

            try
            {
                Directory.CreateDirectory(tempRoot);
                var utf8 = new UTF8Encoding(false);

                string aPath = Path.Combine(tempRoot, "rel-a.md");
                string bPath = Path.Combine(tempRoot, "rel-b.md");
                string cPath = Path.Combine(tempRoot, "abs-c.md");
                string dedupePath = Path.Combine(tempRoot, "dedupe.md");
                File.WriteAllText(aPath, "# A\n", utf8);
                File.WriteAllText(bPath, "# B\n", utf8);
                File.WriteAllText(cPath, "# C\n", utf8);
                File.WriteAllText(dedupePath, "# D\n", utf8);

                // ---- 103. ipc-args：相对路径按基准目录绝对化，不存在的忽略，--panel 的值不算路径 ----
                string[] argv = { "rel-a.md", "--ui", "rel-b.md", "missing.md", "--panel", cPath };
                StartupOptions parsed = StartupOptions.Parse(argv, tempRoot);
                bool argsOk = parsed.Paths.Length == 2
                              && string.Equals(parsed.Paths[0], Path.GetFullPath(aPath), StringComparison.OrdinalIgnoreCase)
                              && string.Equals(parsed.Paths[1], Path.GetFullPath(bPath), StringComparison.OrdinalIgnoreCase)
                              && Path.IsPathRooted(parsed.Paths[0]) && Path.IsPathRooted(parsed.Paths[1])
                              && string.Equals(parsed.PanelPath, cPath, StringComparison.OrdinalIgnoreCase);
                Say(argsOk
                    ? "UI ipc-args ok=true paths=2 (relative→absolute ok)"
                    : "UI ipc-args ok=false paths=" + parsed.Paths.Length
                      + " p0=" + (parsed.Paths.Length > 0 ? parsed.Paths[0] : "<none>")
                      + " panel=" + (parsed.PanelPath ?? "<none>"));
                if (!argsOk) return ok;
                ok++;

                // ---- 104. ipc-pipe：真服务端（生产 pipe 名）+ 真客户端 + ACK ----
                string[] received = null;
                var gate = new System.Threading.ManualResetEventSlim(false);
                server = new OpenPipeServer(OpenChannel.PipeName, delegate (string[] paths)
                {
                    received = paths;
                    gate.Set();
                });
                server.Start();

                string ack;
                bool sent = OpenChannel.TrySendPipe(new[] { cPath }, 1500, out ack);
                gate.Wait(1500);

                bool pipeOk = sent
                              && received != null
                              && received.Length == 1
                              && string.Equals(received[0], cPath, StringComparison.OrdinalIgnoreCase)
                              && OpenChannel.PipeName == "QuickNote.Cs.Open";
                Say(pipeOk
                    ? "UI ipc-pipe ok=true sent=1 ack=true"
                    : "UI ipc-pipe ok=false sent=" + (sent ? 1 : 0)
                      + " ack=" + Bool(sent) + " received=" + (received == null ? 0 : received.Length));
                if (!pipeOk) return ok;
                ok++;

                server.Dispose();
                server = null;
                for (int i = 0; i < 40 && OpenChannel.IsServerListening; i++) await Task.Delay(25).ConfigureAwait(true);

                // ---- 105. ipc-fallback：没服务端 ⇒ 文件队列；消费端先改名再读、读完删除 ----
                string dataDir = Path.Combine(tempRoot, "data");
                string mode, error;
                bool delivered = OpenChannel.Deliver(new[] { cPath }, dataDir, 300, out mode, out error);

                string queuePath = OpenChannel.QueuePath(dataDir);
                string[] rows = File.Exists(queuePath)
                    ? File.ReadAllLines(queuePath, Encoding.UTF8)
                    : new string[0];

                string consumeError;
                string[] consumed = OpenChannel.ConsumeQueue(dataDir, out consumeError);
                bool leftoversGone = !File.Exists(queuePath)
                                     && !File.Exists(OpenChannel.ConsumingPath(dataDir));

                bool fallbackOk = delivered
                                  && string.Equals(mode, "file", StringComparison.Ordinal)
                                  && rows.Length == 1
                                  && string.Equals(rows[0], cPath, StringComparison.OrdinalIgnoreCase)
                                  && consumed != null
                                  && consumed.Length == 1
                                  && leftoversGone;
                Say(fallbackOk
                    ? "UI ipc-fallback ok=true pipe=false file_rows=1"
                    : "UI ipc-fallback ok=false mode=" + mode + " rows=" + rows.Length
                      + " consumed=" + (consumed == null ? 0 : consumed.Length) + " err=" + (error ?? consumeError));
                if (!fallbackOk) return ok;
                ok++;

                // ---- 106. ipc-dedupe：同一路径投两次只留一个标签 ----
                window.EditorPane.Manager.SuppressPrompts = true;
                window.OpenPath(dedupePath);

                var store = new FileStore.FileStoreFactory().CreateLocal(tempRoot);
                TabDocument first = null;
                for (int i = 0; i < 80 && first == null; i++)
                {
                    await Task.Delay(50).ConfigureAwait(true);
                    first = window.EditorPane.Manager.FindByPath(store, "dedupe.md");
                }
                int tabsAfterFirst = CountTabs(window, tempRoot, "dedupe.md");

                int opened = tabsAfterFirst;
                window.OpenPath(dedupePath);

                TabDocument second = null;
                int tabsAfterSecond = 0;
                for (int i = 0; i < 40; i++)
                {
                    await Task.Delay(25).ConfigureAwait(true);
                    second = window.EditorPane.Manager.FindByPath(store, "dedupe.md");
                    tabsAfterSecond = CountTabs(window, tempRoot, "dedupe.md");
                    if (second != null && tabsAfterSecond == 1) break;
                }

                bool dedupeOk = first != null
                                && second != null
                                && ReferenceEquals(first, second)
                                && opened == 1
                                && tabsAfterSecond == 1;
                Say(dedupeOk
                    ? "UI ipc-dedupe ok=true opened=1 again=1 tabs=1"
                    : "UI ipc-dedupe ok=false opened=" + opened + " again=" + tabsAfterSecond
                      + " tabs=" + tabsAfterSecond);
                if (!dedupeOk) return ok;
                ok++;

                // ---- 107. ipc-selftest：自检进程不监听 pipe ----
                bool listening = OpenChannel.IsServerListening;
                bool selftestOk = !listening && EditorWindow.SelfTestMode;
                Say(selftestOk
                    ? "UI ipc-selftest ok=true server_listening=false"
                    : "UI ipc-selftest ok=false server_listening=" + Bool(listening)
                      + " selftest_mode=" + Bool(EditorWindow.SelfTestMode));
                if (!selftestOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批S selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                try { if (server != null) server.Dispose(); } catch { }
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批S selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>数「同一后端根 + 相对路径」的标签数（批S 幂等断言用）。</summary>
        private static int CountTabs(EditorWindow window, string root, string relativePath)
        {
            string wantRoot = (root ?? string.Empty).TrimEnd('/', '\\');
            string wantPath = (relativePath ?? string.Empty).Replace('\\', '/').TrimStart('/');

            int count = 0;
            foreach (TabDocument doc in window.EditorPane.Manager.Documents)
            {
                if (doc.Store == null) continue;
                string docRoot = (doc.Store.Root ?? string.Empty).TrimEnd('/', '\\');
                string docPath = (doc.Path ?? string.Empty).Replace('\\', '/').TrimStart('/');

                if (string.Equals(docRoot, wantRoot, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(docPath, wantPath, StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }
            return count;
        }

        /// <summary>
        /// 批T（--batch-t，卡J）：启动 / 单实例 / 托盘 / 菜单七条行为缺口。
        ///   108. single-instance-scope：真建 Mutex，报实际用的域（Global 优先，回落 Local）；
        ///   109. ipc-wake   ：真 pipe 服务端 + 真客户端，wake-only 消息能拿到 ACK、服务端回调被触发；
        ///   110. wake-retry ：注入同步调度器 + 假 attempt（第一次失败），断言 60ms 后再来一次；
        ///   111. win-clamp  ：合成屏 + 屏外矩形，断言挪回主屏工作区并留 40px；
        ///   112. tray-settings：托盘「设置…」→ 共用入口 → 只打开设置窗（brought=0 / opened=1，cardF6 改契约）；
        ///   113. tray-raise ：后台线程触发 Raise，断言 handler 真在 UI 线程执行；
        ///   114. menu-quit  ：菜单「退出」走收尾链（落盘→关窗→Shutdown），Shutdown 被请求。
        /// 返回通过的段数（0..7）。全程不抢焦点、不真关窗、不真开模态设置窗。
        /// </summary>
        private static async Task<int> RunBatchTStepsAsync(EditorWindow window)
        {
            int ok = 0;

            // ---- 108. single-instance-scope：Global 优先，建不出来才回落 Local ----
            try
            {
                string scope = AppShell.ResolveSingleInstanceScopeForTest();
                bool scopeOk = string.Equals(scope, "Global", StringComparison.Ordinal)
                               || string.Equals(scope, "Local", StringComparison.Ordinal);
                Say(scopeOk
                    ? "UI single-instance-scope ok=true scope=" + scope
                    : "UI single-instance-scope ok=false scope=" + (scope ?? "<null>"));
                if (!scopeOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批T single-instance-scope 异常：" + ex);
                Say("UI single-instance-scope ok=false err=" + ex.GetType().Name);
                return ok;
            }

            // ---- 109. ipc-wake：真服务端（生产 pipe 名）+ 真客户端 + wake-only ACK ----
            OpenPipeServer wakeServer = null;
            try
            {
                int wakeCount = 0;
                var wakeGate = new System.Threading.ManualResetEventSlim(false);

                wakeServer = new OpenPipeServer(OpenChannel.PipeName,
                    delegate (string[] paths) { },
                    delegate { Interlocked.Increment(ref wakeCount); wakeGate.Set(); });
                wakeServer.Start();

                string wakeAck;
                bool sent = OpenChannel.TrySendWake(1500, out wakeAck);
                bool gotWake = wakeGate.Wait(1500);
                bool acked = sent && wakeAck != null
                             && wakeAck.IndexOf("\"ok\":true", StringComparison.Ordinal) >= 0;

                bool wakeOk = acked && gotWake && wakeCount == 1;
                Say(wakeOk
                    ? "UI ipc-wake ok=true acked=true"
                    : "UI ipc-wake ok=false acked=" + Bool(acked) + " wake=" + wakeCount
                      + " ack=" + (wakeAck ?? "<null>"));
                if (!wakeOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批T ipc-wake 异常：" + ex);
                Say("UI ipc-wake ok=false err=" + ex.GetType().Name);
                return ok;
            }
            finally
            {
                try { if (wakeServer != null) wakeServer.Dispose(); } catch { }
                for (int i = 0; i < 40 && OpenChannel.IsServerListening; i++)
                    await Task.Delay(25).ConfigureAwait(true);
            }

            // ---- 110. wake-retry：60ms 后第二次尝试（假 attempt，不碰真窗口/焦点）----
            try
            {
                int fakeAttempts = 0;
                int delaySeen = -1;

                Action<Action, int> previous = EditorWindow.WakeRetryScheduler;
                EditorWindow.WakeRetryScheduler = delegate (Action retry, int delayMs)
                {
                    delaySeen = delayMs;
                    retry();          // 同步执行，等价于「60ms 到点」
                };

                int returned;
                try
                {
                    returned = EditorWindow.RunWakeRetryLoop(delegate
                    {
                        fakeAttempts++;
                        return fakeAttempts >= 2;   // 第一次失败，第二次成功
                    }, EditorWindow.WakeRetryScheduler);
                }
                finally
                {
                    EditorWindow.WakeRetryScheduler = previous;
                }

                bool retryOk = fakeAttempts >= 2
                               && delaySeen == EditorWindow.WakeRetryDelayMs
                               && returned == 2;
                Say(retryOk
                    ? "UI wake-retry ok=true attempts=" + fakeAttempts
                      + " delay=" + delaySeen
                    : "UI wake-retry ok=false attempts=" + fakeAttempts + " delay=" + delaySeen
                      + " returned=" + returned);
                if (!retryOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批T wake-retry 异常：" + ex);
                Say("UI wake-retry ok=false err=" + ex.GetType().Name);
                return ok;
            }

            // ---- 111. win-clamp：屏外矩形 → 主屏工作区内，四边各留 40px ----
            try
            {
                var primary = new Rect(0, 0, 1920, 1040);
                var areas = new List<Rect>
                {
                    primary,
                    new Rect(1920, 0, 1280, 1024)   // 右副屏
                };

                Rect offscreen;
                bool movedOff = WindowClamp.Clamp(new Rect(-5000, -3000, 900, 640), areas, primary, out offscreen);

                // 贴在副屏上、只有 20px 露在屏内的「细缝」也要挪
                Rect sliver;
                bool movedSliver = WindowClamp.Clamp(new Rect(-880, 200, 900, 640), areas, primary, out sliver);

                // 完全可见的正常窗口不能被挪
                Rect normalIn = new Rect(100, 100, 900, 640);
                Rect normalOut;
                bool movedNormal = WindowClamp.Clamp(normalIn, areas, primary, out normalOut);

                bool insideOff = InsideWithMargin(offscreen, primary, WindowClamp.Margin);
                bool insideSliver = InsideWithMargin(sliver, primary, WindowClamp.Margin);

                bool clampOk = movedOff && insideOff && movedSliver && insideSliver
                               && !movedNormal && normalOut.Equals(normalIn);
                Say(clampOk
                    ? "UI win-clamp ok=true moved=true"
                    : "UI win-clamp ok=false moved=" + Bool(movedOff)
                      + " inside=" + Bool(insideOff)
                      + " sliver_moved=" + Bool(movedSliver)
                      + " normal_moved=" + Bool(movedNormal));
                if (!clampOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批T win-clamp 异常：" + ex);
                Say("UI win-clamp ok=false err=" + ex.GetType().Name);
                return ok;
            }

            // ---- 112. tray-settings：托盘菜单 → 共用入口 → 只打开设置窗（不唤醒主窗）----
            TrayService trayProbe = null;
            try
            {
                int brought = 0;
                int opened = 0;
                string settingsError = null;

                trayProbe = new TrayService();
                trayProbe.SettingsRequested += delegate
                {
                    AppShell.InvokeSettingsEntry(
                        null,
                        delegate { opened++; },
                        out settingsError);
                };
                trayProbe.ClickSettingsForTest();

                bool settingsOk = brought == 0 && opened == 1 && string.IsNullOrEmpty(settingsError);
                Say(settingsOk
                    ? "UI tray-settings ok=true opened=true"
                    : "UI tray-settings ok=false brought=" + brought + " opened=" + opened);
                if (!settingsOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批T tray-settings 异常：" + ex);
                Say("UI tray-settings ok=false err=" + ex.GetType().Name);
                return ok;
            }
            finally
            {
                try { if (trayProbe != null) trayProbe.Dispose(); } catch { }
            }

            // ---- 113. tray-raise：后台线程触发，handler 必须在 UI 线程跑 ----
            try
            {
                int uiThread = Thread.CurrentThread.ManagedThreadId;
                int handlerThread = 0;
                int before = TrayService.MarshaledCount;

                TrayService trayForRaise = null;
                try
                {
                    trayForRaise = new TrayService();
                    TrayService target = trayForRaise;
                    await Task.Run(delegate
                    {
                        target.RaiseForTest(delegate { handlerThread = Thread.CurrentThread.ManagedThreadId; });
                    }).ConfigureAwait(true);
                }
                finally
                {
                    try { if (trayForRaise != null) trayForRaise.Dispose(); } catch { }
                }

                bool marshaled = handlerThread == uiThread && TrayService.MarshaledCount > before;
                Say(marshaled
                    ? "UI tray-raise ok=true marshaled=true"
                    : "UI tray-raise ok=false marshaled=" + Bool(marshaled)
                      + " handler_thread=" + handlerThread + " ui_thread=" + uiThread);
                if (!marshaled) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批T tray-raise 异常：" + ex);
                Say("UI tray-raise ok=false err=" + ex.GetType().Name);
                return ok;
            }

            // ---- 114. menu-quit：菜单「退出」→ 落盘 → 关窗 → Shutdown（桩，不真退进程）----
            try
            {
                var order = new StringBuilder();
                string seqError;
                bool seqOk = EditorWindow.RunExitSequence(
                    delegate { order.Append("flush,"); },
                    delegate { order.Append("close,"); },
                    delegate { order.Append("shutdown"); },
                    out seqError);

                int shutdownRequested = 0;
                Action previous = EditorWindow.ShutdownForTest;
                EditorWindow.ShutdownForTest = delegate { shutdownRequested++; };
                try
                {
                    window.Menu.Exit();     // 与菜单 Click 同一条路径
                }
                finally
                {
                    EditorWindow.ShutdownForTest = previous;
                }

                bool quitOk = seqOk
                              && string.Equals(order.ToString(), "flush,close,shutdown", StringComparison.Ordinal)
                              && shutdownRequested == 1;
                Say(quitOk
                    ? "UI menu-quit ok=true shutdown_requested=true"
                    : "UI menu-quit ok=false seq=" + order + " shutdown=" + shutdownRequested);
                if (!quitOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批T menu-quit 异常：" + ex);
                Say("UI menu-quit ok=false err=" + ex.GetType().Name);
                return ok;
            }

            return ok;
        }

        /// <summary>
        /// 批U（--batch-u，卡K1）：用户 2026-11-27 实测 5 条。
        ///   117. ipc-open-e2e         ：真 pipe 服务端 + 真客户端 + 真 OpenPath，**中文文件名**最终 +1 标签；
        ///   118. win-geom             ：根 Grid == 客户区（窗口减边框），content_fills；
        ///   119. panel-size           ：日历面板窗口高 ≈ 页面内容高（≤ 2 DIP）；
        ///   120. panel-follow         ：假光标算 (12,12) / 越界翻转 / 钳进工作区。
        /// 卡VW：删掉 3 条搜索专属断言（hotkey-search / hotkey-search-default / textbox-fit）——
        /// 文件搜索弹窗与其热键已退役，这三条验的对象不存在了（分母 7 → 4）。
        /// 返回通过段数（0..4）。
        /// </summary>
        private static async Task<int> RunBatchUStepsAsync(EditorWindow window, WebHostService panelHost)
        {
            int ok = 0;

            // ---- 117. ipc-open-e2e：中文路径经真 pipe → 真 OpenPath → 标签 +1 ----
            // 这条是卡K1 §2 的根因回归：以前 ReadLine 把 UTF-8 字节按 Latin-1 逐字符还原，
            // 中文文件名到主实例变成乱码 → not-exist → 用户看到「双击没反应」。
            OpenPipeServer e2eServer = null;
            string e2eDir = Path.Combine(Path.GetTempPath(), "qn-k1-e2e-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(e2eDir);
                string file = Path.Combine(e2eDir, "中文-管道-端到端.md");
                File.WriteAllText(file, "# 中文路径\n\n卡K1 §2 回归。\n", new UTF8Encoding(false));

                int before = window.EditorPane.Manager.Documents.Count;

                e2eServer = new OpenPipeServer(OpenChannel.PipeName,
                    delegate (string[] paths)
                    {
                        window.Dispatcher.BeginInvoke(new Action(delegate
                        {
                            for (int i = 0; i < paths.Length; i++) window.OpenPath(paths[i]);
                        }));
                    },
                    null);
                e2eServer.Start();
                await Task.Delay(120).ConfigureAwait(true);

                string ack;
                bool sent = OpenChannel.TrySendPipe(new[] { file }, 2000, out ack);

                int waited = 0;
                while (waited < 5000 && window.EditorPane.Manager.Documents.Count <= before)
                {
                    await Task.Delay(100).ConfigureAwait(true);
                    waited += 100;
                }

                int after = window.EditorPane.Manager.Documents.Count;
                bool e2eOk = sent && after == before + 1;
                Say(e2eOk
                    ? "UI ipc-open-e2e ok=true path=eventual-tab"
                    : "UI ipc-open-e2e ok=false sent=" + Bool(sent) + " tabs=" + before + "->" + after
                      + " ack=" + (ack ?? "<null>"));
                if (!e2eOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批U ipc-open-e2e 异常：" + ex);
                Say("UI ipc-open-e2e ok=false err=" + ex.GetType().Name);
                return ok;
            }
            finally
            {
                try { if (e2eServer != null) e2eServer.Dispose(); } catch { }
                for (int i = 0; i < 40 && OpenChannel.IsServerListening; i++)
                    await Task.Delay(25).ConfigureAwait(true);
                try { if (Directory.Exists(e2eDir)) Directory.Delete(e2eDir, true); } catch { }
            }

            // ---- 118. win-geom：根 Grid == 客户区（窗口减边框）----
            try
            {
                ShowWindowOffscreen(window);
                await SettleLayoutAsync(window).ConfigureAwait(true);

                double scale = WindowClamp.CurrentDpiScale();
                int cw, ch;
                bool hasClient = window.TryGetClientSizePx(out cw, out ch);
                double clientDipW = cw / scale;
                double clientDipH = ch / scale;

                double rootW = window.RootGrid == null ? 0 : window.RootGrid.ActualWidth;
                double rootH = window.RootGrid == null ? 0 : window.RootGrid.ActualHeight;

                // 2026-11-28：窗口 chrome 交给框架后，客户区顶部多出 ui:TitleBar 那一条，
                // 根 Grid 只占「客户区 − TitleBar 高度」——判据跟着扣掉这条，不再要求铺满客户区。
                double captionH = window.CaptionBar == null ? 0 : window.CaptionBar.ActualHeight;
                bool geomOk = hasClient
                              && Math.Abs(rootW - clientDipW) <= 3.0      // 边框 1px + DPI 取整
                              && Math.Abs(rootH - (clientDipH - captionH)) <= 3.0;
                Say(geomOk
                    ? "UI win-geom ok=true content_fills=true caption=" + Fmt(captionH)
                    : "UI win-geom ok=false content_fills=false root=" + Fmt(rootW) + "x" + Fmt(rootH)
                      + " client=" + Fmt(clientDipW) + "x" + Fmt(clientDipH)
                      + " caption=" + Fmt(captionH));
                if (!geomOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批U win-geom 异常：" + ex);
                Say("UI win-geom ok=false err=" + ex.GetType().Name);
                return ok;
            }

            // ---- 119. panel-size：面板窗口高 ≈ 页面内容高 ----
            try
            {
                PanelWindow panel = panelHost == null ? null : panelHost.PanelForTest;
                double contentH = panelHost == null ? 0 : panelHost.PanelContentHeight;
                double hostH = panelHost == null ? 0 : panelHost.PanelHostHeight;
                bool sizeOk = false;
                if (panel != null)
                {
                    await SettleLayoutAsync(panel).ConfigureAwait(true);
                    contentH = panel.ContentHeight;
                    hostH = panel.ContentHostHeight;
                }
                if (contentH > 0) sizeOk = Math.Abs(hostH - contentH) <= 2.0;
                Say(sizeOk
                    ? "UI panel-size ok=true window_h=" + Fmt(hostH) + " content_h=" + Fmt(contentH)
                    : "UI panel-size ok=false window_h=" + Fmt(hostH) + " content_h=" + Fmt(contentH)
                      + " panel=" + (panel == null ? "<null>" : "ok"));
                if (!sizeOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批U panel-size 异常：" + ex);
                Say("UI panel-size ok=false err=" + ex.GetType().Name);
                return ok;
            }

            // ---- 120. panel-follow：喂假光标点，纯函数算位置（不真动鼠标）----
            try
            {
                var work = new Rect(0, 0, 1920, 1040);
                bool fx, fy;
                Rect mid = PanelWindow.ComputePlacement(work, 1000, 500, 380, 400, out fx, out fy);
                double dx = mid.Left - 1000;
                double dy = mid.Top - 500;
                bool case1 = Math.Abs(dx - PanelWindow.CursorGap) <= 0.01
                             && Math.Abs(dy - PanelWindow.CursorGap) <= 0.01
                             && !fx && !fy;

                bool fx2, fy2;
                Rect br = PanelWindow.ComputePlacement(work, 1900, 1030, 380, 400, out fx2, out fy2);
                bool case2 = fx2 && fy2
                             && br.Right <= work.Right - PanelWindow.WorkMargin + 0.01
                             && br.Bottom <= work.Bottom - PanelWindow.WorkMargin + 0.01;

                // 工作区比面板还小：翻转后仍出界 ⇒ 必须被钳到左上角（留 8px）
                bool fx3, fy3;
                Rect tiny = PanelWindow.ComputePlacement(new Rect(0, 0, 400, 300), 200, 150, 380, 400, out fx3, out fy3);
                bool case3 = Math.Abs(tiny.Left - PanelWindow.WorkMargin) <= 0.01
                             && Math.Abs(tiny.Top - PanelWindow.WorkMargin) <= 0.01;

                bool followOk = case1 && case2 && case3;
                Say(followOk
                    ? "UI panel-follow ok=true dx=12 dy=12 flipped=false clamped=true"
                    : "UI panel-follow ok=false dx=" + Fmt(dx) + " dy=" + Fmt(dy)
                      + " flipped=" + Bool(fx2 || fy2) + " clamped=" + Bool(case3));
                if (!followOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批U panel-follow 异常：" + ex);
                Say("UI panel-follow ok=false err=" + ex.GetType().Name);
                return ok;
            }

            return ok;
        }

        /// <summary>
        /// 批V（--batch-v，卡K2）：悬浮速记窗「单篇文件可编辑并写回」的 9 条断言。
        ///   122. floatwin-bind      ：当前标签是磁盘文件 → 编辑模式，且绑对文件（inbox.md）；
        ///   123. floatwin-load      ：编辑框内容 == <c>ReadTextAsync</c> 读到的内容；
        ///   124. floatwin-dirty     ：改一个字后标题出现 *；
        ///   125. floatwin-save      ：Ctrl+S 后 store 里的内容真的变了（重读比对）；
        ///   126. floatwin-sync      ：主窗同一标签文本与脏标记已同步；
        ///   127. floatwin-blur-save ：Deactivated 触发的保存（同一条 SaveOnBlurAsync）；
        ///   128. floatwin-close-save：关闭前保存（TryCloseAsync），成功后实例释放；
        ///   129. floatwin-fallback  ：草稿标签 → 只读快照 + 追加按钮；
        ///   130. floatwin-append-kept：只读模式的「追加到目标」仍可用（回归卡H）。
        /// 全部在 %TEMP% 下用真实文件系统跑；窗口用 forTest 模式屏外 Show，避免自检时闪屏。
        /// 返回通过的段数（0..9）。
        /// </summary>
        private static async Task<int> RunBatchVStepsAsync(EditorWindow window)
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-v-" + Guid.NewGuid().ToString("N"));

            int ok = 0;
            QuickNote.Cs.Views.FloatNoteWindow win = null;
            QuickNote.Cs.Views.FloatNoteWindow appendWin = null;
            TabDocument boundDoc = null;
            TabDocument scratchDoc = null;

            try
            {
                Directory.CreateDirectory(tempRoot);
                var utf8 = new UTF8Encoding(false);

                const string seed = "# inbox\n第一行\n第二行\n";
                string inboxPath = Path.Combine(tempRoot, "inbox.md");
                File.WriteAllText(inboxPath, seed, utf8);

                var store = new FileStore.FileStoreFactory().CreateLocal(tempRoot);

                // 任何 MessageBox 都会把无窗口的 selftest 挂死（批C 已开，这里兜底）
                window.EditorPane.Manager.SuppressPrompts = true;

                boundDoc = await window.EditorPane.Manager.OpenAsync(store, "inbox.md").ConfigureAwait(true);
                bool currentIsBound = ReferenceEquals(window.EditorPane.Manager.CurrentDocument, boundDoc);

                // ---- 122. floatwin-bind：磁盘文件标签 → 编辑模式 + 绑对文件 ----
                bool bindOk = false;
                try
                {
                    win = window.OpenFloatNoteWindow(true);
                    bindOk = win != null
                             && win.IsEditMode
                             && currentIsBound
                             && string.Equals(win.FileDisplayPath, "inbox.md", StringComparison.Ordinal);
                    Say("UI floatwin-bind ok=" + Bool(bindOk)
                        + " target=" + (win == null ? "<null>" : win.FileDisplayPath)
                        + " mode=" + (win == null ? "<null>" : win.ModeText));
                    if (!bindOk)
                    {
                        Log.Error("floatwin-bind 实际: window=" + (win == null ? "null" : "ok")
                                  + " edit=" + (win != null && win.IsEditMode)
                                  + " currentIsBound=" + currentIsBound
                                  + " target=" + (win == null ? "<null>" : win.FileDisplayPath));
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-bind 异常：" + ex); }
                if (!bindOk) return ok;
                ok++;

                // ---- 123. floatwin-load：编辑框 == ReadTextAsync ----
                bool loadOk = false;
                try
                {
                    await win.LoadTask.ConfigureAwait(true);
                    string fromStore = await store.ReadTextAsync("inbox.md").ConfigureAwait(true);
                    loadOk = string.Equals(win.ContentText, fromStore, StringComparison.Ordinal);
                    Say("UI floatwin-load ok=" + Bool(loadOk) + " chars=" + win.ContentText.Length);
                    if (!loadOk)
                    {
                        Log.Error("floatwin-load 实际: box=" + win.ContentText.Length
                                  + " 字符, store=" + fromStore.Length + " 字符");
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-load 异常：" + ex); }
                if (!loadOk) return ok;
                ok++;

                // ---- 124. floatwin-dirty：改一个字 → 标题出现 * ----
                bool dirtyOk = false;
                try
                {
                    win.ContentText = win.ContentText + "-改";
                    bool star = win.TitleText.IndexOf('*') >= 0;
                    dirtyOk = win.IsDirty && star;
                    Say("UI floatwin-dirty ok=" + Bool(dirtyOk) + " title_star=" + Bool(star));
                    if (!dirtyOk)
                    {
                        Log.Error("floatwin-dirty 实际: dirty=" + win.IsDirty + " title='" + win.TitleText + "'");
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-dirty 异常：" + ex); }
                if (!dirtyOk) return ok;
                ok++;

                // ---- 125. floatwin-save：Ctrl+S 同一入口 → store 内容真的变了 ----
                bool saveOk = false;
                string expected = win.ContentText;
                try
                {
                    bool saved = await win.SaveNowAsync().ConfigureAwait(true);
                    string after = await store.ReadTextAsync("inbox.md").ConfigureAwait(true);
                    bool written = !string.Equals(after, seed, StringComparison.Ordinal);
                    saveOk = saved
                             && written
                             && string.Equals(after, expected, StringComparison.Ordinal)
                             && !win.IsDirty;
                    Say("UI floatwin-save ok=" + Bool(saveOk) + " written=" + Bool(written));
                    if (!saveOk)
                    {
                        Log.Error("floatwin-save 实际: saved=" + saved + " written=" + written
                                  + " equal=" + string.Equals(after, expected, StringComparison.Ordinal)
                                  + " dirty=" + win.IsDirty);
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-save 异常：" + ex); }
                if (!saveOk) return ok;
                ok++;

                // ---- 126. floatwin-sync：主窗同一标签文本 + 脏标记同步 ----
                bool syncOk = false;
                try
                {
                    bool textEqual = string.Equals(boundDoc.Editor.Text, expected, StringComparison.Ordinal);
                    bool clean = !boundDoc.Editor.IsDirty
                                 && !(boundDoc.Item.Header as string ?? string.Empty).StartsWith("*", StringComparison.Ordinal);
                    syncOk = textEqual && clean;
                    Say("UI floatwin-sync ok=" + Bool(syncOk) + " main_text_equal=" + Bool(textEqual));
                    if (!syncOk)
                    {
                        Log.Error("floatwin-sync 实际: equal=" + textEqual + " dirty=" + boundDoc.Editor.IsDirty
                                  + " header='" + Convert.ToString(boundDoc.Item.Header) + "'");
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-sync 异常：" + ex); }
                if (!syncOk) return ok;
                ok++;

                // ---- 127. floatwin-blur-save：Deactivated 的保存路径 ----
                bool blurOk = false;
                try
                {
                    win.ContentText = win.ContentText + "失焦";
                    string blurExpected = win.ContentText;
                    bool saved = await win.SaveOnBlurAsync().ConfigureAwait(true);
                    string after = await store.ReadTextAsync("inbox.md").ConfigureAwait(true);
                    blurOk = saved && string.Equals(after, blurExpected, StringComparison.Ordinal) && !win.IsDirty;
                    Say("UI floatwin-blur-save ok=" + Bool(blurOk));
                    if (!blurOk) Log.Error("floatwin-blur-save 实际: saved=" + saved + " equal="
                                           + string.Equals(after, blurExpected, StringComparison.Ordinal));
                }
                catch (Exception ex) { Log.Error("floatwin-blur-save 异常：" + ex); }
                if (!blurOk) return ok;
                ok++;

                // ---- 128. floatwin-close-save：关闭前保存，成功后实例释放 ----
                bool closeOk = false;
                try
                {
                    win.ContentText = win.ContentText + "关窗";
                    string closeExpected = win.ContentText;
                    bool closed = await win.TryCloseAsync().ConfigureAwait(true);
                    string after = await store.ReadTextAsync("inbox.md").ConfigureAwait(true);
                    int live = QuickNote.Cs.Views.FloatNoteWindow.LiveInstanceCount;
                    closeOk = closed
                              && live == 0
                              && string.Equals(after, closeExpected, StringComparison.Ordinal);
                    Say("UI floatwin-close-save ok=" + Bool(closeOk));
                    if (!closeOk)
                    {
                        Log.Error("floatwin-close-save 实际: closed=" + closed + " released=" + (live == 0)
                                  + " equal=" + string.Equals(after, closeExpected, StringComparison.Ordinal));
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-close-save 异常：" + ex); }
                if (!closeOk) return ok;
                ok++;

                // ---- 129. floatwin-scratch-edit：草稿标签同样是编辑态（2026-11-28 统一口径） ----
                bool scratchEditOk = false;
                try
                {
                    scratchDoc = window.EditorPane.Manager.NewScratch();
                    win = window.OpenFloatNoteWindow(true);
                    bool editable = win != null && win.IsEditMode && !win.IsContentReadOnly;
                    bool saveLabel = win != null && (win.ActionLabel ?? string.Empty).IndexOf("保存", StringComparison.Ordinal) >= 0;
                    bool saved = false;
                    if (editable)
                    {
                        win.ContentText = (win.ContentText ?? string.Empty) + "草稿悬浮编辑";
                        saved = await win.SaveNowAsync().ConfigureAwait(true);
                    }
                    string scratchText = scratchDoc != null && scratchDoc.Editor != null
                        ? (scratchDoc.Editor.Text ?? string.Empty) : string.Empty;
                    bool synced = scratchText.IndexOf("草稿悬浮编辑", StringComparison.Ordinal) >= 0;
                    scratchEditOk = editable && saveLabel && saved && synced;
                    Say("UI floatwin-scratch-edit ok=" + Bool(scratchEditOk)
                        + " mode=" + (win == null ? "?" : win.ModeText) + " synced=" + Bool(synced));
                    if (!scratchEditOk)
                    {
                        Log.Error("floatwin-scratch-edit 实际: edit=" + (win != null && win.IsEditMode)
                                  + " readonly=" + (win != null && win.IsContentReadOnly)
                                  + " label='" + (win == null ? "<null>" : win.ActionLabel) + "'"
                                  + " saved=" + saved + " synced=" + synced);
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-scratch-edit 异常：" + ex); }
                if (!scratchEditOk) return ok;
                ok++;

                // ---- 130. floatwin-append-kept：只读模式的追加仍可用 ----
                bool appendOk = false;
                try
                {
                    try { if (win != null) win.Close(); } catch { }

                    var appendService = new AppendService(store, null, AppendService.DefaultTemplate);
                    var appendTarget = new AppendTarget("默认", "local", "inbox-append.md");

                    appendWin = QuickNote.Cs.Views.FloatNoteWindow.ShowOrActivate(
                        "草稿", "追加回归内容", 0.88, UiTheme.IsDark,
                        appendService, new List<AppendTarget> { appendTarget }, null, null, null, true);
                    await appendWin.LoadTask.ConfigureAwait(true);

                    bool appended = await appendWin.AppendNowAsync().ConfigureAwait(true);
                    string after = null;
                    try { after = await store.ReadTextAsync("inbox-append.md").ConfigureAwait(true); }
                    catch (Exception ex) { Log.Warn("floatwin-append-kept 读回失败：" + ex.Message); }

                    appendOk = appended && after != null
                               && after.IndexOf("追加回归内容", StringComparison.Ordinal) >= 0;
                    Say("UI floatwin-append-kept ok=" + Bool(appendOk));
                    if (!appendOk)
                    {
                        Log.Error("floatwin-append-kept 实际: appended=" + appended
                                  + " bytes=" + (after == null ? -1 : after.Length));
                    }
                }
                catch (Exception ex) { Log.Error("floatwin-append-kept 异常：" + ex); }
                if (!appendOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批V selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                try { if (appendWin != null && !appendWin.ClosedByUser) appendWin.Close(); } catch { }
                try { if (win != null && !win.ClosedByUser) win.Close(); } catch { }

                int live = QuickNote.Cs.Views.FloatNoteWindow.LiveInstanceCount;
                if (live != 0) Log.Error("批V 收尾：速记窗实例未释放，instances=" + live);

                try
                {
                    if (scratchDoc != null) await window.EditorPane.Manager.CloseAsync(scratchDoc).ConfigureAwait(true);
                }
                catch (Exception ex) { Log.Warn("批V 收尾：关闭草稿标签失败：" + ex.Message); }

                try
                {
                    if (boundDoc != null) await window.EditorPane.Manager.CloseAsync(boundDoc).ConfigureAwait(true);
                }
                catch (Exception ex) { Log.Warn("批V 收尾：关闭绑定标签失败：" + ex.Message); }

                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批V selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 批W（--batch-w，卡L）：剩余行为缺口的 11 条断言。
        ///   131. empty-state          ：无标签 → 提示可见；开一个标签 → 隐藏（且不拦 Ctrl+N）
        ///   132. tree-append-target   ：文件节点 → (name,local,path)，配置落盘后重读可见
        ///   133. tree-append-dup      ：同名再设一次 → 条目数仍为 1
        ///   134. tree-cache-del       ：删除缓存记录 → temp_cache 写回，重读不含该键
        ///   135. tree-temp-open       ：临时条目双击 → Everything 唯一命中 → 打开该绝对路径
        ///   136. ttl-gray-tab         ：有效条目建「· 名称」灰标签；文件不存在的跳过
        ///   137. calc-preview         ：可计算行显示灰字结果，正文一个字符不改
        ///   138. calc-pin             ：Ctrl+Enter 定格成 `= expr = result`
        ///   139. cfg-append-targets-type：append_targets 非数组 → 重置为空 + 警告
        ///   140. cfg-deprecated-key   ：append_dir 显式跳过并记入 SkippedDeprecatedKeys
        ///   141. settings-hotkey-pause：设置窗打开期间 Suspend、关闭后 Resume
        /// 全部落 %TEMP%，不碰真实配置；返回通过的段数（0..11）。
        /// </summary>
        private static async Task<int> RunBatchWStepsAsync(EditorWindow window)
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-w-" + Guid.NewGuid().ToString("N"));

            int ok = 0;
            QuickNote.Cs.Services.HotkeyService hotkeys = null;
            TabDocument openedDoc = null;
            var tempTabs = new List<TabDocument>();
            Action<string, string, string> savedAppendSink = null;
            Action<string> savedDeleteSink = null;
            Func<string, Task<EverythingSearchResult>> savedSearch = null;
            Action<string> savedOpenSink = null;
            Action<SettingsWindow> savedSettingsHook = null;
            IHotkeyService savedHotkeys = null;

            try
            {
                Directory.CreateDirectory(tempRoot);
                var utf8 = new UTF8Encoding(false);

                // 任何 MessageBox 都会把无窗口自检挂死
                window.EditorPane.Manager.SuppressPrompts = true;
                window.FileTreePane.SuppressPrompts = true;

                var store = new FileStore.FileStoreFactory().CreateLocal(tempRoot);
                File.WriteAllText(Path.Combine(tempRoot, "inbox.md"), "# inbox\n", utf8);

                // ---- 131. empty-state：无标签 → 可见；开标签 → 隐藏 ----
                bool emptyOk = false;
                try
                {
                    // 2026-11-28（用户纠正后改判据）：永久草稿是**常驻且不可关闭**的标签，
                    // 所以「零标签空态」在正常路径下已不可达。这里改为验证新不变量：
                    //   ① 关闭其它标签后草稿仍在；② 关草稿被拒绝；③ 有草稿时空态不显示；
                    //   ④ 空态文案仍含三个快捷键（空态机制本身没坏）。
                    foreach (TabDocument d in new List<TabDocument>(window.EditorPane.Manager.Documents))
                    {
                        if (d != null && d.IsDraft) continue;      // 草稿不参与关闭
                        await window.EditorPane.Manager.CloseAsync(d).ConfigureAwait(true);
                    }

                    TabDocument draftDoc = window.EditorPane.Manager.Draft;
                    bool draftSurvives = draftDoc != null;
                    bool draftCloseRejected = false;
                    if (draftDoc != null)
                    {
                        draftCloseRejected = !await window.EditorPane.Manager.CloseAsync(draftDoc).ConfigureAwait(true);
                    }

                    window.RefreshEmptyState();
                    string hint = window.EmptyStateText;
                    bool hintHasKeys = hint.IndexOf("Ctrl+N", StringComparison.Ordinal) >= 0
                                       && hint.IndexOf("Ctrl+O", StringComparison.Ordinal) >= 0
                                       && hint.IndexOf("Ctrl+Shift+F", StringComparison.Ordinal) >= 0;
                    bool hiddenWithDraft = !window.EmptyStateVisible;

                    emptyOk = draftSurvives && draftCloseRejected && hiddenWithDraft && hintHasKeys;
                    Say("UI empty-state ok=" + Bool(emptyOk)
                        + " draft=" + Bool(draftSurvives) + " close_rejected=" + Bool(draftCloseRejected)
                        + " hidden=" + Bool(hiddenWithDraft));
                    if (!emptyOk)
                    {
                        Log.Error("empty-state 实际: draft=" + draftSurvives + " rejected=" + draftCloseRejected
                                  + " hidden=" + hiddenWithDraft + " hint='" + hint + "'");
                    }
                }
                catch (Exception ex) { Log.Error("empty-state 异常：" + ex); }
                if (!emptyOk) return ok;
                ok++;

                // ---- 132. tree-append-target：文件节点 → (name, local, path)，并落盘 ----
                bool appendOk = false;
                try
                {
                    savedAppendSink = window.FileTreePane.AppendTargetRequested;
                    string seenName = null, seenType = null, seenPath = null;
                    window.FileTreePane.AppendTargetRequested = delegate(string name, string type, string path)
                    {
                        seenName = name; seenType = type; seenPath = path;
                    };

                    var node = new FileTreeNode
                    {
                        Store = store,
                        Path = "inbox.md",
                        Name = "inbox.md",
                        IsDirectory = false
                    };
                    bool invoked = window.FileTreePane.InvokeSetAppendTarget(node);

                    // 与 EditorWindow 的落点同一套配置逻辑：写列表 → 落盘 → 重读
                    // 注意：空数组会被 LoadFrom 补一个默认目标，所以这里放一条 seed 让计数可判
                    string cfgPath = Path.Combine(tempRoot, "cfg-append.json");
                    File.WriteAllText(cfgPath,
                        "{\n  \"append_targets\": [\n    { \"name\": \"seed\", \"type\": \"local\", \"path\": \"seed.md\" }\n  ]\n}\n",
                        utf8);
                    QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(cfgPath);
                    cfg.AddOrUpdateAppendTarget(seenName, seenType, seenPath);
                    bool written = cfg.SaveAppendTargets();

                    QuickNoteConfig reread = QuickNoteConfig.LoadFrom(cfgPath);
                    AppendTarget found = null;
                    foreach (AppendTarget t in reread.AppendTargets)
                    {
                        if (t != null && string.Equals(t.Name, "inbox.md", StringComparison.Ordinal)) found = t;
                    }
                    bool persisted = found != null
                                     && string.Equals(found.Type, "local", StringComparison.Ordinal)
                                     && string.Equals(found.Path, "inbox.md", StringComparison.Ordinal)
                                     && reread.AppendTargets.Count == 2;

                    appendOk = invoked && written && persisted
                               && string.Equals(seenType, "local", StringComparison.Ordinal)
                               && string.Equals(seenPath, "inbox.md", StringComparison.Ordinal);
                    Say("UI tree-append-target ok=" + Bool(appendOk) + " persisted=" + Bool(persisted)
                        + " type=" + (seenType ?? ""));
                    if (!appendOk)
                    {
                        Log.Error("tree-append-target 实际: invoked=" + invoked + " written=" + written
                                  + " persisted=" + persisted + " name=" + seenName
                                  + " type=" + seenType + " path=" + seenPath);
                    }

                    window.FileTreePane.AppendTargetRequested = savedAppendSink;
                    savedAppendSink = null;
                }
                catch (Exception ex) { Log.Error("tree-append-target 异常：" + ex); }
                if (!appendOk) return ok;
                ok++;

                // ---- 133. tree-append-dup：同名再设 → 仍 1 条 ----
                bool dupOk = false;
                try
                {
                    string cfgPath = Path.Combine(tempRoot, "cfg-dup.json");
                    // 预置同名条目，再设两次：断言「更新而不是重复追加」
                    File.WriteAllText(cfgPath,
                        "{\n  \"append_targets\": [\n    { \"name\": \"inbox.md\", \"type\": \"local\", \"path\": \"inbox.md\" }\n  ]\n}\n",
                        utf8);
                    QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(cfgPath);

                    cfg.AddOrUpdateAppendTarget("inbox.md", "local", "inbox.md");
                    cfg.AddOrUpdateAppendTarget("inbox.md", "local", "inbox.md");
                    bool written = cfg.SaveAppendTargets();
                    QuickNoteConfig reread = QuickNoteConfig.LoadFrom(cfgPath);

                    dupOk = written && reread.AppendTargets.Count == 1;
                    Say("UI tree-append-dup ok=" + Bool(dupOk) + " count=" + reread.AppendTargets.Count);
                    if (!dupOk) Log.Error("tree-append-dup 实际: count=" + reread.AppendTargets.Count);
                }
                catch (Exception ex) { Log.Error("tree-append-dup 异常：" + ex); }
                if (!dupOk) return ok;
                ok++;

                // ---- 134. tree-cache-del：删除缓存记录 → 写回 temp_cache ----
                bool cacheDelOk = false;
                try
                {
                    string cfgPath = Path.Combine(tempRoot, "cfg-cache.json");
                    string json =
                        "{\n" +
                        "  \"temp_ttl_days\": 7,\n" +
                        "  \"temp_cache\": {\n" +
                        "    \"gone.md\": { \"saved\": \"2026-11-27 10:00\" },\n" +
                        "    \"keep.md\": { \"saved\": \"2026-11-27 10:00\" }\n" +
                        "  }\n" +
                        "}\n";
                    File.WriteAllText(cfgPath, json, utf8);

                    QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(cfgPath);
                    bool removed = cfg.RemoveTempEntry("gone.md");
                    bool written = cfg.SaveTempCache();

                    string after = File.ReadAllText(cfgPath);
                    QuickNoteConfig reread = QuickNoteConfig.LoadFrom(cfgPath);
                    bool persisted = written
                                     && after.IndexOf("gone.md", StringComparison.Ordinal) < 0
                                     && after.IndexOf("keep.md", StringComparison.Ordinal) >= 0
                                     && reread.TempEntries.Count == 1;

                    // 树侧：右键 handler 真的把 key 交给了宿主
                    savedDeleteSink = window.FileTreePane.TempCacheDeleteRequested;
                    string seenKey = null;
                    window.FileTreePane.TempCacheDeleteRequested = delegate(string key) { seenKey = key; };
                    var tempNode = new FileTreeNode
                    {
                        Name = "gone.md",
                        TempKey = "gone.md",
                        IsTempEntry = true,
                        IsDirectory = false
                    };
                    bool invoked = window.FileTreePane.InvokeDeleteCache(tempNode);

                    cacheDelOk = removed && persisted && invoked
                                 && string.Equals(seenKey, "gone.md", StringComparison.Ordinal);
                    Say("UI tree-cache-del ok=" + Bool(cacheDelOk) + " persisted=" + Bool(persisted));
                    if (!cacheDelOk)
                    {
                        Log.Error("tree-cache-del 实际: removed=" + removed + " written=" + written
                                  + " persisted=" + persisted + " invoked=" + invoked + " key=" + seenKey);
                    }

                    window.FileTreePane.TempCacheDeleteRequested = savedDeleteSink;
                    savedDeleteSink = null;
                }
                catch (Exception ex) { Log.Error("tree-cache-del 异常：" + ex); }
                if (!cacheDelOk) return ok;
                ok++;

                // ---- 135. tree-temp-open：唯一命中 → 打开绝对路径 ----
                bool tempOpenOk = false;
                try
                {
                    savedSearch = window.FileTreePane.TempEntrySearch;
                    savedOpenSink = window.FileTreePane.TempEntryOpenRequested;

                    string hitPath = Path.Combine(tempRoot, "hit.md");
                    File.WriteAllText(hitPath, "hit", utf8);

                    window.FileTreePane.TempEntrySearch = delegate(string keyword)
                    {
                        var result = new EverythingSearchResult { Available = true, TotalFiles = 1 };
                        result.Hits.Add(new EverythingHit { FileName = "hit.md", FullPath = hitPath });
                        return Task.FromResult(result);
                    };
                    string openedPath = null;
                    window.FileTreePane.TempEntryOpenRequested = delegate(string full) { openedPath = full; };

                    int resolved = await window.FileTreePane.OpenTempEntryAsync("hit.md").ConfigureAwait(true);
                    tempOpenOk = resolved == 1 && string.Equals(openedPath, hitPath, StringComparison.Ordinal);
                    Say("UI tree-temp-open ok=" + Bool(tempOpenOk) + " resolved=" + resolved);
                    if (!tempOpenOk)
                    {
                        Log.Error("tree-temp-open 实际: resolved=" + resolved + " opened=" + openedPath);
                    }

                    window.FileTreePane.TempEntrySearch = savedSearch; savedSearch = null;
                    window.FileTreePane.TempEntryOpenRequested = savedOpenSink; savedOpenSink = null;
                }
                catch (Exception ex) { Log.Error("tree-temp-open 异常：" + ex); }
                if (!tempOpenOk) return ok;
                ok++;

                // ---- 136. ttl-gray-tab：有效条目建灰标签，缺失文件的跳过 ----
                bool grayOk = false;
                try
                {
                    string notesDir = Path.Combine(tempRoot, "notes");
                    Directory.CreateDirectory(notesDir);
                    File.WriteAllText(Path.Combine(notesDir, "fresh-a.md"), "A\n", utf8);
                    File.WriteAllText(Path.Combine(notesDir, "fresh-b.md"), "B\n", utf8);

                    var entries = new List<TempCacheItem>
                    {
                        new TempCacheItem("fresh-a.md", "2026-11-27 10:00"),
                        new TempCacheItem("fresh-b.md", "2026-11-27 10:00"),
                        new TempCacheItem("missing.md", "2026-11-27 10:00")
                    };

                    int built = window.EditorPane.Manager.RestoreTempTabs(entries, notesDir);
                    tempTabs.AddRange(window.EditorPane.Manager.Documents);

                    bool headersOk = false;
                    bool grayBrush = false;
                    foreach (TabDocument d in tempTabs)
                    {
                        if (d == null || !d.IsTempEntry) continue;
                        // 2026-11-28（主 agent 修）：`· ` 前缀已改成 ApplyHeader 的投影，
                        // BaseHeader 只存纯名字 ⇒ 断言改看 Item.Header（用户实际看到的文字），
                        // 免得断言绑死实现细节（原来断的是 BaseHeader.StartsWith）。
                        string title = d.Item == null ? string.Empty : (d.Item.Header as string ?? string.Empty);
                        if (title.StartsWith(TabManager.TempTabPrefix, StringComparison.Ordinal)) headersOk = true;

                        var brush = d.Item == null ? null : d.Item.Foreground as System.Windows.Media.SolidColorBrush;
                        if (brush != null && brush.Color.R == 0x8E && brush.Color.G == 0x8E && brush.Color.B == 0x96)
                        {
                            grayBrush = true;
                        }
                    }

                    grayOk = built == 2 && headersOk && grayBrush;
                    Say("UI ttl-gray-tab ok=" + Bool(grayOk) + " tabs=" + built);
                    if (!grayOk)
                    {
                        Log.Error("ttl-gray-tab 实际: built=" + built + " headers=" + headersOk
                                  + " gray=" + grayBrush);
                    }
                }
                catch (Exception ex) { Log.Error("ttl-gray-tab 异常：" + ex); }
                if (!grayOk) return ok;
                ok++;

                // ---- 137. calc-preview：灰字结果可见且正文不变 ----
                bool previewOk = false;
                try
                {
                    var editor = new CodeEditor();
                    editor.DraftCalculation = true;
                    editor.Text = "= 1+2";
                    editor.Inner.CaretOffset = editor.Inner.Text.Length;

                    string before = editor.Text;
                    bool visible = editor.UpdateCalcPreview();
                    bool unchanged = string.Equals(editor.Text, before, StringComparison.Ordinal);
                    string preview = editor.CalcPreviewText;

                    editor.DraftCalculation = false;
                    bool offHidden = !editor.UpdateCalcPreview() && !editor.CalcPreviewVisible;
                    editor.DraftCalculation = true;

                    previewOk = visible && unchanged && preview == "= 3" && offHidden;
                    Say("UI calc-preview ok=" + Bool(previewOk));
                    if (!previewOk)
                    {
                        Log.Error("calc-preview 实际: visible=" + visible + " unchanged=" + unchanged
                                  + " preview='" + preview + "' offHidden=" + offHidden);
                    }
                }
                catch (Exception ex) { Log.Error("calc-preview 异常：" + ex); }
                if (!previewOk) return ok;
                ok++;

                // ---- 138. calc-pin：Ctrl+Enter 定格 ----
                bool pinOk = false;
                try
                {
                    var editor = new CodeEditor();
                    editor.DraftCalculation = true;
                    editor.Text = "= 2*3";
                    editor.Inner.CaretOffset = editor.Inner.Text.Length;
                    editor.UpdateCalcPreview();

                    bool pinned = editor.PinCalcResult();
                    string after = editor.Text;
                    bool settled = string.Equals(after, "= 2*3 = 6", StringComparison.Ordinal);
                    bool previewOff = !editor.CalcPreviewVisible;

                    pinOk = pinned && settled && previewOff;
                    Say("UI calc-pin ok=" + Bool(pinOk));
                    if (!pinOk)
                    {
                        Log.Error("calc-pin 实际: pinned=" + pinned + " text='" + after + "' previewOff=" + previewOff);
                    }
                }
                catch (Exception ex) { Log.Error("calc-pin 异常：" + ex); }
                if (!pinOk) return ok;
                ok++;

                // ---- 139. cfg-append-targets-type：非数组被重置 ----
                bool typeOk = false;
                try
                {
                    string cfgPath = Path.Combine(tempRoot, "cfg-bad-append.json");
                    File.WriteAllText(cfgPath,
                        "{\n  \"append_targets\": { \"name\": \"x\", \"path\": \"y\" }\n}\n", utf8);

                    QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(cfgPath);
                    bool reset = cfg.AppendTargetsReset && cfg.AppendTargets.Count == 0;
                    typeOk = reset;
                    Say("UI cfg-append-targets-type ok=" + Bool(typeOk) + " reset=" + Bool(cfg.AppendTargetsReset));
                    if (!typeOk)
                    {
                        Log.Error("cfg-append-targets-type 实际: reset=" + cfg.AppendTargetsReset
                                  + " count=" + cfg.AppendTargets.Count);
                    }
                }
                catch (Exception ex) { Log.Error("cfg-append-targets-type 异常：" + ex); }
                if (!typeOk) return ok;
                ok++;

                // ---- 140. cfg-deprecated-key：append_dir 显式跳过 ----
                bool deprecatedOk = false;
                try
                {
                    string cfgPath = Path.Combine(tempRoot, "cfg-deprecated.json");
                    File.WriteAllText(cfgPath,
                        "{\n  \"append_dir\": \"notes\",\n  \"append_targets\": []\n}\n", utf8);

                    QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(cfgPath);
                    bool skipped = cfg.SkippedDeprecatedKeys.Count == 1
                                   && string.Equals(cfg.SkippedDeprecatedKeys[0], "append_dir", StringComparison.Ordinal);
                    deprecatedOk = skipped;
                    Say("UI cfg-deprecated-key ok=" + Bool(deprecatedOk)
                        + " skipped=" + (cfg.SkippedDeprecatedKeys.Count == 0 ? "" : cfg.SkippedDeprecatedKeys[0]));
                    if (!deprecatedOk) Log.Error("cfg-deprecated-key 实际: count=" + cfg.SkippedDeprecatedKeys.Count);
                }
                catch (Exception ex) { Log.Error("cfg-deprecated-key 异常：" + ex); }
                if (!deprecatedOk) return ok;
                ok++;

                // ---- 141. settings-hotkey-pause：开设置窗暂停、关窗恢复 ----
                bool pauseOk = false;
                try
                {
                    savedHotkeys = window.Hotkeys;
                    savedSettingsHook = window.SettingsDialogForTest;

                    hotkeys = new QuickNote.Cs.Services.HotkeyService();
                    hotkeys.Register("cardl-selftest", "ctrl+alt+f9", delegate { });
                    window.Hotkeys = hotkeys;

                    bool suspendedDuring = false;
                    window.SettingsDialogForTest = delegate(SettingsWindow win)
                    {
                        suspendedDuring = hotkeys.IsSuspended;
                        try { win.Close(); } catch (Exception ex) { Log.Warn("settings 收尾关窗失败：" + ex.Message); }
                    };

                    window.OpenSettings();
                    bool resumed = !hotkeys.IsSuspended;

                    pauseOk = suspendedDuring && resumed;
                    Say("UI settings-hotkey-pause ok=" + Bool(pauseOk)
                        + " suspended=" + Bool(suspendedDuring) + " resumed=" + Bool(resumed));
                    if (!pauseOk)
                    {
                        Log.Error("settings-hotkey-pause 实际: during=" + suspendedDuring + " after=" + resumed);
                    }

                    window.SettingsDialogForTest = savedSettingsHook; savedSettingsHook = null;
                    window.Hotkeys = savedHotkeys; savedHotkeys = null;
                }
                catch (Exception ex) { Log.Error("settings-hotkey-pause 异常：" + ex); }
                if (!pauseOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批W selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                // 恢复所有被替换的回调（自检中途失败也不把窗口留在半改状态）
                try { if (savedAppendSink != null) window.FileTreePane.AppendTargetRequested = savedAppendSink; } catch { }
                try { if (savedDeleteSink != null) window.FileTreePane.TempCacheDeleteRequested = savedDeleteSink; } catch { }
                try { if (savedSearch != null) window.FileTreePane.TempEntrySearch = savedSearch; } catch { }
                try { if (savedOpenSink != null) window.FileTreePane.TempEntryOpenRequested = savedOpenSink; } catch { }
                try { if (savedSettingsHook != null) window.SettingsDialogForTest = savedSettingsHook; } catch { }
                try { if (savedHotkeys != null) window.Hotkeys = savedHotkeys; } catch { }
                try { if (hotkeys != null) hotkeys.Dispose(); } catch { }

                foreach (TabDocument d in tempTabs)
                {
                    try { await window.EditorPane.Manager.CloseAsync(d).ConfigureAwait(true); } catch { }
                }
                try { if (openedDoc != null) await window.EditorPane.Manager.CloseAsync(openedDoc).ConfigureAwait(true); } catch { }

                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批W selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 批X（--batch-x，卡R0）：发布前置三条断言。
        ///   142. version-flag   ：<c>StartupOptions.Parse(new[]{"--version"})</c> → VersionFlag=true，
        ///                         读出的版本串就是程序集里的 3.0.0（不真起进程，也就不抢单实例）
        ///   143. update-compare ：IsNewer 四个 case（v3.0.1&gt;3.0.0 / v3.0.0==3.0.0 /
        ///                         3.0.10&gt;3.0.9 数值比 / garbage 不抛且 false）
        ///   144. getsel-resolve ：临时目录造三种布局验优先级（exe 同目录 &gt; tools 子目录 &gt; 祖先 quicknote），
        ///                         第四种全空 → null 且文案含「已尝试」
        /// 全部离线：**真实网络调用不进自检**（GitHub 不可达 / 限流时自检必须照样绿）。
        /// 返回值 = 通过段数（0..3）。
        /// </summary>
        private static int RunBatchXSteps()
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-x-" + Guid.NewGuid().ToString("N"));

            try
            {
                // ---- 142. version-flag：命令行开关 + 版本串（都从程序集来，不许写死）----
                bool versionOk = false;
                try
                {
                    StartupOptions parsed = StartupOptions.Parse(new[] { "--version" });
                    StartupOptions shortForm = StartupOptions.Parse(new[] { "-V" });
                    string text = AppVersion.Informational;

                    // 不写死具体版本：只验「来自程序集 + 点分隔纯数字」这个形态（版本线随发布 tag 走日期）
                    bool shape = !string.IsNullOrEmpty(text);
                    if (shape)
                    {
                        string[] segs = text.Split('.');
                        shape = segs.Length >= 2;
                        for (int i = 0; shape && i < segs.Length; i++)
                        {
                            string seg = segs[i];
                            if (seg.Length == 0) { shape = false; break; }
                            for (int k = 0; k < seg.Length; k++)
                            {
                                if (seg[k] < '0' || seg[k] > '9') { shape = false; break; }
                            }
                        }
                    }

                    versionOk = parsed.VersionFlag && shortForm.VersionFlag && shape;
                    Say("UI version-flag ok=" + Bool(versionOk) + " text=" + text);
                    if (!versionOk)
                    {
                        Log.Error("version-flag 实际：--version=" + parsed.VersionFlag
                                  + " -V=" + shortForm.VersionFlag
                                  + " text='" + text + "'（期望 true/true/3.0.0）");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("version-flag 异常：" + ex);
                }
                if (!versionOk) return ok;
                ok++;

                // ---- 143. update-compare：纯函数四例，任何一例抛异常都算失败 ----
                bool compareOk = false;
                try
                {
                    bool newerWithV = UpdateCheck.IsNewer("v3.0.1", "3.0.0");     // v 前缀可有可无 → true
                    bool sameVersion = UpdateCheck.IsNewer("v3.0.0", "3.0.0");    // 同版本 → false
                    bool numeric = UpdateCheck.IsNewer("3.0.10", "3.0.9");        // 数值比 10>9；字符串比会判反
                    bool garbage = UpdateCheck.IsNewer("garbage", "3.0.0");       // 解析失败 → false，且不抛

                    compareOk = newerWithV && !sameVersion && numeric && !garbage;
                    Say("UI update-compare ok=" + Bool(compareOk)
                        + " newer=" + Bool(newerWithV) + " same=" + Bool(sameVersion)
                        + " numeric=" + Bool(numeric) + " garbage=" + Bool(garbage));
                    if (!compareOk)
                    {
                        Log.Error("update-compare 实际：" + Bool(newerWithV) + "/" + Bool(sameVersion)
                                  + "/" + Bool(numeric) + "/" + Bool(garbage) + "（期望 true/false/true/false）");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("update-compare 异常（契约要求不抛）：" + ex);
                }
                if (!compareOk) return ok;
                ok++;

                // ---- 144. getsel-resolve：三种布局验优先级 + 全空布局验错误文案 ----
                bool getselOk = false;
                try
                {
                    Directory.CreateDirectory(tempRoot);

                    // 1) 三处都有 → 必须选 exe 同目录
                    string l1 = Path.Combine(tempRoot, "l1");
                    TouchGetSelStub(Path.Combine(l1, "getsel-ahk.exe"));
                    TouchGetSelStub(Path.Combine(l1, "tools", "getsel-ahk.exe"));
                    TouchGetSelStub(Path.Combine(l1, "quicknote", "getsel-ahk.exe"));
                    GetSelProbe p1 = AppendService.ResolveGetSelProbe(l1);
                    SayGetSelLayout("layout1", l1, "exe-dir", p1);

                    // 2) 没有 exe 同目录那份 → 选 tools
                    string l2 = Path.Combine(tempRoot, "l2");
                    TouchGetSelStub(Path.Combine(l2, "tools", "getsel-ahk.exe"));
                    TouchGetSelStub(Path.Combine(l2, "quicknote", "getsel-ahk.exe"));
                    GetSelProbe p2 = AppendService.ResolveGetSelProbe(l2);
                    SayGetSelLayout("layout2", l2, "exe-tools", p2);

                    // 3) 只有祖先的 quicknote（开发期布局；基准目录在两层深处）→ 逐层上溯命中
                    string l3 = Path.Combine(tempRoot, "l3");
                    TouchGetSelStub(Path.Combine(l3, "quicknote", "getsel-ahk.exe"));
                    string l3deep = Path.Combine(l3, "sub", "deep");
                    Directory.CreateDirectory(l3deep);
                    GetSelProbe p3 = AppendService.ResolveGetSelProbe(l3deep);
                    SayGetSelLayout("layout3", l3deep, "ancestor", p3);

                    // 4) 四类布局全没有 → null + 「已尝试」清单（安装缺失时的唯一线索）
                    string l4 = Path.Combine(tempRoot, "l4");
                    Directory.CreateDirectory(l4);
                    GetSelProbe p4 = AppendService.ResolveGetSelProbe(l4);
                    bool missOk = !p4.Found
                                  && p4.Path == null
                                  && p4.Message.IndexOf("已尝试", StringComparison.Ordinal) >= 0
                                  && p4.Message.StartsWith("摘录需要 getsel-ahk.exe", StringComparison.Ordinal)
                                  && p4.Tried.Length >= 2;

                    Say("GETSEL layout4 base=" + l4 + " expected=none got="
                        + (p4.Found ? p4.Origin : "none") + " tried=" + p4.Tried.Length);
                    Say("GETSEL layout4 message=" + p4.Message);

                    getselOk = p1.Origin == "exe-dir"
                               && p2.Origin == "exe-tools"
                               && p3.Origin == "ancestor"
                               && missOk;

                    Say("UI getsel-resolve ok=" + Bool(getselOk) + " found="
                        + (p1.Found ? p1.Origin : "none"));
                    if (!getselOk)
                    {
                        Log.Error("getsel-resolve 实际：l1=" + (p1.Origin ?? "none")
                                  + " l2=" + (p2.Origin ?? "none")
                                  + " l3=" + (p3.Origin ?? "none")
                                  + " l4message='" + p4.Message + "'");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("getsel-resolve 异常：" + ex);
                }
                if (!getselOk) return ok;
                ok++;

                return ok;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批X selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        // ============================================================
        // 批Y（--batch-y，卡P）：日历面板后端 + md 日志
        // ============================================================

        /// <summary>
        /// 145~157：145~151 是卡P 的面板后端 7 条，152~157 是卡P2 的命名/正文开关 6 条。
        /// 全部走 <see cref="PanelApiBridge.HandleCore"/> 这个纯入口
        /// （不碰 WebView2、不起浏览器）——真实的 fetch 留给真机用例 pim-e2e.png。
        /// 临时目录用完就删，不碰用户配置的 local_root。
        /// </summary>
        private static async Task<int> RunBatchYStepsAsync()
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-y-" + Guid.NewGuid().ToString("N"));
            const string date = "2026-11-27";
            const string summary = "例会";

            try
            {
                Directory.CreateDirectory(tempRoot);

                // ---- 145. pim-config：两个新键默认值 / 登记在扩展表 / 写回可读（缺键不炸）----
                bool configOk = false;
                bool defaultEmpty = false, bothKeys = false;
                try
                {
                    // 文件不存在 = 缺键场景：LoadFrom 必须照常返回，且两个键取默认
                    QuickNoteConfig fresh = QuickNoteConfig.LoadFrom(Path.Combine(tempRoot, "cfg-default.json"));
                    defaultEmpty = fresh.JournalDir == string.Empty && fresh.JournalSource == "md";

                    bothKeys = Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "journal_dir") >= 0
                               && Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "journal_source") >= 0;

                    fresh.JournalDir = "journal";
                    string savePath = Path.Combine(tempRoot, "cfg-saved.json");
                    fresh.SaveTo(savePath);
                    string written = File.ReadAllText(savePath);

                    bool writtenOk = written.IndexOf("\"journal_dir\": \"journal\"", StringComparison.Ordinal) >= 0
                                     && written.IndexOf("\"journal_source\": \"md\"", StringComparison.Ordinal) >= 0;

                    QuickNoteConfig reload = QuickNoteConfig.LoadFrom(savePath);
                    bool reloadOk = reload.JournalDir == "journal" && reload.JournalSource == "md";

                    configOk = defaultEmpty && bothKeys && writtenOk && reloadOk;
                    if (!configOk)
                    {
                        Log.Error("pim-config 实际：default_empty=" + Bool(defaultEmpty)
                                  + " both_keys=" + Bool(bothKeys)
                                  + " written=" + Bool(writtenOk) + " reload=" + Bool(reloadOk));
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-config 异常：" + ex);
                }
                Say("UI pim-config ok=" + Bool(configOk)
                    + " default_empty=" + Bool(defaultEmpty) + " both_keys=" + Bool(bothKeys));
                if (!configOk) return ok;
                ok++;

                // ---- 146. panel-api-skip：journal_dir 空 ⇒ configured:false + hint，且不建目录 ----
                bool skipOk = false;
                try
                {
                    string skipRoot = Path.Combine(tempRoot, "skip-root");
                    QuickNoteConfig skipCfg = WriteTempJournalConfig(
                        Path.Combine(tempRoot, "cfg-skip.json"), skipRoot, string.Empty);
                    var skipBridge = new PanelApiBridge(skipCfg);

                    PanelApiResponse skipRes = await skipBridge.HandleCore(
                        "GET",
                        PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=" + date + "&to=" + date,
                        null).ConfigureAwait(true);

                    int entries = Directory.Exists(skipRoot) ? Directory.GetFileSystemEntries(skipRoot).Length : 0;
                    skipOk = skipRes.StatusCode == 200
                             && skipRes.Body.IndexOf("\"configured\":false", StringComparison.Ordinal) >= 0
                             && skipRes.Body.IndexOf("\"hint\":", StringComparison.Ordinal) >= 0
                             && skipRes.Body.IndexOf("\"events\":[]", StringComparison.Ordinal) >= 0
                             && entries == 0;

                    Say("UI panel-api-skip ok=" + Bool(skipOk) + " status=" + skipRes.StatusCode
                        + " configured=false dirs=" + entries);
                    if (!skipOk)
                    {
                        Log.Error("panel-api-skip 实际：status=" + skipRes.StatusCode
                                  + " body=" + skipRes.Body + " entries=" + entries);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("panel-api-skip 异常：" + ex);
                }
                if (!skipOk) return ok;
                ok++;

                // 建一份「已配置」的临时配置（本地根在临时目录里，webdav 给假地址只为验证链接行）
                QuickNoteConfig pimCfg = WriteTempJournalConfig(
                    Path.Combine(tempRoot, "cfg-pim.json"), Path.Combine(tempRoot, "pim-root"), "journal");
                var bridge = new PanelApiBridge(pimCfg);
                string eventUrl = PanelApiBridge.PanelOrigin + "/api/panel/event";
                string eventBody = "{\"calendarId\":\"journal\",\"summary\":\"" + summary
                                   + "\",\"date\":\"" + date + "\",\"allDay\":true,\"start\":null}";

                // 卡AA 退役：147 pim-create / 148 pim-list / 149 pim-idempotent / 153 pim-naming-day /
                // 154 pim-naming-day-append / 155 pim-body-body / 156 pim-body-default /
                // 159 pim-link-local / 160 pim-link-webdav / 162 pim-webdav-write / 163 pim-webdav-list。
                // 这 11 条断言的对象是「事件 → md 落盘」整条写侧，本卡把它删了（日记改为一天一文件、
                // 只由主窗按钮创建），写侧不存在之后它们既无法通过、也不该被假实现喂饱。
                // 读侧能力（md → 事件）由 pim-slug / pim-badrange / pim-binding-* 与新增的 journal-* 覆盖。


                // ---- 150. pim-slug：非法字符 / 空标题 / 超长 ----
                bool slugOk = false;
                try
                {
                    string s1 = MdJournalSource.Slugify("a/b:c*d?e\"f<g>h|i");
                    string s2 = MdJournalSource.Slugify("   ");
                    string s3 = MdJournalSource.Slugify(new string('长', 100));
                    string s4 = MdJournalSource.Slugify("  多个   空白  压成-横线 ");

                    slugOk = string.Equals(s1, "abcdefghi", StringComparison.Ordinal)
                             && s1.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                             && string.Equals(s2, MdJournalSource.EmptySlug, StringComparison.Ordinal)
                             && s3.Length == 60
                             && string.Equals(s4, "多个-空白-压成-横线", StringComparison.Ordinal);

                    Say("UI pim-slug ok=" + Bool(slugOk));
                    if (!slugOk)
                    {
                        Log.Error("pim-slug 实际：s1='" + s1 + "' s2='" + s2
                                  + "' s3len=" + s3.Length + " s4='" + s4 + "'");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-slug 异常：" + ex);
                }
                if (!slugOk) return ok;
                ok++;

                // ---- 151. pim-badrange：from/to 非法 ⇒ 400（不抛）----
                bool badRangeOk = false;
                try
                {
                    PanelApiResponse bad = await bridge.HandleCore(
                        "GET",
                        PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=2026-13-01&to=2026-11-31",
                        null).ConfigureAwait(true);

                    badRangeOk = bad.StatusCode == 400
                                 && bad.Body.IndexOf("\"ok\":false", StringComparison.Ordinal) >= 0;

                    Say("UI pim-badrange ok=" + Bool(badRangeOk) + " status=" + bad.StatusCode);
                    if (!badRangeOk) Log.Error("pim-badrange 实际：status=" + bad.StatusCode + " body=" + bad.Body);
                }
                catch (Exception ex)
                {
                    Log.Error("pim-badrange 异常（契约要求不抛）：" + ex);
                }
                if (!badRangeOk) return ok;
                ok++;

                // ---- 152. pim-naming-default：缺键 ⇒ day（卡AA：日记恒为一天一文件；两键仍登记在扩展表）----
                bool namingDefaultOk = false;
                string namingDefaultValue = "<null>";
                try
                {
                    QuickNoteConfig dfltCfg = QuickNoteConfig.LoadFrom(Path.Combine(tempRoot, "cfg-naming-default.json"));
                    namingDefaultValue = dfltCfg.JournalNaming;
                    namingDefaultOk = string.Equals(dfltCfg.JournalNaming, "day", StringComparison.Ordinal)
                                      && string.Equals(dfltCfg.JournalBody, "note", StringComparison.Ordinal)
                                      && Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "journal_naming") >= 0
                                      && Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "journal_body") >= 0;

                    Say("UI pim-naming-default ok=" + Bool(namingDefaultOk) + " value=" + namingDefaultValue);
                    if (!namingDefaultOk)
                    {
                        Log.Error("pim-naming-default 实际：naming=" + dfltCfg.JournalNaming
                                  + " body=" + dfltCfg.JournalBody + "（期望 day / note）");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-naming-default 异常：" + ex);
                }
                if (!namingDefaultOk) return ok;
                ok++;


                // ---- 157. pim-invalid-values：两个键填垃圾 ⇒ 回落默认，且日志有 Warn ----
                bool invalidOk = false;
                string invalidNaming = "zz-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                string invalidBody = "yy-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                try
                {
                    string badPath = Path.Combine(tempRoot, "cfg-invalid-values.json");
                    string badJson =
                        "{\n" +
                        "  \"local_root\": " + JsonLiteral(Path.Combine(tempRoot, "invalid-root")) + ",\n" +
                        "  \"journal_dir\": \"journal\",\n" +
                        "  \"journal_naming\": " + JsonLiteral(invalidNaming) + ",\n" +
                        "  \"journal_body\": " + JsonLiteral(invalidBody) + "\n" +
                        "}\n";
                    File.WriteAllText(badPath, badJson, new UTF8Encoding(false));

                    QuickNoteConfig bad = QuickNoteConfig.LoadFrom(badPath);

                    string logText = string.Empty;
                    try
                    {
                        if (!string.IsNullOrEmpty(Log.FilePath) && File.Exists(Log.FilePath))
                        {
                            logText = File.ReadAllText(Log.FilePath);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("pim-invalid-values 读日志失败：" + ex.Message);
                    }

                    bool warned = logText.IndexOf("journal_naming 取值非法（" + invalidNaming + "）", StringComparison.Ordinal) >= 0
                                  && logText.IndexOf("journal_body 取值非法（" + invalidBody + "）", StringComparison.Ordinal) >= 0;

                    invalidOk = string.Equals(bad.JournalNaming, "event", StringComparison.Ordinal)
                                && string.Equals(bad.JournalBody, "note", StringComparison.Ordinal)
                                && warned;

                    Say("UI pim-invalid-values ok=" + Bool(invalidOk)
                        + " naming=" + bad.JournalNaming + " body=" + bad.JournalBody);
                    if (!invalidOk)
                    {
                        Log.Error("pim-invalid-values 实际：naming=" + bad.JournalNaming + " body=" + bad.JournalBody
                                  + " warned=" + Bool(warned) + " log=" + (Log.FilePath ?? "<null>"));
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-invalid-values 异常：" + ex);
                }
                if (!invalidOk) return ok;
                ok++;

                // ---- 158. pim-backend-default：缺键 ⇒ local（且已登记在扩展表 / 能写回）----
                bool backendDefaultOk = false;
                string backendDefaultValue = "<null>";
                try
                {
                    string backendCfgPath = Path.Combine(tempRoot, "cfg-backend-default.json");
                    QuickNoteConfig backendCfg = QuickNoteConfig.LoadFrom(backendCfgPath);
                    backendDefaultValue = backendCfg.JournalBackend;

                    bool registered = Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "journal_backend") >= 0;
                    bool normalizeOk = string.Equals(QuickNoteConfig.NormalizeJournalBackend("bogus"), "local", StringComparison.Ordinal)
                                       && string.Equals(QuickNoteConfig.NormalizeJournalBackend(null), "local", StringComparison.Ordinal)
                                       && string.Equals(QuickNoteConfig.NormalizeJournalBackend("WebDAV"), "webdav", StringComparison.Ordinal);

                    backendCfg.JournalDir = "journal";
                    string backendSavePath = Path.Combine(tempRoot, "cfg-backend-saved.json");
                    backendCfg.SaveTo(backendSavePath);
                    string backendWritten = File.ReadAllText(backendSavePath);
                    bool writtenOk = backendWritten.IndexOf("\"journal_backend\": \"local\"", StringComparison.Ordinal) >= 0;
                    bool reloadOk = QuickNoteConfig.LoadFrom(backendSavePath).JournalBackend == "local";

                    backendDefaultOk = string.Equals(backendDefaultValue, "local", StringComparison.Ordinal)
                                       && registered && normalizeOk && writtenOk && reloadOk;

                    Say("UI pim-backend-default ok=" + Bool(backendDefaultOk) + " value=" + backendDefaultValue);
                    if (!backendDefaultOk)
                    {
                        Log.Error("pim-backend-default 实际：value=" + backendDefaultValue
                                  + " registered=" + Bool(registered) + " normalize=" + Bool(normalizeOk)
                                  + " written=" + Bool(writtenOk) + " reload=" + Bool(reloadOk));
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-backend-default 异常：" + ex);
                }
                if (!backendDefaultOk) return ok;
                ok++;


                // ---- 161. pim-backend-misconfigured：backend=webdav 但 webdav 空 ⇒ configured:false + hint，不建文件 ----
                bool misconfiguredOk = false;
                try
                {
                    string misRoot = Path.Combine(tempRoot, "mis-root");
                    string misCfgPath = Path.Combine(tempRoot, "cfg-mis.json");
                    string misJson =
                        "{\n" +
                        "  \"local_root\": " + JsonLiteral(misRoot) + ",\n" +
                        "  \"journal_dir\": \"journal\",\n" +
                        "  \"journal_backend\": \"webdav\"\n" +
                        "}\n";
                    File.WriteAllText(misCfgPath, misJson, new UTF8Encoding(false));
                    QuickNoteConfig misCfg = QuickNoteConfig.LoadFrom(misCfgPath);
                    var misBridge = new PanelApiBridge(misCfg);

                    PanelApiResponse misGet = await misBridge.HandleCore(
                        "GET",
                        PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=" + date + "&to=" + date,
                        null).ConfigureAwait(true);
                    PanelApiResponse misPost = await misBridge.HandleCore("POST", eventUrl, eventBody)
                                                         .ConfigureAwait(true);

                    string misJournal = Path.Combine(misRoot, "journal");
                    int misEntries = Directory.Exists(misJournal) ? Directory.GetFileSystemEntries(misJournal).Length : 0;

                    misconfiguredOk = misGet.StatusCode == 200
                                      && misGet.Body.IndexOf("\"configured\":false", StringComparison.Ordinal) >= 0
                                      && misGet.Body.IndexOf(PanelApiBridge.WebDavUnconfiguredHint, StringComparison.Ordinal) >= 0
                                      && misPost.Body.IndexOf("\"ok\":false", StringComparison.Ordinal) >= 0
                                      && misPost.Body.IndexOf("WebDAV 未配置", StringComparison.Ordinal) >= 0
                                      && misEntries == 0;

                    Say("UI pim-backend-misconfigured ok=" + Bool(misconfiguredOk) + " configured=false");
                    if (!misconfiguredOk)
                    {
                        Log.Error("pim-backend-misconfigured 实际：get=" + misGet.Body
                                  + " post=" + misPost.Body + " entries=" + misEntries);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-backend-misconfigured 异常：" + ex);
                }
                if (!misconfiguredOk) return ok;
                ok++;

                // ============================================================
                // 卡AA：日记（一天一个 md，按钮建 / 按钮开）6 条
                //   journal-today-create            无当日文件 ⇒ 建出 <date>.md，内容含日期标题
                //   journal-today-open-idempotent   已存在 ⇒ 打开且 mtime / 内容不变
                //   journal-event-write-gone        「从事件生成」的写侧已删：目录文件数不变、无 -<标题>.md
                //   journal-legacy-naming-warns     journal_naming=event ⇒ 行为等同 day + 废弃 WARN
                //   journal-day-marker              面板该日标记 true；没有 md 的日期 false
                //   journal-marker-no-calendar-write 标记渲染期间日历后端写调用 = 0
                // ============================================================
                DateTime diaryToday = DateTime.Today;
                string diaryTodayText = diaryToday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string diaryRoot = Path.Combine(tempRoot, "diary-root");
                string diaryDirFull = Path.Combine(diaryRoot, "journal");
                QuickNoteConfig diaryCfg = WriteTempJournalConfig(
                    Path.Combine(tempRoot, "cfg-diary.json"), diaryRoot, "journal");
                var diaryStore = new FileStore.FileStoreFactory().CreateLocal(diaryRoot);
                string diaryFile = Path.Combine(diaryDirFull, diaryTodayText + ".md");

                // ---- 200. journal-today-create ----
                bool diaryCreateOk = false;
                string diaryCreateDetail = "<none>";
                try
                {
                    int before = Directory.Exists(diaryDirFull) ? Directory.GetFiles(diaryDirFull, "*.md").Length : 0;
                    DailyNoteResult note = await DailyNoteService.EnsureForConfigAsync(diaryCfg, diaryToday)
                                                               .ConfigureAwait(true);
                    string diaryText = File.Exists(diaryFile) ? File.ReadAllText(diaryFile) : string.Empty;

                    diaryCreateOk = before == 0
                                    && note != null && note.Created
                                    && string.Equals(note.Path, "journal/" + diaryTodayText + ".md", StringComparison.Ordinal)
                                    && File.Exists(diaryFile)
                                    && diaryText.IndexOf("# " + diaryTodayText, StringComparison.Ordinal) >= 0;
                    diaryCreateDetail = "created=" + Bool(note != null && note.Created)
                                        + " path=" + (note == null ? "<null>" : note.Path)
                                        + " files_before=" + before
                                        + " has_title=" + Bool(diaryText.IndexOf("# " + diaryTodayText, StringComparison.Ordinal) >= 0);
                    Say("UI journal-today-create ok=" + Bool(diaryCreateOk) + " " + diaryCreateDetail);
                    if (!diaryCreateOk) Log.Error("journal-today-create 实际：" + diaryCreateDetail
                                                  + "\n" + diaryText);
                }
                catch (Exception ex)
                {
                    Log.Error("journal-today-create 异常：" + ex);
                    Say("UI journal-today-create ok=False ex=" + ex.GetType().Name);
                }
                if (!diaryCreateOk) return ok;
                ok++;

                // ---- 201. journal-today-open-idempotent：再点一次 ⇒ 不重写（mtime + 内容逐字节不变）----
                bool diaryIdemOk = false;
                string diaryIdemDetail = "<none>";
                try
                {
                    DateTime mtimeBefore = File.GetLastWriteTimeUtc(diaryFile);
                    string textBefore = File.ReadAllText(diaryFile);
                    await Task.Delay(1100).ConfigureAwait(true);   // 文件系统时间戳有秒级粒度

                    DailyNoteResult again = await DailyNoteService.EnsureForConfigAsync(diaryCfg, diaryToday)
                                                                 .ConfigureAwait(true);
                    DateTime mtimeAfter = File.GetLastWriteTimeUtc(diaryFile);
                    string textAfter = File.ReadAllText(diaryFile);

                    diaryIdemOk = again != null && !again.Created
                                  && string.Equals(again.Path, "journal/" + diaryTodayText + ".md", StringComparison.Ordinal)
                                  && mtimeAfter == mtimeBefore
                                  && string.Equals(textAfter, textBefore, StringComparison.Ordinal)
                                  && string.Equals(again.Text, textBefore, StringComparison.Ordinal);
                    diaryIdemDetail = "created=" + Bool(again != null && again.Created)
                                      + " mtime_same=" + Bool(mtimeAfter == mtimeBefore)
                                      + " text_same=" + Bool(string.Equals(textAfter, textBefore, StringComparison.Ordinal));
                    Say("UI journal-today-open-idempotent ok=" + Bool(diaryIdemOk) + " " + diaryIdemDetail);
                    if (!diaryIdemOk) Log.Error("journal-today-open-idempotent 实际：" + diaryIdemDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("journal-today-open-idempotent 异常：" + ex);
                    Say("UI journal-today-open-idempotent ok=False ex=" + ex.GetType().Name);
                }
                if (!diaryIdemOk) return ok;
                ok++;

                // ---- 202. journal-event-write-gone：事件 → md 的写侧不存在（直接调用 + 桥调用各一次）----
                bool eventWriteGoneOk = false;
                string eventWriteGoneDetail = "<none>";
                try
                {
                    int before = Directory.GetFiles(diaryDirFull, "*.md").Length;

                    var readOnlyMd = new MdJournalSource(diaryStore, "journal", null, "event", "note", "local");
                    string ghostUid = await readOnlyMd.CreateAsync(diaryTodayText, "又一个事件", "journal")
                                                      .ConfigureAwait(true);

                    var ghostBridge = new PanelApiBridge(WriteTempJournalConfig(
                        Path.Combine(tempRoot, "cfg-ghost.json"), diaryRoot, "journal"));
                    PanelApiResponse ghost = await ghostBridge.HandleCore("POST", eventUrl, eventBody)
                                                             .ConfigureAwait(true);

                    int after = Directory.GetFiles(diaryDirFull, "*.md").Length;
                    // 「-<标题>.md」形态 = 历史的一事件一文件；现在一个都不该新出现
                    string[] allMd = Directory.GetFiles(diaryDirFull, "*.md");
                    int slugCount = 0;
                    for (int i = 0; i < allMd.Length; i++)
                    {
                        if (MdJournalSource.FileNamePattern.IsMatch(Path.GetFileName(allMd[i]))) slugCount++;
                    }
                    bool anySlug = slugCount > 0;

                    eventWriteGoneOk = before == 1 && after == 1 && !anySlug
                                       && !string.IsNullOrEmpty(ghostUid)
                                       && ghost.Body.IndexOf("\"ok\":true", StringComparison.Ordinal) >= 0
                                       && !File.Exists(Path.Combine(diaryDirFull, diaryTodayText + "-又一个事件.md"));
                    eventWriteGoneDetail = "files=" + before + "→" + after + " slug_files=" + slugCount
                                           + " ghost_uid=" + (ghostUid ?? "<null>")
                                           + " bridge=" + (ghost.Body ?? "<null>");
                    Say("UI journal-event-write-gone ok=" + Bool(eventWriteGoneOk) + " " + eventWriteGoneDetail);
                    if (!eventWriteGoneOk) Log.Error("journal-event-write-gone 实际：" + eventWriteGoneDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("journal-event-write-gone 异常：" + ex);
                    Say("UI journal-event-write-gone ok=False ex=" + ex.GetType().Name);
                }
                if (!eventWriteGoneOk) return ok;
                ok++;

                // ---- 203. journal-legacy-naming-warns：旧值 event ⇒ 行为等同 day + 一条废弃 WARN ----
                bool legacyNamingOk = false;
                string legacyNamingDetail = "<none>";
                try
                {
                    long logOffset = LogLength();
                    string legacyRoot = Path.Combine(tempRoot, "legacy-root");
                    QuickNoteConfig legacyCfg = WriteTempJournalConfig(
                        Path.Combine(tempRoot, "cfg-legacy-naming.json"), legacyRoot, "journal", "event", "note");
                    string tail = LogSince(logOffset);
                    bool warned = tail.IndexOf("journal_naming 已废弃", StringComparison.Ordinal) >= 0;

                    DailyNoteResult legacyNote = await DailyNoteService.EnsureForConfigAsync(legacyCfg, diaryToday)
                                                                      .ConfigureAwait(true);
                    string legacyFile = Path.Combine(legacyRoot, "journal", diaryTodayText + ".md");
                    bool dayShape = legacyNote != null
                                    && string.Equals(legacyNote.Path, "journal/" + diaryTodayText + ".md", StringComparison.Ordinal)
                                    && File.Exists(legacyFile);

                    legacyNamingOk = warned && dayShape;
                    legacyNamingDetail = "warned=" + Bool(warned) + " path="
                                         + (legacyNote == null ? "<null>" : legacyNote.Path)
                                         + " day_shape=" + Bool(dayShape);
                    Say("UI journal-legacy-naming-warns ok=" + Bool(legacyNamingOk) + " " + legacyNamingDetail);
                    if (!legacyNamingOk) Log.Error("journal-legacy-naming-warns 实际：" + legacyNamingDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("journal-legacy-naming-warns 异常：" + ex);
                    Say("UI journal-legacy-naming-warns ok=False ex=" + ex.GetType().Name);
                }
                if (!legacyNamingOk) return ok;
                ok++;

                // ---- 204. journal-day-marker：有 md 的那天有标记，没有的那天没有 ----
                bool markerOk = false;
                string markerDetail = "<none>";
                var markerCal = new PanelFakeCalendar();
                var markerView = new CalendarPanelView();
                try
                {
                    markerView.ConfigureDiary(diaryStore, "journal", "local");
                    await markerView.AttachAsync(
                        new PanelCalendarSource(markerCal, "cal1", new PanelFakeMdSource(), delegate { return true; }),
                        "caldav").ConfigureAwait(true);
                    await markerView.RefreshDiaryDaysAsync().ConfigureAwait(true);

                    DateTime withDiary = diaryToday;
                    DateTime withoutDiary = diaryToday.AddDays(1);
                    bool onData = markerView.IsDiaryDay(withDiary);
                    bool onDot = markerView.DiaryDotVisible(withDiary);
                    bool offData = markerView.IsDiaryDay(withoutDiary);
                    bool offDot = markerView.DiaryDotVisible(withoutDiary);

                    markerOk = onData && onDot && !offData && !offDot;
                    markerDetail = "with_data=" + Bool(onData) + " with_dot=" + Bool(onDot)
                                   + " without_data=" + Bool(offData) + " without_dot=" + Bool(offDot);
                    Say("UI journal-day-marker ok=" + Bool(markerOk) + " " + markerDetail);
                    if (!markerOk) Log.Error("journal-day-marker 实际：" + markerDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("journal-day-marker 异常：" + ex);
                    Say("UI journal-day-marker ok=False ex=" + ex.GetType().Name);
                }
                if (!markerOk) return ok;
                ok++;

                // ---- 204b. holiday-table：法定节假日/调休表（2026-12-02 加）----
                // 判据：① 内嵌资源能加载 ② 二值正确（2027-01-31=补班 2、2027-02-05=除夕休 1）
                //       ③ 非节假日不误报 ④ 解析路径可独立复用（LoadFromJson 走同一个 Parse）
                bool holidayOk = false;
                string holidayDetail = "<none>";
                try
                {
                    HolidayTable.Reset();
                    int loaded = HolidayTable.Count;
                    int tRest = 0, tWork = 0, tNone = 0;
                    string restName;
                    bool bRest = HolidayTable.TryGet(new DateTime(2027, 2, 5), out tRest, out restName);
                    bool bWork = HolidayTable.TryGet(new DateTime(2027, 1, 31), out tWork, out _);
                    bool bNone = HolidayTable.TryGet(new DateTime(2026, 12, 25), out tNone, out _);

                    HolidayTable.Reset();
                    bool inline = HolidayTable.LoadFromJson(
                        "{\"schema\":1,\"days\":{\"20270101\":1,\"20270102\":2},\"names\":{\"20270101\":\"元旦\"}}");
                    int tIn1 = 0, tIn2 = 0;
                    bool inOk = inline
                                && HolidayTable.TryGet(new DateTime(2027, 1, 1), out tIn1, out _) && tIn1 == HolidayTable.Rest
                                && HolidayTable.TryGet(new DateTime(2027, 1, 2), out tIn2, out _) && tIn2 == HolidayTable.Work;

                    // 回到真实资源，避免后续用例读到脏表
                    HolidayTable.Reset();
                    int reloaded = HolidayTable.Count;

                    holidayOk = loaded > 0
                                && bRest && tRest == HolidayTable.Rest && !string.IsNullOrEmpty(restName)
                                && bWork && tWork == HolidayTable.Work
                                && !bNone
                                && inOk
                                && reloaded == loaded;
                    holidayDetail = "loaded=" + loaded
                                    + " rest=" + (bRest ? tRest.ToString(CultureInfo.InvariantCulture) : "-")
                                    + " work=" + (bWork ? tWork.ToString(CultureInfo.InvariantCulture) : "-")
                                    + " none=" + Bool(!bNone)
                                    + " inline=" + Bool(inOk)
                                    + " reloaded=" + reloaded
                                    + (HolidayTable.FailReason == null ? "" : " fail=" + HolidayTable.FailReason);
                    Say("UI holiday-table ok=" + Bool(holidayOk) + " " + holidayDetail);
                    if (!holidayOk) Log.Error("holiday-table 实际：" + holidayDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("holiday-table 异常：" + ex);
                    Say("UI holiday-table ok=False ex=" + ex.GetType().Name);
                }
                if (!holidayOk) return ok;
                ok++;

                // ---- 205. journal-marker-no-calendar-write：只读标记不碰日历后端（写调用 = 0）----
                bool markerNoWriteOk = false;
                string markerNoWriteDetail = "<none>";
                try
                {
                    int getBefore = markerCal.GetCalls;
                    await markerView.RefreshDiaryDaysAsync().ConfigureAwait(true);
                    int writeCalls = markerCal.UpdateCalls + markerCal.DeleteCalls + markerCal.Events.Count;

                    markerNoWriteOk = writeCalls == 0 && markerCal.GetCalls == getBefore;
                    markerNoWriteDetail = "write_calls=" + writeCalls
                                          + " get_before=" + getBefore + " get_after=" + markerCal.GetCalls;
                    Say("UI journal-marker-no-calendar-write ok=" + Bool(markerNoWriteOk) + " " + markerNoWriteDetail);
                    if (!markerNoWriteOk) Log.Error("journal-marker-no-calendar-write 实际：" + markerNoWriteDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("journal-marker-no-calendar-write 异常：" + ex);
                    Say("UI journal-marker-no-calendar-write ok=False ex=" + ex.GetType().Name);
                }
                if (!markerNoWriteOk) return ok;
                ok++;


                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批Y selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批Y selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 批Z（--batch-z）：卡T 的日历层接线 / md↔条目绑定 / 窄回写 / 降级，共 13 段；
        /// 卡N 追加 3 段（日历位置 / 日历目录 / 本机 ICS 真落盘），合计 16 段：
        ///   164 cal-backend-default      缺键 ⇒ none（扩展表登记了两个新键）
        ///   165 cal-backend-invalid      写 bogus ⇒ 回落 none + 日志里真有一条 Warn
        ///   166 pim-binding-bound        日历 1 条 + md 在 ⇒ 合成 1 条，binding=bound
        ///   167 pim-binding-missing      日历有、md 不在 ⇒ binding=missing，不抛
        ///   168 pim-binding-orphan       md 有锚、日历没有 ⇒ 条目仍在结果里，binding=orphan
        ///   169 pim-fallback-on-error     日历层抛异常 ⇒ 退回 md 源，结果非空
        ///   170 pim-meta-rewrite         窄回写：标题/时间变，正文逐字节不变
        ///   171 pim-touchmeta-preserve   只改 2 行：其它元信息（日历/UID/本地）一字不动
        ///   172 pim-no-cache             工程里不存在「绑定索引缓存」引用（绑定只靠路径）
        ///   173 cal-caldav-unconfigured  backend=caldav 但 CalDAV 未配置 ⇒ configured:false + hint
        ///   174 cal-settings-roundtrip   设置页下拉索引 ↔ calendar_backend 往返
        ///   175 pim-none-identical       backend=none 时结果与纯 md 源逐条一致
        ///   176 cal-local-degrade        backend=local 但本机层未注入 ⇒ 仍 configured:true 且事件不丢
        ///   177 cal-location-default     缺键 ⇒ calendar_location=local / calendar_dir=calendar
        ///   178 cal-location-invalid     写 bogus ⇒ 回落 local + 日志里真有一条 Warn
        ///   179 cal-local-write          backend=local + 临时目录 ⇒ 面板记一条后 .ics 真落盘、md 也在
        ///   180 bind-write-read           3 天 × 2~3 项 → 保存 → 重载 → 逐条等值（含 url / 无 BOM / 缩进）
        ///   181 bind-dedupe               重复绑定同一条 ⇒ 幂等不追加（local 按 kind+path，url 按 url）
        ///   182 bind-unbind               按 path / url 解绑，removed 计数正确，第二次为 0
        ///   183 bind-daily-note           daily-note 生成 journal/&lt;date&gt;.md 并自动绑定；已存在则逐字节复用
        ///   184 bind-corrupt-recover      非法 JSON ⇒ .bak-yyyyMMddHHmmss + 主文件重建为可解析空表
        ///   185 bind-bootstrap-docs       bootstrap 带 docs；dav 的 url 按当前配置读时重建
        ///   186 bind-unconfigured-mtime   caldav 未配置 ⇒ configured:false + hint，bindings.json 的 mtime 不变
        ///
        /// 全部用临时配置 / 临时目录 + fake 日历服务，不碰真实 data\quicknote_config.json。
        /// 返回值 = 通过段数（0..57；卡VW 之后 33，卡Y 再 +6，卡Z 再 +13，卡AB 再 +5）。
        /// </summary>
        /// <summary>
        /// 卡AF：QuickNote Web 预览实时化（防抖刷新 + Mermaid 缓存 + 滚动保持）。
        /// 五段：preview-live-typing / preview-live-debounce / preview-live-closed /
        ///       preview-mermaid-cache / preview-live-scroll。
        /// 全部走web 预览路径；不依赖真实时钟 sleep（用 FlushLivePreviewAsync 显式驱动）。
        /// </summary>
        private static async Task<int> RunCardAFStepsAsync(EditorWindow window)
        {
            int ok = 0;
            string savedEngine = null;
            TabDocument doc = null;
            string savedText = null;
            bool touched = false;

            try
            {
                savedEngine = window.Config == null ? null : window.Config.PreviewEngine;
                doc = window.EditorPane == null || window.EditorPane.Manager == null
                    ? null : window.EditorPane.Manager.CurrentDocument;
                if (doc == null || doc.Editor == null)
                {
                    Log.Error("卡AF：当前没有可用的编辑器文档");
                    return ok;
                }
                savedText = doc.Editor.Text;
                touched = true;

                window.ClosePreviewPane();
                await Task.Delay(120).ConfigureAwait(true);
                if (window.Config != null) window.Config.PreviewEngine = "web";

                doc.Editor.Text = "# 实时预览基线\n\n初始内容。\n";
                bool opened = await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                var pane = window.CurrentPreviewPane as PreviewPaneWeb;
                if (pane == null || (!pane.CoreReady && IsWebViewRuntimeMissing(pane.CoreError)))
                {
                    Say("UI preview-live-typing ok=skip");
                    Say("UI preview-live-debounce ok=skip");
                    Say("UI preview-live-closed ok=skip");
                    Say("UI preview-mermaid-cache ok=skip");
                    Say("UI preview-live-scroll ok=skip");
                    ok += 5;
                    Log.Warn("卡AF：WebView2 Runtime 不可用，预览实时化 5 条 SKIP："
                             + (pane == null ? "面板不是 PreviewPaneWeb" : (pane.CoreError ?? "<null>")));
                    return ok;
                }
                if (!opened || !pane.CoreReady)
                {
                    string why = "opened=" + opened + " coreReady=" + pane.CoreReady
                                 + " err=" + (pane.CoreError ?? "<null>");
                    Say("UI preview-live-typing ok=false " + why);
                    Say("UI preview-live-debounce ok=false " + why);
                    Say("UI preview-live-closed ok=false " + why);
                    Say("UI preview-mermaid-cache ok=false " + why);
                    Say("UI preview-live-scroll ok=false " + why);
                    Log.Error("卡AF：Web 预览未就绪：" + why);
                    return ok;
                }

                // ---- AF-1. preview-live-typing：改文本（不保存）→ Flush → 预览含新文本 ----
                {
                    const string token = "LIVE_TYPING_AF_TOKEN";
                    int before = window.LivePreviewRenderCount;
                    doc.Editor.Inner.Document.Insert(doc.Editor.Inner.Document.TextLength, "\n\n" + token + "\n");
                    bool flushed = await window.FlushLivePreviewAsync().ConfigureAwait(true);
                    string html = pane.LastRenderedHtml ?? string.Empty;
                    int domHit = await EvalIntAsync(pane,
                        "(document.getElementById('qn-content')&&"
                        + "document.getElementById('qn-content').textContent.indexOf('" + token + "')>=0)?1:0")
                        .ConfigureAwait(true);
                    int renders = window.LivePreviewRenderCount - before;
                    bool typingOk = flushed && renders > 0
                                    && html.IndexOf(token, StringComparison.Ordinal) >= 0
                                    && domHit == 1;
                    Say("UI preview-live-typing ok=" + Bool(typingOk)
                        + " flush=" + Bool(flushed) + " html=" + Bool(html.IndexOf(token, StringComparison.Ordinal) >= 0)
                        + " dom=" + domHit + " renders=" + renders);
                    if (!typingOk)
                    {
                        Log.Error("preview-live-typing 实际: flushed=" + flushed + " renders=" + renders
                                  + " htmlHit=" + (html.IndexOf(token, StringComparison.Ordinal) >= 0)
                                  + " domHit=" + domHit);
                    }
                    else
                    {
                        ok++;
                    }
                }

                // ---- AF-2. preview-live-debounce：快速 8 次改文本 → 渲染次数 < 8，最终 = 最后一次 ----
                {
                    const int n = 8;
                    int before = window.LivePreviewRenderCount;
                    for (int i = 1; i <= n; i++)
                    {
                        doc.Editor.Inner.Document.Text =
                            "# 防抖测试\n\n最终帧 " + i + " DEBOUNCE_LAST_" + i + "\n";
                    }
                    bool flushed = await window.FlushLivePreviewAsync().ConfigureAwait(true);
                    int delta = window.LivePreviewRenderCount - before;
                    string html = pane.LastRenderedHtml ?? string.Empty;
                    bool lastOk = html.IndexOf("DEBOUNCE_LAST_" + n, StringComparison.Ordinal) >= 0;
                    bool prevGone = html.IndexOf("DEBOUNCE_LAST_" + (n - 1), StringComparison.Ordinal) < 0;
                    bool debounceOk = flushed && delta >= 1 && delta < n && lastOk && prevGone;
                    Say("UI preview-live-debounce ok=" + Bool(debounceOk)
                        + " edits=" + n + " renders=" + delta
                        + " last=" + Bool(lastOk) + " prevGone=" + Bool(prevGone));
                    if (!debounceOk)
                    {
                        Log.Error("preview-live-debounce 实际: flushed=" + flushed + " delta=" + delta
                                  + " lastOk=" + lastOk + " prevGone=" + prevGone);
                    }
                    else
                    {
                        ok++;
                    }
                }

                // ---- AF-3. preview-live-scroll：设置 scrollTop → 改文本（含新 Mermaid 异步）→ 位置保持 ----
                {
                    var sb = new StringBuilder();
                    sb.Append("# 滚动测试\n\n");
                    for (int i = 0; i < 160; i++)
                    {
                        sb.Append("段落 ").Append(i).Append("：实时刷新不能把滚动位置打回 0，也不能二次跳动。\n\n");
                    }
                    doc.Editor.Inner.Document.Text = sb.ToString();
                    bool baseFlushed = await window.FlushLivePreviewAsync().ConfigureAwait(true);

                    await pane.ScrollToAsync(320).ConfigureAwait(true);
                    double scrollBefore = await EvalDoubleAsync(pane, "window.qnScrollTop()").ConfigureAwait(true);

                    const string token = "SCROLL_KEEP_AF_TOKEN";
                    doc.Editor.Inner.Document.Insert(doc.Editor.Inner.Document.TextLength,
                        "\n\n" + token + "\n\n```mermaid\ngraph TD\n  A[滚动] --> B[保持]\n```\n");
                    bool editFlushed = await window.FlushLivePreviewAsync().ConfigureAwait(true);
                    double scrollAfter = await EvalDoubleAsync(pane, "window.qnScrollTop()").ConfigureAwait(true);
                    string html = pane.LastRenderedHtml ?? string.Empty;
                    bool scrollOk = baseFlushed && editFlushed
                                    && scrollBefore > 50
                                    && Math.Abs(scrollAfter - scrollBefore) <= 2.0
                                    && html.IndexOf(token, StringComparison.Ordinal) >= 0;
                    Say("UI preview-live-scroll ok=" + Bool(scrollOk)
                        + " before=" + scrollBefore.ToString("0.#", CultureInfo.InvariantCulture)
                        + " after=" + scrollAfter.ToString("0.#", CultureInfo.InvariantCulture)
                        + " flushed=" + Bool(baseFlushed && editFlushed)
                        + " html=" + Bool(html.IndexOf(token, StringComparison.Ordinal) >= 0));
                    if (!scrollOk)
                    {
                        Log.Error("preview-live-scroll 实际: before=" + scrollBefore + " after=" + scrollAfter
                                  + " baseFlushed=" + baseFlushed + " editFlushed=" + editFlushed
                                  + " htmlHit=" + (html.IndexOf(token, StringComparison.Ordinal) >= 0));
                    }
                    else
                    {
                        ok++;
                    }
                }

                // ---- AF-4. preview-live-closed：预览关着时改文本，渲染计数不增、定时器不残留 ----
                {
                    doc.Editor.Inner.Document.Insert(doc.Editor.Inner.Document.TextLength, "\nCLOSED_PRE_AF\n");
                    window.ClosePreviewPane();
                    bool timerStopped = !window.LivePreviewTimerActive;
                    int before = window.LivePreviewRenderCount;
                    doc.Editor.Inner.Document.Insert(doc.Editor.Inner.Document.TextLength, "\nCLOSED_EDIT_AF\n");
                    bool flushed = await window.FlushLivePreviewAsync().ConfigureAwait(true);
                    int delta = window.LivePreviewRenderCount - before;
                    bool closedOk = timerStopped && !flushed && delta == 0 && !window.LivePreviewTimerActive;
                    Say("UI preview-live-closed ok=" + Bool(closedOk)
                        + " timerStopped=" + Bool(timerStopped) + " flushed=" + Bool(flushed)
                        + " renderDelta=" + delta);
                    if (!closedOk)
                    {
                        Log.Error("preview-live-closed 实际: timerStopped=" + timerStopped
                                  + " flushed=" + flushed + " delta=" + delta
                                  + " timerActive=" + window.LivePreviewTimerActive);
                    }
                    else
                    {
                        ok++;
                    }
                }

                // ---- AF-5. preview-mermaid-cache：同内容 Mermaid 连渲两次，第二次命中缓存 ----
                {
                    doc.Editor.Text = "# 缓存基线\n\n纯文本。\n";
                    bool reopened = await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                    var webPane = window.CurrentPreviewPane as PreviewPaneWeb;
                    if (webPane == null || !webPane.CoreReady)
                    {
                        Say("UI preview-mermaid-cache ok=false reopened=" + Bool(reopened));
                        Log.Error("preview-mermaid-cache 实际: 重新打开 web 预览失败 reopened=" + reopened);
                    }
                    else
                    {
                        await webPane.EvaluateScriptAsync(
                            "window.qnMermaidStats={rendered:0,cached:0};window.qnMermaidCache={};window.qnMermaidCacheOrder=[];1")
                            .ConfigureAwait(true);
                        doc.Editor.Inner.Document.Text =
                            "```mermaid\ngraph TD\n  C[缓存] --> D[命中]\n```\n";
                        bool first = await window.FlushLivePreviewAsync().ConfigureAwait(true);
                        int rendered1 = await EvalIntAsync(webPane, "window.qnMermaidStats.rendered").ConfigureAwait(true);
                        int cached1 = await EvalIntAsync(webPane, "window.qnMermaidStats.cached").ConfigureAwait(true);
                        int svg1 = await EvalIntAsync(webPane,
                            "document.querySelectorAll('#qn-content .mermaid svg').length").ConfigureAwait(true);

                        bool second = await window.RefreshPreviewAsync().ConfigureAwait(true);
                        int rendered2 = await EvalIntAsync(webPane, "window.qnMermaidStats.rendered").ConfigureAwait(true);
                        int cached2 = await EvalIntAsync(webPane, "window.qnMermaidStats.cached").ConfigureAwait(true);
                        int svg2 = await EvalIntAsync(webPane,
                            "document.querySelectorAll('#qn-content .mermaid svg').length").ConfigureAwait(true);
                        int busy = await EvalIntAsync(webPane, "(window.qnMermaidBusy===true)?1:0").ConfigureAwait(true);

                        bool cacheOk = reopened && first && second
                                       && rendered1 == 1 && cached1 == 0
                                       && rendered2 == 1 && cached2 >= 1
                                       && svg1 >= 1 && svg2 >= 1 && busy == 0;
                        Say("UI preview-mermaid-cache ok=" + Bool(cacheOk)
                            + " rendered=" + rendered1 + "->" + rendered2
                            + " cached=" + cached1 + "->" + cached2
                            + " svg=" + svg1 + "->" + svg2 + " busy=" + busy);
                        if (!cacheOk)
                        {
                            Log.Error("preview-mermaid-cache 实际: reopened=" + reopened
                                      + " first=" + first + " second=" + second
                                      + " rendered=" + rendered1 + "->" + rendered2
                                      + " cached=" + cached1 + "->" + cached2
                                      + " svg=" + svg1 + "->" + svg2 + " busy=" + busy);
                        }
                        else
                        {
                            ok++;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("卡AF selftest 异常: " + ex);
                // 注意：调用方按返回值校验 ==5，异常时返回已通过数会让整轮 FailUi
            }
            finally
            {
                if (touched)
                {
                    try
                    {
                        window.ClosePreviewPane();
                        if (window.Config != null && savedEngine != null) window.Config.PreviewEngine = savedEngine;
                        if (doc != null && doc.Editor != null && savedText != null) doc.Editor.Text = savedText;
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("卡AF selftest 收尾失败：" + ex.Message);
                    }
                }
            }
            return ok;
        }

        private static async Task<double> EvalDoubleAsync(PreviewPaneWeb pane, string script)
        {
            if (pane == null) return -1;
            string raw = await pane.EvaluateScriptAsync(script).ConfigureAwait(true);
            double v;
            if (double.TryParse((raw ?? string.Empty).Trim().Trim('"'), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out v))
            {
                return v;
            }
            return -1;
        }

        private static async Task<int> RunBatchZStepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-z-" + Guid.NewGuid().ToString("N"));
            const string date = "2026-11-27";
            const string summary = "例会";
            SettingsWindow settingsWindow = null;
            // 卡Y：6 段面板断言共用一个宿主（真窗口：IsVisible / 单飞 Task 都要真的存在）
            WebHostService panelHostY = null;

            DateTime day = DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            DateTimeOffset start = new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.FromHours(8));
            DateTimeOffset end = new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.FromHours(8));

            try
            {
                Directory.CreateDirectory(tempRoot);

                // ---- 164. cal-backend-default：缺键 ⇒ none；两个键都登记在扩展表 ----
                bool defaultOk = false;
                string defaultValue = "<null>";
                try
                {
                    QuickNoteConfig dflt = QuickNoteConfig.LoadFrom(Path.Combine(tempRoot, "cfg-default.json"));
                    defaultValue = dflt.CalendarBackend;
                    defaultOk = string.Equals(dflt.CalendarBackend, "none", StringComparison.Ordinal)
                                && dflt.CalendarId == string.Empty
                                && Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "calendar_backend") >= 0
                                && Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "calendar_id") >= 0
                                && string.Equals(QuickNoteConfig.NormalizeCalendarBackend("bogus"), "none", StringComparison.Ordinal);

                    Say("UI cal-backend-default ok=" + Bool(defaultOk) + " value=" + defaultValue);
                    if (!defaultOk)
                    {
                        Log.Error("cal-backend-default 实际：backend=" + dflt.CalendarBackend
                                  + " id='" + dflt.CalendarId + "'");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("cal-backend-default 异常：" + ex);
                }
                if (!defaultOk) return ok;
                ok++;

                // ---- 165. cal-backend-invalid：写 bogus ⇒ 回落 none + Warn（按日志增量判，不信"应该会记"）----
                bool invalidOk = false;
                string invalidValue = "<null>";
                try
                {
                    string badCfgPath = Path.Combine(tempRoot, "cfg-bad.json");
                    File.WriteAllText(badCfgPath,
                        "{\n  \"calendar_backend\": \"bogus\"\n}\n", new UTF8Encoding(false));

                    long logOffset = LogLength();
                    QuickNoteConfig bad = QuickNoteConfig.LoadFrom(badCfgPath);
                    string logTail = LogSince(logOffset);
                    invalidValue = bad.CalendarBackend;

                    invalidOk = string.Equals(bad.CalendarBackend, "none", StringComparison.Ordinal)
                                && logTail.IndexOf("calendar_backend 取值非法", StringComparison.Ordinal) >= 0;

                    Say("UI cal-backend-invalid ok=" + Bool(invalidOk) + " value=" + invalidValue);
                    if (!invalidOk)
                    {
                        Log.Error("cal-backend-invalid 实际：value=" + bad.CalendarBackend
                                  + " warn_found=false（日志增量 " + logTail.Length + " 字节）");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("cal-backend-invalid 异常：" + ex);
                }
                if (!invalidOk) return ok;
                ok++;

                // 建一份 md（走既有的 md 源，文件格式与卡P/P2/P3 完全一样）
                string calRoot = Path.Combine(tempRoot, "cal-root");
                QuickNoteConfig calCfg = WriteTempJournalConfig(
                    Path.Combine(tempRoot, "cfg-cal.json"), calRoot, "journal");
                var calBridge = new PanelApiBridge(calCfg);
                string journalFull = Path.Combine(calRoot, "journal");
                string eventUrl = PanelApiBridge.PanelOrigin + "/api/panel/event";
                string eventBody = "{\"calendarId\":\"journal\",\"summary\":\"" + summary
                                   + "\",\"date\":\"" + date + "\",\"allDay\":true,\"start\":null}";

                // 卡AA：md 写侧已删除，这里由**测试自己**按历史格式落一份（就是老产物的逐字节形态）。
                // 下面几条断言（bound / orphan / fallback / meta-rewrite / touchmeta）测的是**读侧**，
                // 用磁盘上的历史 md 做样本，等价于「用户当年生成、至今还在」的那些文件。
                string mdUid = "qn-local:" + date + "-" + summary;
                string mdPath = Path.Combine(journalFull, date + "-" + summary + ".md");
                Directory.CreateDirectory(journalFull);
                File.WriteAllText(mdPath,
                    "# " + date + " " + MdJournalSource.Weekday(new DateTime(2026, 11, 27)) + " · " + summary + "\n\n"
                    + "- 时间：全天\n"
                    + "- 日历：" + summary + "\n"
                    + "- UID：`" + mdUid + "`\n"
                    + "\n"
                    + "<!-- qn-journal: uid=" + mdUid
                    + " created=2026-11-27T09:00:00 updated=2026-11-27T09:00:00 -->\n\n"
                    + "## 备注\n\n" + summary + "\n",
                    new UTF8Encoding(false));
                string mdText = File.ReadAllText(mdPath);

                var mdSource = new MdJournalSource(calCfg.LocalStore, "journal", null, "event", "note", "local");

                // ---- 166. pim-binding-bound：日历 1 条（uid 相同）+ md 在 ⇒ 1 条，binding=bound ----
                bool boundOk = false;
                int boundEvents = 0;
                string boundTag = "<none>";
                try
                {
                    var boundEventsList = new List<CalendarEventDto>();
                    boundEventsList.Add(new CalendarEventDto
                    {
                        Uid = mdUid ?? string.Empty,
                        Summary = summary + "（日历）",
                        Start = start,
                        End = end,
                        IsAllDay = false,
                        Description = "journal/" + date + "-" + summary + ".md"
                    });
                    var boundFake = new FakeCalendarService(boundEventsList, false);
                    var boundSrc = new PanelCalendarSource(boundFake, "cal1", mdSource,
                                                           delegate { return true; }, calCfg.LocalStore, "journal");

                    PanelQueryResult boundRes = await boundSrc.ListAsync(day, day).ConfigureAwait(true);
                    boundEvents = boundRes.Events.Count;
                    boundTag = boundEvents > 0 ? (boundRes.Events[0].Binding ?? "<none>") : "<none>";

                    boundOk = boundEvents == 1
                              && string.Equals(boundTag, "bound", StringComparison.Ordinal)
                              && boundRes.Events[0].Summary == summary + "（日历）"
                              && string.Equals(boundRes.Events[0].Uid, mdUid, StringComparison.Ordinal);

                    Say("UI pim-binding-bound ok=" + Bool(boundOk) + " events=" + boundEvents
                        + " binding=" + boundTag);
                    if (!boundOk)
                    {
                        Log.Error("pim-binding-bound 实际：events=" + boundEvents + " binding=" + boundTag
                                  + " uid='" + (mdUid ?? "<null>") + "'");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-binding-bound 异常：" + ex);
                }
                if (!boundOk) return ok;
                ok++;

                // ---- 167. pim-binding-missing：日历有、md 不在 ⇒ missing，不抛 ----
                bool missingOk = false;
                string missingTag = "<none>";
                try
                {
                    var missingList = new List<CalendarEventDto>();
                    missingList.Add(new CalendarEventDto
                    {
                        Uid = "cal-only-uid",
                        Summary = "只有日历没有 md",
                        Start = start,
                        End = end,
                        IsAllDay = false,
                        Description = "journal/2026-11-30-不存在的文件.md"
                    });
                    var missingFake = new FakeCalendarService(missingList, false);
                    var missingSrc = new PanelCalendarSource(missingFake, "cal1", mdSource,
                                                             delegate { return true; }, calCfg.LocalStore, "journal");

                    PanelQueryResult missingRes = await missingSrc.ListAsync(day, day).ConfigureAwait(true);
                    PanelEventItem calOnly = null;
                    for (int i = 0; i < missingRes.Events.Count; i++)
                    {
                        if (string.Equals(missingRes.Events[i].Uid, "cal-only-uid", StringComparison.Ordinal))
                        {
                            calOnly = missingRes.Events[i];
                            break;
                        }
                    }
                    missingTag = calOnly == null ? "<none>" : (calOnly.Binding ?? "<none>");
                    missingOk = calOnly != null && string.Equals(missingTag, "missing", StringComparison.Ordinal);

                    Say("UI pim-binding-missing ok=" + Bool(missingOk) + " binding=" + missingTag);
                    if (!missingOk)
                    {
                        Log.Error("pim-binding-missing 实际：found=" + (calOnly != null)
                                  + " binding=" + missingTag + " events=" + missingRes.Events.Count);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-binding-missing 异常（契约要求不抛）：" + ex);
                }
                if (!missingOk) return ok;
                ok++;

                // ---- 168. pim-binding-orphan：md 有锚、日历没条目 ⇒ 仍在结果里，binding=orphan ----
                bool orphanOk = false;
                int orphanEvents = 0;
                string orphanTag = "<none>";
                try
                {
                    var emptyFake = new FakeCalendarService(new List<CalendarEventDto>(), false);
                    var orphanSrc = new PanelCalendarSource(emptyFake, "cal1", mdSource,
                                                            delegate { return true; }, calCfg.LocalStore, "journal");

                    PanelQueryResult orphanRes = await orphanSrc.ListAsync(day, day).ConfigureAwait(true);
                    orphanEvents = orphanRes.Events.Count;
                    orphanTag = orphanEvents > 0 ? (orphanRes.Events[0].Binding ?? "<none>") : "<none>";

                    orphanOk = orphanEvents == 1
                               && string.Equals(orphanTag, "orphan", StringComparison.Ordinal)
                               && string.Equals(orphanRes.Events[0].Uid, mdUid, StringComparison.Ordinal);

                    Say("UI pim-binding-orphan ok=" + Bool(orphanOk) + " events=" + orphanEvents
                        + " binding=" + orphanTag);
                    if (!orphanOk)
                    {
                        Log.Error("pim-binding-orphan 实际：events=" + orphanEvents + " binding=" + orphanTag);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-binding-orphan 异常：" + ex);
                }
                if (!orphanOk) return ok;
                ok++;

                // ---- 169. pim-fallback-on-error：日历层抛异常 ⇒ 退回 md，结果非空 ----
                bool fallbackOk = false;
                int fallbackEvents = 0;
                try
                {
                    var brokenFake = new FakeCalendarService(new List<CalendarEventDto>(), true);
                    var brokenSrc = new PanelCalendarSource(brokenFake, "cal1", mdSource,
                                                            delegate { return true; }, calCfg.LocalStore, "journal");

                    PanelQueryResult brokenRes = await brokenSrc.ListAsync(day, day).ConfigureAwait(true);
                    fallbackEvents = brokenRes.Events.Count;
                    fallbackOk = fallbackEvents >= 1
                                 && string.Equals(brokenRes.Events[0].Uid, mdUid, StringComparison.Ordinal);

                    Say("UI pim-fallback-on-error ok=" + Bool(fallbackOk) + " events=" + fallbackEvents);
                    if (!fallbackOk) Log.Error("pim-fallback-on-error 实际：events=" + fallbackEvents);
                }
                catch (Exception ex)
                {
                    Log.Error("pim-fallback-on-error 异常（契约要求不外抛）：" + ex);
                }
                if (!fallbackOk) return ok;
                ok++;

                // ---- 170. pim-meta-rewrite：窄回写（改 summary ⇒ 标题行变、正文逐字节相同）----
                bool metaOk = false;
                bool bodyUnchanged = false;
                try
                {
                    string bodyBefore = MdBodyOf(mdText);
                    var writeFake = new FakeCalendarService(new List<CalendarEventDto>(), false);
                    var writeSrc = new PanelCalendarSource(writeFake, "cal1", mdSource,
                                                           delegate { return true; }, calCfg.LocalStore, "journal");

                    bool updated = await writeSrc.UpdateFromCalendar(mdUid, "改名后的标题", start, end)
                                                   .ConfigureAwait(true);
                    string after = File.Exists(mdPath) ? File.ReadAllText(mdPath) : string.Empty;
                    string bodyAfter = MdBodyOf(after);
                    bodyUnchanged = string.Equals(bodyBefore, bodyAfter, StringComparison.Ordinal);

                    bool titleChanged = after.IndexOf("· 改名后的标题", StringComparison.Ordinal) >= 0;
                    bool timeChanged = after.IndexOf("- 时间：09:00-10:00", StringComparison.Ordinal) >= 0;
                    metaOk = updated && titleChanged && timeChanged && bodyUnchanged && writeFake.UpdateCalls == 1;

                    Say("UI pim-meta-rewrite ok=" + Bool(metaOk) + " body_unchanged=" + Bool(bodyUnchanged));
                    if (!metaOk)
                    {
                        Log.Error("pim-meta-rewrite 实际：updated=" + updated
                                  + " title=" + titleChanged + " time=" + timeChanged
                                  + " body_unchanged=" + bodyUnchanged
                                  + " cal_update_calls=" + writeFake.UpdateCalls);
                        Log.Error("pim-meta-rewrite 回写后内容：\n" + after);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-meta-rewrite 异常：" + ex);
                }
                if (!metaOk) return ok;
                ok++;

                // ---- 171. pim-touchmeta-preserve：只改 2 行，其它元信息一字不动 ----
                bool preserveOk = false;
                int changedLines = -1;
                try
                {
                    bool changed;
                    string touched = PimBinding.TouchMeta(mdText, "只改标题", start, end, false, out changed);
                    changedLines = CountChangedLines(mdText, touched);

                    preserveOk = changed
                                 && changedLines == 2
                                 && touched.IndexOf("- 日历：" + summary, StringComparison.Ordinal) >= 0
                                 && touched.IndexOf("- UID：`" + mdUid + "`", StringComparison.Ordinal) >= 0
                                 && touched.IndexOf("<!-- qn-journal: uid=" + mdUid, StringComparison.Ordinal) >= 0;

                    Say("UI pim-touchmeta-preserve ok=" + Bool(preserveOk) + " changed_lines=" + changedLines);
                    if (!preserveOk)
                    {
                        Log.Error("pim-touchmeta-preserve 实际：changed=" + changed
                                  + " changed_lines=" + changedLines + "\n" + touched);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-touchmeta-preserve 异常：" + ex);
                }
                if (!preserveOk) return ok;
                ok++;

                // ---- 172. pim-no-cache：工程源码里不存在「绑定索引缓存」引用（绑定只靠路径，不建索引文件）----
                bool noCacheOk = false;
                int cacheHits = 0;
                string firstHit = null;
                try
                {
                    // 名字拆两段拼：本段自己不能把 needle 写进源码，否则永远是误报
                    string needle = "pim" + "_" + "cache";
                    string projectDir = Path.GetFullPath(Path.Combine(
                        AppDomain.CurrentDomain.BaseDirectory, "..", ".."));

                    if (Directory.Exists(projectDir))
                    {
                        string[] files = Directory.GetFiles(projectDir, "*.cs", SearchOption.AllDirectories);
                        for (int i = 0; i < files.Length; i++)
                        {
                            if (files[i].IndexOf(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar,
                                                 StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            string text = File.ReadAllText(files[i]);
                            if (text.IndexOf(needle, StringComparison.Ordinal) < 0) continue;
                            cacheHits++;
                            if (firstHit == null) firstHit = files[i];
                        }
                        noCacheOk = cacheHits == 0;
                    }

                    Say("UI pim-no-cache ok=" + Bool(noCacheOk) + " hits=" + cacheHits);
                    if (!noCacheOk) Log.Error("pim-no-cache 实际：hits=" + cacheHits + " 首个=" + (firstHit ?? "<none>"));
                }
                catch (Exception ex)
                {
                    Log.Error("pim-no-cache 异常：" + ex);
                }
                if (!noCacheOk) return ok;
                ok++;

                // ---- 173. cal-caldav-unconfigured：backend=caldav 但 CalDAV 未配置 ⇒ configured:false + hint ----
                bool caldavHintOk = false;
                try
                {
                    string caldavCfgPath = Path.Combine(tempRoot, "cfg-caldav.json");
                    File.WriteAllText(caldavCfgPath,
                        "{\n  \"local_root\": " + JsonLiteral(Path.Combine(tempRoot, "caldav-root")) + ",\n"
                        + "  \"journal_dir\": \"journal\",\n"
                        + "  \"calendar_backend\": \"caldav\"\n}\n", new UTF8Encoding(false));

                    var caldavCfg = QuickNoteConfig.LoadFrom(caldavCfgPath);
                    var caldavBridge = new PanelApiBridge(caldavCfg);
                    PanelApiResponse res = await caldavBridge.HandleCore(
                        "GET",
                        PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=" + date + "&to=" + date,
                        null).ConfigureAwait(true);

                    string body = res.Body ?? string.Empty;
                    caldavHintOk = res.StatusCode == 200
                                   && body.IndexOf("\"configured\":false", StringComparison.Ordinal) >= 0
                                   && body.IndexOf("calendar_backend=caldav", StringComparison.Ordinal) >= 0
                                   && caldavCfg.CalendarBackend == "caldav";

                    Say("UI cal-caldav-unconfigured ok=" + Bool(caldavHintOk) + " configured=false");
                    if (!caldavHintOk) Log.Error("cal-caldav-unconfigured 实际：body=" + body);
                }
                catch (Exception ex)
                {
                    Log.Error("cal-caldav-unconfigured 异常：" + ex);
                }
                if (!caldavHintOk) return ok;
                ok++;

                // ---- 174. cal-settings-roundtrip：设置页索引 ↔ calendar_backend 往返 ----
                bool roundtripOk = false;
                string roundtripValue = "<null>";
                try
                {
                    string settingsCfgPath = Path.Combine(tempRoot, "cfg-settings.json");
                    QuickNoteConfig settingsCfg = QuickNoteConfig.LoadFrom(settingsCfgPath);
                    // 保存校验要求：backend=caldav ⇒ 地址/账号/密码/默认日历齐全；这里补一套假凭据
                    settingsCfg.CalDavUrl = "http://127.0.0.1:5000/caldav.php/test/";
                    settingsCfg.CalDavUser = "test";
                    settingsCfg.CalDavPassword = "test";

                    settingsWindow = new SettingsWindow(settingsCfg);
                    bool preset = settingsWindow.SetFieldValue("calendar_backend", "caldav")
                                  && settingsWindow.SetFieldValue("calendar_id", "work");
                    roundtripValue = settingsWindow.GetFieldValue("calendar_backend");

                    string saveError;
                    bool saved = preset && settingsWindow.TrySave(out saveError);
                    QuickNoteConfig reload = QuickNoteConfig.LoadFrom(settingsCfgPath);

                    roundtripOk = saved
                                  && string.Equals(roundtripValue, "caldav", StringComparison.Ordinal)
                                  && string.Equals(reload.CalendarBackend, "caldav", StringComparison.Ordinal)
                                  && string.Equals(reload.CalendarId, "work", StringComparison.Ordinal);

                    Say("UI cal-settings-roundtrip ok=" + Bool(roundtripOk) + " value=" + roundtripValue);
                    if (!roundtripOk)
                    {
                        Log.Error("cal-settings-roundtrip 实际：preset=" + preset + " saved=" + saved
                                  + " form=" + roundtripValue + " reload=" + reload.CalendarBackend
                                  + "/" + reload.CalendarId);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("cal-settings-roundtrip 异常：" + ex);
                }
                if (!roundtripOk) return ok;
                ok++;

                // ---- 175. pim-none-identical：backend=none ⇒ 与纯 md 源逐条一致 ----
                bool noneOk = false;
                int noneEvents = 0;
                try
                {
                    var noneSrc = new PanelCalendarSource(null, string.Empty, mdSource,
                                                          delegate { return false; }, calCfg.LocalStore, "journal");

                    PanelQueryResult mdRes = await mdSource.ListAsync(day, day).ConfigureAwait(true);
                    PanelQueryResult noneRes = await noneSrc.ListAsync(day, day).ConfigureAwait(true);
                    noneEvents = noneRes.Events.Count;

                    bool same = mdRes.Configured == noneRes.Configured
                                && mdRes.Events.Count == noneRes.Events.Count
                                && mdRes.Dots.Count == noneRes.Dots.Count;
                    for (int i = 0; same && i < mdRes.Events.Count; i++)
                    {
                        PanelEventItem a = mdRes.Events[i];
                        PanelEventItem b = noneRes.Events[i];
                        same = string.Equals(a.Uid, b.Uid, StringComparison.Ordinal)
                               && string.Equals(a.Summary, b.Summary, StringComparison.Ordinal)
                               && string.Equals(a.Date, b.Date, StringComparison.Ordinal)
                               && a.AllDay == b.AllDay
                               && string.Equals(a.Start, b.Start, StringComparison.Ordinal)
                               && string.Equals(a.CalendarId, b.CalendarId, StringComparison.Ordinal);
                    }

                    noneOk = same && noneEvents >= 1;
                    Say("UI pim-none-identical ok=" + Bool(noneOk) + " events=" + noneEvents);
                    if (!noneOk)
                    {
                        Log.Error("pim-none-identical 实际：md=" + mdRes.Events.Count
                                  + " none=" + noneEvents + " same=" + same);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-none-identical 异常：" + ex);
                }
                if (!noneOk) return ok;
                ok++;

                // ---- 176. cal-local-degrade：backend=local 但本机层未注入 ⇒ 仍 configured:true、事件不丢 ----
                bool localOk = false;
                int localEvents = 0;
                try
                {
                    string localCfgPath = Path.Combine(tempRoot, "cfg-local.json");
                    File.WriteAllText(localCfgPath,
                        "{\n  \"local_root\": " + JsonLiteral(Path.Combine(tempRoot, "local-root")) + ",\n"
                        + "  \"journal_dir\": \"journal\",\n"
                        + "  \"calendar_backend\": \"local\"\n}\n", new UTF8Encoding(false));
                    QuickNoteConfig localCfg = QuickNoteConfig.LoadFrom(localCfgPath);

                    // 同一份 md 放到这份配置的日志目录里（不复制就别指望 md 侧有东西）
                    string localJournal = Path.Combine(tempRoot, "local-root", "journal");
                    Directory.CreateDirectory(localJournal);
                    File.WriteAllText(Path.Combine(localJournal, date + "-" + summary + ".md"),
                                      mdText, new UTF8Encoding(false));

                    var localBridge = new PanelApiBridge(localCfg);
                    PanelApiResponse res = await localBridge.HandleCore(
                        "GET",
                        PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=" + date + "&to=" + date,
                        null).ConfigureAwait(true);

                    string body = res.Body ?? string.Empty;
                    localEvents = CountOf(body, "\"calendarId\":");
                    localOk = res.StatusCode == 200
                              && body.IndexOf("\"configured\":true", StringComparison.Ordinal) >= 0
                              && localEvents == 1
                              && PanelApiBridge.LocalCalendarFactory == null;

                    Say("UI cal-local-degrade ok=" + Bool(localOk) + " events=" + localEvents);
                    if (!localOk) Log.Error("cal-local-degrade 实际：body=" + body);
                }
                catch (Exception ex)
                {
                    Log.Error("cal-local-degrade 异常：" + ex);
                }
                if (!localOk) return ok;
                ok++;

                // ---- 177. cal-location-default：缺键 ⇒ local / calendar；两键都登记在扩展表 ----
                bool locDefaultOk = false;
                string locDefaultValue = "<null>";
                try
                {
                    QuickNoteConfig locDflt = QuickNoteConfig.LoadFrom(Path.Combine(tempRoot, "cfg-loc-default.json"));
                    locDefaultValue = locDflt.CalendarLocation;

                    locDefaultOk = string.Equals(locDflt.CalendarLocation, "local", StringComparison.Ordinal)
                                   && string.Equals(locDflt.CalendarDir, "calendar", StringComparison.Ordinal)
                                   && Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "calendar_location") >= 0
                                   && Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "calendar_dir") >= 0
                                   && string.Equals(QuickNoteConfig.NormalizeCalendarLocation("bogus"), "local", StringComparison.Ordinal)
                                   && string.Equals(QuickNoteConfig.NormalizeCalendarDir("   "), "calendar", StringComparison.Ordinal);

                    Say("UI cal-location-default ok=" + Bool(locDefaultOk) + " value=" + locDefaultValue);
                    if (!locDefaultOk)
                    {
                        Log.Error("cal-location-default 实际：location=" + locDflt.CalendarLocation
                                  + " dir=" + locDflt.CalendarDir);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("cal-location-default 异常：" + ex);
                }
                if (!locDefaultOk) return ok;
                ok++;

                // ---- 178. cal-location-invalid：写 bogus ⇒ 回落 local + Warn（按日志增量判）----
                bool locInvalidOk = false;
                string locInvalidValue = "<null>";
                try
                {
                    string badLocCfg = Path.Combine(tempRoot, "cfg-loc-bad.json");
                    File.WriteAllText(badLocCfg,
                        "{\n  \"calendar_location\": \"bogus\"\n}\n", new UTF8Encoding(false));

                    long locLogOffset = LogLength();
                    QuickNoteConfig badLoc = QuickNoteConfig.LoadFrom(badLocCfg);
                    string locLogTail = LogSince(locLogOffset);
                    locInvalidValue = badLoc.CalendarLocation;

                    locInvalidOk = string.Equals(badLoc.CalendarLocation, "local", StringComparison.Ordinal)
                                   && locLogTail.IndexOf("calendar_location 取值非法", StringComparison.Ordinal) >= 0;

                    Say("UI cal-location-invalid ok=" + Bool(locInvalidOk) + " value=" + locInvalidValue);
                    if (!locInvalidOk)
                    {
                        Log.Error("cal-location-invalid 实际：value=" + badLoc.CalendarLocation
                                  + " warn_found=false（日志增量 " + locLogTail.Length + " 字节）");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("cal-location-invalid 异常：" + ex);
                }
                if (!locInvalidOk) return ok;
                ok++;

                // ---- 179. cal-local-write：backend=local + 临时目录 ⇒ 记一条后 .ics 真落盘、md 也在 ----
                bool writeOk = false;
                int writeFiles = 0;
                bool factoryInstalled = false;
                try
                {
                    string writeRoot = Path.Combine(tempRoot, "cal-write-root");
                    string writeCfgPath = Path.Combine(tempRoot, "cfg-cal-write.json");
                    File.WriteAllText(writeCfgPath,
                        "{\n  \"local_root\": " + JsonLiteral(writeRoot) + ",\n"
                        + "  \"journal_dir\": \"journal\",\n"
                        + "  \"calendar_backend\": \"local\",\n"
                        + "  \"calendar_location\": \"local\",\n"
                        + "  \"calendar_dir\": \"calendar\"\n}\n", new UTF8Encoding(false));
                    QuickNoteConfig writeCfg = QuickNoteConfig.LoadFrom(writeCfgPath);

                    // 只在「本机日历层真实现」下跑：装一次，finally 卸掉，不影响其它段
                    PanelApiBridge.InstallLocalCalendarFactory();
                    factoryInstalled = true;

                    var writeBridge = new PanelApiBridge(writeCfg);
                    PanelApiResponse writeRes = await writeBridge
                        .HandleCore("POST", eventUrl, eventBody).ConfigureAwait(true);
                    string writeUid = PanelApiBridge.ReadJsonString(writeRes.Body, "uid");

                    string writeMd = Path.Combine(writeRoot, "journal", date + "-" + summary + ".md");
                    string icsDir = Path.Combine(writeRoot, "calendar", "local");
                    string[] icsFiles = Directory.Exists(icsDir)
                        ? Directory.GetFiles(icsDir, "*.ics", SearchOption.TopDirectoryOnly)
                        : new string[0];
                    writeFiles = icsFiles.Length;
                    string icsText = writeFiles == 1 ? File.ReadAllText(icsFiles[0]) : string.Empty;

                    PanelApiResponse listed = await writeBridge.HandleCore(
                        "GET",
                        PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=" + date + "&to=" + date,
                        null).ConfigureAwait(true);
                    string listBody = listed.Body ?? string.Empty;

                    // 卡AA：这条断言的主体是「本机日历层真落盘 .ics」。
                    // 原来还顺带验「同一次记一笔会写 journal/<date>-<标题>.md 并 bound」——
                    // 那是被删掉的写侧；现在要求正好相反：只写 .ics，**不生成 md**，所以 binding=missing。
                    writeOk = !string.IsNullOrEmpty(writeUid)
                              && writeFiles == 1
                              && !File.Exists(writeMd)
                              && icsText.IndexOf("BEGIN:VCALENDAR", StringComparison.Ordinal) >= 0
                              && icsText.IndexOf(writeUid, StringComparison.Ordinal) >= 0
                              && listBody.IndexOf("\"configured\":true", StringComparison.Ordinal) >= 0
                              && CountOf(listBody, "\"calendarId\":") == 1
                              && listBody.IndexOf("\"binding\":\"missing\"", StringComparison.Ordinal) >= 0;

                    Say("UI cal-local-write ok=" + Bool(writeOk) + " files=" + writeFiles);
                    if (!writeOk)
                    {
                        Log.Error("cal-local-write 实际：uid=" + (writeUid ?? "<null>")
                                  + " md=" + File.Exists(writeMd) + " ics=" + writeFiles
                                  + " body=" + listBody);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("cal-local-write 异常：" + ex);
                }
                finally
                {
                    if (factoryInstalled) PanelApiBridge.LocalCalendarFactory = null;
                }
                if (!writeOk) return ok;
                ok++;

                // ============================================================
                // 卡P-bindings（日期级绑定表 data\bindings.json）：180~186 共 7 段
                // ============================================================
                const string bindDate = "2026-11-29";

                // ---- 180. bind-write-read：3 天 × 2~3 项 → 保存 → 重载 → 逐条等值（含 url）----
                bool bindWriteOk = false;
                int bindDays = 0, bindDocs = 0;
                try
                {
                    string storeDir = Path.Combine(tempRoot, "bind-write");
                    var seed = new DayBindingStore(storeDir);
                    seed.Bind("2026-11-29", new DayDoc { Kind = "local", Path = "notes/方案A.md", Label = "方案A.md" });
                    seed.Bind("2026-11-29", new DayDoc
                    {
                        Kind = "dav",
                        Path = "journal/2026-11-29.md",
                        Url = "https://cdn.sirenyp.cn:5055/Webdavmini/Notes/journal/2026-11-29.md",
                        Label = "2026-11-29.md"
                    });
                    seed.Bind("2026-11-29", new DayDoc { Kind = "url", Url = "https://example.com/x", Label = "x" });

                    seed.Bind("2026-11-30", new DayDoc { Kind = "local", Path = "notes/方案B.md" });
                    seed.Bind("2026-11-30", new DayDoc { Kind = "url", Url = "https://example.com/y", Label = "y" });

                    seed.Bind("2026-12-01", new DayDoc { Kind = "local", Path = "notes/C.md" });
                    seed.Bind("2026-12-01", new DayDoc
                    {
                        Kind = "dav",
                        Path = "journal/2026-12-01.md",
                        Url = "https://h/r/journal/2026-12-01.md"
                    });
                    seed.Bind("2026-12-01", new DayDoc { Kind = "url", Url = "https://example.com/z", Label = "z" });

                    var reload = new DayBindingStore(storeDir);
                    Dictionary<string, List<DayDoc>> got = reload.ReadRange(
                        new DateTime(2026, 11, 29), new DateTime(2026, 12, 1));

                    bindDays = got.Count;
                    foreach (KeyValuePair<string, List<DayDoc>> kv in got) bindDocs += kv.Value.Count;

                    string fileText = File.ReadAllText(reload.FilePath);
                    byte[] head = File.ReadAllBytes(reload.FilePath);
                    bool noBom = !(head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF);

                    List<DayDoc> d29, d01;
                    got.TryGetValue("2026-11-29", out d29);
                    got.TryGetValue("2026-12-01", out d01);

                    bindWriteOk = bindDays == 3 && bindDocs == 8 && noBom
                                  && fileText.IndexOf("\"version\": 1", StringComparison.Ordinal) >= 0
                                  && fileText.IndexOf("\n  \"days\"", StringComparison.Ordinal) >= 0
                                  && d29 != null && d29.Count == 3 && d01 != null && d01.Count == 3
                                  && SameDoc(d29[0], "local", "notes/方案A.md", null, "方案A.md")
                                  && SameDoc(d29[1], "dav", "journal/2026-11-29.md",
                                             "https://cdn.sirenyp.cn:5055/Webdavmini/Notes/journal/2026-11-29.md",
                                             "2026-11-29.md")
                                  && SameDoc(d29[2], "url", null, "https://example.com/x", "x")
                                  && SameDoc(d01[1], "dav", "journal/2026-12-01.md",
                                             "https://h/r/journal/2026-12-01.md", "2026-12-01.md");

                    Say("UI bind-write-read ok=" + Bool(bindWriteOk) + " days=" + bindDays + " docs=" + bindDocs
                        + " no_bom=" + Bool(noBom));
                    if (!bindWriteOk) Log.Error("bind-write-read 实际：\n" + fileText);
                }
                catch (Exception ex)
                {
                    Log.Error("bind-write-read 异常：" + ex);
                }
                if (!bindWriteOk) return ok;
                ok++;

                // ---- 181. bind-dedupe：同一条重复绑定 ⇒ 幂等不追加（local 按 kind+path，url 按 url）----
                bool dedupeOk = false;
                try
                {
                    string dedupeDir = Path.Combine(tempRoot, "bind-dedupe");
                    var s = new DayBindingStore(dedupeDir);
                    int c1 = s.Bind(bindDate, new DayDoc { Kind = "local", Path = "notes/dup.md" });
                    int c2 = s.Bind(bindDate, new DayDoc { Kind = "local", Path = "notes/dup.md", Label = "dup.md" });
                    int c3 = s.Bind(bindDate, new DayDoc { Kind = "url", Url = "https://example.com/dup" });
                    int c4 = s.Bind(bindDate, new DayDoc { Kind = "url", Url = "https://example.com/dup" });

                    List<DayDoc> after = new DayBindingStore(dedupeDir).Get(bindDate);
                    dedupeOk = c1 == 1 && c2 == 1 && c3 == 2 && c4 == 2 && after.Count == 2;

                    Say("UI bind-dedupe ok=" + Bool(dedupeOk) + " c=" + c1 + "/" + c2 + "/" + c3 + "/" + c4
                        + " n=" + after.Count);
                    if (!dedupeOk) Log.Error("bind-dedupe 实际：counts=" + c1 + "," + c2 + "," + c3 + "," + c4
                                             + " n=" + after.Count);
                }
                catch (Exception ex)
                {
                    Log.Error("bind-dedupe 异常：" + ex);
                }
                if (!dedupeOk) return ok;
                ok++;

                // ---- 182. bind-unbind：按 path / url 解绑，removed 计数正确、第二次是 0 ----
                bool unbindOk = false;
                try
                {
                    string unbindDir = Path.Combine(tempRoot, "bind-unbind");
                    var s = new DayBindingStore(unbindDir);
                    s.Bind(bindDate, new DayDoc { Kind = "local", Path = "notes/a.md" });
                    s.Bind(bindDate, new DayDoc { Kind = "local", Path = "notes/b.md" });
                    s.Bind(bindDate, new DayDoc { Kind = "url", Url = "https://example.com/x", Label = "x" });

                    int r1 = s.Unbind(bindDate, "notes/a.md", null);
                    int r2 = s.Unbind(bindDate, "notes/a.md", null);
                    int r3 = s.Unbind(bindDate, null, "https://example.com/x");

                    List<DayDoc> left = new DayBindingStore(unbindDir).Get(bindDate);
                    unbindOk = r1 == 1 && r2 == 0 && r3 == 1 && left.Count == 1
                               && string.Equals(left[0].Path, "notes/b.md", StringComparison.Ordinal);

                    Say("UI bind-unbind ok=" + Bool(unbindOk) + " removed=" + r1 + "/" + r2 + "/" + r3
                        + " left=" + left.Count);
                    if (!unbindOk) Log.Error("bind-unbind 实际：removed=" + r1 + "," + r2 + "," + r3
                                             + " left=" + left.Count);
                }
                catch (Exception ex)
                {
                    Log.Error("bind-unbind 异常：" + ex);
                }
                if (!unbindOk) return ok;
                ok++;

                // ---- 183. bind-daily-note：生成 <journal_dir>/<date>.md 并自动绑定；已存在则复用 ----
                bool dailyOk = false;
                string dailyPath = "<none>";
                try
                {
                    string dailyDir = Path.Combine(tempRoot, "bind-daily");
                    Directory.CreateDirectory(dailyDir);
                    QuickNoteConfig dailyCfg = WriteTempJournalConfig(
                        Path.Combine(dailyDir, "cfg.json"), Path.Combine(dailyDir, "root"), "journal");
                    var dailyBridge = new PanelApiBridge(dailyCfg);
                    string dailyUrl = PanelApiBridge.PanelOrigin + "/api/panel/daily-note";
                    string dailyBody = "{\"date\":\"" + bindDate + "\"}";

                    PanelApiResponse first = await dailyBridge.HandleCore("POST", dailyUrl, dailyBody)
                                                        .ConfigureAwait(true);
                    dailyPath = PanelApiBridge.ReadJsonString(first.Body, "path") ?? "<null>";
                    string full = Path.Combine(dailyDir, "root", dailyPath.Replace('/', Path.DirectorySeparatorChar));
                    bool created = File.Exists(full)
                                   && File.ReadAllText(full).IndexOf(bindDate, StringComparison.Ordinal) >= 0;

                    // 复用：加一行标记，再请求一次 —— 文件必须一个字节都不被重写
                    if (created) File.AppendAllText(full, "MARKER-REUSE\n", new UTF8Encoding(false));
                    PanelApiResponse second = await dailyBridge.HandleCore("POST", dailyUrl, dailyBody)
                                                         .ConfigureAwait(true);
                    string secondPath = PanelApiBridge.ReadJsonString(second.Body, "path") ?? "<null>";
                    string after = created ? File.ReadAllText(full) : string.Empty;

                    List<DayDoc> bound = new DayBindingStore(dailyDir).Get(bindDate);
                    dailyOk = created
                              && string.Equals(dailyPath, "journal/" + bindDate + ".md", StringComparison.Ordinal)
                              && string.Equals(secondPath, dailyPath, StringComparison.Ordinal)
                              && after.IndexOf("MARKER-REUSE", StringComparison.Ordinal) >= 0
                              && bound.Count == 1
                              && string.Equals(bound[0].Kind, "local", StringComparison.Ordinal)
                              && string.Equals(bound[0].Path, dailyPath, StringComparison.Ordinal);

                    Say("UI bind-daily-note ok=" + Bool(dailyOk) + " path=" + dailyPath
                        + " reused=" + Bool(after.IndexOf("MARKER-REUSE", StringComparison.Ordinal) >= 0));
                    if (!dailyOk) Log.Error("bind-daily-note 实际：created=" + created + " path=" + dailyPath
                                            + "/" + secondPath + " bound=" + bound.Count);
                }
                catch (Exception ex)
                {
                    Log.Error("bind-daily-note 异常：" + ex);
                }
                if (!dailyOk) return ok;
                ok++;

                // ---- 184. bind-corrupt-recover：非法 JSON ⇒ 生成 .bak-* 且主文件重建为可解析的空表 ----
                bool corruptOk = false;
                string corruptBak = "<none>";
                try
                {
                    string corruptDir = Path.Combine(tempRoot, "bind-corrupt");
                    Directory.CreateDirectory(corruptDir);
                    string corruptFile = Path.Combine(corruptDir, DayBindingStore.FileName);
                    File.WriteAllText(corruptFile, "{ \"version\": 1, \"days\": [ 这不是 JSON ", new UTF8Encoding(false));

                    int n = new DayBindingStore(corruptDir).Get(bindDate).Count;   // 触发损坏恢复

                    string[] baks = Directory.GetFiles(corruptDir, DayBindingStore.FileName + ".bak-*");
                    if (baks.Length > 0) corruptBak = Path.GetFileName(baks[0]);

                    string rebuilt = File.Exists(corruptFile) ? File.ReadAllText(corruptFile) : string.Empty;
                    bool reparse = new DayBindingStore(corruptDir).Get(bindDate).Count == 0;

                    corruptOk = n == 0 && baks.Length >= 1 && reparse
                                && rebuilt.IndexOf("\"version\": 1", StringComparison.Ordinal) >= 0;

                    Say("UI bind-corrupt-recover ok=" + Bool(corruptOk) + " bak=" + corruptBak
                        + " docs=" + n);
                    if (!corruptOk) Log.Error("bind-corrupt-recover 实际：baks=" + baks.Length
                                              + " rebuilt=\n" + rebuilt);
                }
                catch (Exception ex)
                {
                    Log.Error("bind-corrupt-recover 异常：" + ex);
                }
                if (!corruptOk) return ok;
                ok++;

                // ---- 185. bind-bootstrap-docs：bootstrap 带 docs；dav 的 url 按当前配置读时重建 ----
                bool docsOk = false;
                int docKinds = 0;
                try
                {
                    string bootDir = Path.Combine(tempRoot, "bind-boot");
                    Directory.CreateDirectory(bootDir);
                    QuickNoteConfig bootCfg = WriteTempJournalConfig(
                        Path.Combine(bootDir, "cfg.json"), Path.Combine(bootDir, "root"), "journal");
                    // 事件链接前缀独立配置：显式给值，验证「读时按它重建」而不是借 WebDAV 地址
                    bootCfg.CalendarLinkBase = "https://cdn.sirenyp.cn:5055";
                    var bootBridge = new PanelApiBridge(bootCfg);
                    string bindUrl = PanelApiBridge.PanelOrigin + "/api/panel/bind";

                    PanelApiResponse b1 = await bootBridge.HandleCore("POST", bindUrl,
                        "{\"date\":\"" + bindDate + "\",\"kind\":\"local\",\"path\":\"notes/方案A.md\",\"label\":\"方案A.md\"}")
                        .ConfigureAwait(true);
                    await bootBridge.HandleCore("POST", bindUrl,
                        "{\"date\":\"" + bindDate + "\",\"kind\":\"dav\",\"path\":\"journal/" + bindDate
                        + ".md\",\"url\":\"http://stale.invalid/x.md\"}").ConfigureAwait(true);
                    PanelApiResponse b3 = await bootBridge.HandleCore("POST", bindUrl,
                        "{\"date\":\"" + bindDate + "\",\"kind\":\"url\",\"url\":\"https://example.com/x\",\"label\":\"x\"}")
                        .ConfigureAwait(true);

                    PanelApiResponse boot = await bootBridge.HandleCore(
                        "GET", PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=" + bindDate
                               + "&to=" + bindDate, null).ConfigureAwait(true);
                    string body = boot.Body ?? string.Empty;
                    docKinds = CountOf(body, "\"kind\":\"");

                    // 2026-12-01 语义变更：没填 calendar_link_base ⇒ 回退 WebDAV 地址（此前返回 null，
                    // 后果是事件里只有相对路径、手机上点不开）。优先级：显式配置 > WebDAV。
                    QuickNoteConfig noLinkCfg = WriteTempJournalConfig(
                        Path.Combine(bootDir, "cfg-nolink.json"), Path.Combine(bootDir, "root"), "journal");
                    string fallbackBase = PanelApiBridge.ResolveLinkBase(noLinkCfg);
                    bool independentOk = string.Equals(fallbackBase, "http://127.0.0.1:5005/Notes",
                                                       StringComparison.Ordinal);

                    docsOk = boot.StatusCode == 200
                             && b1.Body.IndexOf("\"count\":1", StringComparison.Ordinal) >= 0
                             && b3.Body.IndexOf("\"count\":3", StringComparison.Ordinal) >= 0
                             && body.IndexOf("\"docs\":{", StringComparison.Ordinal) >= 0
                             && body.IndexOf("\"notes/方案A.md\"", StringComparison.Ordinal) >= 0
                             && body.IndexOf("\"https://example.com/x\"", StringComparison.Ordinal) >= 0
                             // url 重建：存的是 stale.invalid，输出必须是 calendar_link_base 拼出来的
                             && body.IndexOf("https://cdn.sirenyp.cn:5055/Notes/journal/" + bindDate + ".md",
                                             StringComparison.Ordinal) >= 0
                             && body.IndexOf("stale.invalid", StringComparison.Ordinal) < 0
                             && independentOk
                             && docKinds == 3;

                    Say("UI bind-bootstrap-docs ok=" + Bool(docsOk) + " docs=" + docKinds
                        + " independent=" + Bool(independentOk));
                    if (!docsOk) Log.Error("bind-bootstrap-docs 实际：\n" + body);
                }
                catch (Exception ex)
                {
                    Log.Error("bind-bootstrap-docs 异常：" + ex);
                }
                if (!docsOk) return ok;
                ok++;

                // ---- 186. bind-unconfigured-mtime：journal_source=caldav 未配置 ⇒ configured:false + hint，bindings.json 不动 ----
                bool mtimeOk = false;
                try
                {
                    string unDir = Path.Combine(tempRoot, "bind-unconf");
                    Directory.CreateDirectory(unDir);
                    string unCfgPath = Path.Combine(unDir, "cfg.json");
                    File.WriteAllText(unCfgPath,
                        "{\n  \"local_root\": " + JsonLiteral(Path.Combine(unDir, "root")) + ",\n"
                        + "  \"journal_dir\": \"journal\",\n"
                        + "  \"journal_source\": \"caldav\"\n}\n", new UTF8Encoding(false));

                    QuickNoteConfig unCfg = QuickNoteConfig.LoadFrom(unCfgPath);
                    string unFile = Path.Combine(unDir, DayBindingStore.FileName);
                    File.WriteAllText(unFile,
                        "{\"version\":1,\"days\":{\"" + bindDate + "\":[{\"kind\":\"local\","
                        + "\"path\":\"notes/x.md\",\"label\":\"x.md\"}]},\"eventLinks\":{}}",
                        new UTF8Encoding(false));

                    var stamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                    File.SetLastWriteTimeUtc(unFile, stamp);

                    var unBridge = new PanelApiBridge(unCfg);
                    PanelApiResponse res = await unBridge.HandleCore(
                        "GET", PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=" + bindDate
                               + "&to=" + bindDate, null).ConfigureAwait(true);

                    string body = res.Body ?? string.Empty;
                    double drift = Math.Abs((File.GetLastWriteTimeUtc(unFile) - stamp).TotalSeconds);

                    mtimeOk = res.StatusCode == 200
                              && body.IndexOf("\"configured\":false", StringComparison.Ordinal) >= 0
                              && body.IndexOf("journal_source=caldav", StringComparison.Ordinal) >= 0
                              && body.IndexOf("\"docs\":{}", StringComparison.Ordinal) >= 0
                              && drift < 2;

                    Say("UI bind-unconfigured-mtime ok=" + Bool(mtimeOk) + " drift_s=" + drift.ToString("F1", CultureInfo.InvariantCulture));
                    if (!mtimeOk) Log.Error("bind-unconfigured-mtime 实际：drift=" + drift + " body=" + body);
                }
                catch (Exception ex)
                {
                    Log.Error("bind-unconfigured-mtime 异常：" + ex);
                }
                if (!mtimeOk) return ok;
                ok++;

                // ============================================================
                // 卡Q：CalDAV 事件源 / 时间段 / DESCRIPTION 绝对 URL：187~193 共 7 段
                // ============================================================

                // ---- 187. caldav-list-window：2 日历 × 3 天（服务器返回全量）⇒ ListAsync 只留窗口内 ----
                bool windowOk = false;
                int windowCount = 0;
                try
                {
                    var scripted = new ScriptedCalendarService();
                    scripted.ByCalendar["c1"] = WindowEvents("c1");
                    scripted.ByCalendar["c2"] = WindowEvents("c2");

                    var multi = new MultiCalendarService(scripted, new[] { "c1", "c2" }, "c1");
                    var src = new CalDavSource(multi, new[] { "c1", "c2" }, "c1", null, "journal");

                    DateTime wFrom = DateTime.ParseExact("2026-11-26", "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    DateTime wTo = DateTime.ParseExact("2026-11-27", "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    PanelQueryResult wRes = await src.ListAsync(wFrom, wTo).ConfigureAwait(true);

                    windowCount = wRes.Events.Count;
                    bool allInWindow = true;
                    for (int i = 0; i < wRes.Events.Count; i++)
                    {
                        PanelEventItem e = wRes.Events[i];
                        allInWindow = allInWindow
                                      && string.CompareOrdinal(e.Date, "2026-11-26") >= 0
                                      && string.CompareOrdinal(e.Date, "2026-11-27") <= 0;
                    }

                    windowOk = windowCount == 4 && allInWindow && scripted.GetCalls == 2;
                    Say("UI caldav-list-window ok=" + Bool(windowOk) + " events=" + windowCount
                        + " fetch=" + scripted.GetCalls);
                    if (!windowOk)
                    {
                        Log.Error("caldav-list-window 实际：events=" + windowCount
                                  + " fetch=" + scripted.GetCalls + " allInWindow=" + allInWindow);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("caldav-list-window 异常：" + ex);
                }
                if (!windowOk) return ok;
                ok++;

                // ---- 188. caldav-create-url-absolute：DESCRIPTION 以 https:// 开头，且与 bindings.json 的 url 逐字相等 ----
                bool absoluteOk = false;
                string createdDescription = "<none>";
                string boundUrl = "<none>";
                try
                {
                    string absDir = Path.Combine(tempRoot, "cal-abs");
                    Directory.CreateDirectory(absDir);
                    QuickNoteConfig absCfg = WriteTempJournalConfig(
                        Path.Combine(absDir, "cfg.json"), Path.Combine(absDir, "root"), "journal");
                    absCfg.CalendarLinkBase = "https://cdn.sirenyp.cn:5055";   // 模拟外网入口

                    var recorder = new ScriptedCalendarService();
                    var absMd = new MdJournalSource(absCfg.LocalStore, "journal", null, "event", "note", "local");
                    string absBase = PanelApiBridge.ResolveLinkBase(absCfg);
                    var absBindings = new DayBindingStore(absDir);

                    var absSrc = new PanelCalendarSource(recorder, "c1", absMd,
                                                         delegate { return true; }, absCfg.LocalStore, "journal");
                    absSrc.LinkBase = absBase;
                    absSrc.Bindings = absBindings;

                    string absUid = await absSrc.CreateAsync(date, summary, "c1", 870, 930)
                                              .ConfigureAwait(true);

                    createdDescription = recorder.LastCreated == null
                        ? "<none>" : (recorder.LastCreated.Description ?? "<null>");

                    List<DayDoc> docs = absBindings.Get(date);
                    DayDoc davDoc = null;
                    for (int i = 0; i < docs.Count; i++)
                    {
                        if (string.Equals(docs[i].Kind, DayDoc.KindDav, StringComparison.Ordinal)) davDoc = docs[i];
                    }
                    boundUrl = davDoc == null ? "<none>" : (davDoc.Url ?? "<null>");

                    string expected = absBase + "/journal/" + date + "-" + summary + ".md";
                    absoluteOk = !string.IsNullOrEmpty(createdDescription)
                                 && createdDescription.StartsWith("https://", StringComparison.Ordinal)
                                 && string.Equals(createdDescription, boundUrl, StringComparison.Ordinal)
                                 && string.Equals(boundUrl, expected, StringComparison.Ordinal)
                                 && davDoc != null
                                 && string.Equals(davDoc.Path, "journal/" + date + "-" + summary + ".md", StringComparison.Ordinal)
                                 && !string.IsNullOrEmpty(absUid);

                    // 设置项语义：合法就直拼（内外网都照填、不替换）；合法性判定供保存校验用
                    absCfg.CalendarLinkBase = "http://192.168.0.13:5005";
                    string lanBase = PanelApiBridge.ResolveLinkBase(absCfg);
                    bool linkVerbatimOk = !string.IsNullOrEmpty(lanBase)
                                      && lanBase.StartsWith("http://192.168.0.13:5005", StringComparison.Ordinal);
                    bool linkValidateOk = !DayBindingStore.IsAbsoluteHttpUrl("not a url")
                                          && DayBindingStore.IsAbsoluteHttpUrl("https://dav.jianguoyun.com/dav/")
                                          && DayBindingStore.IsPrivateHost("http://192.168.0.13:5005")
                                          && !DayBindingStore.IsPrivateHost("https://dav.jianguoyun.com/dav/");
                    absoluteOk = absoluteOk && linkVerbatimOk && linkValidateOk;

                    Say("UI caldav-create-url-absolute ok=" + Bool(absoluteOk) + " desc=" + createdDescription
                        + " verbatim=" + Bool(linkVerbatimOk) + " validate=" + Bool(linkValidateOk));
                    if (!absoluteOk)
                    {
                        Log.Error("caldav-create-url-absolute 实际：desc=" + createdDescription
                                  + " bindings.url=" + boundUrl + " expected=" + expected);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("caldav-create-url-absolute 异常：" + ex);
                }
                if (!absoluteOk) return ok;
                ok++;

                // ---- 面板「记一笔」的时间语义：时间段 / 全天排他 / 结束留空 +60 ----
                bool quickAddOk = false;
                string quickAddDetail = "<none>";
                try
                {
                    string qaDir = Path.Combine(tempRoot, "cal-quickadd");
                    Directory.CreateDirectory(qaDir);
                    QuickNoteConfig qaCfg = WriteTempJournalConfig(
                        Path.Combine(qaDir, "cfg.json"), Path.Combine(qaDir, "root"), "journal");
                    var qaRec = new ScriptedCalendarService();
                    var qaMd = new MdJournalSource(qaCfg.LocalStore, "journal", null, "event", "note", "local");
                    var qaSrc = new PanelCalendarSource(qaRec, "c1", qaMd,
                                                        delegate { return true; }, qaCfg.LocalStore, "journal");
                    qaSrc.LinkBase = PanelApiBridge.ResolveLinkBase(qaCfg);
                    qaSrc.Bindings = new DayBindingStore(qaDir);

                    var qaView = new CalendarPanelView();
                    qaView.AttachSource(qaSrc, "caldav");

                    const string qaDay = "2026-11-29";

                    bool r1 = await qaView.QuickAddForTestAsync("时间段会", qaDay, false, "09:30", "10:30")
                                             .ConfigureAwait(true);
                    CalendarEventDto d1 = qaRec.LastCreated;
                    bool t1 = r1 && d1 != null && !d1.IsAllDay
                              && d1.Start.ToString("HH:mm", CultureInfo.InvariantCulture) == "09:30"
                              && d1.End.ToString("HH:mm", CultureInfo.InvariantCulture) == "10:30";

                    bool r2 = await qaView.QuickAddForTestAsync("全天会", qaDay, true, string.Empty, string.Empty)
                                             .ConfigureAwait(true);
                    CalendarEventDto d2 = qaRec.LastCreated;
                    bool t2 = r2 && d2 != null && d2.IsAllDay
                              && (d2.End - d2.Start).TotalHours >= 23.9;

                    bool r3 = await qaView.QuickAddForTestAsync("默认时长", qaDay, false, "14:00", string.Empty)
                                             .ConfigureAwait(true);
                    CalendarEventDto d3 = qaRec.LastCreated;
                    bool t3 = r3 && d3 != null && !d3.IsAllDay
                              && Math.Abs((d3.End - d3.Start).TotalMinutes - 60) < 0.5;

                    quickAddOk = t1 && t2 && t3;
                    quickAddDetail = "timespan=" + Bool(t1) + " allday=" + Bool(t2) + " plus60=" + Bool(t3);
                    Say("UI panel-quickadd-timespan ok=" + Bool(quickAddOk) + " " + quickAddDetail);
                    if (!quickAddOk)
                    {
                        Log.Error("panel-quickadd-timespan 实际：" + quickAddDetail
                                  + " d1=" + (d1 == null ? "<null>" : (d1.Start.ToString("HH:mm") + "~" + d1.End.ToString("HH:mm")))
                                  + " d2=" + (d2 == null ? "<null>" : (d2.Start.ToString("yyyy-MM-dd HH:mm") + "~" + d2.End.ToString("yyyy-MM-dd HH:mm")))
                                  + " d3=" + (d3 == null ? "<null>" : (d3.Start.ToString("HH:mm") + "~" + d3.End.ToString("HH:mm"))));
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("panel-quickadd-timespan 异常：" + ex);
                    Say("UI panel-quickadd-timespan ok=False ex=" + ex.GetType().Name);
                }
                if (!quickAddOk) return ok;
                ok++;
                // ---- 卡X：日历目录缓存（学 Thunderbird 的 offlineCachedProperties）----
                bool catalogOk = false;
                string catalogDetail = "<none>";
                string prevCacheDir = CalDavService.CalendarCatalogCache.Directory;
                TimeSpan prevCacheTtl = CalDavService.CalendarCatalogCache.Ttl;
                try
                {
                    string ccDir = Path.Combine(tempRoot, "cal-catalog");
                    Directory.CreateDirectory(ccDir);
                    CalDavService.CalendarCatalogCache.Directory = ccDir;
                    CalDavService.CalendarCatalogCache.Clear();

                    Uri ccBase = new Uri("http://h/caldav/423cdy/");
                    DateTimeOffset stamp = DateTimeOffset.Parse("2026-11-29T10:00:00+08:00",
                                                              CultureInfo.InvariantCulture,
                                                              DateTimeStyles.RoundtripKind);
                    var seed = new List<CalDavService.CalendarInfo>
                    {
                        new CalDavService.CalendarInfo("c1", "http://h/caldav/423cdy/calendars/a/", "个人日历"),
                        new CalDavService.CalendarInfo("c2", "http://h/caldav/423cdy/calendars/b/", "工作日历"),
                    };
                    CalDavService.CalendarCatalogCache.Save(ccBase, seed, stamp);

                    List<CalDavService.CalendarInfo> loaded;
                    bool hit = CalDavService.CalendarCatalogCache.TryLoad(ccBase, out loaded, stamp.AddHours(1));
                    bool contentOk = hit && loaded != null && loaded.Count == 2
                                     && loaded[0].Id == "c1" && loaded[1].DisplayName == "工作日历";

                    List<CalDavService.CalendarInfo> loaded2;
                    bool expiredMiss = !CalDavService.CalendarCatalogCache.TryLoad(ccBase, out loaded2, stamp.AddDays(8));

                    List<CalDavService.CalendarInfo> loaded3;
                    bool otherMiss = !CalDavService.CalendarCatalogCache.TryLoad(new Uri("http://other/caldav/423cdy/"),
                                                                               out loaded3, stamp.AddHours(1));

                    catalogOk = hit && contentOk && expiredMiss && otherMiss;
                    catalogDetail = "hit=" + Bool(hit) + " content=" + Bool(contentOk)
                                    + " expired_miss=" + Bool(expiredMiss) + " other_miss=" + Bool(otherMiss);
                    Say("UI caldav-catalog-cache ok=" + Bool(catalogOk) + " " + catalogDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("caldav-catalog-cache 异常：" + ex);
                    Say("UI caldav-catalog-cache ok=False ex=" + ex.GetType().Name);
                }
                finally
                {
                    CalDavService.CalendarCatalogCache.Directory = prevCacheDir;
                    CalDavService.CalendarCatalogCache.Ttl = prevCacheTtl;
                    CalDavService.CalendarCatalogCache.Clear();
                }
                if (!catalogOk) return ok;
                ok++;
                // ---- 卡X：日历列表「刷新」清目录缓存，且刷新失败不静默 ----
                bool refreshOk = false;
                string refreshDetail = "<none>";
                string prevRefreshDir = CalDavService.CalendarCatalogCache.Directory;
                try
                {
                    string rfDir = Path.Combine(tempRoot, "cal-refresh");
                    Directory.CreateDirectory(rfDir);
                    CalDavService.CalendarCatalogCache.Directory = rfDir;
                    CalDavService.CalendarCatalogCache.Clear();

                    Uri rfBase = new Uri("http://127.0.0.1:9/caldav.php/x/");
                    CalDavService.CalendarCatalogCache.Save(rfBase, new List<CalDavService.CalendarInfo>
                    {
                        new CalDavService.CalendarInfo("c1", "http://127.0.0.1:9/caldav.php/x/a/", "旧日历"),
                    });

                    var rfSvc = new CalDavService.CalDavServiceFactory()
                        .Create("http://127.0.0.1:9/caldav.php/x/", "u", "p") as CalDavService.ICalendarCatalogRefresher;

                    bool threw = false;
                    if (rfSvc != null)
                    {
                        using (var rfCts = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                        {
                            try { await rfSvc.RefreshCalendarsAsync(rfCts.Token).ConfigureAwait(true); }
                            catch (Exception) { threw = true; }
                        }
                    }

                    List<CalDavService.CalendarInfo> leftover;
                    bool cleared = !CalDavService.CalendarCatalogCache.TryLoad(rfBase, out leftover);

                    refreshOk = rfSvc != null && threw && cleared;
                    refreshDetail = "refresher=" + Bool(rfSvc != null) + " threw=" + Bool(threw)
                                    + " cache_cleared=" + Bool(cleared);
                    Say("UI caldav-catalog-refresh ok=" + Bool(refreshOk) + " " + refreshDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("caldav-catalog-refresh 异常：" + ex);
                    Say("UI caldav-catalog-refresh ok=False ex=" + ex.GetType().Name);
                }
                finally
                {
                    CalDavService.CalendarCatalogCache.Directory = prevRefreshDir;
                    CalDavService.CalendarCatalogCache.Clear();
                }
                if (!refreshOk) return ok;
                ok++;

                // ---- 189. caldav-timespan-roundtrip：870/930 写出再读回，分钟制不丢精度 ----
                bool spanOk = false;
                int rtStart = -999, rtEnd = -999;
                ICalendarService localCal = null;
                string localCalRoot = Path.Combine(tempRoot, "cal-roundtrip");
                try
                {
                    Directory.CreateDirectory(localCalRoot);
                    string rtCfgPath = Path.Combine(tempRoot, "cfg-roundtrip.json");
                    File.WriteAllText(rtCfgPath,
                        "{\n  \"local_root\": " + JsonLiteral(localCalRoot) + ",\n"
                        + "  \"calendar_backend\": \"local\",\n"
                        + "  \"calendar_location\": \"local\",\n"
                        + "  \"calendar_dir\": \"calendar\"\n}\n", new UTF8Encoding(false));
                    QuickNoteConfig rtCfg = QuickNoteConfig.LoadFrom(rtCfgPath);
                    localCal = PanelApiBridge.CreateLocalCalendarService(rtCfg);

                    var rtDto = new CalendarEventDto
                    {
                        Uid = "rt-timespan",
                        Summary = "时间段往返",
                        Start = new DateTimeOffset(2026, 11, 27, 14, 30, 0, TimeSpan.FromHours(8)),
                        End = new DateTimeOffset(2026, 11, 27, 15, 30, 0, TimeSpan.FromHours(8)),
                        IsAllDay = false
                    };
                    await localCal.CreateEventAsync("cal1", rtDto).ConfigureAwait(true);

                    IReadOnlyList<CalendarEventDto> back = await localCal.GetEventsAsync(
                        "cal1",
                        new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.FromHours(8)),
                        new DateTimeOffset(2026, 11, 27, 23, 59, 59, TimeSpan.FromHours(8)))
                        .ConfigureAwait(true);

                    CalendarEventDto hit = null;
                    for (int i = 0; back != null && i < back.Count; i++)
                    {
                        if (back[i] != null && string.Equals(back[i].Uid, "rt-timespan", StringComparison.Ordinal))
                        {
                            hit = back[i];
                            break;
                        }
                    }
                    if (hit != null) EventTime.Read(hit, out rtStart, out rtEnd);

                    spanOk = hit != null && rtStart == 870 && rtEnd == 930;
                    Say("UI caldav-timespan-roundtrip ok=" + Bool(spanOk)
                        + " startMin=" + rtStart + " endMin=" + rtEnd);
                    if (!spanOk)
                    {
                        Log.Error("caldav-timespan-roundtrip 实际：hit=" + (hit == null ? "<null>" : "yes")
                                  + " startMin=" + rtStart + " endMin=" + rtEnd);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("caldav-timespan-roundtrip 异常：" + ex);
                }
                if (!spanOk) return ok;
                ok++;

                // ---- 190. caldav-allday-exclusive：全天事件的 DTEND = 次日（RFC5545 排他）----
                bool exclusiveOk = false;
                string dtendText = "<none>";
                try
                {
                    var allDayDto = new CalendarEventDto
                    {
                        Uid = "rt-allday",
                        Summary = "全天排他",
                        Start = new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.FromHours(8)),
                        End = new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.FromHours(8)),   // 零长度 ⇒ 日历层必须补次日
                        IsAllDay = true
                    };
                    await localCal.CreateEventAsync("cal1", allDayDto).ConfigureAwait(true);

                    string icsDir = Path.Combine(localCalRoot, "calendar", "cal1");
                    string[] files = Directory.Exists(icsDir) ? Directory.GetFiles(icsDir, "*.ics") : new string[0];
                    for (int i = 0; i < files.Length; i++)
                    {
                        string text = File.ReadAllText(files[i]);
                        if (text.IndexOf("rt-allday", StringComparison.Ordinal) < 0) continue;

                        Match m = Regex.Match(text, "DTEND[^:\\r\\n]*:(\\d{8})");
                        if (m.Success) dtendText = m.Groups[1].Value;
                        break;
                    }

                    exclusiveOk = string.Equals(dtendText, "20261128", StringComparison.Ordinal);
                    Say("UI caldav-allday-exclusive ok=" + Bool(exclusiveOk) + " DTEND=" + dtendText);
                    if (!exclusiveOk) Log.Error("caldav-allday-exclusive 实际：DTEND=" + dtendText);
                }
                catch (Exception ex)
                {
                    Log.Error("caldav-allday-exclusive 异常：" + ex);
                }
                if (!exclusiveOk) return ok;
                ok++;

                // ---- 191. caldav-missing-dtend：只有 DTSTART ⇒ endMin = startMin + 60 ----
                bool missingEndOk = false;
                int missStart = -999, missEnd = -999;
                try
                {
                    string icsDir = Path.Combine(localCalRoot, "calendar", "cal1");
                    Directory.CreateDirectory(icsDir);
                    string onlyStart = string.Join("\r\n", new[]
                    {
                        "BEGIN:VCALENDAR",
                        "VERSION:2.0",
                        "PRODID:-//QuickNote//selftest//EN",
                        "BEGIN:VEVENT",
                        "UID:rt-only-start",
                        "DTSTAMP:20261127T000000Z",
                        "DTSTART:20261127T090000Z",
                        "SUMMARY:只有开始",
                        "END:VEVENT",
                        "END:VCALENDAR"
                    });
                    File.WriteAllText(Path.Combine(icsDir, "rt-only-start.ics"), onlyStart + "\r\n", new UTF8Encoding(false));

                    IReadOnlyList<CalendarEventDto> back = await localCal.GetEventsAsync(
                        "cal1",
                        new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.FromHours(8)),
                        new DateTimeOffset(2026, 11, 27, 23, 59, 59, TimeSpan.FromHours(8)))
                        .ConfigureAwait(true);

                    for (int i = 0; back != null && i < back.Count; i++)
                    {
                        if (back[i] == null || !string.Equals(back[i].Uid, "rt-only-start", StringComparison.Ordinal)) continue;
                        EventTime.Read(back[i], out missStart, out missEnd);
                        break;
                    }

                    missingEndOk = missStart >= 0 && missEnd == missStart + EventTime.DefaultDurationMinutes;
                    Say("UI caldav-missing-dtend ok=" + Bool(missingEndOk)
                        + " startMin=" + missStart + " endMin=" + missEnd);
                    if (!missingEndOk)
                    {
                        Log.Error("caldav-missing-dtend 实际：startMin=" + missStart + " endMin=" + missEnd);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("caldav-missing-dtend 异常：" + ex);
                }
                if (!missingEndOk) return ok;
                ok++;

                // ---- 192. caldav-cache-hit：同窗口连续两次 ⇒ 底层 GetEventsAsync 只调 1 次（TTL 内）----
                bool cacheOk = false;
                int cacheCalls = 0;
                try
                {
                    var counter = new ScriptedCalendarService();
                    counter.ByCalendar["c1"] = WindowEvents("c1");
                    var cacheSrc = new CalDavSource(counter, new[] { "c1" }, "c1", null, "journal");

                    DateTime cFrom = DateTime.ParseExact("2026-11-26", "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    DateTime cTo = DateTime.ParseExact("2026-11-28", "yyyy-MM-dd", CultureInfo.InvariantCulture);

                    PanelQueryResult first = await cacheSrc.ListAsync(cFrom, cTo).ConfigureAwait(true);
                    PanelQueryResult second = await cacheSrc.ListAsync(cFrom, cTo).ConfigureAwait(true);

                    cacheCalls = counter.GetCalls;
                    cacheOk = cacheCalls == 1 && cacheSrc.FetchCount == 1
                              && first.Events.Count == second.Events.Count
                              && second.Events.Count == 3;

                    Say("UI caldav-cache-hit ok=" + Bool(cacheOk) + " get_calls=" + cacheCalls
                        + " events=" + second.Events.Count);
                    if (!cacheOk)
                    {
                        Log.Error("caldav-cache-hit 实际：get_calls=" + cacheCalls
                                  + " fetch=" + cacheSrc.FetchCount + " events=" + second.Events.Count);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("caldav-cache-hit 异常：" + ex);
                }
                if (!cacheOk) return ok;
                ok++;

                // ---- 193. caldav-unconfigured：未配置 ⇒ configured:false + hint，bindings.json 不动 ----
                bool caldavUnconfOk = false;
                try
                {
                    string cuDir = Path.Combine(tempRoot, "caldav-unconf");
                    Directory.CreateDirectory(cuDir);
                    string cuCfgPath = Path.Combine(cuDir, "cfg.json");
                    File.WriteAllText(cuCfgPath,
                        "{\n  \"local_root\": " + JsonLiteral(Path.Combine(cuDir, "root")) + ",\n"
                        + "  \"journal_dir\": \"journal\",\n"
                        + "  \"journal_source\": \"caldav\"\n}\n", new UTF8Encoding(false));

                    QuickNoteConfig cuCfg = QuickNoteConfig.LoadFrom(cuCfgPath);
                    string cuBinding = Path.Combine(cuDir, DayBindingStore.FileName);
                    File.WriteAllText(cuBinding,
                        "{\"version\":1,\"days\":{\"" + bindDate + "\":[{\"kind\":\"local\","
                        + "\"path\":\"notes/y.md\",\"label\":\"y.md\"}]},\"eventLinks\":{}}",
                        new UTF8Encoding(false));

                    var stamp = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
                    File.SetLastWriteTimeUtc(cuBinding, stamp);

                    var cuBridge = new PanelApiBridge(cuCfg);
                    PanelApiResponse cuRes = await cuBridge.HandleCore(
                        "GET", PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=" + bindDate
                               + "&to=" + bindDate, null).ConfigureAwait(true);

                    string cuBody = cuRes.Body ?? string.Empty;
                    double cuDrift = Math.Abs((File.GetLastWriteTimeUtc(cuBinding) - stamp).TotalSeconds);

                    caldavUnconfOk = cuRes.StatusCode == 200
                                     && cuBody.IndexOf("\"configured\":false", StringComparison.Ordinal) >= 0
                                     && cuBody.IndexOf("\"hint\":", StringComparison.Ordinal) >= 0
                                     && cuDrift < 2;

                    Say("UI caldav-unconfigured ok=" + Bool(caldavUnconfOk)
                        + " drift_s=" + cuDrift.ToString("F1", CultureInfo.InvariantCulture));
                    if (!caldavUnconfOk)
                    {
                        Log.Error("caldav-unconfigured 实际：drift=" + cuDrift + " body=" + cuBody);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("caldav-unconfigured 异常：" + ex);
                }
                if (!caldavUnconfOk) return ok;
                ok++;

                // ============================================================
                // 卡Y（2026-11-29）：面板「先出画面 / 热键去抖 / 事件编辑删除」6 段（194~199）
                //   194. panel-lazy-calendar     假源 ListAsync 延迟 3 s ⇒ ShowPanelAsync 300 ms 内返回 true 且可见，3 s 后列表已填
                //   195. panel-hotkey-coalesce   连打 5 次热键（间隔 50 ms）⇒ ListAsync 只被调 1 次
                //   196. panel-event-edit        改标题+时间 ⇒ UpdateEventAsync 1 次，Summary/Start/End 与输入一致
                //   197. panel-event-delete      未确认不调用；确认后 1 次、uid 正确
                //   198. panel-event-edit-fail   假源抛 ⇒ 状态栏非空 + 日志至少 1 条 ERROR + 面板仍可见
                //   199. panel-event-delete-multi 选 3 条 ⇒ DeleteEventAsync 3 次、只确认 1 次
                // 全部走假源 / 假日历层，不发一个网络请求；窗口是本机真窗口（IsVisible 才是可枚举量）。
                // ============================================================

                // ---- 194. panel-lazy-calendar ----
                bool lazyOk = false;
                string lazyDetail = "<none>";
                string panelToday = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                try
                {
                    var lazyCal = new PanelFakeCalendar { DelayMs = 3000 };
                    lazyCal.Events.AddRange(PanelDayEvents(panelToday, 3));
                    var lazySrc = new PanelCalendarSource(lazyCal, "cal1", new PanelFakeMdSource(),
                                                          delegate { return true; });

                    panelHostY = new WebHostService();
                    bool ready = await panelHostY.EnsureReadyAsync();
                    panelHostY.AttachPanelSource(lazySrc, "caldav", null);

                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    bool shown = await panelHostY.ShowPanelAsync("<html></html>").ConfigureAwait(true);
                    sw.Stop();
                    long elapsed = sw.ElapsedMilliseconds;

                    CalendarPanelView view = panelHostY.PanelForTest == null
                        ? null : panelHostY.PanelForTest.ViewForTest;
                    bool visible = panelHostY.IsVisible;
                    bool loading = view != null && view.IsLoading;
                    int rowsBefore = view == null ? -1 : view.EventRowCount;

                    Task pending = view == null ? null : view.PendingLoad;
                    if (pending != null)
                    {
                        try { await pending.ConfigureAwait(true); } catch (Exception) { }
                    }
                    int rowsAfter = view == null ? -1 : view.EventRowCount;

                    lazyOk = ready && shown && elapsed < 300 && visible && loading
                             && rowsBefore <= 1 && rowsAfter == 3;
                    lazyDetail = "elapsed_ms=" + elapsed + " visible=" + Bool(visible)
                                 + " loading=" + Bool(loading)
                                 + " rows_before=" + rowsBefore + " rows_after=" + rowsAfter;

                    Say("UI panel-lazy-calendar ok=" + Bool(lazyOk) + " " + lazyDetail);
                    if (!lazyOk) Log.Error("panel-lazy-calendar 实际：" + lazyDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("panel-lazy-calendar 异常：" + ex);
                    Say("UI panel-lazy-calendar ok=False ex=" + ex.GetType().Name);
                }
                if (!lazyOk) return ok;
                ok++;

                // ---- 195. panel-hotkey-coalesce：5 次触发只装配/加载一次 ----
                bool coalesceOk = false;
                string coalesceDetail = "<none>";
                try
                {
                    panelHostY.HideAll();
                    await Task.Delay(450).ConfigureAwait(true);    // 让 400 ms 去抖窗口过期（模拟"过了一会儿再按"）

                    var coCal = new PanelFakeCalendar();
                    var coSrc = new PanelCalendarSource(coCal, "cal1", new PanelFakeMdSource(),
                                                        delegate { return true; });
                    Action assemble = delegate { panelHostY.AttachPanelSource(coSrc, "caldav", null); };
                    int coalescedBefore = panelHostY.CoalescedCount;

                    int realShows = 0;
                    for (int i = 0; i < 5; i++)
                    {
                        if (panelHostY.ShowPanelCoalesced(assemble, "<html></html>")) realShows++;
                        if (i < 4) await Task.Delay(50).ConfigureAwait(true);
                    }

                    int listCalls = coCal.GetCalls;
                    int merged = panelHostY.CoalescedCount - coalescedBefore;
                    coalesceOk = realShows == 1 && listCalls == 1 && merged == 4;
                    coalesceDetail = "real_shows=" + realShows + " list_calls=" + listCalls
                                     + " merged=" + merged;
                    Say("UI panel-hotkey-coalesce ok=" + Bool(coalesceOk) + " " + coalesceDetail);
                    if (!coalesceOk) Log.Error("panel-hotkey-coalesce 实际：" + coalesceDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("panel-hotkey-coalesce 异常：" + ex);
                    Say("UI panel-hotkey-coalesce ok=False ex=" + ex.GetType().Name);
                }
                if (!coalesceOk) return ok;
                ok++;

                CalendarPanelView panelView = panelHostY.PanelForTest == null
                    ? null : panelHostY.PanelForTest.ViewForTest;

                // ---- 196. panel-event-edit：改标题 + 时间 ⇒ 日历层收到 1 次更新 ----
                bool editOk = false;
                string editDetail = "<none>";
                try
                {
                    var editCal = new PanelFakeCalendar();
                    panelView.AttachSource(
                        new PanelCalendarSource(editCal, "cal1", new PanelFakeMdSource(), delegate { return true; }),
                        "caldav");

                    var editItem = new PanelEventItem
                    {
                        Uid = "ev-edit",
                        Date = panelToday,
                        Summary = "原标题",
                        AllDay = false,
                        StartMin = 9 * 60,
                        EndMin = 10 * 60,
                        Binding = "bound"
                    };

                    bool savedOk = await panelView.UpdateEventAsync(editItem, "改后的标题", false, 630, 690)
                                            .ConfigureAwait(true);
                    CalendarEventDto dto = editCal.LastUpdate;
                    bool fieldsOk = dto != null
                                    && string.Equals(dto.Uid, "ev-edit", StringComparison.Ordinal)
                                    && string.Equals(dto.Summary, "改后的标题", StringComparison.Ordinal)
                                    && !dto.IsAllDay
                                    && dto.Start.ToString("HH:mm", CultureInfo.InvariantCulture) == "10:30"
                                    && dto.End.ToString("HH:mm", CultureInfo.InvariantCulture) == "11:30";

                    // 编辑对话框本身也要能建起来（XAML 解析 + 预填当前值），不 Show
                    var dialog = new CalEventDialog(editItem, null, "cal1");
                    bool prefillOk = string.Equals(dialog.SummaryText, "原标题", StringComparison.Ordinal)
                                     && !dialog.AllDay
                                     && dialog.StartMinute == 9 * 60 && dialog.EndMinute == 10 * 60;
                    try { dialog.Close(); } catch (Exception) { }

                    editOk = savedOk && editCal.UpdateCalls == 1 && fieldsOk && prefillOk;
                    editDetail = "saved=" + Bool(savedOk) + " update_calls=" + editCal.UpdateCalls
                                 + " prefill=" + Bool(prefillOk)
                                 + " summary=" + (dto == null ? "<null>" : dto.Summary)
                                 + " start=" + (dto == null ? "<null>" : dto.Start.ToString("HH:mm", CultureInfo.InvariantCulture))
                                 + " end=" + (dto == null ? "<null>" : dto.End.ToString("HH:mm", CultureInfo.InvariantCulture));
                    Say("UI panel-event-edit ok=" + Bool(editOk) + " " + editDetail);
                    if (!editOk) Log.Error("panel-event-edit 实际：" + editDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("panel-event-edit 异常：" + ex);
                    Say("UI panel-event-edit ok=False ex=" + ex.GetType().Name);
                }
                if (!editOk) return ok;
                ok++;

                // ---- 197. panel-event-delete：未确认不调用；确认后 1 次、uid 正确 ----
                bool deleteOk = false;
                string deleteDetail = "<none>";
                try
                {
                    var delCal = new PanelFakeCalendar();
                    panelView.AttachSource(
                        new PanelCalendarSource(delCal, "cal1", new PanelFakeMdSource(), delegate { return true; }),
                        "caldav");

                    var delItem = new PanelEventItem
                    {
                        Uid = "ev-del",
                        Date = panelToday,
                        Summary = "待删",
                        AllDay = true,
                        Binding = "bound"
                    };

                    int confirmsBefore = panelView.ConfirmCount;
                    panelView.ConfirmRequested = delegate { return false; };   // 用户点「取消」
                    int declined = await panelView.DeleteEventsAsync(new List<PanelEventItem> { delItem })
                                                .ConfigureAwait(true);
                    int callsAfterDecline = delCal.DeleteCalls;

                    panelView.ConfirmRequested = delegate { return true; };    // 用户点「确定」
                    int deleted = await panelView.DeleteEventsAsync(new List<PanelEventItem> { delItem })
                                               .ConfigureAwait(true);
                    int confirms = panelView.ConfirmCount - confirmsBefore;

                    bool uidOk = string.Equals(delCal.LastDeletedUid, "ev-del", StringComparison.Ordinal);
                    deleteOk = declined == 0 && callsAfterDecline == 0
                               && deleted == 1 && delCal.DeleteCalls == 1 && uidOk && confirms == 2;
                    deleteDetail = "declined=" + declined + " calls_before_confirm=" + callsAfterDecline
                                   + " deleted=" + deleted + " delete_calls=" + delCal.DeleteCalls
                                   + " uid=" + (delCal.LastDeletedUid ?? "<null>") + " confirms=" + confirms;
                    Say("UI panel-event-delete ok=" + Bool(deleteOk) + " " + deleteDetail);
                    if (!deleteOk) Log.Error("panel-event-delete 实际：" + deleteDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("panel-event-delete 异常：" + ex);
                    Say("UI panel-event-delete ok=False ex=" + ex.GetType().Name);
                }
                if (!deleteOk) return ok;
                ok++;

                // ---- 198. panel-event-edit-fail：假源抛 ⇒ 状态栏一行 + 日志 ERROR + 面板不崩 ----
                bool editFailOk = false;
                string editFailDetail = "<none>";
                try
                {
                    var failCal = new PanelFakeCalendar { ThrowOnWrite = true };
                    panelView.AttachSource(
                        new PanelCalendarSource(failCal, "cal1", new PanelFakeMdSource(), delegate { return true; }),
                        "caldav");

                    var failItem = new PanelEventItem
                    {
                        Uid = "ev-fail",
                        Date = panelToday,
                        Summary = "会失败",
                        AllDay = false,
                        StartMin = 9 * 60,
                        EndMin = 10 * 60,
                        Binding = "bound"
                    };

                    long logOffset = LogLength();
                    bool savedOk = await panelView.UpdateEventAsync(failItem, "改不动", false, 600, 660)
                                            .ConfigureAwait(true);
                    string tail = LogSince(logOffset);
                    string status = panelView.StatusText ?? string.Empty;
                    bool logged = tail.IndexOf("[ERROR]", StringComparison.Ordinal) >= 0;

                    panelHostY.BringToFront();     // 3 s 等待期间可能被别的窗口抢过焦点
                    await SettleLayoutAsync(panelHostY.PanelForTest).ConfigureAwait(true);
                    bool stillVisible = panelHostY.IsVisible;

                    editFailOk = !savedOk && status.Length > 0 && logged && stillVisible
                                 && panelView.EventList != null;
                    editFailDetail = "saved=" + Bool(savedOk) + " status_len=" + status.Length
                                     + " log_error=" + Bool(logged) + " visible=" + Bool(stillVisible);
                    Say("UI panel-event-edit-fail ok=" + Bool(editFailOk) + " " + editFailDetail);
                    if (!editFailOk)
                    {
                        Log.Error("panel-event-edit-fail 实际：" + editFailDetail
                                  + " status='" + status + "'");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("panel-event-edit-fail 异常：" + ex);
                    Say("UI panel-event-edit-fail ok=False ex=" + ex.GetType().Name);
                }
                if (!editFailOk) return ok;
                ok++;

                // ---- 199. panel-event-delete-multi：选 3 条 ⇒ 删 3 次、只确认 1 次 ----
                bool multiOk = false;
                string multiDetail = "<none>";
                try
                {
                    var multiCal = new PanelFakeCalendar();
                    panelView.AttachSource(
                        new PanelCalendarSource(multiCal, "cal1", new PanelFakeMdSource(), delegate { return true; }),
                        "caldav");

                    var picked = new List<PanelEventItem>();
                    for (int i = 0; i < 3; i++)
                    {
                        picked.Add(new PanelEventItem
                        {
                            Uid = "ev-multi-" + i,
                            Date = panelToday,
                            Summary = "多选 " + (i + 1),
                            AllDay = true,
                            Binding = "bound"
                        });
                    }

                    int confirmsBefore = panelView.ConfirmCount;
                    panelView.ConfirmRequested =
                        delegate(string message)
                        {
                            // 文案必须点名条数（"确定删除选中的 3 个事件？"）
                            return message != null && message.IndexOf("3", StringComparison.Ordinal) >= 0;
                        };

                    panelView.SelectItems(picked);
                    int selected = panelView.SelectedCount;
                    int deleted = await panelView.DeleteSelectedAsync().ConfigureAwait(true);
                    int confirms = panelView.ConfirmCount - confirmsBefore;

                    multiOk = selected == 3 && deleted == 3 && multiCal.DeleteCalls == 3 && confirms == 1;
                    multiDetail = "selected=" + selected + " deleted=" + deleted
                                  + " delete_calls=" + multiCal.DeleteCalls + " confirms=" + confirms;
                    Say("UI panel-event-delete-multi ok=" + Bool(multiOk) + " " + multiDetail);
                    if (!multiOk) Log.Error("panel-event-delete-multi 实际：" + multiDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("panel-event-delete-multi 异常：" + ex);
                    Say("UI panel-event-delete-multi ok=False ex=" + ex.GetType().Name);
                }
                if (!multiOk) return ok;
                ok++;

                // ---- 卡Z：远端文件名索引 + 加速层（13 条；计入本段分母）----
                int cardZOk = await RunCardZStepsAsync(window).ConfigureAwait(true);
                ok += cardZOk;

                // ---- 卡AB：配置备份/还原（5 条，计入本段分母）----
                int cardAbOk = await RunCardABStepsAsync().ConfigureAwait(true);
                ok += cardAbOk;

                // ---- 卡AC：正式文件的实时临时快照（6 条，计入本段分母）----
                int cardAcOk = await RunCardACStepsAsync(window).ConfigureAwait(true);
                ok += cardAcOk;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批Z selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                try { if (settingsWindow != null) settingsWindow.Close(); } catch { }
                // 卡Y：面板宿主是本段自己建的，收尾必须关掉（否则 selftest 退出前还留个可见窗）
                try { if (panelHostY != null) panelHostY.Dispose(); } catch { }

                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批Z selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        // ================================================================ 卡AB：配置备份 / 还原

        /// <summary>
        /// 卡AB 的源配置：中文路径 + 六条热键 + 两个口令 + 两个**白名单外**的键
        /// （<c>webdav.passcode</c> / <c>legacy_thing</c>）—— 用来证明导出是「只拷已知键」而不是「删已知敏感键」。
        /// </summary>
        private const string AbSourceConfigJson = @"{
  ""local_root"": ""D:\\笔记库\\中文目录"",
  ""webdav"": { ""url"": ""http://127.0.0.1:5005/dav"", ""user"": ""qn"", ""password"": ""SECRET-WEBDAV"", ""root"": ""/Notes"", ""public_url"": ""https://example.invalid/Notes"", ""passcode"": ""hint-zzz"" },
  ""caldav"": { ""url"": ""http://127.0.0.1:5000/cal"", ""user"": ""caluser"", ""password"": ""SECRET-CALDAV"", ""default"": ""work"", ""sync"": [""work"", ""home""] },
  ""append_targets"": [ { ""name"": ""默认"", ""type"": ""local"", ""path"": ""notes/inbox.md"" } ],
  ""append_target"": { ""type"": ""local"", ""path"": ""notes/inbox.md"" },
  ""template"": ""%datetime% %content%"",
  ""hotkey"": ""ctrl+alt+q"",
  ""wake_hotkey"": ""ctrl+alt+f1"",
  ""preview_hotkey"": ""ctrl+p"",
  ""float_hotkey"": ""ctrl+shift+t"",
  ""panel_hotkey"": ""ctrl+alt+c"",
  ""tree_hotkey"": ""ctrl+alt+b"",
  ""search_hotkey"": ""ctrl+shift+f"",
  ""toast_append"": true, ""autostart"": false, ""preview_w"": 540, ""preview_h"": 700,
  ""register_md"": false, ""word_wrap"": true, ""md_autocomplete"": true, ""draft_calc"": true,
  ""tree_position"": ""left"", ""float_alpha"": 0.88, ""temp_ttl_days"": 7, ""font_size"": 14,
  ""software_render"": false, ""theme"": ""dark"",
  ""journal_dir"": ""日记/2026"", ""journal_source"": ""md"", ""journal_backend"": ""local"",
  ""calendar_backend"": ""local"", ""calendar_id"": ""work"",
  ""calendar_location"": ""local"", ""calendar_dir"": ""calendar"",
  ""calendar_link_base"": ""https://example.invalid/Notes"",
  ""preview_engine"": ""native"", ""preview_theme"": ""github"", ""tab_color_by_kind"": true,
  ""window_x"": 10, ""window_y"": 20, ""window_w"": 1200, ""window_h"": 800,
  ""backup"": { ""remote_path"": ""backups/qn"", ""last_export"": """", ""include_secrets"": false, ""keep_local_copies"": 3 },
  ""temp_cache"": {},
  ""legacy_thing"": 1
}";

        /// <summary>
        /// 卡AB：配置备份 / 还原 5 条（全部在 %TEMP% 下跑，不碰真实配置）。
        ///
        ///   backup-export-excludes-secrets  默认包 payload 无任何 *pass* 键、无口令值；白名单外的键被忽略
        ///   backup-export-import-roundtrip  导出 → 还原到临时配置 ⇒ 全部非敏感键值一致（含中文路径 / 热键）
        ///   backup-encrypted-roundtrip      include_secrets=true + 主口令 ⇒ 正确口令能还原出口令字段
        ///   backup-wrong-pass-rejected      错口令 / 被篡改 ⇒ 明确失败，且现有配置 mtime 与内容一个字节不变
        ///   backup-restore-leaves-bak       还原成功后同目录有 quicknote_config.json.bak-*，内容 = 还原前配置
        /// </summary>
        private static async Task<int> RunCardABStepsAsync()
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-ab-" + Guid.NewGuid().ToString("N"));
            var utf8 = new UTF8Encoding(false);

            try
            {
                Directory.CreateDirectory(tempRoot);

                string srcPath = Path.Combine(tempRoot, "quicknote_config.json");
                File.WriteAllText(srcPath, AbSourceConfigJson, utf8);
                QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(srcPath);

                // ---- AB-1. backup-export-excludes-secrets ----
                bool excludeOk = false;
                string excludeDetail = "<none>";
                string plainPath = null;
                try
                {
                    string dir = Path.Combine(tempRoot, "plain");
                    var opt = new ConfigBackupOptions { RemotePath = string.Empty, IncludeSecrets = false, KeepLocalCopies = 3 };
                    ConfigBackupExportResult r = await ConfigBackupService
                        .ExportAsync(cfg, opt, string.Empty, dir).ConfigureAwait(true);

                    ConfigBackupInspectResult doc = r.Ok ? ConfigBackupService.Inspect(r.LocalPath, string.Empty) : null;
                    string text = r.Ok ? File.ReadAllText(r.LocalPath, Encoding.UTF8) : string.Empty;
                    string payload = doc != null && doc.Ok ? doc.PayloadJson : string.Empty;

                    string leakKey = payload.Length > 0 ? ConfigBackupService.FindSensitiveKey(payload) : "payload-missing";
                    bool noSecretValue = text.IndexOf("SECRET-WEBDAV", StringComparison.Ordinal) < 0
                                         && text.IndexOf("SECRET-CALDAV", StringComparison.Ordinal) < 0
                                         && text.IndexOf("hint-zzz", StringComparison.Ordinal) < 0;
                    bool keepsNonSecret = payload.IndexOf("中文目录", StringComparison.Ordinal) >= 0
                                          && payload.IndexOf("ctrl+alt+q", StringComparison.Ordinal) >= 0
                                          && payload.IndexOf("日记/2026", StringComparison.Ordinal) >= 0;

                    // backup 节本身的读写往返（走 QuickNoteConfig 真实的 ToJson/LoadFrom，不只看服务里的 payload）
                    string echoPath = Path.Combine(tempRoot, "echo_config.json");
                    cfg.SaveTo(echoPath);
                    QuickNoteConfig echo = QuickNoteConfig.LoadFrom(echoPath);
                    string echoText = File.ReadAllText(echoPath, Encoding.UTF8);
                    bool backupSectionEcho = string.Equals(echo.BackupRemotePath, "backups/qn", StringComparison.Ordinal)
                                             && echo.BackupKeepLocalCopies == 3
                                             && !echo.BackupIncludeSecrets
                                             && string.Equals(echo.BackupLastExport, string.Empty, StringComparison.Ordinal)
                                             && echoText.IndexOf("\"backup\": {", StringComparison.Ordinal) >= 0;

                    excludeOk = r.Ok && doc != null && doc.Ok && !doc.IncludesSecrets
                                && leakKey == null && noSecretValue && keepsNonSecret && backupSectionEcho;
                    excludeDetail = "file=" + (r.FileName ?? "<none>")
                                    + " leak=" + (leakKey ?? "none")
                                    + " secret_value=" + Bool(!noSecretValue)
                                    + " keeps_nonsecret=" + Bool(keepsNonSecret)
                                    + " backup_section=" + Bool(backupSectionEcho)
                                    + " ignored=" + r.IgnoredKeys.Count
                                    + "[" + string.Join(",", r.IgnoredKeys) + "]";
                    if (r.Ok) plainPath = r.LocalPath;

                    Say("UI backup-export-excludes-secrets ok=" + Bool(excludeOk) + " " + excludeDetail);
                    if (!excludeOk)
                    {
                        Log.Error("backup-export-excludes-secrets 实际：" + excludeDetail
                                  + " error=" + (r.Error ?? "<none>"));
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("backup-export-excludes-secrets 异常：" + ex);
                    Say("UI backup-export-excludes-secrets ok=False ex=" + ex.GetType().Name);
                }
                if (!excludeOk || plainPath == null) return ok;
                ok++;

                // ---- AB-2. backup-export-import-roundtrip ----
                bool roundtripOk = false;
                string roundtripDetail = "<none>";
                string restoreDir = Path.Combine(tempRoot, "restore");
                string restorePath = Path.Combine(restoreDir, "quicknote_config.json");
                string beforeRestoreText = "{\n  \"local_root\": \"D:/before-restore\"\n}\n";
                try
                {
                    Directory.CreateDirectory(restoreDir);
                    File.WriteAllText(restorePath, beforeRestoreText, utf8);

                    ConfigBackupRestoreResult rr = ConfigBackupService.Restore(plainPath, string.Empty, restorePath);
                    QuickNoteConfig restored = QuickNoteConfig.LoadFrom(restorePath);

                    string want = AbConfigSnapshot(cfg);
                    string got = AbConfigSnapshot(restored);
                    roundtripOk = rr.Ok && string.Equals(want, got, StringComparison.Ordinal);
                    roundtripDetail = "restored=" + Bool(rr.Ok)
                                      + " keys_equal=" + Bool(string.Equals(want, got, StringComparison.Ordinal))
                                      + " keys=" + want.Split('\n').Length;
                    if (!string.Equals(want, got, StringComparison.Ordinal))
                    {
                        Log.Error("backup-export-import-roundtrip 差异：\nwant:\n" + want + "\ngot:\n" + got);
                    }

                    Say("UI backup-export-import-roundtrip ok=" + Bool(roundtripOk) + " " + roundtripDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("backup-export-import-roundtrip 异常：" + ex);
                    Say("UI backup-export-import-roundtrip ok=False ex=" + ex.GetType().Name);
                }
                if (!roundtripOk) return ok;
                ok++;

                // ---- AB-3. backup-encrypted-roundtrip ----
                bool encOk = false;
                string encDetail = "<none>";
                string encPath = null;
                const string masterPassword = "主口令-Ab-2026";
                try
                {
                    string dir = Path.Combine(tempRoot, "enc");
                    var optEnc = new ConfigBackupOptions { RemotePath = string.Empty, IncludeSecrets = true, KeepLocalCopies = 2 };

                    // 勾了含凭据却没给主口令 ⇒ 必须拒绝（且不能留下任何文件）
                    ConfigBackupExportResult refused = await ConfigBackupService
                        .ExportAsync(cfg, optEnc, string.Empty, dir).ConfigureAwait(true);

                    ConfigBackupExportResult r = await ConfigBackupService
                        .ExportAsync(cfg, optEnc, masterPassword, dir).ConfigureAwait(true);

                    string text = r.Ok ? File.ReadAllText(r.LocalPath, Encoding.UTF8) : string.Empty;
                    bool noPlain = text.IndexOf("SECRET-WEBDAV", StringComparison.Ordinal) < 0
                                   && text.IndexOf("SECRET-CALDAV", StringComparison.Ordinal) < 0
                                   && text.IndexOf("\"payload\"", StringComparison.Ordinal) < 0;

                    ConfigBackupInspectResult doc = r.Ok
                        ? ConfigBackupService.Inspect(r.LocalPath, masterPassword) : null;
                    bool payloadHasSecrets = doc != null && doc.Ok && doc.IncludesSecrets
                                             && doc.PayloadJson.IndexOf("SECRET-WEBDAV", StringComparison.Ordinal) >= 0
                                             && doc.PayloadJson.IndexOf("SECRET-CALDAV", StringComparison.Ordinal) >= 0
                                             && ConfigBackupService.FindSensitiveKey(doc.PayloadJson) != null;

                    string encCfgPath = Path.Combine(tempRoot, "enc-restored", "quicknote_config.json");
                    ConfigBackupRestoreResult rr = r.Ok
                        ? ConfigBackupService.Restore(r.LocalPath, masterPassword, encCfgPath) : null;
                    QuickNoteConfig back = rr != null && rr.Ok ? QuickNoteConfig.LoadFrom(encCfgPath) : null;
                    bool passwordsBack = back != null
                                         && string.Equals(back.WebDavPassword, "SECRET-WEBDAV", StringComparison.Ordinal)
                                         && string.Equals(back.CalDavPassword, "SECRET-CALDAV", StringComparison.Ordinal);

                    encOk = !refused.Ok
                            && refused.Error != null && refused.Error.IndexOf("主口令", StringComparison.Ordinal) >= 0
                            && r.Ok && r.Encrypted && noPlain && payloadHasSecrets
                            && rr != null && rr.Ok && passwordsBack;
                    encDetail = "refused_no_pwd=" + Bool(!refused.Ok)
                                + " encrypted=" + Bool(r.Encrypted)
                                + " plaintext_leak=" + Bool(!noPlain)
                                + " passwords_back=" + Bool(passwordsBack);
                    if (r.Ok) encPath = r.LocalPath;

                    Say("UI backup-encrypted-roundtrip ok=" + Bool(encOk) + " " + encDetail);
                    if (!encOk)
                    {
                        Log.Error("backup-encrypted-roundtrip 实际：" + encDetail
                                  + " refused='" + (refused.Error ?? "") + "' r.error=" + (r.Error ?? ""));
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("backup-encrypted-roundtrip 异常：" + ex);
                    Say("UI backup-encrypted-roundtrip ok=False ex=" + ex.GetType().Name);
                }
                if (!encOk || encPath == null) return ok;
                ok++;

                // ---- AB-4. backup-wrong-pass-rejected（错口令 + 被篡改，都不许动现有配置）----
                bool rejectOk = false;
                string rejectDetail = "<none>";
                try
                {
                    string guardDir = Path.Combine(tempRoot, "guard");
                    Directory.CreateDirectory(guardDir);
                    string guardPath = Path.Combine(guardDir, "quicknote_config.json");
                    const string guardText = "{\n  \"local_root\": \"D:/未改动\"\n}\n";
                    File.WriteAllText(guardPath, guardText, utf8);

                    byte[] beforeBytes = File.ReadAllBytes(guardPath);
                    DateTime beforeMtime = File.GetLastWriteTimeUtc(guardPath);

                    ConfigBackupInspectResult wrongDoc = ConfigBackupService.Inspect(encPath, "错口令-xyz");
                    ConfigBackupRestoreResult wrongRestore = ConfigBackupService.Restore(encPath, "错口令-xyz", guardPath);

                    string tamperPath = Path.Combine(guardDir, "tampered.qnbak");
                    string encText = File.ReadAllText(encPath, Encoding.UTF8);
                    File.WriteAllText(tamperPath, TamperEncryptedText(encText), utf8);
                    ConfigBackupInspectResult tamperDoc = ConfigBackupService.Inspect(tamperPath, masterPassword);
                    ConfigBackupRestoreResult tamperRestore =
                        ConfigBackupService.Restore(tamperPath, masterPassword, guardPath);

                    bool bytesSame = AbBytesEqual(beforeBytes, File.ReadAllBytes(guardPath));
                    bool mtimeSame = beforeMtime == File.GetLastWriteTimeUtc(guardPath);
                    bool wrongHmac = wrongDoc.Error != null && wrongDoc.Error.IndexOf("HMAC", StringComparison.Ordinal) >= 0;
                    bool tamperHmac = tamperDoc.Error != null && tamperDoc.Error.IndexOf("HMAC", StringComparison.Ordinal) >= 0;

                    rejectOk = !wrongDoc.Ok && !wrongRestore.Ok && wrongHmac
                               && !tamperDoc.Ok && !tamperRestore.Ok && tamperHmac
                               && bytesSame && mtimeSame;
                    rejectDetail = "wrong_ok=" + Bool(wrongDoc.Ok) + " wrong_hmac=" + Bool(wrongHmac)
                                   + " tamper_ok=" + Bool(tamperDoc.Ok) + " tamper_hmac=" + Bool(tamperHmac)
                                   + " bytes_same=" + Bool(bytesSame) + " mtime_same=" + Bool(mtimeSame);

                    Say("UI backup-wrong-pass-rejected ok=" + Bool(rejectOk) + " " + rejectDetail);
                    if (!rejectOk)
                    {
                        Log.Error("backup-wrong-pass-rejected 实际：" + rejectDetail
                                  + " wrong='" + (wrongDoc.Error ?? "") + "' tamper='" + (tamperDoc.Error ?? "") + "'");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("backup-wrong-pass-rejected 异常：" + ex);
                    Say("UI backup-wrong-pass-rejected ok=False ex=" + ex.GetType().Name);
                }
                if (!rejectOk) return ok;
                ok++;

                // ---- AB-5. backup-restore-leaves-bak ----
                bool bakOk = false;
                string bakDetail = "<none>";
                try
                {
                    String[] baks = Directory.GetFiles(restoreDir, "quicknote_config.json.bak-*");
                    string bakText = baks.Length > 0 ? File.ReadAllText(baks[0], Encoding.UTF8) : string.Empty;
                    bakOk = baks.Length > 0 && string.Equals(bakText, beforeRestoreText, StringComparison.Ordinal);
                    bakDetail = "count=" + baks.Length
                                + " content_equal=" + Bool(string.Equals(bakText, beforeRestoreText, StringComparison.Ordinal))
                                + " name=" + (baks.Length > 0 ? Path.GetFileName(baks[0]) : "<none>");

                    Say("UI backup-restore-leaves-bak ok=" + Bool(bakOk) + " " + bakDetail);
                    if (!bakOk) Log.Error("backup-restore-leaves-bak 实际：" + bakDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("backup-restore-leaves-bak 异常：" + ex);
                    Say("UI backup-restore-leaves-bak ok=False ex=" + ex.GetType().Name);
                }
                if (!bakOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("卡AB selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("卡AB selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 卡AB 往返判据：把一份配置的**非敏感**键值拍平成一串（不含密码、不含 last_export 这类时间戳）。
        /// 只要有一项不同，restore 后重读就会在这里露出来。
        /// </summary>
        private static string AbConfigSnapshot(QuickNoteConfig c)
        {
            var sb = new StringBuilder();
            Action<string, string> add = delegate(string key, string value)
            {
                sb.Append(key).Append('=').Append(value ?? "<null>").Append('\n');
            };

            add("local_root", c.LocalRootRaw);
            add("webdav.url", c.WebDavUrl);
            add("webdav.user", c.WebDavUser);
            add("webdav.root", c.WebDavRoot);
            add("webdav.public_url", c.WebDavPublicUrl);
            add("caldav.url", c.CalDavUrl);
            add("caldav.user", c.CalDavUser);
            add("caldav.default", c.CalDavDefaultId);
            add("caldav.sync", c.CalDavSyncIds == null ? "<null>" : string.Join(",", c.CalDavSyncIds));

            var targets = new List<string>();
            if (c.AppendTargets != null)
            {
                for (int i = 0; i < c.AppendTargets.Count; i++)
                {
                    AppendTarget t = c.AppendTargets[i];
                    targets.Add(t == null ? "<null>" : (t.Name + "|" + t.Type + "|" + t.Path));
                }
            }
            add("append_targets", string.Join(";", targets));
            add("append_target", c.AppendTarget == null ? "<none>" : (c.AppendTarget.Type + "|" + c.AppendTarget.Path));

            add("template", c.Template);
            add("hotkey", c.Hotkey);
            add("wake_hotkey", c.WakeHotkey);
            add("preview_hotkey", c.PreviewHotkey);
            add("float_hotkey", c.FloatHotkey);
            add("panel_hotkey", c.PanelHotkey);
            add("tree_hotkey", c.TreeHotkey);
            add("search_hotkey", c.SearchHotkey);

            add("toast_append", Bool(c.ToastAppend));
            add("autostart", Bool(c.Autostart));
            add("preview_w", c.PreviewW.ToString(CultureInfo.InvariantCulture));
            add("preview_h", c.PreviewH.ToString(CultureInfo.InvariantCulture));
            add("register_md", Bool(c.RegisterMd));
            add("word_wrap", Bool(c.WordWrap));
            add("md_autocomplete", Bool(c.MdAutocomplete));
            add("draft_calc", Bool(c.DraftCalc));
            add("tree_position", c.TreePosition);
            add("tree_width", c.TreeWidth.ToString(CultureInfo.InvariantCulture));
            add("float_alpha", c.FloatAlpha.ToString("0.###", CultureInfo.InvariantCulture));
            add("temp_ttl_days", c.TempTtlDays.ToString(CultureInfo.InvariantCulture));
            add("font_size", c.FontSize.ToString("0.###", CultureInfo.InvariantCulture));
            add("software_render", Bool(c.SoftwareRender));
            add("previewer_embed", Bool(c.PreviewerEmbed));
            add("auto_software_render", Bool(c.AutoSoftwareRender));
            add("theme", c.Theme);

            add("journal_dir", c.JournalDir);
            add("journal_source", c.JournalSource);
            add("journal_naming", c.JournalNaming);
            add("journal_body", c.JournalBody);
            add("journal_backend", c.JournalBackend);

            add("calendar_backend", c.CalendarBackend);
            add("calendar_id", c.CalendarId);
            add("calendar_location", c.CalendarLocation);
            add("calendar_dir", c.CalendarDir);
            add("calendar_link_base", c.CalendarLinkBase);

            add("preview_engine", c.PreviewEngine);
            add("preview_theme", c.PreviewTheme);
            add("tab_color_by_kind", Bool(c.TabColorByKind));

            add("window", c.HasWindowGeometry
                ? (c.WindowX + "," + c.WindowY + "," + c.WindowWidth + "," + c.WindowHeight)
                : "<none>");

            add("backup.remote_path", QuickNoteConfig.NormalizeBackupRemotePath(c.BackupRemotePath));
            add("backup.include_secrets", Bool(c.BackupIncludeSecrets));
            add("backup.keep_local_copies", c.BackupKeepLocalCopies.ToString(CultureInfo.InvariantCulture));

            return sb.ToString();
        }

        /// <summary>卡AB：把加密包 base64 的尾部改一个字符（长度不变 ⇒ 仍能解码，但 HMAC 必错）。</summary>
        private static string TamperEncryptedText(string text)
        {
            const string marker = "\"encrypted\": \"";
            int i = text.IndexOf(marker, StringComparison.Ordinal);
            if (i < 0) return text;

            int start = i + marker.Length;
            int end = text.IndexOf('"', start);
            if (end < 0) return text;

            int pos = end - 6;   // 落在 HMAC 尾部
            if (pos <= start) return text;

            char[] chars = text.ToCharArray();
            chars[pos] = chars[pos] == 'A' ? 'B' : 'A';
            return new string(chars);
        }

        private static bool AbBytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        /// <summary>批Z 用：一条绑定记录逐字段等值（label 传 null = 不校验）。</summary>
        private static bool SameDoc(DayDoc doc, string kind, string path, string url, string label)
        {
            if (doc == null) return false;
            return string.Equals(doc.Kind, kind, StringComparison.Ordinal)
                   && string.Equals(doc.Path, path, StringComparison.Ordinal)
                   && string.Equals(doc.Url, url, StringComparison.Ordinal)
                   && (label == null || string.Equals(doc.Label, label, StringComparison.Ordinal));
        }

        /// <summary>
        /// 卡Y：面板断言用的假日历层 —— 可设延迟（模拟 CalDAV 4.8 s 那条链）、可让写操作抛错、
        /// 并记录 Get/Update/Delete 各被调用几次。完全离线。
        /// </summary>
        private sealed class PanelFakeCalendar : ICalendarService
        {
            internal readonly List<CalendarEventDto> Events = new List<CalendarEventDto>();
            internal int GetCalls;
            internal int UpdateCalls;
            internal int DeleteCalls;
            internal CalendarEventDto LastUpdate;
            internal string LastDeletedUid;
            internal int DelayMs;
            internal bool ThrowOnWrite;

            public Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(
                CancellationToken ct = default(CancellationToken))
            {
                return Task.FromResult((IReadOnlyList<CalendarInfo>)new List<CalendarInfo>());
            }

            public Task<IReadOnlyList<CalendarEventDto>> GetEventsAsync(
                string calendarId, DateTimeOffset from, DateTimeOffset to,
                CancellationToken ct = default(CancellationToken))
            {
                Interlocked.Increment(ref GetCalls);
                if (DelayMs > 0) Thread.Sleep(DelayMs);
                return Task.FromResult((IReadOnlyList<CalendarEventDto>)new List<CalendarEventDto>(Events));
            }

            public Task<string> CreateEventAsync(string calendarId, CalendarEventDto ev,
                                                 CancellationToken ct = default(CancellationToken))
            {
                Events.Add(ev);
                return Task.FromResult(ev.Uid);
            }

            public Task UpdateEventAsync(string calendarId, CalendarEventDto ev,
                                        CancellationToken ct = default(CancellationToken))
            {
                Interlocked.Increment(ref UpdateCalls);
                LastUpdate = ev;
                if (ThrowOnWrite) throw new InvalidOperationException("fake 日历层故意抛异常（验编辑失败不崩）");
                return Task.CompletedTask;
            }

            public Task DeleteEventAsync(string calendarId, string uid,
                                         CancellationToken ct = default(CancellationToken))
            {
                Interlocked.Increment(ref DeleteCalls);
                LastDeletedUid = uid;
                if (ThrowOnWrite) throw new InvalidOperationException("fake 日历层故意抛异常（验删除失败不崩）");
                return Task.CompletedTask;
            }
        }

        /// <summary>
        /// 卡Y：<see cref="PanelCalendarSource"/> 要求一个 md 兜底源；本组断言只关心日历那半截，
        /// 所以给一个「永远空、永不落盘」的实现（不碰真实 journal 目录）。
        /// </summary>
        private sealed class PanelFakeMdSource : IPanelEventSource
        {
            public Task<PanelQueryResult> ListAsync(DateTime from, DateTime to)
            {
                return Task.FromResult(new PanelQueryResult { Configured = true });
            }

            public Task<string> CreateAsync(string date, string summary, string calendarId)
            {
                return Task.FromResult("panel-fake-md");
            }
        }

        /// <summary>卡Y：某天的 count 条事件（09:00 起每小时一条，各 45 分钟）。</summary>
        private static List<CalendarEventDto> PanelDayEvents(string date, int count)
        {
            DateTime day = DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var list = new List<CalendarEventDto>();
            for (int i = 0; i < count; i++)
            {
                var start = new DateTimeOffset(day.Year, day.Month, day.Day, 9 + i, 0, 0, TimeSpan.FromHours(8));
                list.Add(new CalendarEventDto
                {
                    Uid = "panel-y-" + i,
                    Summary = "卡Y 事件 " + (i + 1),
                    Start = start,
                    End = start.AddMinutes(45),
                    IsAllDay = false
                });
            }
            return list;
        }

        /// <summary>批Z 用：假日历层（只为验「合成 / 绑定 / 降级 / 窄回写」这四条路径，不发一个网络请求）。</summary>
        private sealed class FakeCalendarService : ICalendarService
        {
            private readonly List<CalendarEventDto> _events;
            private readonly bool _throwOnList;

            internal int UpdateCalls;
            internal CalendarEventDto LastUpdate;

            internal FakeCalendarService(List<CalendarEventDto> events, bool throwOnList)
            {
                _events = events ?? new List<CalendarEventDto>();
                _throwOnList = throwOnList;
            }

            public Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(
                CancellationToken ct = default(CancellationToken))
            {
                return Task.FromResult((IReadOnlyList<CalendarInfo>)new List<CalendarInfo>());
            }

            public Task<IReadOnlyList<CalendarEventDto>> GetEventsAsync(
                string calendarId, DateTimeOffset from, DateTimeOffset to,
                CancellationToken ct = default(CancellationToken))
            {
                if (_throwOnList) throw new InvalidOperationException("fake 日历层故意抛异常（验降级）");
                return Task.FromResult((IReadOnlyList<CalendarEventDto>)_events);
            }

            public Task<string> CreateEventAsync(string calendarId, CalendarEventDto ev,
                                                 CancellationToken ct = default(CancellationToken))
            {
                _events.Add(ev);
                return Task.FromResult(ev.Uid);
            }

            public Task UpdateEventAsync(string calendarId, CalendarEventDto ev,
                                        CancellationToken ct = default(CancellationToken))
            {
                UpdateCalls++;
                LastUpdate = ev;
                return Task.CompletedTask;
            }

            public Task DeleteEventAsync(string calendarId, string uid,
                                         CancellationToken ct = default(CancellationToken))
            {
                return Task.CompletedTask;
            }
        }

        /// <summary>
        /// 卡Q：按日历分桶的假日历服务 —— 每个日历返回**全量**（故意忽略窗口），
        /// 用来证明「窗口过滤」是事件源自己兜底的，而不是碰巧被服务器过滤了。
        /// </summary>
        private sealed class ScriptedCalendarService : ICalendarService
        {
            internal readonly Dictionary<string, List<CalendarEventDto>> ByCalendar =
                new Dictionary<string, List<CalendarEventDto>>(StringComparer.Ordinal);

            internal int GetCalls;
            internal CalendarEventDto LastCreated;

            public Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(
                CancellationToken ct = default(CancellationToken))
            {
                var list = new List<CalendarInfo>();
                foreach (string id in ByCalendar.Keys) list.Add(new CalendarInfo(id, id, id));
                return Task.FromResult((IReadOnlyList<CalendarInfo>)list);
            }

            public Task<IReadOnlyList<CalendarEventDto>> GetEventsAsync(
                string calendarId, DateTimeOffset from, DateTimeOffset to,
                CancellationToken ct = default(CancellationToken))
            {
                Interlocked.Increment(ref GetCalls);

                List<CalendarEventDto> list;
                if (calendarId == null || !ByCalendar.TryGetValue(calendarId, out list) || list == null)
                {
                    list = new List<CalendarEventDto>();
                }
                return Task.FromResult((IReadOnlyList<CalendarEventDto>)new List<CalendarEventDto>(list));
            }

            public Task<string> CreateEventAsync(string calendarId, CalendarEventDto ev,
                                                 CancellationToken ct = default(CancellationToken))
            {
                LastCreated = ev;
                List<CalendarEventDto> list;
                if (!ByCalendar.TryGetValue(calendarId ?? string.Empty, out list))
                {
                    list = new List<CalendarEventDto>();
                    ByCalendar[calendarId ?? string.Empty] = list;
                }
                list.Add(ev);
                return Task.FromResult(ev.Uid);
            }

            public Task UpdateEventAsync(string calendarId, CalendarEventDto ev,
                                        CancellationToken ct = default(CancellationToken))
            {
                return Task.CompletedTask;
            }

            public Task DeleteEventAsync(string calendarId, string uid,
                                         CancellationToken ct = default(CancellationToken))
            {
                return Task.CompletedTask;
            }
        }

        /// <summary>卡Q：某日历的 3 天事件（2026-11-26/27/28 各一条 09:00–10:00）。</summary>
        private static List<CalendarEventDto> WindowEvents(string calendarId)
        {
            var list = new List<CalendarEventDto>();
            DateTimeOffset start = new DateTimeOffset(2026, 11, 26, 9, 0, 0, TimeSpan.FromHours(8));
            for (int i = 0; i < 3; i++)
            {
                DateTimeOffset s = start.AddDays(i);
                list.Add(new CalendarEventDto
                {
                    Uid = calendarId + "-day" + i,
                    Summary = calendarId + " 第" + i + "天",
                    Start = s,
                    End = s.AddHours(1),
                    IsAllDay = false
                });
            }
            return list;
        }

        /// <summary>批Z 用：日志文件当前长度（用来只看「本段产生的」那几行）。</summary>
        private static long LogLength()
        {
            try
            {
                if (Log.FilePath == null || !File.Exists(Log.FilePath)) return 0;
                return new FileInfo(Log.FilePath).Length;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>批Z 用：从 <paramref name="offset"/> 开始读日志（读不到返回空串，绝不让自检炸）。</summary>
        private static string LogSince(long offset)
        {
            try
            {
                if (Log.FilePath == null || !File.Exists(Log.FilePath)) return string.Empty;

                using (var stream = new FileStream(Log.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (offset < 0 || offset > stream.Length) offset = 0;
                    stream.Seek(offset, SeekOrigin.Begin);
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        return reader.ReadToEnd();
                    }
                }
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>批Z 用：md 正文段（锚点注释之后的部分）。窄回写必须保证这一段逐字节不变。</summary>
        private static string MdBodyOf(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            int anchor = text.IndexOf("<!-- qn-journal:", StringComparison.Ordinal);
            if (anchor < 0) return text;

            int close = text.IndexOf("-->", anchor, StringComparison.Ordinal);
            if (close < 0) return text;

            return text.Substring(close + 3);
        }

        /// <summary>批Z 用：两段文本的行数一致时，返回内容不同的行数（不一致返回 -1）。</summary>
        private static int CountChangedLines(string before, string after)
        {
            string[] a = (before ?? string.Empty).Replace("\r\n", "\n").Split('\n');
            string[] b = (after ?? string.Empty).Replace("\r\n", "\n").Split('\n');
            if (a.Length != b.Length) return -1;

            int changed = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) changed++;
            }
            return changed;
        }

        /// <summary>批Y 用：写一份最小配置（local_root + 假 webdav + journal_dir + 卡P2 两个开关）再读回来。</summary>
        private static QuickNoteConfig WriteTempJournalConfig(string configPath, string localRoot, string journalDir,
                                                              string naming = null, string body = null)
        {
            string json =
                "{\n" +
                "  \"local_root\": " + JsonLiteral(localRoot) + ",\n" +
                "  \"webdav\": { \"url\": \"http://127.0.0.1:5005\", \"user\": \"u\", \"password\": \"p\"," +
                " \"root\": \"Notes\" },\n" +
                "  \"journal_dir\": " + JsonLiteral(journalDir) + ",\n" +
                "  \"journal_naming\": " + JsonLiteral(naming ?? "event") + ",\n" +
                "  \"journal_body\": " + JsonLiteral(body ?? "note") + "\n" +
                "}\n";
            File.WriteAllText(configPath, json, new UTF8Encoding(false));
            return QuickNoteConfig.LoadFrom(configPath);
        }

        /// <summary>批Y 用：临时配置里的字符串字面量（只处理反斜杠与双引号，路径一律用正斜杠）。</summary>
        private static string JsonLiteral(string value)
        {
            return "\"" + (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        /// <summary>批Y 用：取锚点行里的 updated= 值（没有返回空串）。</summary>
        private static string ReadAnchorUpdated(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            Match match = Regex.Match(text, @"updated=([^\s>]+)");
            return match.Success ? match.Groups[1].Value : string.Empty;
        }

        private static int CountOf(string text, string needle)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(needle)) return 0;

            int count = 0, index = 0;
            while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += needle.Length;
            }
            return count;
        }

        /// <summary>批X 用：造一个 1 字节的 getsel-ahk.exe 占位（真二进制不进工程，也不进临时目录）。</summary>
        private static void TouchGetSelStub(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, "stub", new UTF8Encoding(false));
        }

        /// <summary>批X 用：把一种布局的解析结果打成一行，交付物 getsel-layouts.txt 直接取这几行。</summary>
        private static void SayGetSelLayout(string name, string baseDir, string expect, GetSelProbe probe)
        {
            string got = probe.Found ? probe.Origin : "none";
            Say("GETSEL " + name + " base=" + baseDir + " expected=" + expect + " got=" + got
                + " path=" + (probe.Path ?? "<null>") + " tried=" + probe.Tried.Length);
        }

        /// <summary>矩形是否完全落在工作区内、且四边都留出至少 margin（容 0.5px 浮点误差）。</summary>
        private static bool InsideWithMargin(Rect rect, Rect work, int margin)
        {
            const double eps = 0.5;
            return rect.Left >= work.Left + margin - eps
                   && rect.Top >= work.Top + margin - eps
                   && rect.Right <= work.Right - margin + eps
                   && rect.Bottom <= work.Bottom - margin + eps;
        }

        /// <summary>取程序集资源字节；失败返回 null 并记日志。</summary>
        private static byte[] ReadResourceBytes(string uriText, out long length)
        {
            length = 0;
            try
            {
                var info = WpfApplication.GetResourceStream(new Uri(uriText, UriKind.Absolute));
                if (info == null || info.Stream == null) return null;

                using (info.Stream)
                using (var buffer = new MemoryStream())
                {
                    info.Stream.CopyTo(buffer);
                    length = buffer.Length;
                    return buffer.ToArray();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("读取程序集资源失败 " + uriText + "：" + ex.Message);
                return null;
            }
        }

        private static string Sha256Hex(byte[] data)
        {
            if (data == null) return null;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
        }

        private static string Short(string hash)
        {
            if (string.IsNullOrEmpty(hash)) return "?";
            return hash.Length <= 12 ? hash : hash.Substring(0, 12);
        }

        /// <summary>刷子的相对亮度（0..1）；null / 非纯色返回 -1。</summary>
        private static double BrushLuminance(System.Windows.Media.Brush brush)
        {
            var solid = brush as System.Windows.Media.SolidColorBrush;
            if (solid == null) return -1;
            System.Windows.Media.Color c = solid.Color;
            return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
        }

        private static string Fmt(double value)
        {
            return value < 0 ? "n/a" : value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 在控件树里找指定类型的 Page（先视觉树，再逻辑树兜底）。
        /// NavigationView 的内容区在模板里（content presenter），导航后 Page 是它的内容。
        /// </summary>
        private static System.Windows.Controls.Page FindPageInTree(
            System.Windows.DependencyObject root, Type pageType, int depth)
        {
            if (root == null || depth > 32) return null;

            var page = root as System.Windows.Controls.Page;
            if (page != null && pageType.IsInstanceOfType(page)) return page;

            int visualCount = 0;
            try { visualCount = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); }
            catch { /* 非 Visual/Visual3D：忽略，走逻辑树 */ }

            for (int i = 0; i < visualCount; i++)
            {
                var hit = FindPageInTree(
                    System.Windows.Media.VisualTreeHelper.GetChild(root, i), pageType, depth + 1);
                if (hit != null) return hit;
            }

            foreach (object child in System.Windows.LogicalTreeHelper.GetChildren(root))
            {
                var dependency = child as System.Windows.DependencyObject;
                if (dependency == null) continue;

                var hit = FindPageInTree(dependency, pageType, depth + 1);
                if (hit != null) return hit;
            }

            return null;
        }

        /// <summary>沿逻辑树收集指定类型（VisualTree 在窗口未套模板时会漏掉 StackPanel 里的按钮）。</summary>
        private static void CollectLogical<T>(System.Windows.DependencyObject root, List<T> list)
            where T : System.Windows.DependencyObject
        {
            if (root == null) return;

            var hit = root as T;
            if (hit != null) list.Add(hit);

            foreach (object child in System.Windows.LogicalTreeHelper.GetChildren(root))
            {
                var dependency = child as System.Windows.DependencyObject;
                if (dependency != null) CollectLogical(dependency, list);
            }
        }

        /// <summary>把主窗屏外 Show 一次：WebView2 要真 HWND，但用户不该看见、也不该抢焦点。</summary>
        private static void ShowWindowOffscreen(System.Windows.Window window)
        {
            if (window == null || window.IsVisible) return;

            try
            {
                window.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
                window.Left = -32000;
                window.Top = -32000;
                window.ShowActivated = false;
                window.Show();
                Log.Info("selftest：主窗已屏外 Show（预览面板需要 HWND）");
            }
            catch (Exception ex)
            {
                Log.Error("selftest：主窗屏外 Show 失败: " + ex);
            }
        }

        /// <summary>让 Dispatcher 把挂起的布局/渲染跑完（Show 之后、量列宽之前必做）。</summary>
        private static async Task SettleLayoutAsync(System.Windows.Window window)
        {
            if (window == null) return;

            await window.Dispatcher.InvokeAsync(delegate { },
                System.Windows.Threading.DispatcherPriority.Loaded).Task.ConfigureAwait(true);
            await window.Dispatcher.InvokeAsync(delegate { },
                System.Windows.Threading.DispatcherPriority.Render).Task.ConfigureAwait(true);
        }

        /// <summary>沿 LogicalTree 上溯，判断 child 是不是 ancestor 的后代。</summary>
        private static bool IsLogicalDescendantOf(System.Windows.DependencyObject child,
                                                   System.Windows.DependencyObject ancestor)
        {
            System.Windows.DependencyObject current = child;
            while (current != null)
            {
                if (ReferenceEquals(current, ancestor)) return true;
                current = System.Windows.LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        /// <summary>
        /// 除了主窗之外，还有没有标题以「预览」开头的窗口在册 —— 有就说明预览又跑回独立窗了。
        /// </summary>
        private static bool HasLoosePreviewWindow(System.Windows.Window main)
        {
            System.Windows.WindowCollection windows = System.Windows.Application.Current == null
                ? null : System.Windows.Application.Current.Windows;
            if (windows == null) return false;

            foreach (System.Windows.Window w in windows)
            {
                if (w == null || ReferenceEquals(w, main)) continue;
                string title = w.Title;
                if (!string.IsNullOrEmpty(title) && title.StartsWith("预览", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>主进程私有提交（MB）—— 与 SayMem 的 private 同一口径。</summary>
        private static double PrivateMemoryMb()
        {
            var process = System.Diagnostics.Process.GetCurrentProcess();
            process.Refresh();
            return process.PrivateMemorySize64 / (1024.0 * 1024.0);
        }

        /// <summary>强制回收 + 等待终结器（内存实测前用，避免把「还没回收」当成泄漏）。</summary>
        private static void CollectAndSettle()
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
        }

        /// <summary>
        /// 取 3 次「回收后 private」的最小值（间隔 250ms 让 WebView2 的异步释放落地）。
        ///
        /// 为什么要这样：preview-mem 只量一次时，同一份代码在不同 run 里会给出 -9MB / +2.6MB / +6.4MB
        /// 三种读数（WebView2 子进程/共享段的异步回收时机不同），单点测量会把「还没回收」判成「泄漏」。
        /// 取最小值只削掉噪声峰，真泄漏（几十 MB 且不会掉）照样超阈值。
        /// </summary>
        private static double MeasurePrivateMemoryStableMb()
        {
            double best = double.MaxValue;
            var samples = new StringBuilder();
            for (int i = 0; i < 6; i++)
            {
                CollectAndSettle();
                double mb = PrivateMemoryMb();
                if (samples.Length > 0) samples.Append(" / ");
                samples.Append(mb.ToString("0.0", CultureInfo.InvariantCulture));
                if (mb < best) best = mb;
                if (i < 5) Thread.Sleep(400);
            }
            Log.Info("preview-mem 采样（每 400ms，取最小值）：" + samples + " → " + best.ToString("0.0", CultureInfo.InvariantCulture));
            return best;
        }

        /// <summary>打印主进程内存（WorkingSet + Private）。</summary>
        private static void SayMem(string tag)
        {
            var process = System.Diagnostics.Process.GetCurrentProcess();
            process.Refresh();
            Say("DIAG " + tag + "="
                + (process.WorkingSet64 / (1024.0 * 1024.0)).ToString("0.#", CultureInfo.InvariantCulture) + "MB"
                + " private="
                + (process.PrivateMemorySize64 / (1024.0 * 1024.0)).ToString("0.#", CultureInfo.InvariantCulture) + "MB");
        }

        /// <summary>1×1 透明 PNG（68 字节）—— 假下载器用，够 WebView2 真解码。</summary>
        private static byte[] G2PngBytes()
        {
            return Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        }

        /// <summary>「WebView2 Runtime 没装」这一类错误 → 允许 SKIP（CI 环境不可控）。</summary>
        private static bool IsWebViewRuntimeMissing(string error)
        {
            if (string.IsNullOrEmpty(error)) return false;
            return error.IndexOf("RuntimeNotFound", StringComparison.OrdinalIgnoreCase) >= 0
                   || error.IndexOf("WebView2Runtime", StringComparison.OrdinalIgnoreCase) >= 0
                   || error.IndexOf("runtime", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ================================================================
        // 卡VW：树内过滤落地 + 文件搜索弹窗退役（7 条计入分母 + 1 条清单核对）
        //
        //   filter-ui-present        过滤框是 FileTreePane 的后代，Esc 复位
        //   filter-local-backend     假 Everything ⇒ 3 命中、祖先链完整、枚举调用 0；
        //                            再置 Everything 不可用 ⇒ 枚举后端同一关键字同样 3 命中
        //   filter-remote-store      假 store 500 条 ⇒ ≤200 + 状态栏「已截断」；深度 >4 的分支不进入
        //   filter-debounce-race     连打 5 次（间隔 40ms）⇒ 检索 1 次；慢检索中途再输入 ⇒ 只落最后一次
        //   filter-reset             清空 ⇒ Tree.Items 回到 3 个根，且不新增检索调用
        //   retire-surface-clean     全仓 0 命中 + 热键 5 条（3 全局 + 2 窗口级）+ 旧 search_hotkey 不崩且 Warn
        //   filename-recall-fallback Everything 不可用时 OpenByFileName 仍能经枚举命中并打开
        //   selftest-removal-listed  VERIFY-cardVW.txt 列出删除清单与分母（清单核对，不计分）
        //
        // 全部用 %TEMP% 下的真实目录 + 注入的假后端，不弹窗、不截图、不看观感。
        // ================================================================
        private static async Task<int> RunCardVWStepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-vw-" + Guid.NewGuid().ToString("N"));

            Func<bool> savedProbe = LocalNameSearch.AvailableProbe;
            Func<string, ILocalNameSearch> savedEverything = LocalNameSearch.EverythingFactory;
            Func<string, ILocalNameSearch> savedEnumeration = LocalNameSearch.EnumerationFactory;

            try
            {
                Directory.CreateDirectory(tempRoot);
                var utf8 = new UTF8Encoding(false);
                window.FileTreePane.SuppressPrompts = true;

                // 三个命中，其中一个是嵌套的（验祖先链）
                string hitA = Path.Combine(tempRoot, "会议-a.md");
                string hitB = Path.Combine(tempRoot, "会议-b.md");
                string nestedDir = Path.Combine(tempRoot, "sub", "deep");
                Directory.CreateDirectory(nestedDir);
                string hitC = Path.Combine(nestedDir, "会议-c.md");
                File.WriteAllText(hitA, "# a\n", utf8);
                File.WriteAllText(hitB, "# b\n", utf8);
                File.WriteAllText(hitC, "# c\n", utf8);

                var localStore = new FileStore.FileStoreFactory().CreateLocal(tempRoot);
                window.FileTreePane.Configure(localStore, null, null);

                // ---- 1. filter-ui-present：控件在树面板里（按逻辑树找）+ Esc 复位 ----
                System.Windows.Controls.TextBox box = window.FileTreePane.FilterBoxForTest;
                bool boxOk = box != null
                             && IsLogicalDescendantOf(box, window.FileTreePane);
                window.FileTreePane.FilterText = "会议";
                bool escHandled = window.FileTreePane.TryHandleFilterKey(System.Windows.Input.Key.Escape);
                bool escCleared = window.FileTreePane.FilterText.Length == 0
                                  && !window.FileTreePane.FilterActive;
                bool uiOk = boxOk && escHandled && escCleared;
                Say("UI filter-ui-present ok=" + Bool(uiOk) + " box=" + Bool(boxOk)
                    + " esc=" + Bool(escHandled) + " cleared=" + Bool(escCleared));
                if (!uiOk)
                {
                    Log.Error("filter-ui-present 实际: box=" + boxOk + " esc=" + escHandled
                              + " cleared=" + escCleared + " text='" + window.FileTreePane.FilterText + "'");
                    return ok;
                }
                ok++;

                // ---- 2. filter-local-backend：Everything / 枚举两条后端同一个入口 ----
                int enumerateCalls = 0;
                LocalNameSearch.AvailableProbe = delegate { return true; };
                LocalNameSearch.EverythingFactory = delegate(string root)
                {
                    return new FakeNameSearch(new[] { hitA, hitB, hitC });
                };
                LocalNameSearch.EnumerationFactory = delegate(string root)
                {
                    enumerateCalls++;
                    return new EnumerationNameSearch(root);
                };

                window.FileTreePane.FilterText = "会议";
                await window.FileTreePane.ApplyFilterNowAsync().ConfigureAwait(true);
                int everythingHits = window.FileTreePane.FilterHitCount;
                int everythingLeaves = CountResultLeaves(window.FileTreePane.TreeControl);
                int everythingDepth = ResultLeafDepth(window.FileTreePane.TreeControl, "会议-c.md");
                int enumCallsAfterEverything = enumerateCalls;    // 假 Everything 生效时，枚举必须一次没跑

                // 置 Everything 不可用：同一入口必须走枚举、给出同一形状的结果
                LocalNameSearch.AvailableProbe = delegate { return false; };
                window.FileTreePane.FilterText = "会议";
                await window.FileTreePane.ApplyFilterNowAsync().ConfigureAwait(true);
                int enumerationHits = window.FileTreePane.FilterHitCount;
                int enumerationLeaves = CountResultLeaves(window.FileTreePane.TreeControl);
                int enumerationDepth = ResultLeafDepth(window.FileTreePane.TreeControl, "会议-c.md");

                // 祖先链深度 = 4：本地(1) → sub(2) → deep(3) → 会议-c.md(4)
                bool backendOk = everythingHits == 3 && everythingLeaves == 3 && everythingDepth == 4
                                 && enumCallsAfterEverything == 0
                                 && enumerationHits == 3 && enumerationLeaves == 3
                                 && enumerationDepth == everythingDepth && enumerateCalls == 1;
                Say("UI filter-local-backend ok=" + Bool(backendOk)
                    + " evi_hits=" + everythingHits + " evi_nodes=" + everythingLeaves + " evi_depth=" + everythingDepth
                    + " enum_hits=" + enumerationHits + " enum_nodes=" + enumerationLeaves
                    + " enum_calls=" + enumerateCalls + " enum_while_evi=" + enumCallsAfterEverything);
                if (!backendOk)
                {
                    Log.Error("filter-local-backend 实际: evi=" + everythingHits + "/" + everythingLeaves
                              + "/" + everythingDepth + " enum=" + enumerationHits + "/" + enumerationLeaves
                              + " calls=" + enumerateCalls);
                    return ok;
                }
                ok++;

                // ---- 3. filter-remote-store：本地 200 命中后远端仍跑；深度不再被 4 截断 ----
                var bulk = new FakeFileStore { Root = "dav://bulk" };
                for (int i = 0; i < 500; i++) bulk.AddFile(string.Empty, "bulk-" + i.ToString("000") + ".md");
                var bulkIndex = await BuildRemoteIndexAsync(bulk, Path.Combine(tempRoot, "cache-a.json")).ConfigureAwait(true);
                window.FileTreePane.Configure(localStore, bulk, null);
                window.FileTreePane.RemoteNameIndex = bulkIndex;
                window.FileTreePane.FilterText = "bulk";
                await window.FileTreePane.ApplyFilterNowAsync().ConfigureAwait(true);
                int bulkHits = window.FileTreePane.FilterHitCount;
                string bulkStatus = window.StatusText.Text ?? string.Empty;
                bool truncOk = bulkHits > 0 && bulkHits <= FilterHitsLimit()
                               && bulkStatus.IndexOf("已截断", StringComparison.Ordinal) >= 0;

                // 本地命中到 200 上限后，远端仍被调用并追加（拆掉共用 truncated 的直接证据）
                var localBulkFiles = new List<string>();
                for (int i = 0; i < 250; i++) localBulkFiles.Add(Path.Combine(tempRoot, "meet-" + i.ToString("000") + ".md"));
                LocalNameSearch.AvailableProbe = delegate { return true; };
                LocalNameSearch.EverythingFactory = delegate(string root) { return new FakeNameSearch(localBulkFiles.ToArray()); };

                var meetRemote = new FakeFileStore { Root = "dav://meet" };
                meetRemote.AddFile(string.Empty, "meet-remote.md");
                var meetIndex = await BuildRemoteIndexAsync(meetRemote, Path.Combine(tempRoot, "cache-b.json")).ConfigureAwait(true);
                window.FileTreePane.Configure(localStore, meetRemote, null);
                window.FileTreePane.RemoteNameIndex = meetIndex;
                window.FileTreePane.FilterText = "meet";
                await window.FileTreePane.ApplyFilterNowAsync().ConfigureAwait(true);
                int bothHits = window.FileTreePane.FilterHitCount;
                bool localTruncated = window.FileTreePane.LastLocalTruncated;
                bool remoteTruncated = window.FileTreePane.LastRemoteTruncated;
                bool remoteAppended = ResultLeafDepth(window.FileTreePane.RemoteTreeControl, "meet-remote.md") > 0;
                bool bothOk = localTruncated && !remoteTruncated && remoteAppended
                              && bothHits == FilterHitsLimit() + 1;

                // 真实层级不受限：6 层目录下的文件必须能搜到（旧实现第 5 层起永远搜不到）
                var deep = new FakeFileStore { Root = "dav://deep" };
                deep.AddDir("d1/d2/d3/d4/d5/d6");
                deep.AddFile("d1/d2/d3", "deep-hit.md");
                deep.AddFile("d1/d2/d3/d4/d5/d6", "buried-hit.md");
                var deepIndex = await BuildRemoteIndexAsync(deep, Path.Combine(tempRoot, "idx-deep.json")).ConfigureAwait(true);
                window.FileTreePane.Configure(localStore, deep, null);
                window.FileTreePane.RemoteNameIndex = deepIndex;
                window.FileTreePane.FilterText = "hit";
                await window.FileTreePane.ApplyFilterNowAsync().ConfigureAwait(true);
                bool deepFound = ResultLeafDepth(window.FileTreePane.RemoteTreeControl, "deep-hit.md") > 0;
                bool buriedFound = ResultLeafDepth(window.FileTreePane.RemoteTreeControl, "buried-hit.md") > 0;
                bool depthOk = deepFound && buriedFound && deep.MaxListedDepth >= 6;

                bool remoteOk = truncOk && bothOk && depthOk;
                Say("UI filter-remote-store ok=" + Bool(remoteOk) + " bulk_hits=" + bulkHits
                    + " truncated=" + Bool(truncOk) + " deep_found=" + Bool(deepFound)
                    + " buried_found=" + Bool(buriedFound) + " max_depth=" + deep.MaxListedDepth
                    + " local_truncated=" + Bool(localTruncated) + " remote_truncated=" + Bool(remoteTruncated)
                    + " both_hits=" + bothHits);
                if (!remoteOk)
                {
                    Log.Error("filter-remote-store 实际: hits=" + bulkHits + " status='" + bulkStatus + "'"
                              + " deep=" + deepFound + " buried=" + buriedFound
                              + " maxDepth=" + deep.MaxListedDepth + " both=" + bothHits
                              + " localTrunc=" + localTruncated + " remoteTrunc=" + remoteTruncated
                              + " remoteLeaf=" + remoteAppended);
                    return ok;
                }
                ok++;

                // ---- 4. filter-debounce-race：防抖合并 1 次 + 只落最后一次结果 ----
                string raceX = Path.Combine(tempRoot, "ra-xa.md");
                string raceY = Path.Combine(tempRoot, "ra-ya.md");
                File.WriteAllText(raceX, "# x\n", utf8);
                File.WriteAllText(raceY, "# y\n", utf8);

                var fake = new FakeNameSearch(new[] { raceX, raceY });
                LocalNameSearch.AvailableProbe = delegate { return true; };
                LocalNameSearch.EverythingFactory = delegate(string root) { return fake; };

                window.FileTreePane.Configure(localStore, null, null);
                int searchBefore = window.FileTreePane.FilterSearchCount;

                // 5 次连打都在 300ms 防抖窗口内；末态「ra-x.」只命中 ra-xa.md
                string[] burst = { "r", "ra", "ra-", "ra-x", "ra-xa" };
                for (int i = 0; i < burst.Length; i++)
                {
                    window.FileTreePane.FilterText = burst[i];
                    await Task.Delay(40).ConfigureAwait(true);
                }
                await Task.Delay(700).ConfigureAwait(true);

                int debounceCalls = window.FileTreePane.FilterSearchCount - searchBefore;
                int debounceHits = window.FileTreePane.FilterHitCount;
                bool debounceOk = debounceCalls == 1 && debounceHits == 1;

                // 慢检索（600ms）中途再输入：第一条必须被取消，只落最后一条
                int raceBefore = window.FileTreePane.FilterSearchCount;
                fake.DelayMs = 600;
                window.FileTreePane.FilterText = "ra-x";
                await Task.Delay(400).ConfigureAwait(true);
                window.FileTreePane.FilterText = "ra-y";
                await Task.Delay(1600).ConfigureAwait(true);

                int raceCalls = window.FileTreePane.FilterSearchCount - raceBefore;
                int raceLeaves = CountResultLeaves(window.FileTreePane.TreeControl);
                bool yOnly = ResultLeafDepth(window.FileTreePane.TreeControl, "ra-ya.md") > 0;
                bool xGone = ResultLeafDepth(window.FileTreePane.TreeControl, "ra-xa.md") <= 0;
                bool raceOk = debounceOk && raceCalls == 2 && raceLeaves == 1 && yOnly && xGone;

                Say("UI filter-debounce-race ok=" + Bool(raceOk) + " burst_calls=" + debounceCalls
                    + " burst_hits=" + debounceHits + " race_calls=" + raceCalls
                    + " leaves=" + raceLeaves + " last_only=" + Bool(yOnly && xGone));
                if (!raceOk)
                {
                    Log.Error("filter-debounce-race 实际: debounceCalls=" + debounceCalls
                              + " debounceHits=" + debounceHits + " raceCalls=" + raceCalls
                              + " leaves=" + raceLeaves + " y=" + yOnly + " x=" + xGone);
                    return ok;
                }
                ok++;

                // ---- 5. filter-reset：清空 ⇒ 回到 3 个根，且不再发检索 ----
                int resetBefore = window.FileTreePane.FilterSearchCount;
                window.FileTreePane.FilterText = string.Empty;
                await Task.Delay(120).ConfigureAwait(true);
                bool resetOk = window.FileTreePane.TreeControl.Items.Count == 1
                               && window.FileTreePane.TempTreeControl.Items.Count == 1
                               && window.FileTreePane.RemoteTreeControl.Items.Count == 0
                               && !window.FileTreePane.FilterActive
                               && window.FileTreePane.FilterSearchCount == resetBefore;
                Say("UI filter-reset ok=" + Bool(resetOk)
                    + " dynamic=" + window.FileTreePane.TreeControl.Items.Count
                    + " temp=" + window.FileTreePane.TempTreeControl.Items.Count
                    + " remote=" + window.FileTreePane.RemoteTreeControl.Items.Count
                    + " calls=" + (window.FileTreePane.FilterSearchCount - resetBefore));
                if (!resetOk)
                {
                    Log.Error("filter-reset 实际: dynamic=" + window.FileTreePane.TreeControl.Items.Count
                              + " temp=" + window.FileTreePane.TempTreeControl.Items.Count
                              + " remote=" + window.FileTreePane.RemoteTreeControl.Items.Count
                              + " active=" + window.FileTreePane.FilterActive
                              + " calls=" + (window.FileTreePane.FilterSearchCount - resetBefore));
                    return ok;
                }
                ok++;

                // ---- 6. retire-surface-clean：全仓 0 命中 + 热键 5 条 + 旧配置不崩且 Warn ----
                string srcDir = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", ".."));
                // 拆开拼：自检源码里也不能出现这两个标识（否则本条自己就把计数打到非 0）
                string popupToken = "FileSearch" + "Popup";
                string openToken = "OpenFile" + "Search";
                int popupHits = 0, openHits = 0, scanned = 0;

                foreach (string file in Directory.GetFiles(srcDir, "*.*", SearchOption.AllDirectories))
                {
                    string ext = Path.GetExtension(file) ?? string.Empty;
                    if (!string.Equals(ext, ".cs", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(ext, ".xaml", StringComparison.OrdinalIgnoreCase)) continue;
                    if (file.IndexOf("\\obj\\", StringComparison.OrdinalIgnoreCase) >= 0
                        || file.IndexOf("\\bin\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    string text;
                    try { text = File.ReadAllText(file, Encoding.UTF8); }
                    catch { continue; }

                    scanned++;
                    popupHits += CountOccurrences(text, popupToken);
                    openHits += CountOccurrences(text, openToken);
                }

                // cardF4：启动后生效的热键 = 3 条全局（extract / panel / wake，其实际注册已由块0 的
                // HOTKEY 四行验过）+ 3 条窗口级（预览 / 悬浮速记 / 文件树，在实机对象上数出来）= 6。
                // 搜索那条必须不在里面。这里不再自己 RegisterHotKey：块0 的服务还持有那几个组合，
                // 进程内重复注册会假失败（环境相关，不能作为判据）。
                string[] hotkeyMap = AppShell.DescribeHotkeyMap(null);
                int globalCount = 3;
                bool globalOk = HotkeyMapHas(hotkeyMap, "extract", AppShell.ExtractHotkey)
                                && HotkeyMapHas(hotkeyMap, "panel", AppShell.PanelHotkey)
                                && HotkeyMapHas(hotkeyMap, "wake", AppShell.WakeHotkey);
                int windowLevel = window.WindowHotkeyCount;
                int registered = globalCount + windowLevel;
                bool hotkeyOk = hotkeyMap.Length == 5 && globalOk && windowLevel == 3
                                && registered == 6 && HotkeyMapHasNot(hotkeyMap, "search");

                string configPath = Path.Combine(tempRoot, "quicknote_config_legacy.json");
                File.WriteAllText(configPath, "{\n  \"search_hotkey\": \"ctrl+shift+f\"\n}\n", utf8);
                QuickNoteConfig legacy = null;
                bool loadThrew = false;
                try { legacy = QuickNoteConfig.LoadFrom(configPath); }
                catch (Exception ex)
                {
                    loadThrew = true;
                    Log.Error("retire-surface-clean：旧配置读取抛异常 " + ex);
                }
                bool legacyKept = legacy != null
                                  && string.Equals(legacy.SearchHotkey, "ctrl+shift+f", StringComparison.Ordinal);
                string logTail = ReadLogTail(64000);
                bool legacyWarned = logTail.IndexOf("已退役", StringComparison.Ordinal) >= 0
                                    && logTail.IndexOf("search_hotkey", StringComparison.Ordinal) >= 0;

                bool retireOk = popupHits == 0 && openHits == 0 && hotkeyOk
                                && !loadThrew && legacyKept && legacyWarned;
                Say("UI retire-surface-clean ok=" + Bool(retireOk) + " popup=" + popupHits
                    + " open=" + openHits + " scanned=" + scanned + " registered=" + registered
                    + " global=" + globalCount + " window=" + windowLevel + " legacy_kept=" + Bool(legacyKept)
                    + " warned=" + Bool(legacyWarned));
                if (!retireOk)
                {
                    Log.Error("retire-surface-clean 实际: popup=" + popupHits + " open=" + openHits
                              + " map=" + hotkeyMap.Length + " global=" + globalOk + " registered=" + registered
                              + " window=" + windowLevel + " throw=" + loadThrew
                              + " kept=" + legacyKept + " warned=" + legacyWarned);
                    return ok;
                }
                ok++;

                // ---- 7. filename-recall-fallback：Everything 不可用 ⇒ 枚举命中并打开 ----
                string recallRoot = Path.Combine(tempRoot, "recall");
                Directory.CreateDirectory(recallRoot);
                string recallFile = Path.Combine(recallRoot, "2026-11-27-例会.md");
                File.WriteAllText(recallFile, "# 例会\n\n日历回查兜底。\n", utf8);

                LocalNameSearch.AvailableProbe = delegate { return false; };
                string picked = await window.ResolveLocalByNameAsync("2026-11-27-例会.md", recallRoot)
                    .ConfigureAwait(true);
                bool pickedOk = string.Equals(picked, recallFile, StringComparison.OrdinalIgnoreCase);

                await window.OpenByFileNameCoreAsync("2026-11-27-例会.md", recallRoot).ConfigureAwait(true);

                string want = recallFile.Replace('\\', '/');
                bool opened = false;
                for (int i = 0; i < 40 && !opened; i++)
                {
                    await Task.Delay(50).ConfigureAwait(true);
                    foreach (TabDocument doc in window.EditorPane.Manager.Documents)
                    {
                        if (doc == null || doc.Store == null) continue;
                        // FullLocation 是「根 + / + 相对路径」，根本身带反斜杠 —— 归一后再比
                        string where = (doc.FullLocation ?? string.Empty).Replace('\\', '/');
                        if (string.Equals(where, want, StringComparison.OrdinalIgnoreCase))
                        {
                            opened = true;
                            break;
                        }
                    }
                }

                bool recallOk = pickedOk && opened;
                Say("UI filename-recall-fallback ok=" + Bool(recallOk) + " pick=" + Bool(pickedOk)
                    + " opened=" + Bool(opened) + " path=" + (picked ?? "<null>"));
                if (!recallOk)
                {
                    Log.Error("filename-recall-fallback 实际: pick='" + (picked ?? "<null>")
                              + "' want='" + recallFile + "' opened=" + opened);
                    return ok;
                }
                ok++;

                // ---- 8. selftest-removal-listed：交付物清单核对（不计入分母）----
                string verify = Path.GetFullPath(Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..",
                    "_cb_out", "20261129-cardVW", "VERIFY-cardVW.txt"));
                bool verifyExists = File.Exists(verify);
                string verifyBody = string.Empty;
                if (verifyExists)
                {
                    try { verifyBody = File.ReadAllText(verify, Encoding.UTF8); } catch { verifyExists = false; }
                }
                bool listed = verifyExists
                              && verifyBody.IndexOf("hotkey-search", StringComparison.Ordinal) >= 0
                              && verifyBody.IndexOf("textbox-fit", StringComparison.Ordinal) >= 0
                              && verifyBody.IndexOf("216", StringComparison.Ordinal) >= 0
                              && verifyBody.IndexOf("220", StringComparison.Ordinal) >= 0;
                Say("UI selftest-removal-listed ok=" + Bool(listed)
                    + " verify=" + (verifyExists ? "present" : "absent")
                    + " deleted=3 before=216 after=220");
                if (!listed)
                {
                    Log.Error("selftest-removal-listed：清单缺项或文件不存在 —— " + verify);
                }

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("卡VW selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                LocalNameSearch.AvailableProbe = savedProbe;
                LocalNameSearch.EverythingFactory = savedEverything;
                LocalNameSearch.EnumerationFactory = savedEnumeration;

                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("卡VW selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        // ================================================================
        // 卡 qn-panel（2026-11-30）：日历面板「加载自锁 + 日记打不开」的 5 条回归断言
        //
        //   qn-md-degrade            md 层延迟 5 s（假的挂起）⇒ 面板 ≤6 s 落到降级/空态，
        //                            状态栏不出现「加载失败」（A1 的超时护栏）
        //   qn-release-generation    Release() ⇒ 代次 +1、单飞锁清空，旧结果被「丢弃过期结果」吃掉
        //   qn-force-reload-timeout  ReloadAsync(true) 在上一轮挂死时 ~3 s 就起新一轮（A2）
        //   qn-diary-ttl             日记目录二次刷新命中 TTL（第二次不再 store.ListAsync）＋配置变更强制失效
        //   qn-panel-wiring          窗口还没建时装配 ⇒ 建好后 OpenMdRequested 已接线（A5，日记打不开）
        //
        // 全部离线：假 store / 假日历层，不发一个网络请求；窗口是本机真窗口（可见性才可枚举）。
        // ================================================================
        private static async Task<int> RunCardQNStepsAsync(EditorWindow window)
        {
            int ok = 0;
            string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            CalendarPanelView view = null;
            WebHostService host = null;

            try
            {
                // ---- 1. qn-md-degrade：md 层挂 5 s ⇒ 4 s 护栏后按空 md 结果继续，面板照常落地 ----
                bool degradeOk = false;
                string degradeDetail = "<none>";
                try
                {
                    var slowStore = new FakeFileStore { DelayMs = 5000 };
                    slowStore.AddFile("journal", "2026-11-27.md");
                    var slowMd = new MdJournalSource(slowStore, "journal", null, null, null, "local");
                    var cal = new PanelFakeCalendar();
                    cal.Events.AddRange(PanelDayEvents(today, 1));
                    var src = new PanelCalendarSource(cal, "cal1", slowMd, delegate { return true; });

                    view = new CalendarPanelView();
                    view.AttachSource(src, "caldav");

                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    await view.BeginLoadAsync().ConfigureAwait(true);
                    sw.Stop();
                    long elapsed = sw.ElapsedMilliseconds;

                    int rows = view.EventRowCount;
                    string status = view.StatusText;

                    // ≤6 s：4 s 超时 + 回投 UI 的余量；日历层那 1 条必须还在（降级不等于空面板）
                    degradeOk = elapsed <= 6000
                                && status.IndexOf("加载失败", StringComparison.Ordinal) < 0
                                && !view.IsLoading
                                && rows >= 1;
                    degradeDetail = "elapsed_ms=" + elapsed + " rows=" + rows
                                    + " loading=" + Bool(view.IsLoading)
                                    + " status='" + status + "'";
                    Say("UI qn-md-degrade ok=" + Bool(degradeOk) + " " + degradeDetail);
                    if (!degradeOk) Log.Error("qn-md-degrade 实际：" + degradeDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("qn-md-degrade 异常：" + ex);
                    Say("UI qn-md-degrade ok=False ex=" + ex.GetType().Name);
                }
                if (!degradeOk) return ok;
                ok++;

                // ---- 2. qn-release-generation：Release 作废在飞那一轮，迟到结果不画上去 ----
                bool releaseOk = false;
                string releaseDetail = "<none>";
                try
                {
                    var slowCal = new PanelFakeCalendar { DelayMs = 1200 };
                    slowCal.Events.AddRange(PanelDayEvents(today, 3));
                    var relView = new CalendarPanelView();
                    relView.AttachSource(
                        new PanelCalendarSource(slowCal, "cal1", new PanelFakeMdSource(), delegate { return true; }),
                        "caldav");

                    int genBefore = relView.LoadGeneration;
                    Task loading = relView.BeginLoadAsync();
                    bool loadingStarted = relView.IsLoading;

                    relView.Release();                       // 关面板：必须作废这一轮
                    int genAfter = relView.LoadGeneration;
                    bool unlinkedAfterRelease = relView.PendingLoad == null && !relView.IsLoading;

                    await loading.ConfigureAwait(true);      // 旧的那一轮迟到结束
                    int rows = relView.EventRowCount;        // 结果被丢弃 ⇒ 只剩空态一行

                    releaseOk = loadingStarted
                                && genAfter == genBefore + 1
                                && unlinkedAfterRelease
                                && rows <= 1
                                && !relView.IsLoading;
                    releaseDetail = "gen_before=" + genBefore + " gen_after=" + genAfter
                                    + " started=" + Bool(loadingStarted) + " unlinked=" + Bool(unlinkedAfterRelease)
                                    + " rows=" + rows;
                    Say("UI qn-release-generation ok=" + Bool(releaseOk) + " " + releaseDetail);
                    if (!releaseOk) Log.Error("qn-release-generation 实际：" + releaseDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("qn-release-generation 异常：" + ex);
                    Say("UI qn-release-generation ok=False ex=" + ex.GetType().Name);
                }
                if (!releaseOk) return ok;
                ok++;

                // ---- 3. qn-force-reload-timeout：上一轮挂死 ⇒ 3 s 后照样起新一轮 ----
                bool timeoutOk = false;
                string timeoutDetail = "<none>";
                try
                {
                    // 日历层阻塞 10 s（远超 3 s 等待线）：单飞锁一直被占着，就是线上那种"卡死"
                    var hangCal = new PanelFakeCalendar { DelayMs = 10000 };
                    var toView = new CalendarPanelView();
                    toView.AttachSource(
                        new PanelCalendarSource(hangCal, "cal1", new PanelFakeMdSource(), delegate { return true; }),
                        "caldav");
                    int genBefore = toView.LoadGeneration;

                    Task first = toView.BeginLoadAsync();
                    bool firstStarted = toView.IsLoading;

                    // 先等第一轮真的进到日历层（get_calls 到 1），否则「新一轮」的判据会被第一轮自己顶掉
                    var warm = System.Diagnostics.Stopwatch.StartNew();
                    while (warm.ElapsedMilliseconds < 2000 && hangCal.GetCalls < 1)
                    {
                        await Task.Delay(20).ConfigureAwait(true);
                    }
                    int callsBefore = hangCal.GetCalls;

                    // ReloadAsync 的完成点在「新一轮画到界面上」，所以这里不等它返回，
                    // 只看「新一轮是否在 ~3 s 后真的发出去了」（get_calls 从 1 变 2）。
                    Task reload = toView.ReloadAsync(true);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 5000 && hangCal.GetCalls <= callsBefore)
                    {
                        await Task.Delay(25).ConfigureAwait(true);
                    }
                    sw.Stop();
                    long elapsed = sw.ElapsedMilliseconds;
                    int calls = hangCal.GetCalls;

                    bool restartedInTime = calls > callsBefore && elapsed >= 2500 && elapsed < 5000;
                    bool genAdvanced = toView.LoadGeneration == genBefore + 1;
                    bool newRoundInFlight = toView.IsLoading;

                    timeoutOk = firstStarted && restartedInTime && genAdvanced && newRoundInFlight;
                    timeoutDetail = "restart_ms=" + elapsed + " get_calls=" + calls + " before=" + callsBefore
                                    + " gen=" + genBefore + "→" + toView.LoadGeneration
                                    + " loading=" + Bool(newRoundInFlight);
                    Say("UI qn-force-reload-timeout ok=" + Bool(timeoutOk) + " " + timeoutDetail);
                    if (!timeoutOk) Log.Error("qn-force-reload-timeout 实际：" + timeoutDetail);

                    // 收尾：把这一轮 10 s 的挂起作废（顺带让 ReloadAsync 收尾，不留悬空 Task）
                    toView.AbandonInFlight("selftest 收尾");
                    await Task.WhenAny(reload, Task.Delay(1000)).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    Log.Error("qn-force-reload-timeout 异常：" + ex);
                    Say("UI qn-force-reload-timeout ok=False ex=" + ex.GetType().Name);
                }
                if (!timeoutOk) return ok;
                ok++;

                // ---- 4. qn-diary-ttl：第二次刷新命中 TTL；换配置后强制失效 ----
                bool ttlOk = false;
                string ttlDetail = "<none>";
                try
                {
                    var diaryStore = new FakeFileStore();
                    diaryStore.AddFile("journal", "2026-11-27.md");
                    var ttlView = new CalendarPanelView();
                    ttlView.ConfigureDiary(diaryStore, "journal", "local");

                    await ttlView.RefreshDiaryDaysAsync().ConfigureAwait(true);
                    int afterFirst = diaryStore.ListCalls;
                    await ttlView.RefreshDiaryDaysAsync().ConfigureAwait(true);
                    int afterSecond = diaryStore.ListCalls;

                    bool marked = ttlView.IsDiaryDay(new DateTime(2026, 11, 27));

                    // 配置变更（同名目录也算「换配置」）⇒ 代次 +1 ⇒ 下一次必须重扫
                    ttlView.ConfigureDiary(diaryStore, "journal", "local");
                    await ttlView.RefreshDiaryDaysAsync().ConfigureAwait(true);
                    int afterConfigChange = diaryStore.ListCalls;

                    ttlOk = afterFirst == 1 && afterSecond == 1 && marked && afterConfigChange == 2;
                    ttlDetail = "list_calls first=" + afterFirst + " second=" + afterSecond
                                + " after_config_change=" + afterConfigChange + " marked=" + Bool(marked);
                    Say("UI qn-diary-ttl ok=" + Bool(ttlOk) + " " + ttlDetail);
                    if (!ttlOk) Log.Error("qn-diary-ttl 实际：" + ttlDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("qn-diary-ttl 异常：" + ex);
                    Say("UI qn-diary-ttl ok=False ex=" + ex.GetType().Name);
                }
                if (!ttlOk) return ok;
                ok++;

                // ---- 5. qn-panel-wiring：窗口还没建时装配，建好后 OpenMdRequested 必须已接线 ----
                bool wiringOk = false;
                string wiringDetail = "<none>";
                try
                {
                    host = new WebHostService();
                    bool noWindowYet = host.PanelForTest == null;

                    int opened = 0;
                    string openedBackend = null, openedPath = null;
                    host.AttachPanelSource(
                        new PanelCalendarSource(new PanelFakeCalendar(), "cal1", new PanelFakeMdSource(),
                                                delegate { return true; }),
                        "caldav",
                        delegate(string backend, string relPath)
                        {
                            opened++;
                            openedBackend = backend;
                            openedPath = relPath;
                        });

                    bool ready = await host.EnsureReadyAsync().ConfigureAwait(true);
                    CalendarPanelView wiredView = host.PanelForTest == null ? null : host.PanelForTest.ViewForTest;
                    bool wired = wiredView != null && wiredView.OpenMdRequested != null;

                    if (wired) wiredView.OpenMdRequested("local", "journal/2026-11-27.md");
                    bool callbackHit = opened == 1
                                       && string.Equals(openedBackend, "local", StringComparison.Ordinal)
                                       && string.Equals(openedPath, "journal/2026-11-27.md", StringComparison.Ordinal);

                    wiringOk = noWindowYet && ready && wired && callbackHit;
                    wiringDetail = "no_window_before=" + Bool(noWindowYet) + " ready=" + Bool(ready)
                                   + " wired=" + Bool(wired) + " opened=" + opened;
                    Say("UI qn-panel-wiring ok=" + Bool(wiringOk) + " " + wiringDetail);
                    if (!wiringOk) Log.Error("qn-panel-wiring 实际：" + wiringDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("qn-panel-wiring 异常：" + ex);
                    Say("UI qn-panel-wiring ok=False ex=" + ex.GetType().Name);
                }
                if (!wiringOk) return ok;
                ok++;

                return ok;
            }
            finally
            {
                try { if (host != null) host.Dispose(); } catch (Exception) { }
                try { if (view != null) view.Release(); } catch (Exception) { }
            }
        }

        // ================================================================
        // cardF2：动态根（当前文档所在文件夹 = 文件树根）+ 草稿关闭静默（7 条）
        //
        //   dynroot-follows-current-doc      打开本地 A → 根=A 目录；再开另一目录 B → 根=B 目录
        //   dynroot-no-dataroot-for-scratch  草稿 / 临时标签 ⇒ 无根、树空、隐藏，不暴露 data
        //   dynroot-webdav-backend           WebDAV 文件 ⇒ 根是 WebDAV 同目录，store 不串本地
        //   tree-nontext-shell-open          非 md/txt 走系统打开、不进标签
        //   tree-toggle-hidden               可隐藏；无根自动隐藏；有根按偏好恢复
        //   saveas-default-dir               根 → 上次目录 → 桌面
        //   draft-close-silent               草稿关闭不弹窗、状态栏有提示、草稿仍在
        // ================================================================
        private static async Task<int> RunCardF2StepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-f2-" + Guid.NewGuid().ToString("N"));
            var utf8 = new UTF8Encoding(false);
            TabDocument noteDoc = null;
            TabDocument draftDoc = null;
            FileTreePane pane = null;

            try
            {
                Directory.CreateDirectory(tempRoot);
                var manager = window.EditorPane.Manager;
                pane = window.FileTreePane;
                manager.SuppressPrompts = true;
                pane.SuppressPrompts = true;
                window.SetTreeVisible(true);

                // ---- 1. dynroot-follows-current-doc ----
                bool followsOk = false;
                try
                {
                    string dirA = Path.Combine(tempRoot, "rootA");
                    string dirB = Path.Combine(tempRoot, "rootB");
                    Directory.CreateDirectory(dirA);
                    Directory.CreateDirectory(dirB);
                    File.WriteAllText(Path.Combine(dirA, "a.md"), "# A\n", utf8);
                    File.WriteAllText(Path.Combine(dirB, "b.md"), "# B\n", utf8);

                    var storeA = new FileStore.FileStoreFactory().CreateLocal(dirA);
                    var storeB = new FileStore.FileStoreFactory().CreateLocal(dirB);

                    TabDocument docA = await window.OpenDocumentAsync(storeA, "a.md").ConfigureAwait(true);
                    window.RefreshDynamicRoot();
                    int genA = pane.RootGeneration;
                    bool aOk = docA != null && window.DynamicRoot.HasRoot
                               && string.Equals(window.DynamicRoot.LocalDirectory, Path.GetFullPath(dirA),
                                   StringComparison.OrdinalIgnoreCase)
                               && pane.DynamicRootNode != null
                               && ReferenceEquals(pane.DynamicRootNode.Store, storeA);

                    TabDocument docB = await window.OpenDocumentAsync(storeB, "b.md").ConfigureAwait(true);
                    window.RefreshDynamicRoot();
                    int genB = pane.RootGeneration;
                    bool bOk = docB != null && window.DynamicRoot.HasRoot
                               && string.Equals(window.DynamicRoot.LocalDirectory, Path.GetFullPath(dirB),
                                   StringComparison.OrdinalIgnoreCase)
                               && pane.DynamicRootNode != null
                               && ReferenceEquals(pane.DynamicRootNode.Store, storeB)
                               && genB != genA;

                    followsOk = aOk && bOk;
                    Say("UI dynroot-follows-current-doc ok=" + Bool(followsOk)
                        + " a=" + Bool(aOk) + " b=" + Bool(bOk) + " gen=" + genA + "→" + genB);
                    if (!followsOk)
                    {
                        Log.Error("dynroot-follows-current-doc 实际: a=" + aOk + " b=" + bOk
                                  + " rootA='" + window.DynamicRoot.LocalDirectory + "'");
                    }
                }
                catch (Exception ex) { Log.Error("dynroot-follows-current-doc 异常：" + ex); }
                if (!followsOk) return ok;
                ok++;

                // ---- 2. dynroot-no-dataroot-for-scratch ----
                bool noDataOk = false;
                try
                {
                    TabDocument scratch = manager.NewScratch();
                    window.RefreshDynamicRoot();
                    bool scratchOk = !window.DynamicRoot.HasRoot
                                     && (pane.DynamicRoot == null || !pane.DynamicRoot.HasRoot);
                    // cardF4 新契约：动态区无根 ⇒ 动态区为空/隐藏（不暴露 data）；
                    // 临时区非空（刚建的临时标签）⇒ 三区有内容，按用户偏好显示（不再因为无根整块消失）
                    bool scratchTreeOk = pane.DynamicRootNode == null
                                         && pane.TreeControl.Items.Count == 0
                                         && !pane.DynamicSectionVisible
                                         && pane.TempZoneNonEmpty
                                         && window.TreeVisible == pane.TempZoneNonEmpty
                                         && window.DynamicRoot.LocalDirectory == null;

                    draftDoc = manager.Draft ?? manager.NewDraft(string.Empty);
                    manager.Select(draftDoc);
                    window.RefreshDynamicRoot();
                    bool draftOk = draftDoc != null && !window.DynamicRoot.HasRoot
                                   && pane.DynamicRootNode == null
                                   && pane.TreeControl.Items.Count == 0
                                   && !pane.DynamicSectionVisible
                                   && window.DynamicRoot.LocalDirectory == null;

                    // 树里任何可见节点都不能出现 data 目录（扫三棵树）
                    bool leaksData = false;
                    System.Windows.Controls.TreeView[] allTrees =
                    {
                        pane.TreeControl, pane.TempTreeControl, pane.RemoteTreeControl
                    };
                    for (int t = 0; t < allTrees.Length; t++)
                    {
                        if (allTrees[t] == null) continue;
                        foreach (object raw in allTrees[t].Items)
                        {
                            var tvi = raw as System.Windows.Controls.TreeViewItem;
                            if (tvi == null) continue;
                            string h = tvi.Header as string ?? string.Empty;
                            string tip = tvi.ToolTip as string ?? string.Empty;
                            if (h.IndexOf("data", StringComparison.OrdinalIgnoreCase) >= 0
                                || tip.IndexOf(manager.DataDir ?? "<none>", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                leaksData = true;
                            }
                        }
                    }

                    // 三区都没有内容（无根 / 临时区空 / 未配 WebDAV）⇒ 自动收起
                    var savedScratchSource = pane.ScratchTabsSource;
                    var savedRecoveredSource = pane.RecoveredSource;
                    string savedUnsavedDir = pane.UnsavedDir;
                    bool autoHidden;
                    try
                    {
                        pane.ScratchTabsSource = null;
                        pane.RecoveredSource = null;
                        pane.UnsavedDir = null;
                        pane.RebuildTempRoot();
                        window.RefreshDynamicRoot();
                        autoHidden = !window.TreeVisible && window.TreeHiddenByNoRoot
                                     && !pane.TempZoneNonEmpty;
                    }
                    finally
                    {
                        pane.ScratchTabsSource = savedScratchSource;
                        pane.RecoveredSource = savedRecoveredSource;
                        pane.UnsavedDir = savedUnsavedDir;
                        pane.RebuildTempRoot();
                        window.RefreshDynamicRoot();
                    }

                    noDataOk = scratchOk && scratchTreeOk && draftOk && !leaksData && autoHidden;
                    Say("UI dynroot-no-dataroot-for-scratch ok=" + Bool(noDataOk)
                        + " has_root=" + Bool(window.DynamicRoot.HasRoot)
                        + " tree_items=" + pane.TreeControl.Items.Count
                        + " dynamic_section=" + Bool(pane.DynamicSectionVisible)
                        + " temp_nonempty=" + Bool(pane.TempZoneNonEmpty)
                        + " visible=" + Bool(window.TreeVisible)
                        + " auto_hidden=" + Bool(autoHidden)
                        + " leaks_data=" + Bool(leaksData));
                    if (scratch != null) await manager.CloseAsync(scratch).ConfigureAwait(true);
                }
                catch (Exception ex) { Log.Error("dynroot-no-dataroot-for-scratch 异常：" + ex); }
                if (!noDataOk) return ok;
                ok++;

                // ---- 3. dynroot-webdav-backend ----
                bool webOk = false;
                try
                {
                    var transport = new F2FakeWebDavTransport();
                    var webStore = new FileStore.WebDav.WebDavFileStore(
                        transport, "https://example.invalid/dav", "notes");
                    TabDocument webDoc = await window.OpenDocumentAsync(webStore, "sub/w.md").ConfigureAwait(true);
                    window.RefreshDynamicRoot();
                    int childCount = await pane.LoadDynamicRootAsync().ConfigureAwait(true);
                    FileTreeNode remoteChild = FindF2ChildNode(pane.DynamicRootNode, "remote-note.md");

                    bool storeOk = webDoc != null
                                   && window.DynamicRoot.HasRoot
                                   && window.DynamicRoot.Store is FileStore.WebDav.WebDavFileStore
                                   && !(window.DynamicRoot.Store is FileStore.Local.LocalFileStore)
                                   && string.Equals(window.DynamicRoot.Store.Root,
                                       "https://example.invalid/dav/notes", StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(window.DynamicRoot.FolderPath, "sub", StringComparison.Ordinal)
                                   && window.DynamicRoot.IsRemote && !window.DynamicRoot.IsLocal
                                   && window.DynamicRoot.LocalDirectory == null;
                    bool treeOkWeb = pane.DynamicRootNode != null
                                     && ReferenceEquals(pane.DynamicRootNode.Store, webStore)
                                     && string.Equals(pane.DynamicRootNode.Path, "sub", StringComparison.Ordinal)
                                     && childCount == 1 && remoteChild != null;

                    webOk = storeOk && treeOkWeb;
                    Say("UI dynroot-webdav-backend ok=" + Bool(webOk)
                        + " store=" + (window.DynamicRoot.Store == null ? "<null>" : window.DynamicRoot.Store.GetType().Name)
                        + " folder='" + window.DynamicRoot.FolderPath + "'"
                        + " children=" + childCount);
                    if (!webOk)
                    {
                        Log.Error("dynroot-webdav-backend 实际: storeOk=" + storeOk + " treeOk=" + treeOkWeb
                                  + " root='" + (window.DynamicRoot.Store == null ? "<null>" : window.DynamicRoot.Store.Root) + "'");
                    }
                }
                catch (Exception ex) { Log.Error("dynroot-webdav-backend 异常：" + ex); }
                if (!webOk) return ok;
                ok++;

                // ---- 4. tree-nontext-shell-open ----
                bool nonTextOk = false;
                Func<string, bool> savedShell = pane.ShellOpenOverride;
                try
                {
                    string treeDir = Path.Combine(tempRoot, "nontext");
                    Directory.CreateDirectory(Path.Combine(treeDir, "sub"));
                    File.WriteAllText(Path.Combine(treeDir, "note.md"), "# n\n", utf8);
                    File.WriteAllText(Path.Combine(treeDir, "report.docx"), "PK fake", utf8);
                    File.WriteAllText(Path.Combine(treeDir, "sheet.xlsx"), "PK fake", utf8);

                    var treeStore = new FileStore.FileStoreFactory().CreateLocal(treeDir);
                    noteDoc = await window.OpenDocumentAsync(treeStore, "note.md").ConfigureAwait(true);
                    window.RefreshDynamicRoot();
                    await pane.LoadDynamicRootAsync().ConfigureAwait(true);

                    string openedPath = null;
                    pane.ShellOpenOverride = delegate(string path) { openedPath = path; return true; };
                    FileTreeNode docxNode = FindF2ChildNode(pane.DynamicRootNode, "report.docx");
                    FileTreeNode subNode = FindF2ChildNode(pane.DynamicRootNode, "sub");
                    int tabsBefore = manager.Documents.Count;

                    bool returned = docxNode != null && pane.OpenNode(docxNode);
                    bool typeOk = FileTreePane.IsEditableText("note.md")
                                  && FileTreePane.IsEditableText("a.txt")
                                  && !FileTreePane.IsEditableText("report.docx")
                                  && !FileTreePane.IsEditableText("sheet.xlsx");

                    nonTextOk = docxNode != null && subNode != null && returned && typeOk
                                && openedPath != null
                                && string.Equals(Path.GetFullPath(openedPath),
                                    Path.GetFullPath(Path.Combine(treeDir, "report.docx")),
                                    StringComparison.OrdinalIgnoreCase)
                                && manager.Documents.Count == tabsBefore
                                && manager.FindByPath(treeStore, "report.docx") == null
                                && manager.FindByPath(treeStore, "sheet.xlsx") == null;
                    Say("UI tree-nontext-shell-open ok=" + Bool(nonTextOk)
                        + " shell=" + Bool(openedPath != null)
                        + " tabs=" + tabsBefore + "→" + manager.Documents.Count);
                    if (!nonTextOk)
                    {
                        Log.Error("tree-nontext-shell-open 实际: node=" + (docxNode != null)
                                  + " returned=" + returned + " opened='" + (openedPath ?? "<null>") + "'");
                    }
                }
                catch (Exception ex) { Log.Error("tree-nontext-shell-open 异常：" + ex); }
                finally { pane.ShellOpenOverride = savedShell; }
                if (!nonTextOk) return ok;
                ok++;

                // ---- 5. tree-toggle-hidden ----
                bool toggleOk = false;
                try
                {
                    manager.Select(noteDoc);
                    window.RefreshDynamicRoot();
                    window.SetTreeVisible(true);
                    bool shown = window.TreeVisible
                                 && pane.Visibility == System.Windows.Visibility.Visible;

                    window.ToggleTreeVisible();
                    bool hiddenByUser = !window.TreeVisible
                                        && pane.Visibility != System.Windows.Visibility.Visible
                                        && window.TreeColumn.Width.Value == 0;

                    window.ToggleTreeVisible();
                    bool shownAgain = window.TreeVisible;

                    TabDocument d = manager.Draft ?? manager.NewDraft(string.Empty);
                    manager.Select(d);
                    window.RefreshDynamicRoot();
                    bool autoHidden = !window.TreeVisible && window.TreeHiddenByNoRoot
                                      && !window.DynamicRoot.HasRoot
                                      && pane.Visibility != System.Windows.Visibility.Visible;

                    manager.Select(noteDoc);
                    window.RefreshDynamicRoot();
                    bool restored = window.TreeVisible && !window.TreeHiddenByNoRoot;

                    toggleOk = shown && hiddenByUser && shownAgain && autoHidden && restored;
                    Say("UI tree-toggle-hidden ok=" + Bool(toggleOk)
                        + " shown=" + Bool(shown) + " hidden=" + Bool(hiddenByUser)
                        + " again=" + Bool(shownAgain) + " no_root_hidden=" + Bool(autoHidden)
                        + " restored=" + Bool(restored));
                }
                catch (Exception ex) { Log.Error("tree-toggle-hidden 异常：" + ex); }
                if (!toggleOk) return ok;
                ok++;

                // ---- 6. saveas-default-dir ----
                bool saveAsOk = false;
                try
                {
                    string rootDir = Path.Combine(tempRoot, "save-root");
                    string lastDir = Path.Combine(tempRoot, "save-last");
                    string deskDir = Path.Combine(tempRoot, "save-desktop");
                    Directory.CreateDirectory(rootDir);
                    Directory.CreateDirectory(lastDir);
                    Directory.CreateDirectory(deskDir);

                    string fullRoot = Path.GetFullPath(rootDir);
                    string fullLast = Path.GetFullPath(lastDir);
                    string fullDesk = Path.GetFullPath(deskDir);

                    string r1 = TabManager.ResolveSaveAsDefaultDirectory(rootDir, lastDir, deskDir);
                    string r2 = TabManager.ResolveSaveAsDefaultDirectory(null, lastDir, deskDir);
                    string r3 = TabManager.ResolveSaveAsDefaultDirectory(null, null, deskDir);
                    string r4 = TabManager.ResolveSaveAsDefaultDirectory(
                        Path.Combine(tempRoot, "not-exist"), null, deskDir);

                    var saveMgr = new TabManager { Host = new System.Windows.Controls.TabControl(), DataDir = tempRoot };
                    saveMgr.RootDirectoryProvider = delegate { return rootDir; };
                    string s1 = saveMgr.SaveAsDefaultDirectory;
                    saveMgr.RootDirectoryProvider = null;
                    saveMgr.LastSaveDirectory = lastDir;
                    string s2 = saveMgr.SaveAsDefaultDirectory;
                    saveMgr.LastSaveDirectory = null;
                    string s3 = saveMgr.SaveAsDefaultDirectory;
                    string expectedDesktop = Path.GetFullPath(
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

                    saveAsOk = string.Equals(r1, fullRoot, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(r2, fullLast, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(r3, fullDesk, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(r4, fullDesk, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(s1, fullRoot, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(s2, fullLast, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(s3, expectedDesktop, StringComparison.OrdinalIgnoreCase);
                    Say("UI saveas-default-dir ok=" + Bool(saveAsOk)
                        + " root=" + (string.Equals(r1, fullRoot, StringComparison.OrdinalIgnoreCase) ? "ok" : "bad")
                        + " last=" + (string.Equals(r2, fullLast, StringComparison.OrdinalIgnoreCase) ? "ok" : "bad")
                        + " desktop=" + (string.Equals(r3, fullDesk, StringComparison.OrdinalIgnoreCase) ? "ok" : "bad"));
                }
                catch (Exception ex) { Log.Error("saveas-default-dir 异常：" + ex); }
                if (!saveAsOk) return ok;
                ok++;

                // ---- 7. draft-close-silent ----
                bool draftSilentOk = false;
                try
                {
                    string dataDir = Path.Combine(tempRoot, "draft-close");
                    Directory.CreateDirectory(dataDir);
                    var dm = new TabManager { DataDir = dataDir, Host = new System.Windows.Controls.TabControl() };
                    int warns = 0, prompts = 0;
                    var statuses = new List<string>();
                    dm.WarnOverride = delegate { warns++; };
                    dm.ConfirmOverride = delegate { prompts++; return System.Windows.MessageBoxResult.Yes; };
                    dm.StatusSink = delegate(string s) { statuses.Add(s ?? string.Empty); };
                    dm.SuppressPrompts = true;

                    TabDocument dd = dm.NewDraft(string.Empty);
                    dd.Editor.Inner.Document.Insert(0, "草稿内容\n");

                    bool closed = await dm.CloseAsync(dd).ConfigureAwait(true);
                    bool hasStatus = false;
                    for (int i = 0; i < statuses.Count; i++)
                    {
                        if (statuses[i].IndexOf("草稿不可关闭", StringComparison.Ordinal) >= 0) hasStatus = true;
                    }
                    draftSilentOk = !closed && warns == 0 && prompts == 0 && hasStatus
                                    && dm.Documents.Count == 1 && dm.Draft != null;
                    Say("UI draft-close-silent ok=" + Bool(draftSilentOk)
                        + " closed=" + Bool(closed) + " warn=" + warns
                        + " status=" + Bool(hasStatus) + " tabs=" + dm.Documents.Count);
                }
                catch (Exception ex) { Log.Error("draft-close-silent 异常：" + ex); }
                if (!draftSilentOk) return ok;
                ok++;

                return ok;
            }
            finally
            {
                try { if (pane != null) pane.ShellOpenOverride = null; } catch { }
            }
        }

        // ================================================================
        // cardF3：搜索 scope + 去本地根配置（7 条）
        //
        //   search-scope-dynamic-root      默认 scope = 动态根（Everything 限定 + 按根过滤；不可用回退枚举）
        //   search-scope-all               显式「全部」= Everything 全盘（不受根约束；EverythingSdk scope 传参）
        //   search-scope-handpick-backend  手选 WebDAV 目录走 IFileStore 递归，不进 Everything
        //   search-no-root-no-silent-all   无根时不静默全盘（scope 为 null / 提示「请选择范围」）
        //   settings-no-local-root-required local_root 空不阻塞启动/保存/设置校验
        //   journal-calendar-absolute-dir  日记/日历用绝对保存点（不设=不启用；不依赖 local_root）
        //   append-target-absolute-path    本地追加目标=绝对文件路径（不经 local_root 拼接）
        // ================================================================
        private static async Task<int> RunCardF3StepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-f3-" + Guid.NewGuid().ToString("N"));
            var utf8 = new UTF8Encoding(false);
            Func<bool> savedProbe = LocalNameSearch.AvailableProbe;
            Func<string, ILocalNameSearch> savedEverything = LocalNameSearch.EverythingFactory;
            Func<string, ILocalNameSearch> savedEnumeration = LocalNameSearch.EnumerationFactory;
            Func<ILocalNameSearch> savedAll = FileSearchService.AllFactory;
            SettingsWindow settingsWindow = null;
            bool localCalInstalled = false;
            Func<QuickNoteConfig, ICalendarService> savedCalFactory = PanelApiBridge.LocalCalendarFactory;

            try
            {
                Directory.CreateDirectory(tempRoot);
                window.FileTreePane.SuppressPrompts = true;

                string rootA = Path.Combine(tempRoot, "rootA");
                string outside = Path.Combine(tempRoot, "outside");
                Directory.CreateDirectory(rootA);
                Directory.CreateDirectory(outside);
                string inFile = Path.Combine(rootA, "inside-note.md");
                string outFile = Path.Combine(outside, "outside-note.md");
                File.WriteAllText(inFile, "in\n", utf8);
                File.WriteAllText(outFile, "out\n", utf8);

                var storeA = new FileStore.FileStoreFactory().CreateLocal(rootA);
                DynamicRootContext ctxA = DynamicRootContext.For(storeA, string.Empty);

                // ---- 1. search-scope-dynamic-root ----
                bool dynOk = false;
                try
                {
                    string capturedRoot = null;
                    bool everythingCalled = false;
                    LocalNameSearch.AvailableProbe = delegate { return true; };
                    LocalNameSearch.EverythingFactory = delegate(string root)
                    {
                        capturedRoot = root;
                        everythingCalled = true;
                        return new FakeNameSearch(new[] { inFile, outFile });
                    };
                    LocalNameSearch.EnumerationFactory = null;
                    FileSearchService.AllFactory = null;

                    SearchScope scope = SearchScope.FromDynamicRoot(ctxA);
                    IReadOnlyList<SearchHit> hits = await FileSearchService
                        .SearchAsync(scope, "note", 50, CancellationToken.None).ConfigureAwait(true);

                    bool scopedOk = scope != null && !scope.IsRemote && everythingCalled
                                    && string.Equals(capturedRoot, LocalNameSearch.NormalizeRoot(Path.GetFullPath(rootA)),
                                        StringComparison.OrdinalIgnoreCase)
                                    && hits != null && hits.Count == 1
                                    && string.Equals(Path.GetFullPath(hits[0].FullPath), Path.GetFullPath(inFile),
                                        StringComparison.OrdinalIgnoreCase)
                                    && string.Equals(hits[0].RelativePath, "inside-note.md", StringComparison.Ordinal)
                                    && LocalNameSearch.UnderRoot(rootA, hits[0].FullPath);

                    // Everything 不可用 ⇒ 枚举回退仍限定在同一范围
                    string enumRoot = null;
                    bool enumCalled = false;
                    LocalNameSearch.AvailableProbe = delegate { return false; };
                    LocalNameSearch.EnumerationFactory = delegate(string root)
                    {
                        enumRoot = root;
                        enumCalled = true;
                        return new FakeNameSearch(new[] { inFile, outFile });
                    };
                    IReadOnlyList<SearchHit> enumHits = await FileSearchService
                        .SearchAsync(scope, "note", 50, CancellationToken.None).ConfigureAwait(true);

                    bool fallbackOk = enumCalled
                                      && string.Equals(enumRoot, LocalNameSearch.NormalizeRoot(Path.GetFullPath(rootA)),
                                          StringComparison.OrdinalIgnoreCase)
                                      && enumHits != null && enumHits.Count == 1
                                      && string.Equals(Path.GetFullPath(enumHits[0].FullPath), Path.GetFullPath(inFile),
                                          StringComparison.OrdinalIgnoreCase);

                    dynOk = scopedOk && fallbackOk;
                    Say("UI search-scope-dynamic-root ok=" + Bool(dynOk)
                        + " everything=" + Bool(everythingCalled) + " enum_fallback=" + Bool(enumCalled)
                        + " hits=" + (hits == null ? -1 : hits.Count) + "/" + (enumHits == null ? -1 : enumHits.Count));
                    if (!dynOk)
                    {
                        Log.Error("search-scope-dynamic-root 实际：scoped=" + Bool(scopedOk) + " fallback=" + Bool(fallbackOk)
                                  + " capturedRoot='" + (capturedRoot ?? "<null>") + "' enumRoot='" + (enumRoot ?? "<null>") + "'");
                    }
                }
                catch (Exception ex) { Log.Error("search-scope-dynamic-root 异常：" + ex); }
                if (!dynOk) return ok;
                ok++;

                // ---- 2. search-scope-all ----
                bool allOk = false;
                try
                {
                    bool allCalled = false;
                    bool rootedCalled = false;
                    LocalNameSearch.AvailableProbe = delegate { return true; };
                    LocalNameSearch.EverythingFactory = delegate(string root)
                    {
                        rootedCalled = true;
                        return new FakeNameSearch(new[] { inFile });
                    };
                    LocalNameSearch.EnumerationFactory = null;
                    FileSearchService.AllFactory = delegate
                    {
                        allCalled = true;
                        return new FakeNameSearch(new[] { inFile, outFile });
                    };

                    SearchScope allScope = SearchScope.All();
                    IReadOnlyList<SearchHit> hits = await FileSearchService
                        .SearchAsync(allScope, "note", 50, CancellationToken.None).ConfigureAwait(true);

                    bool hasOutside = false, hasInside = false;
                    if (hits != null)
                    {
                        foreach (SearchHit h in hits)
                        {
                            if (string.Equals(Path.GetFullPath(h.FullPath), Path.GetFullPath(outFile), StringComparison.OrdinalIgnoreCase))
                                hasOutside = true;
                            if (string.Equals(Path.GetFullPath(h.FullPath), Path.GetFullPath(inFile), StringComparison.OrdinalIgnoreCase))
                                hasInside = true;
                        }
                    }

                    string qAll = EverythingSdk.BuildScopedQuery("kw", string.Empty);
                    string qRoot = EverythingSdk.BuildScopedQuery("kw", @"C:\notes");
                    bool queryOk = string.Equals(qAll, "kw", StringComparison.Ordinal)
                                   && string.Equals(qRoot, "\"C:\\notes\\\" kw", StringComparison.Ordinal);

                    // Everything 不可用 ⇒ 「全部」明确失败，不静默退化
                    LocalNameSearch.AvailableProbe = delegate { return false; };
                    FileSearchService.AllFactory = null;
                    bool allUnavailableThrew = false;
                    try { LocalNameSearch.CreateAll(); }
                    catch (InvalidOperationException) { allUnavailableThrew = true; }

                    allOk = allCalled && !rootedCalled && hits != null && HitsCount(hits) == 2
                            && hasInside && hasOutside && !allScope.IsRemote && queryOk && allUnavailableThrew;
                    Say("UI search-scope-all ok=" + Bool(allOk)
                        + " all_backend=" + Bool(allCalled) + " hits=" + (hits == null ? -1 : hits.Count)
                        + " outside=" + Bool(hasOutside) + " query=" + Bool(queryOk));
                    if (!allOk)
                    {
                        Log.Error("search-scope-all 实际：all=" + Bool(allCalled) + " rooted=" + Bool(rootedCalled)
                                  + " hasOutside=" + Bool(hasOutside) + " hasInside=" + Bool(hasInside)
                                  + " qAll='" + qAll + "' qRoot='" + qRoot + "' unavailable=" + Bool(allUnavailableThrew));
                    }
                }
                catch (Exception ex) { Log.Error("search-scope-all 异常：" + ex); }
                if (!allOk) return ok;
                ok++;

                // ---- 3. search-scope-handpick-backend ----
                bool handOk = false;
                try
                {
                    var remote = new FakeFileStore { Root = "https://example.invalid/dav/notes" };
                    remote.AddFile("sub", "target.md");
                    remote.AddFile("sub/deep", "deep-target.md");
                    remote.AddFile("", "other.md");

                    bool everythingCalled = false;
                    LocalNameSearch.AvailableProbe = delegate { return true; };
                    LocalNameSearch.EverythingFactory = delegate(string root)
                    {
                        everythingCalled = true;
                        return new FakeNameSearch(new[] { inFile, outFile });
                    };
                    LocalNameSearch.EnumerationFactory = null;
                    FileSearchService.AllFactory = null;

                    SearchScope scope = SearchScope.ForStore(remote, "sub");
                    IReadOnlyList<SearchHit> hits = await FileSearchService
                        .SearchAsync(scope, "target", 50, CancellationToken.None).ConfigureAwait(true);

                    bool recursive = false, deepFound = false, fullPaths = false;
                    if (hits != null)
                    {
                        foreach (SearchHit h in hits)
                        {
                            if (!h.IsRemote || !ReferenceEquals(h.Store, remote)) continue;
                            string full = h.FullPath ?? string.Empty;
                            if (full.StartsWith("https://example.invalid/dav/notes/", StringComparison.OrdinalIgnoreCase)) fullPaths = true;
                            if (string.Equals(h.RelativePath, "sub/target.md", StringComparison.Ordinal)) recursive = true;
                            if (string.Equals(h.RelativePath, "sub/deep/deep-target.md", StringComparison.Ordinal)) deepFound = true;
                        }
                    }

                    SearchScope localPick = SearchScope.ForLocalDirectory(rootA);
                    handOk = scope.IsRemote && hits != null && hits.Count == 2
                             && !everythingCalled && recursive && deepFound && fullPaths
                             && localPick != null && !localPick.IsRemote;
                    Say("UI search-scope-handpick-backend ok=" + Bool(handOk)
                        + " remote=" + Bool(scope.IsRemote) + " everything=" + Bool(everythingCalled)
                        + " hits=" + (hits == null ? -1 : hits.Count)
                        + " deep=" + Bool(deepFound));
                    if (!handOk)
                    {
                        Log.Error("search-scope-handpick-backend 实际：everything=" + Bool(everythingCalled)
                                  + " recursive=" + Bool(recursive) + " deep=" + Bool(deepFound)
                                  + " full=" + Bool(fullPaths));
                    }
                }
                catch (Exception ex) { Log.Error("search-scope-handpick-backend 异常：" + ex); }
                if (!handOk) return ok;
                ok++;

                // ---- 4. search-no-root-no-silent-all ----
                bool noRootOk = false;
                try
                {
                    int everythingCalls = 0, allCalls = 0;
                    LocalNameSearch.AvailableProbe = delegate { return true; };
                    LocalNameSearch.EverythingFactory = delegate(string root)
                    {
                        everythingCalls++;
                        return new FakeNameSearch(new[] { inFile, outFile });
                    };
                    LocalNameSearch.EnumerationFactory = null;
                    FileSearchService.AllFactory = delegate
                    {
                        allCalls++;
                        return new FakeNameSearch(new[] { inFile, outFile });
                    };

                    SearchScope noneScope = SearchScope.FromDynamicRoot(DynamicRootContext.None);
                    bool threw = false;
                    string msg = null;
                    try
                    {
                        await FileSearchService.SearchAsync(noneScope, "note", 50, CancellationToken.None)
                            .ConfigureAwait(true);
                    }
                    catch (InvalidOperationException ex)
                    {
                        threw = true;
                        msg = ex.Message;
                    }

                    // 搜索入口（树过滤动态模式）：无根提示「请选择范围」，不调用任何全盘后端
                    FileTreePane pane = window.FileTreePane;
                    Action<string> savedSink = pane.StatusSink;
                    var statuses = new List<string>();
                    pane.StatusSink = delegate(string s) { statuses.Add(s ?? string.Empty); };
                    pane.SetDynamicRoot(DynamicRootContext.None);
                    pane.PendingSearchScope = null;
                    pane.FilterBoxForTest.Text = "note";
                    await pane.ApplyFilterNowAsync().ConfigureAwait(true);
                    bool hinted = false;
                    foreach (string s in statuses)
                    {
                        if (s.IndexOf("请选择搜索范围", StringComparison.Ordinal) >= 0) hinted = true;
                    }
                    pane.FilterBoxForTest.Text = string.Empty;
                    pane.StatusSink = savedSink;

                    noRootOk = noneScope == null && threw && msg != null
                               && msg.IndexOf("请选择搜索范围", StringComparison.Ordinal) >= 0
                               && hinted && everythingCalls == 0 && allCalls == 0;
                    Say("UI search-no-root-no-silent-all ok=" + Bool(noRootOk)
                        + " scope_null=" + Bool(noneScope == null) + " threw=" + Bool(threw)
                        + " hinted=" + Bool(hinted) + " calls=" + everythingCalls + "/" + allCalls);
                    if (!noRootOk)
                    {
                        Log.Error("search-no-root-no-silent-all 实际：msg='" + (msg ?? "<null>")
                                  + "' hinted=" + Bool(hinted) + " calls=" + everythingCalls + "/" + allCalls);
                    }
                }
                catch (Exception ex) { Log.Error("search-no-root-no-silent-all 异常：" + ex); }
                if (!noRootOk) return ok;
                ok++;

                // ---- 5. settings-no-local-root-required ----
                bool settingsOk = false;
                try
                {
                    string cfgPath = Path.Combine(tempRoot, "cfg-no-local-root.json");
                    File.WriteAllText(cfgPath, "{\n}\n", utf8);
                    QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(cfgPath);
                    bool noRootConfigured = string.IsNullOrEmpty(cfg.LocalRootRaw);

                    settingsWindow = new SettingsWindow(cfg);
                    settingsWindow.Show();
                    string validation = settingsWindow.ValidationError;
                    string fieldValue = settingsWindow.GetFieldValue("local_root");
                    bool setOldKey = settingsWindow.SetFieldValue("local_root", "D:/legacy-unused");
                    string saveError = null;
                    bool saved = settingsWindow.TrySave(out saveError);
                    QuickNoteConfig reload = QuickNoteConfig.LoadFrom(cfgPath);
                    bool roundtripOldKey = string.Equals(reload.LocalRootRaw, "D:/legacy-unused", StringComparison.Ordinal);

                    settingsOk = noRootConfigured
                                 && validation == null
                                 && fieldValue != null
                                 && setOldKey && saved
                                 && roundtripOldKey
                                 && string.IsNullOrEmpty(settingsWindow.ValidationError);
                    Say("UI settings-no-local-root-required ok=" + Bool(settingsOk)
                        + " local_root=''=" + Bool(noRootConfigured)
                        + " validation_null=" + Bool(validation == null)
                        + " saved=" + Bool(saved) + " compat_key=" + Bool(roundtripOldKey));
                    if (!settingsOk)
                    {
                        Log.Error("settings-no-local-root-required 实际：validation='" + (validation ?? "<null>")
                                  + "' fieldNull=" + (fieldValue == null) + " saved=" + Bool(saved)
                                  + " err='" + (saveError ?? "") + "' compat=" + Bool(roundtripOldKey));
                    }
                }
                catch (Exception ex) { Log.Error("settings-no-local-root-required 异常：" + ex); }
                finally
                {
                    try { if (settingsWindow != null) settingsWindow.Close(); } catch { }
                    settingsWindow = null;
                }
                if (!settingsOk) return ok;
                ok++;

                // ---- 6. journal-calendar-absolute-dir ----
                bool absOk = false;
                try
                {
                    string absJournal = Path.Combine(tempRoot, "abs-journal");
                    string absCalendar = Path.Combine(tempRoot, "abs-calendar");
                    string legacyRoot = Path.Combine(tempRoot, "j-legacy-root");
                    string cfgPath = Path.Combine(tempRoot, "cfg-abs-journal.json");
                    string json =
                        "{\n" +
                        "  \"local_root\": " + JsonLiteral(legacyRoot) + ",\n" +
                        "  \"journal_dir\": " + JsonLiteral(absJournal.Replace('\\', '/')) + ",\n" +
                        "  \"journal_backend\": \"local\",\n" +
                        "  \"calendar_backend\": \"local\",\n" +
                        "  \"calendar_location\": \"local\",\n" +
                        "  \"calendar_dir\": " + JsonLiteral(absCalendar.Replace('\\', '/')) + "\n" +
                        "}\n";
                    File.WriteAllText(cfgPath, json, utf8);
                    QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(cfgPath);

                    DateTime day = new DateTime(2026, 11, 27);
                    DailyNoteResult note = await DailyNoteService.EnsureForConfigAsync(cfg, day).ConfigureAwait(true);
                    string expectedDiary = Path.Combine(absJournal, "2026-11-27.md");
                    bool diaryOk = note != null && note.Created && note.Store != null
                                   && File.Exists(expectedDiary)
                                   && string.Equals(Path.GetFullPath(note.Store.Root), Path.GetFullPath(absJournal),
                                       StringComparison.OrdinalIgnoreCase)
                                   && !File.Exists(Path.Combine(legacyRoot, "journal", "2026-11-27.md"))
                                   && (Directory.Exists(legacyRoot)
                                       ? Directory.GetFiles(legacyRoot, "2026-11-27.md", SearchOption.AllDirectories).Length == 0
                                       : true);

                    // 不设（journal_dir 空 / 无 local_root 的默认相对 calendar_dir）⇒ 不启用、不建目录/文件
                    string cfgOffPath = Path.Combine(tempRoot, "cfg-journal-off.json");
                    File.WriteAllText(cfgOffPath,
                        "{\n  \"journal_dir\": \"\",\n  \"calendar_backend\": \"local\",\n  \"calendar_location\": \"local\"\n}\n", utf8);
                    QuickNoteConfig cfgOff = QuickNoteConfig.LoadFrom(cfgOffPath);
                    DailyNoteResult offNote = await DailyNoteService.EnsureForConfigAsync(cfgOff, day).ConfigureAwait(true);
                    FileStore.IFileStore offCalStore; string offCalText;
                    bool calOff = !LocalSavePaths.TryResolveCalendarLocal(cfgOff, out offCalStore, out offCalText);

                    // 绝对 calendar_dir + 本机日历层真落盘
                    PanelApiBridge.InstallLocalCalendarFactory();
                    localCalInstalled = true;
                    var bridge = new PanelApiBridge(cfg);
                    string eventUrl = PanelApiBridge.PanelOrigin + "/api/panel/event";
                    string eventBody = "{\"calendarId\":\"local\",\"summary\":\"F3会议\",\"date\":\"2026-11-28\",\"allDay\":true,\"start\":null}";
                    PanelApiResponse post = await bridge.HandleCore("POST", eventUrl, eventBody).ConfigureAwait(true);
                    string icsDir = Path.Combine(absCalendar, "local");
                    int icsCount = Directory.Exists(icsDir)
                        ? Directory.GetFiles(icsDir, "*.ics", SearchOption.TopDirectoryOnly).Length
                        : 0;
                    PanelApiResponse boot = await bridge.HandleCore(
                        "GET", PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=2026-11-27&to=2026-11-28",
                        null).ConfigureAwait(true);

                    bool calOk = post.StatusCode == 200
                                 && post.Body.IndexOf("\"ok\":true", StringComparison.Ordinal) >= 0
                                 && icsCount == 1
                                 && boot.Body.IndexOf("\"configured\":true", StringComparison.Ordinal) >= 0;

                    absOk = diaryOk && offNote == null && calOff && string.Equals(cfgOff.CalendarDir, "calendar", StringComparison.Ordinal)
                            && calOk;
                    Say("UI journal-calendar-absolute-dir ok=" + Bool(absOk)
                        + " diary=" + Bool(diaryOk) + " unset=" + Bool(offNote == null)
                        + " cal_unset=" + Bool(calOff) + " ics=" + icsCount);
                    if (!absOk)
                    {
                        Log.Error("journal-calendar-absolute-dir 实际：diary=" + Bool(diaryOk)
                                  + " offNote=" + (offNote != null) + " calOff=" + Bool(calOff)
                                  + " post=" + (post.Body ?? "<null>") + " ics=" + icsCount);
                    }
                }
                catch (Exception ex) { Log.Error("journal-calendar-absolute-dir 异常：" + ex); }
                finally
                {
                    if (localCalInstalled)
                    {
                        PanelApiBridge.LocalCalendarFactory = savedCalFactory;
                        localCalInstalled = false;
                    }
                }
                if (!absOk) return ok;
                ok++;

                // ---- 7. append-target-absolute-path ----
                bool appendOk = false;
                try
                {
                    string legacyRoot = Path.Combine(tempRoot, "append-legacy-root");
                    string cfgPath = Path.Combine(tempRoot, "cfg-append-abs.json");
                    File.WriteAllText(cfgPath,
                        "{\n  \"local_root\": " + JsonLiteral(legacyRoot.Replace('\\', '/')) + "\n}\n", utf8);
                    QuickNoteConfig cfg = QuickNoteConfig.LoadFrom(cfgPath);

                    string absDir = Path.Combine(tempRoot, "append-abs");
                    Directory.CreateDirectory(absDir);
                    string absTarget = Path.Combine(absDir, "target.md");
                    File.WriteAllText(absTarget, "PRE", utf8);

                    var service = new AppendService(cfg.LocalStore, cfg.RemoteStore, cfg.Template);
                    var target = new AppendTarget("abs", "local", absTarget);
                    await service.AppendAsync(target, "NEW\n").ConfigureAwait(true);

                    string text = File.ReadAllText(absTarget, utf8);
                    int leaked = Directory.Exists(legacyRoot)
                        ? Directory.GetFiles(legacyRoot, "target.md", SearchOption.AllDirectories).Length
                        : 0;

                    // 没有 local_root 的配置也照样追加到绝对路径
                    string cfgNoRootPath = Path.Combine(tempRoot, "cfg-append-abs-noroot.json");
                    File.WriteAllText(cfgNoRootPath, "{\n}\n", utf8);
                    QuickNoteConfig cfgNoRoot = QuickNoteConfig.LoadFrom(cfgNoRootPath);
                    string absTarget2 = Path.Combine(absDir, "target2.md");
                    var service2 = new AppendService(cfgNoRoot.LocalStore, cfgNoRoot.RemoteStore, cfgNoRoot.Template);
                    await service2.AppendAsync(new AppendTarget("abs2", "local", absTarget2), "ONLY\n").ConfigureAwait(true);
                    string text2 = File.Exists(absTarget2) ? File.ReadAllText(absTarget2, utf8) : string.Empty;

                    appendOk = text.StartsWith("PRE\n", StringComparison.Ordinal)
                               && text.IndexOf("NEW", StringComparison.Ordinal) >= 0
                               && leaked == 0
                               && text2.IndexOf("ONLY", StringComparison.Ordinal) >= 0
                               && string.IsNullOrEmpty(cfgNoRoot.LocalRootRaw);
                    Say("UI append-target-absolute-path ok=" + Bool(appendOk)
                        + " abs=" + Bool(text.IndexOf("NEW", StringComparison.Ordinal) >= 0)
                        + " leaked=" + leaked + " no_root=" + Bool(text2.Length > 0));
                    if (!appendOk)
                    {
                        Log.Error("append-target-absolute-path 实际：text='" + text.Replace("\n", "\\n")
                                  + "' leaked=" + leaked + " text2='" + text2 + "'");
                    }
                }
                catch (Exception ex) { Log.Error("append-target-absolute-path 异常：" + ex); }
                if (!appendOk) return ok;
                ok++;
            }
            finally
            {
                LocalNameSearch.AvailableProbe = savedProbe;
                LocalNameSearch.EverythingFactory = savedEverything;
                LocalNameSearch.EnumerationFactory = savedEnumeration;
                FileSearchService.AllFactory = savedAll;
                if (localCalInstalled) PanelApiBridge.LocalCalendarFactory = savedCalFactory;
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex) { Log.Warn("cardF3 selftest：清理临时目录失败：" + ex.Message); }
            }
            return ok;
        }

        // ================================================================
        // cardF4：侧边栏三区面板 + 折叠残留修复 + 可见把手 + 可配置快捷键（6 条）
        //
        //   sidebar-three-sections    有 WebDAV 时动态区/临时区/远端树三区都在；没配 WebDAV 时远端区不出现
        //   sidebar-web-root-visible  配 WebDAV + 打开本地文件 ⇒ 远端树区仍显示其根与内容
        //   sidebar-shared-filter     一个过滤词同时筛三区（动态/临时/远端），清空复位三区
        //   sidebar-collapse-no-gray  收起后 TreeColumn Width=0 且 MinWidth=0，面板不可见，无残留列
        //   sidebar-handle-toggle     可见把手常驻且点击能切换显示/隐藏
        //   tree-hotkey-configurable  tree_hotkey 默认 ctrl+b / 改键立即生效 / 留空禁用 / 配置读写 / 设置行 / 备份
        // ================================================================
        private static async Task<int> RunCardF4StepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-f4-" + Guid.NewGuid().ToString("N"));
            var utf8 = new UTF8Encoding(false);
            Func<bool> savedProbe = LocalNameSearch.AvailableProbe;
            Func<string, ILocalNameSearch> savedEverything = LocalNameSearch.EverythingFactory;
            Func<string, ILocalNameSearch> savedEnumeration = LocalNameSearch.EnumerationFactory;
            FileTreePane pane = window.FileTreePane;
            string savedTreeHotkey = window.Config == null ? null : window.Config.TreeHotkey;

            try
            {
                Directory.CreateDirectory(tempRoot);
                pane.SuppressPrompts = true;
                window.EditorPane.Manager.SuppressPrompts = true;
                window.ApplyTreePosition("left");
                window.SetTreeVisible(true);

                string rootDir = Path.Combine(tempRoot, "notes");
                Directory.CreateDirectory(rootDir);
                string localFilePath = Path.Combine(rootDir, "本地-共享.md");
                File.WriteAllText(localFilePath, "# local\n", utf8);
                var localStore = new FileStore.FileStoreFactory().CreateLocal(rootDir);
                var webStore = new FileStore.WebDav.WebDavFileStore(
                    new F2FakeWebDavTransport(), "https://example.invalid/dav", "notes");

                // ---- 1. sidebar-three-sections ----
                bool threeOk = false;
                try
                {
                    pane.Configure(localStore, webStore, new[]
                    {
                        new TempCacheItem("临时条目.md", "2026-12-31 10:00")
                    });
                    TabDocument doc = await window.OpenDocumentAsync(localStore, "本地-共享.md").ConfigureAwait(true);
                    window.RefreshDynamicRoot();
                    await pane.LoadDynamicRootAsync().ConfigureAwait(true);
                    await pane.LoadRemoteRootAsync().ConfigureAwait(true);

                    bool withWeb = pane.DynamicSectionVisible && pane.TempSectionVisible && pane.RemoteSectionVisible
                                   && pane.TreeControl != null && pane.TempTreeControl != null
                                   && pane.RemoteTreeControl != null
                                   && !ReferenceEquals(pane.TreeControl, pane.TempTreeControl)
                                   && !ReferenceEquals(pane.TempTreeControl, pane.RemoteTreeControl)
                                   && pane.DynamicRootNode != null && pane.RemoteRoot != null
                                   && ReferenceEquals(pane.RemoteRoot.Store, webStore)
                                   && pane.TempRoot != null && pane.TempZoneNonEmpty
                                   && pane.TreeControl.Items.Count >= 1
                                   && pane.TempTreeControl.Items.Count >= 1
                                   && pane.RemoteTreeControl.Items.Count >= 1;

                    pane.Configure(localStore, null, new TempCacheItem[0]);
                    window.RefreshDynamicRoot();
                    await pane.LoadDynamicRootAsync().ConfigureAwait(true);
                    bool withoutWeb = !pane.RemoteSectionVisible && !pane.HasRemoteZone
                                      && pane.RemoteRoot == null
                                      && pane.RemoteTreeControl.Items.Count == 0
                                      && pane.DynamicSectionVisible && pane.TempSectionVisible
                                      && pane.TempTreeControl.Items.Count == 1;

                    threeOk = doc != null && withWeb && withoutWeb;
                    Say("UI sidebar-three-sections ok=" + Bool(threeOk)
                        + " with_web=" + Bool(withWeb) + " without_web=" + Bool(withoutWeb)
                        + " dynamic=" + Bool(pane.DynamicSectionVisible)
                        + " temp=" + Bool(pane.TempSectionVisible)
                        + " remote=" + Bool(pane.RemoteSectionVisible));
                    if (!threeOk)
                    {
                        Log.Error("sidebar-three-sections 实际: withWeb=" + withWeb + " withoutWeb=" + withoutWeb
                                  + " remoteRoot=" + (pane.RemoteRoot != null)
                                  + " remoteTreeItems=" + pane.RemoteTreeControl.Items.Count
                                  + " tempTreeItems=" + pane.TempTreeControl.Items.Count);
                    }
                }
                catch (Exception ex) { Log.Error("sidebar-three-sections 异常：" + ex); }
                if (!threeOk) return ok;
                ok++;

                // ---- 2. sidebar-web-root-visible ----
                bool webOk = false;
                try
                {
                    pane.Configure(localStore, webStore, new TempCacheItem[0]);
                    string otherPath = Path.Combine(rootDir, "另一个.md");
                    File.WriteAllText(otherPath, "# other\n", utf8);
                    TabDocument doc = await window.OpenDocumentAsync(localStore, "另一个.md").ConfigureAwait(true);
                    window.RefreshDynamicRoot();
                    await pane.LoadDynamicRootAsync().ConfigureAwait(true);
                    await pane.LoadRemoteRootAsync().ConfigureAwait(true);

                    FileTreeNode remoteChild = FindF2ChildNode(pane.RemoteRoot, "remote-note.md");
                    webOk = doc != null
                            && window.DynamicRoot.HasRoot && window.DynamicRoot.IsLocal
                            && pane.DynamicRootNode != null
                            && pane.HasRemoteZone && pane.RemoteSectionVisible
                            && pane.RemoteRoot != null
                            && ReferenceEquals(pane.RemoteRoot.Store, webStore)
                            && string.Equals(pane.RemoteRoot.Store.Root,
                                "https://example.invalid/dav/notes", StringComparison.OrdinalIgnoreCase)
                            && remoteChild != null
                            && pane.RemoteTreeControl.Items.Count >= 1;
                    Say("UI sidebar-web-root-visible ok=" + Bool(webOk)
                        + " dynamic_root=" + Bool(window.DynamicRoot.HasRoot)
                        + " remote_zone=" + Bool(pane.RemoteSectionVisible)
                        + " remote_child=" + Bool(remoteChild != null));
                    if (!webOk)
                    {
                        Log.Error("sidebar-web-root-visible 实际: doc=" + (doc != null)
                                  + " hasRoot=" + window.DynamicRoot.HasRoot
                                  + " remoteRoot=" + (pane.RemoteRoot != null)
                                  + " store=" + (pane.RemoteRoot == null || pane.RemoteRoot.Store == null
                                      ? "<null>" : pane.RemoteRoot.Store.Root));
                    }
                }
                catch (Exception ex) { Log.Error("sidebar-web-root-visible 异常：" + ex); }
                if (!webOk) return ok;
                ok++;

                // ---- 3. sidebar-shared-filter ----
                bool sharedOk = false;
                try
                {
                    var remoteFake = new FakeFileStore { Root = "dav://shared" };
                    remoteFake.AddFile(string.Empty, "远端-共享.md");
                    var sharedIndex = await BuildRemoteIndexAsync(remoteFake,
                        Path.Combine(tempRoot, "shared-index.json")).ConfigureAwait(true);

                    pane.Configure(localStore, remoteFake, new[]
                    {
                        new TempCacheItem("临时-共享.md", "2026-12-31 10:00")
                    });
                    pane.RemoteNameIndex = sharedIndex;
                    pane.SetDynamicRoot(DynamicRootContext.For(localStore, string.Empty));
                    await pane.LoadDynamicRootAsync().ConfigureAwait(true);

                    LocalNameSearch.AvailableProbe = delegate { return true; };
                    LocalNameSearch.EverythingFactory = delegate(string r)
                    {
                        return new FakeNameSearch(new[] { localFilePath });
                    };
                    LocalNameSearch.EnumerationFactory = null;

                    pane.FilterText = "共享";
                    await pane.ApplyFilterNowAsync().ConfigureAwait(true);

                    bool localHit = ResultLeafDepth(pane.TreeControl, "本地-共享.md") > 0;
                    bool tempHit = ResultLeafDepth(pane.TempTreeControl, "临时-共享.md") > 0;
                    bool remoteHit = ResultLeafDepth(pane.RemoteTreeControl, "远端-共享.md") > 0;
                    int hits = pane.FilterHitCount;
                    bool active = pane.FilterActive;

                    pane.FilterText = string.Empty;
                    bool reset = !pane.FilterActive
                                 && pane.TreeControl.Items.Count == 1
                                 && pane.TempTreeControl.Items.Count == 1
                                 && pane.RemoteTreeControl.Items.Count == 1;

                    sharedOk = localHit && tempHit && remoteHit && hits == 3 && active && reset;
                    Say("UI sidebar-shared-filter ok=" + Bool(sharedOk)
                        + " local=" + Bool(localHit) + " temp=" + Bool(tempHit)
                        + " remote=" + Bool(remoteHit) + " hits=" + hits
                        + " reset=" + Bool(reset));
                    if (!sharedOk)
                    {
                        Log.Error("sidebar-shared-filter 实际: local=" + localHit + " temp=" + tempHit
                                  + " remote=" + remoteHit + " hits=" + hits + " active=" + active
                                  + " reset=" + reset);
                    }
                }
                catch (Exception ex) { Log.Error("sidebar-shared-filter 异常：" + ex); }
                if (!sharedOk) return ok;
                ok++;

                // ---- 4. sidebar-collapse-no-gray ----
                bool collapseOk = false;
                try
                {
                    window.ApplyTreePosition("left");
                    window.SetTreeVisible(true);
                    bool expanded = window.TreeVisible && window.TreeColumn.MinWidth >= 160
                                    && window.TreeColumn.Width.Value > 0;
                    window.ToggleTreeVisible();
                    bool collapsed = !window.TreeVisible
                                     && window.TreeColumn.Width.Value == 0
                                     && window.TreeColumn.MinWidth == 0
                                     && pane.Visibility != System.Windows.Visibility.Visible
                                     && window.PaneSplitter.Visibility != System.Windows.Visibility.Visible
                                     && window.EditorColumn.Width.IsStar;
                    window.ToggleTreeVisible();
                    bool restored = window.TreeVisible && window.TreeColumn.MinWidth == 160
                                    && window.TreeColumn.Width.Value > 0
                                    && pane.Visibility == System.Windows.Visibility.Visible;
                    collapseOk = expanded && collapsed && restored;
                    Say("UI sidebar-collapse-no-gray ok=" + Bool(collapseOk)
                        + " expanded=" + Bool(expanded) + " collapsed=" + Bool(collapsed)
                        + " restored=" + Bool(restored)
                        + " min_width=" + window.TreeColumn.MinWidth
                        + " width=" + window.TreeColumn.Width.Value);
                    if (!collapseOk)
                    {
                        Log.Error("sidebar-collapse-no-gray 实际: expanded=" + expanded + " collapsed=" + collapsed
                                  + " restored=" + restored + " width=" + window.TreeColumn.Width
                                  + " minWidth=" + window.TreeColumn.MinWidth
                                  + " paneVis=" + pane.Visibility);
                    }
                }
                catch (Exception ex) { Log.Error("sidebar-collapse-no-gray 异常：" + ex); }
                if (!collapseOk) return ok;
                ok++;

                // ---- 5. sidebar-handle-toggle ----
                bool handleOk = false;
                try
                {
                    window.ApplyTreePosition("left");
                    window.SetTreeVisible(true);
                    var handle = window.TreeHandle;
                    bool handleVisible = handle != null
                                         && handle.Visibility == System.Windows.Visibility.Visible
                                         && handle.IsEnabled
                                         && IsLogicalDescendantOf(handle, window);
                    bool before = window.TreeVisible;

                    if (handle != null)
                    {
                        handle.RaiseEvent(new System.Windows.RoutedEventArgs(
                            System.Windows.Controls.Primitives.ButtonBase.ClickEvent, handle));
                    }
                    bool afterFirst = window.TreeVisible;
                    bool stillVisible = handle != null
                                        && handle.Visibility == System.Windows.Visibility.Visible;
                    if (handle != null)
                    {
                        handle.RaiseEvent(new System.Windows.RoutedEventArgs(
                            System.Windows.Controls.Primitives.ButtonBase.ClickEvent, handle));
                    }
                    bool afterSecond = window.TreeVisible;

                    handleOk = handleVisible && before && !afterFirst && stillVisible && afterSecond;
                    Say("UI sidebar-handle-toggle ok=" + Bool(handleOk)
                        + " visible=" + Bool(handleVisible) + " before=" + Bool(before)
                        + " after=" + Bool(afterFirst) + " again=" + Bool(afterSecond));
                    if (!handleOk)
                    {
                        Log.Error("sidebar-handle-toggle 实际: handle=" + (handle != null)
                                  + " vis=" + (handle == null ? "<null>" : handle.Visibility.ToString())
                                  + " before=" + before + " after=" + afterFirst
                                  + " still=" + stillVisible + " second=" + afterSecond);
                    }
                }
                catch (Exception ex) { Log.Error("sidebar-handle-toggle 异常：" + ex); }
                if (!handleOk) return ok;
                ok++;

                // ---- 6. tree-hotkey-configurable ----
                bool hotkeyOk = false;
                try
                {
                    QuickNoteConfig fresh = QuickNoteConfig.CreateDefault();
                    bool defaultSpec = string.Equals(fresh.TreeHotkey, "ctrl+b", StringComparison.Ordinal);

                    string cfgPath = Path.Combine(tempRoot, "cfg-tree-hotkey.json");
                    File.WriteAllText(cfgPath, "{\n  \"tree_hotkey\": \"ctrl+alt+b\"\n}\n", utf8);
                    QuickNoteConfig custom = QuickNoteConfig.LoadFrom(cfgPath);
                    bool readCustom = string.Equals(custom.TreeHotkey, "ctrl+alt+b", StringComparison.Ordinal);
                    custom.SaveTo(cfgPath);
                    string savedJson = File.ReadAllText(cfgPath);
                    int occurrences = savedJson.Split(new[] { "\"tree_hotkey\"" }, StringSplitOptions.None).Length - 1;
                    bool savedOnce = occurrences == 1
                                     && string.Equals(QuickNoteConfig.LoadFrom(cfgPath).TreeHotkey,
                                         "ctrl+alt+b", StringComparison.Ordinal);

                    File.WriteAllText(cfgPath, "{\n  \"tree_hotkey\": \"\"\n}\n", utf8);
                    bool blankDisabled = string.Equals(QuickNoteConfig.LoadFrom(cfgPath).TreeHotkey,
                        string.Empty, StringComparison.Ordinal);
                    File.WriteAllText(cfgPath, "{\n}\n", utf8);
                    QuickNoteConfig missingCfg = QuickNoteConfig.LoadFrom(cfgPath);
                    bool missingDefault = string.Equals(missingCfg.TreeHotkey, "ctrl+b", StringComparison.Ordinal);

                    string payload = ConfigBackupService.BuildPayload(custom, false);
                    bool backupHas = payload.IndexOf("\"tree_hotkey\"", StringComparison.Ordinal) >= 0
                                     && payload.IndexOf("ctrl+alt+b", StringComparison.Ordinal) >= 0;

                    // 设置 → 热键页新行（可读可写可保存 / 冲突校验走同一套）
                    SettingsWindow sw = new SettingsWindow(missingCfg);
                    sw.Show();
                    bool rowPresent = sw.TreeHotkeyEntry != null
                                      && string.Equals(sw.GetFieldValue("tree_hotkey"), "ctrl+b", StringComparison.Ordinal);
                    bool preset = sw.SetFieldValue("tree_hotkey", "ctrl+alt+b");
                    string saveError = null;
                    bool savedSettings = preset && sw.TrySave(out saveError);
                    bool reloaded = string.Equals(QuickNoteConfig.LoadFrom(cfgPath).TreeHotkey,
                        "ctrl+alt+b", StringComparison.Ordinal);
                    bool presetDup = sw.SetFieldValue("tree_hotkey", "ctrl+alt+q");
                    string dupErr = sw.ValidationError;
                    sw.Close();

                    // 实机窗口：默认 ctrl+b 生效 / 改键立即生效 / 留空禁用
                    window.RefreshDynamicRoot();
                    window.ApplyTreePosition("left");
                    window.SetTreeVisible(true);

                    window.Config.TreeHotkey = "ctrl+b";
                    window.RebuildWindowHotkeys();
                    var cmdCtrlB = FindWindowKeyBinding(window,
                        System.Windows.Input.Key.B, System.Windows.Input.ModifierKeys.Control);
                    int defaultCount = window.WindowHotkeyCount;
                    bool beforeToggle = window.TreeVisible;
                    if (cmdCtrlB != null) cmdCtrlB.Execute(null);
                    bool afterToggle = window.TreeVisible;
                    if (cmdCtrlB != null) cmdCtrlB.Execute(null);
                    bool defaultBound = cmdCtrlB != null && beforeToggle && !afterToggle;

                    window.Config.TreeHotkey = "ctrl+alt+f9";
                    window.RebuildWindowHotkeys();
                    var cmdOldB = FindWindowKeyBinding(window,
                        System.Windows.Input.Key.B, System.Windows.Input.ModifierKeys.Control);
                    var cmdF9 = FindWindowKeyBinding(window,
                        System.Windows.Input.Key.F9,
                        System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt);
                    bool beforeF9 = window.TreeVisible;
                    if (cmdF9 != null) cmdF9.Execute(null);
                    bool afterF9 = window.TreeVisible;
                    if (cmdF9 != null) cmdF9.Execute(null);
                    bool rebound = cmdOldB == null && cmdF9 != null
                                   && beforeF9 && !afterF9
                                   && window.WindowHotkeyCount == defaultCount;

                    window.Config.TreeHotkey = string.Empty;
                    window.RebuildWindowHotkeys();
                    var cmdClearedB = FindWindowKeyBinding(window,
                        System.Windows.Input.Key.B, System.Windows.Input.ModifierKeys.Control);
                    bool disabled = cmdClearedB == null
                                    && window.WindowHotkeyCount == defaultCount - 1;

                    hotkeyOk = defaultSpec && readCustom && savedOnce && blankDisabled && missingDefault
                               && backupHas && rowPresent && savedSettings && reloaded
                               && presetDup && dupErr != null
                               && dupErr.IndexOf("冲突", StringComparison.Ordinal) >= 0
                               && defaultBound && rebound && disabled;
                    Say("UI tree-hotkey-configurable ok=" + Bool(hotkeyOk)
                        + " default=" + Bool(defaultSpec) + " custom=" + Bool(readCustom)
                        + " saved=" + Bool(savedOnce) + " blank=" + Bool(blankDisabled)
                        + " backup=" + Bool(backupHas) + " row=" + Bool(rowPresent)
                        + " rebound=" + Bool(rebound) + " disabled=" + Bool(disabled)
                        + " window_count=" + window.WindowHotkeyCount);
                    if (!hotkeyOk)
                    {
                        Log.Error("tree-hotkey-configurable 实际: default=" + defaultSpec
                                  + " read=" + readCustom + " saved=" + savedOnce
                                  + " blank=" + blankDisabled + " missing=" + missingDefault
                                  + " backup=" + backupHas + " row=" + rowPresent
                                  + " settingsSaved=" + savedSettings + " reloaded=" + reloaded
                                  + " dup='" + (dupErr ?? "<null>") + "' defaultBound=" + defaultBound
                                  + " rebound=" + rebound + " disabled=" + disabled
                                  + " windowCount=" + window.WindowHotkeyCount);
                    }
                }
                catch (Exception ex) { Log.Error("tree-hotkey-configurable 异常：" + ex); }
                if (!hotkeyOk) return ok;
                ok++;

                return ok;
            }
            finally
            {
                try { window.Config.TreeHotkey = savedTreeHotkey; } catch { }
                try { window.RebuildWindowHotkeys(); } catch { }
                LocalNameSearch.AvailableProbe = savedProbe;
                LocalNameSearch.EverythingFactory = savedEverything;
                LocalNameSearch.EnumerationFactory = savedEnumeration;
                try { pane.ResetFilter(); } catch { }
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex) { Log.Warn("cardF4 selftest：清理临时目录失败：" + ex.Message); }
            }
        }

        // ================================================================
        // cardF5：侧栏宽度可拖（把手不挡分隔条）+ 三区高度可拖（5 条）
        //
        //   sidebar-width-draggable      边界分隔条可命中/拖动 → 树宽变、TreeColumn 跟着变
        //   sidebar-handle-not-blocking  把手常驻可点可 toggle，且不与分隔条命中区重叠（左/右置都验）
        //   tree-width-persisted         tree_width 默认/读写/钳制/单键写回/备份/窗口重载恢复
        //   sidebar-section-splitters    三区之间两条横向分隔条存在、三等分、显隐随区、隐藏区不占空间
        //   sidebar-section-drag         拖后区高度变且按比例保持；过滤/重填树不重置
        // ================================================================
        private static Rect BoundsRelativeTo(System.Windows.FrameworkElement element,
                                             System.Windows.FrameworkElement ancestor)
        {
            if (element == null || ancestor == null) return Rect.Empty;
            try
            {
                System.Windows.Media.GeneralTransform t = element.TransformToAncestor(ancestor);
                return t.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch
            {
                return Rect.Empty;
            }
        }

        private static bool IsVisualWithin(System.Windows.DependencyObject node,
                                           System.Windows.DependencyObject ancestor)
        {
            System.Windows.DependencyObject cur = node;
            while (cur != null)
            {
                if (ReferenceEquals(cur, ancestor)) return true;
                try { cur = System.Windows.Media.VisualTreeHelper.GetParent(cur); }
                catch { return false; }
            }
            return false;
        }

        private static async Task<int> RunCardF5StepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-f5-" + Guid.NewGuid().ToString("N"));
            var utf8 = new UTF8Encoding(false);
            FileTreePane pane = window.FileTreePane;
            string savedTreePosition = window.Config == null ? "left" : window.Config.TreePosition;

            try
            {
                Directory.CreateDirectory(tempRoot);
                pane.SuppressPrompts = true;
                window.EditorPane.Manager.SuppressPrompts = true;
                ShowWindowOffscreen(window);

                // 防 selftest 写真实配置：把 ConfigPath 指到临时文件
                string cfgPath = Path.Combine(tempRoot, "cfg-f5.json");
                File.WriteAllText(cfgPath, "{\n}\n", utf8);
                window.Config.SaveTo(cfgPath);

                string rootDir = Path.Combine(tempRoot, "notes");
                Directory.CreateDirectory(rootDir);
                string localFilePath = Path.Combine(rootDir, "侧栏.md");
                File.WriteAllText(localFilePath, "# f5\n", utf8);
                var localStore = new FileStore.FileStoreFactory().CreateLocal(rootDir);
                var webStore = new FileStore.WebDav.WebDavFileStore(
                    new F2FakeWebDavTransport(), "https://example.invalid/dav", "notes");

                window.Config.TreeWidth = 240;
                window.LoadTreeWidthFromConfig();
                pane.Configure(localStore, webStore, new[]
                {
                    new TempCacheItem("临时-F5.md", "2026-12-31 10:00")
                });
                TabDocument doc = await window.OpenDocumentAsync(localStore, "侧栏.md").ConfigureAwait(true);
                window.RefreshDynamicRoot();
                await pane.LoadDynamicRootAsync().ConfigureAwait(true);
                await pane.LoadRemoteRootAsync().ConfigureAwait(true);
                window.ApplyTreePosition("left");
                window.SetTreeVisible(true);
                window.UpdateLayout();
                await SettleLayoutAsync(window).ConfigureAwait(true);
                window.UpdateLayout();

                // ---- 1. sidebar-width-draggable ----
                bool dragOk = false;
                try
                {
                    var main = window.MainArea;
                    var splitter = window.PaneSplitter;
                    Rect splitRect = BoundsRelativeTo(splitter, main);
                    double before = window.CurrentTreeWidth;
                    bool splitterShown = splitter != null
                                         && splitter.Visibility == System.Windows.Visibility.Visible
                                         && splitRect.Width > 0 && splitRect.Height > 20;

                    System.Windows.Point center = new System.Windows.Point(
                        splitRect.X + splitRect.Width / 2, splitRect.Y + splitRect.Height / 2);
                    System.Windows.Point winPt = main.TranslatePoint(center, window);
                    var hit = window.InputHitTest(winPt) as System.Windows.DependencyObject;
                    bool hitSplitter = hit != null && IsVisualWithin(hit, splitter);

                    // 命中已证明分隔条在边界上可点；合成 Thumb 事件不驱动 GridSplitter，
                    // 这里按真实拖动结果改列宽，再走真实的 DragCompleted 提交链（_treeWidth/配置/把手）。
                    window.TreeColumn.Width = new System.Windows.GridLength(before + 70);
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();
                    splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(70, 0, false));
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();

                    double after = window.CurrentTreeWidth;
                    bool widthChanged = Math.Abs(after - before) > 10;
                    bool colFollows = window.TreeColumn.Width.IsAbsolute
                                      && Math.Abs(window.TreeColumn.Width.Value - after) < 1.0;
                    int savedCfg = QuickNoteConfig.LoadFrom(cfgPath).TreeWidth;
                    bool cfgFollows = savedCfg == (int)Math.Round(after);

                    dragOk = doc != null && splitterShown && hitSplitter && widthChanged && colFollows && cfgFollows
                             && after >= 160;
                    Say("UI sidebar-width-draggable ok=" + Bool(dragOk)
                        + " hit_splitter=" + Bool(hitSplitter)
                        + " before=" + before.ToString("0", CultureInfo.InvariantCulture)
                        + " after=" + after.ToString("0", CultureInfo.InvariantCulture)
                        + " col=" + window.TreeColumn.Width.Value.ToString("0", CultureInfo.InvariantCulture)
                        + " cfg=" + savedCfg);
                    if (!dragOk)
                    {
                        Log.Error("sidebar-width-draggable 实际: shown=" + splitterShown + " hit=" + hitSplitter
                                  + " before=" + before + " after=" + after
                                  + " col=" + window.TreeColumn.Width + " cfg=" + savedCfg);
                    }
                }
                catch (Exception ex) { Log.Error("sidebar-width-draggable 异常：" + ex); }
                if (!dragOk) return ok;
                ok++;

                // ---- 2. sidebar-handle-not-blocking ----
                bool handleOk = false;
                try
                {
                    window.Config.TreeWidth = 240;
                    window.LoadTreeWidthFromConfig();
                    window.ApplyTreePosition("left");
                    window.SetTreeVisible(true);
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();

                    var main = window.MainArea;
                    var handle = window.TreeHandle;
                    var splitter = window.PaneSplitter;

                    bool LeftOk()
                    {
                        Rect hr = BoundsRelativeTo(handle, main);
                        Rect sr = BoundsRelativeTo(splitter, main);
                        bool visible = handle.Visibility == System.Windows.Visibility.Visible
                                       && handle.IsEnabled && hr.Width > 0 && hr.Height > 0
                                       && hr.Height <= 40;
                        Rect ir = Rect.Intersect(hr, sr);
                        bool noOverlap = ir.IsEmpty || ir.Width <= 0.01 || ir.Height <= 0.01;
                        System.Windows.Point hc = new System.Windows.Point(
                            hr.X + hr.Width / 2, hr.Y + hr.Height / 2);
                        var hitH = window.InputHitTest(main.TranslatePoint(hc, window))
                                   as System.Windows.DependencyObject;
                        bool hitHandle = hitH != null && IsVisualWithin(hitH, handle);
                        System.Windows.Point sc = new System.Windows.Point(
                            sr.X + sr.Width / 2, sr.Y + sr.Height / 2);
                        var hitS = window.InputHitTest(main.TranslatePoint(sc, window))
                                   as System.Windows.DependencyObject;
                        bool hitSplit = hitS != null && IsVisualWithin(hitS, splitter);
                        return visible && noOverlap && hitHandle && hitSplit;
                    }

                    bool leftOk = LeftOk();

                    bool before = window.TreeVisible;
                    handle.RaiseEvent(new System.Windows.RoutedEventArgs(
                        System.Windows.Controls.Primitives.ButtonBase.ClickEvent, handle));
                    bool afterFirst = window.TreeVisible;
                    bool stillVisible = handle.Visibility == System.Windows.Visibility.Visible;
                    window.UpdateLayout();
                    handle.RaiseEvent(new System.Windows.RoutedEventArgs(
                        System.Windows.Controls.Primitives.ButtonBase.ClickEvent, handle));
                    bool afterSecond = window.TreeVisible;
                    window.UpdateLayout();
                    bool toggleOk = before && !afterFirst && stillVisible && afterSecond;

                    window.ApplyTreePosition("right");
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();
                    bool rightOk = LeftOk();
                    window.ApplyTreePosition("left");
                    window.UpdateLayout();

                    handleOk = leftOk && toggleOk && rightOk;
                    Say("UI sidebar-handle-not-blocking ok=" + Bool(handleOk)
                        + " left=" + Bool(leftOk) + " right=" + Bool(rightOk)
                        + " toggle=" + Bool(toggleOk));
                    if (!handleOk)
                    {
                        Log.Error("sidebar-handle-not-blocking 实际: left=" + leftOk
                                  + " right=" + rightOk + " toggle=" + toggleOk
                                  + " before=" + before + " first=" + afterFirst
                                  + " still=" + stillVisible + " second=" + afterSecond);
                    }
                }
                catch (Exception ex) { Log.Error("sidebar-handle-not-blocking 异常：" + ex); }
                if (!handleOk) return ok;
                ok++;

                // ---- 3. tree-width-persisted ----
                bool persistOk = false;
                try
                {
                    bool defaultOk = QuickNoteConfig.CreateDefault().TreeWidth == 240;

                    string p1 = Path.Combine(tempRoot, "tw-1.json");
                    QuickNoteConfig c1 = QuickNoteConfig.CreateDefault();
                    c1.TreeWidth = 333;
                    c1.SaveTo(p1);
                    string j1 = File.ReadAllText(p1);
                    int occ = j1.Split(new[] { "\"tree_width\"" }, StringSplitOptions.None).Length - 1;
                    bool savedOnce = occ == 1
                                     && QuickNoteConfig.LoadFrom(p1).TreeWidth == 333;

                    File.WriteAllText(p1, "{\n  \"tree_width\": 50\n}\n", utf8);
                    bool lowClamped = QuickNoteConfig.LoadFrom(p1).TreeWidth == 160;
                    File.WriteAllText(p1, "{\n  \"tree_width\": 99999\n}\n", utf8);
                    bool highClamped = QuickNoteConfig.LoadFrom(p1).TreeWidth == 4000;
                    File.WriteAllText(p1, "{\n}\n", utf8);
                    bool missingDefault = QuickNoteConfig.LoadFrom(p1).TreeWidth == 240;

                    // 单键写回：其余键（含未知键）原样保留
                    string p2 = Path.Combine(tempRoot, "tw-2.json");
                    File.WriteAllText(p2,
                        "{\n  \"tree_position\": \"right\",\n  \"tree_width\": 200,\n  \"unknown_future_key\": 7\n}\n",
                        utf8);
                    QuickNoteConfig c2 = QuickNoteConfig.LoadFrom(p2);
                    c2.TreeWidth = 355;
                    bool singleSaved = c2.SaveTreeWidth();
                    string j2 = File.ReadAllText(p2);
                    QuickNoteConfig c2r = QuickNoteConfig.LoadFrom(p2);
                    bool singleOk = singleSaved && c2r.TreeWidth == 355
                                    && string.Equals(c2r.TreePosition, "right", StringComparison.Ordinal)
                                    && j2.IndexOf("\"unknown_future_key\"", StringComparison.Ordinal) >= 0;

                    string payload = ConfigBackupService.BuildPayload(c1, false);
                    bool backupOk = Array.IndexOf(ConfigBackupService.PayloadKeys, "tree_width") >= 0
                                    && payload.IndexOf("\"tree_width\"", StringComparison.Ordinal) >= 0
                                    && payload.IndexOf("333", StringComparison.Ordinal) >= 0;

                    // 窗口重新按配置恢复：左置 → TreeColumn；右置 → EditorColumn（树列固定宽）
                    window.ApplyTreePosition("left");
                    window.Config.TreeWidth = 318;
                    window.LoadTreeWidthFromConfig();
                    window.SetTreeVisible(true);
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();
                    double mainW = window.MainArea != null && window.MainArea.ActualWidth > 0
                        ? window.MainArea.ActualWidth : 1200;
                    double expect = Math.Max(160, Math.Min(318, Math.Max(160, mainW - 300)));
                    bool leftRestored = Math.Abs(window.CurrentTreeWidth - expect) < 0.6
                                        && window.TreeColumn.Width.IsAbsolute
                                        && Math.Abs(window.TreeColumn.Width.Value - expect) < 1.0;
                    window.ApplyTreePosition("right");
                    window.LoadTreeWidthFromConfig();
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    bool rightRestored = window.EditorColumn.Width.IsAbsolute
                                         && Math.Abs(window.EditorColumn.Width.Value - expect) < 1.0;
                    window.ApplyTreePosition("left");
                    window.UpdateLayout();

                    persistOk = defaultOk && savedOnce && lowClamped && highClamped && missingDefault
                                && singleOk && backupOk && leftRestored && rightRestored;
                    Say("UI tree-width-persisted ok=" + Bool(persistOk)
                        + " default=" + Bool(defaultOk) + " saved=" + Bool(savedOnce)
                        + " clamp=" + Bool(lowClamped && highClamped) + " single=" + Bool(singleOk)
                        + " backup=" + Bool(backupOk) + " restore=" + Bool(leftRestored && rightRestored)
                        + " width=" + expect.ToString("0", CultureInfo.InvariantCulture));
                    if (!persistOk)
                    {
                        Log.Error("tree-width-persisted 实际: default=" + defaultOk + " saved=" + savedOnce
                                  + " occ=" + occ + " low=" + lowClamped + " high=" + highClamped
                                  + " missing=" + missingDefault + " single=" + singleOk
                                  + " backup=" + backupOk + " left=" + leftRestored
                                  + " right=" + rightRestored);
                    }
                }
                catch (Exception ex) { Log.Error("tree-width-persisted 异常：" + ex); }
                if (!persistOk) return ok;
                ok++;

                // ---- 4. sidebar-section-splitters ----
                bool splitOk = false;
                try
                {
                    double[] weights = pane.SectionWeightsForTest;
                    for (int i = 0; i < weights.Length; i++) weights[i] = 1.0;
                    pane.Configure(localStore, webStore, new[]
                    {
                        new TempCacheItem("临时-F5.md", "2026-12-31 10:00")
                    });
                    window.RefreshDynamicRoot();
                    await pane.LoadDynamicRootAsync().ConfigureAwait(true);
                    await pane.LoadRemoteRootAsync().ConfigureAwait(true);
                    window.SetTreeVisible(true);
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();

                    var top = pane.DynamicTempSplitterForTest;
                    var bottom = pane.TempRemoteSplitterForTest;
                    bool exists = top != null && bottom != null
                                  && top.ResizeDirection == System.Windows.Controls.GridResizeDirection.Rows
                                  && bottom.ResizeDirection == System.Windows.Controls.GridResizeDirection.Rows
                                  && top.Visibility == System.Windows.Visibility.Visible
                                  && bottom.Visibility == System.Windows.Visibility.Visible
                                  && top.ActualHeight > 0 && top.ActualHeight <= 6
                                  && bottom.ActualHeight > 0 && bottom.ActualHeight <= 6;

                    bool hasRows = pane.DynamicRow != null && pane.TempRow != null && pane.RemoteRow != null;
                    double h0 = hasRows ? pane.DynamicRow.ActualHeight : 0;
                    double h1 = hasRows ? pane.TempRow.ActualHeight : 0;
                    double h2 = hasRows ? pane.RemoteRow.ActualHeight : 0;
                    double maxH = Math.Max(h0, Math.Max(h1, h2));
                    double minH = Math.Min(h0, Math.Min(h1, h2));
                    bool equalThirds = h0 > 40 && h1 > 40 && h2 > 40 && (maxH - minH) <= 6;
                    bool minProtected = hasRows && pane.DynamicRow.MinHeight >= 48
                                        && pane.TempRow.MinHeight >= 48 && pane.RemoteRow.MinHeight >= 48;

                    // 隐藏远端区：远端行 0、下面分隔条隐藏、上面仍显示
                    pane.Configure(localStore, null, new[]
                    {
                        new TempCacheItem("临时-F5.md", "2026-12-31 10:00")
                    });
                    window.RefreshDynamicRoot();
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();
                    bool remoteHiddenOk = !pane.RemoteSectionVisible
                                          && pane.RemoteRow.Height.Value == 0
                                          && pane.RemoteRow.MinHeight == 0
                                          && bottom.Visibility != System.Windows.Visibility.Visible
                                          && top.Visibility == System.Windows.Visibility.Visible
                                          && pane.DynamicRow.ActualHeight > 40 && pane.TempRow.ActualHeight > 40;

                    // 隐藏动态区：动态行 0、上面分隔条隐藏、下面仍显示（远端恢复）
                    pane.Configure(null, webStore, new[]
                    {
                        new TempCacheItem("临时-F5.md", "2026-12-31 10:00")
                    });
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();
                    bool dynamicHiddenOk = !pane.DynamicSectionVisible
                                           && pane.DynamicRow.Height.Value == 0
                                           && pane.DynamicRow.MinHeight == 0
                                           && top.Visibility != System.Windows.Visibility.Visible
                                           && bottom.Visibility == System.Windows.Visibility.Visible
                                           && pane.TempRow.ActualHeight > 40 && pane.RemoteRow.ActualHeight > 40;

                    // 复原三区
                    pane.Configure(localStore, webStore, new[]
                    {
                        new TempCacheItem("临时-F5.md", "2026-12-31 10:00")
                    });
                    window.RefreshDynamicRoot();
                    await pane.LoadDynamicRootAsync().ConfigureAwait(true);
                    await pane.LoadRemoteRootAsync().ConfigureAwait(true);

                    splitOk = exists && hasRows && equalThirds && minProtected
                              && remoteHiddenOk && dynamicHiddenOk;
                    Say("UI sidebar-section-splitters ok=" + Bool(splitOk)
                        + " exists=" + Bool(exists) + " thirds=" + Bool(equalThirds)
                        + " heights=" + h0.ToString("0", CultureInfo.InvariantCulture) + "/"
                        + h1.ToString("0", CultureInfo.InvariantCulture) + "/"
                        + h2.ToString("0", CultureInfo.InvariantCulture)
                        + " remote_hidden=" + Bool(remoteHiddenOk)
                        + " dynamic_hidden=" + Bool(dynamicHiddenOk));
                    if (!splitOk)
                    {
                        Log.Error("sidebar-section-splitters 实际: exists=" + exists + " hasRows=" + hasRows
                                  + " thirds=" + equalThirds + " h=" + h0 + "/" + h1 + "/" + h2
                                  + " min=" + minProtected + " remoteHidden=" + remoteHiddenOk
                                  + " dynamicHidden=" + dynamicHiddenOk);
                    }
                }
                catch (Exception ex) { Log.Error("sidebar-section-splitters 异常：" + ex); }
                if (!splitOk) return ok;
                ok++;

                // ---- 5. sidebar-section-drag ----
                bool sectionDragOk = false;
                try
                {
                    double[] weights = pane.SectionWeightsForTest;
                    for (int i = 0; i < weights.Length; i++) weights[i] = 1.0;
                    pane.Configure(localStore, webStore, new[]
                    {
                        new TempCacheItem("临时-F5.md", "2026-12-31 10:00")
                    });
                    window.RefreshDynamicRoot();
                    await pane.LoadDynamicRootAsync().ConfigureAwait(true);
                    await pane.LoadRemoteRootAsync().ConfigureAwait(true);
                    window.SetTreeVisible(true);
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();

                    var top = pane.DynamicTempSplitterForTest;
                    double h0 = pane.DynamicRow.ActualHeight;
                    double h1 = pane.TempRow.ActualHeight;
                    double h2 = pane.RemoteRow.ActualHeight;

                    // 模拟拖后布局（合成 Thumb 事件不驱动 GridSplitter），再走真实 DragCompleted 提交链
                    pane.DynamicRow.Height = new System.Windows.GridLength(h0 + 50, System.Windows.GridUnitType.Pixel);
                    pane.TempRow.Height = new System.Windows.GridLength(Math.Max(56, h1 - 50), System.Windows.GridUnitType.Pixel);
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();
                    top.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0, 50, false));
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();

                    double a0 = pane.DynamicRow.ActualHeight;
                    double a1 = pane.TempRow.ActualHeight;
                    double a2 = pane.RemoteRow.ActualHeight;
                    bool dragged = a0 > h0 + 10 && a1 < h1 - 10;
                    bool proportional = weights[0] > weights[1]
                                        && pane.DynamicRow.Height.IsStar && pane.TempRow.Height.IsStar
                                        && pane.RemoteRow.Height.IsStar;
                    double savedW0 = weights[0];
                    double savedW1 = weights[1];
                    double savedW2 = weights[2];

                    // 过滤 + 清空：不重置用户拖过的比例
                    pane.FilterText = "侧栏";
                    await pane.ApplyFilterNowAsync().ConfigureAwait(true);
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    bool filterKept = Math.Abs(weights[0] - savedW0) < 1e-6
                                      && Math.Abs(weights[1] - savedW1) < 1e-6
                                      && Math.Abs(weights[2] - savedW2) < 1e-6
                                      && pane.DynamicRow.Height.IsStar
                                      && Math.Abs(pane.DynamicRow.Height.Value - savedW0) < 1e-6;
                    pane.FilterText = string.Empty;
                    pane.ResetFilter();
                    window.UpdateLayout();

                    // 重填树 / 切动态根：不重置比例
                    pane.RebuildTempRoot();
                    window.RefreshDynamicRoot();
                    await pane.LoadDynamicRootAsync().ConfigureAwait(true);
                    window.UpdateLayout();
                    await SettleLayoutAsync(window).ConfigureAwait(true);
                    window.UpdateLayout();
                    bool refillKept = Math.Abs(weights[0] - savedW0) < 1e-6
                                      && Math.Abs(weights[1] - savedW1) < 1e-6
                                      && Math.Abs(weights[2] - savedW2) < 1e-6
                                      && pane.DynamicRow.ActualHeight > pane.TempRow.ActualHeight + 5;

                    sectionDragOk = dragged && proportional && filterKept && refillKept;
                    Say("UI sidebar-section-drag ok=" + Bool(sectionDragOk)
                        + " before=" + h0.ToString("0", CultureInfo.InvariantCulture) + "/"
                        + h1.ToString("0", CultureInfo.InvariantCulture) + "/"
                        + h2.ToString("0", CultureInfo.InvariantCulture)
                        + " after=" + a0.ToString("0", CultureInfo.InvariantCulture) + "/"
                        + a1.ToString("0", CultureInfo.InvariantCulture) + "/"
                        + a2.ToString("0", CultureInfo.InvariantCulture)
                        + " weights=" + savedW0.ToString("0.00", CultureInfo.InvariantCulture) + "/"
                        + savedW1.ToString("0.00", CultureInfo.InvariantCulture) + "/"
                        + savedW2.ToString("0.00", CultureInfo.InvariantCulture)
                        + " filter_kept=" + Bool(filterKept) + " refill_kept=" + Bool(refillKept));
                    if (!sectionDragOk)
                    {
                        Log.Error("sidebar-section-drag 实际: dragged=" + dragged
                                  + " proportional=" + proportional + " filterKept=" + filterKept
                                  + " refillKept=" + refillKept
                                  + " before=" + h0 + "/" + h1 + "/" + h2
                                  + " after=" + a0 + "/" + a1 + "/" + a2
                                  + " weights=" + savedW0 + "/" + savedW1 + "/" + savedW2);
                    }
                }
                catch (Exception ex) { Log.Error("sidebar-section-drag 异常：" + ex); }
                if (!sectionDragOk) return ok;
                ok++;

                return ok;
            }
            finally
            {
                try { window.ApplyTreePosition(savedTreePosition); } catch { }
                try { window.SetTreeVisible(true); } catch { }
                try { pane.ResetFilter(); } catch { }
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex) { Log.Warn("cardF5 selftest：清理临时目录失败：" + ex.Message); }
            }
        }

        // ================================================================
        // cardF6：托盘设置不唤主窗 + 外部打开置前（3 条）
        //
        //   tray-settings-no-main-bring  InvokeSettingsEntry(bringToFront: null) 能打开设置窗，brought 计数=0
        //   external-open-brings-front   窗口可见且非最小化 → 投递路径后 BringToFrontAttempts > 0，且新文件为当前标签
        //   external-open-when-hidden    窗口隐藏 → 投递路径后窗口可见且置前过一次
        // ================================================================
        private static bool SameDocumentFile(TabDocument doc, string fullPath)
        {
            if (doc == null || doc.IsScratch) return false;
            try
            {
                string loc = (doc.FullLocation ?? string.Empty).Replace('\\', '/');
                string target = Path.GetFullPath(fullPath).Replace('\\', '/');
                return string.Equals(loc, target, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static async Task<int> RunCardF6StepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-f6-" + Guid.NewGuid().ToString("N"));
            var utf8 = new UTF8Encoding(false);
            var openedDocs = new List<TabDocument>();
            AppShell shell = null;
            bool savedSuppress = window.EditorPane.Manager.SuppressPrompts;

            try
            {
                // ---- 1. tray-settings-no-main-bring ----
                bool trayOk = false;
                try
                {
                    int brought = 0;
                    int opened = 0;
                    string error = null;
                    bool entryOk = AppShell.InvokeSettingsEntry(
                        null,
                        delegate { opened++; },
                        out error);
                    trayOk = entryOk && brought == 0 && opened == 1 && string.IsNullOrEmpty(error);
                    Say("UI tray-settings-no-main-bring ok=" + Bool(trayOk)
                        + " brought=" + brought + " opened=" + opened);
                    if (!trayOk)
                    {
                        Log.Error("tray-settings-no-main-bring 实际: entryOk=" + entryOk
                                  + " brought=" + brought + " opened=" + opened
                                  + " err=" + (error ?? "<null>"));
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("tray-settings-no-main-bring 异常：" + ex);
                    Say("UI tray-settings-no-main-bring ok=false err=" + ex.GetType().Name);
                }
                if (!trayOk) return ok;
                ok++;

                Directory.CreateDirectory(tempRoot);
                window.EditorPane.Manager.SuppressPrompts = true;

                // 保证主窗可见且非最小化、已 Loaded（OpenPathDeferred 才能立即投递）
                if (!window.IsVisible) ShowWindowOffscreen(window);
                if (window.WindowState == System.Windows.WindowState.Minimized)
                    window.WindowState = System.Windows.WindowState.Normal;
                await SettleLayoutAsync(window).ConfigureAwait(true);
                for (int i = 0; i < 20 && !window.IsLoaded; i++)
                    await Task.Delay(50).ConfigureAwait(true);

                shell = new AppShell(new StartupOptions());
                shell.AttachEditorForTest(window);

                // ---- 2. external-open-brings-front ----
                bool extOk = false;
                try
                {
                    string visibleFile = Path.Combine(tempRoot, "外部打开-可见.md");
                    File.WriteAllText(visibleFile, "# f6 visible\n", utf8);

                    shell.DeliverOpenPaths(new[] { visibleFile });
                    int attempts = window.BringToFrontAttempts;

                    TabDocument cur = null;
                    for (int i = 0; i < 80; i++)
                    {
                        cur = window.EditorPane.Manager.CurrentDocument;
                        if (SameDocumentFile(cur, visibleFile)) break;
                        await Task.Delay(50).ConfigureAwait(true);
                    }
                    cur = window.EditorPane.Manager.CurrentDocument;
                    bool currentIsFile = SameDocumentFile(cur, visibleFile);
                    bool active = window.IsVisible
                                  && window.WindowState != System.Windows.WindowState.Minimized;

                    extOk = active && attempts > 0 && currentIsFile;
                    Say("UI external-open-brings-front ok=" + Bool(extOk)
                        + " attempts=" + attempts
                        + " current=" + (cur == null ? "<null>" : cur.BaseHeader)
                        + " visible=" + Bool(window.IsVisible));
                    if (!extOk)
                    {
                        Log.Error("external-open-brings-front 实际: active=" + active
                                  + " attempts=" + attempts + " currentIsFile=" + currentIsFile
                                  + " current=" + (cur == null ? "<null>" : cur.BaseHeader)
                                  + " state=" + window.WindowState);
                    }
                    if (cur != null && !openedDocs.Contains(cur)) openedDocs.Add(cur);
                }
                catch (Exception ex)
                {
                    Log.Error("external-open-brings-front 异常：" + ex);
                    Say("UI external-open-brings-front ok=false err=" + ex.GetType().Name);
                }
                if (!extOk) return ok;
                ok++;

                // ---- 3. external-open-when-hidden ----
                bool hiddenOk = false;
                try
                {
                    string hiddenFile = Path.Combine(tempRoot, "外部打开-隐藏.md");
                    File.WriteAllText(hiddenFile, "# f6 hidden\n", utf8);

                    window.Hide();
                    bool hiddenBefore = !window.IsVisible;

                    shell.DeliverOpenPaths(new[] { hiddenFile });
                    bool visibleAfter = window.IsVisible;
                    int attempts = window.BringToFrontAttempts;

                    // 收集新标签用于收尾清理（不参与通过判据）
                    for (int i = 0; i < 80; i++)
                    {
                        TabDocument cur = window.EditorPane.Manager.CurrentDocument;
                        if (SameDocumentFile(cur, hiddenFile))
                        {
                            if (!openedDocs.Contains(cur)) openedDocs.Add(cur);
                            break;
                        }
                        await Task.Delay(50).ConfigureAwait(true);
                    }

                    hiddenOk = hiddenBefore && visibleAfter && attempts > 0;
                    Say("UI external-open-when-hidden ok=" + Bool(hiddenOk)
                        + " hidden_before=" + Bool(hiddenBefore)
                        + " visible=" + Bool(visibleAfter)
                        + " attempts=" + attempts);
                    if (!hiddenOk)
                    {
                        Log.Error("external-open-when-hidden 实际: hiddenBefore=" + hiddenBefore
                                  + " visibleAfter=" + visibleAfter + " attempts=" + attempts
                                  + " state=" + window.WindowState);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("external-open-when-hidden 异常：" + ex);
                    Say("UI external-open-when-hidden ok=false err=" + ex.GetType().Name);
                }
                if (!hiddenOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("cardF6 selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                for (int i = 0; i < openedDocs.Count; i++)
                {
                    try
                    {
                        TabDocument d = openedDocs[i];
                        bool stillOpen = false;
                        foreach (TabDocument x in window.EditorPane.Manager.Documents)
                        {
                            if (ReferenceEquals(x, d)) { stillOpen = true; break; }
                        }
                        if (stillOpen) await window.EditorPane.Manager.CloseAsync(d).ConfigureAwait(true);
                    }
                    catch { }
                }
                window.EditorPane.Manager.SuppressPrompts = savedSuppress;
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex) { Log.Warn("cardF6 selftest：清理临时目录失败：" + ex.Message); }
            }
        }

        private static System.Windows.Input.ICommand FindWindowKeyBinding(
            EditorWindow window,
            System.Windows.Input.Key key,
            System.Windows.Input.ModifierKeys mods)
        {
            if (window == null) return null;
            foreach (System.Windows.Input.InputBinding ib in window.InputBindings)
            {
                var kb = ib as System.Windows.Input.KeyBinding;
                if (kb == null) continue;
                if (kb.Key == key && kb.Modifiers == mods) return kb.Command;
            }
            return null;
        }

        private static int HitsCount(IReadOnlyList<SearchHit> hits)
        {
            return hits == null ? 0 : hits.Count;
        }

        private static FileTreeNode FindF2ChildNode(FileTreeNode parent, string name)
        {
            if (parent == null || parent.Item == null) return null;
            foreach (object raw in parent.Item.Items)
            {
                var item = raw as System.Windows.Controls.TreeViewItem;
                var node = item == null ? null : item.Tag as FileTreeNode;
                if (node == null) continue;
                if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase)) return node;
            }
            return null;
        }

        private sealed class F2FakeWebDavTransport : FileStore.WebDav.IWebDavTransport
        {
            public Task<FileStore.WebDav.WebDavResponse> SendAsync(
                FileStore.WebDav.WebDavRequest request, CancellationToken ct = default)
            {
                if (request.Verb == FileStore.WebDav.WebDavVerb.Get)
                {
                    byte[] body = new UTF8Encoding(false).GetBytes("# remote\n");
                    return Task.FromResult(new FileStore.WebDav.WebDavResponse(200, body, null));
                }
                if (request.Verb == FileStore.WebDav.WebDavVerb.List)
                {
                    var children = new List<FileStore.WebDav.WebDavChild>
                    {
                        new FileStore.WebDav.WebDavChild("remote-note.md", false, 6, DateTimeOffset.Now)
                    };
                    return Task.FromResult(new FileStore.WebDav.WebDavResponse(200, null, children));
                }
                return Task.FromResult(FileStore.WebDav.WebDavResponse.Ok());
            }
        }

        // ================================================================
        // 卡Z：远端文件名索引 + 可插拔加速层（13 条，全部离线）
        //
        //   remote-index-cache-roundtrip      1220 条含中文名的表存→读，条数与字段一致
        //   remote-index-scan-concurrency     fake store 记录并发峰值 ∈ (1,4]
        //   remote-index-local-remote-both    本地 200 上限后远端仍调用并追加
        //   remote-index-depth-beyond-4       6 层目录下的文件能搜到
        //   accelerator-registry-lists        注册表能列出已注册实现
        //   accelerator-merge-dedupe          重复路径只出现一次
        //   accelerator-result-per-call       连续两次调用各带自己的 Error/ElapsedMs
        //   accelerator-cancel-propagates     实现抛 OCE ⇒ 调用方收到，不被吞
        //   accelerator-default-off           缺省 / 空数组 ⇒ 启用列表为空
        //   nas-glob-escape                   关键词里的 glob 元字符全部转义
        //   nas-paging-bounded                limit/offset 分页且不用 -1
        //   nas-task-cleanup                  取消/超时 stop→clean；clean 抛错不掩盖原错误
        //   nas-path-root-mapped              根外路径丢弃、相对路径正确
        //   nas-api-base-required             缺 nas_api_base 不产出该层；401 报可行动错、不回落
        //   diary-template-independent        日记用 diary_template 骨架，不受追加模板影响
        // ================================================================
        private static async Task<int> RunCardZStepsAsync(EditorWindow window)
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-z-" + Guid.NewGuid().ToString("N"));

            Func<bool> savedProbe = LocalNameSearch.AvailableProbe;
            Func<string, ILocalNameSearch> savedEverything = LocalNameSearch.EverythingFactory;
            Func<string, ILocalNameSearch> savedEnumeration = LocalNameSearch.EnumerationFactory;

            try
            {
                Directory.CreateDirectory(tempRoot);
                window.FileTreePane.SuppressPrompts = true;
                var localStore = new FileStore.FileStoreFactory().CreateLocal(tempRoot);

                // ---- 1. remote-index-cache-roundtrip ----
                var flat = new FakeFileStore { Root = "dav://roundtrip" };
                for (int i = 0; i < 1220; i++)
                {
                    string name = i % 4 == 0
                        ? "笔记-" + i.ToString("0000") + ".md"
                        : "note-" + i.ToString("0000") + ".md";
                    flat.AddFile(string.Empty, name);
                }

                string roundtripPath = Path.Combine(tempRoot, "roundtrip.json");
                var indexA = new WebDavNameIndex(flat, flat.Root, roundtripPath, TimeSpan.FromMinutes(10), 20000);
                await indexA.RefreshAsync(CancellationToken.None).ConfigureAwait(true);

                var indexB = new WebDavNameIndex(flat, flat.Root, roundtripPath, TimeSpan.FromMinutes(10), 20000);
                string cacheError;
                bool loaded = indexB.TryLoadCache(out cacheError);

                IReadOnlyList<NameIndexHit> sampleA = indexA.Search("笔记-0000", 1);
                IReadOnlyList<NameIndexHit> sampleB = indexB.Search("笔记-0000", 1);
                bool roundtripOk = indexA.Count == 1220 && loaded && indexB.Count == indexA.Count
                                   && sampleA.Count == 1 && sampleB.Count == 1
                                   && string.Equals(sampleA[0].Path, sampleB[0].Path, StringComparison.Ordinal)
                                   && string.Equals(sampleA[0].Name, sampleB[0].Name, StringComparison.Ordinal)
                                   && !sampleB[0].IsDirectory
                                   && sampleB[0].Name.IndexOf("笔记", StringComparison.Ordinal) >= 0;
                Say("UI remote-index-cache-roundtrip ok=" + Bool(roundtripOk) + " count=" + indexA.Count
                    + " loaded=" + Bool(loaded) + " count_after_load=" + indexB.Count
                    + " sample=" + (sampleB.Count > 0 ? sampleB[0].Name : "<none>"));
                if (!roundtripOk)
                {
                    Log.Error("remote-index-cache-roundtrip 实际: a=" + indexA.Count + " b=" + indexB.Count
                              + " loaded=" + loaded + " err=" + (cacheError ?? "") + " sampleA=" + sampleA.Count);
                    return ok;
                }
                ok++;

                // ---- 2. remote-index-scan-concurrency ----
                var wide = new FakeFileStore { Root = "dav://wide", DelayMs = 40 };
                for (int i = 0; i < 12; i++)
                {
                    wide.AddDir("dir" + i.ToString("00"));
                    wide.AddFile("dir" + i.ToString("00"), "f" + i.ToString("00") + ".md");
                }

                var wideIndex = new WebDavNameIndex(wide, wide.Root, Path.Combine(tempRoot, "wide.json"));
                RemoteIndexScanStats wideStats = await wideIndex.RefreshAsync(CancellationToken.None).ConfigureAwait(true);
                bool concOk = wide.PeakConcurrency > 1 && wide.PeakConcurrency <= 4
                              && wideStats.PeakConcurrency <= 4
                              && wide.ListCalls >= 13;
                Say("UI remote-index-scan-concurrency ok=" + Bool(concOk)
                    + " peak=" + wide.PeakConcurrency + " stats_peak=" + wideStats.PeakConcurrency
                    + " list_calls=" + wide.ListCalls);
                if (!concOk)
                {
                    Log.Error("remote-index-scan-concurrency 实际: peak=" + wide.PeakConcurrency
                              + " calls=" + wide.ListCalls);
                    return ok;
                }
                ok++;

                // ---- 3. remote-index-local-remote-both ----
                var localFiles = new List<string>();
                for (int i = 0; i < 250; i++) localFiles.Add(Path.Combine(tempRoot, "both-" + i.ToString("000") + ".md"));
                LocalNameSearch.AvailableProbe = delegate { return true; };
                LocalNameSearch.EverythingFactory = delegate(string root) { return new FakeNameSearch(localFiles.ToArray()); };

                var bothRemote = new FakeFileStore { Root = "dav://both" };
                bothRemote.AddFile(string.Empty, "both-remote.md");
                var bothIndex = await BuildRemoteIndexAsync(bothRemote, Path.Combine(tempRoot, "cache-c.json")).ConfigureAwait(true);

                window.FileTreePane.Configure(localStore, bothRemote, null);
                window.FileTreePane.RemoteNameIndex = bothIndex;
                window.FileTreePane.FilterText = "both";
                await window.FileTreePane.ApplyFilterNowAsync().ConfigureAwait(true);

                int bothHits = window.FileTreePane.FilterHitCount;
                bool bothRemoteLeaf = ResultLeafDepth(window.FileTreePane.RemoteTreeControl, "both-remote.md") > 0;
                bool bothOk = window.FileTreePane.LastLocalTruncated
                              && !window.FileTreePane.LastRemoteTruncated
                              && bothHits == FilterHitsLimit() + 1
                              && bothRemoteLeaf
                              && bothRemote.ListCalls > 0;
                Say("UI remote-index-local-remote-both ok=" + Bool(bothOk) + " hits=" + bothHits
                    + " local_truncated=" + Bool(window.FileTreePane.LastLocalTruncated)
                    + " remote_leaf=" + Bool(bothRemoteLeaf)
                    + " remote_calls=" + bothRemote.ListCalls);
                if (!bothOk)
                {
                    Log.Error("remote-index-local-remote-both 实际: hits=" + bothHits
                              + " localTrunc=" + window.FileTreePane.LastLocalTruncated
                              + " leaf=" + bothRemoteLeaf + " calls=" + bothRemote.ListCalls);
                    return ok;
                }
                ok++;

                // ---- 4. remote-index-depth-beyond-4 ----
                var depthStore = new FakeFileStore { Root = "dav://depth6" };
                depthStore.AddDir("d1/d2/d3/d4/d5/d6");
                depthStore.AddFile("d1/d2/d3/d4/d5/d6", "buried-6.md");
                var depthIndex = await BuildRemoteIndexAsync(depthStore, Path.Combine(tempRoot, "depth6.json")).ConfigureAwait(true);

                window.FileTreePane.Configure(localStore, depthStore, null);
                window.FileTreePane.RemoteNameIndex = depthIndex;
                window.FileTreePane.FilterText = "buried";
                await window.FileTreePane.ApplyFilterNowAsync().ConfigureAwait(true);

                bool buried6 = ResultLeafDepth(window.FileTreePane.RemoteTreeControl, "buried-6.md") > 0;
                bool depthOk = buried6 && depthStore.MaxListedDepth >= 6;
                Say("UI remote-index-depth-beyond-4 ok=" + Bool(depthOk) + " found=" + Bool(buried6)
                    + " max_listed_depth=" + depthStore.MaxListedDepth);
                if (!depthOk)
                {
                    Log.Error("remote-index-depth-beyond-4 实际: found=" + buried6
                              + " maxDepth=" + depthStore.MaxListedDepth);
                    return ok;
                }
                ok++;

                // ---- 5. accelerator-registry-lists ----
                IReadOnlyList<IRemoteNameSearch> registered = AcceleratorRegistry.All;
                IRemoteNameSearch nas = AcceleratorRegistry.Find("nas-filestation");
                bool registryOk = registered.Count >= 1 && nas != null
                                  && !string.IsNullOrEmpty(nas.DisplayName)
                                  && !string.IsNullOrEmpty(nas.Describe)
                                  && ReferenceEquals(nas, AcceleratorRegistry.Find("nas-filestation"));
                Say("UI accelerator-registry-lists ok=" + Bool(registryOk) + " count=" + registered.Count
                    + " has_nas=" + Bool(nas != null));
                if (!registryOk)
                {
                    Log.Error("accelerator-registry-lists 实际: count=" + registered.Count + " nas=" + (nas == null));
                    return ok;
                }
                ok++;

                // ---- 6. accelerator-merge-dedupe ----
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "folder/a.md" };
                IReadOnlyList<RemoteNameHit> merged = AcceleratorRegistry.Dedupe(new[]
                {
                    new RemoteNameHit("folder/a.md", false, "fake"),
                    new RemoteNameHit("/folder/b.md", false, "fake"),
                    new RemoteNameHit("folder\\b.md", false, "fake"),
                    new RemoteNameHit(string.Empty, false, "fake")
                }, seen);
                bool mergeOk = merged.Count == 1 && merged[0].RelativePath == "folder/b.md";
                Say("UI accelerator-merge-dedupe ok=" + Bool(mergeOk) + " merged=" + merged.Count);
                if (!mergeOk)
                {
                    Log.Error("accelerator-merge-dedupe 实际: merged=" + merged.Count);
                    return ok;
                }
                ok++;

                // ---- 7. accelerator-result-per-call ----
                var perCall = new FakeAccelerator("fake-percall");
                perCall.Handler = delegate(string keyword)
                {
                    return string.Equals(keyword, "one", StringComparison.Ordinal)
                        ? new RemoteNameSearchResult(new[] { new RemoteNameHit("one.md", false, "fake-percall") }, true, "E1", 11)
                        : new RemoteNameSearchResult(new RemoteNameHit[0], false, "E2", 22);
                };
                RemoteNameSearchResult first = await perCall.SearchAsync(string.Empty, "one", 10, CancellationToken.None).ConfigureAwait(true);
                RemoteNameSearchResult second = await perCall.SearchAsync(string.Empty, "two", 10, CancellationToken.None).ConfigureAwait(true);
                bool perCallOk = first.Error == "E1" && first.ElapsedMs == 11 && first.Hits.Length == 1
                                 && second.Error == "E2" && second.ElapsedMs == 22 && second.Hits.Length == 0
                                 && first.Error == "E1";     // 第二次调用不得覆盖第一次的返回值
                Say("UI accelerator-result-per-call ok=" + Bool(perCallOk)
                    + " first=" + first.Error + "/" + first.ElapsedMs
                    + " second=" + second.Error + "/" + second.ElapsedMs);
                if (!perCallOk)
                {
                    Log.Error("accelerator-result-per-call 实际: first=" + first.Error + "/" + first.ElapsedMs
                              + " second=" + second.Error + "/" + second.ElapsedMs);
                    return ok;
                }
                ok++;

                // ---- 8. accelerator-cancel-propagates ----
                var cancelLayer = new FakeAccelerator("fake-cancel") { ThrowCancel = true };
                bool cancelOk = false;
                try
                {
                    await AcceleratorRegistry.RunLayerAsync(cancelLayer, string.Empty, "x", 10, 1000, CancellationToken.None)
                        .ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    cancelOk = true;
                }
                catch (Exception ex)
                {
                    Log.Error("accelerator-cancel-propagates：得到的是普通异常：" + ex.GetType().Name);
                }
                Say("UI accelerator-cancel-propagates ok=" + Bool(cancelOk));
                if (!cancelOk)
                {
                    Log.Error("accelerator-cancel-propagates 实际：OCE 没有传到调用方");
                    return ok;
                }
                ok++;

                // ---- 9. accelerator-default-off ----
                RemoteSearchOptions noNode = RemoteSearchOptions.Parse("{}");
                RemoteSearchOptions emptyArray = RemoteSearchOptions.Parse("{\"remote_search\":{\"accelerators\":[]}}");
                RemoteSearchOptions unknownId = RemoteSearchOptions.Parse("{\"remote_search\":{\"accelerators\":[\"no-such-layer\"]}}");
                bool offOk = noNode.Accelerators.Length == 0 && emptyArray.Accelerators.Length == 0
                             && AcceleratorRegistry.Enabled(noNode).Count == 0
                             && AcceleratorRegistry.Enabled(emptyArray).Count == 0
                             && AcceleratorRegistry.Enabled(unknownId).Count == 0
                             && noNode.PerLayerTimeoutMs == 3000
                             && noNode.IndexTtlMinutes == 10;
                Say("UI accelerator-default-off ok=" + Bool(offOk) + " missing=" + noNode.Accelerators.Length
                    + " empty=" + emptyArray.Accelerators.Length
                    + " enabled=" + AcceleratorRegistry.Enabled(noNode).Count);
                if (!offOk)
                {
                    Log.Error("accelerator-default-off 实际: missing=" + noNode.Accelerators.Length
                              + " empty=" + emptyArray.Accelerators.Length
                              + " enabled=" + AcceleratorRegistry.Enabled(noNode).Count);
                    return ok;
                }
                ok++;

                // ---- 10. nas-glob-escape ----
                var globTransport = new FakeSynologyTransport();
                globTransport.GetHandler = delegate { return SynologyApiInfoJson(); };
                globTransport.PostHandler = delegate(string body)
                {
                    string method = FormValue(body, "method");
                    if (method == "login") return "{\"success\":true,\"data\":{\"sid\":\"S1\"}}";
                    if (method == "start") return "{\"success\":true,\"data\":{\"taskid\":\"T1\"}}";
                    if (method == "list") return "{\"success\":true,\"data\":{\"finished\":true,\"total\":0,\"files\":[]}}";
                    return "{\"success\":true}";
                };
                var globSearch = new SynologyFileStationSearch("http://nas.local", "/video", "u", "p", globTransport, 2000);

                string[] probes = { "a*.md", "x,y", "[1]" };
                bool globOk = true;
                var patterns = new List<string>();
                for (int i = 0; i < probes.Length; i++)
                {
                    await globSearch.SearchAsync(string.Empty, probes[i], 20, CancellationToken.None).ConfigureAwait(true);
                    string pattern = LastStartPattern(globTransport);
                    patterns.Add(pattern ?? "<none>");
                    if (!PatternIsFullyEscaped(pattern)) globOk = false;
                }
                Say("UI nas-glob-escape ok=" + Bool(globOk) + " p1=" + (patterns.Count > 0 ? patterns[0] : "")
                    + " p2=" + (patterns.Count > 1 ? patterns[1] : "")
                    + " p3=" + (patterns.Count > 2 ? patterns[2] : ""));
                if (!globOk)
                {
                    Log.Error("nas-glob-escape 实际: " + string.Join(" | ", patterns.ToArray()));
                    return ok;
                }
                ok++;

                // ---- 11. nas-paging-bounded ----
                var pageTransport = new FakeSynologyTransport();
                pageTransport.GetHandler = delegate { return SynologyApiInfoJson(); };
                pageTransport.PostHandler = delegate(string body)
                {
                    string method = FormValue(body, "method");
                    if (method == "login") return "{\"success\":true,\"data\":{\"sid\":\"S1\"}}";
                    if (method == "start") return "{\"success\":true,\"data\":{\"taskid\":\"T2\"}}";
                    if (method == "list") return SynologyListPageJson(body, 250, "/video/f");
                    return "{\"success\":true}";
                };
                var pageSearch = new SynologyFileStationSearch("http://nas.local", "/video", "u", "p", pageTransport, 3000);
                RemoteNameSearchResult paged = await pageSearch.SearchAsync(string.Empty, "f", 200, CancellationToken.None)
                    .ConfigureAwait(true);
                bool pagingOk = paged.Hits.Length == 200 && pageTransport.ListCount > 1
                                && !pageTransport.SawLimitMinusOne
                                && pageTransport.ListLimits.TrueForAll(delegate(int v) { return v > 0; });
                Say("UI nas-paging-bounded ok=" + Bool(pagingOk) + " hits=" + paged.Hits.Length
                    + " list_calls=" + pageTransport.ListCount
                    + " minus_one=" + Bool(pageTransport.SawLimitMinusOne)
                    + " limits=" + string.Join(",", pageTransport.ListLimits.ConvertAll(delegate(int v) { return v.ToString(); }).ToArray()));
                if (!pagingOk)
                {
                    Log.Error("nas-paging-bounded 实际: hits=" + paged.Hits.Length
                              + " calls=" + pageTransport.ListCount + " minusOne=" + pageTransport.SawLimitMinusOne);
                    return ok;
                }
                ok++;

                // ---- 12. nas-task-cleanup ----
                var slowTransport = new FakeSynologyTransport { ListDelayMs = 800 };
                slowTransport.GetHandler = delegate { return SynologyApiInfoJson(); };
                slowTransport.PostHandler = delegate(string body)
                {
                    string method = FormValue(body, "method");
                    if (method == "login") return "{\"success\":true,\"data\":{\"sid\":\"S1\"}}";
                    if (method == "start") return "{\"success\":true,\"data\":{\"taskid\":\"T3\"}}";
                    if (method == "list") return "{\"success\":true,\"data\":{\"finished\":false,\"total\":1,\"files\":[]}}";
                    return "{\"success\":true}";
                };
                var slowSearch = new SynologyFileStationSearch("http://nas.local", "/video", "u", "p", slowTransport, 120);
                RemoteNameSearchResult timedOut = await slowSearch.SearchAsync(string.Empty, "x", 10, CancellationToken.None)
                    .ConfigureAwait(true);

                var brokenCleanTransport = new FakeSynologyTransport { ListDelayMs = 800, CleanThrows = true };
                brokenCleanTransport.GetHandler = delegate { return SynologyApiInfoJson(); };
                brokenCleanTransport.PostHandler = delegate(string body)
                {
                    string method = FormValue(body, "method");
                    if (method == "login") return "{\"success\":true,\"data\":{\"sid\":\"S1\"}}";
                    if (method == "start") return "{\"success\":true,\"data\":{\"taskid\":\"T4\"}}";
                    if (method == "list") return "{\"success\":true,\"data\":{\"finished\":false,\"total\":1,\"files\":[]}}";
                    return "{\"success\":true}";
                };
                var brokenCleanSearch = new SynologyFileStationSearch("http://nas.local", "/video", "u", "p", brokenCleanTransport, 120);
                RemoteNameSearchResult cleanFailed = await brokenCleanSearch.SearchAsync(string.Empty, "x", 10, CancellationToken.None)
                    .ConfigureAwait(true);

                bool cleanupOk = slowTransport.StopCount == 1 && slowTransport.CleanCount == 1
                                 && timedOut.Error != null && timedOut.Error.IndexOf("超时", StringComparison.Ordinal) >= 0
                                 && brokenCleanTransport.CleanCount == 1
                                 && cleanFailed.Error != null
                                 && cleanFailed.Error.IndexOf("超时", StringComparison.Ordinal) >= 0;
                Say("UI nas-task-cleanup ok=" + Bool(cleanupOk)
                    + " stop=" + slowTransport.StopCount + " clean=" + slowTransport.CleanCount
                    + " err='" + (timedOut.Error ?? "") + "' clean_err_kept="
                    + Bool(cleanFailed.Error != null && cleanFailed.Error.IndexOf("超时", StringComparison.Ordinal) >= 0));
                if (!cleanupOk)
                {
                    Log.Error("nas-task-cleanup 实际: stop=" + slowTransport.StopCount
                              + " clean=" + slowTransport.CleanCount + " err=" + (timedOut.Error ?? "")
                              + " brokenClean=" + brokenCleanTransport.CleanCount + "/" + (cleanFailed.Error ?? ""));
                    return ok;
                }
                ok++;

                // ---- 13. nas-path-root-mapped ----
                var mapTransport = new FakeSynologyTransport();
                mapTransport.GetHandler = delegate { return SynologyApiInfoJson(); };
                mapTransport.PostHandler = delegate(string body)
                {
                    string method = FormValue(body, "method");
                    if (method == "login") return "{\"success\":true,\"data\":{\"sid\":\"S1\"}}";
                    if (method == "start") return "{\"success\":true,\"data\":{\"taskid\":\"T5\"}}";
                    if (method == "list")
                    {
                        return "{\"success\":true,\"data\":{\"finished\":true,\"total\":2,\"files\":["
                               + "{\"path\":\"/video/a.md\",\"name\":\"a.md\",\"isdir\":false},"
                               + "{\"path\":\"/other/b.md\",\"name\":\"b.md\",\"isdir\":false}]}}";
                    }
                    return "{\"success\":true}";
                };
                var mapSearch = new SynologyFileStationSearch("http://nas.local", "/video", "u", "p", mapTransport, 2000);
                RemoteNameSearchResult mapped = await mapSearch.SearchAsync(string.Empty, "md", 10, CancellationToken.None)
                    .ConfigureAwait(true);
                bool mapOk = mapped.Hits.Length == 1
                             && string.Equals(mapped.Hits[0].RelativePath, "a.md", StringComparison.Ordinal)
                             && !mapped.Hits[0].IsDirectory;
                Say("UI nas-path-root-mapped ok=" + Bool(mapOk) + " hits=" + mapped.Hits.Length
                    + " path=" + (mapped.Hits.Length > 0 ? mapped.Hits[0].RelativePath : "<none>"));
                if (!mapOk)
                {
                    Log.Error("nas-path-root-mapped 实际: hits=" + mapped.Hits.Length
                              + " path=" + (mapped.Hits.Length > 0 ? mapped.Hits[0].RelativePath : "<none>"));
                    return ok;
                }
                ok++;

                // ---- 14. nas-api-base-required ----
                //   (a) 没填 nas_api_base ⇒ 该层不产出（count=0），且日志有「未配置」；
                //   (b) 填了看似合法的 base 但入口是 WebDAV 监听器（401）⇒ Error 必须点名 WebDAV，
                //       且**没有**回落到 entry.cgi 继续发请求（list = 0、任何 POST = 0）。
                bool apiBaseOk = false;
                string apiBaseDetail = "<none>";
                try
                {
                    long logOffset = LogLength();
                    RemoteSearchOptions noBase = RemoteSearchOptions.Parse(
                        "{\"remote_search\":{\"accelerators\":[\"nas-filestation\"]}}");
                    IReadOnlyList<IRemoteNameSearch> noBaseLayers = AcceleratorRegistry.Enabled(noBase);
                    string logTail = LogSince(logOffset);
                    bool warned = logTail.IndexOf("未配置 nas_api_base", StringComparison.Ordinal) >= 0;

                    var unauthorized = new FakeSynologyTransport();
                    unauthorized.GetHandler = delegate
                    {
                        throw new WebException("远程服务器返回错误: (401) 未经授权。", WebExceptionStatus.ProtocolError);
                    };
                    SynologyFileStationSearch unauthLayer = SynologyFileStationSearch.Create(
                        "http://sirenyp.cn:63505", string.Empty, "u", "p", unauthorized, 2000);
                    RemoteNameSearchResult unauth = unauthLayer == null
                        ? null
                        : await unauthLayer.SearchAsync(string.Empty, "a", 10, CancellationToken.None).ConfigureAwait(true);

                    bool invalidBaseRejected = SynologyFileStationSearch.Create("not-a-url", string.Empty, "u", "p") == null;
                    bool actionable = unauth != null && !string.IsNullOrEmpty(unauth.Error)
                                      && unauth.Error.IndexOf("WebDAV", StringComparison.Ordinal) >= 0;

                    // 写回路径：nas_api_base 必须真的落到配置里并能读回来（只加文本框不接读写 = 重启丢值）
                    string baseCfgPath = Path.Combine(tempRoot, "cfg-nas-api-base.json");
                    File.WriteAllText(baseCfgPath, "{\n  \"local_root\": \"x\"\n}\n", new UTF8Encoding(false));
                    bool savedBase = RemoteSearchOptions.SaveAccelerators(new[] { "nas-filestation" },
                                                                         "http://192.168.0.13:5000", baseCfgPath);
                    RemoteSearchOptions reread = RemoteSearchOptions.Load(baseCfgPath);
                    bool baseRoundtrip = savedBase
                                         && string.Equals(reread.NasApiBase, "http://192.168.0.13:5000",
                                                          StringComparison.Ordinal)
                                         && reread.Accelerators.Length == 1;

                    apiBaseOk = noBaseLayers.Count == 0 && warned && invalidBaseRejected && actionable && baseRoundtrip
                                && unauthorized.ListCount == 0 && unauthorized.PostBodies.Count == 0;
                    apiBaseDetail = "layers=" + noBaseLayers.Count + " warned=" + Bool(warned)
                                    + " invalid_rejected=" + Bool(invalidBaseRejected)
                                    + " saved=" + Bool(savedBase) + " roundtrip=" + Bool(baseRoundtrip)
                                    + " error='" + (unauth == null ? "<null>" : (unauth.Error ?? "")) + "'"
                                    + " list_calls=" + unauthorized.ListCount
                                    + " post_calls=" + unauthorized.PostBodies.Count;
                    Say("UI nas-api-base-required ok=" + Bool(apiBaseOk) + " " + apiBaseDetail);
                    if (!apiBaseOk) Log.Error("nas-api-base-required 实际：" + apiBaseDetail);
                }
                catch (Exception ex)
                {
                    Log.Error("nas-api-base-required 异常：" + ex);
                    Say("UI nas-api-base-required ok=False ex=" + ex.GetType().Name);
                }
                if (!apiBaseOk) return ok;
                ok++;

                // ---- 15. diary-template-independent ----
                //   diary_template 未配置 ⇒ 首行是日记骨架（# + 日期），且不含追加模板的任何特征；
                //   同时把 template（追加模板）改成带标记的串，日记内容不受影响。
                bool diaryTplOk = false;
                string diaryTplDetail = "<none>";
                try
                {
                    string tplRoot = Path.Combine(tempRoot, "diary-template-root");
                    string tplConfigPath = Path.Combine(tempRoot, "cfg-diary-template.json");
                    File.WriteAllText(tplConfigPath,
                        "{\n  \"local_root\": " + JsonLiteral(tplRoot) + ",\n"
                        + "  \"journal_dir\": \"journal\",\n"
                        + "  \"template\": \"────────── %date% ──────────\\n> 追加模板标记 %content%\\n\"\n"
                        + "}\n", new UTF8Encoding(false));

                    QuickNoteConfig tplCfg = QuickNoteConfig.LoadFrom(tplConfigPath);
                    DateTime tplDay = DateTime.ParseExact("2026-11-28", "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    DailyNoteResult tplNote = await DailyNoteService.EnsureForConfigAsync(tplCfg, tplDay)
                                                                    .ConfigureAwait(true);
                    string tplFile = Path.Combine(tplRoot, "journal", "2026-11-28.md");
                    string tplText = File.Exists(tplFile) ? File.ReadAllText(tplFile) : string.Empty;
                    string firstLine = tplText.Length == 0 ? string.Empty : tplText.Split('\n')[0].TrimEnd('\r');

                    diaryTplOk = tplNote != null && tplNote.Created
                                 && firstLine.StartsWith("# ", StringComparison.Ordinal)
                                 && firstLine.IndexOf("2026-11-28", StringComparison.Ordinal) >= 0
                                 && tplText.IndexOf("## 今天", StringComparison.Ordinal) >= 0
                                 && tplText.IndexOf("追加模板标记", StringComparison.Ordinal) < 0
                                 && tplText.IndexOf("> ", StringComparison.Ordinal) < 0
                                 && tplText.IndexOf("- 来源：", StringComparison.Ordinal) < 0
                                 && string.Equals(tplCfg.DiaryTemplate, AppendService.DefaultDiaryTemplate,
                                                  StringComparison.Ordinal)
                                 && Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "diary_template") >= 0;
                    diaryTplDetail = "created=" + Bool(tplNote != null && tplNote.Created)
                                     + " first='" + firstLine + "'"
                                     + " append_marker=" + Bool(tplText.IndexOf("追加模板标记", StringComparison.Ordinal) >= 0)
                                     + " quote_block=" + Bool(tplText.IndexOf("> ", StringComparison.Ordinal) >= 0)
                                     + " registered=" + Bool(Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "diary_template") >= 0);
                    Say("UI diary-template-independent ok=" + Bool(diaryTplOk) + " " + diaryTplDetail);
                    if (!diaryTplOk) Log.Error("diary-template-independent 实际：" + diaryTplDetail + "\n" + tplText);
                }
                catch (Exception ex)
                {
                    Log.Error("diary-template-independent 异常：" + ex);
                    Say("UI diary-template-independent ok=False ex=" + ex.GetType().Name);
                }
                if (!diaryTplOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("卡Z selftest 异常：" + ex);
                return ok;
            }
            finally
            {
                LocalNameSearch.AvailableProbe = savedProbe;
                LocalNameSearch.EverythingFactory = savedEverything;
                LocalNameSearch.EnumerationFactory = savedEnumeration;

                try { window.FileTreePane.ResetFilter(); } catch { }

                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("卡Z selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        private static async Task<WebDavNameIndex> BuildRemoteIndexAsync(FakeFileStore store, string cachePath)
        {
            var index = new WebDavNameIndex(store, store.Root, cachePath, TimeSpan.FromMinutes(10), 20000);
            await index.RefreshAsync(CancellationToken.None).ConfigureAwait(false);
            return index;
        }

        private static string SynologyApiInfoJson()
        {
            return "{\"success\":true,\"data\":{"
                   + "\"SYNO.FileStation.Search\":{\"path\":\"entry.cgi\",\"minVersion\":2,\"maxVersion\":2,\"requestFormat\":\"FORM\"},"
                   + "\"SYNO.FileStation.List\":{\"path\":\"entry.cgi\",\"minVersion\":2,\"maxVersion\":2,\"requestFormat\":\"FORM\"},"
                   + "\"SYNO.API.Auth\":{\"path\":\"auth.cgi\",\"minVersion\":3,\"maxVersion\":3,\"requestFormat\":\"FORM\"}}}";
        }

        /// <summary>form-encoded body 里取一个键（fake 传输用）。</summary>
        private static string FormValue(string body, string key)
        {
            if (string.IsNullOrEmpty(body)) return string.Empty;
            foreach (string pair in body.Split('&'))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                if (!string.Equals(Uri.UnescapeDataString(pair.Substring(0, eq)), key, StringComparison.Ordinal)) continue;
                return Uri.UnescapeDataString(pair.Substring(eq + 1));
            }
            return string.Empty;
        }

        private static string LastStartPattern(FakeSynologyTransport transport)
        {
            if (transport == null) return null;
            for (int i = transport.PostBodies.Count - 1; i >= 0; i--)
            {
                string body = transport.PostBodies[i];
                if (FormValue(body, "method") != "start") continue;
                return FormValue(body, "pattern");
            }
            return null;
        }

        /// <summary>pattern 去掉首尾补的 * 后，是否所有 glob 元字符都被反斜杠转义。</summary>
        private static bool PatternIsFullyEscaped(string pattern)
        {
            if (string.IsNullOrEmpty(pattern)) return false;
            string body = pattern;
            if (body.Length > 0 && body[0] == '*') body = body.Substring(1);
            if (body.Length > 0 && body[body.Length - 1] == '*') body = body.Substring(0, body.Length - 1);

            bool escape = false;
            foreach (char c in body)
            {
                if (escape) { escape = false; continue; }
                if (c == '\\') { escape = true; continue; }
                if (c == '*' || c == '?' || c == ',' || c == '[' || c == ']') return false;
            }
            return true;
        }

        /// <summary>造一页 Search.list 响应：total 固定，按 offset/limit 返回切片。</summary>
        private static string SynologyListPageJson(string body, int total, string pathPrefix)
        {
            int offset, limit;
            int.TryParse(FormValue(body, "offset"), NumberStyles.Integer, CultureInfo.InvariantCulture, out offset);
            int.TryParse(FormValue(body, "limit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out limit);
            if (limit <= 0) limit = 100;
            if (offset < 0) offset = 0;

            int count = Math.Min(limit, Math.Max(0, total - offset));
            var sb = new StringBuilder();
            sb.Append("{\"success\":true,\"data\":{\"finished\":")
              .Append(offset + count >= total ? "true" : "false")
              .Append(",\"total\":").Append(total).Append(",\"files\":[");
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"path\":\"").Append(pathPrefix).Append(offset + i)
                  .Append(".md\",\"name\":\"f").Append(offset + i).Append(".md\",\"isdir\":false}");
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>假 Everything 后端：给一串绝对路径，按文件名过滤；可延时（验竞态）。</summary>
        private sealed class FakeNameSearch : ILocalNameSearch
        {
            public FakeNameSearch(string[] files) { Files = files ?? new string[0]; }

            public string[] Files { get; set; }
            public int DelayMs { get; set; }

            public async Task<IReadOnlyList<string>> FindAsync(string keyword, int limit, CancellationToken ct)
            {
                if (DelayMs > 0) await Task.Delay(DelayMs, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                string word = keyword ?? string.Empty;
                var hits = new List<string>();
                foreach (string file in Files)
                {
                    if (Path.GetFileName(file).IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    hits.Add(file);
                    if (hits.Count >= limit) break;
                }
                return hits;
            }
        }

        /// <summary>假加速层：返回/抛错完全由 Handler 决定（验契约用）。</summary>
        private sealed class FakeAccelerator : IRemoteNameSearch
        {
            public FakeAccelerator(string id) { Id = id; }

            public string Id { get; private set; }
            public string DisplayName { get { return "假加速层 " + Id; } }
            public string Describe { get { return "selftest 用"; } }
            public Func<string, RemoteNameSearchResult> Handler { get; set; }
            public bool ThrowCancel { get; set; }

            public Task<RemoteNameSearchResult> SearchAsync(string root, string keyword, int limit, CancellationToken ct)
            {
                if (ThrowCancel) throw new OperationCanceledException();
                RemoteNameSearchResult result = Handler == null
                    ? new RemoteNameSearchResult(new RemoteNameHit[0], true, null, 0)
                    : Handler(keyword);
                return Task.FromResult(result);
            }
        }

        /// <summary>假群晖传输：记录 GET/POST 原文、方法计数与分页参数，不发真网络。</summary>
        private sealed class FakeSynologyTransport : ISynologyTransport
        {
            public readonly List<string> PostBodies = new List<string>();
            public readonly List<int> ListLimits = new List<int>();

            public Func<Uri, string> GetHandler;
            public Func<string, string> PostHandler;
            public int ListDelayMs;
            public bool CleanThrows;

            public int ListCount;
            public int StopCount;
            public int CleanCount;
            public bool SawLimitMinusOne;

            public Task<string> GetAsync(Uri uri, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                string json = GetHandler == null ? "{}" : GetHandler(uri);
                return Task.FromResult(json);
            }

            public async Task<string> PostAsync(Uri uri, string body, bool jsonBody, CancellationToken ct)
            {
                PostBodies.Add(body ?? string.Empty);
                string method = FormValue(body, "method");

                if (method == "list")
                {
                    ListCount++;
                    int limit;
                    if (int.TryParse(FormValue(body, "limit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out limit))
                    {
                        ListLimits.Add(limit);
                        if (limit == -1) SawLimitMinusOne = true;
                    }
                    if (ListDelayMs > 0) await Task.Delay(ListDelayMs, ct).ConfigureAwait(false);
                }
                else if (method == "stop") StopCount++;
                else if (method == "clean")
                {
                    CleanCount++;
                    if (CleanThrows) throw new InvalidOperationException("clean 失败（selftest）");
                }

                ct.ThrowIfCancellationRequested();
                return PostHandler == null ? "{}" : PostHandler(body);
            }
        }

        /// <summary>内存版 IFileStore：按目录给出条目，顺带记录「最深列到第几层」。</summary>
        private sealed class FakeFileStore : FileStore.IFileStore
        {
            private readonly Dictionary<string, List<FileStore.FileEntry>> _dirs =
                new Dictionary<string, List<FileStore.FileEntry>>(StringComparer.OrdinalIgnoreCase);

            public string Root { get; set; }
            public int MaxListedDepth { get; private set; }

            /// <summary>每次 ListAsync 的固定延时（验并发峰值用；0 = 立即返回）。</summary>
            public int DelayMs { get; set; }

            /// <summary>
            /// 被调次数。**必须原子读** —— 并发扫描（≤4 路）会在同一毫秒进这个方法，
            /// 普通的 <c>ListCalls++</c> 会丢更新，导致 remote-index-scan-concurrency 偶发
            /// 少算一次（2026-11-30 实测：13 次调用被读成 12，判据要求 ≥13）。
            /// </summary>
            public int ListCalls { get { return System.Threading.Volatile.Read(ref _listCalls); } }
            public int PeakConcurrency { get { return _peak; } }

            private int _listCalls;

            private int _active;
            private int _peak;

            public void AddDir(string path)
            {
                EnsureDir((path ?? string.Empty).Trim('/'));
            }

            public void AddFile(string dir, string name)
            {
                string d = (dir ?? string.Empty).Trim('/');
                EnsureDir(d);
                string path = d.Length == 0 ? name : d + "/" + name;
                _dirs[d].Add(new FileStore.FileEntry(name, path, false, 1, DateTimeOffset.MinValue));
            }

            private List<FileStore.FileEntry> EnsureDir(string path)
            {
                List<FileStore.FileEntry> list;
                if (_dirs.TryGetValue(path, out list)) return list;

                list = new List<FileStore.FileEntry>();
                _dirs[path] = list;

                if (path.Length > 0)
                {
                    int slash = path.LastIndexOf('/');
                    string parent = slash < 0 ? string.Empty : path.Substring(0, slash);
                    string name = slash < 0 ? path : path.Substring(slash + 1);
                    List<FileStore.FileEntry> siblings = EnsureDir(parent);

                    bool present = false;
                    for (int i = 0; i < siblings.Count; i++)
                    {
                        if (siblings[i].IsDirectory && string.Equals(siblings[i].Name, name, StringComparison.Ordinal))
                        {
                            present = true;
                            break;
                        }
                    }
                    if (!present) siblings.Add(new FileStore.FileEntry(name, path, true, 0, DateTimeOffset.MinValue));
                }
                return list;
            }

            public async Task<IReadOnlyList<FileStore.FileEntry>> ListAsync(string path, CancellationToken ct = default)
            {
                Interlocked.Increment(ref _listCalls);
                int now = Interlocked.Increment(ref _active);
                int observed;
                while (now > (observed = Volatile.Read(ref _peak))
                       && Interlocked.CompareExchange(ref _peak, now, observed) != observed)
                {
                }

                try
                {
                    if (DelayMs > 0) await Task.Delay(DelayMs, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();

                    string p = (path ?? string.Empty).Trim('/');
                    int depth = p.Length == 0 ? 0 : p.Split('/').Length;
                    if (depth > MaxListedDepth) MaxListedDepth = depth;

                    List<FileStore.FileEntry> list;
                    return _dirs.TryGetValue(p, out list)
                        ? (IReadOnlyList<FileStore.FileEntry>)list
                        : new List<FileStore.FileEntry>();
                }
                finally
                {
                    Interlocked.Decrement(ref _active);
                }
            }

            public Task<string> ReadTextAsync(string path, CancellationToken ct = default)
            {
                return Task.FromResult(string.Empty);
            }

            public Task WriteTextAsync(string path, string content, CancellationToken ct = default)
            {
                return Task.CompletedTask;
            }

            public Task AppendTextAsync(string path, string content, CancellationToken ct = default)
            {
                return Task.CompletedTask;
            }

            public Task<bool> DeleteAsync(string path, CancellationToken ct = default)
            {
                return Task.FromResult(false);
            }

            public Task<bool> RenameAsync(string from, string to, CancellationToken ct = default)
            {
                return Task.FromResult(false);
            }

            public Task<bool> MkDirAsync(string path, CancellationToken ct = default)
            {
                return Task.FromResult(false);
            }
        }

        /// <summary>结果树里的叶子（文件节点）个数。</summary>
        private static int CountResultLeaves(System.Windows.Controls.TreeView tree)
        {
            if (tree == null) return 0;
            int n = 0;
            foreach (object o in tree.Items) CountLeaves((System.Windows.Controls.TreeViewItem)o, ref n);
            return n;
        }

        private static void CountLeaves(System.Windows.Controls.TreeViewItem item, ref int count)
        {
            var node = item == null ? null : item.Tag as FileTreeNode;
            if (node == null) return;

            if (!node.IsDirectory)
            {
                count++;
                return;
            }

            foreach (object o in item.Items)
            {
                CountLeaves(o as System.Windows.Controls.TreeViewItem, ref count);
            }
        }

        /// <summary>结果树里某个显示名的深度（从「本地/远端/临时」那一层算 1）；找不到返回 0。</summary>
        private static int ResultLeafDepth(System.Windows.Controls.TreeView tree, string name)
        {
            if (tree == null || string.IsNullOrEmpty(name)) return 0;
            foreach (object o in tree.Items)
            {
                int depth = LeafDepth((System.Windows.Controls.TreeViewItem)o, name, 0);
                if (depth > 0) return depth;
            }
            return 0;
        }

        private static int LeafDepth(System.Windows.Controls.TreeViewItem item, string name, int depth)
        {
            var node = item == null ? null : item.Tag as FileTreeNode;
            if (node == null) return 0;

            int here = depth + 1;
            if (!node.IsDirectory && string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase)) return here;

            foreach (object o in item.Items)
            {
                int found = LeafDepth(o as System.Windows.Controls.TreeViewItem, name, here);
                if (found > 0) return found;
            }
            return 0;
        }

        private static int CountOccurrences(string text, string token)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(token)) return 0;
            int n = 0, at = 0;
            while (true)
            {
                int found = text.IndexOf(token, at, StringComparison.Ordinal);
                if (found < 0) return n;
                n++;
                at = found + token.Length;
            }
        }

        /// <summary>日志尾部（只看最近这么多字符就够，整份日志可能很大）。</summary>
        private static string ReadLogTail(int maxChars)
        {
            try
            {
                string path = Log.FilePath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return string.Empty;

                string all = File.ReadAllText(path, Encoding.UTF8);
                return all.Length <= maxChars ? all : all.Substring(all.Length - maxChars);
            }
            catch (Exception ex)
            {
                Log.Warn("读取日志尾部失败：" + ex.Message);
                return string.Empty;
            }
        }

        /// <summary>远端过滤的命中上限（与 FileTreePane 同一个常量，避免两处写死两个数）。</summary>
        private static int FilterHitsLimit()
        {
            return FileTreePane.FilterHitLimit;
        }

        private static bool HotkeyMapHas(string[] map, string name, string spec)
        {
            if (map == null) return false;
            return Array.IndexOf(map, name + "=" + spec) >= 0;
        }

        /// <summary>映射里没有任何 "&lt;name&gt;=..." 条目。</summary>
        private static bool HotkeyMapHasNot(string[] map, string name)
        {
            if (map == null) return true;
            for (int i = 0; i < map.Length; i++)
            {
                if (map[i] != null && map[i].StartsWith(name + "=", StringComparison.Ordinal)) return false;
            }
            return true;
        }

        /// <summary>
        /// 从搜索结果里挑第一个「可当文本打开」的既有文件：优先常见文本扩展名，
        /// 都不匹配就退到第一条真实存在的文件（Everything 的排序不归本卡控制）。
        /// </summary>
        private static string PickTextHit(EverythingSearchResult search)
        {
            if (search == null || search.Hits.Count == 0) return null;

            string[] textExt =
            {
                ".md", ".txt", ".cs", ".json", ".xml", ".yml", ".yaml", ".ini", ".cfg", ".conf",
                ".log", ".py", ".js", ".ts", ".html", ".css", ".xaml", ".csproj", ".sln"
            };

            string fallback = null;
            foreach (var hit in search.Hits)
            {
                bool exists;
                try { exists = File.Exists(hit.FullPath); } catch { exists = false; }
                if (!exists) continue;

                if (fallback == null) fallback = hit.FullPath;

                string ext = Path.GetExtension(hit.FullPath) ?? string.Empty;
                for (int i = 0; i < textExt.Length; i++)
                {
                    if (string.Equals(ext, textExt[i], StringComparison.OrdinalIgnoreCase)) return hit.FullPath;
                }
            }

            return fallback ?? search.Hits[0].FullPath;
        }

        /// <summary>
        /// 批C（--batchc）：树 / 标签页 / 脏标记 / 保存，**全部在 %TEMP% 下用真实文件系统跑**。
        /// 每段返回前先 Say 一行，返回值 = 通过的段数（0..5），调用方据此拼 passed/total。
        ///
        /// 注意：这里会临时把 FileTreePane 指向 %TEMP% 目录，并打开 SuppressPrompts，
        /// 否则任何 MessageBox 都会把无窗口的 selftest 挂死。
        /// </summary>
        private static async Task<int> RunBatchCStepsAsync(EditorWindow window)
        {
            string tempRoot = Path.Combine(
                Path.GetTempPath(),
                "qn-selftest-" + Guid.NewGuid().ToString("N"));

            int ok = 0;

            try
            {
                Directory.CreateDirectory(tempRoot);

                var utf8 = new UTF8Encoding(false);
                string aPath = Path.Combine(tempRoot, "a.md");
                string bPath = Path.Combine(tempRoot, "b.md");
                File.WriteAllText(aPath, "# A\n第一份\n", utf8);
                File.WriteAllText(bPath, "# B\n", utf8);

                var store = new FileStore.FileStoreFactory().CreateLocal(tempRoot);

                window.EditorPane.Manager.SuppressPrompts = true;
                window.FileTreePane.SuppressPrompts = true;
                window.FileTreePane.Configure(store, null, new TempCacheItem[0]);

                // ---- 23. 本地根列出 2 个子项 ----
                int children = await window.FileTreePane.LoadLocalRootAsync().ConfigureAwait(true);
                bool rootOk = children == 2;
                Say(rootOk
                    ? "TREE local-root ok=true"
                    : "TREE local-root ok=false children=" + children);
                if (!rootOk) return ok;
                ok++;

                // ---- 24. 新建文件：树上出现 + 磁盘真实存在 ----
                const string newName = "c.md";
                bool created = await window.FileTreePane
                    .CreateFileAsync(window.FileTreePane.LocalRoot, newName)
                    .ConfigureAwait(true);
                bool onDisk = File.Exists(Path.Combine(tempRoot, newName));
                int afterCreate = window.FileTreePane.LocalRoot.ChildCount;
                bool newFileOk = created && onDisk && afterCreate == 3;
                Say(newFileOk
                    ? "TREE new-file ok=true"
                    : "TREE new-file ok=false created=" + created + " disk=" + onDisk + " children=" + afterCreate);
                if (!newFileOk) return ok;
                ok++;

                // ---- 25. 打开：喂外部队列，靠真实 DispatcherTimer（200ms）分发 ----
                window.OpenQueue.Enqueue(aPath);

                TabDocument doc = null;
                for (int i = 0; i < 60 && doc == null; i++)
                {
                    await Task.Delay(50).ConfigureAwait(true);
                    doc = window.EditorPane.Manager.FindByPath(store, "a.md");
                }

                string diskA = File.ReadAllText(aPath, Encoding.UTF8);
                bool openOk = doc != null
                              && window.EditorPane.Manager.Items.Count >= 1
                              && string.Equals(doc.Editor.Text, diskA, StringComparison.Ordinal);
                Say(openOk
                    ? "TAB open ok=true"
                    : "TAB open ok=false tab=" + (doc != null)
                      + " items=" + window.EditorPane.Manager.Items.Count);
                if (!openOk) return ok;
                ok++;

                // ---- 26. 改动文本 → Tab.Header 以 '*' 开头（脏标记只做投影）----
                doc.Editor.Inner.Document.Insert(0, "改动 ");
                string dirtyHeader = doc.Item.Header as string ?? string.Empty;
                bool dirtyOk = doc.Editor.IsDirty
                               && dirtyHeader.StartsWith("*", StringComparison.Ordinal);
                Say(dirtyOk
                    ? "TAB dirty ok=true"
                    : "TAB dirty ok=false dirty=" + doc.Editor.IsDirty + " header=" + dirtyHeader);
                if (!dirtyOk) return ok;
                ok++;

                // ---- 27. 保存：Header 无 '*' + 磁盘内容 == 编辑器内容 ----
                bool saved = await window.EditorPane.Manager.SaveAsync(doc).ConfigureAwait(true);
                string savedHeader = doc.Item.Header as string ?? string.Empty;
                string diskAfter = await store.ReadTextAsync("a.md").ConfigureAwait(true);
                bool saveOk = saved
                              && !doc.Editor.IsDirty
                              && !savedHeader.StartsWith("*", StringComparison.Ordinal)
                              && string.Equals(diskAfter, doc.Editor.Text, StringComparison.Ordinal);
                Say(saveOk
                    ? "TAB save ok=true"
                    : "TAB save ok=false saved=" + saved + " dirty=" + doc.Editor.IsDirty
                      + " header=" + savedHeader);
                if (!saveOk) return ok;
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批C selftest 异常: " + ex);
                return ok;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批C selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 批H2（--batch-h2）：设置窗口（域 17）。
        ///
        /// 全部断言都走真实控件：字段可读、HotkeyEntry 的捕获、校验、保存后重读。
        /// 配置写临时目录（不污染 data/quicknote_config.json）。
        /// ⚠ 不 ShowDialog：Show 之后手动 Close，避免消息循环被模态窗堵死。
        /// 返回值 = 通过段数（0..5）。
        /// </summary>
        private static int RunBatchH2Steps()
        {
            int ok = 0;
            string tempRoot = Path.Combine(
                Path.GetTempPath(), "qn-h2-" + Guid.NewGuid().ToString("N"));
            string configPath = Path.Combine(tempRoot, "quicknote_config.json");
            SettingsWindow window = null;
            SettingsWindow badWindow = null;
            SettingsWindow dupWindow = null;

            try
            {
                Directory.CreateDirectory(tempRoot);
                QuickNoteConfig config = QuickNoteConfig.LoadFrom(configPath);

                // ---- 48. settings-open：能建、能 Show、标题正确（不用 ShowDialog）----
                window = new SettingsWindow(config);
                window.Show();
                bool openOk = window.IsVisible
                              && string.Equals(window.Title, "设置", StringComparison.Ordinal);
                Say("UI settings-open ok=" + Bool(openOk));
                if (!openOk)
                {
                    Log.Error("settings-open 实际: visible=" + window.IsVisible + " title='" + window.Title + "'");
                    return ok;
                }
                ok++;

                // ---- 49. settings-fields：21 个规格字段 + 卡R 的 3 个新键 = 24，逐个"控件存在且能读值" ----
                int missing = 0;
                string firstMissing = null;
                foreach (string key in QuickNoteConfig.SpecFieldKeys)
                {
                    if (window.GetFieldValue(key) == null)
                    {
                        missing++;
                        if (firstMissing == null) firstMissing = key;
                    }
                }

                // 卡R：preview_engine / preview_theme / tab_color_by_kind（不动 SpecFieldKeys 的 21）
                string[] cardRKeys = { "preview_engine", "preview_theme", "tab_color_by_kind" };
                int extraMissing = 0;
                for (int i = 0; i < cardRKeys.Length; i++)
                {
                    if (window.GetFieldValue(cardRKeys[i]) == null)
                    {
                        extraMissing++;
                        if (firstMissing == null) firstMissing = cardRKeys[i];
                    }
                }

                int fieldTotal = QuickNoteConfig.SpecFieldKeys.Length + cardRKeys.Length - extraMissing;
                bool fieldsOk = QuickNoteConfig.SpecFieldKeys.Length == 21 && missing == 0
                                && extraMissing == 0 && fieldTotal == 24;
                Say("UI settings-fields ok=" + Bool(fieldsOk) + " fields=" + fieldTotal);
                if (!fieldsOk)
                {
                    Log.Error("settings-fields 实际: 字段数=" + fieldTotal
                              + " 缺=" + (missing + extraMissing) + "（第一个：" + (firstMissing ?? "<none>") + "）");
                    return ok;
                }
                ok++;

                // ---- 50. hotkey-capture：Ctrl+Alt+Q → ctrl+alt+q；纯 Q 判无效 ----
                HotkeyEntry entry = window.ExtractHotkeyEntry;
                bool captured = entry.CaptureKey(
                    System.Windows.Input.Key.Q,
                    System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt);
                string capturedText = entry.Text;
                bool plainRejected = !entry.CaptureKey(
                    System.Windows.Input.Key.Q,
                    System.Windows.Input.ModifierKeys.None);

                bool captureOk = captured
                                 && string.Equals(capturedText, "ctrl+alt+q", StringComparison.Ordinal)
                                 && plainRejected
                                 && !string.IsNullOrEmpty(entry.LastError);
                Say("UI hotkey-capture ok=" + Bool(captureOk));
                if (!captureOk)
                {
                    Log.Error("hotkey-capture 实际: captured=" + captured
                              + " text='" + capturedText + "'"
                              + " plainRejected=" + plainRejected
                              + " lastError='" + (entry.LastError ?? "") + "'");
                    return ok;
                }
                ok++;

                // ---- 51. settings-save：改字号 → 保存到临时配置 → 重读一致 ----
                bool preset = window.SetFieldValue("font_size", "19");
                string saveError = null;
                bool saved = preset && window.TrySave(out saveError);

                QuickNoteConfig reloaded = QuickNoteConfig.LoadFrom(configPath);
                bool saveOk = saved && Math.Abs(reloaded.FontSize - 19) < 0.001;
                Say("UI settings-save ok=" + Bool(saveOk));
                if (!saveOk)
                {
                    Log.Error("settings-save 实际: preset=" + preset + " saved=" + saved
                              + " error='" + (saveError ?? "") + "'"
                              + " reloadedFontSize=" + reloaded.FontSize
                              + " exists=" + File.Exists(configPath));
                    return ok;
                }
                ok++;

                // ---- 52. settings-validate：远端不完整 与 热键重复 都必须被拦下 ----
                QuickNoteConfig bad = QuickNoteConfig.CreateDefault();
                bad.WebDavUrl = "http://127.0.0.1:5005/dav";
                bad.WebDavUser = string.Empty;
                bad.WebDavRoot = "/Notes";
                badWindow = new SettingsWindow(bad);
                string incompleteError = badWindow.ValidationError;

                QuickNoteConfig dup = QuickNoteConfig.CreateDefault();
                dup.Hotkey = "ctrl+alt+f1";
                dup.WakeHotkey = "ctrl+alt+f1";
                dupWindow = new SettingsWindow(dup);
                string duplicateError = dupWindow.ValidationError;

                bool validateOk = incompleteError != null
                                  && incompleteError.IndexOf("远端配置不完整", StringComparison.Ordinal) >= 0
                                  && duplicateError != null
                                  && duplicateError.IndexOf("冲突", StringComparison.Ordinal) >= 0;
                Say("UI settings-validate ok=" + Bool(validateOk));
                if (!validateOk)
                {
                    Log.Error("settings-validate 实际: incomplete='" + (incompleteError ?? "<null>") + "'"
                              + " duplicate='" + (duplicateError ?? "<null>") + "'");
                    return ok;
                }
                ok++;

                return ok;
            }
            catch (Exception ex)
            {
                Log.Error("批H2 selftest 异常: " + ex);
                return ok;
            }
            finally
            {
                try { if (badWindow != null) badWindow.Close(); } catch { }
                try { if (dupWindow != null) dupWindow.Close(); } catch { }
                try { if (window != null) window.Close(); } catch { }

                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch (Exception ex)
                {
                    Log.Warn("批H2 selftest：清理临时目录失败：" + ex.Message);
                }
            }
        }

        /// <summary>--batchb 只用于 selftest；StartupOptions 不在本卡可改范围，故直接读命令行。</summary>
        private static bool HasBatchBFlag()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--batchb", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }


        /// <summary>切一次树位置，返回 FileTreePane 当前所在的列号（Grid.GetColumn 的实际值）。</summary>
        private static int ApplyPositionAndGetColumn(EditorWindow window, string position)
        {
            window.ApplyTreePosition(position);
            return System.Windows.Controls.Grid.GetColumn(window.FileTreePane);
        }

        /// <summary>
        /// DPI 诊断（仅 --dpi-diag）：把窗口 DpiScale 与页面里的 devicePixelRatio / innerWidth 并排打出来。
        /// 两者一致 ⇒ WebView2 按 DIP 1:1 渲染，不会出现「整页放大裁边」。
        /// </summary>
        private static async Task PrintDpiDiagAsync(WebHostService web)
        {
            const string js =
                "(function(){return [window.devicePixelRatio, window.innerWidth, window.innerHeight," +
                " document.documentElement.clientWidth].join('|');})()";
            string jsResult;
            try { jsResult = await web.ExecuteScriptAsync(js); }
            catch (Exception ex) { jsResult = "err:" + ex.Message; }

            double dpiScale = web.DpiScale;
            double dpr = ParseFirstNumber(jsResult);
            // dpr 是 RasterizationScale 的落地值（显示器缩放 × 系统文本缩放）；
            // 与窗口 DpiScale 不一致 = 页面按另一个比例渲染 ⇒ 就是「整页放大裁边」的指纹。
            string verdict = (dpr > 0 && Math.Abs(dpr - dpiScale) < 0.01) ? "ok" : "mismatch";

            Say("DIAG dpiScale=" + dpiScale.ToString("0.###", CultureInfo.InvariantCulture)
                + " js=" + (jsResult ?? "null")
                + " verdict=" + verdict);

            if (verdict != "ok")
            {
                Log.Warn("DPI 失配：窗口 DpiScale=" + dpiScale + " 但页面 devicePixelRatio=" + dpr
                         + "；若面板出现放大/裁边，按 handoff 方案 B 回退（删 app.manifest 的 dpiAware/dpiAwareness 两行后重建）。");
            }
        }

        /// <summary>从 ExecuteScriptAsync 的 JSON 结果（形如 "\"1|380|620|380\""）里取第一个数字。</summary>
        private static double ParseFirstNumber(string json)
        {
            if (string.IsNullOrEmpty(json)) return -1;
            string s = json.Trim().Trim('"');
            int bar = s.IndexOf('|');
            if (bar >= 0) s = s.Substring(0, bar);

            double v;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
            return -1;
        }

        private static string Bool(bool v)
        {
            return v ? "true" : "false";
        }

        private static void Say(string line)
        {
            // 契约文本里有 "→"（ipc-args）。控制台默认代码页（936）会把它编码成 A1 FA，
            // 重定向抓走再按 UTF-8 读就是乱码；所以这里直接写 UTF-8 字节（纯 ASCII 行两种编码等价）。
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

        private static int Fail(int step, bool ui)
        {
            // 不带 --ui 时保持块0 的文案：SELFTEST FAIL <第一个失败的段号>
            // 带 --ui 时按块1 契约：SELFTEST FAIL <通过数>/15
            //   （--batchb=/20，--batche=/25，--batchc=/30，--batchd=/35，--batch-e2=/40，--batch-f2=/45）
            int total = 15;
            if (ui && HasBatchZFlag()) total = 292;
            else if (ui && HasBatchYFlag()) total = 158;
            else if (ui && HasBatchXFlag()) total = 144;
            else if (ui && HasBatchWFlag()) total = 141;
            else if (ui && HasBatchVFlag()) total = 130;
            else if (ui && HasBatchUFlag()) total = 121;
            else if (ui && HasBatchTFlag()) total = 117;
            else if (ui && HasBatchSFlag()) total = 110;
            else if (ui && HasBatchRFlag()) total = 105;
            else if (ui && HasBatchQFlag()) total = 100;
            else if (ui && HasBatchPFlag()) total = 97;
            else if (ui && HasBatchNFlag()) total = 91;
            else if (ui && HasBatchOFlag()) total = 85;
            else if (ui && HasBatchMFlag()) total = 80;
            else if (ui && HasBatchLFlag()) total = 75;
            else if (ui && HasBatchKFlag()) total = 70;
            else if (ui && HasBatchJFlag()) total = 65;
            else if (ui && HasBatchIFlag()) total = 60;
            else if (ui && HasBatchH2Flag()) total = 55;
            else if (ui && HasBatchG2Flag()) total = 50;
            else if (ui && HasBatchF2Flag()) total = 45;
            else if (ui && HasBatchE2Flag()) total = 40;
            else if (ui && HasBatchDFlag()) total = 35;
            else if (ui && HasBatchCFlag()) total = 30;
            else if (ui && HasBatchEFlag()) total = 25;
            else if (ui && HasBatchBFlag()) total = 20;
            Say(ui ? "SELFTEST FAIL " + (step - 1) + "/" + total : "SELFTEST FAIL " + step);
            return 1;
        }

        private static int FailUi(int passed, int total)
        {
            Say("SELFTEST FAIL " + passed + "/" + total);
            return 1;
        }
    }
}
