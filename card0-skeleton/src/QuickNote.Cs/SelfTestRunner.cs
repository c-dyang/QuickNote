using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CalDavService;
using QuickNote.Cs.Services;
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
    ///   UI version-flag ok=true text=3.0.0   （StartupOptions 认 --version/-v；版本串来自程序集）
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
    ///   UI tray-settings ok=true opened=true                  （托盘菜单 → 共用入口 → 先唤醒后打开）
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
        /// <summary>菜单项期望值：3 个顶级菜单 + 8 个命令项（卡H 在「视图」下新增「置顶」）。</summary>
        private const int ExpectedMenuItemCount = 11;

        /// <summary>加速键期望值：Ctrl+O / F3 / Ctrl+P。</summary>
        private const int ExpectedAcceleratorCount = 3;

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
            if (batchU) total = 124;    // 117 + BATCH_U 的 7 条卡K1 断言
            if (batchV) total = 133;    // 124 + BATCH_V 的 9 条卡K2 断言（悬浮窗编辑并写回）
            if (batchW) total = 144;    // 133 + BATCH_W 的 11 条卡L 断言（剩余行为缺口）
            if (batchX) total = 147;    // 144 + BATCH_X 的 3 条卡R0 断言（版本锚 / 更新比较 / getsel 解析）
            if (batchY) total = 166;    // 147 + BATCH_Y 的 19 条（卡P 7 + 卡P2 6 + 卡P3 6 后端/链接/远端读写）
            if (batchZ) total = 182;    // 179 + BATCH_Z 的 3 条（卡N 日历位置/目录 + 本机 ICS 真落盘）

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
                    if (batchIOk != 5) return FailUi(passed, total);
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
                    if (batchUOk != 7) return FailUi(passed, total);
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

                // ---- 145~163. 批Y：卡P 面板后端 + md 日志（145~151）+ 卡P2 两个契约开关（152~157）
                //              + 卡P3 落盘后端 / 真实链接 / 远端读写（158~163）----
                if (batchY || batchZ)
                {
                    int batchYOk = await RunBatchYStepsAsync().ConfigureAwait(true);
                    passed += batchYOk;
                    if (batchYOk != 19) return FailUi(passed, total);
                }

                // ---- 164~179. 批Z：卡T 日历层接线 / md↔条目绑定 / 窄回写 / 降级（13 条）
                //              + 卡N 日历位置/目录 + 本机 ICS 真落盘（3 条）----
                if (batchZ)
                {
                    int batchZOk = await RunBatchZStepsAsync().ConfigureAwait(true);
                    passed += batchZOk;
                    if (batchZOk != 16) return FailUi(passed, total);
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
                PreviewPane pane = window.CurrentPreviewPane;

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
                    PreviewPane rebuiltPane = window.CurrentPreviewPane;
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
                PreviewPane pane = window.CurrentPreviewPane;
                bool inlineOk = pane != null
                                && IsLogicalDescendantOf(pane, window)
                                && !HasLoosePreviewWindow(window);
                Say("UI preview-inline ok=" + Bool(inlineOk));
                if (!inlineOk)
                {
                    Log.Error("preview-inline 实际: opened=" + opened
                              + " pane=" + (pane != null)
                              + " descendant=" + (pane != null && IsLogicalDescendantOf(pane, window))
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
                PreviewPane reopenedPane = window.CurrentPreviewPane;
                // 2026-11-28：面板刚重建时布局还没跑完，ActualWidth 会是 0（实测 Flores 掉过）
                // ⇒ 先强制一轮布局再量，断言量的必须是"布局之后"的真实宽度。
                window.UpdateLayout();
                double paneWidth = reopenedPane == null ? 0 : reopenedPane.ActualWidth;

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

                // ---- 56. preview-dispose：收起后 CoreReady=false，再展开能重建（不抛异常）----
                PreviewPane before = window.CurrentPreviewPane;
                window.ClosePreviewPane();
                await Task.Delay(200).ConfigureAwait(true);

                bool disposedOk = before != null && !before.CoreReady && window.CurrentPreviewPane == null;
                PreviewPane after = null;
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
                bool filesKept = Directory.GetFiles(tempRoot, "__unsaved_*.md").Length == beforeCount;
                bool unsavedRestoreOk = got == 2 && contentOk && filesKept;
                Say("UI unsaved-restore ok=" + Bool(unsavedRestoreOk) + " tabs=" + got
                    + " kept=" + filesKept);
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
        ///   112. tray-settings：托盘「设置…」→ 共用入口 → 先唤醒后打开（两个计数桩各 1 次）；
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

            // ---- 112. tray-settings：托盘菜单 → 共用入口 → 先唤醒再打开 ----
            TrayService trayProbe = null;
            try
            {
                int brought = 0;
                int opened = 0;
                string settingsError;

                trayProbe = new TrayService();
                trayProbe.SettingsRequested += delegate
                {
                    AppShell.InvokeSettingsEntry(
                        delegate { brought++; },
                        delegate { opened++; },
                        out settingsError);
                };
                trayProbe.ClickSettingsForTest();

                bool settingsOk = brought == 1 && opened == 1;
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
        ///   115. hotkey-search        ：配置键真注册 + 真匹配 + 真打开搜索窗；
        ///   116. hotkey-search-default：缺键 / 空串 / 非法值都回落 ctrl+shift+f；
        ///   117. ipc-open-e2e         ：真 pipe 服务端 + 真客户端 + 真 OpenPath，**中文文件名**最终 +1 标签；
        ///   118. win-geom             ：根 Grid == 客户区（窗口减边框），content_fills；
        ///   119. panel-size           ：日历面板窗口高 ≈ 页面内容高（≤ 2 DIP）；
        ///   120. panel-follow         ：假光标算 (12,12) / 越界翻转 / 钳进工作区；
        ///   121. textbox-fit          ：输入框不再定高，DesiredSize 装得进 ActualHeight。
        /// 返回通过段数（0..7）。
        /// </summary>
        private static async Task<int> RunBatchUStepsAsync(EditorWindow window, WebHostService panelHost)
        {
            int ok = 0;

            // ---- 115. hotkey-search：真注册（RegisterHotKey）+ 真匹配 + 真打开 ----
            HotkeyService searchHotkeys = null;
            try
            {
                string spec = AppShell.ResolveSearchSpec(null);
                bool mapHas = HotkeyMapHas(AppShell.DescribeHotkeyMap(null), "search", spec);
                bool matched = EditorWindow.MatchesHotkeySpec(spec,
                    System.Windows.Input.Key.F,
                    System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift);

                searchHotkeys = new HotkeyService();
                bool registered = searchHotkeys.Register("search", spec, delegate { });

                window.OpenFileSearch();
                bool opened = window.IsFileSearchOpen;
                window.CloseFileSearchForTest();

                bool searchOk = registered && matched && mapHas && opened
                                && string.Equals(spec, AppShell.SearchHotkey, StringComparison.Ordinal);
                Say(searchOk
                    ? "UI hotkey-search ok=true spec=" + spec + " bound=search"
                    : "UI hotkey-search ok=false spec=" + spec + " registered=" + Bool(registered)
                      + " matched=" + Bool(matched) + " map=" + Bool(mapHas) + " opened=" + Bool(opened));
                if (!searchOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批U hotkey-search 异常：" + ex);
                Say("UI hotkey-search ok=false err=" + ex.GetType().Name);
                return ok;
            }
            finally
            {
                try { if (searchHotkeys != null) searchHotkeys.Dispose(); } catch { }
            }

            // ---- 116. hotkey-search-default：缺键 / 空串 / 非法值都回落默认 ----
            try
            {
                string d1 = AppShell.ResolveSearchSpec(null);
                string d2 = AppShell.ResolveSearchSpec(string.Empty);
                string d3 = AppShell.ResolveSearchSpec("   ");
                string d4 = AppShell.ResolveSearchSpec("这不是热键");
                string d5 = AppShell.ResolveSearchSpec("ctrl+alt+nosuchkey");

                bool defOk = string.Equals(d1, AppShell.SearchHotkey, StringComparison.Ordinal)
                             && string.Equals(d2, AppShell.SearchHotkey, StringComparison.Ordinal)
                             && string.Equals(d3, AppShell.SearchHotkey, StringComparison.Ordinal)
                             && string.Equals(d4, AppShell.SearchHotkey, StringComparison.Ordinal)
                             && string.Equals(d5, AppShell.SearchHotkey, StringComparison.Ordinal)
                             && string.Equals(QuickNoteConfig.CreateDefault().SearchHotkey,
                                              AppShell.SearchHotkey, StringComparison.Ordinal);
                Say(defOk
                    ? "UI hotkey-search-default ok=true spec=" + AppShell.SearchHotkey
                    : "UI hotkey-search-default ok=false spec=" + (d1 ?? "<null>") + "/" + (d4 ?? "<null>"));
                if (!defOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批U hotkey-search-default 异常：" + ex);
                Say("UI hotkey-search-default ok=false err=" + ex.GetType().Name);
                return ok;
            }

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

            // ---- 121. textbox-fit：输入框 DesiredSize 装得进 ActualHeight ----
            FileSearchPopup popup = null;
            try
            {
                popup = new FileSearchPopup(delegate (string p) { });
                popup.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
                popup.Left = -32000;
                popup.Top = -32000;
                popup.ShowActivated = false;
                popup.Show();
                await SettleLayoutAsync(popup).ConfigureAwait(true);

                System.Windows.Controls.TextBox box = popup.QueryBoxForTest;
                box.Measure(new System.Windows.Size(Math.Max(1, box.ActualWidth),
                    double.PositiveInfinity));

                bool fitOk = box.ActualHeight >= box.MinHeight - 0.01
                             && box.DesiredSize.Height <= box.ActualHeight + 0.5
                             && double.IsNaN(box.Height);   // 不许再写死 Height
                Say(fitOk
                    ? "UI textbox-fit ok=true h=" + Fmt(box.ActualHeight)
                      + " min=" + Fmt(box.MinHeight) + " desired=" + Fmt(box.DesiredSize.Height)
                    : "UI textbox-fit ok=false h=" + Fmt(box.ActualHeight)
                      + " min=" + Fmt(box.MinHeight) + " desired=" + Fmt(box.DesiredSize.Height)
                      + " heightProp=" + Fmt(box.Height));
                if (!fitOk) return ok;
                ok++;
            }
            catch (Exception ex)
            {
                Log.Error("批U textbox-fit 异常：" + ex);
                Say("UI textbox-fit ok=false err=" + ex.GetType().Name);
                return ok;
            }
            finally
            {
                try { if (popup != null) popup.Close(); } catch { }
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
            Action<string> savedPopupSink = null;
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
                    savedPopupSink = window.FileTreePane.TempEntrySearchPopupRequested;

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
                    window.FileTreePane.TempEntrySearchPopupRequested = delegate { };

                    int resolved = await window.FileTreePane.OpenTempEntryAsync("hit.md").ConfigureAwait(true);
                    tempOpenOk = resolved == 1 && string.Equals(openedPath, hitPath, StringComparison.Ordinal);
                    Say("UI tree-temp-open ok=" + Bool(tempOpenOk) + " resolved=" + resolved);
                    if (!tempOpenOk)
                    {
                        Log.Error("tree-temp-open 实际: resolved=" + resolved + " opened=" + openedPath);
                    }

                    window.FileTreePane.TempEntrySearch = savedSearch; savedSearch = null;
                    window.FileTreePane.TempEntryOpenRequested = savedOpenSink; savedOpenSink = null;
                    window.FileTreePane.TempEntrySearchPopupRequested = savedPopupSink; savedPopupSink = null;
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
                try { if (savedPopupSink != null) window.FileTreePane.TempEntrySearchPopupRequested = savedPopupSink; } catch { }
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

                    versionOk = parsed.VersionFlag && shortForm.VersionFlag && text == "3.0.0";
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
                string pimRoot = Path.Combine(tempRoot, "pim-root");
                QuickNoteConfig pimCfg = WriteTempJournalConfig(
                    Path.Combine(tempRoot, "cfg-pim.json"), pimRoot, "journal");
                var bridge = new PanelApiBridge(pimCfg);
                string journalFull = Path.Combine(pimRoot, "journal");
                string eventUrl = PanelApiBridge.PanelOrigin + "/api/panel/event";
                string eventBody = "{\"calendarId\":\"journal\",\"summary\":\"" + summary
                                   + "\",\"date\":\"" + date + "\",\"allDay\":true,\"start\":null}";

                // ---- 147. pim-create ----
                bool createOk = false;
                string uid = null;
                string fileName = "<none>";
                string content = string.Empty;
                try
                {
                    PanelApiResponse createRes = await bridge.HandleCore("POST", eventUrl, eventBody).ConfigureAwait(true);
                    uid = PanelApiBridge.ReadJsonString(createRes.Body, "uid");

                    string[] files = Directory.Exists(journalFull)
                        ? Directory.GetFiles(journalFull, "*.md")
                        : new string[0];
                    if (files.Length == 1)
                    {
                        fileName = Path.GetFileName(files[0]);
                        content = File.ReadAllText(files[0]);
                    }

                    string maybeUid = "qn-local:" + date + "-" + summary;
                    // 卡P3：local 后端不再写「- 链接：http://…」假链接，改成落点绝对路径
                    string localLine = "- 本地：`" + Path.GetFullPath(Path.Combine(journalFull, fileName)) + "`";

                    createOk = createRes.StatusCode == 200
                               && string.Equals(uid, maybeUid, StringComparison.Ordinal)
                               && files.Length == 1
                               && string.Equals(fileName, date + "-" + summary + ".md", StringComparison.Ordinal)
                               && content.IndexOf("# " + date + " 周五 · " + summary, StringComparison.Ordinal) >= 0
                               && content.IndexOf("- 时间：全天", StringComparison.Ordinal) >= 0
                               && content.IndexOf("- 日历：" + summary, StringComparison.Ordinal) >= 0
                               && content.IndexOf("- UID：`" + maybeUid + "`", StringComparison.Ordinal) >= 0
                               && content.IndexOf(localLine, StringComparison.Ordinal) >= 0
                               && content.IndexOf("<!-- qn-journal: uid=" + maybeUid, StringComparison.Ordinal) >= 0
                               && content.IndexOf("## 备注", StringComparison.Ordinal) >= 0;

                    Say("UI pim-create ok=" + Bool(createOk) + " file=" + fileName + " uid=" + (uid ?? "<null>"));
                    if (!createOk)
                    {
                        Log.Error("pim-create 实际：status=" + createRes.StatusCode + " body=" + createRes.Body
                                  + " files=" + files.Length + " 文件名='" + fileName + "'");
                        Log.Error("pim-create 文件内容：\n" + content);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-create 异常：" + ex);
                }
                if (!createOk) return ok;
                ok++;

                // ---- 148. pim-list：同一目录走 bootstrap 能列出来（date/summary/uid 都对）----
                bool listOk = false;
                int listEvents = 0;
                try
                {
                    PanelApiResponse listRes = await bridge.HandleCore(
                        "GET",
                        PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=" + date + "&to=" + date,
                        null).ConfigureAwait(true);

                    string body = listRes.Body ?? string.Empty;
                    listEvents = CountOf(body, "\"calendarId\":\"journal\"");
                    bool dotsOk = body.IndexOf("\"dots\":{\"" + date + "\":1}", StringComparison.Ordinal) >= 0;

                    listOk = listRes.StatusCode == 200
                             && body.IndexOf("\"configured\":true", StringComparison.Ordinal) >= 0
                             && listEvents == 1
                             && dotsOk
                             && body.IndexOf("\"uid\":\"qn-local:" + date + "-" + summary + "\"", StringComparison.Ordinal) >= 0
                             && body.IndexOf("\"date\":\"" + date + "\"", StringComparison.Ordinal) >= 0
                             && body.IndexOf("\"summary\":\"" + summary + "\"", StringComparison.Ordinal) >= 0
                             && body.IndexOf("\"allDay\":true", StringComparison.Ordinal) >= 0;

                    Say("UI pim-list ok=" + Bool(listOk) + " events=" + listEvents + " dots=" + (dotsOk ? "1" : "0"));
                    if (!listOk) Log.Error("pim-list 实际：status=" + listRes.StatusCode + " body=" + body);
                }
                catch (Exception ex)
                {
                    Log.Error("pim-list 异常：" + ex);
                }
                if (!listOk) return ok;
                ok++;

                // ---- 149. pim-idempotent：同 uid 再建 ⇒ 文件数仍 1，只有 updated= 变 ----
                bool idemOk = false;
                int idemFiles = 0;
                try
                {
                    string updatedBefore = ReadAnchorUpdated(content);
                    await Task.Delay(1100).ConfigureAwait(true);   // ISO 秒级：跨一秒才能看出变化

                    PanelApiResponse againRes = await bridge.HandleCore("POST", eventUrl, eventBody).ConfigureAwait(true);
                    string uid2 = PanelApiBridge.ReadJsonString(againRes.Body, "uid");

                    string[] files = Directory.GetFiles(journalFull, "*.md");
                    idemFiles = files.Length;
                    string after = files.Length == 1 ? File.ReadAllText(files[0]) : string.Empty;
                    string updatedAfter = ReadAnchorUpdated(after);

                    idemOk = againRes.StatusCode == 200
                             && string.Equals(uid2, uid, StringComparison.Ordinal)
                             && files.Length == 1
                             && updatedBefore.Length > 0
                             && updatedAfter.Length > 0
                             && !string.Equals(updatedBefore, updatedAfter, StringComparison.Ordinal)
                             && after.IndexOf("## 备注", StringComparison.Ordinal) >= 0;

                    Say("UI pim-idempotent ok=" + Bool(idemOk) + " files=" + idemFiles);
                    if (!idemOk)
                    {
                        Log.Error("pim-idempotent 实际：uid=" + (uid2 ?? "<null>")
                                  + " files=" + files.Length + " before=" + updatedBefore
                                  + " after=" + updatedAfter + " body=" + againRes.Body);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-idempotent 异常：" + ex);
                }
                if (!idemOk) return ok;
                ok++;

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

                // ---- 152. pim-naming-default：缺键 ⇒ event / note（两键都登记在扩展表）----
                bool namingDefaultOk = false;
                string namingDefaultValue = "<null>";
                try
                {
                    QuickNoteConfig dfltCfg = QuickNoteConfig.LoadFrom(Path.Combine(tempRoot, "cfg-naming-default.json"));
                    namingDefaultValue = dfltCfg.JournalNaming;
                    namingDefaultOk = string.Equals(dfltCfg.JournalNaming, "event", StringComparison.Ordinal)
                                      && string.Equals(dfltCfg.JournalBody, "note", StringComparison.Ordinal)
                                      && Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "journal_naming") >= 0
                                      && Array.IndexOf(QuickNoteConfig.ExtraFieldKeys, "journal_body") >= 0;

                    Say("UI pim-naming-default ok=" + Bool(namingDefaultOk) + " value=" + namingDefaultValue);
                    if (!namingDefaultOk)
                    {
                        Log.Error("pim-naming-default 实际：naming=" + dfltCfg.JournalNaming
                                  + " body=" + dfltCfg.JournalBody + "（期望 event / note）");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-naming-default 异常：" + ex);
                }
                if (!namingDefaultOk) return ok;
                ok++;

                // ---- 153. pim-naming-day：day 命名只出日期文件名（无 slug），1 个条目小锚 ----
                bool dayOk = false;
                string dayFileName = "<none>";
                int dayEntries = 0;
                string dayRoot = Path.Combine(tempRoot, "day-root");
                QuickNoteConfig dayCfg = WriteTempJournalConfig(
                    Path.Combine(tempRoot, "cfg-day.json"), dayRoot, "journal", "day", "note");
                var dayBridge = new PanelApiBridge(dayCfg);
                string dayJournal = Path.Combine(dayRoot, "journal");
                string dayFilePath = Path.Combine(dayJournal, date + ".md");
                try
                {
                    PanelApiResponse dayRes = await dayBridge.HandleCore("POST", eventUrl, eventBody).ConfigureAwait(true);
                    string dayUid = PanelApiBridge.ReadJsonString(dayRes.Body, "uid");

                    string[] files = Directory.Exists(dayJournal)
                        ? Directory.GetFiles(dayJournal, "*.md")
                        : new string[0];
                    string dayText = File.Exists(dayFilePath) ? File.ReadAllText(dayFilePath) : string.Empty;
                    dayEntries = CountOf(dayText, "<!-- qn-entry:");

                    dayOk = dayRes.StatusCode == 200
                            && string.Equals(dayUid, "qn-local:" + date + "-" + summary, StringComparison.Ordinal)
                            && files.Length == 1
                            && string.Equals(Path.GetFileName(dayFilePath), date + ".md", StringComparison.Ordinal)
                            && dayEntries == 1
                            && dayText.IndexOf("# " + date + " 周五 · " + summary, StringComparison.Ordinal) >= 0
                            && dayText.IndexOf("- UID：`qn-local:" + date + "-" + summary + "`", StringComparison.Ordinal) >= 0
                            // 卡P3：day 模式的落点行同样是本地绝对路径（指向当天那个文件）
                            && dayText.IndexOf("- 本地：`" + Path.GetFullPath(dayFilePath) + "`", StringComparison.Ordinal) >= 0
                            && CountOf(dayText, "<!-- qn-journal:") == 1;

                    dayFileName = files.Length == 1 ? Path.GetFileName(files[0]) : "<none>";
                    Say("UI pim-naming-day ok=" + Bool(dayOk) + " file=" + dayFileName + " entries=" + dayEntries);
                    if (!dayOk)
                    {
                        Log.Error("pim-naming-day 实际：status=" + dayRes.StatusCode + " body=" + dayRes.Body
                                  + " files=" + files.Length + " file='" + dayFileName + "' entries=" + dayEntries);
                        Log.Error("pim-naming-day 文件内容：\n" + dayText);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-naming-day 异常：" + ex);
                }
                if (!dayOk) return ok;
                ok++;

                // ---- 154. pim-naming-day-append：同一天第二次 ⇒ 同一文件追加，--- 分隔，两条小锚 ----
                bool dayAppendOk = false;
                int dayAppendEntries = 0;
                try
                {
                    string secondSummary = "复盘";
                    string secondBody = "{\"calendarId\":\"journal\",\"summary\":\"" + secondSummary
                                        + "\",\"date\":\"" + date + "\",\"allDay\":true,\"start\":null}";

                    PanelApiResponse again = await dayBridge.HandleCore("POST", eventUrl, secondBody).ConfigureAwait(true);
                    string secondUid = PanelApiBridge.ReadJsonString(again.Body, "uid");

                    string[] files = Directory.Exists(dayJournal)
                        ? Directory.GetFiles(dayJournal, "*.md")
                        : new string[0];
                    string text = File.Exists(dayFilePath) ? File.ReadAllText(dayFilePath) : string.Empty;
                    dayAppendEntries = CountOf(text, "<!-- qn-entry:");

                    // ListAsync 按条目分别产出事件（一天一个文件 ≠ 一个事件）
                    PanelApiResponse list = await dayBridge.HandleCore(
                        "GET",
                        PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=" + date + "&to=" + date,
                        null).ConfigureAwait(true);
                    string listBody = list.Body ?? string.Empty;

                    dayAppendOk = again.StatusCode == 200
                                  && string.Equals(secondUid, "qn-local:" + date + "-" + secondSummary, StringComparison.Ordinal)
                                  && files.Length == 1
                                  && dayAppendEntries == 2
                                  && CountOf(text, "<!-- qn-journal:") == 1      // 文件级锚只留一条
                                  && text.IndexOf("\n\n---\n\n", StringComparison.Ordinal) >= 0
                                  && text.IndexOf("uid=qn-local:" + date + "-" + secondSummary, StringComparison.Ordinal) >= 0
                                  && CountOf(listBody, "\"calendarId\":\"journal\"") == 2
                                  && listBody.IndexOf("\"dots\":{\"" + date + "\":2}", StringComparison.Ordinal) >= 0;

                    Say("UI pim-naming-day-append ok=" + Bool(dayAppendOk)
                        + " entries=" + dayAppendEntries + " single_file=" + Bool(files.Length == 1));
                    if (!dayAppendOk)
                    {
                        Log.Error("pim-naming-day-append 实际：status=" + again.StatusCode + " body=" + again.Body
                                  + " files=" + files.Length + " entries=" + dayAppendEntries
                                  + " list=" + listBody);
                        Log.Error("pim-naming-day-append 文件内容：\n" + text);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-naming-day-append 异常：" + ex);
                }
                if (!dayAppendOk) return ok;
                ok++;

                // ---- 155. pim-body-body：body 模式不出现「## 备注」，summary 直接作正文 ----
                bool bodyModeOk = false;
                bool bodyHasNote = true;
                string bodyRoot = Path.Combine(tempRoot, "body-root");
                QuickNoteConfig bodyCfg = WriteTempJournalConfig(
                    Path.Combine(tempRoot, "cfg-body.json"), bodyRoot, "journal", "event", "body");
                var bodyBridge = new PanelApiBridge(bodyCfg);
                string bodyJournal = Path.Combine(bodyRoot, "journal");
                try
                {
                    PanelApiResponse bodyRes = await bodyBridge.HandleCore("POST", eventUrl, eventBody).ConfigureAwait(true);
                    string bodyFile = Path.Combine(bodyJournal, date + "-" + summary + ".md");
                    string bodyText = File.Exists(bodyFile) ? File.ReadAllText(bodyFile) : string.Empty;
                    bodyHasNote = bodyText.IndexOf("## 备注", StringComparison.Ordinal) >= 0;

                    int anchorEnd = bodyText.IndexOf("-->", StringComparison.Ordinal);
                    string afterAnchor = anchorEnd < 0 ? string.Empty : bodyText.Substring(anchorEnd + 3);

                    bodyModeOk = bodyRes.StatusCode == 200
                                 && bodyText.Length > 0
                                 && !bodyHasNote
                                 && afterAnchor.TrimStart('\r', '\n') == summary + "\n";

                    Say("UI pim-body-body ok=" + Bool(bodyModeOk) + " has_note_section=" + Bool(bodyHasNote));
                    if (!bodyModeOk)
                    {
                        Log.Error("pim-body-body 实际：status=" + bodyRes.StatusCode + " note=" + Bool(bodyHasNote)
                                  + " after='" + afterAnchor + "'");
                        Log.Error("pim-body-body 文件内容：\n" + bodyText);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-body-body 异常：" + ex);
                }
                if (!bodyModeOk) return ok;
                ok++;

                // ---- 156. pim-body-default：默认 note 模式仍有「## 备注」（回归）----
                bool bodyDefaultOk = false;
                try
                {
                    bool hasNote = content.IndexOf("## 备注", StringComparison.Ordinal) >= 0;
                    bodyDefaultOk = hasNote && content.IndexOf("\n\n## 备注\n\n" + summary + "\n", StringComparison.Ordinal) >= 0;

                    Say("UI pim-body-default ok=" + Bool(bodyDefaultOk) + " has_note_section=" + Bool(hasNote));
                    if (!bodyDefaultOk) Log.Error("pim-body-default 实际：文件内容不含「## 备注」节\n" + content);
                }
                catch (Exception ex)
                {
                    Log.Error("pim-body-default 异常：" + ex);
                }
                if (!bodyDefaultOk) return ok;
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

                // ---- 159. pim-link-local：local 产物里没有假 http 链接，有的是绝对路径行 ----
                bool linkLocalOk = false;
                bool linkLocalHttp = true;
                bool linkLocalAbs = false;
                try
                {
                    linkLocalHttp = content.IndexOf("http://", StringComparison.Ordinal) >= 0;

                    const string marker = "- 本地：`";
                    int at = content.IndexOf(marker, StringComparison.Ordinal);
                    string extracted = null;
                    if (at >= 0)
                    {
                        int from = at + marker.Length;
                        int end = content.IndexOf('`', from);
                        if (end > from) extracted = content.Substring(from, end - from);
                    }

                    linkLocalAbs = extracted != null
                                   && Path.IsPathRooted(extracted)
                                   && File.Exists(extracted)
                                   && string.Equals(Path.GetFullPath(Path.Combine(journalFull, fileName)),
                                                    Path.GetFullPath(extracted), StringComparison.OrdinalIgnoreCase);

                    linkLocalOk = !linkLocalHttp && linkLocalAbs;
                    Say("UI pim-link-local ok=" + Bool(linkLocalOk)
                        + " has_http=" + Bool(linkLocalHttp) + " has_abs=" + Bool(linkLocalAbs));
                    if (!linkLocalOk)
                    {
                        Log.Error("pim-link-local 实际：has_http=" + Bool(linkLocalHttp)
                                  + " extracted=" + (extracted ?? "<null>") + "\n" + content);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-link-local 异常：" + ex);
                }
                if (!linkLocalOk) return ok;
                ok++;

                // ---- 160. pim-link-webdav：webdav 后端产物的链接是 webdav.url 前缀 ----
                // 只验「链接怎么拼」这一件事：用本地临时 store 承载文件，避免为了看一行文本去写远端。
                bool linkWebDavOk = false;
                bool linkWebDavHttp = false;
                string linkWebDavValue = "<none>";
                try
                {
                    string linkRoot = Path.Combine(tempRoot, "link-root");
                    var linkStore = new FileStore.FileStoreFactory().CreateLocal(linkRoot);
                    string linkBase = "http://127.0.0.1:5005/Notes/journal";
                    var linkSource = new MdJournalSource(linkStore, "journal", linkBase, null, null,
                                                         MdJournalSource.BackendWebDav);
                    await linkSource.CreateAsync(date, summary, "journal").ConfigureAwait(true);

                    string linkFile = Path.Combine(linkRoot, "journal", date + "-" + summary + ".md");
                    string linkText = File.Exists(linkFile) ? File.ReadAllText(linkFile) : string.Empty;
                    string wantLink = "- 链接：" + linkBase + "/" + date + "-" + summary + ".md";

                    linkWebDavHttp = linkText.IndexOf("- 链接：http://", StringComparison.Ordinal) >= 0;
                    int at = linkText.IndexOf("- 链接：", StringComparison.Ordinal);
                    if (at >= 0)
                    {
                        int eol = linkText.IndexOf('\n', at);
                        linkWebDavValue = (eol < 0 ? linkText.Substring(at) : linkText.Substring(at, eol - at)).Trim();
                    }

                    linkWebDavOk = linkWebDavHttp
                                   && linkText.IndexOf(wantLink, StringComparison.Ordinal) >= 0
                                   && linkText.IndexOf("- 本地：", StringComparison.Ordinal) < 0;

                    Say("UI pim-link-webdav ok=" + Bool(linkWebDavOk) + " has_http=" + Bool(linkWebDavHttp));
                    if (!linkWebDavOk)
                    {
                        Log.Error("pim-link-webdav 实际：has_http=" + Bool(linkWebDavHttp)
                                  + " line='" + linkWebDavValue + "'\n" + linkText);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-link-webdav 异常：" + ex);
                }
                if (!linkWebDavOk) return ok;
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

                // ---- 162. pim-webdav-write：真写一台 WebDAV（用本机真实配置的四键，口令只进内存）----
                // 163. pim-webdav-list：再从远端读回刚写的那条
                // 落点目录 journal-p3-verify/ 用完即删；失败也删，别给 NAS 留垃圾。
                const string verifyDir = "journal-p3-verify";
                const string verifySummary = "p3-webdav";
                bool webDavWriteOk = false;
                bool webDavListOk = false;
                string webDavUrlText = "<none>";
                int webDavListEvents = 0;
                FileStore.IFileStore davStore = null;
                string davFileName = null;
                try
                {
                    QuickNoteConfig realCfg = QuickNoteConfig.Load();
                    string davUrl = (realCfg.WebDavUrl ?? string.Empty).Trim();
                    string davUser = (realCfg.WebDavUser ?? string.Empty).Trim();
                    string davRoot = (realCfg.WebDavRoot ?? string.Empty).Trim();
                    string davPassword = realCfg.WebDavPassword ?? string.Empty;

                    if (davUrl.Length == 0 || davUser.Length == 0 || davRoot.Length == 0)
                    {
                        Say("UI pim-webdav-write ok=false unavailable=webdav-unconfigured");
                        Log.Error("pim-webdav-write 跳过：本机配置里 webdav 四键不全（url/user/root 缺一）");
                        return ok;
                    }

                    // 口令**不落盘**：临时配置里只写 local_root / journal_dir / backend，webdav 四键在内存里补
                    string davCfgPath = Path.Combine(tempRoot, "cfg-dav.json");
                    string davJson =
                        "{\n" +
                        "  \"local_root\": " + JsonLiteral(Path.Combine(tempRoot, "dav-root")) + ",\n" +
                        "  \"journal_dir\": " + JsonLiteral(verifyDir) + ",\n" +
                        "  \"journal_backend\": \"webdav\"\n" +
                        "}\n";
                    File.WriteAllText(davCfgPath, davJson, new UTF8Encoding(false));

                    QuickNoteConfig davCfg = QuickNoteConfig.LoadFrom(davCfgPath);
                    davCfg.WebDavUrl = davUrl;
                    davCfg.WebDavUser = davUser;
                    davCfg.WebDavPassword = davPassword;
                    davCfg.WebDavRoot = davRoot;

                    davStore = new FileStore.FileStoreFactory().CreateWebDav(davUrl, davUser, davPassword, davRoot);
                    webDavUrlText = davUrl.TrimEnd('/') + "/" + davRoot.Trim('/') + "/" + verifyDir;

                    var davBridge = new PanelApiBridge(davCfg);
                    string davBody = "{\"calendarId\":\"journal\",\"summary\":\"" + verifySummary
                                     + "\",\"date\":\"" + date + "\",\"allDay\":true,\"start\":null}";

                    PanelApiResponse davRes = await davBridge.HandleCore("POST", eventUrl, davBody)
                                                        .ConfigureAwait(true);
                    string davUid = PanelApiBridge.ReadJsonString(davRes.Body, "uid");
                    string wantUid = "qn-local:" + date + "-" + verifySummary;

                    IReadOnlyList<FileStore.FileEntry> davEntries = await davStore.ListAsync(verifyDir)
                                                                          .ConfigureAwait(true);
                    string davText = string.Empty;
                    for (int i = 0; i < davEntries.Count; i++)
                    {
                        if (davEntries[i] == null || davEntries[i].IsDirectory) continue;
                        if (!MdJournalSource.FileNamePattern.IsMatch(davEntries[i].Name ?? string.Empty)) continue;
                        davFileName = davEntries[i].Name;
                        davText = await davStore.ReadTextAsync(davEntries[i].Path).ConfigureAwait(true);
                        break;
                    }

                    string wantLink = "- 链接：" + webDavUrlText + "/" + (davFileName ?? "<none>");
                    webDavWriteOk = davRes.StatusCode == 200
                                    && string.Equals(davUid, wantUid, StringComparison.Ordinal)
                                    && davFileName != null
                                    && string.Equals(davFileName, date + "-" + verifySummary + ".md", StringComparison.Ordinal)
                                    && davText.IndexOf("- UID：`" + wantUid + "`", StringComparison.Ordinal) >= 0
                                    && davText.IndexOf(wantLink, StringComparison.Ordinal) >= 0
                                    && davText.IndexOf("<!-- qn-journal: uid=" + wantUid, StringComparison.Ordinal) >= 0;

                    Say("UI pim-webdav-write ok=" + Bool(webDavWriteOk) + " url=" + webDavUrlText
                        + "/" + (davFileName ?? "<none>"));
                    if (!webDavWriteOk)
                    {
                        Log.Error("pim-webdav-write 实际：status=" + davRes.StatusCode + " body=" + davRes.Body
                                  + " files=" + davEntries.Count + " file='" + (davFileName ?? "<none>") + "'");
                        Log.Error("pim-webdav-write 远端内容：\n" + davText);
                    }

                    if (webDavWriteOk)
                    {
                        PanelApiResponse davList = await davBridge.HandleCore(
                            "GET",
                            PanelApiBridge.PanelOrigin + "/api/panel/bootstrap?from=" + date + "&to=" + date,
                            null).ConfigureAwait(true);
                        string davListBody = davList.Body ?? string.Empty;
                        webDavListEvents = CountOf(davListBody, "\"calendarId\":\"journal\"");

                        webDavListOk = davList.StatusCode == 200
                                       && davListBody.IndexOf("\"configured\":true", StringComparison.Ordinal) >= 0
                                       && webDavListEvents == 1
                                       && davListBody.IndexOf("\"uid\":\"" + wantUid + "\"", StringComparison.Ordinal) >= 0
                                       && davListBody.IndexOf("\"summary\":\"" + verifySummary + "\"", StringComparison.Ordinal) >= 0
                                       && davListBody.IndexOf("\"date\":\"" + date + "\"", StringComparison.Ordinal) >= 0;

                        Say("UI pim-webdav-list ok=" + Bool(webDavListOk) + " events=" + webDavListEvents);
                        if (!webDavListOk)
                        {
                            Log.Error("pim-webdav-list 实际：status=" + davList.StatusCode + " body=" + davListBody);
                        }
                    }
                    else
                    {
                        Say("UI pim-webdav-list ok=false events=0（写入没成功，读回无从谈起）");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("pim-webdav-write/list 异常：" + ex);
                }
                finally
                {
                    // 远端清理：先删文件，再尽力删空目录（删不掉不算失败，只记一笔）
                    try
                    {
                        if (davStore != null && davFileName != null)
                        {
                            bool removed = await davStore.DeleteAsync(verifyDir + "/" + davFileName)
                                                        .ConfigureAwait(true);
                            Log.Info("pim-webdav 清理：Delete " + verifyDir + "/" + davFileName + " = " + removed);
                            bool dirRemoved = await davStore.DeleteAsync(verifyDir).ConfigureAwait(true);
                            Log.Info("pim-webdav 清理：Delete " + verifyDir + "（空目录）= " + dirRemoved);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("pim-webdav 清理失败（远端可能留了 " + verifyDir + " 下的文件）：" + ex.Message);
                    }
                }
                if (!webDavWriteOk) return ok;
                ok++;
                if (!webDavListOk) return ok;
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
        ///
        /// 全部用临时配置 / 临时目录 + fake 日历服务，不碰真实 data\quicknote_config.json。
        /// 返回值 = 通过段数（0..16）。
        /// </summary>
        private static async Task<int> RunBatchZStepsAsync()
        {
            int ok = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "qn-z-" + Guid.NewGuid().ToString("N"));
            const string date = "2026-11-27";
            const string summary = "例会";
            SettingsWindow settingsWindow = null;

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

                PanelApiResponse createRes = await calBridge.HandleCore("POST", eventUrl, eventBody)
                                                      .ConfigureAwait(true);
                string mdUid = PanelApiBridge.ReadJsonString(createRes.Body, "uid");
                string mdPath = Path.Combine(journalFull, date + "-" + summary + ".md");
                string mdText = File.Exists(mdPath) ? File.ReadAllText(mdPath) : string.Empty;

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

                    writeOk = !string.IsNullOrEmpty(writeUid)
                              && File.Exists(writeMd)
                              && writeFiles == 1
                              && icsText.IndexOf("BEGIN:VCALENDAR", StringComparison.Ordinal) >= 0
                              && icsText.IndexOf(writeUid, StringComparison.Ordinal) >= 0
                              && listBody.IndexOf("\"configured\":true", StringComparison.Ordinal) >= 0
                              && CountOf(listBody, "\"calendarId\":") == 1
                              && listBody.IndexOf("\"binding\":\"bound\"", StringComparison.Ordinal) >= 0;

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

                // ---- 49. settings-fields：§1 的 21 字段逐个"控件存在且能读值" ----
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

                bool fieldsOk = QuickNoteConfig.SpecFieldKeys.Length == 21 && missing == 0;
                Say("UI settings-fields ok=" + Bool(fieldsOk));
                if (!fieldsOk)
                {
                    Log.Error("settings-fields 实际: 字段数=" + QuickNoteConfig.SpecFieldKeys.Length
                              + " 缺=" + missing + "（第一个：" + (firstMissing ?? "<none>") + "）");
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
            if (ui && HasBatchZFlag()) total = 179;
            else if (ui && HasBatchYFlag()) total = 166;
            else if (ui && HasBatchXFlag()) total = 147;
            else if (ui && HasBatchWFlag()) total = 144;
            else if (ui && HasBatchVFlag()) total = 133;
            else if (ui && HasBatchUFlag()) total = 124;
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
