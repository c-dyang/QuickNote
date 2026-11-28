using System;
using WpfApplication = System.Windows.Application;

namespace QuickNote.Cs
{
    /// <summary>
    /// WPF-UI（Fluent）主题装载。
    ///
    /// 本项目没有 App.xaml（<see cref="Program"/> 用代码 new Application），所以资源字典
    /// 只能在运行时合并进来。两个入口都要调：正常启动（Program）与自检（SelfTestRunner）——
    /// 少一处，那条路径上的控件就会退回 WPF 默认外观，selftest 也就验不到真实观感。
    ///
    /// 只装 Fluent 的资源字典，不改窗口基类：<c>FluentWindow</c> 需要自绘标题栏与
    /// <c>ExtendsContentIntoTitleBar</c>，改动面大，先让样式生效、观感先到位，
    /// 窗口基类保持 <see cref="System.Windows.Window"/>，避免动到已验收的布局。
    ///
    /// 主题来源优先级（HANDOFF C §2B）：
    ///   <c>QM_THEME</c> 环境变量（保留，排障通道）&gt; 配置 <c>theme</c> &gt; light。
    /// 配置那一路同样走 <see cref="StartupOptions.PeekTheme"/> 的轻量读键（不 Load 整个配置）。
    ///
    /// 装载失败不抛：主题是观感问题，不该让主流程起不来（与"失败静默"一致）。
    /// </summary>
    internal static class UiTheme
    {
        private static bool _installed;

        /// <summary>当前是否深色（Acrylic 的 legacy 底色要按它选明暗）。</summary>
        private static bool _dark;

        /// <summary>已装载的主题字典（运行中切主题时改它的 Theme，已装载控件立刻变色）。</summary>
        private static Wpf.Ui.Markup.ThemesDictionary _themes;

        /// <summary>当前生效的是深色吗（<see cref="Install"/> 之后才准）。</summary>
        public static bool IsDark { get { return _dark; } }

        public static void Install(WpfApplication app)
        {
            if (app == null || _installed) return;
            try
            {
                var dicts = app.Resources.MergedDictionaries;

                string source;
                bool dark = ResolveDark(out source);

                // 顺序有意义：Themes 提供颜色/画刷，Controls 里的控件模板引用它们
                var themes = new Wpf.Ui.Markup.ThemesDictionary
                {
                    Theme = dark
                        ? Wpf.Ui.Appearance.ApplicationTheme.Dark
                        : Wpf.Ui.Appearance.ApplicationTheme.Light
                };
                dicts.Add(themes);
                dicts.Add(new Wpf.Ui.Markup.ControlsDictionary());

                _themes = themes;
                _dark = dark;
                _installed = true;
                Log.Info("WPF-UI 主题已装载（Fluent " + (dark ? "Dark" : "Light") + "，来源=" + source + "）");
            }
            catch (Exception ex)
            {
                Log.Error("WPF-UI 主题装载失败（退回默认外观）: " + ex.Message);
            }
        }

        /// <summary>
        /// 解析启动时的主题：QM_THEME 环境变量 &gt; config.theme &gt; light。
        /// <paramref name="source"/> 只用于日志（env / config / default）。
        /// </summary>
        private static bool ResolveDark(out string source)
        {
            string env = Environment.GetEnvironmentVariable("QM_THEME");
            if (!string.IsNullOrWhiteSpace(env))
            {
                source = "env";
                return string.Equals(env.Trim(), "dark", StringComparison.OrdinalIgnoreCase);
            }

            string cfg = StartupOptions.PeekTheme();
            if (string.Equals(cfg, "dark", StringComparison.Ordinal))
            {
                source = "config";
                return true;
            }
            if (string.Equals(cfg, "system", StringComparison.Ordinal))
            {
                source = "config";
                return IsSystemDark();
            }
            source = string.Equals(cfg, "light", StringComparison.Ordinal) ? "config" : "default";
            return false;
        }

        /// <summary>
        /// 设置页保存后即时切主题（HANDOFF C：不必重启）。
        /// 换已装载的 <see cref="Wpf.Ui.Markup.ThemesDictionary"/>，再让 WPF-UI 同步内部状态，
        /// 已装载的控件靠 DynamicResource 立刻拿到新颜色。
        ///
        /// 环境变量 QM_THEME 存在时以它为准（排障通道不该被设置页覆盖），此时返回 false 且不动界面。
        /// </summary>
        public static bool ApplyFromConfig(string configTheme)
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("QM_THEME")))
            {
                Log.Info("WPF-UI 主题：QM_THEME 环境变量存在，设置页的 theme 不生效");
                return false;
            }

            string t = (configTheme ?? string.Empty).Trim().ToLowerInvariant();
            bool dark;
            if (t == "dark") dark = true;
            else if (t == "system") dark = IsSystemDark();
            else dark = false;

            if (dark == _dark) return true;
            return Apply(dark);
        }

        /// <summary>
        /// 直接把应用主题切到指定明暗（不必重启）：换已装载的字典 + 让 WPF-UI 同步内部状态。
        /// 失败返回 false 并只写日志 —— 主题是观感问题，不该让主流程崩。
        /// </summary>
        public static bool Apply(bool dark)
        {
            var app = WpfApplication.Current;
            if (app == null)
            {
                Log.Warn("WPF-UI 主题：没有 Application 上下文，跳过即时切换");
                return false;
            }

            try
            {
                // 1) 换已装载的字典：控件模板里的 DynamicResource 立刻重取颜色
                if (_themes != null)
                {
                    _themes.Theme = dark
                        ? Wpf.Ui.Appearance.ApplicationTheme.Dark
                        : Wpf.Ui.Appearance.ApplicationTheme.Light;
                }

                // 2) 让 WPF-UI 的全局状态跟上（不重套背景效果，免得与窗口自己的 Acrylic 打架）
                Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
                    dark
                        ? Wpf.Ui.Appearance.ApplicationTheme.Dark
                        : Wpf.Ui.Appearance.ApplicationTheme.Light,
                    Wpf.Ui.Controls.WindowBackdropType.None,
                    false);

                _dark = dark;
                Log.Info("WPF-UI 主题已切换（Fluent " + (dark ? "Dark" : "Light") + "，即时生效）");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("WPF-UI 主题切换失败（下次启动生效）: " + ex.Message);
                return false;
            }
        }

        private static bool IsSystemDark()
        {
            try
            {
                return Wpf.Ui.Appearance.ApplicationThemeManager.GetSystemTheme()
                       == Wpf.Ui.Appearance.SystemTheme.Dark;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>自检用：确认主题资源确实合并进来了。</summary>
        public static bool IsInstalled(WpfApplication app)
        {
            if (!_installed || app == null) return false;
            try
            {
                foreach (var d in app.Resources.MergedDictionaries)
                {
                    if (d == null) continue;
                    string n = d.GetType().FullName ?? "";
                    if (n == "Wpf.Ui.Markup.ControlsDictionary") return true;
                }
            }
            catch { }
            return false;
        }
    }
}
