#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
QuickNote - 速记工具
本地/WebDAV 双栈文件树 + 多标签纯文本编辑 + minipad2 式快速追加 + 全局摘录热键
配置: exe/脚本同目录 quicknote_config.json
自测: python quicknote.py --selftest   (无 GUI 逻辑测试)
      python quicknote.py --smoke      (GUI 初始化冒烟, 1 秒后自动关闭)
"""

import ast
import json
import math
import operator
import os
import subprocess
import sys
import threading
import time
import tkinter as tk
import tkinter.font as tkfont
from datetime import datetime, timedelta
from tkinter import filedialog, messagebox, simpledialog, ttk
from urllib.parse import quote, unquote
from xml.etree import ElementTree as ET

APP_NAME = "QuickNote"
CONFIG_DIR = "data"
CONFIG_FILE = "quicknote_config.json"
IMG_CACHE_DIR_NAME = "img_cache"
MUTEX_NAME = "Global\\QuickNote_SingleInstance_v1"


def register_md_association():
    """注册 .md 文件关联到 QuickNote（写入 HKCU，无需管理员权限）"""
    if not IS_WINDOWS:
        print("仅支持 Windows")
        return
    exe = os.path.abspath(sys.executable if not getattr(sys, "frozen", False)
                          else sys.executable)
    exe_dir = os.path.dirname(exe)
    if not exe.lower().endswith("quicknote.exe"):
        # 源码运行时提示打包后再注册
        candidate = os.path.join(exe_dir, "QuickNote.exe")
        if os.path.exists(candidate):
            exe = candidate
        else:
            print("源码运行时无法注册文件关联，请打包后运行: --register-md")
            return
    import winreg
    icon = exe + ",0"
    try:
        # .md → QuickNote.md
        with winreg.CreateKey(winreg.HKEY_CURRENT_USER,
                              r"Software\Classes\.md") as k:
            winreg.SetValueEx(k, "", 0, winreg.REG_SZ, "QuickNote.md")
        # QuickNote.md 类型
        with winreg.CreateKey(winreg.HKEY_CURRENT_USER,
                              r"Software\Classes\QuickNote.md") as k:
            winreg.SetValueEx(k, "", 0, winreg.REG_SZ, "Markdown 文档")
        with winreg.CreateKey(winreg.HKEY_CURRENT_USER,
                              r"Software\Classes\QuickNote.md\DefaultIcon") as k:
            winreg.SetValueEx(k, "", 0, winreg.REG_SZ, icon)
        with winreg.CreateKey(winreg.HKEY_CURRENT_USER,
                              r"Software\Classes\QuickNote.md\shell\open\command") as k:
            winreg.SetValueEx(k, "", 0, winreg.REG_SZ,
                              f'"{exe}" "%1"')
        print(f"已注册 .md 文件关联 → {exe}")
    except Exception as e:
        print(f"注册失败: {e}")


def unregister_md_association():
    """取消 .md 文件关联"""
    if not IS_WINDOWS:
        return
    import winreg
    try:
        winreg.DeleteKey(winreg.HKEY_CURRENT_USER,
                         r"Software\Classes\QuickNote.md\shell\open\command")
        winreg.DeleteKey(winreg.HKEY_CURRENT_USER,
                         r"Software\Classes\QuickNote.md\shell\open")
        winreg.DeleteKey(winreg.HKEY_CURRENT_USER,
                         r"Software\Classes\QuickNote.md\shell")
        winreg.DeleteKey(winreg.HKEY_CURRENT_USER,
                         r"Software\Classes\QuickNote.md\DefaultIcon")
        winreg.DeleteKey(winreg.HKEY_CURRENT_USER,
                         r"Software\Classes\QuickNote.md")
        # 恢复 .md 为默认（删除 QuickNote 关联）
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER,
                            r"Software\Classes\.md") as k:
            val, _ = winreg.QueryValueEx(k, "")
            if val == "QuickNote.md":
                winreg.DeleteValue(k, "")
        print("已取消 .md 文件关联")
    except FileNotFoundError:
        print("未找到注册项，可能未关联")
    except Exception as e:
        print(f"取消失败: {e}")

DEFAULT_TEMPLATE = "────────── %date% %time% ──────────\n%content%%meta%"
DEFAULT_HOTKEY = "ctrl+alt+q"

BROWSER_PROCS = {
    "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe",
    "vivaldi.exe", "360chrome.exe", "360se.exe", "qqbrowser.exe",
    "sogouexplorer.exe", "arc.exe", "thorium.exe", "centbrowser.exe",
}

IS_WINDOWS = sys.platform.startswith("win")
HAS_WIN32 = False
if IS_WINDOWS:
    import ctypes
    from ctypes import wintypes

    # 高 DPI 适配（4K 屏等）
    try:
        ctypes.windll.shcore.SetProcessDpiAwareness(1)
    except Exception:
        try:
            ctypes.windll.user32.SetProcessDPIAware()
        except Exception:
            pass

    try:
        import win32api
        import win32clipboard
        import win32gui
        import win32process
        HAS_WIN32 = True
    except ImportError:
        pass

    WM_HOTKEY = 0x0312
    WM_QUIT = 0x0012
    CF_UNICODETEXT = 13
    PROCESS_QUERY_LIMITED_INFORMATION = 0x1000


def app_dir():
    if getattr(sys, "frozen", False):
        return os.path.dirname(sys.executable)
    return os.path.dirname(os.path.abspath(__file__))


def data_dir():
    """配置与缓存统一放 data/ 子目录，不存在自动创建"""
    d = os.path.join(app_dir(), CONFIG_DIR)
    os.makedirs(d, exist_ok=True)
    return d


def resource_path(name):
    """打包后从 _MEIPASS 读内嵌资源，开发时从脚本目录读"""
    if getattr(sys, "frozen", False):
        return os.path.join(sys._MEIPASS, name)
    return os.path.join(app_dir(), name)


CONFIG_PATH = os.path.join(data_dir(), CONFIG_FILE)
IMG_CACHE_DIR = os.path.join(data_dir(), IMG_CACHE_DIR_NAME)
SCRATCH_KEY = "scratch|__scratch__"
SCRATCH_PATH = os.path.join(data_dir(), "__scratch.md")
OPEN_QUEUE = os.path.join(data_dir(), "_open_queue.txt")

# ---------------------------------------------------------------- 安全数学求值

# AST 白名单：只允许基本的数学运算符
_MATH_ALLOWED_NODES = (ast.Expression, ast.BinOp, ast.UnaryOp, ast.Constant,
                       ast.Add, ast.Sub, ast.Mult, ast.Div, ast.Mod, ast.Pow,
                       ast.USub, ast.UAdd, ast.Call, ast.Name, ast.Load)
_MATH_OPERATORS = {
    ast.Add: operator.add, ast.Sub: operator.sub,
    ast.Mult: operator.mul, ast.Div: operator.truediv,
    ast.Mod: operator.mod, ast.Pow: operator.pow,
    ast.USub: operator.neg, ast.UAdd: operator.pos,
}
_MATH_FUNCTIONS = {
    "sqrt": math.sqrt, "pow": math.pow,
    "sin": math.sin, "cos": math.cos, "tan": math.tan,
    "asin": math.asin, "acos": math.acos, "atan": math.atan,
    "log": math.log, "log10": math.log10, "log2": math.log2,
    "exp": math.exp,
    "ceil": math.ceil, "floor": math.floor,
    "abs": abs, "round": round, "min": min, "max": max,
    "int": int, "float": float,
}
_MATH_CONSTANTS = {
    "pi": math.pi, "e": math.e, "tau": math.tau,
    "inf": math.inf, "nan": math.nan,
}

# 草稿计算最近一次结果，用于 ans 变量
_last_ans = None


def _safe_eval(expr, context=None):
    """安全求值数学表达式。支持基本运算+函数+常数。context 可选变量字典（如 {"ans": 42}）。"""
    try:
        tree = ast.parse(expr.strip(), mode="eval")
    except SyntaxError:
        raise ValueError("语法错误")
    for node in ast.walk(tree):
        if not isinstance(node, _MATH_ALLOWED_NODES):
            raise ValueError(f"不支持的语法: {type(node).__name__}")
    return _eval_node(tree.body, context)


def _eval_node(node, context=None):
    if context is None:
        context = {}
    if isinstance(node, ast.Constant):
        if isinstance(node.value, (int, float)):
            return node.value
        raise ValueError(f"不支持的常量: {node.value}")
    if isinstance(node, ast.Name):
        if node.id in context:
            return context[node.id]
        c = _MATH_CONSTANTS.get(node.id)
        if c is not None:
            return c
        raise ValueError(f"未知名称: {node.id}")
    if isinstance(node, ast.Call):
        func = _MATH_FUNCTIONS.get(node.func.id)
        if func is None:
            raise ValueError(f"未知函数: {node.func.id}")
        args = [_eval_node(a, context) for a in node.args]
        return func(*args)
    if isinstance(node, ast.BinOp):
        op = _MATH_OPERATORS.get(type(node.op))
        if op is None:
            raise ValueError(f"不支持的运算符: {type(node.op).__name__}")
        left, right = _eval_node(node.left, context), _eval_node(node.right, context)
        if isinstance(node.op, ast.Div) and right == 0:
            raise ValueError("除零")
        return op(left, right)
    if isinstance(node, ast.UnaryOp):
        op = _MATH_OPERATORS.get(type(node.op))
        if op is None:
            raise ValueError(f"不支持的单目运算符: {type(node.op).__name__}")
        return op(_eval_node(node.operand, context))
    raise ValueError(f"不支持的节点: {type(node).__name__}")


# ---------------------------------------------------------------- 配置

class Config:
    DEFAULTS = {
        "local_root": "",
        "webdav": {"url": "", "user": "", "password": "", "root": ""},
        "append_targets": [],
        "append_target": {"type": "", "path": ""},
        "template": DEFAULT_TEMPLATE,
        "hotkey": DEFAULT_HOTKEY,
        "wake_hotkey": "ctrl+alt+f1",
        "preview_hotkey": "ctrl+p",
        "float_hotkey": "ctrl+shift+t",  # 主窗口置顶悬浮快捷键
        "toast_append": True,
        "autostart": False,
        "preview_w": 540,
        "preview_h": 700,
        "register_md": False,
        "word_wrap": True,       # True="按单词换行", False="按实际行显示(不换行)"
        "md_autocomplete": True, # Markdown 自动补全（成对符号+列表延续）
        "draft_calc": True,      # 草稿行内计算（= 前缀表达式求值）
        "tree_position": "left", # 文件树位置: "left"=左侧, "right"=右侧
        "float_alpha": 0.88,    # 悬浮模式透明度: 0.1 ~ 1.0
        "temp_ttl_days": 7,    # 临时标签缓存保留天数: 1-30
        "temp_cache": {},      # {filename: {"saved": "YYYY-MM-DD HH:MM"}}
    }

    def __init__(self, data=None):
        d = dict(self.DEFAULTS)
        d["webdav"] = dict(self.DEFAULTS["webdav"])
        d["append_target"] = dict(self.DEFAULTS["append_target"])
        d["append_targets"] = []
        if data:
            for k, v in data.items():
                if k == "append_dir":
                    continue  # v1.0 字段废弃，追加目录概念已移除
                if isinstance(v, dict) and isinstance(d.get(k), dict):
                    dd = dict(d[k]); dd.update(v); d[k] = dd
                else:
                    d[k] = v
        if not isinstance(d.get("append_targets"), list):
            d["append_targets"] = []
        self.data = d

    @classmethod
    def load(cls):
        try:
            with open(CONFIG_PATH, "r", encoding="utf-8") as f:
                return cls(json.load(f))
        except Exception:
            return cls()

    def save(self):
        with open(CONFIG_PATH, "w", encoding="utf-8") as f:
            json.dump(self.data, f, ensure_ascii=False, indent=2)

    def is_configured(self):
        return bool(self.data.get("local_root"))

    def __getattr__(self, name):
        try:
            return self.data[name]
        except KeyError:
            raise AttributeError(name)


# ---------------------------------------------------------------- 后端

class BackendError(Exception):
    pass


class LocalBackend:
    KIND = "local"

    def __init__(self, root):
        self.root = os.path.abspath(root)
        os.makedirs(self.root, exist_ok=True)

    def _abs(self, rel):
        p = os.path.abspath(os.path.join(self.root, rel))
        if not p.startswith(self.root):
            raise BackendError("路径越界")
        return p

    def list_dir(self, rel):
        out = []
        try:
            for name in os.listdir(self._abs(rel or ".")):
                full = os.path.join(self._abs(rel or "."), name)
                try:
                    is_d = os.path.isdir(full)
                except OSError:
                    is_d = False
                out.append((name, is_d))
        except (FileNotFoundError, PermissionError, OSError):
            pass
        return out

    def read(self, rel):
        try:
            with open(self._abs(rel), "r", encoding="utf-8") as f:
                return f.read()
        except FileNotFoundError:
            raise BackendError("文件不存在")
        except UnicodeDecodeError:
            with open(self._abs(rel), "r", encoding="utf-8", errors="replace") as f:
                return f.read()

    def write(self, rel, content):
        p = self._abs(rel)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, "w", encoding="utf-8") as f:
            f.write(content)

    def append(self, rel, text):
        p = self._abs(rel)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, "a", encoding="utf-8") as f:
            f.write(text)

    def delete(self, rel):
        p = self._abs(rel)
        if os.path.isdir(p):
            import shutil
            shutil.rmtree(p)
        else:
            os.remove(p)

    def rename(self, old, new):
        os.rename(self._abs(old), self._abs(new))

    def mkdir(self, rel):
        os.makedirs(self._abs(rel), exist_ok=True)


class WebDavBackend:
    KIND = "webdav"

    def __init__(self, url, user, password, root):
        import requests  # 懒加载：仅 WebDAV 用户需要，省 ~900ms 启动时间
        if not url:
            raise BackendError("WebDAV 地址为空")
        self.base = url.rstrip("/")
        self.root = "/" + (root or "").strip("/") if root else ""
        self.session = requests.Session()
        if user:
            self.session.auth = (user, password)
        self.session.headers["User-Agent"] = "QuickNote/1.0"
        self.timeout = 15

    def _url(self, rel):
        path = self.root + "/" + (rel or "").strip("/")
        return self.base + quote(path, safe="/@:._-()~!$&'()*+,;= ")

    def _check(self, r, ok=(200, 201, 204, 207)):
        if r.status_code not in ok:
            raise BackendError(f"HTTP {r.status_code}")

    def list_dir(self, rel):
        body = ('<?xml version="1.0" encoding="utf-8"?>'
                '<propfind xmlns="DAV:"><prop>'
                "<displayname/><resourcetype/></prop></propfind>")
        try:
            r = self.session.request("PROPFIND", self._url(rel),
                                     headers={"Depth": "1",
                                              "Content-Type": "application/xml"},
                                     data=body.encode("utf-8"),
                                     timeout=self.timeout)
        except requests.RequestException as e:
            raise BackendError(f"连接失败: {e}")
        self._check(r, ok=(207,))
        try:
            root_el = ET.fromstring(r.content)
        except ET.ParseError:
            raise BackendError("PROPFIND 响应解析失败")
        out = []
        prefix = self.root + "/" + (rel or "").strip("/")
        if rel:
            prefix = prefix.rstrip("/")
        for resp in root_el.iter("{DAV:}response"):
            href = resp.find("{DAV:}href")
            if href is None or not href.text:
                continue
            path = unquote(href.text).rstrip("/")
            if path.rstrip("/") == prefix.rstrip("/"):
                continue  # 自身
            name = path[len(prefix):].strip("/")
            if not name or "/" in name:
                continue
            is_dir = resp.find(".//{DAV:}collection") is not None
            out.append((name, is_dir))
        return out

    def read(self, rel):
        try:
            r = self.session.get(self._url(rel), timeout=self.timeout)
        except requests.RequestException as e:
            raise BackendError(f"连接失败: {e}")
        if r.status_code == 404:
            raise BackendError("文件不存在")
        self._check(r)
        return r.content.decode("utf-8", errors="replace")

    def write(self, rel, content):
        try:
            r = self.session.put(self._url(rel),
                                 data=content.encode("utf-8"),
                                 timeout=self.timeout)
        except requests.RequestException as e:
            raise BackendError(f"连接失败: {e}")
        self._check(r)

    def append(self, rel, text):
        try:
            old = self.read(rel)
        except BackendError:
            old = ""
        self.write(rel, old + text)

    def delete(self, rel):
        try:
            r = self.session.delete(self._url(rel), timeout=self.timeout)
        except requests.RequestException as e:
            raise BackendError(f"连接失败: {e}")
        self._check(r, ok=(200, 204))

    def rename(self, old, new):
        try:
            r = self.session.request("MOVE", self._url(old),
                                     headers={"Destination": self._url(new),
                                              "Overwrite": "T"},
                                     timeout=self.timeout)
        except requests.RequestException as e:
            raise BackendError(f"连接失败: {e}")
        self._check(r, ok=(200, 201, 204))

    def mkdir(self, rel):
        try:
            r = self.session.request("MKCOL", self._url(rel),
                                     timeout=self.timeout)
        except requests.RequestException as e:
            raise BackendError(f"连接失败: {e}")
        self._check(r, ok=(200, 201, 204))


# ---------------------------------------------------------------- 摘录（全局热键）

HOTKEY_MODS = {
    "ctrl": 0x0002, "alt": 0x0001, "shift": 0x0004, "win": 0x0008,
}
HOTKEY_KEYS = {
    "space": 0x20, "tab": 0x09, "enter": 0x0D, "esc": 0x1B,
    "insert": 0x2D, "delete": 0x2E, "home": 0x24, "end": 0x23,
    "pageup": 0x21, "pagedown": 0x22,
}


def parse_hotkey(s):
    """'ctrl+alt+q' -> (mods, vk); 无法解析返回 (None, None)"""
    if not s:
        return None, None
    mods, key = 0, None
    for p in [x.strip().lower() for x in s.split("+") if x.strip()]:
        if p in HOTKEY_MODS:
            mods |= HOTKEY_MODS[p]
        elif len(p) == 1 and p.isprintable():
            key = ord(p.upper())
        elif p.startswith("f") and p[1:].isdigit() and 1 <= int(p[1:]) <= 12:
            key = 0x6F + int(p[1:])
        elif p in HOTKEY_KEYS:
            key = HOTKEY_KEYS[p]
    if key is None:
        return None, None
    return mods, key


def tk_hotkey_seq(s):
    """'ctrl+alt+q' -> '<Control-Alt-q>'（tk 事件序列）
    含 Shift 时字母键必须大写（tk keysym 匹配区分大小写）"""
    if not s:
        return None
    mods, key = [], ""
    for p in [x.strip().lower() for x in s.split("+") if x.strip()]:
        if p == "ctrl":
            mods.append("Control")
        elif p == "alt":
            mods.append("Alt")
        elif p == "shift":
            mods.append("Shift")
        elif p == "win":
            mods.append("Mod2")
        elif p:
            key = p
    if not key:
        return None
    special = {"space": "space", "tab": "Tab", "enter": "Return",
               "esc": "Escape", "insert": "Insert", "delete": "Delete",
               "home": "Home", "end": "End", "pageup": "Prior",
               "pagedown": "Next"}
    if key in special:
        tkkey = special[key]
    elif key.startswith("f") and key[1:].isdigit():
        tkkey = key.upper()
    elif len(key) == 1:
        # Shift 修饰时 keysym 必须大写才能匹配
        tkkey = key.upper() if "Shift" in mods else key
    else:
        tkkey = key
    return "<" + "-".join(mods + [tkkey]) + ">"


class HotkeyEntry(tk.Entry):
    """热键录入框：聚焦后按下组合键即录入（如 Ctrl+Alt+Q）；退格清空；
    get_reserved 返回被占用组合（如 ctrl+s/另一个热键），冲突拒绝并提示"""

    CAPTURE_IGNORE = {"Shift_L", "Shift_R", "Control_L", "Control_R",
                      "Alt_L", "Alt_R", "Win_L", "Win_R",
                      "Tab", "Return", "Escape", "Caps_Lock"}

    def _capture(self, e):
        if e.keysym == "BackSpace":
            self.delete(0, "end")
            return "break"
        if e.keysym in self.CAPTURE_IGNORE:
            return "break"
        mods = []
        if e.state & 0x0004:
            mods.append("ctrl")
        if e.state & 0x20000:
            mods.append("alt")
        if e.state & 0x0001:
            mods.append("shift")
        key = e.keysym.lower()
        if key.startswith("f") and key[1:].isdigit():
            pass
        elif len(key) == 1 and key.isalnum():
            pass
        elif key in ("space", "tab", "return", "escape", "insert",
                     "delete", "home", "end", "prior", "next"):
            key = {"return": "enter", "escape": "esc",
                   "prior": "pageup", "next": "pagedown"}[key]
        else:
            return "break"
        if not mods:
            return "break"      # 单键无修饰不录（防误触）
        val = "+".join(mods + [key])
        reserved = self.get_reserved() if self.get_reserved else set()
        if val in reserved:
            messagebox.showwarning(
                "快捷键冲突",
                f"「{val}」已被占用（保存/关闭/另一个热键），"
                "请换一个组合", parent=self.winfo_toplevel())
            return "break"
        self.delete(0, "end")
        self.insert(0, val)
        return "break"

    def __init__(self, master, get_reserved=None, **kw):
        super().__init__(master, **kw)
        self.get_reserved = get_reserved
        self.bind("<KeyPress>", self._capture)


def get_process_name(hwnd):
    if not HAS_WIN32:
        return ""
    try:
        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        h = win32api.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION,
                                 False, pid)
        try:
            return os.path.basename(win32process.GetModuleFileNameEx(h, 0))
        finally:
            win32api.CloseHandle(h)
    except Exception:
        return ""




class HotkeyThread(threading.Thread):
    def __init__(self, hotkey_str, callback, hotkey_id=100):
        super().__init__(daemon=True)
        self.hotkey_str = hotkey_str
        self.callback = callback
        self._tid = None
        self._id = hotkey_id

    def run(self):
        if not IS_WINDOWS:
            return
        mods, vk = parse_hotkey(self.hotkey_str)
        if vk is None:
            return
        try:
            import pythoncom
            pythoncom.CoInitialize()   # UIA 在本线程使用需要 COM
        except Exception:
            pass
        u32 = ctypes.windll.user32
        self._tid = ctypes.windll.kernel32.GetCurrentThreadId()
        if not u32.RegisterHotKey(None, self._id, mods, vk):
            return
        msg = wintypes.MSG()
        while u32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
            if msg.message == WM_HOTKEY:
                try:
                    self.callback()
                except Exception:
                    pass
        u32.UnregisterHotKey(None, self._id)

    def stop(self):
        if self._tid:
            try:
                ctypes.windll.user32.PostThreadMessageW(
                    self._tid, WM_QUIT, 0, 0)
            except Exception:
                pass


# ---------------------------------------------------------------- 模板

def render_note(template, content, source="", title="", url=""):
    now = datetime.now()
    meta = ""
    if source:
        meta = "> 来自 " + source
        if title:
            meta += " | " + title
        meta += "\n"
        if url:
            meta += "> " + url + "\n"
    out = template or DEFAULT_TEMPLATE
    out = out.replace("%datetime%", now.strftime("%Y-%m-%d %H:%M:%S"))
    out = out.replace("%date%", now.strftime("%Y-%m-%d"))
    out = out.replace("%time%", now.strftime("%H:%M:%S"))
    out = out.replace("%meta%", meta)
    out = out.replace("%source%", source or "")
    out = out.replace("%title%", title or "")
    out = out.replace("%url%", url or "")
    out = out.replace("%content%", content)
    if not out.endswith("\n"):
        out += "\n"
    return out


# ---------------------------------------------------------------- 单实例检测

def check_single_instance():
    """Windows 命名 Mutex 单实例检测。
    返回 (is_first, mutex_handle)：
    - is_first=True   → 首个实例，正常启动（需在进程退出前保持 mutex_handle 存活）
    - is_first=False  → 已有实例在运行，调用方应找到已有窗口提至前台后退出
    """
    if not IS_WINDOWS:
        return True, None
    ERROR_ALREADY_EXISTS = 183
    kernel32 = ctypes.windll.kernel32
    kernel32.CreateMutexW.argtypes = [wintypes.LPCVOID, wintypes.BOOL, wintypes.LPCWSTR]
    kernel32.CreateMutexW.restype = wintypes.HANDLE
    h = kernel32.CreateMutexW(None, False, MUTEX_NAME)
    if h and kernel32.GetLastError() == ERROR_ALREADY_EXISTS:
        if h:
            kernel32.CloseHandle(h)
        return False, None
    return True, h


def bring_existing_to_front():
    """找到已有的 QuickNote 窗口并提至前台（含托盘恢复）"""
    if not HAS_WIN32:
        return
    try:
        hwnd = win32gui.FindWindow(None, APP_NAME)
        if hwnd:
            SW_RESTORE = 9
            if win32gui.IsIconic(hwnd):
                ctypes.windll.user32.ShowWindow(hwnd, SW_RESTORE)
            ctypes.windll.user32.SetForegroundWindow(hwnd)
            _force_foreground(hwnd)
    except Exception:
        pass


def _force_foreground(hwnd):
    """AttachThreadInput 绕过前台窗口限制"""
    try:
        fg = ctypes.windll.user32.GetForegroundWindow()
        cur_tid = ctypes.windll.kernel32.GetCurrentThreadId()
        fg_tid = ctypes.windll.user32.GetWindowThreadProcessId(fg, None)
        ATTACH = 0x00000002
        if fg_tid != cur_tid:
            ctypes.windll.user32.AttachThreadInput(cur_tid, fg_tid, True)
        ctypes.windll.user32.SetForegroundWindow(hwnd)
        ctypes.windll.user32.BringWindowToTop(hwnd)
        if fg_tid != cur_tid:
            ctypes.windll.user32.AttachThreadInput(cur_tid, fg_tid, False)
    except Exception:
        pass


# ---------------------------------------------------------------- Toast

def _toast(parent, msg, duration=3000):
    """右下角非阻塞提示弹窗"""
    toast = tk.Toplevel(parent)
    toast.overrideredirect(True)
    toast.attributes("-topmost", True)
    label = tk.Label(toast, text=msg, font=("Microsoft YaHei UI", 10),
                     bg="#333", fg="#fff", padx=20, pady=10,
                     relief="flat", bd=0)
    label.pack()
    toast.update_idletasks()
    sw = parent.winfo_screenwidth()
    sh = parent.winfo_screenheight()
    w = toast.winfo_width()
    h = toast.winfo_height()
    x = sw - w - 30
    y = sh - h - 60
    toast.geometry(f"+{x}+{y}")
    parent.after(duration, toast.destroy)


def _ensure_focus(win, delay_ms=60):
    """强制窗口获取键盘焦点（非置顶）。lift + focus_force + 延迟重试
    应对 Windows 下 tkinter Toplevel 创建后焦点未转移的问题。"""
    try:
        win.lift()
        win.focus_force()
        # 延迟重试：Windows 焦点竞争可能先到别的窗口
        win.after(delay_ms, lambda: (
            win.lift(),
            win.focus_set()
        ) if win.winfo_exists() else None)
    except Exception:
        pass


def _clamp_window(win, w=None, h=None, x=None, y=None, margin=40):
    """将窗口定位到屏幕可见区域内，不超出边界。
    w/h 未指定时使用 win 当前尺寸，x/y 未指定时使用当前位置
    返回最终使用的 (x, y, w, h)"""
    win.update_idletasks()
    sw = win.winfo_screenwidth()
    sh = win.winfo_screenheight()
    w = w or win.winfo_width()
    h = h or win.winfo_height()
    if x is None:
        x = win.winfo_x()
    if y is None:
        y = win.winfo_y()
    # 留 margin 像素边距，确保窗口不贴屏边（标题栏可拖拽）
    x = max(margin, min(x, sw - w - margin))
    y = max(margin, min(y, sh - h - margin))
    return x, y, w, h


# ---------------------------------------------------------------- 快捷追加弹窗

class QuickAppendDialog(tk.Toplevel):
    """全局热键呼出的快捷追加窗口：预填选中文本（可编辑），确认后追加"""

    def __init__(self, app, preset_text="", source="", title="", url=""):
        super().__init__(app)
        self.app = app
        self.source = source
        self.title_text = title
        self.url = url
        self.title("快捷追加")
        self.attributes("-topmost", True)
        self.resizable(True, True)
        ui_font = app._dialog_font  # 缓存复用：省 Font 构造 ~5-15ms

        # ── 来源行 ──
        src_frame = ttk.Frame(self, padding=6)
        src_frame.pack(fill="x")
        if source:
            raw = f"来源: {source}" + (f" | {title}" if title else "")
            if len(raw) > 90:
                raw = raw[:87] + "..."
            src = raw
        else:
            src = "未获取到选中文本（可手动粘贴/输入）"
        ttk.Label(src_frame, text=src, font=ui_font, foreground="#555").pack(
            anchor="w")
        if url:
            # 超长 URL 截断防止窗口过宽
            display_url = url if len(url) <= 80 else url[:77] + "..."
            ttk.Label(src_frame, text=display_url, foreground="#3B82F6").pack(anchor="w")

        # ── 编辑区 ──
        text_frame = ttk.Frame(self, padding=(6, 0, 6, 6))
        text_frame.pack(fill="both", expand=True)
        self.text = tk.Text(text_frame, width=64, height=9, font=ui_font,
                            wrap="word", padx=8, pady=6)
        vsb = ttk.Scrollbar(text_frame, orient="vertical", command=self.text.yview)
        ln = LineNumberBar(text_frame, self.text, font=app._mono)
        self.text.configure(yscrollcommand=lambda *a: (vsb.set(*a), ln.redraw()))
        ln.grid(row=0, column=0, sticky="ns")
        self.text.grid(row=0, column=1, sticky="nsew")
        vsb.grid(row=0, column=2, sticky="ns")
        text_frame.rowconfigure(0, weight=1)
        text_frame.columnconfigure(1, weight=1)
        if preset_text:
            self.text.insert("1.0", preset_text)
        self.text.focus_set()

        # ── 底部操作栏 ──
        bar = ttk.Frame(self, padding=6)
        bar.pack(fill="x")
        ttk.Label(bar, text="追加到:", font=ui_font).pack(side="left", padx=(0, 4))
        self.target_box = ttk.Combobox(bar, state="readonly", width=28, font=ui_font)
        self.target_box.pack(side="left", padx=(0, 8))
        self._target_map = {}
        values = []
        for t in app.cfg.append_targets:
            label = ("[WD] " if t.get("type") == "webdav" else "") \
                + t.get("path", "").replace("\\", "/").split("/")[-1]
            self._target_map[label] = (t.get("type"), t.get("path"))
            values.append(label)
        self.target_box["values"] = values
        at = app.cfg.append_target
        picked = None
        for label, (k, rel) in self._target_map.items():
            if k == at.get("type") and rel == at.get("path"):
                picked = label; break
        if not picked and values:
            picked = values[0]
        if picked:
            self.target_box.set(picked)

        ttk.Button(bar, text="追加 (Ctrl+Enter)",
                   command=self.do_append, width=16).pack(side="right", padx=4)
        ttk.Button(bar, text="取消 (Esc)",
                   command=self.destroy, width=8).pack(side="right")
        ttk.Button(bar, text="主窗口", command=lambda: (
            app.deiconify(), _ensure_focus(app))).pack(side="right", padx=4)
        ttk.Button(bar, text="搜索", command=app.tree_search_popup).pack(
            side="right", padx=4)

        if not values:
            ttk.Label(self, anchor="w", foreground="#aa0000", font=ui_font,
                     text="尚无追加目标：文件树右键 → 设为追加目标").pack(
            fill="x", padx=6, pady=6)

        self.bind("<Escape>", lambda e: self.destroy())
        self.bind("<Control-Return>", lambda e: self.do_append())
        self.bind("<F2>", lambda e: (app.deiconify(), _ensure_focus(app)))
        self.bind("<F3>", lambda e: app.tree_search_popup())
        self.protocol("WM_DELETE_WINDOW", self.destroy)
        # 定位在鼠标附近（不调 update_idletasks 省 30-80ms，固定偏移近似居中）
        mx, my = app.winfo_pointerxy()
        x, y, _, _ = _clamp_window(self, x=max(mx - 300, 0), y=max(my - 230, 0))
        self.geometry(f"+{x}+{y}")
        # topmost 已保证前台，不再调 _ensure_focus（省 5-15ms + 内部 after(60)）
        self.text.focus_set()
        # 120ms 后确保持久聚焦（覆盖 tk 内部焦点分配）
        self.after(120, lambda: self.text.focus_set() if self.text.winfo_exists() else None)

    def do_append(self):
        content = self.text.get("1.0", "end-1c").strip()
        if not content:
            self.destroy()
            return
        target = self._target_map.get(self.target_box.get())
        if not target:
            messagebox.showwarning("快捷追加",
                                   "未选择追加目标", parent=self)
            return
        note = render_note(self.app.cfg.template, content,
                           self.source, self.title_text, self.url)
        try:
            self.app.append_text(target, note)
        except Exception as e:
            messagebox.showerror("快捷追加", f"追加失败: {e}", parent=self)
            return
        # 记住本次目标
        self.app.cfg.data["append_target"] = {
            "type": target[0], "path": target[1]}
        try:
            self.app.cfg.save()
        except Exception:
            pass
        self.app.set_status(f"已追加 → {target[1].split('/')[-1]}")
        # 如果目标文件在主窗口已打开，自动刷新其内容
        self.app._reload_matching_tab(
            "W" if target[0] == "webdav" else "L", target[1])
        if self.app.cfg.toast_append:
            _toast(self.app, f"已追加到 {target[1].split('/')[-1]}")
        self.destroy()


# ---------------------------------------------------------------- 行号栏

class LineNumberBar(tk.Canvas):
    """Text 左侧行号列，跟随滚动与内容变更刷新"""

    def __init__(self, master, text, font=None, **kw):
        super().__init__(master, width=44, highlightthickness=0,
                         bg="#f3f3f3", **kw)
        self.text = text
        self._font = font if font else tkfont.Font(family="Consolas", size=10)
        text.bind("<KeyRelease>", self._schedule, add="+")
        text.bind("<ButtonRelease-1>", self._schedule, add="+")
        text.bind("<MouseWheel>", self._schedule, add="+")
        text.bind("<Configure>", self._schedule, add="+")

    def _schedule(self, event=None):
        self.after_idle(self.redraw)

    def redraw(self, event=None):
        self.delete("all")
        i = self.text.index("@0,0")
        while True:
            dline = self.text.dlineinfo(i)
            if dline is None:
                break
            y = dline[1]
            linenum = str(i).split(".")[0]
            self.create_text(40, y, anchor="ne", text=linenum,
                             fill="#999999", font=self._font)
            i = self.text.index(f"{i}+1line")


def strip_frontmatter(text):
    """剥离 Jekyll 风格 YAML frontmatter（--- 包裹段），返回 (正文, meta)。
    meta 仅取简单 key: value（title/url/date/tags 等）。"""
    lines = text.split("\n")
    if not lines or lines[0].strip() != "---":
        return text, {}
    for i in range(1, min(len(lines), 80)):
        if lines[i].strip() in ("---", "..."):
            meta = {}
            for ln in lines[1:i]:
                k, sep, v = ln.partition(":")
                if sep and k.strip():
                    meta[k.strip()] = v.strip()
            return "\n".join(lines[i + 1:]), meta
    return text, {}


# ---------------------------------------------------------------- Markdown 预览窗



class BrowserPreview:
    """在 Edge --app 纯净窗口中预览 Markdown，防抖跟随编辑刷新。
    浏览器只打开一次，后续渲染只写文件；HTML 内 JS 自动检测变化并刷新。"""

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
            img_pat = r"""(<img[^>]+src=["'])(?!https?://|file:)([^"']+)"""
            def _abs(m):
                return m.group(1) + "file:///" + os.path.join(
                    base, m.group(2)).replace("\\", "/")
            html = re.sub(img_pat, _abs, html)
        html = self._rewrite_remote_imgs(html)
        html = self._meta_html(meta) + html
        html = (
            "<!DOCTYPE html><html><head><meta charset='utf-8'>"
            f"<title>{self.st.name}</title>"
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
            "</style></head><body>" + html
            + "<script>var _v='';setInterval(function(){"
            "var x=new XMLHttpRequest();"
            "x.open('GET',location.href+'?t='+Date.now(),false);"
            "try{x.send()}catch(e){}"
            "var v=x.responseText.length;"
            "if(_v&&v!==_v)location.reload();_v=v},1200)"
            "</script></body></html>")
        try:
            with open(self._path, "w", encoding="utf-8") as f:
                f.write(html)
        except Exception:
            return
        self._open_browser()

    def _open_browser(self):
        """只在首次打开浏览器；后续 render 只写文件，JS 自刷新。"""
        if self._browser:
            return  # 已打开，不重复操作
        self._start_browser()

    def _start_browser(self):
        url = "file:///" + self._path.replace("\\", "/")
        try:
            edge = (os.environ.get("ProgramFiles(x86)", "")
                    + "\\Microsoft\\Edge\\Application\\msedge.exe")
            cmd = edge if os.path.exists(edge) else "msedge"
            # 使用配置中的预览窗口尺寸，默认 540x700
            pw = self.app.cfg.preview_w
            ph = self.app.cfg.preview_h
            # 基于主窗口位置计算预览窗口位置（主窗口右侧，不超出屏幕）
            app = self.app
            px = app.winfo_x() + app.winfo_width() + 20
            py = app.winfo_y()
            sw = app.winfo_screenwidth()
            sh = app.winfo_screenheight()
            # 右侧放不下就放左侧
            if px + pw > sw - 20:
                px = app.winfo_x() - pw - 20
                if px < 20:
                    px = max((sw - pw) // 2, 20)
            py = max(20, min(py, sh - ph - 40))
            # STARTUPINFO 层指定位置/尺寸，绕过 Edge 内部窗口记忆
            si = subprocess.STARTUPINFO()
            si.dwX = px; si.dwY = py
            si.dwXSize = pw; si.dwYSize = ph
            si.dwFlags = 0x1 | 0x2 | 0x4  # SHOWWINDOW + POSITION + SIZE
            self._browser = subprocess.Popen(
                [cmd, "--app=" + url,
                 f"--window-position={px},{py}",
                 f"--window-size={pw},{ph}"],
                startupinfo=si)
            # 延迟强制重定位：Edge 可能覆盖初始位置，用 Win32 API 兜底
            self.app.after(800, lambda: self._force_edge_position(px, py, pw, ph))
        except FileNotFoundError:
            try:
                os.startfile(self._path)
            except Exception:
                self.app.set_status("无法打开浏览器预览")

    def _force_edge_position(self, x, y, w, h):
        """Edge 启动后 800ms 用 Win32 API 强制设定窗口位置/尺寸，
        绕过 Edge 内部窗口记忆。"""
        try:
            import ctypes
            from ctypes import windll
            hwnd = windll.user32.FindWindowW(
                "Chrome_WidgetWin_1", self.st.name)
            if not hwnd:
                # fallback: 找最近创建的 Edge app 窗口
                hwnd = windll.user32.FindWindowW(
                    "Chrome_WidgetWin_1", None)
                while hwnd:
                    # 检查标题是否匹配
                    buf = ctypes.create_unicode_buffer(512)
                    windll.user32.GetWindowTextW(hwnd, buf, 512)
                    if self.st.name in buf.value:
                        break
                    hwnd = windll.user32.GetWindow(
                        hwnd, 2)  # GW_HWNDNEXT
            if hwnd:
                SWP_NOZORDER = 0x0004
                windll.user32.SetWindowPos(
                    hwnd, 0, x, y, w, h, SWP_NOZORDER)
        except Exception:
            pass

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
        import re
        img_tag_pat = r"""<img[^>]+src=["']([^"']+)["'][^>]*>"""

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

        return re.sub(img_tag_pat, repl, html)


# ---------------------------------------------------------------- 设置对话框

class SettingsDialog(tk.Toplevel):
    def __init__(self, app):
        super().__init__(app)
        self.app = app
        self._prev_paused = app.hotkey_paused
        app.hotkey_paused = True
        self.title("QuickNote 设置")
        self.resizable(True, True)
        self.columnconfigure(0, weight=1)
        self.rowconfigure(0, weight=1)
        self.transient(app)
        self.grab_set()
        app._set_icon(self)
        _ensure_focus(self)
        cfg = app.cfg
        pad = {"padx": 8, "pady": 4}

        # ---- 标签页容器 ----
        style_nb = ttk.Style()
        style_nb.configure("Settings.TNotebook.Tab", padding=[16, 8])
        nb = ttk.Notebook(self, style="Settings.TNotebook")
        nb.grid(row=0, column=0, sticky="nsew", padx=4, pady=(4, 0))
        tab_editor = tk.Frame(nb, bg="#F0F0F0")
        tab_ui = tk.Frame(nb, bg="#F0F0F0")
        tab_hotkey = tk.Frame(nb, bg="#F0F0F0")
        tab_storage = tk.Frame(nb, bg="#F0F0F0")
        nb.add(tab_editor, text="编辑")
        nb.add(tab_ui, text="界面")
        nb.add(tab_hotkey, text="热键")
        nb.add(tab_storage, text="存储")
        for tab in (tab_editor, tab_ui, tab_hotkey, tab_storage):
            tab.columnconfigure(1, weight=1)

        # ==================== 编辑 ====================
        row = 0
        def _add_ed(label):
            nonlocal row
            tk.Label(tab_editor, text=label, anchor="w").grid(row=row, column=0, sticky="w", **pad)
            return row

        _add_ed("追加分割线模板:")
        row += 1
        self.template = tk.Text(tab_editor, width=56, height=4)
        self.template.grid(row=row, column=0, columnspan=3, **pad)
        self.template.insert("1.0", cfg.template or DEFAULT_TEMPLATE)
        row += 1
        tk.Label(tab_editor, anchor="w", justify="left", fg="#666",
                 text="%date% 日期  %time% 时间  %datetime% 日期+时间\n%meta% 来源块  %source% 来源进程名\n%title% 窗口标题  %url% 来源网址  %content% 正文内容").grid(
            row=row, column=0, columnspan=3, sticky="w", **pad)
        row += 1

        self.md_ac_var = tk.BooleanVar(value=cfg.md_autocomplete)
        self.draft_calc_var = tk.BooleanVar(value=cfg.draft_calc)
        cb_ed = tk.Frame(tab_editor)
        cb_ed.grid(row=row, column=0, columnspan=3, sticky="w", padx=8, pady=6)
        tk.Checkbutton(cb_ed, text="Markdown 自动补全（成对符号/列表延续）",
                       variable=self.md_ac_var,
                       anchor="w", bg="#F0F0F0").pack(side="left")
        tk.Checkbutton(cb_ed, text="草稿行内计算（= 前缀求值）",
                       variable=self.draft_calc_var,
                       anchor="w", bg="#F0F0F0").pack(side="left", padx=(24, 0))

        # ==================== 界面 ====================
        row = 0
        def _add_ui(label):
            nonlocal row
            tk.Label(tab_ui, text=label, anchor="w").grid(row=row, column=0, sticky="w", **pad)
            return row

        _add_ui("预览窗口大小:")
        size_frame = tk.Frame(tab_ui)
        size_frame.grid(row=row, column=1, sticky="w", **pad)
        self.preview_w = tk.Entry(size_frame, width=6)
        self.preview_w.pack(side="left")
        self.preview_w.insert(0, str(cfg.preview_w))
        tk.Label(size_frame, text=" × ", bg="#F0F0F0").pack(side="left")
        self.preview_h = tk.Entry(size_frame, width=6)
        self.preview_h.pack(side="left")
        self.preview_h.insert(0, str(cfg.preview_h))
        tk.Label(size_frame, text=" px", bg="#F0F0F0").pack(side="left")
        tk.Label(tab_ui, anchor="w", justify="left", fg="#666",
                 text="Markdown 预览浏览器的窗口大小（宽 × 高）").grid(
            row=row, column=1, sticky="se", **pad)
        row += 1

        _add_ui("悬浮透明度:")
        alpha_frame = tk.Frame(tab_ui, bg="#F0F0F0")
        alpha_frame.grid(row=row, column=1, sticky="w", **pad)
        self.alpha_scale = tk.Scale(alpha_frame, from_=10, to=100,
            orient="horizontal", length=200, showvalue=False,
            bg="#F0F0F0", troughcolor="#D0D0D0",
            command=lambda v: self._alpha_label_var.set(f"{int(float(v))}%"))
        self.alpha_scale.pack(side="left")
        self.alpha_scale.set(int(float(getattr(cfg, "float_alpha", 0.88)) * 100))
        self._alpha_label_var = tk.StringVar(
            value=f"{int(float(getattr(cfg, 'float_alpha', 0.88)) * 100)}%")
        tk.Label(alpha_frame, textvariable=self._alpha_label_var,
                 bg="#F0F0F0", width=4, anchor="w").pack(side="left", padx=(6, 0))
        tk.Label(tab_ui, anchor="w", justify="left", fg="#666",
                 text="悬浮模式下生效").grid(row=row, column=1, sticky="se", **pad)
        row += 1

        _add_ui("缓存保留天数:")
        ttl_frame = tk.Frame(tab_ui, bg="#F0F0F0")
        ttl_frame.grid(row=row, column=1, sticky="w", **pad)
        self.ttl_scale = tk.Scale(ttl_frame, from_=1, to=30,
            orient="horizontal", length=200, showvalue=False,
            bg="#F0F0F0", troughcolor="#D0D0D0",
            command=lambda v: self._ttl_label_var.set(f"{int(float(v))} 天"))
        self.ttl_scale.pack(side="left")
        self.ttl_scale.set(getattr(cfg, "temp_ttl_days", 7))
        self._ttl_label_var = tk.StringVar(
            value=f"{getattr(cfg, 'temp_ttl_days', 7)} 天")
        tk.Label(ttl_frame, textvariable=self._ttl_label_var,
                 bg="#F0F0F0", width=4, anchor="w").pack(side="left", padx=(6, 0))
        tk.Label(tab_ui, anchor="w", justify="left", fg="#666",
                 text="临时标签缓存超时自动清理，超时前重启可恢复").grid(
            row=row, column=1, sticky="se", **pad)
        row += 1

        self.autostart_var = tk.BooleanVar(value=cfg.autostart)
        self.toast_var = tk.BooleanVar(value=cfg.toast_append)
        self.register_md_var = tk.BooleanVar(value=cfg.register_md)
        cb_ui = tk.Frame(tab_ui)
        cb_ui.grid(row=row, column=0, columnspan=3, sticky="w", padx=8, pady=6)
        tk.Checkbutton(cb_ui, text="开机启动（最小化到托盘）",
                       variable=self.autostart_var,
                       anchor="w", bg="#F0F0F0").pack(side="left")
        tk.Checkbutton(cb_ui, text="快捷追加后显示提示",
                       variable=self.toast_var,
                       anchor="w", bg="#F0F0F0").pack(side="left", padx=(24, 0))
        tk.Checkbutton(cb_ui, text="注册 .md 文件默认打开程序",
                       variable=self.register_md_var,
                       anchor="w", bg="#F0F0F0").pack(side="left", padx=(24, 0))

        # 文件树位置:
        row += 1
        _add_ui("文件树位置:")
        self.tree_pos_var = tk.StringVar(value=cfg.tree_position)
        tree_pos_frame = tk.Frame(tab_ui, bg="#F0F0F0")
        tree_pos_frame.grid(row=row, column=1, sticky="w", **pad)
        tk.Radiobutton(tree_pos_frame, text="左侧", variable=self.tree_pos_var,
                       value="left", bg="#F0F0F0").pack(side="left")
        tk.Radiobutton(tree_pos_frame, text="右侧", variable=self.tree_pos_var,
                       value="right", bg="#F0F0F0").pack(side="left", padx=(12, 0))
        tk.Label(tab_ui, anchor="w", justify="left", fg="#666",
                 text="即时生效").grid(
            row=row, column=1, sticky="se", **pad)

        # ==================== 热键 ====================
        row = 0
        def _add_hk(label):
            nonlocal row
            tk.Label(tab_hotkey, text=label, anchor="w").grid(row=row, column=0, sticky="w", **pad)
            return row

        _add_hk("全局摘录热键:")
        self.hotkey = HotkeyEntry(tab_hotkey, width=20,
            get_reserved=lambda: {"ctrl+s", "ctrl+w",
                                  self.preview_hk.get().strip(),
                                  self.wake_hotkey.get().strip(),
                                  self.float_hk.get().strip()})
        self.hotkey.grid(row=row, column=1, sticky="w", **pad)
        self.hotkey.insert(0, cfg.hotkey or DEFAULT_HOTKEY)
        row += 1
        _add_hk("唤醒窗口热键:")
        self.wake_hotkey = HotkeyEntry(tab_hotkey, width=20,
            get_reserved=lambda: {"ctrl+s", "ctrl+w",
                                  self.hotkey.get().strip(),
                                  self.preview_hk.get().strip(),
                                  self.float_hk.get().strip()})
        self.wake_hotkey.grid(row=row, column=1, sticky="w", **pad)
        self.wake_hotkey.insert(0, cfg.wake_hotkey or "ctrl+alt+f1")
        row += 1
        _add_hk("预览快捷键:")
        self.preview_hk = HotkeyEntry(tab_hotkey, width=20,
            get_reserved=lambda: {"ctrl+s", "ctrl+w",
                                  self.hotkey.get().strip(),
                                  self.wake_hotkey.get().strip(),
                                  self.float_hk.get().strip()})
        self.preview_hk.grid(row=row, column=1, sticky="w", **pad)
        self.preview_hk.insert(0, cfg.preview_hotkey or "ctrl+p")
        tk.Label(tab_hotkey, anchor="w", justify="left", fg="#666",
                 text="点击输入框直接按组合键收录，退格清空；留空=禁用").grid(
            row=row, column=1, sticky="e", **pad)
        row += 1
        _add_hk("悬浮置顶:")
        self.float_hk = HotkeyEntry(tab_hotkey, width=20,
            get_reserved=lambda: {"ctrl+s", "ctrl+w",
                                  self.hotkey.get().strip(),
                                  self.wake_hotkey.get().strip(),
                                  self.preview_hk.get().strip()})
        self.float_hk.grid(row=row, column=1, sticky="w", **pad)
        self.float_hk.insert(0, cfg.float_hotkey or "ctrl+shift+t")
        tk.Label(tab_hotkey, anchor="w", justify="left", fg="#666",
                 text="临时切换主窗口置顶悬浮").grid(
            row=row, column=1, sticky="e", **pad)

        # ==================== 存储 ====================
        row = 0
        def _add_st(label):
            nonlocal row
            tk.Label(tab_storage, text=label, anchor="w").grid(row=row, column=0, sticky="w", **pad)
            return row

        _add_st("本地根目录:")
        self.local_root = tk.Entry(tab_storage, width=46)
        self.local_root.grid(row=row, column=1, **pad)
        self.local_root.insert(0, cfg.local_root)
        ttk.Button(tab_storage, text="浏览...", command=self._pick_dir).grid(row=row, column=2, **pad)
        row += 1

        wd = cfg.webdav
        for label, key, show in (("WebDAV 服务器:", "url", None),
                                 ("WebDAV 账号:", "user", None),
                                 ("WebDAV 密码:", "password", "*"),
                                 ("WebDAV 根路径:", "root", None)):
            _add_st(label)
            e = tk.Entry(tab_storage, width=46, show=show)
            e.grid(row=row, column=1, **pad)
            e.insert(0, wd.get(key, ""))
            setattr(self, "wd_" + key, e)
            row += 1
        ttk.Button(tab_storage, text="测试连接", command=self._test_wd).grid(row=row - 1, column=2, **pad)
        tk.Label(tab_storage, anchor="w", justify="left", fg="#666",
                 text="示例: 服务器 http://192.168.0.13:5005  根路径 /Notes/Markdown\n留空根路径 = 服务器根").grid(
            row=row, column=0, columnspan=3, sticky="w", **pad)
        row += 1

        _add_st("追加目标列表:")
        row += 1
        lb_frame = tk.Frame(tab_storage)
        lb_frame.grid(row=row, column=0, columnspan=3, sticky="we", **pad)
        self.targets_lb = tk.Listbox(lb_frame, width=52, height=4)
        self.targets_lb.pack(side="left", fill="both", expand=True)
        ttk.Button(lb_frame, text="删除选中", command=self._del_target).pack(side="left", padx=6)
        self._targets = [dict(t) for t in cfg.append_targets]
        for t in self._targets:
            self._target_lb_insert(t)
        row += 1
        tk.Label(tab_storage, anchor="w", justify="left", fg="#666",
                 text="添加方式: 主界面文件树中右键文件 → 设为追加目标").grid(
            row=row, column=0, columnspan=3, sticky="w", **pad)

        # 底部按钮（Notebook 外层，始终可见）
        btns = tk.Frame(self)
        btns.grid(row=1, column=0, pady=10)
        ttk.Button(btns, text="保存", width=10, command=self._save).pack(side="left", padx=10)
        ttk.Button(btns, text="取消", width=10, command=self._on_destroy).pack(side="left", padx=10)

        self.protocol("WM_DELETE_WINDOW", self._on_destroy)
        # 居中到主窗口
        self.update_idletasks()
        mx, my = app.winfo_pointerxy()
        x = mx - self.winfo_reqwidth() // 2
        y = my - self.winfo_reqheight() // 2 - 40
        x, y, _, _ = _clamp_window(self, x=max(x, 20), y=max(y, 20))
        self.geometry(f"+{x}+{y}")

    def _on_destroy(self):
        self.app.hotkey_paused = self._prev_paused
        self.destroy()

    def _target_lb_insert(self, t):
        label = ("[WD] " if t.get("type") == "webdav" else "[本地] ") \
            + t.get("path", "")
        self.targets_lb.insert("end", label)

    def _del_target(self):
        sel = list(self.targets_lb.curselection())
        for i in reversed(sel):
            self.targets_lb.delete(i)
            del self._targets[i]

    def _pick_dir(self):
        d = filedialog.askdirectory(parent=self)
        if d:
            self.local_root.delete(0, "end")
            self.local_root.insert(0, d)

    def _test_wd(self):
        try:
            wd = WebDavBackend(self.wd_url.get().strip(),
                               self.wd_user.get().strip(),
                               self.wd_password.get(),
                               self.wd_root.get().strip())
            entries = wd.list_dir("")
            messagebox.showinfo("测试连接",
                                f"连接成功，根目录 {len(entries)} 项", parent=self)
        except Exception as e:
            messagebox.showerror("测试连接", f"失败: {e}", parent=self)

    def _save(self):
        d = self.app.cfg.data
        d["local_root"] = self.local_root.get().strip()
        d["webdav"] = {
            "url": self.wd_url.get().strip(),
            "user": self.wd_user.get().strip(),
            "password": self.wd_password.get(),
            "root": self.wd_root.get().strip(),
        }
        d["append_targets"] = self._targets
        # 若上次目标已被删除则清空记忆
        at = d.get("append_target", {})
        if not any(t.get("type") == at.get("type")
                   and t.get("path") == at.get("path")
                   for t in self._targets):
            d["append_target"] = {"type": "", "path": ""}
        d["template"] = self.template.get("1.0", "end-1c")
        d["hotkey"] = self.hotkey.get().strip()
        d["wake_hotkey"] = self.wake_hotkey.get().strip()
        d["preview_hotkey"] = self.preview_hk.get().strip()
        d["float_hotkey"] = self.float_hk.get().strip()
        d["toast_append"] = self.toast_var.get()
        d["autostart"] = self.autostart_var.get()
        new_register_md = self.register_md_var.get()
        if new_register_md != d.get("register_md", False):
            if new_register_md:
                register_md_association()
            else:
                unregister_md_association()
        d["register_md"] = new_register_md
        d["md_autocomplete"] = self.md_ac_var.get()
        d["draft_calc"] = self.draft_calc_var.get()
        d["tree_position"] = self.tree_pos_var.get()
        d["float_alpha"] = round(self.alpha_scale.get() / 100.0, 2)
        d["temp_ttl_days"] = int(self.ttl_scale.get())
        try:
            d["preview_w"] = int(self.preview_w.get())
        except ValueError:
            pass
        try:
            d["preview_h"] = int(self.preview_h.get())
        except ValueError:
            pass
        # 开机启动注册表
        try:
            import winreg
            key = winreg.OpenKey(winreg.HKEY_CURRENT_USER,
                r"Software\Microsoft\Windows\CurrentVersion\Run",
                0, winreg.KEY_SET_VALUE)
            if d["autostart"]:
                exe = sys.executable if not getattr(sys, "frozen", False) \
                    else sys.argv[0]
                winreg.SetValueEx(key, "QuickNote", 0, winreg.REG_SZ,
                    f'"{exe}" --minimized')
            else:
                try:
                    winreg.DeleteValue(key, "QuickNote")
                except FileNotFoundError:
                    pass
            winreg.CloseKey(key)
        except Exception:
            pass
        try:
            self.app.cfg.save()
        except Exception as e:
            messagebox.showerror("保存", f"写配置失败: {e}", parent=self)
            return
        self._on_destroy()
        self.app.apply_config()


# ---------------------------------------------------------------- 数据结构

class TabState:
    def __init__(self, frame, text, kind, rel, name):
        self.frame = frame
        self.text = text
        self.kind = kind      # "local" / "webdav" / "draft" / "temp"
        self.rel = rel
        self.name = name
        self.dirty = False
        self.custom_label = None  # 用户自定义标签显示名（None=用name）


class QuickNoteApp(tk.Tk):
    def __init__(self, minimized=False, mutex_handle=None):
        super().__init__()
        self._mutex = mutex_handle
        self._scratch_seq = 0  # 临时草稿序号
        self.title(APP_NAME)
        self.geometry("1024x660")
        # 居中到屏幕
        self.update_idletasks()
        sw = self.winfo_screenwidth()
        sh = self.winfo_screenheight()
        w, h = 1024, 660
        x, y = (sw - w) // 2, (sh - h) // 2 - 30
        self.geometry(f"{w}x{h}+{x}+{y}")
        # 取消最小窗口限制，用户可自由缩放
        self.cfg = Config.load()
        self.local = None
        self.wd = None
        self.tabs = {}               # tab_key -> TabState
        self.append_lock = threading.Lock()
        self.hotkey_thread = None
        self.wake_thread = None
        self.hotkey_paused = False
        self.tray = None
        self._tray_hinted = False
        self.status_var = tk.StringVar(value="就绪")
        self._startup_minimized = minimized
        self.cursor_var = tk.StringVar(value="")
        self._preview = None          # 预览单例引用

        self._set_icon(self)
        self._build_backends()
        self._build_menu()
        self._build_ui()
        self._refresh_tree_roots()
        self._start_hotkey()

        # 托盘图标延后加载（PIL+pystray 首次 import ~200ms，不阻塞窗口出现）
        self.after_idle(self._build_tray)

        # 开机启动：最小化到托盘
        if self._startup_minimized:
            self.withdraw()

        self.protocol("WM_DELETE_WINDOW", self.on_close)
        if not self.cfg.is_configured():
            self.after(200, self.open_settings)
        else:
            # 给 UI 充分初始化时间后创建永久草稿标签
            self.after(300, self._init_draft_tab)
            # 兜底重试（某些机器初始化慢）
            self.after(1000, self._init_draft_tab)
        # 启动外部文件打开队列轮询（多实例 IPC）
        self.after(1000, self._poll_open_queue)
        # 恢复临时标签缓存（带 TTL 清理）
        self.after(600, self._restore_temp_cache)
        # 恢复退出时自动保存的临时标签（data/__unsaved_*.md）
        self.after(900, self._restore_unsaved)

    # ---------------- 临时标签缓存（文件名 + Everything 定位）

    def _restore_temp_cache(self):
        """启动时恢复 temp_cache：清理超期条目，为有效条目创建灰色标签"""
        cache = getattr(self.cfg, "temp_cache", {}) or {}
        if not cache:
            return
        ttl_days = getattr(self.cfg, "temp_ttl_days", 7)
        now = datetime.now()
        cutoff = now - timedelta(days=ttl_days)
        cleaned = {}
        dirty = False
        for name, entry in list(cache.items()):
            saved_str = entry.get("saved", "")
            try:
                saved = datetime.strptime(saved_str, "%Y-%m-%d %H:%M")
            except ValueError:
                dirty = True
                continue
            if saved < cutoff:
                dirty = True  # 超期，丢弃
                continue
            cleaned[name] = entry
        if dirty:
            self.cfg.data["temp_cache"] = cleaned
            self.cfg.save()
        if not cleaned:
            return
        self.set_status(f"已恢复 {len(cleaned)} 个临时标签缓存")
        self._refresh_temp_tree()

    def _ev_search_and_open(self, name):
        """Everything DLL 搜索文件名 → 找到第一个匹配 → 打开为新标签"""
        ev = self._load_everything_dll()
        if not ev:
            self.set_status("Everything DLL 未加载")
            return
        import ctypes
        ev.Everything_SetMatchPath(True)
        ev.Everything_SetRequestFlags(0x00000004)
        ev.Everything_SetSearchW(name)
        if not ev.Everything_QueryW(True):
            self.set_status(f"未找到文件: {name}")
            return
        n = ev.Everything_GetNumResults()
        if n == 0:
            self.set_status(f"未找到文件: {name}")
            return
        buf = ctypes.create_unicode_buffer(260)
        ev.Everything_GetResultFullPathNameW(0, buf, 260)
        fullpath = buf.value
        if fullpath and os.path.isfile(fullpath):
            self._open_external_file(fullpath)
        else:
            self.set_status(f"路径无效: {name}")

    def _del_cache_entry(self, name):
        """从 temp_cache 配置中删除一条缓存记录并刷新树"""
        cache = getattr(self.cfg, "temp_cache", {}) or {}
        if name in cache:
            del cache[name]
            self.cfg.data["temp_cache"] = cache
            self.cfg.save()
            self._refresh_temp_tree()
            self.set_status(f"已删除缓存记录: {name}")

    def _restore_unsaved(self):
        """启动时扫描 data/__unsaved_*.md，恢复退出时自动保存的临时标签"""
        import glob, re
        datadir = data_dir()
        pat = re.compile(r'__unsaved_(\d{8}_\d{6})_(.+)\.md$')
        candidates = []
        for f in glob.glob(os.path.join(datadir, '__unsaved_*.md')):
            m = pat.match(os.path.basename(f))
            if m:
                candidates.append((f, m.group(1), m.group(2)))
        if not candidates:
            return
        # 按时间戳排序（旧的先恢复，最新的标签最后获得焦点）
        candidates.sort(key=lambda x: x[1])
        for filepath, ts_str, name in candidates:
            try:
                with open(filepath, "r", encoding="utf-8") as f:
                    content = f.read()
            except Exception:
                content = ""
            if not content.strip():
                # 空文件不恢复，直接删
                try:
                    os.remove(filepath)
                except Exception:
                    pass
                continue
            self._create_temp_tab(content)
            st = self.tabs.get(f"temp|{self._scratch_seq}")
            if st:
                # 文件名中的 _ 可能是原始就有的（name 里的 / 和 \ 已被替换），原样用
                st.name = name
                # 显示友好的恢复标识
                try:
                    dt = datetime.strptime(ts_str, "%Y%m%d_%H%M%S")
                    label = f"[恢复] {name} ({dt.strftime('%m-%d %H:%M')})"
                except ValueError:
                    label = f"[恢复] {name}"
                st.custom_label = label
                self._update_tab_label(st)
            # 恢复完成，删除源文件
            try:
                os.remove(filepath)
            except Exception:
                pass
        count = len(candidates)
        self.set_status(f"已恢复 {count} 个未保存的临时标签")

    def _save_to_unsaved(self, st):
        """将单个 temp 标签内容写入 data/__unsaved_*.md 缓冲区"""
        content = st.text.get("1.0", "end-1c").strip()
        if not content:
            return
        ts = datetime.now().strftime("%Y%m%d_%H%M%S")
        name = (st.custom_label or st.name).replace("/", "_").replace("\\", "_")
        path = os.path.join(data_dir(), f"__unsaved_{ts}_{name}.md")
        try:
            with open(path, "w", encoding="utf-8") as f:
                f.write(st.text.get("1.0", "end-1c"))
        except Exception:
            pass

    def _close_tab_quiet(self, key):
        """静默关闭标签（不询问保存）"""
        st = self.tabs.pop(key, None)
        if not st:
            return
        self.nb.forget(st.frame)
        st.text.destroy()
        st.frame.destroy()
        self._refresh_temp_tree()
        self._update_empty_hint()

    def _open_external_file(self, fullpath):
        """打开外部文件为新标签（不在托管目录内）"""
        if fullpath.startswith(os.path.abspath(self.local.root)) if self.local else False:
            rel = os.path.relpath(fullpath, self.local.root).replace("\\", "/")
            self._open_file("local", rel)
            return
        name = os.path.basename(fullpath)
        try:
            with open(fullpath, "r", encoding="utf-8") as f:
                content = f.read()
        except Exception:
            content = ""
        self._create_temp_tab(content)
        st = self.current_tab()
        if st:
            st.name = name
            idx = self.nb.index(st.frame)
            self.nb.tab(idx, text=self._tab_label(st))

    # ---------------- 图标/托盘

    def _set_icon(self, win):
        try:
            ico = resource_path("quicknote.ico")
            if os.path.exists(ico):
                win.iconbitmap(ico)
        except Exception:
            pass

    def _build_tray(self):
        try:
            import pystray
            from PIL import Image
        except ImportError:
            return
        try:
            img = Image.open(resource_path("quicknote.png"))
        except Exception:
            return
        self.tray = pystray.Icon(
            "QuickNote", img, "QuickNote 速记",
            menu=pystray.Menu(
                pystray.MenuItem("显示主窗口", self._tray_show,
                                 default=True),
                pystray.MenuItem("暂停热键", self._tray_toggle_pause,
                                 checked=lambda item: self.hotkey_paused),
                pystray.MenuItem("设置", self._tray_settings),
                pystray.MenuItem("退出", self._tray_quit)))
        try:
            self.tray.run_detached()
        except Exception:
            self.tray = None

    def _tray_show(self, icon=None, item=None):
        self.after(0, self._show_window)

    def _show_window(self):
        self.deiconify()
        _ensure_focus(self)

    def _tray_toggle_pause(self, icon=None, item=None):
        self.hotkey_paused = not self.hotkey_paused
        state = "已暂停" if self.hotkey_paused else "已恢复"
        self.after(0, lambda s=state: self.set_status(f"热键{s}"))
        if self.tray:
            try:
                self.tray.update_menu()
            except Exception:
                pass

    def _tray_settings(self, icon=None, item=None):
        self.after(0, lambda: (self._show_window(), self.open_settings()))

    def _tray_quit(self, icon=None, item=None):
        """托盘退出：先停 pystray，再切主线程弹确认"""
        icon.stop()
        self.after(0, self._tray_quit_main)

    def _tray_quit_main(self):
        """主线程：显示窗口 → 弹保存确认 → 关闭"""
        self.set_status("正在退出…")
        self.deiconify()
        self.lift()
        self.focus_force()
        self.update_idletasks()
        self._real_quit()

    def _real_quit(self):
        """退出：有未保存的正式标签时弹窗，非正式标签静默保存"""
        # 只检查 local/webdav 标签的 dirty 状态（kind 值为 "L"/"W"）
        dirty_local = [(k, st) for k, st in self.tabs.items()
                       if st.kind in ("L", "W") and st.dirty]
        if dirty_local:
            self.focus_force()
            names = ", ".join(st.name for _, st in dirty_local)
            r = messagebox.askyesnocancel(
                "退出", f"以下文件有未保存的修改:\n{names}\n\n是否保存后退出？\n"
                "是 = 保存并退出  否 = 放弃并退出  取消 = 不退出",
                parent=self)
            if r is None:
                return
            if r:
                for k, st in dirty_local:
                    try:
                        content = st.text.get("1.0", "end-1c")
                        if st.kind == "L" and self.local:
                            self.local.write(st.rel, content)
                        elif st.kind == "W" and self.wd:
                            self.wd.write(st.rel, content)
                    except Exception as e:
                        messagebox.showerror("保存", f"{st.name}: {e}", parent=self)
        # 非正式标签：静默保存（不弹窗）
        self._save_scratch()
        for key, st in list(self.tabs.items()):
            if st.kind == "temp" and st.dirty:
                self._save_to_unsaved(st)
        self._stop_hotkey()
        if self.tray:
            try:
                self.tray.stop()
            except Exception:
                pass
        # 释放单实例 Mutex
        if self._mutex:
            try:
                ctypes.windll.kernel32.CloseHandle(self._mutex)
            except Exception:
                pass
            self._mutex = None
        self.destroy()

    # ---------------- 构建

    def _build_backends(self):
        try:
            if self.cfg.local_root:
                self.local = LocalBackend(self.cfg.local_root)
        except Exception as e:
            self.local = None
            print("本地后端初始化失败:", e)
        try:
            wd = self.cfg.webdav
            if wd.get("url"):
                self.wd = WebDavBackend(wd["url"], wd.get("user", ""),
                                        wd.get("password", ""), wd.get("root", ""))
        except Exception as e:
            self.wd = None
            print("WebDAV 后端初始化失败:", e)

    def _build_menu(self):
        menubar = tk.Menu(self)
        m_file = tk.Menu(menubar, tearoff=0)
        m_file.add_command(label="打开文件...", accelerator="Ctrl+O",
                           command=self._open_file_dialog)
        m_file.add_separator()
        m_file.add_command(label="设置...", command=self.open_settings)
        m_file.add_separator()
        m_file.add_command(label="退出", command=self.on_close)
        menubar.add_cascade(label="文件", menu=m_file)
        m_view = tk.Menu(menubar, tearoff=0)
        m_view.add_command(label="搜索文件...", accelerator="F3",
                           command=self.tree_search_popup)
        m_view.add_separator()
        m_view.add_command(label="预览当前标签", accelerator="Ctrl+P",
                           command=self.open_preview)
        m_view.add_separator()
        self._wrap_var = tk.BooleanVar(value=self.cfg.word_wrap)
        m_view.add_checkbutton(
            label="自动换行（按单词）",
            variable=self._wrap_var,
            command=self._toggle_word_wrap)
        menubar.add_cascade(label="视图", menu=m_view)
        m_help = tk.Menu(menubar, tearoff=0)
        m_help.add_command(label="关于", command=lambda: messagebox.showinfo(
            "关于", "QuickNote 2.1.2\n本地/WebDAV 双栈速记工具\n"
            "全局热键呼出快捷追加窗口，预填选中文本+来源，确认后追加\n"
            "追加目标: 文件树右键 → 设为追加目标"))
        menubar.add_cascade(label="帮助", menu=m_help)
        self.config(menu=menubar)

    def _wrap_mode(self):
        return tk.WORD if self.cfg.word_wrap else tk.NONE

    def _toggle_word_wrap(self):
        """切换自动换行：更新所有标签的 Text wrap 模式"""
        self.cfg.data["word_wrap"] = self._wrap_var.get()
        mode = self._wrap_mode()
        for st in self.tabs.values():
            try:
                st.text.configure(wrap=mode)
            except tk.TclError:
                pass
        self.cfg.save()
        label = "自动换行" if self._wrap_var.get() else "不换行"
        self.set_status(f"已切换为: {label}")



    def _build_ui(self):
        # 主题与全局字体
        style = ttk.Style(self)
        try:
            import ttkbootstrap as ttkb
            style = ttkb.Style(theme="flatly")
        except ImportError:
            try:
                style.theme_use("vista")
            except tk.TclError:
                pass
        except tk.TclError:
            try:
                style.theme_use("vista")
            except tk.TclError:
                pass
        for fname in ("TkDefaultFont", "TkTextFont", "TkMenuFont",
                      "TkHeadingFont"):
            try:
                tkfont.nametofont(fname).configure(
                    family="Microsoft YaHei UI", size=9)
            except tk.TclError:
                pass
        mono = tkfont.Font(family="Consolas", size=10)
        self._ui_font = tkfont.Font(family="Microsoft YaHei UI", size=9)
        self._dialog_font = tkfont.Font(family="Microsoft YaHei UI", size=10)
        self._mono = mono

        # ── 先搭 UI 骨架（用默认主题），ttkbootstrap 在 after_idle 应用 ──
        try:
            style.configure("Sash", sashthickness=6)
        except tk.TclError:
            pass
        main = ttk.PanedWindow(self, orient="horizontal")
        main.pack(fill="both", expand=True, padx=4, pady=4)
        self._main = main

        # 左：文件树
        left = ttk.Frame(main, width=260)
        self._left = left
        top_bar = ttk.Frame(left)
        top_bar.pack(fill="x", padx=4, pady=(4, 2))
        ttk.Label(top_bar, text="文件", font=("Microsoft YaHei UI", 10, "bold")).pack(side="left")
        ttk.Button(top_bar, text="↻", width=3, command=self._refresh_tree_roots).pack(side="right", padx=2)
        ttk.Button(top_bar, text="🔍", width=3, command=self.tree_search_popup).pack(side="right", padx=2)

        self.tree = ttk.Treeview(left, show="tree", selectmode="browse")
        vsb = ttk.Scrollbar(left, orient="vertical", command=self.tree.yview)
        self.tree.configure(yscrollcommand=vsb.set)
        self.tree.pack(side="left", fill="both", expand=True)
        vsb.pack(side="right", fill="y")
        # 树位置由 tree_position 控制（默认左），下面建完 right 后统一插入
        self._left_pending = True
        style.configure("Treeview", rowheight=30)
        self.tree.tag_configure("dir", foreground="#4A78D9", font=("Microsoft YaHei UI", 9, "bold"))
        self.tree.tag_configure("file", foreground="#333333")
        self.tree.tag_configure("root_node", foreground="#2C3E50", font=("Microsoft YaHei UI", 9))
        self.tree.bind("<<TreeviewOpen>>", self.on_tree_open)
        self.tree.bind("<Double-1>", self.on_tree_dblclick)
        self.tree.bind("<Button-3>", self.on_tree_rightclick)
        self.tree.bind("<ButtonRelease-1>", self._on_tree_click)
        self._last_tree_click_iid = ""

        # 搜索快捷键（绑在主窗口 + 树，避免 bind_all 冲突）
        self.bind("<F3>", lambda e: self.tree_search_popup())
        left.bind("<F3>", lambda e: self.tree_search_popup())
        # F5 刷新文件树
        self.bind("<F5>", lambda e: self._refresh_tree_roots())
        left.bind("<F5>", lambda e: self._refresh_tree_roots())

        # 右：多标签
        right = ttk.Frame(main)
        self.nb = ttk.Notebook(right)
        # 标签悬浮提示（长文件名显示完整名）
        self._tab_tip = tk.Toplevel(self)
        self._tab_tip.withdraw()
        self._tab_tip.overrideredirect(True)
        self._tab_tip.attributes("-topmost", True)
        tk.Label(self._tab_tip, text="", bg="#FFFFCC", fg="#333333",
                 font=("Microsoft YaHei UI", 9), padx=8, pady=3,
                 relief="solid", bd=1).pack()
        self._tab_tip_label = self._tab_tip.children['!label']
        self._tab_last_idx = -1
        self.nb.bind("<Motion>", self._on_tab_motion, add="+")
        self.nb.bind("<Leave>", lambda e: self._tab_tip.withdraw(), add="+")
        self.nb.bind("<Button-3>", self._on_nb_rightclick)
        self.nb.pack(fill="both", expand=True)
        # 按 tree_position 配置排列左右面板
        if self.cfg.tree_position == "right":
            main.add(right, weight=1)
            main.add(left, weight=0)
        else:
            main.add(left, weight=0)
            main.add(right, weight=1)
        self._mono = mono

        # 标签关闭：双击标签关闭 + Ctrl+W（v1.1 的单击右缘判定已废弃——
        # ttk bbox 在部分主题下返回异常导致单击任意位置都误关）
        self.nb.bind("<Double-1>", self._on_nb_dblclick)

        # 空状态提示（无标签时显示，让编辑区不至于空白）
        self._empty_hint = tk.Label(
            right, text="双击文件树或 Ctrl+O 打开文件\n📝 启动后自动创建临时草稿",
            fg="#999999", bg="#FAFAFA", font=("Microsoft YaHei UI", 11))
        self._empty_hint.place(relx=0.5, rely=0.5, anchor="center")
        self._empty_hint.configure(bg="#F0F1F5")  # match ttk theme

        # 状态栏（左：状态信息 / 右：光标位置）
        bar = tk.Frame(self, bg="#EEF0F4", relief="flat", bd=0)
        bar.pack(fill="x", side="bottom")
        tk.Label(bar, textvariable=self.status_var,
                 anchor="w", bg="#EEF0F4").pack(side="left", fill="x", expand=True)
        tk.Label(bar, textvariable=self.cursor_var, anchor="e",
                 fg="#555555", bg="#EEF0F4").pack(side="right", padx=10)
        self.status_bar = bar

        # 搜索栏（Ctrl+F 显示/隐藏，状态栏上方）
        sb = tk.Frame(self, bg="#F2F3F7")
        tk.Label(sb, text="查找:", bg="#F2F3F7",
                 font=("", 9)).pack(side="left", padx=(8, 2))
        self.search_entry = tk.Entry(sb, width=22)
        self.search_entry.pack(side="left", padx=2)
        self.search_entry.bind("<Return>", self._search_next)
        self.search_entry.bind("<Escape>", self._search_close)
        self.search_count = tk.Label(sb, text="", bg="#F2F3F7",
                                     width=6, anchor="e", font=("", 9))
        self.search_count.pack(side="right", padx=4)
        ttk.Button(sb, text="×", width=2,
                   command=self._search_close).pack(side="right",
                                                    padx=(1, 8))
        ttk.Button(sb, text="↓", width=2,
                   command=self._search_next).pack(side="right", padx=1)
        ttk.Button(sb, text="↑", width=2,
                   command=self._search_prev).pack(side="right", padx=1)
        self.search_bar = sb
        self.search_pos = "1.0"

        # 快捷键（bind_all 但过滤弹窗：只有事件发生在当前标签 Text 才响应）
        self.bind_all("<Control-s>", self._on_ctrl_s)
        self.bind_all("<Control-w>", self._on_ctrl_w)
        self.bind_all("<Control-n>", self._on_ctrl_n)
        self.bind_all("<Control-o>", lambda e: self._open_file_dialog())
        self.bind_all("<Control-f>", self._search_toggle)
        self.bind_all("<Control-MouseWheel>", self._zoom_font)
        self.bind_all("<F5>", self._reload_current_file)
        self.bind_all("<Control-r>", self._reload_current_file)
        self._preview_seq = None
        self._bind_preview_hotkey()
        self._bind_float_hotkey()
        self.nb.bind("<<NotebookTabChanged>>",
                     lambda e: (self.update_cursor(), self._update_empty_hint(),
                                self._focus_current_text()))
        self.bind("<FocusIn>", self._on_window_activate)
        self.bind("<Map>", self._on_window_activate)

    def _update_empty_hint(self, event=None):
        if hasattr(self, '_empty_hint'):
            self._empty_hint.place_forget() if self.tabs else self._empty_hint.place(
                relx=0.5, rely=0.5, anchor="center")

    def _zoom_font(self, event):
        """Ctrl+滚轮缩放编辑面板字号（影响所有标签 + 行号栏 + LineNumberBar）"""
        try:
            delta = 1 if event.delta > 0 else -1
            new_size = max(8, min(40, self._mono.cget("size") + delta))
            self._mono.configure(size=new_size)
        except Exception:
            pass

    def _focus_current_text(self):
        """聚焦当前标签的编辑面板"""
        st = self.current_tab()
        if st and st.text.winfo_exists():
            try:
                st.text.focus_force()
            except tk.TclError:
                pass

    def _on_window_activate(self, event=None):
        """窗口被激活时（从其他应用切回 / 从托盘恢复）自动聚焦编辑面板。
        用 after(100) 等待 tkinter 内部焦点分配稳定后再抢回焦点。"""
        self.after(100, self._focus_current_text)

    def _on_tab_motion(self, event):
        """鼠标悬浮标签上时显示完整文件名（截断才弹出）"""
        try:
            idx = self.nb.tk.call(self.nb._w, "identify", "tab",
                                  event.x, event.y)
            if not idx or not self.tabs:
                self._tab_tip.withdraw()
                return
            i = int(idx)
            tabs = list(self.tabs.values())
            if i < 0 or i >= len(tabs):
                self._tab_tip.withdraw()
                return
            name = tabs[i].name
            if len(name) <= 25:
                self._tab_tip.withdraw()
                return
            if i == self._tab_last_idx and self._tab_tip.winfo_viewable():
                return
            self._tab_last_idx = i
            self._tab_tip_label.configure(text=name)
            x = self.nb.winfo_rootx() + event.x + 15
            y = self.nb.winfo_rooty() - 30
            self._tab_tip.geometry(f"+{x}+{y}")
            self._tab_tip.deiconify()
            self._tab_tip.lift()
        except Exception:
            self._tab_tip.withdraw()

    def _bind_preview_hotkey(self):
        if self._preview_seq:
            try:
                self.unbind_all(self._preview_seq)
            except Exception:
                pass
        seq = tk_hotkey_seq((self.cfg.preview_hotkey or "").strip())
        self._preview_seq = seq
        if seq:
            self.bind_all(seq, lambda e: self.open_preview())

    def _bind_float_hotkey(self):
        if hasattr(self, "_float_hk_seq") and self._float_hk_seq:
            try:
                self.unbind_all(self._float_hk_seq)
            except Exception:
                pass
        seq = tk_hotkey_seq((self.cfg.float_hotkey or "").strip())
        self._float_hk_seq = seq
        if seq:
            self.bind_all(seq, lambda e: self.toggle_float())

    def _nb_tab_at(self, event):
        try:
            return self.nb.index(f"@{event.x},{event.y}")
        except tk.TclError:
            return None

    def _on_nb_dblclick(self, event):
        idx = self._nb_tab_at(event)
        if idx is not None:
            self._close_tab_by_index(idx)
            return "break"

    def _on_nb_rightclick(self, event):
        idx = self._nb_tab_at(event)
        if idx is None:
            return
        tabs = list(self.tabs.values())
        if 0 <= idx < len(tabs):
            st = tabs[idx]
            menu = tk.Menu(self, tearoff=0)
            menu.add_command(label="重命名",
                             command=lambda s=st: self._rename_tab(s))
            menu.post(event.x_root, event.y_root)

    def _rename_tab(self, st):
        current = st.custom_label or st.name
        new = simpledialog.askstring("重命名", "标签名称:",
                                      initialvalue=current, parent=self)
        if new and new.strip():
            st.custom_label = new.strip()
            self.nb.tab(st.frame, text=self._tab_label(st))

    def _close_tab_by_index(self, idx):
        tabs = list(self.tabs.values())
        if 0 <= idx < len(tabs):
            st = tabs[idx]
            if st.kind == "draft":
                return  # 永久草稿不可关闭
            elif st.kind == "temp":
                self._scratch_close(st.rel)
            else:
                self._close_tab(st)

    # ---------------- 树

    def _node_key(self, iid):
        kind, _, path = iid.partition("|")
        return kind, path

    def _backend_of(self, kind):
        return self.local if kind == "L" else self.wd

    def _refresh_tree_roots(self):
        """重建根节点：始终展开并填充（启动和 F5 刷新都走这里）"""
        self.tree.delete(*self.tree.get_children())
        if self.local:
            self.tree.insert("", "end", iid="L|", text="  本地", open=True, tags=("root_node",))
            self._populate("L|")
        if self.wd:
            self.tree.insert("", "end", iid="W|", text="  WebDAV", open=True, tags=("root_node",))
            self._populate("W|")
        self._refresh_temp_tree()

    def _refresh_temp_tree(self):
        """刷新临时标签根节点（活跃 temp 标签 + temp_cache 缓存条目）"""
        # 清空旧的临时标签子节点
        if self.tree.exists("T|"):
            for child in list(self.tree.get_children("T|")):
                self.tree.delete(child)
        has_any = False
        # ① 活跃 temp 标签（正在打开的临时便签）
        for key, st in self.tabs.items():
            if st.kind == "temp":
                if not self.tree.exists("T|"):
                    self.tree.insert("", "end", iid="T|", text="  📝 临时标签", open=True, tags=("root_node",))
                iid = f"T|{key}"
                label = st.custom_label or st.name
                self.tree.insert("T|", "end", iid=iid, text=f"    {label}", tags=("temp_file",))
                has_any = True
        # ② temp_cache 缓存条目（已保存到库外的文件记录）
        cache = getattr(self.cfg, "temp_cache", {}) or {}
        for name in cache:
            if not self.tree.exists("T|"):
                self.tree.insert("", "end", iid="T|", text="  📝 临时标签", open=True, tags=("root_node",))
            iid = f"T|cache|{name}"
            self.tree.insert("T|", "end", iid=iid, text=f"    [缓存] {name}", tags=("temp_cache",))
            has_any = True
        # 无任何条目时移除根节点
        if not has_any and self.tree.exists("T|"):
            self.tree.delete("T|")

    def _populate(self, iid):
        kind, rel = self._node_key(iid)
        backend = self._backend_of(kind)
        if not backend:
            return
        # 方案A：显示加载提示（仅对已展开过的节点有 __d__ 子节点）
        for child in self.tree.get_children(iid):
            if child.endswith("/__d__"):
                self.tree.item(child, text="⏳ 加载中…")
        # 方案B：先加载再删除，失败时节点原样保留
        try:
            entries = backend.list_dir(rel)
        except Exception as e:
            self.set_status(f"读取目录失败: {e}")
            for child in self.tree.get_children(iid):
                if child.endswith("/__d__"):
                    self.tree.item(child, text="")
            return
        # 加载成功 → 安全删除旧子节点并重建
        self.tree.delete(*self.tree.get_children(iid))
        dirs = sorted([n for n, d in entries if d], key=str.lower)
        files = sorted([n for n, d in entries if not d], key=str.lower)
        for name in dirs + files:
            child_rel = (rel + "/" + name).strip("/")
            cid = f"{kind}|{child_rel}"
            is_dir = name in dirs
            tags = ("dir",) if is_dir else ("file",)
            self.tree.insert(iid, "end", iid=cid,
                             text=name, tags=tags)
            if is_dir:
                self.tree.insert(cid, "end", iid=cid + "/__d__", text="")

    def _on_tree_click(self, event):
        """记录最近一次点击的节点 IID，临时标签节点切换到对应标签"""
        iid = self.tree.identify_row(event.y)
        self._last_tree_click_iid = iid
        # 点击临时标签节点 → 切换标签（缓存条目不响应单击）
        if iid and iid.startswith("T|"):
            sub = iid[2:]
            if sub.startswith("cache|"):
                return "break"  # 缓存条目等双击
            st = self.tabs.get(sub)
            if st:
                self.nb.select(st.frame)
            return "break"

    def on_tree_open(self, event=None):
        """展开箭头：用上次点击记录的 IID 定位被展开的节点（不依赖坐标）"""
        try:
            iid = getattr(self, "_last_tree_click_iid", "")
            if not iid or not self.tree.exists(iid):
                return
            children = self.tree.get_children(iid)
            if not children or (len(children) == 1 and children[0].endswith("/__d__")):
                self._populate(iid)
        except Exception as e:
            self.set_status(f"展开失败: {e}")

    def on_tree_dblclick(self, event):
        try:
            iid = self.tree.focus()
            if not iid or iid.endswith("/__d__"):
                return
            tags = self.tree.item(iid, "tags")
            if "dir" in tags:
                return  # 目录由 <<TreeviewOpen>> → on_tree_open 处理
            kind, rel = self._node_key(iid)
            if not rel:
                return
            # 临时树条目：缓存条目走 EV 搜索，活跃标签切换
            if kind == "T":
                if rel.startswith("cache|"):
                    name = rel[6:]  # 去掉 "cache|" 前缀
                    self._ev_search_and_open(name)
                else:
                    st = self.tabs.get(rel)
                    if st:
                        self.nb.select(st.frame)
                return
            name = self.tree.item(iid, "text")
            self.open_file(kind, rel, name)
        except Exception as e:
            self.set_status(f"打开失败: {e}")

    def on_tree_rightclick(self, event):
        iid = self.tree.identify_row(event.y)
        if not iid:
            return
        self.tree.selection_set(iid)
        self.tree.focus(iid)
        kind, rel = self._node_key(iid)
        # 临时标签：缓存条目有右键菜单，活跃标签无
        if kind == "T":
            if rel.startswith("cache|"):
                name = rel[6:]
                menu = tk.Menu(self, tearoff=0)
                menu.add_command(label="打开定位",
                                 command=lambda n=name: self._ev_search_and_open(n))
                menu.add_command(label="删除缓存记录",
                                 command=lambda n=name: self._del_cache_entry(n))
                menu.tk_popup(event.x_root, event.y_root)
            return
        backend = self._backend_of(kind)
        if not backend:
            return
        tags = self.tree.item(iid, "tags")
        is_dir = (not rel) or ("dir" in tags)
        menu = tk.Menu(self, tearoff=0)
        menu.add_command(label="搜索文件… (F3)",
                         command=self.tree_search_popup)
        menu.add_separator()
        if not is_dir:
            menu.add_command(label="打开",
                             command=lambda: self.open_file(kind, rel,
                                                            text))
            menu.add_command(label="设为追加目标",
                             command=lambda: self.add_append_target(kind,
                                                                    rel))
        menu.add_command(label="新建文件",
                         command=lambda: self._tree_new_file(kind, rel if is_dir else os.path.dirname(rel).replace("\\", "/")))
        menu.add_command(label="新建目录",
                         command=lambda: self._tree_new_dir(kind, rel if is_dir else os.path.dirname(rel).replace("\\", "/")))
        if rel:
            menu.add_command(label="重命名",
                             command=lambda: self._tree_rename(iid))
            menu.add_command(label="删除",
                             command=lambda: self._tree_delete(iid))
        menu.add_separator()
        menu.add_command(label="刷新", command=lambda: self._populate(iid))
        menu.tk_popup(event.x_root, event.y_root)

    def _parent_iid_refresh(self, iid):
        parent = self.tree.parent(iid)
        if parent is not None:
            self._populate(parent)

    def _tree_new_file(self, kind, rel_dir):
        name = simpledialog.askstring("新建文件", "文件名:", parent=self)
        if not name:
            return
        backend = self._backend_of(kind)
        rel = (rel_dir + "/" + name).strip("/")
        # 查重：同名文件已存在则拒绝（防覆盖清空）
        try:
            existing = [n for n, d in backend.list_dir(rel_dir) if not d]
            if name in existing:
                messagebox.showwarning("新建文件",
                                       f"「{name}」已存在", parent=self)
                return
        except Exception:
            pass
        try:
            backend.write(rel, "")
            self._refresh_tree_roots_keep()
            self.set_status(f"已新建 {name}")
        except Exception as e:
            messagebox.showerror("新建文件", str(e), parent=self)

    def _tree_new_dir(self, kind, rel_dir):
        name = simpledialog.askstring("新建目录", "目录名:", parent=self)
        if not name:
            return
        backend = self._backend_of(kind)
        rel = (rel_dir + "/" + name).strip("/")
        try:
            backend.mkdir(rel)
            self._refresh_tree_roots_keep()
            self.set_status(f"已新建目录 {name}")
        except Exception as e:
            messagebox.showerror("新建目录", str(e), parent=self)

    def _tree_rename(self, iid):
        kind, rel = self._node_key(iid)
        old_name = rel.rstrip("/").split("/")[-1]
        name = simpledialog.askstring("重命名", "新名称:",
                                      initialvalue=old_name, parent=self)
        if not name or name == old_name:
            return
        backend = self._backend_of(kind)
        parent = rel.rstrip("/").rsplit("/", 1)[0] if "/" in rel else ""
        new_rel = (parent + "/" + name).strip("/")
        try:
            backend.rename(rel, new_rel)
            # 同步更新已打开标签的引用
            key = self._tab_key(kind, rel)
            st = self.tabs.get(key)
            if st:
                st.rel = new_rel
                st.name = name
                new_key = self._tab_key(kind, new_rel)
                self.tabs[new_key] = self.tabs.pop(key)
                idx = self.nb.index(st.frame)
                self.nb.tab(idx, text=self._tab_label(st))
            self._parent_iid_refresh(iid)
            self.set_status(f"已重命名为 {name}")
        except Exception as e:
            messagebox.showerror("重命名", str(e), parent=self)

    def _tree_delete(self, iid):
        kind, rel = self._node_key(iid)
        text = self.tree.item(iid, "text")
        if not messagebox.askyesno("删除", f"确定删除 {text} ?\n{rel}",
                                   parent=self):
            return
        backend = self._backend_of(kind)
        try:
            backend.delete(rel)
            self._parent_iid_refresh(iid)
            self.set_status(f"已删除 {text}")
        except Exception as e:
            messagebox.showerror("删除", str(e), parent=self)

    def _refresh_tree_roots_keep(self):
        """简单全量刷新根下的第一层（新建操作后）"""
        for root_iid in ("L|", "W|"):
            if self.tree.exists(root_iid):
                self._populate(root_iid)

    # ---------------- 文件树搜索（弹出窗口模式）

    def _load_everything_dll(self):
        """返回 Everything64.dll ctypes 对象，失败返回 None"""
        if getattr(self, "_ev_dll_cache", None) is not None:
            return self._ev_dll_cache
        self._ev_dll_cache = False  # 标记已尝试
        import ctypes
        paths = [
            os.path.join(app_dir(), "Everything64.dll"),
            os.path.join(sys._MEIPASS, "Everything64.dll") if getattr(sys, "frozen", False) else "",
            os.path.join(app_dir(), "_internal", "Everything64.dll"),
            "Everything64.dll",
        ]
        for p in paths:
            if p and os.path.isfile(p):
                try:
                    dll = ctypes.WinDLL(p)
                    dll.Everything_SetSearchW.argtypes = [ctypes.c_wchar_p]
                    dll.Everything_SetRequestFlags.argtypes = [ctypes.c_uint32]
                    dll.Everything_QueryW.argtypes = [ctypes.c_bool]
                    dll.Everything_QueryW.restype = ctypes.c_bool
                    dll.Everything_GetNumResults.restype = ctypes.c_uint32
                    dll.Everything_GetResultFullPathNameW.argtypes = [
                        ctypes.c_uint32, ctypes.c_wchar_p, ctypes.c_uint32]
                    dll.Everything_SetMatchPath.argtypes = [ctypes.c_bool]
                    self._ev_dll_cache = dll
                    return dll
                except Exception:
                    continue
        return None

    # ---------------- 文件树搜索（弹出窗口 + Everything）

    def tree_search_popup(self, _=None):
        """F3 → 弹出搜索窗口，Everything 搜本地 + WebDAV 兜底"""
        import ctypes

        if not self.local and not self.wd:
            return

        # 找当前活跃的 Toplevel 作为父窗口（快速追加/设置等弹窗中也能正常弹出）
        parent = self
        for w in self.winfo_children():
            if isinstance(w, tk.Toplevel) and w.winfo_exists() and w.state() != "withdrawn":
                parent = w
                break

        win = tk.Toplevel(parent)
        win.title("搜索文件")
        # 鼠标位置居中
        mx, my = parent.winfo_pointerxy()
        win.update_idletasks()
        x = mx - win.winfo_width() // 2
        y = my - 50
        win.geometry(f"600x420+{max(x, 0)}+{max(y, 0)}")
        win.transient(parent)
        try:
            win.attributes("-topmost", True)
        except tk.TclError:
            pass
        win.resizable(True, True)

        # 搜索框
        top = ttk.Frame(win)
        top.pack(fill="x", padx=8, pady=(8, 4))
        ttk.Label(top, text="搜索:").pack(side="left")
        entry = tk.Entry(top, font=self._ui_font)
        entry.pack(fill="x", side="left", padx=4)
        entry.focus_set()
        _ensure_focus(win)
        count_label = ttk.Label(top, text="", width=10)
        count_label.pack(side="right", padx=(0, 4))

        # 结果列表
        frame = ttk.Frame(win)
        frame.pack(fill="both", expand=True, padx=8, pady=(0, 8))
        lb = tk.Listbox(frame, font=self._ui_font, selectmode="extended",
                        activestyle="none")
        sb = ttk.Scrollbar(frame, orient="vertical", command=lb.yview)
        lb.configure(yscrollcommand=sb.set)
        lb.pack(side="left", fill="both", expand=True)
        sb.pack(side="right", fill="y")

        results = []          # [(kind, rel, display, is_dir)]
        MAX_RESULTS = 100
        _search_after = None
        ev = self._load_everything_dll()
        local_root = os.path.abspath(self.local.root) if self.local else ""

        def do_search(*_):
            nonlocal _search_after
            q = entry.get().strip().lower()
            if not q:
                if _search_after:
                    win.after_cancel(_search_after)
                    _search_after = None
                lb.delete(0, "end")
                results.clear()
                count_label.config(text="")
                return
            if _search_after:
                win.after_cancel(_search_after)

            def _run():
                nonlocal _search_after
                _search_after = None
                lb.delete(0, "end")
                results.clear()

                # === Everything 搜本地（毫秒级）===
                if ev and self.local:
                    ev.Everything_SetMatchPath(True)
                    ev.Everything_SetRequestFlags(0x00000004)  # FULL_PATH_AND_FILE_NAME
                    ev_query = f'{q} path:"{local_root}"'
                    ev.Everything_SetSearchW(ev_query)
                    if ev.Everything_QueryW(True):
                        n = min(ev.Everything_GetNumResults(), MAX_RESULTS)
                        for i in range(n):
                            buf = ctypes.create_unicode_buffer(260)
                            ev.Everything_GetResultFullPathNameW(i, buf, 260)
                            fullpath = buf.value
                            if not fullpath:
                                continue
                            rel = (fullpath[len(local_root):]
                                   .lstrip("\\").replace("\\", "/"))
                            name = os.path.basename(fullpath)
                            is_dir = os.path.isdir(fullpath)
                            display = ("[" + name + "]") if is_dir else name
                            results.append(("L", rel, display, is_dir))

                # === WebDAV 兜底 ===
                if self.wd:
                    def scan_webdav(parent, prefix, depth=0):
                        if depth > 6 or len(results) >= MAX_RESULTS:
                            return
                        for iid in self.tree.get_children(parent):
                            if len(results) >= MAX_RESULTS:
                                return
                            tags = self.tree.item(iid, "tags")
                            name = self.tree.item(iid, "text")
                            is_dir = "dir" in tags
                            full = prefix + "/" + name if prefix else name
                            if q in name.lower():
                                _, rel = self._node_key(iid)
                                if rel:
                                    results.append(("W", rel, full, is_dir))
                            if is_dir:
                                scan_webdav(iid, full, depth + 1)
                    scan_webdav("W|", "", 0)

                for r in results:
                    kind_label = "[本地]" if r[0] == "L" else "[远程]"
                    lb.insert("end", f"  {kind_label}  {r[2]}")
                tail = "+" if len(results) >= MAX_RESULTS else ""
                count_label.config(text=f"{len(results)}{tail} 项")

            _search_after = win.after(150, _run)

        entry.bind("<KeyRelease>", do_search)

        def open_selected(_=None):
            sel = lb.curselection()
            if not sel:
                return
            idx = sel[0]
            if idx < len(results):
                kind, rel, _, is_dir = results[idx]
                if not is_dir and rel:
                    self.open_file(kind, rel,
                                   rel.split("/")[-1])
                    win.destroy()
                    # 主窗口到前台
                    try:
                        self.deiconify()
                        _ensure_focus(self)
                    except Exception:
                        pass

        lb.bind("<Double-1>", open_selected)
        lb.bind("<Return>", open_selected)
        win.bind("<Escape>", lambda e: win.destroy())
        win.protocol("WM_DELETE_WINDOW", win.destroy)

        # 初始搜索
        do_search()

    # ---------------- Markdown 自动补全

    #  移植自 dalekirkwood/markdown-autocomplete (Micro editor 插件)
    _MD_PATTERNS = [
        ("**", "****", 2, True),     # Bold: **→****
        ("~~", "~~~~", 2, True),     # Strikethrough
        ("![", "![]()", 3, True),    # Image
        ("`",  "``", 1, True),       # Inline code
        ("```", "```\n\n```", 4, True),  # Code block
        ("- [", "- [ ] ", 0, True),  # Checklist
    ]
    _MD_PAIRS = {"(": ")", "{": "}", "[": "]", '"': '"', "'": "'"}

    def _md_on_keypress(self, event):
        """Markdown 自动补全：成对展开 + 成对标点"""
        if not self.cfg.md_autocomplete:
            return
        try:
            if not event.char or event.state & 0x4:
                return
            ch = event.char
            if len(ch) != 1 or not ch.isprintable():
                return
            text = event.widget
            if not isinstance(text, tk.Text):
                return
            ch = event.char
            idx = text.index("insert")
            line = text.get(f"{idx} linestart", f"{idx} lineend")
            col = int(idx.split(".")[1])

            # 自动成对标点
            if ch in self._MD_PAIRS:
                text.edit_separator()
                next_char = text.get(idx) if col < len(line) else ""
                if not next_char or next_char in " \t\n)]}":
                    text.insert(idx, ch + self._MD_PAIRS[ch])
                    text.mark_set("insert", f"{idx}+1c")
                return "break"

            # 检测模式触发
            for trigger, insert, cursor_off, _ in self._MD_PATTERNS:
                tlen = len(trigger)
                if col >= tlen:
                    before = line[col - tlen:col]
                    if before == trigger:
                        # 跳过重复触发（下一个字符已经是闭符）
                        if trigger == "**" and line[col:col+2] == "**":
                            continue
                        if trigger == "~~" and line[col:col+2] == "~~":
                            continue
                        if trigger == "`":
                            if col < len(line) and line[col] == "`":
                                continue
                            if col >= 2 and line[col-3:col] == "```":
                                continue  # 由 ``` 模式处理
                        if trigger == "```" and line[col:col+3] == "```":
                            continue

                        text.edit_separator()
                        # 删掉触发字符 → 插入补全文本
                        text.delete(f"{idx} - {tlen} chars", idx)
                        text.insert(idx, insert)
                        # 光标移到中间
                        delta = len(insert) - cursor_off
                        new_pos = f"{idx} - {delta} chars"
                        text.mark_set("insert", new_pos)
                        return "break"
        except tk.TclError:
            pass

    def _md_on_enter(self, event):
        """Markdown 列表延续：Enter 后自动续写 - 或数字序号。
        KeyPress-Return 触发时新行尚未创建，读当前行判断，在新行插入补全。"""
        if not self.cfg.md_autocomplete:
            return
        try:
            text = event.widget
            if not isinstance(text, tk.Text):
                return
            idx = text.index("insert")
            line = int(idx.split(".")[0])
            if line < 1:
                return
            cur = text.get(f"{line}.0", f"{line}.end")

            # 检测当前行是否为空标识符行 → 清理当前行并换行
            m_empty = None
            for p in ("- ", "-", "*", "+"):
                if cur.strip() == p:
                    m_empty = p
                    break
            m_num_empty = None
            import re
            num_match = re.match(r"^(\s*)(\d+)\.\s*$", cur)
            if num_match:
                m_num_empty = num_match
            if m_empty or m_num_empty:
                text.edit_separator()
                text.delete(f"{line}.0", f"{line}.0 lineend+1c")
                return "break"

            # 续编号列表：当前行有 "1. ..." → 新行续 "2. "
            m = re.match(r"^(\s*)(\d+)\.\s+(.+)", cur)
            if m:
                indent, num = m.group(1), int(m.group(2))
                text.edit_separator()
                text.insert(idx, f"\n{indent}{num + 1}. ")
                return "break"

            # 续无序列表：当前行有 "- " / "* " / "+ " → 续相同符号
            m = re.match(r"^(\s*)([-*+])\s+(.+)", cur)
            if m:
                indent, marker = m.group(1), m.group(2)
                text.edit_separator()
                text.insert(idx, f"\n{indent}{marker} ")
                return "break"
        except tk.TclError:
            pass

    def _bind_md_autocomplete(self, text_widget):
        """绑定自动补全到编辑器 Text"""
        text_widget.bind("<KeyPress>", self._md_on_keypress, add="+")
        text_widget.bind("<KeyPress-Return>", self._md_on_enter, add="+")

    def _draft_calc_on_enter(self, event):
        """草稿行内计算：= 前缀行回车时求值并替换为 '= expr = result'。

        支持修改已形成算式后重算：行已是 '= expr = result' 形式时，提取
        原始 expr 重新求值并覆盖旧结果（第二个 = 只可能是结果分隔符，
        因为求值器 AST 白名单不含比较运算符）。
        """
        if not self.cfg.draft_calc:
            return
        text = event.widget
        st = self.tabs.get("draft|draft")
        if not st or st.text is not text:
            return
        idx = text.index("insert")
        line_num = int(idx.split(".")[0])
        line = text.get(f"{line_num}.0", f"{line_num}.end")
        if not line.startswith("="):
            return
        # 跳过 ==（markdown 标题）和 =>（箭头）和空 =
        if line.startswith("==") or line.startswith("=>"):
            return
        expr = line[1:].strip()  # 取第一个 = 之后的内容
        if not expr:
            return
        # 已计算结果行（'expr = result'）：取左半边表达式重新计算
        parts = expr.rsplit("=", 1)
        if len(parts) == 2:
            cand, rest = parts[0].strip(), parts[1].strip().lower()
            is_result = rest in ("inf", "-inf", "+inf", "nan")
            if not is_result:
                try:
                    float(rest)
                    is_result = True
                except ValueError:
                    pass
            if is_result and cand:
                expr = cand
        global _last_ans
        try:
            # 支持 ^ 作为幂运算符，支持 ans 变量引用上次结果
            context = {"ans": _last_ans} if _last_ans is not None else {}
            result = _safe_eval(expr.replace("^", "**"), context)
            _last_ans = result
            if isinstance(result, float) and result == int(result):
                result_str = str(int(result))
            else:
                result_str = f"{result:.10g}"
            new_line = f"= {expr} = {result_str}"
            text.edit_separator()
            text.delete(f"{line_num}.0", f"{line_num}.end")
            text.insert(f"{line_num}.0", new_line)
            text.mark_set("insert", f"{line_num}.end")
        except Exception:
            pass  # 静默忽略无效表达式

    # ---------------- 标签编辑

    def _init_draft_tab(self):
        """启动时创建唯一的永久草稿标签（kind=draft，不可关闭，实时保存）"""
        key = "draft|draft"
        if key in self.tabs:
            return  # 已存在
        content = ""
        if os.path.exists(SCRATCH_PATH):
            try:
                with open(SCRATCH_PATH, encoding="utf-8") as f:
                    content = f.read()
            except Exception:
                pass
        frame = ttk.Frame(self.nb)
        text = tk.Text(frame, wrap=self._wrap_mode(), undo=True,
                       font=self._mono, bg="#FFFEF5", padx=6, pady=4)
        vsb = ttk.Scrollbar(frame, orient="vertical", command=text.yview)
        ln = LineNumberBar(frame, text, font=self._mono)
        text.configure(yscrollcommand=lambda *a: (vsb.set(*a), ln.redraw()))
        ln.grid(row=0, column=0, sticky="ns")
        text.grid(row=0, column=1, sticky="nsew")
        vsb.grid(row=0, column=2, sticky="ns")
        frame.rowconfigure(0, weight=1)
        frame.columnconfigure(1, weight=1)
        if content:
            text.insert("1.0", content)
            text.edit_modified(True)
        st = TabState(frame, text, "draft", key, "草稿")
        st.dirty = bool(content)
        self.tabs[key] = st
        self.nb.add(frame, text=self._tab_label(st))
        self.nb.select(frame)
        text.bind("<<Modified>>", lambda e, k=key: (self._on_modified(k),
                                                     self._save_scratch()))
        text.bind("<KeyRelease>", lambda e, s=st: self.update_cursor(s), add="+")
        text.bind("<ButtonRelease-1>", lambda e, s=st: self.update_cursor(s), add="+")
        self._bind_md_autocomplete(text)
        text.bind("<KeyPress-Return>", self._draft_calc_on_enter, add="+")
        self.after_idle(ln.redraw)
        self.update_cursor(st)
        if self._empty_hint.winfo_exists():
            self._empty_hint.place_forget()
        self.set_status("草稿 — 随时记录，自动保存，= 前缀行自动计算")

    def _create_temp_tab(self, content=""):
        """Ctrl+N 新建临时标签（kind=temp，可关闭，关闭时决定是否保存）"""
        self._scratch_seq += 1
        key = f"temp|{self._scratch_seq}"
        name = f"未命名{self._scratch_seq}"
        frame = ttk.Frame(self.nb)
        text = tk.Text(frame, wrap=self._wrap_mode(), undo=True,
                       font=self._mono, bg="#FAFDFF", padx=6, pady=4)
        vsb = ttk.Scrollbar(frame, orient="vertical", command=text.yview)
        ln = LineNumberBar(frame, text, font=self._mono)
        text.configure(yscrollcommand=lambda *a: (vsb.set(*a), ln.redraw()))
        ln.grid(row=0, column=0, sticky="ns")
        text.grid(row=0, column=1, sticky="nsew")
        vsb.grid(row=0, column=2, sticky="ns")
        frame.rowconfigure(0, weight=1)
        frame.columnconfigure(1, weight=1)
        if content:
            text.insert("1.0", content)
            text.edit_modified(False)
        st = TabState(frame, text, "temp", key, name)
        st.dirty = False
        self.tabs[key] = st
        self.nb.add(frame, text=self._tab_label(st))
        self.nb.select(frame)
        text.bind("<<Modified>>", lambda e, k=key: self._on_modified(k))
        text.bind("<KeyRelease>", lambda e, s=st: self.update_cursor(s), add="+")
        text.bind("<ButtonRelease-1>", lambda e, s=st: self.update_cursor(s), add="+")
        self._bind_md_autocomplete(text)
        self.after_idle(ln.redraw)
        self.update_cursor(st)
        if self._empty_hint.winfo_exists():
            self._empty_hint.place_forget()
        self.set_status(f"{name} — Ctrl+S 保存为文件")
        self._refresh_temp_tree()

    def _save_scratch(self):
        """永久草稿实时保存到 data/__scratch.md"""
        st = self.tabs.get("draft|draft")
        if not st:
            return
        try:
            content = st.text.get("1.0", "end-1c")
            with open(SCRATCH_PATH, "w", encoding="utf-8") as f:
                f.write(content)
            st.text.edit_modified(False)  # 重置 modified flag，确保下次输入再次触发
        except Exception:
            pass  # 保存失败不打扰用户

    def _scratch_close(self, key):
        """关闭临时标签（kind=temp），询问保存或丢弃。"""
        st = self.tabs.get(key)
        if not st:
            return
        if st.dirty:
            r = messagebox.askyesnocancel(
                "临时标签", f"「{st.custom_label or st.name}」中有内容，要另存为文件吗？\n"
                "是 = 另存为文件  否 = 丢弃  取消 = 不关闭",
                parent=self)
            if r is None:
                return
            if r:
                self._scratch_save_as(key)
                if key not in self.tabs:  # 已转为本地标签（key 被替换）
                    return
        # 关闭前自动保存到缓冲区（仅未保存的内容，已显式保存的不重复备份）
        if st.dirty:
            self._save_to_unsaved(st)
        # 清理
        self.nb.forget(st.frame)
        del self.tabs[key]
        st.frame.destroy()
        self._refresh_temp_tree()

    def _tab_key(self, kind, rel):
        return f"{kind}|{rel}"

    def _update_tab_label(self, st):
        """更新 Notebook 标签栏中指定 TabState 的显示文字"""
        idx = self.nb.index(st.frame)
        self.nb.tab(idx, text=self._tab_label(st))

    def _tab_label(self, st):
        name = st.custom_label or st.name
        if len(name) > 25:
            name = name[:22] + "…"
        return name + (" *" if st.dirty else "")

    def open_file(self, kind, rel, name):
        key = self._tab_key(kind, rel)
        if key in self.tabs:
            self.nb.select(self.tabs[key].frame)
            return
        backend = self._backend_of(kind)
        try:
            content = backend.read(rel)
        except Exception as e:
            messagebox.showerror("打开", str(e), parent=self)
            return
        frame = ttk.Frame(self.nb)
        text = tk.Text(frame, wrap=self._wrap_mode(), undo=True,
                       font=self._mono)
        vsb = ttk.Scrollbar(frame, orient="vertical", command=text.yview)
        hsb = ttk.Scrollbar(frame, orient="horizontal", command=text.xview)
        ln = LineNumberBar(frame, text)
        text.configure(
            yscrollcommand=lambda *a: (vsb.set(*a), ln.redraw()),
            xscrollcommand=hsb.set)
        ln.grid(row=0, column=0, sticky="ns")
        text.grid(row=0, column=1, sticky="nsew")
        vsb.grid(row=0, column=2, sticky="ns")
        hsb.grid(row=1, column=1, sticky="ew")
        frame.rowconfigure(0, weight=1)
        frame.columnconfigure(1, weight=1)
        text.insert("1.0", content)
        text.edit_modified(False)
        st = TabState(frame, text, kind, rel, name)
        self.tabs[key] = st
        self.nb.add(frame, text=self._tab_label(st))
        self.nb.select(frame)
        text.bind("<<Modified>>", lambda e, k=key: self._on_modified(k))
        text.bind("<KeyRelease>", lambda e: self.update_cursor(st), add="+")
        text.bind("<ButtonRelease-1>", lambda e: self.update_cursor(st),
                  add="+")
        self._bind_md_autocomplete(text)
        self.after_idle(ln.redraw)
        self.update_cursor(st)
        self.set_status(f"已打开 {name}")

    def _reload_current_file(self, event=None):
        """F5 / Ctrl+R — 从后端重新读取当前文件标签内容（仅 local/webdav）"""
        st = self.current_tab()
        if not st or st.kind not in ("L", "W"):
            return
        backend = self._backend_of(st.kind)
        if not backend:
            return
        try:
            new_content = backend.read(st.rel)
        except Exception as e:
            self.set_status(f"重载失败: {e}")
            return
        # 保留光标位置
        idx = st.text.index("insert")
        st.text.delete("1.0", "end")
        st.text.insert("1.0", new_content)
        st.text.edit_modified(False)
        st.dirty = False
        self._update_tab_label(st)
        try:
            st.text.mark_set("insert", idx)
            st.text.see("insert")
        except tk.TclError:
            pass
        self.set_status(f"已重载 {st.name}")

    def _reload_matching_tab(self, kind, rel):
        """追加后自动刷新已打开的目标文件标签"""
        key = self._tab_key(kind, rel)
        st = self.tabs.get(key)
        if not st or st.kind not in ("L", "W"):
            return
        backend = self._backend_of(kind)
        if not backend:
            return
        try:
            new_content = backend.read(rel)
        except Exception:
            return
        idx = st.text.index("insert")
        st.text.delete("1.0", "end")
        st.text.insert("1.0", new_content)
        st.text.edit_modified(False)
        st.dirty = False
        self._update_tab_label(st)
        try:
            st.text.mark_set("insert", idx)
            st.text.see("insert")
        except tk.TclError:
            pass

    def _open_file_dialog(self):
        """文件→打开文件：支持多选，逐个导入"""
        paths = filedialog.askopenfilenames(
            parent=self,
            title="打开文件",
            filetypes=[("Markdown / 文本", "*.md *.txt *.log"),
                       ("所有文件", "*.*")])
        if paths:
            for fp in paths:
                if os.path.isfile(fp):
                    self._open_external_file(fp)

    def _open_external_file(self, filepath):
        """通过「文件→打开」或命令行传入的绝对路径打开文件。
        直接读取内容，不经过 local backend（避免路径比对边界情况）。"""
        filepath = os.path.normpath(os.path.abspath(filepath))
        name = os.path.basename(filepath)
        try:
            with open(filepath, "r", encoding="utf-8") as f:
                content = f.read()
        except Exception as e:
            messagebox.showerror("打开", f"无法读取文件:\n{filepath}\n\n{e}", parent=self)
            return
        self._create_temp_tab(content=content)
        # 更新标签为文件名
        last_key = f"temp|{self._scratch_seq}"
        if last_key in self.tabs:
            st = self.tabs[last_key]
            st.name = name
            idx = self.nb.index(st.frame)
            self.nb.tab(idx, text=self._tab_label(st))

    def _poll_open_queue(self):
        """定期检查队列文件，处理其他实例发来的文件路径"""
        try:
            if os.path.exists(OPEN_QUEUE):
                with open(OPEN_QUEUE, "r", encoding="utf-8") as f:
                    paths = [l.strip() for l in f.readlines() if l.strip()]
                os.remove(OPEN_QUEUE)
                for p in paths:
                    if os.path.exists(p):
                        self.deiconify()
                        self._open_external_file(p)
        except Exception:
            pass
        self.after(1000, self._poll_open_queue)

    def _on_modified(self, key):
        st = self.tabs.get(key)
        if st and st.text.edit_modified():
            if not st.dirty:
                st.dirty = True
                idx = self.nb.index(st.frame)
                self.nb.tab(idx, text=self._tab_label(st))

    def _is_current_tab_widget(self, widget):
        st = self.current_tab()
        if not st:
            return False
        w = widget
        while w is not None:
            if w is st.text:
                return True
            w = getattr(w, "master", None)
        return False

    def _on_ctrl_s(self, event):
        if not self._is_current_tab_widget(event.widget):
            return
        st = self.current_tab()
        if st and st.kind == "scratch":
            self._scratch_close(st.rel)  # 弹另存对话框
        else:
            self.save_current()

    def _on_ctrl_w(self, event):
        self.close_current_tab()

    def _on_ctrl_n(self, event):
        """Ctrl+N: 新建临时标签（可关闭，关闭时决定是否保存）"""
        self._create_temp_tab()

    def current_tab(self):
        sel = self.nb.select()
        if not sel:
            return None
        for st in self.tabs.values():
            if str(st.frame) == sel:
                return st
        return None

    def update_cursor(self, st=None):
        st = st or self.current_tab()
        if not st:
            self.cursor_var.set("")
            return
        try:
            line, col = st.text.index("insert").split(".")
            self.cursor_var.set(f"行 {line}，列 {int(col) + 1}")
        except tk.TclError:
            pass

    def open_preview(self):
        st = self.current_tab()
        if not st:
            self.set_status("请先打开一个文件再预览")
            return
        if self._preview:
            self._preview.close()
            self._preview = None
        self._preview = BrowserPreview(self, st)


    # ---------------- 文本搜索（Ctrl+F）

    def _search_toggle(self, event=None):
        if self.search_bar.winfo_ismapped():
            self._search_close()
        else:
            self.search_bar.pack(fill="x", side="bottom",
                                 before=self.status_bar)
            self.search_entry.focus_set()
            self.search_entry.selection_range(0, "end")

    def _search_exec(self, forward=True):
        st = self.current_tab()
        if not st:
            return
        q = self.search_entry.get()
        st.text.tag_configure("search_hl", background="#FFEB3B")
        st.text.tag_remove("search_hl", "1.0", "end")
        if not q:
            self.search_count.config(text="")
            return
        # 高亮所有匹配
        count = 0
        pos = "1.0"
        while True:
            pos = st.text.search(q, pos, "end", nocase=True)
            if not pos:
                break
            end = f"{pos}+{len(q)}c"
            st.text.tag_add("search_hl", pos, end)
            count += 1
            pos = end
        self.search_count.config(
            text=f"{count} 处" if count else "无匹配")
        if not count:
            return
        # 跳到当前位置后第一个匹配
        cur = self.search_pos
        found = st.text.search(q, cur, "end", nocase=True)
        if not found:
            found = st.text.search(q, "1.0", "end", nocase=True)
        if found:
            self.search_pos = f"{found}+{len(q)}c"
            st.text.see(found)
            st.text.tag_add("sel", found, self.search_pos)
        st.text.tag_raise("sel")

    def _search_next(self, event=None):
        self._search_exec(True)

    def _search_prev(self, event=None):
        st = self.current_tab()
        if not st:
            return
        q = self.search_entry.get()
        if not q:
            return
        st.text.tag_remove("sel", "1.0", "end")
        cur = self.search_pos
        found = st.text.search(q, cur, "1.0", nocase=True,
                               backwards=True)
        if not found:
            found = st.text.search(q, "end", "1.0", nocase=True,
                                   backwards=True)
        if found:
            self.search_pos = found
            st.text.see(found)
            st.text.tag_add("sel", found, f"{found}+{len(q)}c")

    def _search_close(self, event=None):
        st = self.current_tab()
        if st:
            st.text.tag_remove("search_hl", "1.0", "end")
        self.search_bar.pack_forget()
        self.focus_set()

    def save_current(self):
        st = self.current_tab()
        if not st:
            return
        # 临时标签 Ctrl+S → 另存为
        if st.kind == "temp":
            key = st.rel
            self._scratch_save_as(key)
            return
        if not st.dirty:
            self.set_status("无需保存")
            return
        content = st.text.get("1.0", "end-1c")
        backend = self._backend_of(st.kind)
        try:
            backend.write(st.rel, content)
            st.dirty = False
            idx = self.nb.index(st.frame)
            self.nb.tab(idx, text=self._tab_label(st))
            st.text.edit_modified(False)
            self.set_status(f"已保存 {st.name}")
        except Exception as e:
            messagebox.showerror("保存", str(e), parent=self)

    def _scratch_save_as(self, key):
        """临时标签另存为文件（Ctrl+S 触发或关闭时选择保存）"""
        st = self.tabs.get(key)
        if not st:
            return
        path = filedialog.asksaveasfilename(
            parent=self, defaultextension=".md",
            filetypes=[("Markdown", "*.md"), ("文本", "*.txt"),
                       ("所有文件", "*.*")],
            title="保存临时标签为")
        if not path:
            return
        try:
            full = st.text.get("1.0", "end-1c")
            path = os.path.abspath(path)
            if self.local and path.startswith(os.path.abspath(self.local.root)):
                rel = os.path.relpath(path, self.local.root).replace("\\", "/")
                self.local.write(rel, full)
                new_key = self._tab_key("local", rel)
                st.kind = "local"
                st.rel = rel
                st.name = os.path.basename(path)
                st.dirty = False
                st.text.edit_modified(False)
                del self.tabs[key]
                self.tabs[new_key] = st
                self.nb.tab(st.frame, text=self._tab_label(st))
                self._refresh_tree_roots()
                self.set_status(f"已保存并转为管理: {os.path.basename(path)}")
                st.text.unbind("<<Modified>>")
                st.text.bind("<<Modified>>", lambda e, k=new_key: self._on_modified(k))
            else:
                # 保存到库外：写文件 → 关旧标签 → 以文件方式打开 → 刷新树
                with open(path, "w", encoding="utf-8") as f:
                    f.write(full)
                fname = os.path.basename(path)
                saved_at = datetime.now().strftime("%Y-%m-%d %H:%M")
                # 存到 temp_cache（文件名 + 时间戳），供重启后定位
                cache = getattr(self.cfg, "temp_cache", {}) or {}
                cache[fname] = {"saved": saved_at}
                self.cfg.data["temp_cache"] = cache
                self.cfg.save()
                # 关闭旧临时标签
                self.nb.forget(st.frame)
                del self.tabs[key]
                st.frame.destroy()
                # 以文件方式打开新标签（脱离临时状态）
                self._open_external_file(path)
                # 刷新临时树（_refresh_temp_tree 从 temp_cache 读取缓存条目）
                self._refresh_temp_tree()
                self.set_status(f"已保存为 {fname}")
        except Exception as e:
            messagebox.showerror("保存", str(e), parent=self)

    def close_current_tab(self):
        st = self.current_tab()
        if st:
            if st.kind == "draft":
                return  # 永久草稿不可关闭
            elif st.kind == "temp":
                self._scratch_close(st.rel)
            else:
                self._close_tab(st)

    def _close_tab(self, st):
        if st.dirty:
            r = messagebox.askyesnocancel(
                "关闭", f"{st.name} 未保存，是否保存?", parent=self)
            if r is None:
                return
            if r:
                content = st.text.get("1.0", "end-1c")
                backend = self._backend_of(st.kind)
                try:
                    backend.write(st.rel, content)
                    st.dirty = False
                except Exception as e:
                    messagebox.showerror("保存", str(e), parent=self)
                    return
        self.nb.forget(st.frame)
        for k, v in list(self.tabs.items()):
            if v is st:
                del self.tabs[k]
                break
        st.frame.destroy()

    # ---------------- 追加目标管理

    def add_append_target(self, kind, rel):
        """树右键: 把文件加入追加目标列表（去重，持久化到 config）"""
        t = {"type": "webdav" if kind == "W" else "local", "path": rel}
        targets = self.cfg.data.setdefault("append_targets", [])
        if not any(x.get("type") == t["type"] and x.get("path") == t["path"]
                   for x in targets):
            targets.append(t)
        self.cfg.data["append_target"] = dict(t)   # 顺便设为当前目标
        try:
            self.cfg.save()
        except Exception as e:
            self.set_status(f"配置保存失败: {e}")
            return
        self.set_status(
            f"已添加追加目标: {rel.split('/')[-1]}（共 {len(targets)} 个）")

    def append_text(self, target, text):
        kind, rel = target
        backend = self._backend_of("W" if kind == "webdav" else "L")
        if not backend:
            raise BackendError("后端不可用（未配置?）")
        with self.append_lock:
            backend.append(rel, text)

    def open_quick_append(self, preset_text="", source="", title="", url=""):
        QuickAppendDialog(self, preset_text, source, title, url)

    # ---------------- 全局热键摘录

    def _start_hotkey(self):
        if not HAS_WIN32:
            return
        self._stop_hotkey()
        hk = (self.cfg.hotkey or "").strip()
        if hk and IS_WINDOWS:
            self.hotkey_thread = HotkeyThread(hk, self.on_hotkey, hotkey_id=100)
            self.hotkey_thread.start()
        wk = (self.cfg.wake_hotkey or "").strip()
        if wk and IS_WINDOWS:
            self.wake_thread = HotkeyThread(wk, self.on_wake_hotkey, hotkey_id=101)
            self.wake_thread.start()

    def _stop_hotkey(self):
        if self.hotkey_thread:
            self.hotkey_thread.stop()
            self.hotkey_thread = None
        if self.wake_thread:
            self.wake_thread.stop()
            self.wake_thread = None

    def on_hotkey(self):
        """热键线程回调 → 回到主线程 → 调用 getsel 获取选中文本"""
        if self.hotkey_paused:
            return
        self.after(0, self._do_hotkey_capture)

    def _do_hotkey_capture(self):
        """后台线程抓取选中文本（避免 subprocess.run 阻塞主线程 ~300ms）"""
        threading.Thread(target=self._capture_worker, daemon=True).start()

    def _capture_worker(self):
        """后台线程：getsel 子进程（文本 + URL 一并获取）→ 主线程弹窗"""
        text, source, title, url = "", "", "", None
        try:
            if HAS_WIN32:
                # ① getsel 子进程（文本 + URL 由 AHK 一并获取，Python 不再碰 UIA/COM）
                base = os.path.dirname(sys.executable) if getattr(
                    sys, "frozen", False) else app_dir()
                getsel_exe = os.path.join(base, "getsel-ahk.exe")
                getsel_ahk = os.path.join(base, "getsel.ahk")
                raw = ""
                if os.path.exists(getsel_exe) and os.path.exists(getsel_ahk):
                    result = subprocess.run(
                        [getsel_exe, getsel_ahk],
                        capture_output=True, text=True, timeout=3,
                        creationflags=subprocess.CREATE_NO_WINDOW if HAS_WIN32 else 0)
                    if result.returncode == 0 and result.stdout.strip():
                        raw = result.stdout.strip()
                # ② 拆分文本和 URL（getsel.ahk v3 输出格式：文本\n---URL---\nurl）
                if raw:
                    text, sep, url_part = raw.partition("\n---URL---\n")
                    if sep:
                        url = url_part or None
                    else:
                        text = raw
                # ③ 从选中窗口获取来源信息（进程名/标题）
                hwnd = win32gui.GetForegroundWindow()
                if hwnd:
                    source = get_process_name(hwnd)
                    try:
                        title = win32gui.GetWindowText(hwnd) or ""
                    except Exception:
                        pass
        except Exception:
            pass
        self.after(0, self.open_quick_append, text, source, title, url)

    def on_wake_hotkey(self):
        """唤醒热键回调：无论窗口处于最小化/托盘/隐藏 何种状态，拉到前台。"""
        self.after(0, self._wake_to_front)

    def _wake_to_front(self):
        try:
            self.deiconify()
            self.lift()
            self.attributes("-topmost", True)
            self.update()
            self.attributes("-topmost", False)
            self.focus_force()
        except Exception:
            pass

    # ---------------- 设置/状态/退出

    def open_settings(self):
        SettingsDialog(self)

    def apply_config(self):
        self._build_backends()
        self._refresh_tree_roots()
        # 动态切换树位置（无需重启）
        self._main.forget(self._left)
        if self.cfg.tree_position == "right":
            self._main.add(self._left, weight=0)
        else:
            self._main.insert(0, self._left, weight=0)
        self._start_hotkey()
        self._bind_preview_hotkey()
        self._bind_float_hotkey()
        self.set_status("设置已应用")

    def toggle_float(self):
        """快捷键切换悬浮模式：置顶 + 半透明 + 极简（隐藏侧栏/状态栏）"""
        was_top = self.attributes("-topmost")
        if not was_top:
            # ── 进入悬浮模式 ──
            self.attributes("-topmost", True)
            self.attributes("-alpha", float(getattr(self.cfg, "float_alpha", 0.88)))
            self._main.forget(self._left)
            self.status_bar.pack_forget()
            if self.search_bar.winfo_ismapped():
                self.search_bar.pack_forget()
            self._float_hidden = True
            self.set_status("悬浮极简: ON")
        else:
            # ── 退出悬浮模式 ──
            self.attributes("-topmost", False)
            self.attributes("-alpha", 1.0)
            if self.cfg.tree_position == "right":
                self._main.add(self._left, weight=0)
            else:
                self._main.insert(0, self._left, weight=0)
            self.status_bar.pack(fill="x", side="bottom")
            self._float_hidden = False
            self.set_status("悬浮极简: OFF")
        # 1.5 秒后恢复状态栏文字
        self.after(1500, lambda: self.set_status("就绪"))

    def set_status(self, msg):
        self.status_var.set(msg)

    def on_close(self):
        """关闭主窗口 = 最小化到托盘（托盘不可用时直接退出）"""
        if not self.tray:
            self._real_quit()
            return
        self.withdraw()
        if not self._tray_hinted:
            self._tray_hinted = True
            try:
                self.tray.notify("已最小化到托盘，右键图标可退出",
                                 "QuickNote")
            except Exception:
                pass


# ---------------------------------------------------------------- 自测

def selftest():
    print("[1] 配置加载/保存")
    cfg = Config.load()
    print("    OK ->", CONFIG_PATH)

    print("[2] 模板渲染")
    out = render_note(DEFAULT_TEMPLATE, "测试内容",
                      "chrome.exe", "某标题", "https://example.com")
    assert "测试内容" in out and "chrome.exe" in out \
        and "https://example.com" in out
    out2 = render_note(DEFAULT_TEMPLATE, "手动追加")
    assert "手动追加" in out2 and "来自" not in out2
    print("    OK")

    print("[3] 本地后端")
    import tempfile
    d = tempfile.mkdtemp()
    lb = LocalBackend(d)
    lb.write("a/b.txt", "hello")
    assert lb.read("a/b.txt") == "hello"
    lb.append("a/b.txt", "+world")
    assert lb.read("a/b.txt") == "hello+world"
    names = [n for n, _ in lb.list_dir("")]
    assert "a" in names
    lb.mkdir("c")
    lb.rename("c", "c2")
    lb.delete("a/b.txt")
    print("    OK")

    print("[4] 热键解析")
    mods, vk = parse_hotkey("ctrl+alt+q")
    assert vk == ord("Q") and mods == (0x0002 | 0x0001)
    mods, vk = parse_hotkey("ctrl+shift+f5")
    assert vk == 0x74
    assert tk_hotkey_seq("ctrl+alt+q") == "<Control-Alt-q>"
    assert tk_hotkey_seq("ctrl+p") == "<Control-p>"
    assert tk_hotkey_seq("ctrl+shift+f5") == "<Control-Shift-F5>"
    print("    OK")

    print("[5] WebDAV")
    wd_cfg = cfg.webdav
    if wd_cfg.get("url"):
        wd = WebDavBackend(wd_cfg["url"], wd_cfg.get("user", ""),
                           wd_cfg.get("password", ""), wd_cfg.get("root", ""))
        entries = wd.list_dir("")
        print(f"    OK, 根目录 {len(entries)} 项")
    else:
        print("    跳过（未配置 webdav.url）")

    print("[6] Markdown 渲染")
    import markdown as _md
    html = _md.markdown("# 标题\n\n- 甲\n- 乙\n",
                        extensions=["tables", "fenced_code"])
    assert "<h1>" in html and "<li>" in html
    from tkinterweb import HtmlFrame  # noqa: F401
    print("    OK")

    print("[7] frontmatter 剥离")
    sample = "---\nurl: https://example.com\ntitle: 测试标题\n---\n正文内容"
    body, meta = strip_frontmatter(sample)
    assert body.strip() == "正文内容"
    assert meta.get("title") == "测试标题" and "example.com" in meta.get("url", "")
    body2, meta2 = strip_frontmatter("无头matter")
    assert meta2 == {} and body2 == "无头matter"
    print("    OK")
    print("SELFTEST PASS")


def smoke():
    app = QuickNoteApp()
    app.after(1000, app._real_quit)   # 走正常退出路径（停热键+托盘）
    app.mainloop()
    print("SMOKE OK")


def main():
    if "--selftest" in sys.argv:
        selftest()
        return
    if "--smoke" in sys.argv:
        smoke()
        return
    if "--register-md" in sys.argv:
        register_md_association()
        return
    if "--unregister-md" in sys.argv:
        unregister_md_association()
        return

    # 提取命令行中的文件路径（排除 flag 参数和 exe 路径）
    file_args = [a for a in sys.argv[1:]
                 if not a.startswith("-") and a != sys.argv[0]]

    # 单实例检测
    is_first, mutex_h = check_single_instance()
    if not is_first:
        # 非首次实例：如果有文件参数，写入队列让已有实例打开
        if file_args:
            try:
                os.makedirs(os.path.dirname(OPEN_QUEUE), exist_ok=True)
                with open(OPEN_QUEUE, "a", encoding="utf-8") as f:
                    for p in file_args:
                        f.write(p + "\n")
            except Exception:
                pass
        bring_existing_to_front()
        return

    minimized = "--minimized" in sys.argv
    app = QuickNoteApp(minimized=minimized, mutex_handle=mutex_h)
    # 启动时打开命令行传入的文件
    for fp in file_args:
        if os.path.exists(fp):
            app.after(1500, lambda p=fp: app._open_external_file(p))
    app.mainloop()


if __name__ == "__main__":
    main()
