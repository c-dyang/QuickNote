# cardZ · 远端文件名索引 + 可插拔加速层

## 一、为什么做这件事

QuickNote.Cs 的远端（WebDAV）搜索现在是**串行 BFS + 深度限 4 + 命中共用一个 truncated 标记 + 全部跑完才一次性渲染**，具体在
`src\QuickNote.Cs\Views\FileTreePane.xaml.cs`（1467 行）：

- 远端遍历 `CollectRemoteAsync`（约 :459 起）用 `while (queue.Count > 0) { await store.ListAsync(...) }` **串行**发 PROPFIND；
- `FilterRemoteDepth = 4` 硬截断，第 5 层往下的文件永远搜不到；
- 本地 ① 与远端 ② **共用同一个 `truncated`** 变量，本地命中先到 `FilterHitLimit = 200` 就直接 `return true`，**远端一次都不跑**；
- `RenderFilterResults(hits)` 只在全部结束后调用一次，所以搜索期间界面是空的。

这两条 bug 在现有自检里已经被固化成「期望」：`UI filter-remote-store ok=true bulk_hits=200 truncated=true deep_found=true buried_found=false max_depth=3`
—— `buried_found=false` 就是本卡要修的东西。

实测数据（对 MiniServer `http://sirenyp.cn:63505/Webdavmini/Notes/`，2026-11-29）：

- WebDAV 可见目录 **113** 个（NAS `find` 137，差的 24 个全在一个 `@eaDir`，WebDAV 整体隐藏）
- 文件 1989、md 1220、最深 12 层
- `PROPFIND Depth:1`：首包 174ms，**同连接后续 23–33ms**
- 全树串行 3375ms；60 目录串行 1587ms / **4 并发 953ms** / 8 并发 708ms，0 失败
- 目录自身 `getlastmodified` 与 `getetag` **随子项增删改都会变**（临时目录实测，已删）

同时已排除群晖自带索引：`SYNO.FileStation.Search` 对两个账户（普通 + 管理员）统一返回 `success=true` + 空结果，连 NAS 上真实存在的顶层文件名都 0 命中，Universal Search 界面自报「数据库错误」。

用户 2026-11-29 拍板：**本地 → WebDAV 目录索引 → 可插拔加速层（默认全关）**。设计已冻结，见
`C:\Users\HTPC\.dsh\docs\2026-11-29-webdav-name-index.md`（**唯一权威**，动手前先读完）。

## 二、要做成什么样

### 2.1 数据层（新增）

`src\QuickNote.Cs\Services\Accelerators\WebDavNameIndex.cs`
—— 「远端文件名快照」：全量扫描一次全部目录（4 并发），把 `FileEntry` 摊平成一张表存本地 JSON，之后**搜索只查这张表**，零网络。

- 扫描：`IFileStore.ListAsync`，`SemaphoreSlim(4)` 有界并发；BFS 深度不设人为上限（跟真实层级，实测 12 层）
- 持久化：`%LOCALAPPDATA%\QuickNote\remote-name-index.json`，形状照抄已有的 `card1-caldav\src\CalDavService\CalendarCatalogCache.cs`（DTO + 原子 tmp→move + 版本号），**不要回读自己写的文件再"补全"**
- 刷新策略：TTL（默认 10 分钟）+ 手动刷新；到期后**后台**重建，重建期间搜索照旧用旧表
- 容量守门：条目数上限（默认 20000），超了只存前 N 并记 `truncated`

`src\QuickNote.Cs\Services\Accelerators\IRemoteNameSearch.cs` / `AcceleratorRegistry.cs`
—— 加速层接口与静态注册表。**契约以定稿文档第四节为准，逐字照抄**：

```csharp
Task<RemoteNameSearchResult> SearchAsync(string root, string keyword, int limit, CancellationToken ct);

public sealed record RemoteNameSearchResult(
    RemoteNameHit[] Hits, bool IsComplete, string? Error, long ElapsedMs);

public sealed record RemoteNameHit(string RelativePath, bool IsDirectory, string SourceId);
```

四条硬约定：结果与状态**绑定在同一次调用**（禁止用 `LastError`/`LastElapsedMs` 这类可变字段，连续搜索会互相覆盖）；普通错误转 `Error` 不抛，但 `OperationCanceledException` **必须原样抛出**；`RelativePath` 与 `FileEntry.Path` 同格式；无探测无自动启用。

`src\QuickNote.Cs\Services\Accelerators\SynologyFileStationSearch.cs`
—— 首个加速层实现，**默认不启用**。七条实现细则（前六条是 2026-11-29 在本机实测出来的）：

1. **API 发现不写死**：先 `SYNO.API.Info` 查 `path` / `minVersion` / `maxVersion` / `requestFormat`，再决定入口与请求格式，别假设永远 `/webapi/entry.cgi`。
2. 必须 form-encoded（JSON body 一律 `101`）；`Search.list` 的 `taskid` **不能带引号**（带引号 5s 后 `code 600`）；`Search.list` 的 `limit` 默认 `0` = 一条不返回，而 `List.list` 的 `limit` 默认 `0` = 全部——语义相反。这些写进头注释并标注 DSM 版本与验证日期。
3. **`pattern` 是大小写不敏感 glob**，不含通配符会自动前后补 `*`，逗号分隔多模式 ⇒ 用户关键词必须先把 `* ? , [ ]` 转义成字面量，不能直接当表达式拼。
4. **分页不用 `-1`**：按 QuickNote 结果上限用 `limit`/`offset` 收，够了就停。
5. **task 生命周期**：拿到 `taskid` 即进清理责任范围——正常完成 `clean`；超时/取消先 `stop` 再 `clean`；清理失败只记日志，不得掩盖原错误。
6. **空结果不等于成功**：必须区分「成功无命中 / 成功有结果 / task 无效或消失 / API 错误 / 超时或取消」。`list` 返回 `finished=true` 但无 `total`/`files` **不算成功**（本机实测就是这个形态）。
7. **路径映射单独验**：群晖 `folder_path` 与返回 `path` 都以共享文件夹为起点，不等于 QuickNote 的 WebDAV 相对路径；要对远端根做映射 + 前缀校验，根以外一律丢弃。

`src\QuickNote.Cs\Services\RemoteSearchOptions.cs`
—— 从 `quicknote_config.json` 读：

```json
"remote_search": { "accelerators": [], "per_layer_timeout_ms": 3000, "index_ttl_minutes": 10 }
```

**缺省 / 空数组 = 全关**，且旧配置文件（没有这个节点）必须照常启动。

### 2.2 UI 层（改 `FileTreePane.xaml.cs` 的过滤段，别动别的段）

- 本地 ① 命中立即可见：先渲染本地结果（≤100ms）
- 远端 ② 读 `WebDavNameIndex` 的表：表就绪就直接查表（毫秒级）；表未就绪（首次启动）就先起后台扫描、本次只显示本地 + 一行「远端索引建立中」
- 加速层 ③：每层独立超时，结果按 `RelativePath` 去重后**追加**在主结果之后；任何一层失败/超时只是少几条，不影响别的层
- **拆掉共用 `truncated`**：本地和远端各自的截断状态分开，本地到上限**不再**阻止远端
- **删掉 `FilterRemoteDepth` 这层人为深度限制**（索引表里本来就有全深度）
- 保留现有 300ms debounce、`CancellationTokenSource`、`ReferenceEquals(_filterCts, cts)` 的过期结果保护

### 2.3 设置页（新增）

`Views\SettingsPages\RemoteSearchPage.xaml(.cs)`：由 `AcceleratorRegistry.All` **遍历生成**勾选列表（每行：`DisplayName` + `Describe` + 上次状态 `LastError`/`LastElapsedMs`），加一个「立即检测」按钮（点了才真调一次，显示结果；**不做任何自动探测/自动启用/自动禁用**）。
在 `Views\SettingsWindow.xaml(.cs)` 里注册这个页，改动限必要的最小行数（别的设置页结构别动）。

## 三、用户/上级已定的决策（不要替他改）

| 决策 | 内容 |
|---|---|
| 并发度 | **4**。8 只快 25%，对一条 frp 隧道不值当；不许自己调到 8/16 |
| 刷新策略 | 全量刷新 + TTL，**不做** ETag 级增量（不扩 `WebDavChild`/`FileEntry` 的字段） |
| 加速层默认 | **全关**（`accelerators` 空数组）；只能手动勾选 |
| 加速层权力 | 只追加命中，不许影响主结果集与排序；不许自动探测/自动启用/自动禁用 |
| 加速层失败 | 返回空 + `LastError`，**绝不抛异常** |
| 索引内容 | 只按**文件名**（与 `Services\LocalNameSearch.cs` 的语义对齐），不做全文内容检索 |
| 群晖索引 | 不作为默认路径；即使勾选也只走 `SYNO.FileStation.Search`，不走 `SYNO.Finder.*` |
| 判定口径 | 「加速层全关时行为与改动前一致」必须由一条断言守住 |

## 四、上一轮/常见失败长什么样

1. **自检三处字面量只改一处** → 必红。`SelfTestRunner.cs` 里 `total` 的字面量、batch-z 段对 `batchZOk` 的期望值、以及 `Fail()` 兜底路径里的同一个数，**三处必须同步**。本卡要求最终打印 `SELFTEST PASS 237/237`（229 + 8）。
2. **顺手改了别的既有断言** → 除下文明确要求的两处，其它断言的期望值一个字都不许动。
3. **在自检里发真实网络请求** → 自检必须可离线跑；用 fake `IWebDavTransport` / fake `IRemoteNameSearch`（`SelfTestRunner.cs` 里已有 fake store 的先例，约 :9818）。
4. **边写边回读自己写的产物再"补全"** → 内容翻倍。每个文件写一次。
5. **拿 UI 截图/肉眼判断当验收** → 禁止。UI 视觉由用户本人验收，本卡只交代码 + 机械判据。
6. **自作聪明把索引放到别的目录或别的格式** → 缓存路径与 DTO 形状照抄 `CalendarCatalogCache`，别自创。
7. **把 Config 读坏**：旧配置没有 `remote_search` 节点时必须正常工作（有断言守这条）。
8. **把 `list` 的 `finished=true` 但无 `total`/`files` 当成"搜索成功"** → 那正是本机的坏形态，必须归入「task 无效或消失」，不能静默返回空结果。
9. **用可变字段（`LastError` 之类）存调用状态** → 连续搜索时 A 的迟到写入会覆盖 B，设置页显示的错误就不属于最近那次搜索。状态必须随返回值走。
10. **把 `OperationCanceledException` 当普通失败吞掉** → 取消语义丢失，且 NAS 端 task 会漏清理。

## 五、验收标准与工具（你自己验，验到 PASS 再交）

```powershell
# 0) 先确认没有别的 QuickNote.Cs 在跑，否则热键断言会因 1409 全红
Get-Process -Name QuickNote* -ErrorAction SilentlyContinue | Stop-Process -Force

# 1) 构建
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\card0-skeleton
dotnet build QuickNote.Cs.sln -c Release

# 2) 自检（WinExe 没有控制台输出，必须重定向）
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath $exe -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st.txt" -RedirectStandardError "$env:TEMP\st_err.txt" -Wait
Get-Content "$env:TEMP\st.txt" -Tail 15
```

- **通过条件（机器可判，缺一不可）**
  1. `dotnet build` → `0 个错误`
  2. 输出最后一行 `SELFTEST PASS 242/242`（229 + 13）
  3. 下列 13 条断言 id 全部出现在输出且 `ok=true`：
     - `remote-index-cache-roundtrip`（1220 条含中文名的表存→读，条数与字段一致）
     - `remote-index-scan-concurrency`（fake transport 记录并发峰值，断言 ≤4 且 >1）
     - `remote-index-local-remote-both`（本地命中到 200 上限后，远端仍被调用且结果被追加）
     - `remote-index-depth-beyond-4`（fixture 造 6 层，深层文件能搜到）
     - `accelerator-registry-lists`（注册表能列出已注册实现）
     - `accelerator-merge-dedupe`（fake 加速层返回与索引重复的路径 ⇒ 结果里只出现一次）
     - `accelerator-result-per-call`（连续两次 `SearchAsync`，各自带回自己的 `Error`/`ElapsedMs`，第二次不覆盖第一次的返回值）
     - `accelerator-cancel-propagates`（fake 内抛 `OperationCanceledException` ⇒ 调用方收到该异常，不被转成空结果）
     - `accelerator-default-off`（`remote_search` 缺省或空数组 ⇒ 启用列表为空）
     - `nas-glob-escape`（关键词 `a*.md` / `x,y` / `[1]` 被转义成字面量，断言最终 `pattern` 里不含未转义的元字符）
     - `nas-paging-bounded`（fake 返回足量结果，断言按上限收且请求次数 >1、未使用 `limit=-1`）
     - `nas-task-cleanup`（fake：取消/超时路径下 `stop` 与 `clean` 都被调用；`clean` 抛错时原始 `Error` 仍保留）
     - `nas-path-root-mapped`（远端返回 `/video/a.md` 与根外 `/other/b.md` ⇒ 只有根内那条进结果，相对路径正确）
  4. 既有断言 `filter-remote-store` 的证据串改成含 `local_truncated=true remote_truncated=false buried_found=true`（这是本卡修 bug 的直接证据；`deep_found`、`bulk_hits` 保持不变）
- **交付物**：`VERIFY-remoteindex.txt`，内容 = build 尾 3 行 + 自检最后 12 行 + 上面 8 条断言各自的原样行 + `filter-remote-store` 那行 + 改动文件清单（每文件 +/- 行数）。落在你的工作目录。

## 六、你的判断权与边界

- 规范没写到的细节：按「五年后还成立吗 / 别人能不能照着做」判断，不要为整齐牺牲语义。
- 拿不准的标 `defer` 写进 `VERIFY-remoteindex.txt`，**宁可少改一处，不要改错一处**。
- 时间盒 **60 分钟**；超时就把已完成部分按上面格式交付，并写明卡在哪。
- 硬边界：**不部署、不打包、不推 git、不动 `D:\Tools\QuickNote`**；只在源码树里改下面这些文件。
- **本次只碰这些文件**（清单外一律不改，需要时先问）：
  - 新增 `src\QuickNote.Cs\Services\Accelerators\IRemoteNameSearch.cs`
  - 新增 `src\QuickNote.Cs\Services\Accelerators\AcceleratorRegistry.cs`
  - 新增 `src\QuickNote.Cs\Services\Accelerators\WebDavNameIndex.cs`
  - 新增 `src\QuickNote.Cs\Services\Accelerators\SynologyFileStationSearch.cs`
  - 新增 `src\QuickNote.Cs\Services\RemoteSearchOptions.cs`
  - 修改 `src\QuickNote.Cs\Views\FileTreePane.xaml.cs`（只动过滤段）
  - 新增 `src\QuickNote.Cs\Views\SettingsPages\RemoteSearchPage.xaml` + `.xaml.cs`
  - 修改 `src\QuickNote.Cs\Views\SettingsWindow.xaml` + `.xaml.cs`（只加页注册）
  - 修改 `src\QuickNote.Cs\SelfTestRunner.cs`（只加 8 条断言 + 改 1 条既有断言 + 三处字面量）
  - 必要时最小改动 `src\QuickNote.Cs\StartupOptions.cs` / `AppShell.cs`（仅为把 `remote_search` 配置读进来）
