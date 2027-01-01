using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 2026-11-28：给 previewer（外部 Go 进程）当宿主用的子窗口。
    /// 为什么需要它：preview.exe --embed-hwnd 要的是**父窗口句柄**，而 WPF 里我们只有
    /// 控件树、没有现成的 HWND。HwndHost 是 WPF 官方让"外部 HWND 参与布局"的机制 ——
    /// 我们在预览列里造一个 STATIC 子窗口，把它交给 preview.exe 当父窗口，
    /// 之后缩放由 Windows 负责（这也正是换掉内嵌 WebView2 的目的：绕开 airspace）。
    /// </summary>
    internal sealed class PreviewChildHost : HwndHost
    {
        private IntPtr _hwnd;
        private int _lastW = -1, _lastH = -1, _lastCount = -1;   // 诊断日志去重用

        public IntPtr ChildHwnd
        {
            get { return _hwnd; }
        }

        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            // WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN：标准子窗口，不抢焦点、裁剪子内容
            const int WS_CHILD = 0x40000000;
            const int WS_VISIBLE = 0x10000000;
            const int WS_CLIPCHILDREN = 0x02000000;

            _hwnd = CreateWindowEx(
                0, "static", string.Empty,
                WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN,
                0, 0, 1, 1, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

            if (_hwnd == IntPtr.Zero)
            {
                throw new InvalidOperationException("PreviewChildHost：CreateWindowEx 失败，err=" + Marshal.GetLastWin32Error());
            }

            // 2026-11-28（联网核实后补）：**最大化时 WPF 的布局回调可能不触发**，而 Win32 子窗口
            // 尺寸又不会自动跟父窗口（MSDN Window Features），所以直接在自己的 HWND 上加消息钩子，
            // 收到 WM_SIZE / WM_WINDOWPOSCHANGED 就同步子窗口 —— 这是 tauri/wry 修「maximize 后
            // webview 不跟父窗口」同一类问题的落点（wry #1501：不要在最大化时跳过 resize）。
            var source = System.Windows.Interop.HwndSource.FromHwnd(_hwnd);
            if (source != null) source.AddHook(WndProc);

            return new HandleRef(this, _hwnd);
        }

        /// <summary>
        /// 2026-11-28（联网核实后补）：Win32 的「子窗口」**不会**随父窗口缩放 —— 文档原话是
        /// 「Moved → 随父客户区移动，子窗口自己负责重画」，尺寸不跟。所以父方必须自己
        /// SetWindowPos 把嵌入的 preview.exe 窗口撑到本控件大小。
        /// 做法：布局变化时枚举本窗口的所有子窗口（preview.exe 自己也是我们的子窗口）逐个铺满。
        /// </summary>
        protected override void OnWindowPositionChanged(System.Windows.Rect rcBoundingBox)
        {
            base.OnWindowPositionChanged(rcBoundingBox);
            FillChildren();
        }

        /// <summary>把子窗口铺满本窗口客户区（EnumChildWindows 拿到 preview.exe 的 HWND）。</summary>
        private const int WM_SIZE = 0x0005;
        private const int WM_WINDOWPOSCHANGED = 0x0047;

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_SIZE || msg == WM_WINDOWPOSCHANGED)
            {
                // 立即铺一次；再排一次延后铺（最大化那一刻布局尺寸要到下一拍才定下来）
                FillChildren();
                Dispatcher.BeginInvoke(new Action(FillChildren),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            }
            return IntPtr.Zero;
        }

        public void FillChildren()
        {
            try
            {
                if (_hwnd == IntPtr.Zero) return;
                RECT rc;
                if (!GetClientRect(_hwnd, out rc)) return;
                int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
                if (w <= 0 || h <= 0) return;
                int count = 0;
                EnumChildWindows(_hwnd, delegate(IntPtr child, IntPtr lParam)
                {
                    SetWindowPos(child, IntPtr.Zero, 0, 0, w, h,
                        SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                    count++;
                    return true;
                }, IntPtr.Zero);

                // 2026-11-28：诊断日志（只在尺寸变化时打，避免刷屏）——
                // 用来区分「子窗口没铺满」（child != host）与「铺满了但内容没跟」（child == host）。
                if (w != _lastW || h != _lastH || count != _lastCount)
                {
                    _lastW = w; _lastH = h; _lastCount = count;
                    // 同时打**第一个子窗口的实际矩形** —— 只打数量看不出「子窗口有没有铺满」
                    string childInfo = "<none>";
                    EnumChildWindows(_hwnd, delegate(IntPtr child, IntPtr lParam)
                    {
                        RECT cr;
                        if (GetWindowRect(child, out cr))
                            childInfo = (cr.Right - cr.Left) + "x" + (cr.Bottom - cr.Top);
                        return false;   // 只要第一个
                    }, IntPtr.Zero);
                    Log.Info("预览壳尺寸：host=" + w + "x" + h + " childCount=" + count + " child0=" + childInfo);
                }
            }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private const int SWP_NOZORDER = 0x0004;
        private const int SWP_NOACTIVATE = 0x0010;
        private const int SWP_FRAMECHANGED = 0x0020;

        private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, int flags);

        protected override void DestroyWindowCore(HandleRef hwnd)
        {
            try
            {
                if (hwnd.Handle != IntPtr.Zero) DestroyWindow(hwnd.Handle);
            }
            catch { }
            _hwnd = IntPtr.Zero;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(
            int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
            int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hWnd);
    }
}
