# cardF4 · 侧边栏：三区面板 + 收起残留修复 + 可见把手 + 可配置快捷键

> 前置：F1（结构 a8bb148）→ F2（动态根 84cf3e1）→ F3（搜索/配置 b784adc）已落。
> 权威设计：`~/.dsh/docs/2027-01-01-quicknote-notepad-upgrade-design.md`。基线自检：`SELFTEST PASS 279/278`。

## 一、为什么做这件事

用户实测（高配 PC 截图）提了四条：

1. **侧栏该是「搜索框 + 三个区」上下排**：共享的「过滤文件名…」搜索框在最上，下面依次 **动态区**（当前文档所在目录）、**临时区**（未保存存档/恢复·未保存等临时条目）、**远端树**（WebDAV 根）。现在的 F2 只有单动态根，把 WebDAV 根和临时区整个丢了。
   - 用户原话：「配置 web 根后树里一定要有 web 根」「面板是上下… 搜索公用」+ 截图标注 搜索框 / 动态区 / 临时区 / 远端树。
2. **折叠不彻底，留一条灰底/空白列**：用户截图里状态栏「文件树：已隐藏」，但左侧还剩一块空白灰列。根因已定位：`EditorWindow.xaml:190` `TreeColumn` 有 `MinWidth="160"`，`ApplyTreeLayout()`（EditorWindow.xaml.cs:2085）收起时只把 `Width` 设 0，WPF 的 MinWidth 仍把列撑到 160px。折叠后这一条必须完全没（编辑区占满整行）。
3. **面板要有可见的「点开/收起」把手**：不能只靠快捷键。
4. **树面板的开关快捷键要可配置**：现在 `Ctrl+B` 是 `EditorWindow.xaml.cs:387` 写死的 `KeyBinding`，设置里没有这一项。

## 二、要做成什么样

### A. 三区布局（FileTreePane）
- 顶部：**共享过滤框**（现有 `FilterBox`/`OnFilterTextChanged`/`OnFilterKeyDown`，语义保持「过滤三区」——一次输入同时筛动态区、临时区、远端树）。
- 下面 3 个分区（建议各自的 TreeView + 分区标题条，上下堆叠；按用户截图：**动态区 → 临时区 → 远端树**）：
  1. **动态区**：当前文档所在目录（沿用 F2 `SetDynamicRoot`/`DynamicRootContext`）；无根（草稿/临时标签）→ 该区空/隐藏（不放 data）。它随当前文档切，节点懒加载语义保留。
  2. **临时区**：原 F2 之前的临时树四类（活跃临时标签 / `__unsaved_*` 存档 / `temp_cache` / 「恢复·未保存」）——从 `TempRoot`（`BuildTempRoot`）恢复显示；条目保持既有双击语义。
  3. **远端树**：配置了 WebDAV（`RemoteStore != null`，即 url+root 齐全）就**必须显示**（整棵远端树，原 `RemoteRoot`）；未配置则不显示。
- 配置了 webdav 时打开任何本地文件，远端区仍在树里（这正是这轮要修的）。

### B. 折叠 + 把手
- 折叠时：`TreeColumn.Width=0` **且 `MinWidth=0`**（展开恢复 `MinWidth=160`），`FileTreePane` 收起；**不留任何灰条/空白列**（编辑器占满）。
- 开关方式三种并存：
  1. **可见把手**：编辑区/面板边界上常驻一个可点的窄把手（收起时也在，点击能点开；展开时点击可收起）——不要只依赖快捷键。
  2. 现有 `Ctrl+B` 语义保留为**默认**快捷键，但改由配置驱动（见 C）。
  3. 菜单（若视图菜单已有开关项则接入）。
- 自动收起规则：**动态区有根 / 临时区非空 / WebDAV 已配置，三者有其一就有内容可看** → 按用户上次偏好显示；三者都没有 → 自动收起；用户手动点开后即使无内容也显示空态/提示（不是灰白条）。

### C. 可配置快捷键（接进现有 hotkey 体系）
- 新增配置键 `tree_hotkey`（默认 `Ctrl+B`，留空 = 禁用）。接入：
  - `QuickNoteConfig` 属性 + `LoadFrom`/保存（读 `tree_hotkey`）
  - 设置 → 热键页（`Views/SettingsPages/HotkeyPage.xaml(.cs)`）加一行 `HotkeyEntry`（用现有录入控件 `HotkeyEntry`，套用既有校验/提示模式）
  - `SettingsWindow`（读取/保存/校验/`InvalidInput` 提示）
  - `ConfigBackupService` 键清单（`"tree_hotkey"` 写进 Line 输出与识别表）
  - `EditorWindow`：删掉写死的 `KeyBinding ... Key.B ...`（:387），改走 `RebuildWindowHotkeys()` 里的 `AddWindowHotkey(_config.TreeHotkey, "文件树", ToggleTreeVisible)`（与 PreviewHotkey/FloatHotkey 同模式；注意空=跳过）
- 改配置保存后，主窗现有 `RebuildWindowHotkeys()` 调用链要能立即生效。

## 三、已定决策（不要改）

| 决策 | 内容 |
|---|---|
| 三区顺序 | 过滤框 → 动态区 → 临时区 → 远端树 |
| WebDAV 根 | 配置了就必须显示；没配不显示 |
| 无根 | 动态区空/隐藏，不暴露 `data\`（旧断言语义保留） |
| 折叠 | 彻底收起，无残留列；有把手可点开 |
| 快捷键 | 走现有可配置热键体系，默认 Ctrl+B、可留空禁用 |
| 不做的 | 不新增网络请求；不改文件读写逻辑；不改局部刷新的主题语义（但收起后灰条必须消失） |
| 旧断言 | 语义冲突的可按新契约改期望并在 VERIFY 写明；能保留的全部保留 |

## 四、常见失败样子

1. 只把 `TreeColumn.Width=0` 而忘 `MinWidth=0` → 灰条还在（本轮的核心 bug）。
2. 动态根模式下 `SetDynamicRoot` 把 `RemoteRoot/TempRoot` 清掉不建 → web 根/临时区还是没了。
3. 三个区各自新写过滤逻辑 → 过滤不一致；必须一个 filter 输入同时筛三区（重置/清空复位语义保持）。
4. 新快捷键用 `RegisterHotKey`（系统级）而非窗内热键 → 与现有 Preview/Float 的 window-level 模式不一致/要注销重注册；按现有 `AddWindowHotkey` 模式来。
5. 把 `tree_hotkey` 只加到输入框没接保存/配置备份/重建 → 改完不生效或回滚丢失。
6. 一堆旧断言（`dynroot-*`、`tree-toggle-hidden`、`tree-nontext-shell-open`、`saveas-default-dir`、`draft-close-silent` 等）被改红。
7. 改动自检分母时三处（total / 期望 / Fail 兜底）漏一处。

## 五、验收标准与工具

```powershell
Get-Process -Name QuickNote* -ErrorAction SilentlyContinue | Stop-Process -Force
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build QuickNote.Cs.sln -c Release
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath $exe -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st_f4.txt" -RedirectStandardError "$env:TEMP\st_f4_err.txt" -Wait
Get-Content "$env:TEMP\st_f4.txt" -Tail 18
```

- **通过条件（缺一不可）**
  1. `dotnet build QuickNote.Cs.sln -c Release` → `0 个错误`
  2. 自检末行 = 基线 279/278 + 本卡新增数（VERIFY 写明基线与本卡新增条数），旧断言不红
  3. 新增断言 `ok=true`（命名可微调，能力要对上）：
     - `sidebar-three-sections`（有 WebDAV 时动态区/临时区/远端树三区都在；没有 WebDAV 时远端区不出现）
     - `sidebar-web-root-visible`（配置 WebDAV + 打开本地文件 → 远端树区仍显示其根/内容）
     - `sidebar-shared-filter`（一个过滤词同时作用于三区）
     - `sidebar-collapse-no-gray`（收起后 TreeColumn Width=0 且 MinWidth=0 / 面板不可见，无残留列）
     - `sidebar-handle-toggle`（把手可见并可点击切换面板显示/隐藏）
     - `tree-hotkey-configurable`（`tree_hotkey` 默认 Ctrl+B 生效；改成别的键立即生效；空=禁用）
  4. `--selftest --ui --batch-z` 全量通过
- 交付物：`VERIFY-f4-sidebar.txt` = build 尾 3 行 + 自检末 18 行 + 新断言原样行 + 改动文件清单（+/- 行数）+ defer 项。

## 六、你的判断权与边界

- 拿不准标 `defer`；时间盒 60 分钟；2 轮无果写 defer。
- 硬边界：不部署、不打包、不推 git、不动 `D:\Tools\QuickNote`/`data\`；不增 NuGet 依赖；不做 UI 视觉核实（靠断言）。
- **本次可动**（`src\QuickNote.Cs\`）：
  - `Views/FileTreePane.xaml(.cs)`（三区布局 + 共享过滤 + TempRoot/RemoteRoot 回来 + 把手回调）
  - `EditorWindow.xaml(.cs)`（TreeColumn MinWidth 修复、把手/边界布局、动态根/hotkey 重绑定、AddWindowHotkey）
  - `Views/SettingsPages/HotkeyPage.xaml(.cs)`、`Views/SettingsWindow.xaml.cs`（新热键行）
  - `Services/ConfigBackupService.cs`（`tree_hotkey` 键）
  - `SelfTestRunner.cs`（新增断言 + 分母同步；旧断言只允许按新契约改期望并说明）
