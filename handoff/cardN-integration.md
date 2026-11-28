# HANDOFF — 卡N：集成本机日历服务 + 四档降级真机验收 + 重打包

> 工作目录（CB 的 cwd）= `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs`
> 本卡是**串行卡**：卡Q（`card5-localcal/`）与卡T/T2（card0 面板层）都已交付并**经主 agent 独立复验通过**，现在把它们接起来。
> 产物写 `card0-skeleton\_cb_out\cardN\**`。

## 一、为什么做这件事

PIM 方向的终态（用户 2026-11-28 08:46 / 08:51 拍板）：**md 是内容真源，日历层做时间轴；日历层可插拔 —— 有 CalDAV 用 CalDAV，没有 CalDAV/WebDAV 也必须有完整本机日历库，任何一档都不许缺功能；WebDAV 在位时用 ICS 放远端实现跨设备。**

现在两块零件都在，但**还没接**：

| 件 | 状态 | 位置 |
|---|---|---|
| `LocalCalService : ICalendarService`（ICS，一事件一 `.ics`，目录即日历，位置由 `IFileStore` 决定） | ✅ 31 用例 / 162 断言全过（主 agent 独立复跑 31/31） | `card5-localcal/src/LocalCal/` |
| `PanelCalendarSource`（日历层优先 / md 兜底 / 绑定 / 窄回写）+ `calendar_backend` 键（none/local/caldav，`local` 目前只有注入点） | ✅ 179/179（主 agent 独立复跑 179/179） | `card0-skeleton/src/QuickNote.Cs/Services/` |
| 集成 | ❌ **本卡要做的** | `PanelApiBridge.LocalCalendarFactory` 还是 null |
| 发版包 | ❌ 03:34 出的 zip/SFX 里**没有** `LocalCal.dll`，且发布说明只到 160 条断言 | `_release/` |

## 二、要做成什么样

### 1) 两个新配置键（契约，不许改名）

| 键 | 取值 | 默认 | 语义 |
|---|---|---|---|
| `calendar_location` | `local` / `webdav` | `local` | 仅 `calendar_backend=local` 时有意义：ICS 放哪 |
| `calendar_dir` | 相对路径 | `calendar` | `IFileStore` 根下的相对目录，其下每个子目录 = 一个日历 |

- `calendar_backend` / `calendar_id` 已存在（卡T 加的），沿用
- 非法值 ⇒ 回落默认 + `Log.Warn`；两键登记进 `ExtraFieldKeys`，`ToJson` 固定输出，`ResetEditableToDefaults` 复位
- 设置页（`Views/SettingsPages/LocalPage.xaml`）在「日历层」下面加「日历位置」下拉（本地 / WebDAV）+「日历目录」文本框

### 2) 接线（关键改动，只有这一处）

`PanelApiBridge.LocalCalendarFactory`（卡T 留的注入点）在启动装配时接成真实现：

```
calendar_backend = local →
    IFileStore store = calendar_location == webdav
        ? FileStoreFactory().CreateWebDav(webdav.url, webdav.user, webdav.password, webdav.root)
        : FileStoreFactory().CreateLocal(local_root);
    factory = new LocalCalServiceFactory(store, calendar_dir);
    cal     = factory.Create();   // calendar_id 空 ⇒ 用 "local"，不存在则首次 Create 时自动建
calendar_backend = caldav → 沿用卡T 的 CalDavCalendarService 构造（不动）
calendar_backend = none   → 不构造，行为与卡P/P3 逐字节一致
```

- `calendar_backend=local` 但 `calendar_location=webdav` 而 `webdav.url/user/root` 缺 ⇒ `configured:false` + hint「calendar_backend=local+webdav，但 WebDAV 未配置（设置 → 本地）」，**不许**偷偷回落本地
- `local_root` 为空且 `calendar_location=local` ⇒ 同样 `configured:false` + hint
- 构造失败/`IFileStore` 抛异常 ⇒ **退回 md 源**（卡T 已有 try/catch 路径，接线必须走它），`Log.Warn` 一次，不记口令
- 工程引用：`card0-skeleton/src/QuickNote.Cs/QuickNote.Cs.csproj` 加
  `<ProjectReference Include="..\..\..\card5-localcal\src\LocalCal\LocalCal.csproj" />`
  （现在没有并行构建了，ProjectReference 安全；不要用 DLL HintPath，发布时要能一起产出）

### 3) 自检：`--batch-z` 从 179 → **182**（追加 3 条）

| 断言 | 验什么 |
|---|---|
| `UI cal-location-default ok=true value=local` | 缺键 ⇒ local |
| `UI cal-location-invalid ok=true value=local` | 写 `bogus` ⇒ 回落 + warn |
| `UI cal-local-write ok=true files=1` | `backend=local` + 临时目录 store ⇒ 面板「记一条」后 **`.ics` 真落盘 + 对应 md 也在**（用临时配置跑，不许碰真实配置） |

累加语义不变：`--batch-z` 一条不许掉（卡T/T2 已踩过 23 处前置条件 + 早退链 + 分母的坑，新增时照抄那个写法）。

### 4) 四档降级真机矩阵（**必须真机，逐档给证据**）

| 档 | 配置 | 期望 | 证据 |
|---|---|---|---|
| A | `backend=local` + `location=local` + `calendar_dir=calendar` | 面板「记一条」⇒ md 落 `journal\`、`.ics` 落 `calendar\local\`；面板能看到该条目；重启后仍在 | 截图 + 两个文件的 `Get-Content` 头 8 行 |
| B | `backend=local` + `location=webdav` | `.ics` 真上 NAS：`curl -X PROPFIND` 能在 `Webdavmini/Notes/<calendar_dir>/` 看到 | PROPFIND 原文进 `verify_webdav.txt`；测完删远端文件 |
| C | `backend=caldav`（用 `webdav` 那套 url/user/pass + 现有 CalDAV 端点 `http://192.168.0.13:5000/caldav.php/423cdy/`） | 事件真写进 CalDAV 日历；用 `card1-caldav` 的客户端读回能看到 | 读回输出进 `verify_caldav.txt`；**这是取舍项**：凭据/端点不通就如实写 `defer` 并说明卡在哪，不许假装通过 |
| D | `backend=none` | 行为与卡P/P3 一致：面板照旧只列 md；`bootstrap` JSON 无 `binding` 字段 | 与 `_cb_out\cardT2\verify_batchz.txt` 里的 `pim-none-identical` 一起作为证据 |
| E（附加） | `backend=local` + `location=webdav` 但 webdav 三键清空 | `configured:false` + hint，面板不空、不抛、**不建任何文件** | 截图 + 空目录核对 |

真机走 `--software-render`；桌面入口 `C:\Users\HTPC\Desktop\QuickNote (C# 重写).lnk` 已带该参数。

### 5) 重打包（**不发布**）

- `_release/package.ps1`、`stage-repo.ps1`、`verify-artifacts.ps1`：把 `LocalCal.dll`（+ `Ical.Net/NodaTime/Portable.System.DateTimeOnly` 若尚未入包）加进收集清单与校验项
- 产物：`_release/out/QuickNote-v3.0.0-win64.zip` + `QuickNote-Setup-v3.0.0.exe` **重打**；**版本号保持 3.0.0**（v3.0.0 从未发布过，日历层属于首版内容；不许改 `--version` 断言）
- `_release/RELEASE-NOTES-v3.0.0.md` 更新：断言 160 → **182**；「日历↔Markdown 极简 PIM」整节补日历层（可插拔 local/caldav、`calendar_location`、`calendar_dir`）；已知限制第 1 条按 C 档实测结果改写（通了就从「CalDAV 尚未接线」改成已接；没通就写清卡在哪）
- `_release/out/MANIFEST.txt` 必须重新生成（上一版停在 01:54，记的还是 513KB 的旧 exe）

## 三、已定的决策（不要替他改）

| 决策 | 内容 |
|---|---|
| md = 内容真源 | 日历层只提供时间/标题/归属；正文永远在 md |
| 格式恒 ICS | 本地与 WebDAV 同一格式；**禁止 SQLite 作真相源** |
| 不许新建索引 | `pim_cache` 之类的索引文件一个都不许出现 |
| 不是双向同步 | 只做元信息窄回写（已在卡T/T2 落地，本卡不动） |
| 降级不缺功能 | 各档都要能新建/编辑/删除；cal 不可用退 md，面板不空、不抛 |
| 版本号 | 保持 `3.0.0`，不改 `--version` 与 `Setup` 文件名 |
| 不发布 | 不 push、不打 tag、不 `gh release`；发布由用户点头后单独一步 |

## 四、上一轮/常见失败长什么样

- **改真实配置不留退路**：真机必须先把 `bin\Release\data\quicknote_config.json` 备份成 `*.bak-20261128-cardN`，**结束时无条件还原**，并核对还原后的键值清单（卡P3 就是没收尾，遗留了一个 `journal-p3-local-verify` 目录）。
- **口令进日志**：`Log` 里只允许 user + url，任何口令/密码一律不许出现（含异常消息）。
- **批次掉数**：只改 total 不够，前置条件/早退链/分母/`Fail()` 都要加（卡L/T 都踩过）。
- **包内缺 DLL**：重打完必须跑 `verify-artifacts.ps1` 并贴 TOTAL 行；只 zip 不算完。
- **把「webdav 未配置」偷偷回落本地**：这是明确禁止的（会撒错地方）。
- **只跑一个后端就宣布通过**：四档必须逐档出证据。

## 五、验收标准与工具

- 构建：`dotnet build card0-skeleton/src/QuickNote.Cs/QuickNote.Cs.csproj -c Release` ⇒ 0 错误
- 自检：`QuickNote.Cs.exe --selftest --ui --batch-z` ⇒ **`SELFTEST PASS 182/182`**；十一批逐条不降：`6/6 · 15/15 · 105 · 110 · 117 · 124 · 133 · 144 · 147 · 166`（**注意批次只在 `--ui` 下展开**）
- Q 卡回归：`dotnet test card5-localcal/LocalCal.sln -c Release` ⇒ **31/31**
- 打包：`_release/package.ps1` + `make-sfx.ps1` + `verify-artifacts.ps1` ⇒ **TOTAL PASS**，`MANIFEST.txt` 里含 `LocalCal.dll`
- 交付物（落 `card0-skeleton\_cb_out\cardN\`）：`VERIFY.txt`（出现即算交付）、`NOTES.txt`、`DIFF.txt`、`verify_batchz.txt`、`verify_matrix_A.png` / `verify_matrix_E.png`、`verify_webdav.txt`、`verify_caldav.txt`、`verify_artifacts.txt`

## 六、你的判断权与边界

- 可改：`card0-skeleton/src/QuickNote.Cs/**`（集成点 + 设置页 + 自检）、`_release/*.ps1`、`_release/RELEASE-NOTES-v3.0.0.md`
- 不可改：`card1-caldav/**`、`card2-webdav/**`、`card5-localcal/**`（只引用，不改）、py 版、`~/.dsh/docs/**`、版本号
- 被改文件先备份 `*.bak-20261128-cardN`；跑自检前 `taskkill /IM QuickNote.Cs.exe /F` 等 2 秒
- 拿不准 ⇒ `defer` + 理由进 NOTES，宁可少做一处
