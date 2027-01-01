using System;
using System.Collections.Generic;
using System.IO;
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
    ///
    /// 卡R：新增 <see cref="Shell"/>（CSS 可编辑的壳 HTML）与三个主题目录工具方法。
    /// 主题只暴露六个变量：--qn-fg / --qn-bg / --qn-font / --qn-code-bg / --qn-accent / --qn-maxw。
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

        /// <summary>随包发布的主题目录名（升级覆盖）。</summary>
        public const string ThemeDirName = "preview-themes";

        /// <summary>用户自己的主题目录名（升级不覆盖）。</summary>
        public const string CustomDirName = "preview-custom";

        /// <summary>默认主题（两个目录都找不到时的兜底文件）。</summary>
        public const string DefaultTheme = "github";

        /// <summary>预览虚拟主机名（web 预览壳与 Mermaid 运行时都从这里加载）。</summary>
        public const string PreviewHost = "qnpreview.local";

        /// <summary>Mermaid 运行时在 data 目录下的相对路径（随包发布，禁 CDN）。</summary>
        public const string RuntimeDirName = "preview-runtime";
        public const string MermaidRuntimeRelPath = RuntimeDirName + "/mermaid.min.js";

        /// <summary>Mermaid 运行时在 WebView2 虚拟主机上的 URL。</summary>
        public static string MermaidRuntimeUrl
        {
            get { return "https://" + PreviewHost + "/" + MermaidRuntimeRelPath; }
        }

        /// <summary>
        /// web 预览与打印 HTML 共用的 Mermaid 处理脚本。
        /// 只处理 <c>#qn-content pre &gt; code.language-mermaid</c> 与 Markdig 1.6 的
        /// <c>#qn-content pre.mermaid</c>：渲染成功换成 <c>div.mermaid[data-processed=true]</c>
        /// 并保留 data-src；失败保留原代码块并加 <c>mermaid-error</c>，不抛未捕获异常。
        /// 脚本没加载时退化成原始代码块（mermaid-fallback）。window.qnMermaidBusy 供 C# 侧轮询。
        /// </summary>
        public const string MermaidClientScript =
              "window.qnMermaidBusy=false;"
            + "window.qnMermaidPromise=null;"
            + "window.qnMermaidCache=window.qnMermaidCache||{};"
            + "window.qnMermaidCacheOrder=window.qnMermaidCacheOrder||[];"
            + "window.qnMermaidCacheMax=64;"
            + "window.qnMermaidStats=window.qnMermaidStats||{rendered:0,cached:0};"
            + "window.qnMermaidHash=function(s){var h1=2166136261>>>0,h2=5381>>>0;"
            + "for(var i=0;i<s.length;i++){var c=s.charCodeAt(i);h1^=c;h1=Math.imul(h1,16777619)>>>0;h2=((h2<<5)+h2+c)>>>0;}"
            + "return h1.toString(36)+'-'+h2.toString(36)+'-'+s.length;};"
            + "window.qnMermaidPrune=function(keep){var cache=window.qnMermaidCache,order=window.qnMermaidCacheOrder,next=[];"
            + "for(var i=0;i<order.length;i++){var k=order[i];if(keep[k]){next.push(k);}else{delete cache[k];}}"
            + "window.qnMermaidCacheOrder=next;};"
            + "window.qnMermaidRun=function(){"
            + "if(window.qnMermaidPromise){return window.qnMermaidPromise.then(function(){return window.qnMermaidRun();},function(){return window.qnMermaidRun();});}"
            + "var nodes=Array.prototype.slice.call(document.querySelectorAll('#qn-content pre > code.language-mermaid, #qn-content pre.mermaid'));"
            + "var anchor=(typeof window.qnMermaidAnchor==='number')?window.qnMermaidAnchor:window.qnScrollTop();"
            + "var restore=function(){try{var y=(typeof window.qnMermaidAnchor==='number')?window.qnMermaidAnchor:anchor;window.scrollTo(0,y);}catch(e){}};"
            + "if(!nodes.length){try{window.qnMermaidCache={};window.qnMermaidCacheOrder=[];}catch(e){}window.qnMermaidBusy=false;return Promise.resolve();}"
            + "window.qnMermaidBusy=true;"
            + "var seq=0;"
            + "var p=(async function(){"
            + "try{"
            + "if(!window.qnMermaidStats){window.qnMermaidStats={rendered:0,cached:0};}"
            + "if(!window.qnMermaidCacheOrder){window.qnMermaidCacheOrder=[];}"
            + "if(!window.qnMermaidCache){window.qnMermaidCache={};}"
            + "if(window.mermaid){try{mermaid.initialize({startOnLoad:false,theme:'default',securityLevel:'loose'});}catch(e){}}"
            + "var items=[],keep={};"
            + "for(var i=0;i<nodes.length;i++){"
            + "var el=nodes[i];"
            + "var raw=el.getAttribute('data-src');"
            + "if(raw===null){raw=el.textContent||'';el.setAttribute('data-src',raw);}"
            + "var key=window.qnMermaidHash(raw);"
            + "keep[key]=true;"
            + "items.push({el:el,raw:raw,key:key});"
            + "}"
            + "try{window.qnMermaidPrune(keep);}catch(e){}"
            + "for(var i=0;i<items.length;i++){"
            + "var item=items[i],el=item.el,raw=item.raw,key=item.key;"
            + "var isCode=(el.tagName==='CODE');"
            + "var pre=isCode?el.parentNode:el;"
            + "if(!pre){continue;}"
            + "if(!window.mermaid){pre.className=(pre.className?pre.className+' ':'')+'mermaid-fallback';continue;}"
            + "var hit=window.qnMermaidCache[key];"
            + "if(hit&&hit.src===raw&&typeof hit.svg==='string'){"
            + "window.qnMermaidStats.cached=(window.qnMermaidStats.cached||0)+1;"
            + "var wrap=document.createElement('div');"
            + "wrap.className='mermaid';"
            + "wrap.setAttribute('data-processed','true');"
            + "wrap.setAttribute('data-src',raw);"
            + "wrap.innerHTML=hit.svg;"
            + "if(pre.parentNode){pre.parentNode.replaceChild(wrap,pre);}"
            + "restore();"
            + "continue;"
            + "}"
            + "try{"
            + "var id='qn-mermaid-'+(++seq)+'-'+Date.now();"
            + "var res=await window.mermaid.render(id,raw);"
            + "var svg=(res&&res.svg)?res.svg:'';"
            + "window.qnMermaidStats.rendered=(window.qnMermaidStats.rendered||0)+1;"
            + "window.qnMermaidCache[key]={src:raw,svg:svg};"
            + "if(window.qnMermaidCacheOrder.indexOf(key)<0){window.qnMermaidCacheOrder.push(key);}"
            + "while(window.qnMermaidCacheOrder.length>window.qnMermaidCacheMax){var old=window.qnMermaidCacheOrder.shift();delete window.qnMermaidCache[old];}"
            + "var wrap=document.createElement('div');"
            + "wrap.className='mermaid';"
            + "wrap.setAttribute('data-processed','true');"
            + "wrap.setAttribute('data-src',raw);"
            + "wrap.innerHTML=svg;"
            + "if(res&&res.bindFunctions){try{res.bindFunctions(wrap);}catch(e){}}"
            + "if(pre.parentNode){pre.parentNode.replaceChild(wrap,pre);}"
            + "restore();"
            + "}catch(err){"
            + "var msg=(err&&err.message)?err.message:String(err);"
            // 2026-12-31：mermaid 渲染失败时它把「Syntax error in text」的错误图（div#d<id>）
            // 挂在 document.body 里不删；qnRender 只换 #qn-content，于是每失败一次就多留一个炸弹。
            // catch 里自己把它清掉。
            + "try{var eb=document.getElementById('d'+id);if(eb&&eb.parentNode){eb.parentNode.removeChild(eb);}}catch(e){}"
            + "pre.className=(pre.className?pre.className+' ':'')+'mermaid-error';"
            + "try{if(isCode){el.textContent=raw;}else{pre.textContent=raw;}}catch(e){}"
            + "var diag=document.createElement('div');"
            + "diag.className='mermaid-error-msg';"
            + "diag.textContent='Mermaid 渲染失败：'+msg;"
            + "if(pre.parentNode){pre.parentNode.insertBefore(diag,pre);}"
            + "restore();"
            + "}"
            + "}"
            + "}finally{window.qnMermaidBusy=false;restore();}"
            + "})();"
            + "window.qnMermaidPromise=p;"
            // 2026-12-31：清除必须挂在外层 p.then —— 缓存全命中时 async IIFE 同步跑完，
            // 内层 finally 的 null 发生在 window.qnMermaidPromise=p 之前，会被重新赋值盖掉；
            // 于是一个「已决的 promise」永久占位，后续 qnMermaidRun 走 .then 递归调用自己 →
            // 无限微任务循环（WebView 冻结、预览停在旧画面，关掉重开才恢复）。
            + "p.then(function(){if(window.qnMermaidPromise===p){window.qnMermaidPromise=null;}},function(){if(window.qnMermaidPromise===p){window.qnMermaidPromise=null;}});"
            + "return p;"
            + "};";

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

        /// <summary>正文 HTML 套上最小样式外壳（native / 一次性渲染用）。</summary>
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

        // ------------------------------------------------------------------ 卡R：主题

        /// <summary>
        /// 壳 HTML（卡R §2.2）：只 <c>@import</c> 选中的那一个 CSS，正文进 &lt;div id="qn-content"&gt;。
        ///
        /// 页面里只留三个函数，刷新/切主题都不重载文档（重载会丢滚动位置）：
        ///   · <c>qnRender(html, baseHref)</c>：换正文，**先记 scrollTop 再回填**；
        ///   · <c>qnSetTheme(url)</c>：只换 @import，同样保住 scrollTop；
        ///   · <c>qnScrollTop()</c>：读当前位置（宿主切主题前先记一遍）。
        /// </summary>
        public static string Shell(string themeUrl)
        {
            string url = themeUrl ?? string.Empty;
            return "<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">"
                 + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
                 + "<style id=\"qn-theme\">@import url(\"" + url + "\");</style>"
                 + "<style>"
                 // overflow-anchor:none —— 切主题会改变排版（maxw / 字号），Chrome 的滚动锚定
                 // 会偷偷把 scrollTop 挪几个像素；关掉它，qnRender/qnSetTheme 的 scrollTo 才是准的。
                 + "html{overflow-anchor:none}"
                 + "html,body{margin:0;padding:0;background:var(--qn-bg,#fff);color:var(--qn-fg,#222)}"
                 + "body{font-family:var(--qn-font,'Microsoft YaHei UI','Segoe UI',sans-serif);font-size:15px;line-height:1.75}"
                 + "#qn-content{max-width:var(--qn-maxw,860px);margin:0 auto;box-sizing:border-box;"
                 + "padding:20px 20px 64px;overflow-wrap:anywhere;word-break:break-word}"
                 + "h1{font-size:24px;border-bottom:2px solid var(--qn-accent,#4F6DF5);padding-bottom:6px}"
                 + "h2{font-size:19px;margin-top:28px}h3{font-size:16px}"
                 + "code{background:var(--qn-code-bg,#f4f4f6);padding:1px 5px;border-radius:3px;"
                 + "font-family:Consolas,monospace;font-size:0.9em}"
                 + "pre{background:var(--qn-code-bg,#f4f4f6);padding:12px 14px;border-radius:6px;"
                 + "overflow-x:auto;font-size:13px;line-height:1.5;white-space:pre-wrap;word-break:break-word}"
                 + "pre code{background:none;padding:0}"
                 + "table{border-collapse:collapse;margin:14px 0;width:100%}"
                 + "th,td{border:1px solid var(--qn-border,#ddd);padding:6px 10px;text-align:left;overflow-wrap:anywhere}"
                 + "blockquote{border-left:3px solid var(--qn-accent,#4F6DF5);margin:12px 0;padding:4px 16px}"
                 + "img{max-width:100%;height:auto}"
                 + "a{color:var(--qn-accent,#4F6DF5)}"
                 + "</style></head><body>"
                 + "<div id=\"qn-content\"></div>"
                 + "<script src=\"" + MermaidRuntimeUrl + "\"></script>"
                 + "<script>" + MermaidClientScript + "</script>"
                 + "<script>"
                 + "window.qnScrollTop=function(){return window.scrollY||document.documentElement.scrollTop||0;};"
                 + "window.qnRender=function(h,b){var y=window.qnScrollTop();window.qnMermaidAnchor=y;"
                 + "document.getElementById('qn-content').innerHTML=h||'';"
                 + "if(b){var e=document.querySelector('base');"
                 + "if(!e){e=document.createElement('base');document.head.appendChild(e);}e.href=b;}"
                 + "if(window.qnMermaidRun){try{window.qnMermaidRun();}catch(e){}}"
                 + "window.scrollTo(0,y);};"
                 + "window.qnSetTheme=function(u){var y=window.qnScrollTop();"
                 + "document.getElementById('qn-theme').textContent='@import url(\"'+u+'\");';"
                 + "window.scrollTo(0,y);};"
                 + "</script></body></html>";
        }

        /// <summary>
        /// 列出两个主题目录里的 .css（名字不带扩展名），按文件名排序稳定。
        /// 包内目录在前、用户目录在后，同名时以包内为准（升级覆盖的是包内那份）。
        /// </summary>
        public static List<string> ListThemes(string dataDir)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string root = string.IsNullOrWhiteSpace(dataDir)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data")
                : dataDir;

            string[] dirs = { Path.Combine(root, ThemeDirName), Path.Combine(root, CustomDirName) };
            for (int i = 0; i < dirs.Length; i++)
            {
                string[] files;
                try
                {
                    if (!Directory.Exists(dirs[i])) continue;
                    files = Directory.GetFiles(dirs[i], "*.css");
                }
                catch { continue; }

                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int j = 0; j < files.Length; j++)
                {
                    string name = Path.GetFileNameWithoutExtension(files[j]);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (seen.Add(name)) names.Add(name);
                }
            }

            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        /// <summary>主题名 → 相对 data 目录的路径（preview-themes/x.css 或 preview-custom/x.css）。</summary>
        public static string ThemeRelativePath(string dataDir, string name)
        {
            // 注意：ThemeFileName 只返回主干（不含 .css），拼路径时必须自己补扩展名
            string file = ThemeFileName(name) + ".css";
            string root = string.IsNullOrWhiteSpace(dataDir)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data")
                : dataDir;

            string shipped = Path.Combine(root, ThemeDirName, file);
            if (File.Exists(shipped)) return ThemeDirName + "/" + file;

            string custom = Path.Combine(root, CustomDirName, file);
            if (File.Exists(custom)) return CustomDirName + "/" + file;

            // 两个目录都没有：仍指向包内默认 —— 主题文件缺失时页面只是没样式，不会白屏报错
            return ThemeDirName + "/" + ThemeFileName(DefaultTheme) + ".css";
        }

        /// <summary>主题名 → 绝对路径（「在编辑器打开当前 CSS」「导入主题」用）。</summary>
        public static string ThemeFullPath(string dataDir, string name)
        {
            string root = string.IsNullOrWhiteSpace(dataDir)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data")
                : dataDir;
            string rel = ThemeRelativePath(root, name);
            return Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        }

        /// <summary>主题名规范化成文件名：去掉扩展名、只留 [A-Za-z0-9-_]，空则回落默认。</summary>
        public static string ThemeFileName(string name)
        {
            string n = (name ?? string.Empty).Trim();
            if (n.EndsWith(".css", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);

            var sb = new System.Text.StringBuilder(n.Length);
            for (int i = 0; i < n.Length; i++)
            {
                char c = n[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_')
                {
                    sb.Append(c);
                }
            }

            string safe = sb.ToString();
            return safe.Length == 0 ? DefaultTheme : safe;
        }
    }
}
