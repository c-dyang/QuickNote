using System;
using System.Reflection;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 版本号的唯一读取口（卡R0）。
    ///
    /// 真源是 csproj 的 <c>&lt;InformationalVersion&gt;</c>（SDK 生成
    /// <see cref="AssemblyInformationalVersionAttribute"/>），本类只负责把它读出来，
    /// **代码里不许再出现写死的版本字符串** —— 否则发版时改一处漏一处。
    ///
    /// 两处消费方：<c>QuickNote.Cs.exe --version</c>（stdout 契约）与设置页「诊断」的版本行。
    /// 读不到就返回「未知」，绝不抛：版本显示不该把设置窗或启动流程带崩。
    /// </summary>
    internal static class AppVersion
    {
        /// <summary>读不到版本时的展示文本。</summary>
        public const string Unknown = "未知";

        /// <summary>目标框架标记（写在 --version 的括号里）。改 TFM 时同步这一处。</summary>
        public const string TargetFrameworkLabel = "net48";

        private static string _cached;

        /// <summary>
        /// 形如 <c>3.0.0</c>。会剥掉 SDK 可能追加的 <c>+&lt;commit&gt;</c> 构建元数据
        /// （csproj 已关掉那条，这里只作兜底），空值/异常一律回「未知」。
        /// </summary>
        public static string Informational
        {
            get
            {
                if (_cached == null) _cached = ReadInformational();
                return _cached;
            }
        }

        /// <summary><c>--version</c> 的整行输出：<c>QuickNote.Cs 3.0.0 (net48)</c>。</summary>
        public static string Banner
        {
            get { return "QuickNote.Cs " + Informational + " (" + TargetFrameworkLabel + ")"; }
        }

        private static string ReadInformational()
        {
            try
            {
                var attrs = typeof(AppVersion).Assembly.GetCustomAttributes(
                    typeof(AssemblyInformationalVersionAttribute), false);

                if (attrs != null && attrs.Length > 0)
                {
                    var attr = attrs[0] as AssemblyInformationalVersionAttribute;
                    if (attr != null && !string.IsNullOrWhiteSpace(attr.InformationalVersion))
                    {
                        string raw = attr.InformationalVersion.Trim();

                        // "3.0.0+5d83294…" → "3.0.0"（构建元数据不是版本号的一部分）
                        int plus = raw.IndexOf('+');
                        if (plus > 0) raw = raw.Substring(0, plus).Trim();

                        if (raw.Length > 0) return raw;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("版本：读取 AssemblyInformationalVersion 失败：" + ex.Message);
            }

            return Unknown;
        }
    }
}
