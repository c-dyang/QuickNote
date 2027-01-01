using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QuickNote.Cs.Native
{
    /// <summary>
    /// 2026-11-28（用户纠正「关了不回收」）：WPF 把 FlowDocument / 字形缓存放掉之后，
    /// working set 仍会停在峰值（任务管理器里就是「关了内存不掉」）。
    /// 关闭预览/面板后主动把工作集还给系统 —— 只动 working set（可随时换回），不碰提交内存。
    /// </summary>
    internal static class NativeMemory
    {
        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        /// <summary>把当前进程的工作集还给系统（尽力而为，失败只记日志）。</summary>
        public static void TrimWorkingSet()
        {
            try
            {
                using (Process p = Process.GetCurrentProcess())
                {
                    bool ok = EmptyWorkingSet(p.Handle);
                    long wsMb = p.WorkingSet64 / 1024 / 1024;
                    Log.Info("内存：关闭后回收工作集 ok=" + ok + " WsMB=" + wsMb);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("内存：TrimWorkingSet 失败 " + ex.Message);
            }
        }
    }
}
