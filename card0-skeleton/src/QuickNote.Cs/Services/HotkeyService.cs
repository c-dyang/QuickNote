using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using QuickNote.Cs.Native;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 全局热键服务。
    ///
    /// 注册/失败兜底抄自 runever\cs\TrayApp.cs:117-133：
    ///   · MOD_NOREPEAT：按住不放不重复触发
    ///   · 失败必须 GetLastWin32Error 写日志 + 冒泡（托盘气泡），不能静默
    ///   · WM_HOTKEY 在隐藏消息窗的窗口过程里按 id 分发（runever\cs\TrayApp.cs:912）
    ///
    /// Suspend/Resume 的语义：Suspend = 全部 UnregisterHotKey 但**记住规格**；
    /// Resume = 按记下的规格重新注册（例如临时让用户去别的程序里按同一组合键）。
    /// </summary>
    public sealed class HotkeyService : IHotkeyService
    {
        private const int WM_HOTKEY = 0x0312;
        private const int FirstId = 0x5100;      // 私有 id 区，避开别的组件

        private sealed class Entry
        {
            public int Id;
            public string Spec;
            public uint Modifiers;
            public uint Vk;
            public Action Callback;
        }

        private readonly HiddenMessageWindow _host;
        private readonly Dictionary<string, Entry> _byName =
            new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, Entry> _byId = new Dictionary<int, Entry>();

        private int _nextId = FirstId;
        private bool _suspended;
        private bool _disposed;

        /// <summary>注册失败时冒泡给壳（托盘气泡）：(spec, 说明)。</summary>
        public event Action<string, string> RegisterFailed;

        public HotkeyService()
        {
            _host = new HiddenMessageWindow("QuickNoteHotkeyHost");
            _host.Message = OnWindowMessage;
            Log.Info("热键消息窗 hwnd=0x" + _host.Handle.ToInt64().ToString("X"));
        }

        /// <summary>当前真正生效（已 RegisterHotKey）的热键条数。</summary>
        public int RegisteredCount
        {
            get { return _byId.Count; }
        }

        /// <summary>已登记规格的条数（含暂停期间的）。</summary>
        public int SpecCount
        {
            get { return _byName.Count; }
        }

        /// <summary>
        /// 是否处于暂停状态（卡L D17-09：设置窗 Show 时 Suspend、Closed 时 Resume）。
        /// 暂停期间 <see cref="RegisteredCount"/> 为 0，但规格仍保留在 <see cref="SpecCount"/> 里。
        /// </summary>
        public bool IsSuspended
        {
            get { return _suspended; }
        }

        public bool Register(string name, string spec, Action callback)
        {
            if (_disposed) return false;

            if (string.IsNullOrWhiteSpace(name))
            {
                Log.Error("热键名字为空，拒绝注册（spec=" + spec + "）");
                return false;
            }

            HotkeySpec parsed;
            string error;
            if (!HotkeySpec.TryParse(spec, out parsed, out error))
            {
                Log.Error("热键解析失败 name=" + name + " spec=" + spec + " — " + error);
                RaiseFailed(spec, "规格无法解析：" + error);
                return false;
            }

            // 同名先撤：允许改键后重注册
            Unregister(name);

            var entry = new Entry
            {
                Id = _nextId++,
                Spec = spec,
                Modifiers = parsed.Modifiers,
                Vk = parsed.Vk,
                Callback = callback
            };
            _byName[name] = entry;

            if (_suspended)
            {
                Log.Info("热键已登记（暂停中，待 Resume）name=" + name + " " + parsed.Text);
                return true;
            }

            if (!TryRegister(entry, name))
            {
                return false;   // 规格留在 _byName 里，Resume 时可重试
            }

            Log.Info("热键注册 OK name=" + name + " " + parsed.Text);
            return true;
        }

        public void Unregister(string name)
        {
            Entry entry;
            if (name != null && _byName.TryGetValue(name, out entry))
            {
                _byName.Remove(name);
                if (_byId.ContainsKey(entry.Id))
                {
                    UnregisterHotKey(_host.Handle, entry.Id);
                    _byId.Remove(entry.Id);
                    Log.Info("热键已注销 name=" + name + " spec=" + entry.Spec);
                }
            }
        }

        public void Suspend()
        {
            if (_disposed) return;

            int count = 0;
            foreach (var kv in _byId)
            {
                if (UnregisterHotKey(_host.Handle, kv.Key)) count++;
            }
            _byId.Clear();
            _suspended = true;
            Log.Info("热键已暂停（注销 " + count + " 个，规格保留 " + _byName.Count + " 个）");
        }

        public void Resume()
        {
            if (_disposed) return;

            _suspended = false;
            int ok = 0, failed = 0;
            foreach (var kv in _byName)
            {
                if (TryRegister(kv.Value, kv.Key)) ok++;
                else failed++;
            }
            Log.Info("热键已恢复：成功 " + ok + " 个，失败 " + failed + " 个");
        }

        private bool TryRegister(Entry entry, string name)
        {
            bool ok = RegisterHotKey(_host.Handle, entry.Id,
                entry.Modifiers | HotkeySpec.MOD_NOREPEAT, entry.Vk);

            if (ok)
            {
                _byId[entry.Id] = entry;
                return true;
            }

            int err = Marshal.GetLastWin32Error();
            Log.Error("RegisterHotKey 失败 name=" + name + " spec=" + entry.Spec
                      + " err=" + err + "（热键可能被别的程序占用）");
            RaiseFailed(entry.Spec, "可能被其它程序占用（Win32 错误码 " + err + "）");
            return false;
        }

        private void RaiseFailed(string spec, string reason)
        {
            var handler = RegisterFailed;
            if (handler == null) return;
            try { handler(spec, reason); }
            catch { }
        }

        /// <summary>WM_HOTKEY 分发（runever\cs\TrayApp.cs:912 的等价物）。</summary>
        private void OnWindowMessage(int msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg != WM_HOTKEY) return;

            int id = wParam.ToInt32();
            Entry entry;
            if (!_byId.TryGetValue(id, out entry)) return;

            Log.Info("热键触发 id=0x" + id.ToString("X") + " spec=" + entry.Spec);
            try
            {
                if (entry.Callback != null) entry.Callback();
            }
            catch (Exception ex)
            {
                Log.Error("热键回调异常 spec=" + entry.Spec + " : " + ex.Message);
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                foreach (var kv in _byId) UnregisterHotKey(_host.Handle, kv.Key);
                _byId.Clear();
                _byName.Clear();
            }
            catch { }

            try { _host.Dispose(); } catch { }

            Log.Info("热键服务已释放");
        }
    }
}
