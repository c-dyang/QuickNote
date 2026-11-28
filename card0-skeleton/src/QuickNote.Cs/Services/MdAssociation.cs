using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// .md 文件关联（D17-11 / register_md）。
    ///
    /// <para><b>为什么复用既有 ProgID <c>QuickNote.md</c>，而不是新建 <c>QuickNote.Cs.md</c>：</b>
    /// <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.md\UserChoice</c>
    /// 里锁的 ProgId 已经是 <c>QuickNote.md</c>，而这个值带系统算出来的 <c>Hash</c> ——
    /// 程序写不了（写错会被资源管理器判为篡改而回退/重问用户），删它又会让「选择打开方式」弹窗重来。
    /// 所以唯一「不碰 UserChoice 也能立刻生效」的路子 = **保持 ProgId 名不变**，
    /// 只把它下面 <c>shell\open\command</c> 与 <c>DefaultIcon</c> 改指到本 exe。
    /// py 版 <c>QuickNote.exe</c> 的关联就是这两个值。</para>
    ///
    /// <para><b>回滚靠备份，不靠反向硬编码：</b>写之前用 <c>reg.exe export</c> 把整个
    /// <c>QuickNote.md</c> 与 <c>.md</c> 两个键导出成 .reg（放
    /// <c>%LOCALAPPDATA%\QuickNote\backup\</c>），并把清单记在 <c>last-backup.txt</c>；
    /// <c>--unregister-md</c> 按清单 <c>reg.exe import</c> 导回，原样恢复（含 py 路径）。</para>
    ///
    /// <para>只写 HKCU（不需要管理员）；写完 <c>SHChangeNotify</c> 通知 shell 刷新图标。</para>
    /// </summary>
    internal static class MdAssociation
    {
        /// <summary>沿用 py 版已有的 ProgID —— UserChoice 就锁在它上面，改名等于自断生效路径。</summary>
        public const string ProgId = "QuickNote.md";

        /// <summary>扩展名（含点）。</summary>
        public const string Ext = ".md";

        private const string ExtKey = @"Software\Classes\.md";
        private const string ProgIdKey = @"Software\Classes\QuickNote.md";
        private const string CommandKey = @"Software\Classes\QuickNote.md\shell\open\command";
        private const string IconKey = @"Software\Classes\QuickNote.md\DefaultIcon";

        /// <summary>ProgID 的友好名（资源管理器「类型」列显示这个）。</summary>
        private const string FriendlyName = "Markdown 文档";

        private const int SHCNE_ASSOCCHANGED = 0x08000000;
        private const uint SHCNF_IDLIST = 0x0;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        [DllImport("shell32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        /// <summary>当前进程 exe 的绝对路径（软链/junction 下也取真实落地路径）。</summary>
        public static string CurrentExePath()
        {
            string p = null;
            try
            {
                var m = Process.GetCurrentProcess().MainModule;
                if (m != null) p = m.FileName;
            }
            catch (Exception ex)
            {
                Log.Warn("register_md：取 exe 路径失败：" + ex.Message);
            }

            if (string.IsNullOrEmpty(p))
            {
                p = System.Reflection.Assembly.GetEntryAssembly() != null
                    ? System.Reflection.Assembly.GetEntryAssembly().Location
                    : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "QuickNote.Cs.exe");
            }

            try { return Path.GetFullPath(p); }
            catch { return p; }
        }

        /// <summary>备份目录：<c>%LOCALAPPDATA%\QuickNote\backup</c>（与日志同级，不污染 exe 目录）。</summary>
        public static string BackupDir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QuickNote", "backup");
        }

        /// <summary>清单文件：一次注册导出的 .reg 列表（一行一个绝对路径）。</summary>
        private static string BackupIndexPath()
        {
            return Path.Combine(BackupDir(), "last-backup.txt");
        }

        // ---------------------------------------------------------------- 注册

        /// <summary>写入关联。返回 0 = 生效，1 = 写后校验不一致，2 = 写异常。</summary>
        public static int Register()
        {
            string exe = CurrentExePath();
            string command = "\"" + exe + "\" \"%1\"";
            string icon = "\"" + exe + "\",0";

            Console.WriteLine("== 注册前 ==");
            Console.WriteLine(Describe());

            string backup = Backup();
            Console.WriteLine("备份：" + backup);
            Log.Info("register_md：备份 → " + backup);

            int changed = 0;
            try
            {
                changed += WriteValue(ExtKey, null, ProgId);
                changed += WriteValue(ProgIdKey, null, FriendlyName);
                changed += WriteValue(IconKey, null, icon);
                changed += WriteValue(CommandKey, null, command);
            }
            catch (Exception ex)
            {
                Log.Error("register_md：写注册表失败：" + ex);
                Console.WriteLine("register_md FAIL（写异常：" + ex.Message + "）");
                return 2;
            }

            NotifyShell();

            Console.WriteLine("== 注册后 ==");
            Console.WriteLine(Describe());

            bool ok =
                string.Equals(ReadValue(CommandKey), command, StringComparison.Ordinal) &&
                string.Equals(ReadValue(IconKey), icon, StringComparison.Ordinal) &&
                string.Equals(ReadValue(ExtKey), ProgId, StringComparison.Ordinal);

            Log.Info("register_md：ProgId=" + ProgId + " command=" + command + " icon=" + icon
                     + " 改动值=" + changed + " 判定=" + (ok ? "PASS" : "FAIL"));
            Console.WriteLine(ok
                ? "register_md PASS（改动 " + changed + " 个值；回滚：--unregister-md）"
                : "register_md FAIL（写后校验不一致，见上面「注册后」）");
            return ok ? 0 : 1;
        }

        // ---------------------------------------------------------------- 回滚

        /// <summary>按最近一次备份导回。返回 0 = 已恢复，2 = 没有备份或导回失败。</summary>
        public static int Unregister()
        {
            string index = BackupIndexPath();
            if (!File.Exists(index))
            {
                Log.Error("register_md：找不到备份清单 " + index + "，拒绝回滚");
                Console.WriteLine("unregister_md FAIL：没有备份清单 " + index);
                Console.WriteLine("（本工具只按备份回滚，不会自己猜原值）");
                return 2;
            }

            var files = new List<string>();
            foreach (string line in File.ReadAllLines(index))
            {
                string f = (line ?? "").Trim();
                if (f.Length > 0) files.Add(f);
            }

            if (files.Count == 0)
            {
                Log.Error("register_md：备份清单为空 " + index);
                Console.WriteLine("unregister_md FAIL：备份清单为空");
                return 2;
            }

            Console.WriteLine("== 回滚前 ==");
            Console.WriteLine(Describe());

            bool allOk = true;
            foreach (string f in files)
            {
                if (!File.Exists(f))
                {
                    Log.Warn("register_md：备份文件已不在 " + f);
                    Console.WriteLine("跳过（文件缺失）：" + f);
                    allOk = false;
                    continue;
                }

                string outp;
                int rc = RunTool("reg.exe", "import \"" + f + "\"", out outp);
                Console.WriteLine("import " + (rc == 0 ? "OK  " : "FAIL") + " " + Path.GetFileName(f)
                                  + (rc == 0 ? "" : "：" + outp));
                if (rc != 0) allOk = false;
            }

            NotifyShell();

            Console.WriteLine("== 回滚后 ==");
            Console.WriteLine(Describe());

            Log.Info("register_md：回滚文件数=" + files.Count + " 全部成功=" + allOk);
            Console.WriteLine(allOk ? "unregister_md PASS" : "unregister_md FAIL（见上）");
            return allOk ? 0 : 2;
        }

        // ---------------------------------------------------------------- 备份

        /// <summary>导出 <c>QuickNote.md</c> 与 <c>.md</c> 两个键，并写清单。返回人读摘要。</summary>
        private static string Backup()
        {
            string dir = BackupDir();
            Directory.CreateDirectory(dir);

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var done = new List<string>();

            foreach (string key in new[] { ProgIdKey, ExtKey })
            {
                string safe = key.Replace("\\", "_");
                string file = Path.Combine(dir, "md-assoc-" + safe + "-" + stamp + ".reg");
                string outp;
                int rc = RunTool("reg.exe", "export \"HKCU\\" + key + "\" \"" + file + "\" /y", out outp);

                if (rc == 0 && File.Exists(file))
                {
                    done.Add(file);
                    Log.Info("register_md：已导出 HKCU\\" + key + " → " + file);
                }
                else
                {
                    Log.Warn("register_md：导出失败 HKCU\\" + key + " rc=" + rc + " " + outp);
                }
            }

            try
            {
                File.WriteAllText(BackupIndexPath(), string.Join("\r\n", done.ToArray()) + "\r\n", Utf8NoBom);
            }
            catch (Exception ex)
            {
                Log.Warn("register_md：写备份清单失败：" + ex.Message);
            }

            return done.Count == 0 ? "（无，导出失败）" : string.Join(" | ", done.ToArray());
        }

        // ---------------------------------------------------------------- 值读写

        private static int WriteValue(string subKey, string name, string value)
        {
            string old = ReadValue(subKey, name);
            if (string.Equals(old, value, StringComparison.Ordinal)) return 0;

            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(subKey))
            {
                if (k == null) throw new InvalidOperationException("无法创建键 HKCU\\" + subKey);
                k.SetValue(name, value, RegistryValueKind.String);
            }
            return 1;
        }

        private static string ReadValue(string subKey, string name = null)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(subKey, false))
                {
                    if (k == null) return null;
                    object v = k.GetValue(name, null);
                    return v == null ? null : Convert.ToString(v);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("register_md：读 HKCU\\" + subKey + " 失败：" + ex.Message);
                return null;
            }
        }

        /// <summary>四个生效值的当前快照（注册前/后/回滚前/后各打一次，便于肉眼比对）。</summary>
        public static string Describe()
        {
            var sb = new StringBuilder();
            sb.AppendLine("  HKCU\\" + ExtKey + "                      = " + Show(ReadValue(ExtKey)));
            sb.AppendLine("  HKCU\\" + ProgIdKey + "            = " + Show(ReadValue(ProgIdKey)));
            sb.AppendLine("  HKCU\\" + IconKey + "  = " + Show(ReadValue(IconKey)));
            sb.AppendLine("  HKCU\\" + CommandKey + " = " + Show(ReadValue(CommandKey)));
            sb.AppendLine("  UserChoice（只读不动）                    = " + Show(ReadValue(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.md\UserChoice", "ProgId")));
            return sb.ToString().TrimEnd();
        }

        private static string Show(string v)
        {
            return string.IsNullOrEmpty(v) ? "（空）" : v;
        }

        private static void NotifyShell()
        {
            try
            {
                SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
                Log.Info("register_md：已通知 shell 刷新（SHCNE_ASSOCCHANGED）");
            }
            catch (Exception ex)
            {
                Log.Warn("register_md：SHChangeNotify 失败（图标可能要到下次登录才刷新）：" + ex.Message);
            }
        }

        /// <summary>静默跑外部命令（reg.exe），返回退出码并收下输出。失败不抛。</summary>
        private static int RunTool(string exe, string args, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using (Process p = Process.Start(psi))
                {
                    if (p == null)
                    {
                        output = "Process.Start 返回 null";
                        return -1;
                    }

                    // 先读干净再 WaitForExit，避免管道写满互相卡死
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(15000))
                    {
                        try { p.Kill(); } catch { }
                        output = "超时 15s";
                        return -1;
                    }

                    output = (o + " " + e).Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return -1;
            }
        }
    }
}
