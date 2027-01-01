# cardAD · 修两处设计错：加速层入口地址 + 日记模板语义

## 一、为什么做这件事

2026-11-29 部署到 PC 试用后暴露两个问题，都是**设计错**，不是环境问题：

### 问题 1：加速层用 WebDAV 地址当 DSM API 入口 ⇒ 必然 401

实测日志（PC `%LOCALAPPDATA%\QuickNote\logs\quicknote-cs.log`）：

```
22:17:17 [INFO ] RemoteSearchOptions：已写回 remote_search（启用 1 个加速层）
22:17:18 [WARN ] SynologyFileStationSearch：API 发现失败，回落 entry.cgi/auth.cgi 默认值：(401) 未经授权
22:17:19 [WARN ] SynologyFileStationSearch：「a」失败：远程服务器返回错误: (401) 未经授权
```

根因（`Services/Accelerators/SynologyFileStationSearch.cs`）：

- `:146 public static SynologyFileStationSearch Create(string webdavUrl, string user, string password)` —— 拿 **WebDAV 的 URL** 当 DSM WebAPI 的 base；
- `:334` 用 `_baseUrl + "/webapi/query.cgi?api=SYNO.API.Info..."` 做 API 发现。

而用户的 WebDAV 是 `http://example.com:63505`（frp → NAS 的 **5005** 端口），DSM WebAPI 在 **5000/5001**。请求打到 WebDAV 监听器上，它要求 HTTP Basic 认证，于是回 401。**WebDAV 能列目录（20 个目录拉出来了）与 DSM API 能不能用，是两套完全独立的入口。**

### 问题 2：日记模板复用了"追加模板" ⇒ 语义混淆

`Services/DailyNoteService.cs:14` 注释自陈「正文复用既有 `config.template` 渲染器」；`:110` 传 `cfg.Template`；`:153` 缺省落到 `AppendService.DefaultTemplate`。

`template` 是**追加模板**（时间戳 + 来源 + 摘录正文块，用于把一段内容塞进目标笔记）；日记是**一天一页的骨架**（日期标题 + 章节）。两者不该共用一个配置键。

## 二、要做成什么样

### 2.1 加速层：显式入口 + 可行动报错

1. `Services/RemoteSearchOptions.cs` 增加配置键 **`nas_api_base`**（与 `accelerators` / `per_layer_timeout_ms` / `index_ttl_minutes` 同级，写在 `remote_search` 节点里）。注释里写清：**这是 DSM 管理入口（如 `http://192.168.99.13:5000`），不是 WebDAV 地址**。
2. `SynologyFileStationSearch` 不再从 WebDAV URL 推导 base：
   - 改成 `Create(string apiBase, string sharedRoot, string user, string password)`；
   - `apiBase` 为空 / 非法 ⇒ 该层**不创建**（`AcceleratorRegistry` 返回空 + 一条 WARN，说明"未配置 nas_api_base"）；
   - API 发现失败时，错误文本必须可行动：若返回 401/403 ⇒「DSM 管理入口返回 401：`nas_api_base` 可能填成了 WebDAV 地址或端口（WebDAV 常用 5005/5006，DSM 用 5000/5001）」；404 ⇒「该地址上没有 /webapi（不是 DSM 入口）」。
3. 设置页 `Views/SettingsPages/RemoteSearchPage.xaml(.cs)`：在加速层列表上方加一个文本框 **"DSM 管理地址"**（绑定 `nas_api_base`）+ 一行说明「填 DSM 的 Web 入口，例如 `http://192.168.99.13:5000`；**不要填 WebDAV 地址**」。保存时与 accelerators 一起写回（沿用现有 `PersistSelection` 的写回路径）。
4. 不允许"回落默认值继续跑"：发现失败就直接让该层返回失败结果（`Error` 非空），不要拿错地址反复重试。

### 2.2 日记模板独立

1. `EditorWindow.xaml.cs` 的 `QuickNoteConfig` 增加 **`DiaryTemplate`**（配置键 `diary_template`），并加入 `ExtraFieldKeys`（与 `template` 同级），读写按现有 `Line(sb, 1, "template", ...)` 的模式照抄。
2. `Services/AppendService.cs` 新增常量 `DefaultDiaryTemplate`，形状建议（可微调，但必须与追加模板明显不同）：

```
# {date} {weekday}

## 今天

## 待办

```

   `{date}` / `{weekday}` 的占位符替换沿用 `DailyNoteService.BuildContent` 现有逻辑。
3. `DailyNoteService`：
   - `EnsureForConfigAsync(cfg, day)` 改为传 **`cfg.DiaryTemplate`**；
   - `BuildContent` 的缺省值从 `AppendService.DefaultTemplate` 换成 `AppendService.DefaultDiaryTemplate`；
   - 注释改成"日记用自己的模板，不复用追加模板"。
4. `Services/PanelApiBridge.cs:764` 那处调用 `DailyNoteService.EnsureAsync(store, journalDir, dayText, Cfg.Template, day)` 也要跟着换成日记模板（否则面板路径仍然用错模板）。

## 三、用户已定的决策（不要改）

| 决策 | 内容 |
|---|---|
| 加速层默认 | 全关；`nas_api_base` 为空 = 该层不可用（**不要**做自动推导/自动探测启用） |
| 不伪造可用性 | 探测失败就报错，不回落默认值继续跑 |
| 原子写/并发 | 不做 |
| 视觉验收 | 用户本人做；本卡禁止截图判断 UI |

## 四、常见失败长什么样

1. **仍然从 `webdav.url` 推导 API base** —— 那就等于没修。改完 grep 一次 `WebDavUrl` 在新代码里不应再出现在 `SynologyFileStationSearch.Create` 的入参链路里。
2. **`nas_api_base` 只加文本框没接读写** —— 重启后丢值。必须走 `RemoteSearchOptions` 的解析 + `PersistSelection` 的写回。
3. **日记模板改了 `BuildContent` 却漏了 `PanelApiBridge:764`** —— 面板路径仍用追加模板，行为不一致。
4. **改坏旧配置兼容**：老配置没有 `diary_template` ⇒ 用缺省日记骨架；没有 `nas_api_base` ⇒ 加速层不可用但**其它功能照常**。
5. **三处字面量只改一处** → 自检必红。当前基线 **248**（`total = 248` / `batchZOk != 63` / `Fail()` 兜底同值）；本卡 +2 → **250**。

## 五、验收标准与工具

```powershell
Get-Process -Name QuickNote* -ErrorAction SilentlyContinue | Stop-Process -Force
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\card0-skeleton
dotnet build QuickNote.Cs.sln -c Release -t:Rebuild      # 期望 0 个错误
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath $exe -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st_ad.txt" -RedirectStandardError "$env:TEMP\st_ad_err.txt" -Wait
Get-Content "$env:TEMP\st_ad.txt" -Tail 15
```

- **通过条件（缺一不可）**
  1. `dotnet build -t:Rebuild` → `0 个错误`
  2. 末行 `SELFTEST PASS 250/250`（248 + 2；若实测基线不是 248，以「实测基线 + 2」为准并在 VERIFY 写明）
  3. 新增 2 条断言 `ok=true`：
     - `nas-api-base-required`：`remote_search` 无 `nas_api_base` ⇒ `AcceleratorRegistry` 不产出 Synology 层（count=0），且日志有"未配置"字样；填了合法 base 但探测返回 401 ⇒ 该层 `Error` 文本包含"WebDAV"字样（可行动提示），且**没有**回落到 entry.cgi 继续发搜索请求（断言失败路径下 `list` 调用次数 = 0）
     - `diary-template-independent`：`diary_template` 未配置 ⇒ 生成的当日 md 首行是日记骨架（含 `# ` 与日期），且**不含**追加模板的特征（不含摘录来源行 `- 来源：`/`> ` 引用块）；同时 `template`（追加模板）改动不影响日记内容
- 交付物：`VERIFY-fix.txt` = build 尾 3 行 + 自检末 12 行 + 2 条断言原样行 + 改动文件清单（+/- 行数）+ `defer` 项。

## 六、你的判断权与边界

- 拿不准标 `defer`；时间盒 **50 分钟**。
- 硬边界：不部署、不打包、不推 git、不动 `D:\Tools\QuickNote`；不引入新依赖。
- **本次只碰这些文件**：
  - `src\QuickNote.Cs\Services\RemoteSearchOptions.cs`
  - `src\QuickNote.Cs\Services\Accelerators\SynologyFileStationSearch.cs`
  - `src\QuickNote.Cs\Services\Accelerators\AcceleratorRegistry.cs`
  - `src\QuickNote.Cs\Views\SettingsPages\RemoteSearchPage.xaml` / `.xaml.cs`
  - `src\QuickNote.Cs\Services\DailyNoteService.cs`
  - `src\QuickNote.Cs\Services\AppendService.cs`
  - `src\QuickNote.Cs\Services\PanelApiBridge.cs`（仅第 764 行那处模板入参）
  - `src\QuickNote.Cs\EditorWindow.xaml.cs`（仅 `QuickNoteConfig` 增 `DiaryTemplate` 与读写两处）
  - `src\QuickNote.Cs\SelfTestRunner.cs`（2 条断言 + 三处字面量）
