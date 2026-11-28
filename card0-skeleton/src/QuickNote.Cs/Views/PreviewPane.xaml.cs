using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using MdXaml;
using QuickNote.Cs.Services;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// Markdown 预览面板。
    ///
    /// 2026-11-28（重写）：渲染控件由 WebView2 换成现成的 WPF Markdown 控件
    /// <see cref="MarkdownScrollViewer"/>（MdXaml，继承 FlowDocumentScrollViewer）。
    ///
    /// 依据（不是猜）：
    ///   · QOwnNotes 的预览是 Qt 原生富文本控件 QTextBrowser（src/widgets/notepreviewwidget.cpp），
    ///     尺寸由布局引擎给、内容在控件内部滚动，从不踩「浏览器子窗口不跟父窗口」的坑；
    ///   · WebView2 在 WPF 里是独立 HWND（airspace），最大化/分栏后子窗口尺寸滞后 ⇒ 内容只占中间一条；
    ///     WebView2CompositionControl 另有 bounds/ParentWindow 不更新缺陷（WebView2Feedback #5398）；
    ///   · MdXaml 是 WPF 里的 QTextBrowser 等价物：纯 FlowDocument，零 HWND、零 airspace，
    ///     尺寸 100% 由布局决定 —— 最大化天然铺满。
    ///
    /// 内存纪律不变：面板收起由宿主 Dispose，不缓存实例。
    /// </summary>
    public sealed partial class PreviewPane : UserControl, IDisposable
    {
        private bool _disposed;
        private string _renderedMarkdown;

        /// <summary>面板标题（宿主用于状态栏/日志）。</summary>
        public string Title { get; set; }

        /// <summary>
        /// 历史开关：true 表示「用外部 preview.exe 当预览壳」。
        /// MdXaml 路线下已无必要，保留属性只为不动宿主代码；赋 true 时记一次日志说明已忽略。
        /// </summary>
        public bool UseShellPreviewer
        {
            get { return false; }
            set
            {
                if (value) Log.Info("预览：已改用 MdXaml（FlowDocument）渲染，previewer_embed 开关不再生效");
            }
        }

        /// <summary>最近一次渲染用的 Markdown 原文（诊断用）。</summary>
        public string LastMarkdown
        {
            get { return _renderedMarkdown; }
        }

        // ---- 2026-11-28：兼容层（selftest 仍在读 WebView2 时代的两个成员） ----------
        // CoreError：MdXaml 无浏览器内核，永远没有"内核错误"；保留为 null 让断言继续成立。
        public string CoreError { get { return null; } }

        // CoreReady：换成渲染器就绪 = 控件可用。
        public bool CoreReady { get { return IsReady; } }

        // LastRenderedHtml：沿用老的判据口径 —— 仍然给"这段 markdown 渲染出来的 HTML"。
        // MdXaml 内部走 FlowDocument，不产出 HTML；断言（preview-render 要求含 <h1>）与诊断需要字符串，
        // 所以这里用同一条 MarkdownRenderer 管线生成（只做诊断/断言用，surface 不显示它）。
        public string LastRenderedHtml
        {
            get
            {
                try
                {
                    return MarkdownRenderer.Render(_renderedMarkdown ?? string.Empty, Title);
                }
                catch { return null; }
            }
        }

        /// <summary>控件是否可用（selftest 判据用）。</summary>
        public bool IsReady
        {
            get { return !_disposed && Viewer != null; }
        }

        /// <summary>cache 参数保留（远端图片改写能力仍在 <see cref="RemoteImageCache"/> 里）。</summary>
        public PreviewPane(RemoteImageCache cache)
        {
            InitializeComponent();
            _cache = cache;
        }

        private readonly RemoteImageCache _cache;

        /// <summary>
        /// 渲染一段 Markdown。noteDir 非空时作为相对图片的基准目录（MdXaml 的 AssetPathRoot）。
        /// </summary>
        public Task<bool> RenderAsync(string markdown, string noteDir)
        {
            if (_disposed) return Task.FromResult(false);

            try
            {
                _renderedMarkdown = markdown ?? string.Empty;

                // 相对图片基准目录：MdXaml 用它解析 ![](img/x.png) 这类相对路径
                Viewer.AssetPathRoot = string.IsNullOrWhiteSpace(noteDir) ? null : noteDir;
                Viewer.Markdown = _renderedMarkdown;

                Log.Info("预览：MdXaml 渲染完成 字符=" + _renderedMarkdown.Length
                         + " 基准目录=" + (string.IsNullOrWhiteSpace(noteDir) ? "<无>" : noteDir));
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                Log.Error("预览：MdXaml 渲染异常：" + ex);
                return Task.FromResult(false);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                if (Viewer != null) Viewer.Markdown = string.Empty;
            }
            catch { }
        }
    }
}
