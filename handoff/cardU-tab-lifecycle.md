# HANDOFF — 卡U：三态标签生命周期收口（关闭提示 / 退出分流 / 临时树呈现）

> 工作目录（CB 的 cwd）= `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs`
> 基线 = 当前工作树（`SELFTEST PASS 209/209`，exe 796672 字节）。
> 产物写 `card0-skeleton\_cb_out\20261129-cardU\**`；**哨兵文件名 `VERIFY-cardU.txt`**（交付物第一项必须同名）。

## 一、为什么做

三态标签的关闭与退出语义**没做全**，用户实测：

- 有未保存改动的标签按 Ctrl+W，**没有保存提示**（代码里有 `CloseAsync` 的 Confirm，但很可能没走到：AvalonEdit 会吞窗口级 KeyBinding，项目只为 Ctrl+Shift+F 补过 `PreviewKeyDown` 兜底，Ctrl+W 没补）；
- **退出软件时临时标签没有落成临时存档，临时树是空的**（`SaveUnsavedOnExit` 有实现，但树的“临时”根只读 `temp_cache` 配置，**完全不读 `__unsaved_*.md`**）。

用户给的三态语义（**这是契约，不许自行改**）：

| 标签态 | 关闭动作（Ctrl+W / 双击 / 右键关闭 / 关闭其他） | 退出软件 |
|---|---|---|
| **草稿（常驻，IsDraft）** | 不可关闭；改成**弹窗说明**（现在只在状态栏给一句） | 不管：实时保存 `__scratch.md` |
| **临时标签（Ctrl+N，IsScratch 且非 IsDraft）** | 有改动 → 提示保存（是=另存、否=丢弃、取消=不关） | **静默自动存档**成 `__unsaved_*.md`，**不弹框** |
| **本地 / 远端文件** | 有改动 → 提示保存 | **必须提示保存**（是=存后退出、否=丢弃退出、取消=不退出） |

## 二、定案

### 2.1 关闭路径（只在 `TabManager.CloseAsync` 一处改）

- 关闭入口已全部汇聚到 `TabManager.CloseAsync`（注释：“所有关闭入口都汇聚到这里，一处挡全”）——**不要**去改五个入口。
- 草稿拒绝关闭：`Report("草稿不可关闭（常驻标签）")` 改为**弹窗**（`Confirm`/`Warn` 二选一，建议 `Warn`，不参与 Yes/No 语义）。
- 临时标签 dirty → Confirm 三选不变（`Confirm` 已实现 YesNoCancel）。
- **Ctrl+W 兜底**：在 `EditorWindow.OnWindowPreviewKeyDown` 里补一条（与 Ctrl+Shift+F 同款写法），保证焦点在 AvalonEdit 里也能触发 `CloseCurrentAsync`。

### 2.2 退出路径（`EditorWindow.FlushExitState` 内按态分流）

顺序**必须**是：先问本地/远端 → 再落临时 → 最后落草稿。

1. 收集 `doc.Kind ∈ {L, W}` 且 `Editor.IsDirty` 的标签；
2. 有则弹一次汇总 Confirm（列出文件名）：是=逐个保存、否=丢弃、取消=**中止退出**（返回 false，不落任何盘、不关窗）；
3. 临时标签（`IsScratch && !IsDraft`）静默 `SaveUnsavedOnExit()`，**不弹框**；
4. 草稿走 `FlushDraft()`（已有）。

### 2.3 临时树呈现（`FileTreePane`）

“临时”根现在只看 `temp_cache`（`FileTreePane.xaml.cs:65-71` 的注释写死了），改成三类并列、各自可辨识：

| 类别 | 数据源 | 显示 |
|---|---|---|
| 活跃临时标签 | `TabManager.Documents` 里 `IsScratch && !IsDraft` | 名称 + 后缀 `(未保存)` |
| 未保存存档 | `data\__unsaved_*.md`（正则 `^__unsaved_(\d{8}_\d{6})_(.+)\.md$`） | 名称 + 后缀 `[存档]` |
| 缓存条目 | 配置 `temp_cache` | 名称 + 后缀 `[缓存]` |

展开 `__unsaved_*` 节点 = 打开为临时标签；右键给它一个「删除存档」（走文件删除，需确认）。

### 2.4 恢复幂等（`TabManager.RestoreUnsavedTabs`）

恢复成功后**先 rename 成 `.restored` 再删**；删不掉就留 `.restored`（不参与下次恢复），并在 `Log.Warn` 记一条。

### 2.5 可改文件（白名单）

- `Services\TabManager.cs`、`Views\FileTreePane.xaml(.cs)`、`Views\EditorWindow.xaml(.cs)`（仅 `FlushExitState` / `OnWindowPreviewKeyDown` / 关闭入口相关）、`SelfTestRunner.cs`（只加断言）
- **禁改**：`Services\UpdateCheck.cs`、`Views\SettingsWindow.xaml.cs`、`Views\SettingsPages\**`、`Services\Panel*`、`card5-localcal\**`、py 版、`~/.dsh\**`

## 三、验收（机械判据，全部代码级；不做 UI 视觉验证）

```
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build card0-skeleton\src\QuickNote.Cs\QuickNote.Cs.csproj -c Release    # ① : error = 0
QuickNote.Cs.exe --selftest --ui --batch-z                                     # ② PASS n/n，n ≥ 216，既有 209 段逐条不降
```

新增断言（名称固定，7 条）：

| 断言 | 判据 |
|---|---|
| `close-prompt-all-entries` | 5 个关闭入口（Ctrl+W / 双击 / 右键关闭 / 关闭其他 / 关闭全部）各关一个 dirty 本地标签 ⇒ Confirm 调用计数 = 5（用假 Host 计数，不弹真框） |
| `close-prompt-scratch` | dirty 临时标签关闭 ⇒ Confirm 计数 +1；选「是」走 `SaveScratchAs`（断言另存被调用 1 次） |
| `close-draft-reject-dialog` | 草稿关闭 ⇒ 拒绝（返回 false）、标签仍在、`Warn` 被调 1 次 |
| `exit-temp-autosave-silent` | 2 个 dirty 临时标签 + 退出 ⇒ 生成 2 个 `__unsaved_*`，Confirm 计数 = 0 |
| `exit-local-prompt` | 1 个 dirty 本地标签 + 退出 ⇒ Confirm 计数 = 1；模拟选「取消」⇒ `FlushExitState` 返回 false 且**未写任何 `__unsaved_*`** |
| `exit-unsaved-in-tree` | 造 1 个 `__unsaved_*` ⇒ 树的“临时”根下出现带 `[存档]` 标记的节点 |
| `unsaved-restore-idempotent` | 同一 `__unsaved_*` 连跑两次 `RestoreUnsavedTabs()` ⇒ 只出 1 个标签，`.restored` 只有 1 个 |

交付物：`VERIFY-cardU.txt`（哨兵）、`NOTES.txt`、`DIFF.txt`、`build.log`、`selftest-batch-z-*.txt`。

## 四、护栏（违反即打回）

1. **不做 UI 视觉判断**：不截图、不起窗口看观感、不写视觉断言；观感由用户实机验。
2. **不许改既有 209 段判据的数值或语义**；新增只能加，分母只能增。
3. **不许吞异常**：任何写盘/删除失败必须 `Log.Warn` + 状态栏提示。
4. 退出分流顺序不许反（先问 → 再落临时 → 再落草稿），否则用户取消时已经写盘。
5. 每文件一次写成，禁回读自己产物再补全；产物只落 `_cb_out\20261129-cardU\`。
6. 不整目录覆盖、不改版本号、不打包。

## 五、判断权

- 允许：白名单内实现 + 7 条新断言。
- 拿不准 ⇒ `defer` + 理由写 `NOTES.txt`，别自己发明语义。
- 时间盒 50 分钟；到点先交现状（`VERIFY-cardU.txt` 写清做到哪一步）。
