#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""QuickNote 文件树搜索高亮最小复现测试 — 自动版（3 秒自关）"""

import tkinter as tk
import tkinter.font as tkfont
from tkinter import ttk


def build_tree(tree):
    tree.insert("", "end", iid="L|", text="本地", open=True)
    data = {
        "L|": [
            ("笔记", True),
            ("工作", True),
            ("readme.md", False),
            ("todo.txt", False),
        ],
        "L|/笔记": [
            ("2025年总结.md", False),
            ("读书笔记.md", False),
            ("项目计划.md", False),
        ],
        "L|/工作": [
            ("周报.md", False),
            ("会议记录.md", False),
            ("需求文档.md", False),
        ],
    }
    for parent, children in data.items():
        for name, is_dir in children:
            iid = f"L|/{name}" if parent == "L|" else f"{parent}/{name}"
            tag = ("dir",) if is_dir else ()
            tree.insert(parent, "end", iid=iid,
                        text=("[" + name + "]") if is_dir else name,
                        tags=tag)
            if is_dir:
                tree.insert(iid, "end", iid=iid + "/...", text="...")


def ts_clear_highlights(tree):
    for root_iid in ("L|",):
        _ts_remove_hl_tag(tree, root_iid)
    tree.selection_set()


def _ts_remove_hl_tag(tree, parent):
    for iid in tree.get_children(parent):
        cur = list(tree.item(iid, "tags") or ())
        if "hl" in cur:
            cur.remove("hl")
            tree.item(iid, tags=tuple(cur) if cur else ())
        _ts_remove_hl_tag(tree, iid)


def ts_collect_matches(tree, parent, q, matches):
    for iid in tree.get_children(parent):
        text = tree.item(iid, "text").lower()
        if q in text:
            cur = set(tree.item(iid, "tags") or ())
            cur.add("hl")
            tree.item(iid, tags=tuple(cur))
            matches.append(iid)
        ts_collect_matches(tree, iid, q, matches)


def dump_all_tags(tree):
    """打印所有节点的 tag 状态"""
    print("\n=== 全部节点 tag ===")
    def walk(parent, depth=0):
        for iid in tree.get_children(parent):
            tags = tree.item(iid, "tags")
            text = tree.item(iid, "text")
            print(f"  {'  '*depth}{text:20s}  tags={tags}")
            walk(iid, depth + 1)
    walk("")
    print()


def auto_test():
    root = tk.Tk()
    root.withdraw()  # 隐藏主窗口，只测逻辑

    # === 主题 ===
    style = ttk.Style(root)
    try:
        import ttkbootstrap as ttkb
        style = ttkb.Style(theme="flatly")
        print("Theme: ttkbootstrap flatly")
    except ImportError:
        try:
            style.theme_use("vista")
            print("Theme: vista")
        except tk.TclError:
            pass

    # === fixed_map fix ===
    def _fixed_map(option):
        return [elm for elm in style.map("Treeview", query_opt=option)
                if elm[:2] != ("!disabled", "!selected")]
    style.map("Treeview",
              foreground=_fixed_map("foreground"),
              background=_fixed_map("background"))
    style.configure("Treeview", rowheight=24)

    for fname in ("TkDefaultFont", "TkTextFont"):
        try:
            tkfont.nametofont(fname).configure(family="Microsoft YaHei UI", size=10)
        except tk.TclError:
            pass

    # === Treeview ===
    tree = ttk.Treeview(root, show="tree", selectmode="browse")
    tree.tag_configure("dir", foreground="#4F6DF5")
    tree.tag_configure("hl", foreground="#D32F2F", font=("Microsoft YaHei UI", 9, "bold"))

    build_tree(tree)

    # === 测试搜索 ===
    print("=" * 50)
    print("搜索前 tag 状态:")
    dump_all_tags(tree)

    tests = ["笔记", "md", "周报", "工作", "xyz"]
    for q in tests:
        ts_clear_highlights(tree)
        matches = []
        ts_collect_matches(tree, "L|", q, matches)
        print(f"\n搜索 '{q}' → 匹配 {len(matches)} 个: {matches}")
        for m in matches:
            tags = tree.item(m, "tags")
            text = tree.item(m, "text")
            has_hl = "hl" in (tags or ())
            print(f"  {m:30s}  text={text!r:20s}  has_hl={has_hl}  tags={tags}")
        dump_all_tags(tree)

    root.destroy()
    print("=" * 50)
    print("测试完成 - 如果 has_hl=True 则逻辑正确; 否则搜索匹配逻辑有 bug")


if __name__ == "__main__":
    auto_test()
