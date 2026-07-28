# QuickNote 速记工具

本地/WebDAV 双栈 Markdown 编辑器，全局热键摘录 + 快捷追加。

## 核心功能

**多标签编辑。** 左侧文件树支持本地文件夹和 WebDAV 远程目录，双击打开 Markdown/文本文件为标签页。支持新建、删除、重命名文件，右键菜单一键设为追加目标。

**永久草稿。** 启动后自动创建一个草稿标签，输入即保存，永不丢失。草稿中 `=` 前缀的表达式会自动计算（如 `= 100+200` 回车显示 300），支持 `sqrt`、`sin`、`pow`、`pi`、`ans` 等数学函数。

**临时标签。** `Ctrl+N` 新建临时编辑区，关闭时询问保存为文件或丢弃。

**全局摘录。** 在任意窗口选中文本，按 `Ctrl+Alt+Q`（可自定义），弹出快捷追加窗口。窗口自动填写选中文本和来源信息（浏览器自动获取当前页面标题和 URL），可手动编辑，`Ctrl+Enter` 追加到目标文件。浏览器窗口还自动提取地址栏 URL。

**Markdown 自动补全。** 输入 `**` 自动展开为 `****`，`` ` `` 自动配对，`[]` 自动补为链接格式，列表项回车自动延续行首标记。可在设置中关闭。

**悬浮极简模式。** 按 `Ctrl+Shift+T` 将主窗口切换为半透明悬浮窗（alpha 0.88），自动隐藏文件树和状态栏，只剩编辑区置顶显示。再按一次恢复原状。

**文件树灵活布局。** 设置中可切换文件树在左侧还是右侧显示，保存即生效无需重启。

**Markdown 预览。** 按 `Ctrl+P` 打开独立预览窗，支持表格、代码高亮、图片自动缓存、frontmatter 信息卡片。预览内容跟随编辑器实时更新。

**文件树搜索。** 按 `F3` 弹出搜索窗口，借助 Everything 引擎秒搜本地文件，同时遍历 WebDAV 目录。

**文本搜索。** `Ctrl+F` 在当前标签内高亮搜索全部匹配，支持上下跳转。

**编辑器体验。** 左侧行号栏（Canvas 自绘，同步滚动），底部状态栏显示光标行列位置。`Ctrl+滚轮` 调节字体大小，设置中可开关自动换行。

**系统托盘。** 关闭窗口最小化到托盘，后台常驻热键。托盘菜单可暂停/恢复热键、显示窗口、打开设置、退出程序。

**单实例。** 已运行实例会接管新启动请求，自动激活已有窗口。

## 使用方式

```
python quicknote.py                  # 启动主窗口
python quicknote.py --minimized      # 启动后最小化到托盘
python quicknote.py --smoke          # GUI 冒烟测试（1 秒自关）
python quicknote.py --selftest       # 配置/后端/热键全量自测
```

首次启动自动弹出设置向导。填写本地根目录和 WebDAV 连接信息后保存，即可开始使用。

## 配置

配置文件 `data/quicknote_config.json`，通过设置界面修改，也可手动编辑。

```json
{
  "local_root": "C:/Users/xxx/Documents",
  "webdav": {
    "url": "http://192.168.0.13:5005",
    "user": "yourname",
    "password": "yourpwd",
    "root": "/Notes/Markdown"
  },
  "append_targets": [
    {"type": "local", "path": "日记.md"},
    {"type": "webdav", "path": "工作笔记/周报.md"}
  ],
  "hotkey": "ctrl+alt+q",
  "wake_hotkey": "ctrl+alt+f1",
  "preview_hotkey": "ctrl+p",
  "float_hotkey": "ctrl+shift+t",
  "template": "────────── %date% %time% ──────────\n%meta%%content%\n",
  "word_wrap": true,
  "md_autocomplete": true,
  "draft_calc": true,
  "tree_position": "left",
  "toast_append": true,
  "autostart": false,
  "register_md": false
}
```

## 模板变量

追加到文件时，模板中的占位符会被替换为实际内容：

- `%date%` — 日期 (YYYY-MM-DD)
- `%time%` — 时间 (HH:MM:SS)
- `%datetime%` — 日期+时间
- `%content%` — 正文内容
- `%meta%` — 来源块（进程名 | 标题 | 网址），三者任缺一项省略对应部分
- `%source%` — 来源进程名
- `%title%` — 来源窗口标题
- `%url%` — 来源网址

## 快捷键

**全局热键（可在任何窗口使用）**

- `Ctrl+Alt+Q` — 快捷追加（默认，可在设置中修改）
- `Ctrl+Alt+F1` — 唤醒主窗口（默认）
- `Ctrl+Shift+T` — 切换悬浮极简模式

**应用内快捷键**

- `Ctrl+S` — 保存当前文件
- `Ctrl+W` — 关闭当前标签
- `Ctrl+N` — 新建临时标签
- `Ctrl+O` — 打开文件对话框
- `Ctrl+F` — 搜索当前标签内容
- `Ctrl+P` — Markdown 预览
- `Ctrl+R` / `F5` — 重载当前文件
- `F3` — 文件树搜索
- `F5` — 刷新文件树
- `Ctrl+滚轮` — 调整编辑区字号
- 双击 Notebook 标签 — 关闭标签
- 右键 Notebook 标签 — 重命名

## 打包

```bash
cd claw-tools/quicknote

# 安装 PyInstaller 到 quicknote-build venv
C:/Users/HTPC/.workbuddy/binaries/python/envs/quicknote-build/Scripts/pip install pyinstaller

# 构建（onedir 模式，秒开无解压）
C:/Users/HTPC/.workbuddy/binaries/python/envs/quicknote-build/Scripts/pyinstaller \
    QuickNote.spec --distpath dist --workpath build --noconfirm

# 部署
mkdir -p ../../tools/QuickNote
rm -rf ../../tools/QuickNote
cp -r dist/QuickNote ../../tools/QuickNote
rm -rf ../../tools/QuickNote/data
```

产物 `tools/QuickNote/QuickNote.exe`，约 11MB，附带 `_internal/` 目录。

## 依赖

核心功能（编辑 + 文件树 + 本地存储）只需 Python 标准库。

完整功能需要：

- **requests** — WebDAV 后端
- **markdown** — Markdown 渲染
- **ttkbootstrap** — 现代 flatly 主题
- **tkinterweb** — 内置浏览器预览 Markdown
- **pystray + Pillow** — 系统托盘
- **pywin32** — Windows 文件关联、单实例检测
- **uiautomation** — UIA 文本抓取（非浏览器场景）
