using System.Windows;

namespace QuickNote.Cs
{
    /// <summary>
    /// 2026-11-28：窗口 chrome 的**构造期**开关。
    /// 软件呈现时用系统标题栏（拖动交回 DWM）；硬件呈现时才用框架标题栏（ui:TitleBar）。
    /// 必须用 x:Static 在 XAML 解析时决定 —— 运行时改 ExtendsContentIntoTitleBar 会让
    /// WPF-UI 4.0.2 的 TitleBar.HwndSourceHook 继续挂在已摘掉的 chrome 上，窗口直接崩。
    /// </summary>
    public static class AppFlags
    {
        /// <summary>true = 用框架标题栏（ui:FluentWindow 扩展标题栏）。</summary>
        public static bool UseFrameworkChrome { get; set; } = true;

        /// <summary>框架标题栏那一行的可见性（原生 chrome 时收起，避免多一条空白）。</summary>
        public static Visibility CaptionVisibility
        {
            get { return UseFrameworkChrome ? Visibility.Visible : Visibility.Collapsed; }
        }
    }
}
