using System.Text;

namespace QuickNote.Cs
{
    /// <summary>
    /// 卡R：三个新配置键（preview_engine / preview_theme / tab_color_by_kind）。
    ///
    /// 为什么是 partial 文件：<see cref="QuickNoteConfig"/> 物理上长在 EditorWindow.xaml.cs 里
    /// （那个文件 4600+ 行，卡R 只允许动预览宿主接线段）。为了不往编辑器代码里塞配置字段，
    /// 类改成 partial，新字段全部落在这里，EditorWindow 里只留两行调用
    /// （LoadFrom → LoadCardR(json)，ToJson → AppendCardR(sb)）。
    ///
    /// 默认值一律等于改动前的行为：
    ///   · preview_engine = native（不看 web 引擎就还是 MdXaml，零进程零内存）；
    ///   · preview_theme  = github（包内必带的那一份）；
    ///   · tab_color_by_kind = true（卡S 起真的按标签类型上底色；关掉 = 回主题默认底色）。
    /// </summary>
    public sealed partial class QuickNoteConfig
    {
        /// <summary>卡R §2.1：预览引擎。native = MdXaml（默认）；web = WebView2 + CSS 主题。</summary>
        public string PreviewEngine { get; set; }

        /// <summary>卡R §2.2：预览主题名（preview-themes / preview-custom 下的 .css 文件名，不带扩展名）。</summary>
        public string PreviewTheme { get; set; }

        /// <summary>卡S §2.3：标签按类型配色（常驻草稿 / 临时草稿 / 本地 / 远端，四色各一套深浅）。</summary>
        public bool TabColorByKind { get; set; }

        /// <summary>preview_engine 规范化：只认 native / web，其余一律 native。</summary>
        public static string NormalizePreviewEngine(string value)
        {
            return string.Equals((value ?? string.Empty).Trim(), "web", System.StringComparison.OrdinalIgnoreCase)
                ? "web" : "native";
        }

        /// <summary>preview_theme 规范化：去扩展名、只留安全字符，空值回落 github。</summary>
        public static string NormalizePreviewTheme(string value)
        {
            return Services.MarkdownRenderer.ThemeFileName(value);
        }

        /// <summary>读取三个新键（缺失/非法值都保留默认 —— 老配置文件照常能开）。</summary>
        private void LoadCardR(string json)
        {
            // 构造函数里没给初值，这里统一兜默认（LoadFrom 里每个键都是"读到才覆盖"的口径）
            if (string.IsNullOrEmpty(PreviewTheme)) PreviewTheme = Services.MarkdownRenderer.DefaultTheme;

            string engine = ReadString(json, "preview_engine");
            PreviewEngine = NormalizePreviewEngine(string.IsNullOrWhiteSpace(engine) ? "native" : engine);

            string theme = ReadString(json, "preview_theme");
            PreviewTheme = NormalizePreviewTheme(string.IsNullOrWhiteSpace(theme) ? PreviewTheme : theme);

            TabColorByKind = ReadBool(json, "tab_color_by_kind", true);
        }

        /// <summary>写三个新键（键序跟在 calendar_link_base 之后，JSON 仍是 UTF-8 无 BOM / 2 空格）。</summary>
        private void AppendCardR(StringBuilder sb)
        {
            Line(sb, 1, "preview_engine", JsonString(NormalizePreviewEngine(PreviewEngine)), true);
            Line(sb, 1, "preview_theme", JsonString(NormalizePreviewTheme(PreviewTheme)), true);
            Line(sb, 1, "tab_color_by_kind", BoolText(TabColorByKind), true);
        }
    }
}
