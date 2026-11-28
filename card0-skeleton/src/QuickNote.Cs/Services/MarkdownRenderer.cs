using System;
using System.Net;
using Markdig;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// Markdown → HTML（域 12 的渲染半边）。
    ///
    /// 只用 Markdig 的**转换**能力，不用 Markdig.Wpf —— 预览窗是 WebView2，
    /// 拉一套 WPF 渲染控件进来会和导航/虚拟主机映射打架。
    ///
    /// 输出必须是**完整文档**（含 &lt;meta charset="utf-8"&gt;）：
    /// WebView2 的 NavigateToString 在缺少 charset 声明时按系统 ANSI 解码，中文直接乱码。
    /// </summary>
    public static class MarkdownRenderer
    {
        // 表格 / 脚注 / 任务列表 / 自动链接 / 删改线 …… 全在 AdvancedExtensions 里。
        // YamlFrontMatter 不在其中：笔记头部的 --- 块应当被吃掉，而不是当分隔线渲染出来。
        private static readonly MarkdownPipeline Pipeline =
            new MarkdownPipelineBuilder()
                .UseAdvancedExtensions()
                .UseYamlFrontMatter()
                .Build();

        /// <summary>Markdown → 正文 HTML 片段（不带 html/head/body 外壳）。</summary>
        public static string RenderBody(string markdown)
        {
            if (string.IsNullOrEmpty(markdown)) return string.Empty;

            try
            {
                return Markdown.ToHtml(markdown, Pipeline);
            }
            catch (Exception ex)
            {
                // 渲染失败不能把预览整条链路带崩：给一段可读的提示，笔记原文仍在编辑器里。
                Log.Error("MarkdownRenderer：渲染失败：" + ex);
                return "<p>（Markdown 渲染失败：" + WebUtility.HtmlEncode(ex.Message) + "）</p>";
            }
        }

        /// <summary>正文 HTML 套上最小样式外壳，供 WebView2 直接 NavigateToString。</summary>
        public static string Wrap(string bodyHtml, string title)
        {
            return "<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">"
                 + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
                 + "<title>" + WebUtility.HtmlEncode(title ?? string.Empty) + "</title>"
                 + "<style>"
                 // 2026-11-28：① 去掉固定 max-width:860px —— 预览窗格随分栏变窄时旧样式不重排，
                 // 右侧会留一大块白；改成自适应宽度 + 长串强制断行。
                 // ② 深色适配：prefers-color-scheme 跟随宿主（WebView2 的 PreferredColorScheme）。
                 + "html,body{margin:0;padding:0;height:100%;min-height:100%;background:var(--qn-bg);color:var(--qn-fg)}"
                 + ":root{color-scheme:light dark;--qn-bg:#fff;--qn-fg:#222;--qn-code:#f4f4f6;"
                 + "--qn-border:#ddd;--qn-quote:#555;--qn-quotebg:#f8f9ff;--qn-alt:#fafafa;--qn-accent:#4F6DF5}"
                 + "@media (prefers-color-scheme: dark){:root{--qn-bg:#1b1b1f;--qn-fg:#e7e7ea;"
                 + "--qn-code:#26262b;--qn-border:#3a3a42;--qn-quote:#b8b8c0;--qn-quotebg:#22222a;"
                 + "--qn-alt:#202027;--qn-accent:#7C93FF}}"
                 + "body{font-family:'Microsoft YaHei UI','Segoe UI',sans-serif;font-size:15px;"
                 + "line-height:1.75;width:auto;max-width:none;box-sizing:border-box;"
                 + "padding:20px 20px 64px;overflow-wrap:anywhere;word-break:break-word}"
                 + "h1{font-size:24px;border-bottom:2px solid var(--qn-accent);padding-bottom:6px}"
                 + "h2{font-size:19px;margin-top:28px}"
                 + "h3{font-size:16px}"
                 + "code{background:var(--qn-code);padding:1px 5px;border-radius:3px;"
                 + "font-family:Consolas,monospace;font-size:0.9em}"
                 + "pre{background:var(--qn-code);padding:12px 14px;border-radius:6px;"
                 + "overflow-x:auto;font-size:13px;line-height:1.5;white-space:pre-wrap;"
                 + "word-break:break-word}"
                 + "pre code{background:none;padding:0}"
                 + "table{border-collapse:collapse;margin:14px 0;width:100%;table-layout:fixed}"
                 + "th,td{border:1px solid var(--qn-border);padding:6px 10px;text-align:left;"
                 + "overflow-wrap:anywhere}"
                 + "th{background:var(--qn-code);font-weight:600}"
                 + "tr:nth-child(even){background:var(--qn-alt)}"
                 + "blockquote{border-left:3px solid var(--qn-accent);margin:12px 0;"
                 + "padding:4px 16px;color:var(--qn-quote);background:var(--qn-quotebg)}"
                 + "img{max-width:100%;height:auto}"
                 + "a{color:var(--qn-accent)}"
                 + "</style></head><body>"
                 + (bodyHtml ?? string.Empty)
                 + "</body></html>";
        }

        /// <summary>一步到位的便捷入口（selftest 与「无图片处理」的快速路径用）。</summary>
        public static string Render(string markdown, string title = null)
        {
            return Wrap(RenderBody(markdown), title);
        }
    }
}
