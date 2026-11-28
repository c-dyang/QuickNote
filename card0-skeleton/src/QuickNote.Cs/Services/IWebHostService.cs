namespace QuickNote.Cs.Services
{
    /// <summary>Web 宿主：内嵌 WebView2，两种内容形态（Markdown / 日历面板）与统一隐藏。</summary>
    public interface IWebHostService
    {
        void ShowMarkdown(string html);
        void ShowPanel(string html);
        void HideAll();
    }
}
