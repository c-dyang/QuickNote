# cardF6 · 两个遗留 bug：托盘「设置」不唤起主窗；外部打开 md 要置前

> 前置：F1–F5 已落（本卡基于 cardF5 之后的 HEAD，基线自检以 F5 交付的数值为准，写进 VERIFY）。
> 用户实测（高配 PC，2027-01-01）："托盘点设置 主窗口回忆起出来"；"外部打开md 确实打开了 quicknote不会抢前台状态"。

## 一、为什么做这件事（现象 + 根因，已定位）

1. **托盘点「设置…」→ 主窗口被唤起**
   - 根因：`AppShell.OpenSettingsFromTray()`（AppShell.cs:342–351）把 `editor.BringToFront()` 当第一步塞进 `InvokeSettingsEntry`（先唤醒主窗 → 再开设置窗）。用户期望：**只开设置窗，主窗不要被唤出来**（隐藏就继续隐藏、在后台就继续在后台、最小化就继续最小化）。
   - 相关：`EditorWindow.OpenSettings()`（EditorWindow.xaml.cs:3554–3618）里 `if (IsVisible) win.Owner = this;` 然后 `ShowDialog`。
   - 旧用例 `UI tray-settings`（SelfTestRunner.cs 约 5507–5535）断言 `brought == 1 && opened == 1`，按新契约要改成 `brought == 0`（opened==1）。
2. **外部打开 .md 确实在 QuickNote 里打开了，但 QuickNote 不抢前台**（窗口在前台别的程序时，双击 md 后 QuickNote 还在后台）
   - 根因：`AppShell.DeliverOpenPaths()`（AppShell.cs:514–538）末尾 `if (!wasVisible) editor.BringToFront();` —— 只有窗口本来不可见才置前；「已可见但在后台」这条最常走的路径直接不置前。
   - 外部打开的入口都汇聚到 `DeliverOpenPaths`（pipe：`OnOpenPathsFromPipe`→UI 线程→`DeliverOpenPaths`；文件队列：`OnOpenQueueTick`→`DeliverOpenPaths`）。
   - `EditorWindow.BringToFront()`（约 1175–1203）已有「显示 + 从最小化恢复 + AttachThreadInput 绕前台锁 + 60ms 重试 + Activate 兜底」，直接复用，不另写一套。

## 二、要做成什么样

### A. 托盘「设置」不唤起主窗
- `OpenSettingsFromTray()` 去掉「先 `editor.BringToFront()`」这一步；`InvokeSettingsEntry` 的 `bringToFront` 传 `null`（或改签名），不再碰主窗的可见性/窗口状态/Z 序/ Activated。
- 设置窗**自己必须能正常出现在前台并可交互**：
  - 主窗口不可见（隐藏/最小化/从未显示）⇒ 设置窗独立显示（不设 Owner，ShowInTaskbar 合理），由托盘点击（进程在前台）正常激活；主窗保持原状。
  - 主窗口可见（即使在前台 or 后台）⇒ 仍可 `win.Owner = this`，但不得因此激活/置前主窗。
- 主窗口菜单「设置…」仍走 `EditorWindow.OpenSettings()`，行为不变。
- 日志里那条「设置入口：唤醒主窗并打开设置窗」按新语义改（例如「设置入口：打开设置窗（不唤醒主窗）」）。

### B. 外部打开 md ⇒ 把 QuickNote 置前并激活
- `DeliverOpenPaths` 末尾**一律** `editor.BringToFront()`（去掉 `if (!wasVisible)` 条件）：窗口隐藏→显示置前；最小化→恢复置前；可见但在后台→置前；文件打开后其标签为当前激活标签。
- 不改 `OpenChannel` 的 `TrySendWake`/`woke` 协议和单实例判定；`OnWakeFromPipe`→`ShowEditorWindow` 不变。
- 注意：`DeliverOpenPaths` 在 `OnOpenQueueTick` 启动首轮消费遗留队列时也会跑（那是另一场景），行为按「路径投递了就要置前」即可，别特意豁免。

### C. 自检
- 旧断言 `UI tray-settings` 改为 `brought == 0 && opened == 1`（VERIFY 写明契约变更）；`InvokeSettingsEntry(bringToFront: null, ...)` 要 allow null。
- 新增断言（命名可微调，能力对得上）：
  - `tray-settings-no-main-bring`（InvokeSettingsEntry 不带 bringToFront 也能打开；brought 计数=0）
  - `external-open-brings-front`（窗口可见且非最小化 → 外部投递路径后 `BringToFrontAttempts > 0`，并且文件成为当前标签）
  - `external-open-when-hidden`（窗口隐藏 → 投递后窗口可见且置前过一次）
- 分母三处（total / 期望 / Fail 兜底）同步。

## 三、已定决策（不要改）

| 决策 | 内容 |
|---|---|
| 托盘设置 | 只开设置窗；主窗的可见性/窗口状态/激活状态一个都不变 |
| 设置窗 | 自己出现在前台、可交互 |
| 外部打开 | 一律置前并激活（不管窗口之前是否可见） |
| 单实例唤醒协议 | 不变 |
| 主窗菜单「设置…」 | 不变 |
| 不做 | 不动 F4/F5 的侧栏布局、三区、hokey 配置、过滤逻辑 |

## 四、常见失败样子

1. 删了 `BringToFront` 但托盘点设置后设置窗没在前台（被别窗盖住/没激活）→ 要确保设置窗自己激活。
2. 主窗隐藏时保留 `win.Owner = this` → 异常或设置窗不显示；Owner 只在主窗可见时设。
3. 外部打开只改 pipe 忘了队列（或反之）——两者都走 `DeliverOpenPaths`，改一处即可，别漏。
4. 外部打开置前了但标签不是新文件/焦点不在编辑器（需确认 `OpenPathDeferred` 完成后新标签激活）。
5. 改旧断言没写 VERIFY 说明 / 分母三处漏同步。
6. 拿不准在 F5 未落地的文件上乱改（本卡要基于 cardF5 落地后的 HEAD 做）。

## 五、验收标准与工具

```powershell
Get-Process -Name QuickNote* -ErrorAction SilentlyContinue | Stop-Process -Force
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build QuickNote.Cs.sln -c Release
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath $exe -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st_f6.txt" -RedirectStandardError "$env:TEMP\st_f6_err.txt" -Wait
Get-Content "$env:TEMP\st_f6.txt" -Tail 14
```

- **通过条件（缺一不可）**
  1. `dotnet build QuickNote.Cs.sln -c Release` → 0 个错误
  2. 自检末行 = F5 基线 + 本卡新增数（VERIFY 写明基线与新增条数）；旧断言不红（除按契约改期望的 tray-settings）
  3. 新断言 `ok=true`：`tray-settings-no-main-bring`、`external-open-brings-front`、`external-open-when-hidden`
- 交付物：`VERIFY-f6-tray-open.txt` = build 尾 3 行 + 自检末 14 行 + 新断言原样行 + 改动文件清单（+/- 行数）+ defer 项。

## 六、你的判断权与边界

- 拿不准标 `defer`；时间盒 45 分钟；2 轮无果写 defer。
- 硬边界：不部署、不打包、不推 git、不动 `D:\Tools\QuickNote`/`data\`；不增 NuGet 依赖；不做 UI 视觉核实。
- **本次可动**（`src\QuickNote.Cs\`）：
  - `AppShell.cs`（OpenSettingsFromTray / InvokeSettingsEntry / DeliverOpenPaths）
  - `EditorWindow.xaml.cs`（OpenSettings 的 Owner/激活处理；如需 BringToFront 细节微调）
  - `SelfTestRunner.cs`（新增断言 + tray-settings 改期望 + 分母同步）
