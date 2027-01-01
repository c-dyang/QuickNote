# HANDOFF — 批B：菜单栏完整化 + 布局开关 + 搜索条 UI 骨架

## 1 为什么做

块1 已交付编辑器主窗口骨架（`--selftest --ui` 15/15），但菜单栏只有三个空分支、搜索条还不存在。本卡把**菜单 17 项全部挂上**、把**视图开关**和**搜索条**的 UI 做出来。

**本卡只做 UI 与事件布线，不实现任何查找/保存/打开的真实逻辑** —— 那些依赖编辑控件（AvalonEdit），由批E/批C 落地。本卡的所有菜单项 handler 统一先调 `SetStatus(...)` 输出一行提示，**保证"每个菜单项都真的挂上了、点了有反应"可被机械验证**。

## 2 定案（不许改）

- 允许修改：`card0-skeleton/src/QuickNote.Cs/EditorWindow.xaml`、`EditorWindow.xaml.cs`、`SelfTestRunner.cs`
- **允许新增**：`Views/SearchBar.xaml`(.cs)、`Views/MenuCommands.cs`（集中放 17 个 handler）
- **不许碰**：`Views/FileTreePane.*`（批C）、`Views/EditorPane.*`（批E）、三个服务接口、`app.manifest`
- 不许删块0/块1 的任何 selftest 段（`6/6` 与 `15/15` 都必须仍通过）
- 不引入 MVVM 框架，继续 code-behind

## 3 菜单规格（17 项，逐字对齐 py 版）

```
文件
  打开文件...                Ctrl+O
  ─────────
  设置...
  ─────────
  退出
视图
  搜索文件...                F3
  ─────────
  预览当前标签               Ctrl+P
  ─────────
  ☑ 自动换行（按单词）        ← 复选项，绑 word_wrap，默认勾选
帮助
  关于
```

要点：
- `加速键` 必须真绑定（`InputGestureText` 显示 + `Window.InputBindings` 里挂 `KeyBinding`）
- 「自动换行（按单词）」是 `IsCheckable=True` 的勾选项，切换时：
  1. 调用 `EditorPane.SetWordWrap(bool)`（**该方法由批E 实现，本卡先只在新加的 partial/接口层声明并空实现，用 try 调用**）
  2. `SetStatus("自动换行：" + (on ? "按单词" : "不换行"))`
- 「关于」弹 `MessageBox`，内容用 py 版原文：
  ```
  QuickNote 2.1.2
  本地/WebDAV 双栈速记工具
  全局热键呼出快捷追加窗口，预填选中文本+来源，确认后追加
  追加目标: 文件树右键 → 设为追加目标
  ```
- 其余 12 项 handler 一律 `SetStatus("菜单：<label>（待接入）")`

## 4 搜索条规格

`Views/SearchBar.xaml` —— 一行横向布局，默认 `Visibility=Collapsed`：
```
[TextBox x:Name="Query"]  [上一个]  [下一个]  [关闭]   ← 高度 28px，贴在状态栏上方
```
- `Ctrl+F` / 视图菜单的对应项 → 显示搜索条并把焦点放进 `Query`；再按一次或点「关闭」→ 隐藏
- 「上一个/下一个」本卡只 `SetStatus("搜索：<Query.Text>（待接入）")`
- `Esc` 在 `Query` 内按下 → 隐藏搜索条
- 必须暴露：`public bool IsOpen { get; }`、`public void Open()`、`public void Close()`

## 5 必须扩展的 selftest（在现有 15 段之后追加，原 15 段文案与顺序不许改）

```
UI menu items=17
UI menu accelerators=3
UI wrap toggle=ok
UI searchbar open=ok
UI searchbar close=ok
SELFTEST PASS 20/20
```

- `items=17`：**真实遍历** `MainMenu` 下所有 `MenuItem` 计数（不含 `Separator`）
- `accelerators=3`：统计 `InputGestureText` 非空的项
- `wrap toggle=ok`：切换勾选项两次，断言 `IsChecked` 变化且 `SetStatus` 被调用过
- `searchbar`：`Open()` 后断言 `IsOpen==true` 且 `Visibility==Visible`；`Close()` 后断言相反
- 不带 `--ui` 时仍只跑原六段（块0 判据）

## 6 验收与工具（机械判据）

- `dotnet build QuickNote.Cs.sln -c Release` → 退出码 0，错误 0
- `QuickNote.Cs.exe --selftest` → `SELFTEST PASS 6/6`（**回归检查**）
- `QuickNote.Cs.exe --selftest --ui` → `SELFTEST PASS 15/15`（**回归检查**，块1 判据）
- `QuickNote.Cs.exe --selftest --ui --batchb` → `SELFTEST PASS 20/20`
- 交付物：改后源码 + `BATCHB_OK.txt`，恰好四行：
  ```
  BUILD=ok
  BASE=6/6
  UI=15/15
  BATCHB=20/20
  ```

## 7 判断权

- **不可改**：17 项菜单文案与层级、selftest 输出格式、三个回归判据、`BATCHB_OK.txt` 格式
- **可自主**：XAML 视觉、SearchBar 内部布局、菜单 handler 的集中方式（`MenuCommands.cs` 是建议不是强制）
- 调 `EditorPane.SetWordWrap` 时若该方法尚不存在，**用 `try/catch` 包住并在 catch 里记日志**，不要为了它去改 `EditorPane`（那是批E 的文件）

## 8 目录

工作目录：`quicknote-cs\card0-skeleton\`
禁止修改：`quicknote-cs\card1-caldav\`、`card2-webdav\`、`card3-panel\`、`core\`、`core.tests\`、`runever\`
