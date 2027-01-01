# cardAC · 正式文件的实时临时快照（Office AutoRecover 式）

## 一、为什么做这件事

QuickNote 的架构纲领是「**基于可信链路，远端直接访问写入**」（见 `~/.dsh/docs/2026-11-29-webdav-name-index.md` §〇）：远端文件就是唯一真身，打开 = GET，保存 = PUT。

重构时**刻意没做自动保存**——因为自动保存会在用户没打算提交时反复写远端，把 NAS 自带的多版本历史机会吃掉。

代价是一个真实漏洞：**正式文件（本地/远端已存在的文件）在编辑期间没有任何副本**。用户打开远端 `会议记录.md` 改了 300 字，进程被结束 / 崩溃 / 断电 → 全丢，远端还是旧版。

现状核对（不要重新推导）：

- 草稿标签（`IsDraft`）有 500 ms 防抖落盘到 `data\__scratch.md`，启动读回（`TabManager.cs:504 FlushDraft()`、`:855-867`、`EditorWindow.xaml.cs:2115-2122`）；
- 脏标签只在**正常退出**时落 `data\__unsaved_<时间戳>_<名>.md`（`TabManager.cs:529`、`EditorWindow.xaml.cs:2373`）；
- 全仓**没有**正式文件的实时快照，也**没有**异常退出判定（`session.lock` / crash 关键字零命中）；
- 缓存目录纪律：`DataDir = <exe>\data`，注释明确「**不能**写 local_root / WebDAV，否则污染用户笔记树」。

要做的是把草稿那套的可靠性**推广到正式文件**：实时快照 + 保存成功后清除 + 异常退出后在临时树里出现"未保存的版本"，用户自己决定覆盖还是另存。

## 二、要做成什么样

```
<exe>\data\autosave\<tabHash>.md     每个正式文件标签一份实时快照
<exe>\data\autosave\index.json       元数据（见下）
<exe>\data\session.lock              启动写、正常退出删
```

`index.json` 每条：`{ tabHash, storeKind: "local"|"dav", path, baseName, origMtimeTicks, snapshotAt, dirty, caret }`

1. **落盘**：标签满足 `doc.Store != null && !doc.IsScratch && !doc.IsDraft` 且 `doc.Editor.IsDirty`，编辑器文本变化后**防抖 800 ms** 写快照（UTF-8 无 BOM、`\n` 换行，与现有 `NormalizeNewlines` 口径一致）。
2. **清除（关键）**：挂在 `TabManager.SaveAsync` **写盘返回成功之后**（`MarkSaved()` 同一处），删该标签快照与 index 条目。**写失败一律不清**。
3. **异常退出**：启动时 `session.lock` 存在 ⇒ 上次非正常退出 ⇒ 把 `index.json` 里仍 `dirty` 的快照恢复成**临时树第四类「上次会话未保存」**（现有三类：活跃临时标签 / `__unsaved_*` 存档 / `temp_cache`，见 `FileTreePane.xaml.cs:101-102`）。
4. **恢复后的行为**：打开为**临时标签**（`IsScratch=true`，标题 `<原名> (恢复·未保存)`）；**绝不自动写回原文件**；用户按 Ctrl+S 时才询问「覆盖原路径 / 另存为」。
5. **统一写入方**：实时快照成为唯一写入方。正常退出时**不再另写** `__unsaved_*`，改为「把仍 dirty 的快照登记为存档」，让临时树那三类显示不变（自检 `exit-unsaved-in-tree` / `unsaved-restore-idempotent` 的语义必须保持通过）。
6. **限额与轮转**：单文件 > 4 MB 不缓存（记一条「过大未缓存」日志）；`autosave` 目录总量超过上限按最旧删；TTL 复用 `temp_ttl_days`（默认 7 天）。

## 三、用户已定的决策（不要改）

| 决策 | 内容 |
|---|---|
| 本地还是远端 | 快照**只写本地** `data\`；远端只在用户显式保存时被写一次 |
| 多版本 | 本地缓存**不占用** NAS/坚果云的远端多版本历史；这是本卡存在的理由 |
| 清除时机 | 保存**成功后**清除（不是按键时） |
| 恢复位置 | 临时树里能看到，像 Office 的 AutoRecover |
| 自动保存远端 | **仍不做**。不要顺手加任何"定时 PUT" |
| 原子写/并发 | 不做，靠 NAS 多版本兜底 |

## 四、常见失败长什么样

1. **把清除挂在"按下 Ctrl+S"上** → PUT 失败时既没写成远端、快照也删了，用户归零。必须挂在写成功之后。
2. **两个写入方**（实时快照 + 退出时 `__unsaved_*`）→ 同一份内容写两处、恢复出重影。按第二节第 5 条统一。
3. **恢复时自动写回原文件** → 直接破坏远端真身，等于把 AutoRecover 变成自动保存。命令禁止。
4. **无上限落盘** → `data\` 被大文件喂胖，用户还蒙在鼓里。限额必须写。
5. **忘记 `Store == null` 的标签**（草稿/临时）→ 给它们也建快照，与 `__scratch.md` 逻辑打架。
6. **三处字面量只改一处** → 自检必红。`SelfTestRunner.cs` 的 `total`、`batchZOk` 期望、`Fail()` 兜底三处同步。上一张卡（cardAB）交付后分母预期 **253**；本卡 +6 → **259**。
7. **改到别的既有断言** → 一个字都不许动（`exit-unsaved-in-tree` 等应保持原期望并通过）。

## 五、验收标准与工具

```powershell
Get-Process -Name QuickNote* -ErrorAction SilentlyContinue | Stop-Process -Force
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\card0-skeleton
dotnet build QuickNote.Cs.sln -c Release          # 期望 0 个错误
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath $exe -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st_ac.txt" -RedirectStandardError "$env:TEMP\st_ac_err.txt" -Wait
Get-Content "$env:TEMP\st_ac.txt" -Tail 15
```

- **通过条件（缺一不可）**
  1. `dotnet build` → `0 个错误`
  2. 末行 `SELFTEST PASS 259/259`（253 + 6；若实测基线不是 253，以「实测基线 + 6」为准并在 VERIFY 写明基线）
  3. 下列 6 条断言 `ok=true`：
     - `autosave-snapshot-written`（改字后等 ≥1 s，快照文件存在且内容等于编辑器文本，含中文与 CRLF→LF 归一）
     - `autosave-cleared-on-save-success`（`SaveAsync` 成功后该标签快照与 index 条目都消失）
     - `autosave-kept-on-save-fail`（fake store 写失败 ⇒ 快照仍在，且状态栏/日志有失败记录）
     - `autosave-crash-restore`（伪造 `session.lock` + 一份 dirty 快照 → 启动后临时树出现该条目，打开为 `IsScratch=true` 的标签且标题带恢复标记）
     - `autosave-no-remote-write`（从改字到快照落盘、再到崩溃恢复，全程 WebDAV 写调用次数 = 0）
     - `autosave-limit-and-ttl`（超 4 MB 不缓存；超 TTL 的残留快照被清理）
- 交付物：`VERIFY-autosave.txt` = build 尾 3 行 + 自检末 12 行 + 6 条断言原样行 + 改动文件清单（+/- 行数）+ `defer` 项。

## 六、你的判断权与边界

- 拿不准标 `defer`；时间盒 **60 分钟**。
- 硬边界：不部署、不打包、不推 git、不动 `D:\Tools\QuickNote`；**不新增任何远端写入路径**；不引入新 NuGet 依赖。
- **本次只碰这些文件**：
  - 新增 `src\QuickNote.Cs\Services\AutosaveStore.cs`
  - 修改 `src\QuickNote.Cs\Services\TabManager.cs`（TextChanged 防抖、`SaveAsync` 后清、退出时登记、`__unsaved_*` 统一）
  - 修改 `src\QuickNote.Cs\EditorWindow.xaml.cs`（启动恢复、`session.lock`、退出收尾）
  - 修改 `src\QuickNote.Cs\Views\FileTreePane.xaml.cs`（临时树第四类）
  - 修改 `src\QuickNote.Cs\SelfTestRunner.cs`（6 条断言 + 三处字面量）
