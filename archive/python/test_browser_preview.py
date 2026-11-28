#!/usr/bin/env python3
"""直接测试 BrowserPreview 是否能打开"""
import sys, os
sys.path.insert(0, os.path.dirname(__file__))
import quicknote

# 模拟最小环境
data_dir = quicknote.data_dir()
os.makedirs(data_dir, exist_ok=True)

# 创建测试 md
test_file = os.path.join(data_dir, "test_preview.md")
with open(test_file, "w", encoding="utf-8") as f:
    f.write("# 测试\n\n这是一段测试内容。\n\n```python\nprint('ok')\n```")

# 尝试创建 BrowserPreview（需要 tk 根窗口）
import tkinter as tk
root = tk.Tk()
root.withdraw()

# 模拟一个 TabState
class FakeText:
    def get(self, *args):
        return "# 测试\n\n这是一段测试内容。\n\n```python\nprint('ok')\n```"
    def edit_modified(self):
        return False

class FakeSt:
    name = "test.md"
    kind = "local"
    rel = "test.md"
    text = FakeText()
    frame = tk.Frame(root)

class FakeApp:
    def after(self, ms, cb):
        pass
    def set_status(self, msg):
        print(f"[status] {msg}")
    def _tab_key(self, kind, rel):
        return f"{kind}|{rel}"

try:
    app = FakeApp()
    preview = quicknote.BrowserPreview(app, FakeSt())
    print("BrowserPreview 创建成功!")
    print(f"  _path = {preview._path}")
    print(f"  _profile_dir = {preview._profile_dir}")
    print(f"  _browser = {preview._browser}")
    root.after(3000, lambda: (preview.close(), root.destroy()))
    root.mainloop()
except Exception as e:
    print(f"ERROR: {e}")
    import traceback
    traceback.print_exc()
