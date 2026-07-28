#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""预览窗口测试用例 — 直接打开预览窗口验证大小和位置"""
import os, sys, subprocess

# 生成测试 md
test_md = os.path.join(os.path.dirname(__file__), "data", "_preview_test.md")
os.makedirs(os.path.dirname(test_md), exist_ok=True)
html = os.path.join(os.path.dirname(test_md), "_preview_test.html")

with open(test_md, "w", encoding="utf-8") as f:
    f.write("# 预览窗口测试\n\n- 大小：540×660\n- 位置：右侧\n- 内容：这里应该正常渲染\n\n```python\nprint('hello')\n```\n\n> 这是一个引用块\n\n| 列1 | 列2 |\n|-----|-----|\n| A   | B   |")

# 生成 html
html_content = """<!DOCTYPE html><html><head><meta charset="utf-8">
<style>body{font-family:'Microsoft YaHei UI',sans-serif;max-width:720px;margin:20px auto;padding:0 16px}
h1{font-size:22px}code{background:#f0f0f0;padding:2px 6px;border-radius:3px}
pre{background:#2d2d2d;color:#f8f8f2;padding:12px;border-radius:6px;overflow-x:auto}
blockquote{border-left:3px solid #4F6DF5;margin-left:0;padding-left:16px;color:#555}
table{border-collapse:collapse}td,th{border:1px solid #ccc;padding:4px 10px}
</style></head><body>
<h1>预览窗口测试</h1>
<ul><li>大小：540×660</li><li>位置：右侧</li></ul>
<pre><code>print('hello')</code></pre>
<blockquote>这是一个引用块</blockquote>
<table><tr><td>A</td><td>B</td></tr></table>
</body></html>"""

with open(html, "w", encoding="utf-8") as f:
    f.write(html_content)

# 启动 Edge --app 预览（和 quicknote.py 同样的参数）
edge = (os.environ.get("ProgramFiles(x86)", "")
        + "\\Microsoft\\Edge\\Application\\msedge.exe")
if not os.path.exists(edge):
    edge = "msedge"

url = "file:///" + os.path.abspath(html).replace("\\", "/")
profile_dir = os.path.join(os.path.dirname(html), "edge_preview_profile")
os.makedirs(profile_dir, exist_ok=True)

si = subprocess.STARTUPINFO()
si.dwFlags |= 0x1

cmd = [edge, "--app=" + url,
       f"--user-data-dir={profile_dir}",
       "--window-position=200,100",
       "--window-size=540,660"]

print("启动预览测试...")
print("命令:", " ".join(cmd))
subprocess.Popen(cmd, startupinfo=si)
