#!/usr/bin/env python3
"""临时脚本：替换 PreviewWindow 为 BrowserPreview"""

with open("quicknote.py", "r", encoding="utf-8") as f:
    content = f.read()

old_start = "\nclass PreviewWindow(tk.Toplevel):"
old_end = "\n\n# ---------------------------------------------------------------- 设置对话框"

start = content.find(old_start)
end = content.find(old_end, start)
assert start > 0 and end > start, f"NOT FOUND: {start} {end}"

new_code = '''
class BrowserPreview:
    """在 Edge --app 纯净窗口中预览 Markdown，防抖跟随编辑刷新。
    每次渲染写 data/_preview.html 并打开/替换浏览器窗口。"""

    def __init__(self, app, st):
        self.app = app
        self.st = st
        self._browser = None
        self._path = os.path.join(data_dir(), "_preview.html")
        self._last_sig = None
        self._last_change = 0.0
        self._rendered_sig = None
        self._closed = False
        self._img_inflight = set()
        self._img_failed = set()
        from concurrent.futures import ThreadPoolExecutor
        self._img_executor = ThreadPoolExecutor(2)
        self.render()
        self.app.after(250, self._follow)
        self.app.set_status(f"已在浏览器中预览 {st.name}")

    def render(self):
        if self._closed:
            return
        try:
            import markdown
        except ImportError:
            return
        try:
            md_text = self.st.text.get("1.0", "end-1c")
        except tk.TclError:
            self.close()
            return
        body, meta = strip_frontmatter(md_text)
        html = markdown.markdown(
            body, extensions=["tables", "fenced_code"])
        base = self._base_dir()
        if base:
            import re
            def _abs(m):
                return m.group(1) + "file:///" + os.path.join(
                    base, m.group(2)).replace("\\", "/")
            html = re.sub(
                r'''(<img[^>]+src=["\'])(?!https?://|file:)([^"']+)''',
                _abs, html)
        html = self._rewrite_remote_imgs(html)
        html = self._meta_html(meta) + html
        html = (
            "<!DOCTYPE html><html><head><meta charset='utf-8'>"
            "<style>"
            "body{font-family:'Microsoft YaHei UI','Segoe UI',sans-serif;"
            "font-size:15px;max-width:840px;margin:24px auto;padding:0 16px;"
            "line-height:1.7;color:#222}"
            "h1{font-size:22px;border-bottom:2px solid #4F6DF5;padding-bottom:6px}"
            "h2{font-size:18px;margin-top:26px}"
            "h3{font-size:16px}"
            "code{background:#f4f4f4;padding:1px 5px;border-radius:3px;"
            "font-family:Consolas,monospace;font-size:0.9em}"
            "pre{background:#f4f4f4;padding:12px;border-radius:5px;"
            "overflow-x:auto;font-size:13px;line-height:1.4}"
            "pre code{background:none;padding:0}"
            "table{border-collapse:collapse;margin:12px 0;width:100%}"
            "th,td{border:1px solid #ddd;padding:6px 12px;text-align:left}"
            "th{background:#f7f7f7;font-weight:600}"
            "tr:nth-child(even){background:#fafafa}"
            "blockquote{border-left:3px solid #4F6DF5;margin:12px 0;"
            "padding:4px 16px;color:#555;background:#f9f9ff}"
            "img{max-width:100%;height:auto}"
            "a{color:#4F6DF5}"
            ".meta{background:#eef2ff;padding:8px 14px;border-radius:6px;"
            "font-size:13px;color:#555;margin-bottom:20px}"
            ".meta b{font-size:15px;color:#333;display:block;margin-bottom:2px}"
            "ul,ol{padding-left:24px}"
            "li{margin:4px 0}"
            "</style></head><body>" + html + "</body></html>")
        try:
            with open(self._path, "w", encoding="utf-8") as f:
                f.write(html)
        except Exception:
            return
        self._open_browser()

    def _open_browser(self):
        url = "file:///" + self._path.replace("\\", "/")
        if self._browser:
            try:
                self._browser.terminate()
            except Exception:
                pass
            self._browser = None
        try:
            edge = (os.environ.get("ProgramFiles(x86)", "")
                    + "\\Microsoft\\Edge\\Application\\msedge.exe")
            cmd = edge if os.path.exists(edge) else "msedge"
            si = None
            if os.name == "nt":
                si = subprocess.STARTUPINFO()
                si.dwFlags |= 0x1
            self._browser = subprocess.Popen(
                [cmd, f"--app={url}", "--new-window",
                 "--window-size=680,760"], startupinfo=si)
        except FileNotFoundError:
            try:
                os.startfile(self._path)
                self._browser = None
            except Exception:
                self.app.set_status("无法打开浏览器预览")

    def close(self):
        self._closed = True
        if self._browser:
            try:
                self._browser.terminate()
            except Exception:
                pass
            self._browser = None
        try:
            self._img_executor.shutdown(wait=False)
        except Exception:
            pass

    def _follow(self):
        if self._closed:
            return
        try:
            sig = self.st.text.index("end-1c")
        except tk.TclError:
            self.close()
            return
        now = time.time()
        if sig != self._last_sig:
            self._last_sig = sig
            self._last_change = now
        if self._rendered_sig != sig and now - self._last_change >= 0.8:
            self._rendered_sig = sig
            self.render()
        self.app.after(250, self._follow)

    def _base_dir(self):
        if self.st.kind == "local":
            return os.path.dirname(self.st.rel)
        return None

    def _meta_html(self, meta):
        from html import escape
        rows = []
        t = meta.get("title")
        if t:
            rows.append("<b>" + escape(t) + "</b>")
        u = meta.get("url")
        if u:
            rows.append("<span>来源: " + escape(u) + "</span>")
        d = meta.get("date")
        if d:
            rows.append("<span>" + escape(d) + "</span>")
        tg = meta.get("tags")
        if tg:
            rows.append("<span>标签: " + escape(tg) + "</span>")
        if not rows:
            return ""
        return '<div class="meta">' + "<br>".join(rows) + "</div>"

    def _cache_path(self, src):
        import hashlib
        h = hashlib.md5(src.encode("utf-8")).hexdigest()[:16]
        ext = os.path.splitext(src.split("?")[0])[1].lower()
        if ext not in (".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"):
            ext = ".png"
        return os.path.join(IMG_CACHE_DIR, h + ext)

    def _download_img(self, src, cache_path):
        ok = False
        try:
            r = requests.get(src, timeout=10,
                             headers={"User-Agent": "QuickNote/1.6"})
            if r.status_code == 200 and len(r.content) > 100:
                os.makedirs(IMG_CACHE_DIR, exist_ok=True)
                with open(cache_path, "wb") as f:
                    f.write(r.content)
                ok = True
        except Exception:
            pass
        if not ok:
            self._img_failed.add(src)
        self._img_inflight.discard(src)
        if not self._closed:
            try:
                self.app.after(0, self.render)
            except Exception:
                pass

    def _rewrite_remote_imgs(self, html):
        """网络图片：已缓存→file:// 路径；未缓存→占位+后台下载；失败→占位"""
        import re

        def repl(m):
            src = m.group(1)
            if not src.startswith(("http://", "https://")):
                return m.group(0)
            cache_path = self._cache_path(src)
            if os.path.exists(cache_path):
                return '<img src="file:///' + cache_path.replace(
                    "\\", "/") + '" />'
            if src in self._img_failed:
                return '<span>[图片加载失败]</span>'
            if src not in self._img_inflight:
                self._img_inflight.add(src)
                self._img_executor.submit(self._download_img, src,
                                          cache_path)
            return '<span>[图片加载中...]</span>'

        return re.sub(
            r'''<img[^>]+src=["']([^"']+)["'][^>]*>''', repl, html)
'''

content = content[:start] + new_code + content[end:]
with open("quicknote.py", "w", encoding="utf-8") as f:
    f.write(content)
print("DONE")
