#!/usr/bin/env python3
"""打开预览 - 完整测试"""
import sys, os
sys.path.insert(0, os.path.dirname(__file__))

# 模拟 quicknote.py 的初始化
os.environ.setdefault("QUICKNOTE_TEST", "1")

import quicknote

# 确保配置和应用完整启动
app = quicknote.QuickNoteApp()
app.update()
app.update_idletasks()

print(f"主窗口: {app.winfo_x()}, {app.winfo_y()}, {app.winfo_width()}x{app.winfo_height()}")
print(f"local: {app.local.root if app.local else 'None'}")

# 自动打开测试文件
test_md = os.path.join(app.local.root, "_test_preview.md")
with open(test_md, "w", encoding="utf-8") as f:
    f.write("# 预览测试\n\n内容测试。\n")

app.open_file("L", "_test_preview.md", "_test_preview.md")
app.update()
app.update_idletasks()

# 等一会让标签加载
import time
time.sleep(0.5)
app.update()

# 打开预览
print("正在打开预览...")
try:
    app.open_preview()
    print("open_preview 返回成功")
except Exception as e:
    print(f"ERROR: {e}")
    import traceback
    traceback.print_exc()

# 保持 5 秒后关闭
app.after(5000, app.destroy)
app.mainloop()
