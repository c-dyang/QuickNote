# cardF3 · 搜索 scope + 去本地根配置（日记/日历/追加解耦）

> 前置：cardF1（结构清理）、cardF2（动态根+文件树）已完成。
> 权威设计：`~/.dsh/docs/2027-01-01-quicknote-notepad-upgrade-design.md`（§三、§四、§六、§八 4/5）。

## 一、为什么做这件事

动态根落地后，**本地根（local_root）这个配置项就不再是必需品**：本地文件就是路径、打开即得根。
但还有三类东西仍挂在旧根模型上：

1. **搜索**：`LocalNameSearch.EverythingNameSearch(root)` 把本地绝对根拼进 Everything 查询；WebDAV 走 `IFileStore` 递归。
   新契约：默认 scope = 当前动态根；可切「全部（Everything 全盘）」或手选目录（保留后端身份）；**无根时不静默退化为全盘**。
2. **本地 root 配置/文案**：设置里「本地根目录」、`LocalPage`、校验、`PanelApiBridge` 那些「local_root 未配置（设置 → 本地）」提示；
   以及设置窗口里 `日记 / 日历` 本地后端用的是相对 local_root 的子目录。
3. **日记/日历/追加目标**：按设计，它们的本地后端语义 = **保存路径（绝对目录配置点，不依赖 local_root）**；追加目标 = 文件路径。

## 二、要做成什么样（行为契约）

1. **搜索 scope（后端感知）**：
   - 默认 = 当前动态根（来自 F2 的上下文：本地目录 → Everything path 限定 + 按根过滤；Everything 不可用 → 目录枚举回退；WebDAV → `IFileStore` 递归）
   - 可切「全部」= Everything 全盘（本地）；手选目录 = 一次性 scope 且**保留它的后端身份**（不能把 WebDAV 路径交给 Everything）
   - **没有动态根时不得静默全盘**：要搜索须显式选「全部」/手选目录（或提示「请选择范围」）
   - 结果带完整路径；不持久化 scope/库
2. **去本地根配置**：
   - 设置界面移除/停用「本地根目录」这一必须项（保留读取旧 config 键做兼容，不报错）；不再因为 local_root 空阻塞任何本地保存（本地保存=另存为对话框）
   - `PanelApiBridge` / 日历 / 搜索等处的提示文案：「未配置（设置 → 本地）」→「未启用」（保留 hint 语义，但不引导去设置根）
   - 校验：删除「本地根为空=未配置」类判据
3. **日记 / 日历本地后端 = 独立绝对目录**：
   - 原 `journal_dir` / `calendar_dir` 之类相对 `local_root` 的子目录 → 改成**绝对路径保存点**（不设=不启用该功能）
   - 目录不存在时：不自动建（或按现有「不建目录不写文件」口径，CB 自行核对现状后保持）
4. **追加目标**：本地 = 绝对文件路径（不再经 local_root 拼接）；WebDAV 仍按远程根。
5. 不改 F2 已定的动态根/文件树行为；不改托管层（草稿/临时标签/autosave）；不增新数据库。

## 三、已定决策（不要改）

| 决策 | 内容 |
|---|---|
| 搜索默认 | 默认 = 当前动态根；**无根不静默全盘** |
| 手选 scope | 一次性，不持久化；保留后端身份（本地/WebDAV） |
| local_root | 产品概念删除；旧键仅兼容读取，不再作为必须项 |
| 日记/日历/追加 | 退化为保存路径（绝对目录/文件路径），不依赖根 |
| WebDAV | 唯一必须的“根”（远程连接 url/user/password/root）不动 |
| 不做的 | 全文索引（除既有）、Pin/固定文件夹、缩略图管线、非文本渲染 |

## 四、常见失败样子

1. 无根时搜索静默走 Everything 全盘 → 违背「默认范围可预测」。
2. 手选 WebDAV 目录却把路径拼进 Everything 查询 → 查不到或查错。
3. 删 `LocalRootBox` 同时把保存 local 文件的逻辑删了 → 本地文件保存不了。
4. 日记/日历相对路径拼接没改完 → 换目录后日记写到错位置/不启用时还建目录。
5. 改旧自检断言期望；或新断言分母没同步（三处：total / 期望 / Fail 兜底）。
6. 顺手动 `local_root` 以外的东西（动态根、autosave、草稿逻辑）。

## 五、验收标准与工具

```powershell
Get-Process -Name QuickNote* -ErrorAction SilentlyContinue | Stop-Process -Force
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build QuickNote.Cs.sln -c Release
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath $exe -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st_f3.txt" -RedirectStandardError "$env:TEMP\st_f3_err.txt" -Wait
Get-Content "$env:TEMP\st_f3.txt" -Tail 16
```

- **通过条件（缺一不可）**
  1. `dotnet build` → `0 个错误`
  2. 自检末行 PASS ≥ F2 基线（在 VERIFY 写明 F2 基线；本卡新增 N 条，末行 = 基线+N），旧断言一个不红
  3. 新增断言 `ok=true`：
     - `search-scope-dynamic-root`（默认 scope 是当前动态根；结果全在该根下）
     - `search-scope-all`（显式「全部」= 全盘 Everything 路径；结果不受根约束）
     - `search-scope-handpick-backend`（手选 WebDAV 目录走 IFileStore 递归，不被送进 Everything）
     - `search-no-root-no-silent-all`（无根时默认不搜全盘，需要显式范围）
     - `settings-no-local-root-required`（local_root 为空不阻塞本地保存/启动；设置不再要求它）
     - `journal-calendar-absolute-dir`（日记/日历用绝对保存路径；不设=不启用）
     - `append-target-absolute-path`（本地追加目标=路径，不经 local_root）
  4. 既有 `--selftest` / `--batch-*` 全部保持通过
- 交付物：`VERIFY-search-config.txt` = build 尾 3 行 + 自检末 16 行 + 新断言原样行 + 改动文件清单（+/- 行数）+ defer 项。

## 六、你的判断权与边界

- 拿不准标 `defer`；时间盒 60 分钟；2 轮无果写 defer。
- 硬边界：不部署、不打包、不推 git、不动 `D:\Tools\QuickNote`/`data\`；不增 NuGet 依赖。
- **本次可动**（`quicknote-cs/src/QuickNote.Cs/` 下）：
  - `Services/LocalNameSearch.cs`、`Services/EverythingSdk.cs`（scope 传参）
  - 搜索入口（`Views/SearchBar.xaml.cs` / `EditorWindow.xaml.cs` 里调用搜索的位置）
  - `Views/SettingsWindow.xaml.cs`、`Views/SettingsPages/LocalPage.xaml(.cs)`（去掉本地根必须项）
  - `Services/PanelApiBridge.cs`、`Services/DailyNoteService.cs`、`Services/PanelCalendarSource.cs`、`Services/MdJournalSource.cs`、`Services/AppendService.cs`、`EditorWindow.xaml.cs` 中 local_root 相关读取/拼接
  - `SelfTestRunner.cs`（新增断言 + 分母同步；不动旧断言）
  - 其他确需改的小点需在 VERIFY 列出
