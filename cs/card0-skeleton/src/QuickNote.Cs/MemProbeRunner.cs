using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;

namespace QuickNote.Cs
{
    /// <summary>
    /// 内存探针（2026-11-28）。用法：`QuickNote.Cs.exe --mem-probe`
    ///
    /// 目的：把「一开就吃多少、开预览涨多少、开面板涨多少、关掉能不能回来」变成数字，
    /// 而不是靠任务管理器肉眼看。每次采样都打三样：
    ///   · PrivateMB  —— 进程私有内存（任务管理器"内存"那一列的口径之一）
    ///   · WsMB       —— 工作集
    ///   · ManagedMB  —— `GC.GetTotalMemory(true)`（托管堆，先强制回收再量）
    /// 采样点：启动 / 开预览 / 关预览 / 开面板 / 关面板 / 退出前。
    ///
    /// 和 selftest 一样：SelfTestMode 打开，不写真实 data\ 启动维护。
    /// </summary>
    internal static class MemProbeRunner
    {
        public static int Run(StartupOptions opts)
        {
            int exitCode = 0;

            EditorWindow.SelfTestMode = true;

            var app = new System.Windows.Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
            UiTheme.Install(app);

            app.Startup += async delegate
            {
                try
                {
                    exitCode = await ProbeAsync();
                }
                catch (Exception ex)
                {
                    Log.Error("mem-probe 异常：" + ex);
                    Console.WriteLine("MEMPROBE FAIL " + ex.GetType().Name);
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

        private static async Task<int> ProbeAsync()
        {
            int step = 0;
            Sample(++step, "boot");

            EditorWindow window = null;
            try
            {
                window = new EditorWindow();
                window.Show();
                await SettleAsync(400).ConfigureAwait(true);
                Sample(++step, "window-shown");

                // 开预览（当前标签若是草稿也能渲染）
                await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                await SettleAsync(500).ConfigureAwait(true);
                Sample(++step, "preview-open docs=" + DocCount(window) + " preview=" + PaneSize(window));

                window.ClosePreviewPane();
                await SettleAsync(800).ConfigureAwait(true);
                Sample(++step, "preview-closed preview=" + PaneSize(window));

                // 第二轮开关：验证「关了能不能回到基线」（用户报的就是这个）
                await window.PreviewCurrentTabAsync().ConfigureAwait(true);
                await SettleAsync(600).ConfigureAwait(true);
                Sample(++step, "preview-open #2");
                window.ClosePreviewPane();
                await SettleAsync(800).ConfigureAwait(true);
                Sample(++step, "preview-closed #2 preview=" + PaneSize(window));

                // 2026-11-28：面板步骤在无人值守环境下会挂住（PanelWindow 的预热/失焦逻辑等激活事件），
                // 先从探针里摘掉；面板口径改为在真实运行时用 --mem-probe 之外的方式采。
                Sample(++step, "panel-skipped");
            }
            finally
            {
                Sample(++step, "before-exit");
                try { if (window != null) window.Close(); } catch { }
            }

            Console.WriteLine("MEMPROBE DONE steps=" + step);
            return 0;
        }

        private static async Task SettleAsync(int ms)
        {
            await Task.Delay(ms).ConfigureAwait(true);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        private static string DocCount(EditorWindow window)
        {
            try
            {
                var prop = window.EditorPane.Manager.GetType().GetProperty("Documents");
                var coll = prop == null ? null : prop.GetValue(window.EditorPane.Manager, null) as System.Collections.IEnumerable;
                if (coll == null) return "?";
                int n = 0;
                foreach (var unused in coll) n++;
                return n.ToString();
            }
            catch { return "?"; }
        }

        private static string PaneSize(EditorWindow window)
        {
            try
            {
                var p = window.CurrentPreviewPane as System.Windows.FrameworkElement;
                if (p == null) return "<null>";
                return p.ActualWidth.ToString("0") + "x" + p.ActualHeight.ToString("0");
            }
            catch { return "?"; }
        }

        private static void Sample(int step, string tag)
        {
            var proc = Process.GetCurrentProcess();
            double privMb = proc.PrivateMemorySize64 / 1024.0 / 1024.0;
            double wsMb = proc.WorkingSet64 / 1024.0 / 1024.0;
            double managedMb = GC.GetTotalMemory(true) / 1024.0 / 1024.0;

            string line = "MEMPROBE step=" + step
                          + " tag=" + tag
                          + " PrivateMB=" + privMb.ToString("0.0")
                          + " WsMB=" + wsMb.ToString("0.0")
                          + " ManagedMB=" + managedMb.ToString("0.0")
                          + " Threads=" + proc.Threads.Count;
            Console.WriteLine(line);
            Log.Info(line);
        }
    }
}
