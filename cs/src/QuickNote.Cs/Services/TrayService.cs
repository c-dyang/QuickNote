using System;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 托盘服务 —— NotifyIcon 构建抄自 runever\cs\TrayApp.cs:197（BuildTray）。
    ///
    /// 图标优先用程序集资源里的 Assets/quicknote.ico（与 exe 的 ApplicationIcon、三个窗口的
    /// 窗口级 Icon 是同一张图，HANDOFF E §2A）；只有资源加载失败才回落到运行时 GDI 现画，
    /// 再失败退回 SystemIcons.Application —— 托盘图标「有没有」比「长什么样」重要。
    /// </summary>
    public sealed class TrayService : ITrayService
    {
        private readonly Forms.NotifyIcon _icon;
        private readonly Forms.ContextMenuStrip _menu;
        private readonly Forms.ToolStripMenuItem _miPause;
        private bool _paused;
        private bool _disposed;

        public event Action ShowMainRequested;
        public event Action SettingsRequested;
        public event Action ExitRequested;

        public TrayService()
        {
            _menu = new Forms.ContextMenuStrip();

            var miShow = new Forms.ToolStripMenuItem("显示主窗口");
            miShow.Font = new Drawing.Font(miShow.Font, Drawing.FontStyle.Bold);
            miShow.Click += delegate { Raise(ShowMainRequested); };
            _menu.Items.Add(miShow);

            var miSettings = new Forms.ToolStripMenuItem("设置…");
            miSettings.Click += delegate { Raise(SettingsRequested); };
            _menu.Items.Add(miSettings);

            _miPause = new Forms.ToolStripMenuItem("暂停");
            _miPause.CheckOnClick = true;
            _miPause.CheckedChanged += delegate { ApplyPaused(_miPause.Checked, true); };
            _menu.Items.Add(_miPause);

            _menu.Items.Add(new Forms.ToolStripSeparator());

            var miExit = new Forms.ToolStripMenuItem("退出");
            miExit.Click += delegate { Raise(ExitRequested); };
            _menu.Items.Add(miExit);

            _icon = new Forms.NotifyIcon
            {
                Icon = CreateIcon(),
                Text = "QuickNote 快速笔记",
                ContextMenuStrip = _menu,
                Visible = true
            };
            _icon.DoubleClick += delegate { Raise(ShowMainRequested); };

            Log.Info("托盘已创建 visible=" + _icon.Visible);
        }

        /// <summary>托盘图标当前是否可见（selftest 用，代替人眼判断）。</summary>
        public bool IsVisible
        {
            get { return !_disposed && _icon != null && _icon.Visible; }
        }

        public bool IsPaused
        {
            get { return _paused; }
        }

        public void ShowInfo(string title, string text)
        {
            try
            {
                if (_icon.Visible)
                {
                    _icon.ShowBalloonTip(4000, title, text, Forms.ToolTipIcon.Info);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("ShowBalloonTip 失败: " + ex.Message);
            }
            Log.Info("气泡：" + title + " — " + text);
        }

        public void SetPaused(bool paused)
        {
            ApplyPaused(paused, true);
        }

        private void ApplyPaused(bool paused, bool syncMenu)
        {
            _paused = paused;
            if (syncMenu && _miPause.Checked != paused) _miPause.Checked = paused;
            _icon.Text = paused ? "QuickNote 快速笔记（已暂停）" : "QuickNote 快速笔记";
            Log.Info("暂停状态 → " + paused);
        }

        /// <summary>
        /// 托盘事件一律走这里（卡J D2-06）：**显式切回 UI 线程**再调 handler。
        ///
        /// 以前直接 <c>handler()</c>，只靠「NotifyIcon 在 UI 线程创建」这条隐含前提才没出事 ——
        /// 现在收紧成代码级保证：
        ///   · 拿不到 Application（如早期收尾阶段）或已在 UI 线程 ⇒ 直接调（**避免 Invoke 自锁**）；
        ///   · 其余情况（后台线程回调）⇒ <c>Dispatcher.Invoke</c>，同步等 UI 线程跑完。
        /// 自检的 <c>tray-raise</c> 从后台线程触发一次，断言 handler 真在 UI 线程执行。
        /// </summary>
        private void Raise(Action handler)
        {
            if (handler == null) return;
            try
            {
                System.Windows.Threading.Dispatcher dispatcher = null;
                System.Windows.Application app = System.Windows.Application.Current;
                if (app != null) dispatcher = app.Dispatcher;

                if (dispatcher == null || dispatcher.CheckAccess())
                {
                    handler();
                    return;
                }

                dispatcher.Invoke(handler);
                Interlocked.Increment(ref _marshaledCount);
            }
            catch (Exception ex) { Log.Error("托盘事件处理异常: " + ex.Message); }
        }

        private static int _marshaledCount;

        /// <summary>累计「从非 UI 线程经 Dispatcher.Invoke 派发」的次数（selftest 断言用）。</summary>
        internal static int MarshaledCount
        {
            get { return Volatile.Read(ref _marshaledCount); }
        }

        /// <summary>自检入口：与菜单/双击/退出走同一条 <see cref="Raise"/>。</summary>
        internal void RaiseForTest(Action handler)
        {
            Raise(handler);
        }

        /// <summary>自检入口：等价于点托盘菜单「设置…」（同一个 Raise(SettingsRequested)）。</summary>
        internal void ClickSettingsForTest()
        {
            Raise(SettingsRequested);
        }

        // ============================================================
        // 图标
        // ============================================================
        /// <summary>托盘图标（internal 供 selftest 直接取：验证「优先用资源、不是现画」）。</summary>
        internal static Drawing.Icon CreateIcon()
        {
            Drawing.Icon embedded = TryLoadEmbeddedIcon();
            if (embedded != null) return embedded;

            try
            {
                using (var bmp = new Drawing.Bitmap(32, 32, PixelFormat.Format32bppArgb))
                {
                    using (var g = Drawing.Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.Clear(Drawing.Color.Transparent);
                        using (var brush = new Drawing.SolidBrush(Drawing.Color.FromArgb(47, 111, 237)))
                        {
                            g.FillEllipse(brush, 1, 1, 30, 30);
                        }
                        using (var pen = new Drawing.Pen(Drawing.Color.White, 3f))
                        {
                            g.DrawLine(pen, 10, 11, 22, 11);
                            g.DrawLine(pen, 10, 16, 22, 16);
                            g.DrawLine(pen, 10, 21, 17, 21);
                        }
                    }

                    IntPtr h = bmp.GetHicon();
                    try
                    {
                        using (var tmp = Drawing.Icon.FromHandle(h))
                        {
                            return (Drawing.Icon)tmp.Clone();
                        }
                    }
                    finally
                    {
                        DestroyIcon(h);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("生成托盘图标失败，改用系统图标: " + ex.Message);
                return (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
            }
        }

        /// <summary>
        /// 从程序集资源取 Assets/quicknote.ico（与 exe / 三个窗口同一份）。
        /// 成功把 <see cref="LastIconFromResource"/> 置 true；任何失败返回 null，由调用方回落现画。
        /// </summary>
        private static Drawing.Icon TryLoadEmbeddedIcon()
        {
            _lastIconFromResource = false;
            var uri = new Uri("pack://application:,,,/Assets/quicknote.ico", UriKind.Absolute);
            try
            {
                var info = System.Windows.Application.GetResourceStream(uri);
                if (info == null || info.Stream == null)
                {
                    Log.Warn("托盘图标：程序集里没有找到 Assets/quicknote.ico，回落到运行时绘制");
                    return null;
                }

                using (info.Stream)
                {
                    var buffer = new MemoryStream();
                    info.Stream.CopyTo(buffer);
                    buffer.Position = 0;
                    var icon = new Drawing.Icon(buffer);
                    _lastIconFromResource = true;
                    Log.Info("托盘图标：已使用程序集资源 Assets/quicknote.ico（" + icon.Width + "x" + icon.Height + "）");
                    return icon;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("托盘图标：加载内嵌 ico 失败（" + ex.Message + "），回落到运行时绘制");
                return null;
            }
        }

        private static bool _lastIconFromResource;

        /// <summary>最近一次 <see cref="CreateIcon"/> 是否真的用了内嵌 ico（selftest 断言用）。</summary>
        internal static bool LastIconFromResource
        {
            get { return _lastIconFromResource; }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                if (_icon != null)
                {
                    _icon.Visible = false;   // 先撤图标，否则会留下僵尸图标
                    _icon.Dispose();
                }
            }
            catch { }

            try { if (_menu != null) _menu.Dispose(); } catch { }

            Log.Info("托盘已释放");
        }
    }
}
