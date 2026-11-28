# HANDOFF — 卡T2（收口小改）：把 binding 从 ConditionalWeakTable 改成显式字段

> 工作目录（CB 的 cwd）= `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs`
> 本卡只改 4 个文件（见 §6），产物写 `card0-skeleton\_cb_out\cardT2\**`。
> 前置：卡T 已交付并**经主 agent 独立复验**（Rebuild 0 错；6/6 15/15 105 110 117 124 133 144 147 166 179 逐条复跑 0 fail）。不要重做卡T，只做这一处收口。

## 一、为什么做这件事

卡T 把日历条目的绑定状态（`bound` / `missing` / `orphan`）挂在
`PimBinding.cs` 里的 `ConditionalWeakTable<PanelEventItem, string>` 上，再由
`PanelApiBridge` 反查。它这么做的原因是：`PanelEventItem` 定义在
`Services/PanelEventSource.cs`，而那张卡的「可改文件清单」漏了这个文件。

主 agent 复核判定：**这个绕道不能留**。理由三条：
1. 隐式契约 —— 字段在哪、谁负责写，代码里看不见；后续任何一次重构会静默失配（不报错、只是 binding 消失）。
2. 序列化层靠"鸭子类型"从外部表取值，跨线程/跨对象生命周期语义要靠 CWT 的回收行为兜。
3. 解禁一个 4 KB 的文件比维护一张全局旁表便宜得多。

## 二、要做成什么样

1. `Services/PanelEventSource.cs`
   - 给 `PanelEventItem` 增加显式属性：`public string Binding { get; set; }`（默认 `null`）
   - 只加这一个成员，**不改任何既有字段/语义**；文件头注释加一行说明它由日历层填充
2. `Services/PimBinding.cs`
   - **删除** `PanelBindingTags`（`ConditionalWeakTable`）及 `Tag/GetTag` 之类旁路 API
   - `Classify` 等纯函数保留不动
3. `Services/PanelCalendarSource.cs`
   - 合成条目时直接 `item.Binding = "bound"` / `"missing"` / `"orphan"`
4. `Services/PanelApiBridge.cs`
   - 出 JSON 时改读 `item.Binding`；**保持现状**：只有日历层参与时才追加 `"binding"` 字段，
     `calendar_backend=none` 时 JSON 与卡P/P3 **逐字节一致**
5. `SelfTestRunner.cs`
   - 仅在必须时改（例如断言里用了 `PanelBindingTags`）。断言契约文本不变；分母仍 179

## 三、已定的决策（不要替他改）

| 决策 | 内容 |
|---|---|
| 显式优先 | binding 必须是 DTO/条目上的显式字段，禁止旁表/反射/附加字典 |
| none 零变化 | `calendar_backend=none` 时 bootstrap JSON 与旧版逐字节一致（含字段顺序） |
| 不扩范围 | 不新增功能、不动面板 `panel.html`、不改 CalDAV 构造逻辑、不碰 card5-localcal |
| 语法 | 与该工程一致：不用 `using var` / `string?` / `is not` / target-typed new |

## 四、上一轮/常见失败长什么样

- **顺手重构**：把 `PanelEventItem` 其它成员也改名/加字段 ⇒ 直接打回。本卡只加 `Binding` 一个成员。
- **改了 JSON 字段顺序**：`none` 模式多变一个逗号也算回归，`pim-none-identical` 会红。
- **批次掉数**：改 `SelfTestRunner` 分母时漏改早退链 ⇒ 累加语义下会掉到 6/6（卡T 改过 23 处前置条件，别拆掉）。
- **备份缺失**：被改文件必须先 `*.bak-20261128-cardT2`。

## 五、验收标准与工具（你自己验，验到 PASS 再交）

- 构建：`dotnet build card0-skeleton/src/QuickNote.Cs/QuickNote.Cs.csproj -c Release`（0 错误）
- 自检（**注意：批次只在 `--ui` 下展开**，历史命令都是带 `--ui` 的）：
  - `QuickNote.Cs.exe --selftest --ui --batch-z` ⇒ `SELFTEST PASS 179/179`
  - 逐条复跑：`--selftest` / `--selftest --ui` / `--selftest --ui --batch-r|s|t|u|v|w|x|y`
- 通过条件：**179/179 且十一批条数不降：6/6 · 15/15 · 105/105 · 110/110 · 117/117 · 124/124 · 133/133 · 144/144 · 147/147 · 166/166；0 个 `ok=false` 行**
- 另加两条自查（在 VERIFY.txt 出 ok 行）：
  - `grep ConditionalWeakTable src/QuickNote.Cs/Services/*.cs` ⇒ **0 命中**
  - `grep pim_cache src/QuickNote.Cs -r` ⇒ **0 命中**
- 交付物（落 `card0-skeleton\_cb_out\cardT2\`）：`VERIFY.txt`（出现即算交付）、`NOTES.txt`、`DIFF.txt`、`verify_batchz.txt`

## 六、你的判断权与边界

- **只碰这 4 个文件**（+备份）：`Services/PanelEventSource.cs`、`Services/PimBinding.cs`、`Services/PanelCalendarSource.cs`、`Services/PanelApiBridge.cs`；`SelfTestRunner.cs` 仅在编译/断言必须时改，且要在 NOTES 说明原因。
- 一律不改：`card5-localcal/**`（并行卡在写）、`card1-caldav/**`、`card2-webdav/**`、真实 `bin\Release\data\quicknote_config.json`、py 版、`~/.dsh/docs/**`。
- 跑自检前 `taskkill /IM QuickNote.Cs.exe /F` 并等 2 秒。
- 不打包、不发版、不改版本号、不写注册表。
- 拿不准：标 `defer` + 理由进 NOTES，宁可少改一处。
