# cardF5 · 侧栏宽度可拖（把手不再挡分隔条）+ 三区高度可拖

> 前置：F1/F2/F3/F4 已落（HEAD 43bbaa2；自检基线 `SELFTEST PASS 285/284`）。
> 用户实测（高配 PC）：侧栏宽度现在是死的（拖不动），三区高度也不能拖。

## 一、为什么做这件事（现状与根因）

1. **侧栏宽度拖不动**（用户原话「侧边栏是固定宽度 不允许拖拽设定宽度」）：
   - `EditorWindow.xaml:217` `PaneSplitter`（GridSplitter，宽 5，贴 TreeColumn 的右缘）本来可拖；
   - 但 F4 新增的 `TreeHandle` 按钮（`EditorWindow.xaml:229–247`）**宽 10、`Grid.ColumnSpan=4`、`Panel.ZIndex=30`、`HorizontalAlignment=Left`、`VerticalAlignment=Stretch`**，`UpdateTreeHandle()`（EditorWindow.xaml.cs:2115–2157）把它 `Margin.Left` 精确摆在 tree/editor 边界上（±5px）→ **正好盖住 5px 的 PaneSplitter**，鼠标命中到按钮，分隔条拖不到。
   - 另有：`_treeWidth`（EditorWindow.xaml.cs:85，默认 240）**只在内存**，`DragCompleted`（:393–396）改了它也没落配置 → 重启回 240。
2. **三区高度不能拖**：`FileTreePane.xaml:46–50` 的 `DynamicRow / TempRow / RemoteRow` 全是 `Height="*"`（各 1/3），中间没有 `GridSplitter` → 用户不能调动态区/临时区/远端树各自的高度。

## 二、要做成什么样

### A. 侧栏宽度可拖（把手与分隔条不再打架）
- 鼠标在侧栏边界上要能拖：`PaneSplitter` 的命中区不能被 `TreeHandle` 覆盖。
- 把手仍然要**可见可点**（F4 契约：不能在没快捷键时 `Ctrl+B` 才能开）。做法自选其一（按语义判断，别为整齐牺牲可点性）：
  - 把 `TreeHandle` 缩成**边界上顶端一小段**（例如 `VerticalAlignment=Top`、高 ~24–28px 的小把手），其余高度留给 `PaneSplitter` 拖；
  - 或把手放到边界外侧/侧栏标题条里，不压分隔条命中区。
- 拖动后：`_treeWidth` 更新（已有），并**持久化到配置**（新键 `tree_width`，默认 240，clamp 合理范围如 [160, 窗口宽-300]；下次启动恢复；隐藏/显示时沿用；`tree_position` 右置时同）。
- 三区非空/空/隐藏等 F4 逻辑不变。

### B. 三区（动态区/临时区/远端树）高度可拖
- 在 `DynamicRow`/`TempRow`/`RemoteRow` 之间加两条**横向 `GridSplitter`**（`ResizeDirection=Rows`），三区高度可拖：
  - 默认仍三等分（`*` 1:1:1）；拖动后按比例保持；最小高度 ~48–60px 防止拖没。
  - 只显示有内容的区时，隐藏区不占拖拽空间；两条分隔条跟着隐藏。
  - 过滤/切文档/重填树不应把用户拖过的高度重置。
  - 高度记忆（可选但建议，同 `tree_width` 一样持久化，如 `sidebar_sections` 或三个高度键——若做，需进配置/备份；不做则在 VERIFY 写 defer）。

### C. 快捷键/其它
- 不改 `tree_hotkey`（F4 已有）。不改三区内容语义、过滤共用语义。不新增 NuGet 依赖。UI 不做视觉核实（按断言）。

## 三、已定决策（不要改）

| 决策 | 内容 |
|---|---|
| 把手 | 仍要常驻可见可点（不给用户“只能 Ctrl+B”） |
| 宽度 | 可拖 + 持久化（`tree_width`） |
| 三区 | 高度可拖（横向分隔条），默认三等分 |
| 旧断言 | 按新契约可改期望并在 VERIFY 写明；能保留的保留（306/284 基线口径） |

## 四、常见失败样子

1. 只把把手改短但忘了 `UpdateTreeHandle()` 用的是 `VerticalAlignment=Stretch`/`Margin.Left` —— 位置算错还是压住分隔条。
2. 宽度写进了配置但 `LoadFrom`/保存/Backup 没接 → 重启丢。
3. `TreeColumn.Width` 在 `ApplyTreeLayout()` 每次刷新时用旧的 `_treeWidth` 覆盖拖出来的实际宽度（先 `_treeWidth = actual` 再设宽，或别在拖后强制重设）。
4. 三区加分隔条后把 `Height="*"` 改成固定像素 → 窗口缩放时区不跟着缩放。
5. 旧断言 `sidebar-collapse-no-gray` 的 `min_width=160 width=240` 等数值断言被影响 → 按新契约同步说明。

## 五、验收标准与工具

```powershell
Get-Process -Name QuickNote* -ErrorAction SilentlyContinue | Stop-Process -Force
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build QuickNote.Cs.sln -c Release
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath $exe -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st_f5.txt" -RedirectStandardError "$env:TEMP\st_f5_err.txt" -Wait
Get-Content "$env:TEMP\st_f5.txt" -Tail 18
```

- **通过条件（缺一不可）**
  1. `dotnet build` → `0 个错误`
  2. 自检末行 = 基线 285/284 + 本卡新增数（VERIFY 写明基线与新增条数）；旧断言不红
  3. 新断言 `ok=true`（命名可微调，能力对上即可）：
     - `sidebar-width-draggable`（边界上的分隔条可命中/拖动 → `_treeWidth` 变、且 TreeColumn 宽跟着变）
     - `sidebar-handle-not-blocking`（把手可点仍可 toggle，且不与分隔条命中区重叠）
     - `tree-width-persisted`（`tree_width` 写配置，重启/重新 Load 后恢复）
     - `sidebar-section-splitters`（三区之间两条横向分隔条存在、可见性随区显隐）
     - `sidebar-section-drag`（拖后区高度变、按比例；过滤/重填不重置）
  4. `--selftest --ui --batch-z` 全量通过
- 交付物：`VERIFY-f5-resize.txt` = build 尾 3 行 + 自检末 18 行 + 新断言原样行 + 改动文件清单（+/- 行数）+ defer 项。

## 六、你的判断权与边界

- 拿不准标 `defer`；时间盒 60 分钟；2 轮无果写 defer。
- 硬边界：不部署、不打包、不推 git、不动 `D:\Tools\QuickNote`/`data\`；不增 NuGet 依赖。
- **本次可动**（`src\QuickNote.Cs\`）：
  - `EditorWindow.xaml` / `EditorWindow.xaml.cs`（TreeHandle 布局/命中、PaneSplitter、宽度持久化）
  - `Views/FileTreePane.xaml` / `.xaml.cs`（三区行 + 横向分隔条 + 高度记忆）
  - `Services/ConfigBackupService.cs`（新配置键进备份）
  - `SelfTestRunner.cs`（新断言 + 分母同步）
