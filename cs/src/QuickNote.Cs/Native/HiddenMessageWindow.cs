using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace QuickNote.Cs.Native
{
    /// <summary>
    /// 隐藏消息窗（WPF 版）—— 抄自 runever\cs\Native\HiddenOwnerWindow.cs 的建窗手法：
    /// 1×1、屏外（-32000）、不进任务栏、不抢焦点（WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE），
    /// 用 HwndSource.AddHook 挂窗口过程（宿主是 WPF，所以走 AddHook 而不是纯 Win32 WNDCLASS）。
    ///
    /// ★ 纪律（runever 实测）：owner/消息窗必须【保持可见】（只是移到屏外），绝不能 Hide()。
    ///   不可见的窗口收不到 SetForegroundWindow 效果、收不到 WM_KILLFOCUS，热键消息也可能丢。
    ///
    /// ★ 委托生命周期：钩子委托存在实例字段 _hook 里，实例又存在静态 Live 表里，
    ///   双保险防止「委托被 GC 后回调进野地址」—— 这是 runever MessageWindow 那条坑的 WPF 版复刻。
    /// </summary>
    internal sealed class HiddenMessageWindow : IDisposable
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        /// <summary>活实例表：静态持有，防止窗口/委托被回收。</summary>
        private static readonly List<HiddenMessageWindow> Live = new List<HiddenMessageWindow>();

        private readonly Window _window;
        private readonly HwndSourceHook _hook;   // 字段持有，别改成局部变量
        private HwndSource _source;
        private bool _disposed;

        /// <summary>窗口消息回调（msg, wParam, lParam）。在 UI 线程上调用。</summary>
        public Action<int, IntPtr, IntPtr> Message;

        public IntPtr Handle { get; private set; }

        public HiddenMessageWindow(string title)
        {
            _window = new Window
            {
                Width = 1,
                Height = 1,
                Left = -32000,
                Top = -32000,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = false,
                Title = string.IsNullOrEmpty(title) ? "QuickNoteHiddenMsg" : title
            };

            _window.Show();   // 必须真正建窗，且【绝不 Hide】

            var helper = new WindowInteropHelper(_window);
            Handle = helper.Handle;

            if (Handle != IntPtr.Zero)
            {
                int ex = GetWindowLong(Handle, GWL_EXSTYLE);
                SetWindowLong(Handle, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);

                _hook = WndProcHook;
                try
                {
                    _source = HwndSource.FromHwnd(Handle);
                    if (_source != null) _source.AddHook(_hook);
                }
                catch
                {
                    _source = null;
                }
            }

            lock (Live) { Live.Add(this); }
        }

        private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            var handler = Message;
            if (handler != null)
            {
                try { handler(msg, wParam, lParam); }
                catch { /* 回调异常不能打穿消息泵 */ }
            }
            return IntPtr.Zero;   // 不吞消息，其余原样放行
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            lock (Live) { Live.Remove(this); }

            try
            {
                if (_source != null) { _source.RemoveHook(_hook); _source = null; }
            }
            catch { }

            try
            {
                if (_window != null) _window.Close();
            }
            catch { }

            Handle = IntPtr.Zero;
        }
    }
}
