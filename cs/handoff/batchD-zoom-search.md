# HANDOFF — 批D：布局缩放 + 文本搜索导航

## 1 为什么做

批C 已交付（`--batchc` = 30/30），但验收清单里 **域 5 布局显示** 和 **域 11 文本搜索** 都只到"部分完成"：

- 布局缺 **Ctrl+滚轮缩放**（grep 实测 `Zoom|FontSize|MouseWheel` **0 处**）
- 搜索缺 **上一个/下一个/循环**（grep 实测 `FindNext|FindPrev|SearchNext|NextMatch` **0 处**）——现在只有 `SearchPane` 的开/关壳

本卡把这两个域补到完成。

## 2 定案（不许改）

允许修改：
- `Views/CodeEditor.xaml.cs` —— **只加缩放相关**，不许动补全/计算逻辑（那是批E 已验收的）
- `Views/SearchBar.xaml.cs`、`Views/SearchBar.xaml`
- `EditorWindow.xaml.cs`
- `SelfTestRunner.cs`

**不许碰**：`Services/TabManager.cs`、`Views/FileTreePane.*`、`UiTheme.cs`、`app.manifest`、csproj、`core/`、`card1~3/`

## 3 功能规格

### 3.1 缩放（域 5）

- `Ctrl + 鼠标滚轮` 在编辑区内改字号，步进 **1pt**，范围 **8 ~ 48**
- 到边界后**不再变化**（不是循环）
- 只影响当前编辑器实例；多标签各自独立
- 改完 `SetStatus` 提示形如 `字号 14`
- **不持久化**（配置持久化归域 17 设置，本卡不要写配置文件）

实现提示：`CodeEditor` 暴露 `public double FontSize { get; set; }`（clamp 到 8~48，设置 `Editor.FontSize`），并在 `PreviewMouseWheel` 里判断 `Keyboard.Modifiers == ModifierKeys.Control` 时 `e.Handled = true` 后改字号。

### 3.2 搜索导航（域 11）

已有 `SearchPane`（开/关可用）。补：

- **F3** = 下一个，**Shift+F3** = 上一个
- **Enter** = 下一个，**Shift+Enter** = 上一个（在搜索框内按）
- **循环**：到文末继续找 → 回文首；到文首向上找 → 回文末
- **无命中**：状态栏提示 `未找到: <词>`，且**不移动光标**
- **命中**：选中该词并把光标移到该处，状态栏 `已找到 <n> 处中的第 <k> 处`
- 空查询词按 F3 → 什么都不做（不要报错）

实现提示：AvalonEdit 的 `TextEditor` 有 `SearchPanel`，但我不要你换控件；用 `Document.Text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase)` + `Editor.Select(offset, length)` 即可，循环就是 `IndexOf` 返回 -1 时从 0（或末尾）重来。

## 4 必须扩展的 selftest（`--batchd`）

⚠ **必读：这是本卡最容易出错的地方。** 现有早退链与总数是三段嵌套，加一批要**同时改 5 处**，漏任何一处都会导致新段"永远走不到"而看起来仍全绿（批E 就这么被吞过一次）。必须改的 5 处：

1. `bool batchD = HasBatchDFlag();`（新增方法，照 `HasBatchCFlag` 抄）
2. `int total = batchD ? 35 : (batchC ? 30 : (batchE ? 25 : (batchb ? 20 : 15)));`
3. 早退条件：`if (!batchb && !batchE && !batchC && !batchD)`
4. 批E 段条件：`if ((batchE || batchC || batchD) && !RunEditorSteps(...))`
5. `Fail()` 里的 total 链（约 L693-696）同步加 `batchD ? 35 :`

在现有 30 段之后追加 5 段：

```
UI scale ok=true            ← 字号从 14 调到 16（调 2 次滚轮）
UI scale clamp ok=true      ← 连滚 100 次，字号停在 48；反向停在 8
UI find-next ok=true        ← 文档 "foo bar foo"，查 "foo" 两次，光标位置递增
UI find-wrap ok=true        ← 第三次查（越过末尾）回到第一个 foo
UI find-miss ok=true        ← 查一个不存在的词，光标不动且状态栏含 "未找到"
SELFTEST PASS 35/35
```

要求：
- `--selftest --ui --batchd` → 退出码 0 且 `SELFTEST PASS 35/35`
- **六套历史判据全部照旧通过**：`6/6`、`15/15`、`20/20`、`25/25`、`30/30`（**不要只跑新那套**）

## 5 验收与工具

- `dotnet build QuickNote.Cs.sln -c Release` → 0 错误
- 交付 `BATCHD_OK.txt`，恰好七行：
  ```
  BUILD=ok
  BASE=6/6
  UI=15/15
  BATCHB=20/20
  BATCHE=25/25
  BATCHC=30/30
  BATCHD=35/35
  ```
- ⚠ 跑 build 前先确认没有 `QuickNote.Cs.exe` 在运行（它锁文件会导致 MSB3026 连续重试）

## 6 判断权

- **不可改**：五段文案与总数、早退链结构、`CodeEditor` 的补全/计算路径
- **可自主**：缩放步进实现方式、搜索匹配算法、状态栏措辞

## 7 目录

工作目录：`quicknote-cs\card0-skeleton\`
禁止修改：`card1-caldav\`、`card2-webdav\`、`card3-panel\`、`core\`、`core.tests\`
