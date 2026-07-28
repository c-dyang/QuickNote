# QuickNote 速记工具

本地/WebDAV 双栈 Markdown 编辑器，全局热键摘录 + 快捷追加。

## 功能总览

| 功能 | 说明 | 快捷键 |
|------|------|--------|
| 多标签编辑 | 本地 + WebDAV 文件树双击打开 | — |
| 临时草稿 | 启动自动创建，支持多个 | `Ctrl+N` 新建 |
| 全局摘录 | 任意窗口选中文本 → 弹出追加 | `Ctrl+Alt+Q` (可配置) |
| 快捷追加 | 预填选中文本+来源，确认后写入目标文件 | `Ctrl+Enter` |
| Markdown 预览 | 边写边看，图片自动缓存 | `Ctrl+P` (可配置) |
| 文件树搜索 | Everything 引擎搜本地 + 遍历 WebDAV | `F3` |
| 文本搜索 | 高亮匹配，支持正则 | `Ctrl+F` |
| 行号 | 编辑区左侧行号栏 | — |
| 系统托盘 | 最小化到托盘，后台常驻 | 关闭窗口 = 托盘 |
| 单实例 | 重复启动自动激活已有窗口 | — |

## 技术特性

- **双栈后端**：LocalBackend（本地文件系统）+ WebDavBackend（WebDAV 协议）
- **主题**：ttkbootstrap flatly 现代扁平风格
- **语义摘录**：浏览器（Chromium/Edge/Firefox）自动提取当前页面标题+URL
- **UIA 支持**：非浏览器场景用 UIAutomation 获取焦点控件文本
- **Everything 集成**：文件树搜索借助 Everything SDK 秒级检索本地文件
- **frontmatter 支持**：自动识别 Jekyll 风格 YAML 头部，预览页美化为信息卡片
- **行号栏**：Canvas 自绘，跟随编辑器滚动同步
- **高 DPI**：Windows 4K/高分屏自动适配

## 使用方式

### 运行
```
python quicknote.py
```

### 自测
```
python quicknote.py --smoke          # GUI 冒烟测试
python quicknote.py --selftest        # 配置/渲染/后端/热键全量自测
python quicknote.py --minimized       # 启动即托盘
```

### 打包
```
pip install pyinstaller
python -m PyInstaller --noconsole --onedir --name QuickNote ^
    --icon=quicknote.ico ^
    --add-data "quicknote.ico;." ^
    --add-data "quicknote.png;." ^
    --collect-all tkinterweb ^
    --collect-all ttkbootstrap ^
    --distpath dist quicknote.py
```

产物 `dist/QuickNote/QuickNote.exe` 约 11MB。

## 配置

配置文件：`data/quicknote_config.json`

```json
{
  "local_root": "C:/Users/xxx/Documents",
  "webdav": {
    "url": "",
    "user": "",
    "password": "",
    "root": ""
  },
  "append_targets": [
    {"type": "local", "path": "日记.md"}
  ],
  "append_target": {"type": "local", "path": "日记.md"},
  "template": "────────── %date% %time% ──────────\n%meta%%content%\n",
  "hotkey": "ctrl+alt+q",
  "preview_hotkey": "ctrl+p",
  "toast_append": true,
  "autostart": false
}
```

### 模板变量

| 变量 | 含义 |
|------|------|
| `%date%` | 日期 (YYYY-MM-DD) |
| `%time%` | 时间 (HH:MM:SS) |
| `%datetime%` | 日期+时间 |
| `%meta%` | 来源块（进程名\|标题\|网址） |
| `%source%` | 来源进程名 |
| `%title%` | 来源窗口标题 |
| `%url%` | 来源网址 |
| `%content%` | 正文内容 |

## 文件树

- 左栏树：蓝色=目录，黑色=文件，深色=根节点
- 双击文件 → 打开标签
- 双击目录 → 展开/收缩
- 右键菜单 → 新建文件/目录/删除/重命名/设为追加目标
- 顶部 🔍 → 弹出全量搜索窗口
- 顶部 ↻ → 刷新树
- `F5` → 刷新树

## 快捷追加

1. 设置打追加目标（树右键 → 设为追加目标）
2. 任意窗口 `Ctrl+Alt+Q` 或主窗口「文件菜单」
3. 弹窗预填选中文本和来源信息，可编辑
4. `Ctrl+Enter` 追加到目标文件

## 依赖

- Python 3.9+
- requests
- markdown
- tkhtmlview (可选，预览 Markdown)
- ttkbootstrap (可选，现代主题)
- pystray + Pillow (可选，系统托盘)
- pywin32 (可选，Windows 高级功能)
- uiautomation (可选，UIA 文本抓取)

核心功能（编辑+文件树+本地存储）只用标准库即可运行。
