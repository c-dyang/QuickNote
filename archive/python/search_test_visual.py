#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""可视化搜索高亮测试 — 含 fixed_map fix，4 秒后自动搜索"""

import tkinter as tk
import tkinter.font as tkfont
from tkinter import ttk

root = tk.Tk()
root.title("QuickNote 搜索高亮测试")
root.geometry("500x450")

# === 主题 ===
style = ttk.Style(root)
try:
    import ttkbootstrap as ttkb
    style = ttkb.Style(theme="flatly")
except ImportError:
    try:
        style.theme_use("vista")
    except tk.TclError:
        pass

# === 核心修复：fixed_map ===
def _fixed_map(option):
    return [elm for elm in style.map("Treeview", query_opt=option)
            if elm[:2] != ("!disabled", "!selected")]
style.map("Treeview",
          foreground=_fixed_map("foreground"),
          background=_fixed_map("background"))
style.configure("Treeview", rowheight=26)

for fname in ("TkDefaultFont", "TkTextFont"):
    try:
        tkfont.nametofont(fname).configure(family="Microsoft YaHei UI", size=10)
    except tk.TclError:
        pass

# === 搜索框 ===
top = ttk.Frame(root)
top.pack(fill="x", padx=6, pady=(6, 0))
ttk.Label(top, text="\U0001F50D").pack(side="left")
entry = tk.Entry(top, font=("Microsoft YaHei UI", 10))
entry.pack(fill="x", side="left", padx=4)
entry.insert(0, "输入搜索词...")

# === Treeview ===
tree = ttk.Treeview(root, show="tree", selectmode="browse")
tree.pack(fill="both", expand=True, padx=6, pady=4)
tree.tag_configure("dir", foreground="#4F6DF5")
tree.tag_configure("hl", foreground="#D32F2F", font=("Microsoft YaHei UI", 10, "bold"))

# === 构造测试树 ===
tree.insert("", "end", iid="L|", text="本地", open=True)
data = {
    "L|": [("笔记", True), ("工作", True), ("readme.md", False), ("todo.txt", False)],
    "L|/笔记": [("2025年总结.md", False), ("读书笔记.md", False), ("项目计划.md", False)],
    "L|/工作": [("周报.md", False), ("会议记录.md", False), ("需求文档.md", False)],
}
for parent, children in data.items():
    for name, is_dir in children:
        iid = f"L|/{name}" if parent == "L|" else f"{parent}/{name}"
        tree.insert(parent, "end", iid=iid,
                    text=("[" + name + "]") if is_dir else name,
                    tags=("dir",) if is_dir else ())
        if is_dir:
            tree.insert(iid, "end", iid=iid + "/...", text="...")

# === 提示标签 ===
hint = ttk.Label(root, text="\u2b50 4 秒后自动搜索 '笔记'，观察高亮是否红色加粗\n红字加粗=\u2705 FIX 生效 | 黑字/蓝字=\u274c 仍有 BUG",
                 anchor="w", font=("Microsoft YaHei UI", 10))
hint.pack(fill="x", padx=6, pady=(0, 6))

status = tk.StringVar(value="等待自动搜索...")
ttk.Label(root, textvariable=status, anchor="w").pack(fill="x", padx=6, pady=(0, 6))

# === 搜索逻辑 ===
def do_search(q):
    # 清除旧高亮
    def rm_hl(parent):
        for iid in tree.get_children(parent):
            cur = list(tree.item(iid, "tags") or ())
            if "hl" in cur:
                cur.remove("hl")
                tree.item(iid, tags=tuple(cur) if cur else ())
            rm_hl(iid)
    for root_iid in ("L|",):
        rm_hl(root_iid)
    tree.selection_set()
    if not q:
        status.set("")
        return
    matches = []
    def collect(parent):
        for iid in tree.get_children(parent):
            if q in tree.item(iid, "text").lower():
                cur = set(tree.item(iid, "tags") or ())
                cur.add("hl")
                tree.item(iid, tags=tuple(cur))
                matches.append(iid)
            collect(iid)
    collect("L|")
    if matches:
        tree.selection_set(matches)
        tree.see(matches[0])
        status.set(f"找到 {len(matches)} 个匹配 (红色加粗 = 高亮生效)")
    else:
        status.set("无匹配")

# 绑定手动搜索
def on_key(e):
    do_search(entry.get().strip().lower())
entry.bind("<KeyRelease>", on_key)

# 自动搜索演示
def auto_search(n=4):
    if n > 0:
        entry.delete(0, "end")
        entry.insert(0, f"{n}...")
        root.after(1000, auto_search, n - 1)
    else:
        entry.delete(0, "end")
        entry.insert(0, "笔记")
        entry.config(fg="#222")
        do_search("笔记")

root.after(500, auto_search)
root.mainloop()
