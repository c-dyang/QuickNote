using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace QuickNote.Cs
{
    /// <summary>命令行参数。块0 只需要两个：--selftest 与 --panel &lt;path&gt;（+ 诊断用的 --dpi-diag）。</summary>
    internal sealed class StartupOptions
    {
        public bool SelfTest { get; private set; }

        /// <summary>
        /// --mem-probe：内存探针（2026-11-28 加）。不显示交互，按固定序列
        /// 「启动 → 开预览 → 关预览 → 开面板 → 关面板」各打一次内存快照后退出。
        /// </summary>
        public bool MemProbe { get; private set; }
        public string PanelPath { get; private set; }
        public bool DpiDiag { get; private set; }
        /// <summary>--selftest 的附加段：编辑器主窗口骨架的 UI 自检（块1）。</summary>
        public bool Ui { get; private set; }
        /// <summary>
        /// --no-acrylic（或环境变量 QN_NO_ACRYLIC=1）：跳过硬套 Acrylic。
        /// 2026-11-27 加：Win10 19044 上 ACCENT_ENABLE_ACRYLICBLURBEHIND 会让 WPF 客户区整块不绘制
        /// （窗口在、控件树在、就是不上屏，实测详见 ~/.dsh/docs/2026-11-27-quicknote-cs-blank-window.md）。
        /// 默认行为不变（仍然套 Acrylic），本开关只作真机兜底与排障用。
        /// </summary>
        public bool NoAcrylic { get; private set; }

        /// <summary>
        /// --software-render（或环境变量 QN_SOFTWARE_RENDER=1）：强制 WPF 软件呈现。
        /// 2026-11-27 加：本机 Intel 显卡驱动 32.0.101.7088 下 WPF 客户区整块不上屏
        /// （窗口框架正常、控件树正常、就是画不出内容，连 20 行的空白 WPF 探针也一样），
        /// 换软件呈现即可正常绘制 —— 详见 ~/.dsh/docs/2026-11-27-quicknote-cs-blank-window.md。
        /// </summary>
        public bool SoftwareRender { get; private set; }

        /// <summary>
        /// --autostart：由开机自启的启动文件夹快捷方式带进来。
        /// 带它启动 ⇒ **只出托盘，不显示主窗口**（开机不抢焦点），见 <see cref="AppShell.Start"/>。
        /// </summary>
        public bool Autostart { get; private set; }

        /// <summary>
        /// --register-md：把 .md 关联指到本 exe 后立刻退出（不建窗口、不碰单实例）。
        /// 只改 <c>HKCU\Software\Classes\QuickNote.md</c> 的 command / icon，
        /// 复用 UserChoice 已锁定的 ProgID，详见 <see cref="Services.MdAssociation"/>。
        /// </summary>
        public bool RegisterMd { get; private set; }

        /// <summary>--unregister-md：按最近一次备份把关联原样导回。</summary>
        public bool UnregisterMd { get; private set; }

        /// <summary>
        /// --version / -v（卡R0）：只在 stdout 打一行 <c>QuickNote.Cs 3.0.0 (net48)</c> 后退出。
        /// 与 --register-md 同级 —— 不建 WPF、不抢单实例、不改呈现，安装器/脚本可以直接调。
        /// </summary>
        public bool VersionFlag { get; private set; }

        /// <summary>
        /// --check-update（卡R0）：查 GitHub 最新 release 后退出。
        /// 退出码 0=有新版 / 1=已是最新 / 2=查询失败，供安装器与批处理判断。
        /// </summary>
        public bool CheckUpdate { get; private set; }

        /// <summary>
        /// 软件呈现是哪条通道打开的英雄：<c>"cli"</c> / <c>"env"</c> / null（未开）。
        /// 日志要写清来源（cli|env|config），所以 Parse 必须记住"是谁触发的"，
        /// 而不只是"要不要软件呈现"——config 那一路由 <see cref="Program"/> 自己补。
        /// </summary>
        public string SoftwareRenderSource { get; private set; }

        /// <summary>
        /// 命令行里的文件/目录参数（卡I：双击 .md 时 shell 带进来的路径）。
        /// 已按**当前工作目录**转成绝对路径；不存在的条目已剔除并记日志。
        /// 目录只收不展开 —— 递归展开不在本卡范围。
        /// </summary>
        public string[] Paths { get; private set; }

        public StartupOptions()
        {
            Paths = new string[0];
        }

        public static StartupOptions Parse(string[] args)
        {
            return Parse(args, null);
        }

        /// <summary>
        /// 带基准目录的重载（selftest 用临时目录验「相对 → 绝对」；
        /// <paramref name="workingDirectory"/> 为空时按进程当前工作目录）。
        /// </summary>
        public static StartupOptions Parse(string[] args, string workingDirectory)
        {
            var opts = new StartupOptions();
            if (args == null) return opts;

            var paths = new List<string>();
            string baseDir = string.IsNullOrWhiteSpace(workingDirectory)
                ? Environment.CurrentDirectory
                : workingDirectory;

            string envNoAcrylic = Environment.GetEnvironmentVariable("QN_NO_ACRYLIC");
            if (!string.IsNullOrEmpty(envNoAcrylic) && envNoAcrylic != "0")
            {
                opts.NoAcrylic = true;
            }

            string envSoft = Environment.GetEnvironmentVariable("QN_SOFTWARE_RENDER");
            if (!string.IsNullOrEmpty(envSoft) && envSoft != "0")
            {
                opts.SoftwareRender = true;
                opts.SoftwareRenderSource = "env";
            }

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                string lower = a.ToLowerInvariant();

                if (lower == "--selftest") { opts.SelfTest = true; continue; }
            if (lower == "--mem-probe") { opts.MemProbe = true; continue; }
                if (lower == "--dpi-diag") { opts.DpiDiag = true; continue; }
                if (lower == "--ui") { opts.Ui = true; continue; }
                if (lower == "--autostart") { opts.Autostart = true; continue; }
                if (lower == "--register-md") { opts.RegisterMd = true; continue; }
                if (lower == "--unregister-md") { opts.UnregisterMd = true; continue; }
                // 卡R0：--version 与 -v 等价（都大小写不敏感）。-v 不走下面的路径分支，先吃掉。
                if (lower == "--version" || lower == "-v") { opts.VersionFlag = true; continue; }
                if (lower == "--check-update") { opts.CheckUpdate = true; continue; }
                if (lower == "--no-acrylic") { opts.NoAcrylic = true; continue; }
                if (lower == "--software-render")
                {
                    opts.SoftwareRender = true;
                    // 显式命令行优先于环境变量：两个都给时按 cli 记来源
                    opts.SoftwareRenderSource = "cli";
                    continue;
                }

                if (lower == "--panel")
                {
                    if (i + 1 < args.Length) { opts.PanelPath = args[++i]; }
                    continue;
                }

                if (lower.StartsWith("--panel="))
                {
                    opts.PanelPath = a.Substring("--panel=".Length);
                    continue;
                }

                // 卡I：非 "--" 开头的一律当文件/目录路径（支持多个）。"--panel <path>" 的
                // 值已在上面 ++i 消化掉，不会走到这里。
                if (!a.StartsWith("--", StringComparison.Ordinal))
                {
                    string full = ResolveExistingPath(a, baseDir);
                    if (full != null) paths.Add(full);
                }
            }

            opts.Paths = paths.ToArray();
            return opts;
        }

        /// <summary>相对路径按基准目录解析成绝对路径；不存在（或解析失败）返回 null 并记日志。</summary>
        private static string ResolveExistingPath(string raw, string baseDir)
        {
            string full;
            try
            {
                full = Path.IsPathRooted(raw)
                    ? Path.GetFullPath(raw)
                    : Path.GetFullPath(Path.Combine(baseDir, raw));
            }
            catch (Exception ex)
            {
                Log.Warn("启动参数：无法解析路径 " + raw + "：" + ex.Message);
                return null;
            }

            if (!File.Exists(full) && !Directory.Exists(full))
            {
                Log.Warn("启动参数：路径不存在，已忽略 " + full);
                return null;
            }
            return full;
        }

        // ------------------------------------------------------------ 轻量读配置（启动早期用）
        //
        // ★ 禁止在 Program.Main 里 QuickNoteConfig.Load()：它会建 Local/Remote store，
        //   WebDAV 配置不通时可能触网、拖慢启动，异常面也大。这里只读一个键：
        //   文件缺失 / JSON 坏 / 字段缺失 一律按默认（false / null），异常只 Log.Warn。

        /// <summary>只读 <c>software_render</c>（bool）。任何异常 / 缺字段都返回 false。</summary>
        public static bool PeekSoftwareRender()
        {
            return PeekSoftwareRender(QuickNoteConfig.DefaultConfigPath());
        }

        /// <summary>只读指定配置文件的 <c>software_render</c>（selftest 用临时文件）。</summary>
        public static bool PeekSoftwareRender(string configPath)
        {
            string json = ReadConfigText(configPath);
            if (json == null) return false;

            Match m = Regex.Match(json, "\"software_render\"\\s*:\\s*(true|false)",
                RegexOptions.IgnoreCase);
            return m.Success
                   && string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 只读 <c>theme</c>，只认 light / dark / system（小写返回）；缺字段 / 非法值返回 null。
        /// </summary>
        public static string PeekTheme()
        {
            return PeekTheme(QuickNoteConfig.DefaultConfigPath());
        }

        /// <summary>
        /// 卡K1 §3：只读 <c>auto_software_render</c>（默认 true）。
        /// Tier==0 且用户没显式指定呈现模式时，Program 会据此自动切软件呈现；
        /// 写 <c>"auto_software_render": false</c> 可关闭这条自动降级。
        /// </summary>
        public static bool PeekAutoSoftwareRender()
        {
            return PeekAutoSoftwareRender(QuickNoteConfig.DefaultConfigPath());
        }

        /// <summary>只读指定配置文件的 <c>auto_software_render</c>；缺字段 / 异常 → true。</summary>
        public static bool PeekAutoSoftwareRender(string configPath)
        {
            string json = ReadConfigText(configPath);
            if (json == null) return true;

            Match m = Regex.Match(json, "\"auto_software_render\"\\s*:\\s*(true|false)",
                RegexOptions.IgnoreCase);
            if (!m.Success) return true;
            return !string.Equals(m.Groups[1].Value, "false", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>只读指定配置文件的 <c>theme</c>（selftest 用临时文件）。</summary>
        public static string PeekTheme(string configPath)
        {
            string json = ReadConfigText(configPath);
            if (json == null) return null;

            Match m = Regex.Match(json, "\"theme\"\\s*:\\s*\"(light|dark|system)\"",
                RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
        }

        private static string ReadConfigText(string configPath)
        {
            try
            {
                string path = string.IsNullOrWhiteSpace(configPath)
                    ? QuickNoteConfig.DefaultConfigPath()
                    : configPath;
                if (!File.Exists(path)) return null;
                return File.ReadAllText(path);
            }
            catch (Exception ex)
            {
                Log.Warn("启动：轻量读配置失败（按默认处理）：" + ex.Message);
                return null;
            }
        }
    }

    /// <summary>
    /// 定位 card3-panel\panel.html：优先 --panel，其次从 exe 目录向上最多 8 层找
    /// card3-panel\panel.html（兼容 bin\Release、bin\Release\net48 两种输出布局）。
    /// </summary>
    internal static class PanelLocator
    {
        public static string Resolve(string explicitPath)
        {
            if (!string.IsNullOrWhiteSpace(explicitPath))
            {
                string full = explicitPath;
                try { full = System.IO.Path.GetFullPath(explicitPath); } catch { }
                if (System.IO.File.Exists(full)) return full;
                Log.Error("--panel 指定文件不存在: " + explicitPath);
                return null;
            }

            string dir = AppDomain.CurrentDomain.BaseDirectory;
            var tried = new List<string>();

            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                string a = System.IO.Path.Combine(dir, "card3-panel", "panel.html");
                string b = System.IO.Path.Combine(dir, "panel.html");
                tried.Add(a);
                tried.Add(b);

                if (System.IO.File.Exists(a)) return a;
                if (System.IO.File.Exists(b)) return b;

                var parent = System.IO.Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }

            Log.Error("找不到 panel.html，已尝试：" + string.Join(" | ", tried));
            return null;
        }
    }
}
