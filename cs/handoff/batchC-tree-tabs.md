# HANDOFF — 批C：文件树 + 标签页 + 打开保存 + 脏标记

## 1 为什么做

批B 已交付菜单与搜索条（`--selftest --ui --batchb` = 20/20），批E 已交付 `Views/CodeEditor`（AvalonEdit + 补全器 + 求值器接线，`--batche` = 25/25）。**现在编辑控件存在了**，可以接真实业务：文件树、标签页、打开保存、脏标记。

本卡对应 py 版的域 6 / 8 / 9 / 10，共 **37 个行为**。数据层不用写——`IFileStore`（card2）已经 35 单测验过，直连即可。

## 2 定案（不许改）

- 允许修改：`Views/FileTreePane.*`、`Views/EditorPane.*`、`EditorWindow.xaml(.cs)`、`SelfTestRunner.cs`、`AppShell.cs`
- **允许新增**：`Services/TabManager.cs`（标签页状态机）、`Services/OpenQueue.cs`（外部打开队列）
- **不许碰**：`Views/CodeEditor.*`（批E 的）、`Services/ITrayService` 等三个接口、`app.manifest`、`core/`、`card1-caldav/`、`card2-webdav/`、`card3-panel/`
- 数据层直用：`FileStore.IFileStore`（本地 `CreateLocal`、远端 `CreateWebDav`），**不要自己写文件 IO**
- 编辑控件直用：`QuickNote.Cs.Views.CodeEditor`（构造后用 `Text` / `IsDirty` / `MarkSaved()` / `Inner` / `CaretChanged` / `DirtyChanged` / `StatusRequested`）

## 3 功能规格

### 3.1 文件树（域 6，14 行为）

- **三个根**（py 版就是这样，不是三个树控件，是一个 TreeView 的三个顶级节点）：
  1. `本地`：`IFileStore.CreateLocal(cfg.localRoot)`
  2. `远端`：`IFileStore.CreateWebDav(cfg.webdav.url, user, pass, cfg.webdav.root)`（未配置时该节点显示"未配置"且不可展开）
  3. `临时`：列出 `temp_cache` 里的条目（本卡只要节点存在 + 能列出已存在项，**TTL 清理逻辑不归本卡**，属域 1）
- **懒加载**：节点初次展开才调 `ListAsync(path)`（避免启动时扫全盘）
- 单击选中 / **双击打开文件** / 右键菜单 9 项：`打开`、`设为追加目标`、`新建文件`、`新建目录`、`重命名`、`删除`、`刷新`、`打开定位`、`删除缓存记录`
- `新建文件/目录/重命名/删除` 用 `IFileStore` 对应方法；成功后刷新该节点
- 本卡不实现「设为追加目标」的真实逻辑（属域 15），handler 只 `SetStatus` 提示

### 3.2 标签页（域 8，13 行为）

`TabManager` 管一个 `ObservableCollection<TabItem>`，每个 Tab 的 `Content` 是一个 `CodeEditor` 实例。

- 打开文件 → 若已打开则激活已有 Tab，否则新建（`Header` = 文件名）
- **脏标记**：`CodeEditor.DirtyChanged` → Tab `Header` 加/去前缀 `*`
- **双击 Tab 关闭**；**右键菜单**：关闭、关闭其他、重命名、复制完整路径
- `Ctrl+W` 关当前 Tab；关闭有未保存改动时 `MessageBox` 询问（是/否/取消）
- 临时标签（草稿）：`Header` = `草稿`，`Ctrl+S` 走"另存"

### 3.3 打开保存（域 9，8 行为）

- `Ctrl+O` → `OpenFileDialog` → 打开
- **外部打开队列**：`Services/OpenQueue.cs` 提供一个 `Enqueue(string path)` + 后台轮询（`DispatcherTimer` 200ms）；本卡只需 API 存在 + 可以被 selftest 直接喂一条路径并打开
- `Ctrl+S` 保存当前（调 `IFileStore.WriteTextAsync`，成功后 `MarkSaved()` + `SetStatus("已保存")`）
- **重载当前文件**：`Ctrl+R`，未保存时先询问
- 保存失败（如只读、路径失效）→ `SetStatus` + 消息，**不许静默吞异常**

### 3.4 脏标记（域 10，2 行为）

`CodeEditor.DirtyChanged` 是唯一事实源，TabManager 只做投影，**不许自己维护第二份 dirty 状态**。

## 4 必须扩展的 selftest（`--batchc`）

⚠ **必读：上一批踩过的坑** —— 批B 在 15 段后留了 `if (!batchb) { Say("PASS 15/15"); return 0; }`，导致批E 的段永远走不到。**你加段时必须同步改早退条件**（现有条件是 `if (!batchb && !batchE)`），否则新段形同不存在。

在现有 25 段之后追加 5 段，**全部用真实文件系统**（在 `%TEMP%\qn-selftest-<guid>\` 下建目录和文件，测完删掉）：

```
TREE local-root ok=true      ← 建临时目录（放 2 个 .md 文件）→ 树列出 2 个子项
TREE new-file ok=true        ← 新建文件后树上出现该项且磁盘上真实存在
TAB open ok=true             ← 双击/直接打开一个文件 → Tab 出现、CodeEditor.Text 与磁盘一致
TAB dirty ok=true            ← 改动 Text → Tab.Header 以 '*' 开头
TAB save ok=true             ← Ctrl+S 后：Header 无 '*'、磁盘内容 == 编辑器内容
SELFTEST PASS 30/30
```

要求：
- `--selftest --ui --batchc` → 退出码 0 且 `SELFTEST PASS 30/30`
- **不带 `--batchc` 时，6 / 15 / 20 / 25 四套必须全部照旧通过**（早退链不能断）

## 5 验收与工具（机械判据）

- `dotnet build QuickNote.Cs.sln -c Release` → 退出码 0，错误 0
- 四套回归 + 一套新增，**五套一起跑**：
  ```
  --selftest                 → PASS 6/6
  --selftest --ui            → PASS 15/15
  --selftest --ui --batchb   → PASS 20/20
  --selftest --ui --batche   → PASS 25/25
  --selftest --ui --batchc   → PASS 30/30
  ```
- 交付物：改后源码 + `BATCHC_OK.txt`，恰好六行：
  ```
  BUILD=ok
  BASE=6/6
  UI=15/15
  BATCHB=20/20
  BATCHE=25/25
  BATCHC=30/30
  ```

## 6 判断权

- **不可改**：五套判据的文案与总数、`IFileStore`/`CodeEditor` 的用法、三根结构、selftest 顺序
- **可自主**：XAML 视觉、TabManager 内部结构、右键菜单样式
- 遇到 `CodeEditor` 缺少你需要的能力（比如拿不到当前文件路径）：**在 CodeEditor 外部包一层（TabItem.Tag 存路径）**，不要改 CodeEditor 本身

## 7 目录

工作目录：`quicknote-cs\card0-skeleton\`
禁止修改：`quicknote-cs\card1-caldav\`、`card2-webdav\`、`card3-panel\`、`core\`、`core.tests\`、`runever\`
