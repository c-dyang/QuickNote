# HANDOFF — 卡P：日历 ↔ md 绑定层（md 是内容、日期是索引）· **契约 v2（2026-11-29 11:00 修订 URL 语义）**

> 工作目录（CB 的 cwd）= `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs`
> 源文件同盘可直接改；产物写 `card0-skeleton\_cb_out\cardP2\**`。
> 本卡**不碰渲染层**（PreviewPane / WebView2 / CSS 主题）与设置页，那是另外的卡。
>
> **v2 改了什么**：`dav` 条目的 `url` 不再是"当前配置拼出的链接"，而是**必须写进日历事件的完整绝对 URL**（手机端只读日历事件，残缺 URL 打不开）；`path` 保留给 app 反解后走 WebDAV 打开。详见 §2.5。

## 一、为什么做

现在日历与 md 是「一条日历条目 ↔ 一个 md」的单向绑定（`Services\PimBinding.cs:85-98` 的 `Classify(mdExists, calHasEntry)`），与用户的模型冲突。

用户定下的模型（原话归纳，不再讨论）：

- **md 是内容真源**；日期是索引，**一天可以绑多个已有的 md**；
- 绑定关系必须存在**文件之外**（不能要求 md 内有 `<!-- qn-journal -->` 锚点），否则「任意已有 md 都能绑」不成立；
- 日历的「事件来源」只负责回答“这天有什么条目”，与绑定**并列、互不覆盖**；
- 「一天生成一篇日记 md」是可选**派生产物**（`DailyNoteService`），不是事件源语义。

## 二、定案（不要自行改方向）

### 2.1 绑定表：`data\bindings.json`（schema v1，**字段名与结构照抄，不许改名**）

```json
{
  "version": 1,
  "days": {
    "2026-11-29": [
      { "kind": "local", "path": "notes/方案A.md", "label": "方案A.md" },
      { "kind": "dav",   "path": "journal/2026-11-29.md",
        "url": "https://cdn.sirenyp.cn:5055/Webdavmini/Notes/journal/2026-11-29.md",
        "label": "2026-11-29.md" },
      { "kind": "url",   "url": "https://example.com/x", "label": "x" }
    ]
  },
  "eventLinks": { "<eventUid>": { "date": "2026-11-29", "path": "notes/方案A.md" } }
}
```

三种 kind 的语义（**这是契约，不是建议**）：

| kind | 必填 | 打开方式 | 备注 |
|---|---|---|---|
| `local` | `path`（相对 `local_root`）、`label` | 主窗新标签打开 | 文件被移动 ⇒ 用 Everything 按 `label` 召回后重绑；不得自动改 path |
| `dav` | `path`（相对 journal 根）、`url`（当前配置拼出的绝对链接）、`label` | 主窗新标签打开（走 WebDAV）；**外部/手机用 `url`** | **`path` 与 `url` 必须双写**：`path` 供 app 在 IP/端口变化后重建 URL，`url` 供脱离 app 的场景直接点开 |
| `url` | `url`、`label` | 系统浏览器打开 | 外部绝对链接，只读，不做存在性校验 |

### 2.2 状态改为日期级

`PimBinding` 的 `Bound / Missing / Orphan` 语义是条目级，改成日期级（旧枚举保留为别名，避免大面积改 selftest）：

- `HasDocs`（该天至少一条 docs 且都存在）
- `DocsMissing`（该天有 docs 但至少一条 path 不存在）
- `NoDocs`（该天 0 条 docs，只有事件）

### 2.3 端点（`Services\PanelApiBridge.cs`，沿用现有 `/api/panel/*` 风格）

| 端点 | 入参 | 出参 |
|---|---|---|
| `GET /api/panel/bootstrap?from&to` | 已有 | 响应里**新增** `docs`：`{ "<date>": [ {kind,path?,url?,label} ] }`（旧字段一律保留） |
| `POST /api/panel/bind` | `{date, kind, path?, url?, label?}` | `{ok:true, count}`；重复绑定同一条 ⇒ 幂等不追加 |
| `POST /api/panel/unbind` | `{date, path?, url?}` | `{ok:true, removed}` |
| `POST /api/panel/daily-note` | `{date}` | `{ok:true, path}`；生成 `<journal_dir>/<date>.md`（已存在则直接复用）并自动 `bind` 到该天 |

### 2.4 新增/改动文件（白名单）

- **新增** `Services\DayBindingStore.cs`（读写 + 原子替换 + 损坏恢复）、`Services\DailyNoteService.cs`
- **改** `Services\PanelCalendarSource.cs`（输出 `{events, docs}`）、`Services\PimBinding.cs`（日期级状态）、`Services\PanelApiBridge.cs`（三个端点 + bootstrap 加字段）
- **降级** `Services\MdJournalSource.cs`：保留文件、默认不启用（导出能力留用），**不要删**
- **禁改**：`Views\PreviewPane*`、`Services\MarkdownRenderer.cs`、`Views\SettingsPages\**`、`Views\EditorPane.xaml`、`Services\TabManager.cs`、`Views\EditorWindow.xaml(.cs)`、py 版、`~/.dsh\docs\**`

### 2.5 URL 契约（v2 核心，**误了这一卡就白做**）

用户场景：**手机只能读日历事件**，所以事件里那条链接必须能直接点开手机端能开的东西；PC 端拿到同一个 URL 后自己反解成相对路径、走 WebDAV 客户端打开。

规则：

1. **写进日历事件（VEVENT DESCRIPTION）的链接 = 完整绝对 URL**，形如
   `<calendar_link_base>/<dav_root>/<journal 相对路径>`，例如
   `https://cdn.sirenyp.cn:5055/Webdavmini/Notes/journal/2026-11-29.md`
   —— **禁止**写 `journal/2026-11-29.md` 这种相对路径、禁止写无 scheme 的地址。
2. **base 选择**：新增配置键 `calendar_link_base`（字符串，可在日历设置页填）；为空时按下列顺序推导：
   ① `webdav.public_url`（若存在）② `cdn`/外网入口常量 ③ 最后才回落 `webdav.url`。
   **手机走外网**，所以默认优先外网入口；内网 base 只用于 app 内部。
3. **bindings.json 里 `dav` 条目双写**：`url` = 第 1 条那个完整 URL（与写进日历的完全一致，不另拼）；`path` = 相对 journal 根的同一条路径。
4. **反解**：`DayBindingStore`/打开逻辑拿到 `url` 时，用 `calendar_link_base`（或 webdav 配置）做前缀剥离得到 `path` 再走 WebDAV store；剥不掉 ⇒ 该条按 `kind:"url"` 处理（走系统浏览器），**不许猜路径**。
5. 配置里的 base 变了 ⇒ **读时重建 URL**，不批量改写已有 `bindings.json`、不改已写进日历的历史事件（避免把旧事件改坏）。

## 三、决策表

| 项 | 决定 |
|---|---|
| 绑定存储 | `data\bindings.json`，v1，原子写（`.tmp` → `File.Replace`） |
| 损坏处理 | 先 `bindings.json.bak-<yyyyMMddHHmmss>`，再以空表重建，`Log.Warn` 一次 |
| 去重键 | `local`/`dav` 用 `kind+path`；`url` 用 `url` |
| URL 重建 | `dav` 条目的 `url` 由配置（webdav url/root + path）拼；配置变了就读时重建，**不批量改写文件** |
| 日记模板 | 复用现有 `config.template` 的渲染器，不新写一套 |
| 编码 | 全部 UTF-8 无 BOM；JSON 用 `WriteIndented = true` |

## 四、上次怎么挂的（别重犯）

- **不许把 webdav/caldav 未配置偷偷回落**到本地或 md（历史明令禁止，会撒错地方）。未配置 ⇒ `configured:false` + hint，且**不改 bindings.json**。
- **不许给控件设显式宽高**（这块不涉及 UI，但别顺手改 EditorWindow 布局）。
- **不许边写边回读自己的产物再补全**：每个文件一次写成。
- **口令不进日志**（`Log` 里只允许 user + url + path）。
- 上次改 real 配置没收尾：本卡不动 `bin\Release\data\quicknote_config.json`，要造数据只在 `_cb_out\cardP\` 下。

## 五、验收（机械判据，必须自己跑通并贴输出）

```
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build card0-skeleton\src\QuickNote.Cs\QuickNote.Cs.csproj -c Release
```

1. `: error ` 计数 = **0**
2. `QuickNote.Cs.exe --selftest --ui --batch-z` 最后一行 `SELFTEST PASS n/n`，**n ≥ 182**，且既有批次逐条不降（`6/6 · 15/15 · 105 · 110 · 117 · 124 · 133 · 144 · 147 · 166`）
3. 新增断言 ≥ 6 条，名称含 `bind-`（建议：`bind-write-read`、`bind-dedupe`、`bind-unbind`、`bind-daily-note`、`bind-corrupt-recover`、`bind-bootstrap-docs`）
4. 守恒：造 3 天 × 每条 2–3 项 → 保存 → 重载 → 逐条等值（含 `url`）
5. 损坏恢复：写入非法 JSON → 启动后 `bindings.json.bak-*` 存在且主文件可解析
6. 不回落：`journal_source=caldav` 且 caldav 未配置 ⇒ 返回 `configured:false` + hint，`bindings.json` 的 mtime 不变
7. **URL 完整性（v2 必查）**：断言造一条 `dav` 绑定后，`bindings.json` 里 `url` 以 `https://` 开头且包含 `/journal/` 全路径；写进模拟 VEVENT 的 DESCRIPTION 文本与 `url` **逐字相等**；把 base 改成另一个值后重载，`url` 被重建而文件里历史值未被批量改写

交付物（落 `card0-skeleton\_cb_out\cardP\`）：`VERIFY.txt`（出现即算交付）、`NOTES.txt`、`DIFF.txt`、`bindings-sample.json`、selftest 原始输出。

## 六、判断权与边界

- 允许：实现上面的白名单文件 + 新增两个 Service + 加 6 条 selftest 断言。
- 不允许：改既有 selftest 判据数值、动第 2.4 节的禁改清单、改版本号、打包发布。
- 拿不准 ⇒ `defer` 并把理由写进 `NOTES.txt`，宁可少做一处，别自己发明 schema。
- 时间盒 40 分钟：到点先交现状（`VERIFY.txt` 里写清做到哪一步）。
