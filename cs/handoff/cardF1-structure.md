# cardF1 · QuickNote C# 工程目录结构清理（不改变行为）

## 一、为什么做这件事

QuickNote C#（当前交付线，WPF / net48）一路是分卡开发长出来的，目录还留着过程形状：

- 根下按卡命名：`card0-skeleton/`、`card1-caldav/`、`card2-webdav/`、`card5-localcal/`、`core/`、`core.tests/`、`probe/`、`card3-panel/`；`card0-skeleton/QuickNote.Cs.sln` 用 `..\card1-caldav\...` 之类的跨卡相对路径引用项目。
- 开发过程物混在源码树里：`card0-skeleton/_release/`（out/repo/stage/sfx 等构建产物与仓库快照）、`_cb_out/`、`card0-skeleton/_cb_out/`、`_refs-20261128/`、`.bak-20261130-fix/`、根 `prompt-*.txt`、`card0-skeleton/prompt.txt`、`BATCH_*.txt`、`*_OK.txt`。
- 用户定调（2027-01-01）：**C# 版是正式的多项目工程（不是 py 单文件），按常规工程结构清理；发布物/安装包不进源码树。**

本卡只做目录重构 + 路径修正，**不改任何程序行为**。

## 二、要做成什么样（目标树 = 唯一权威）

`quicknote-cs/` 根（已有 `.gitignore` 与主 agent 打的基线 commit `2af6ba6`，**不 push**）：

```
quicknote-cs/
├─ QuickNote.Cs.sln                 ← 根（自 card0-skeleton/QuickNote.Cs.sln 上移；项目路径改全根相对）
├─ src/
│  ├─ QuickNote.Cs/                 ← 原 card0-skeleton/src/QuickNote.Cs
│  ├─ QuickNote.Core/               ← 原 core/
│  ├─ CalDAVNet/                    ← 原 card1-caldav/src/CalDAVNet
│  ├─ CalDavService/                ← 原 card1-caldav/src/CalDavService
│  ├─ FileStore/                    ← 原 card2-webdav/src/FileStore
│  ├─ LocalCal/                     ← 原 card5-localcal/src/LocalCal
│  └─ probe/                        ← 原 probe/
├─ tests/
│  ├─ QuickNote.Core.Tests/         ← 原 core.tests/
│  ├─ CalDavService.Tests/          ← 原 card1-caldav/tests/CalDavService.Tests
│  ├─ FileStore.Tests/              ← 原 card2-webdav/tests/FileStore.Tests
│  └─ LocalCal.Tests/               ← 原 card5-localcal/tests/LocalCal.Tests
├─ tools/
│  ├─ gen-holidays.ps1              ← 原 card0-skeleton/tools/gen-holidays.ps1
│  └─ release/                      ← 原 card0-skeleton/_release 里的脚本与文档（package.ps1 / publish.ps1 /
│                                     stage-repo.ps1 / verify-artifacts.ps1 / make-sfx.ps1 / RELEASE-NOTES*.md）
├─ docs/                            ← 原 docs/（README 引用的 docs/images/* 保持可解析）
├─ handoff/                         ← 所有 handoff 卡 md（原样搬；本轮新卡也在这）
├─ refs/                            ← 原 _refs-20261128（若工程/构建仍引用则保留，改路径引用；否则删）
├─ README.md  LICENSE  .gitignore
```

处理规则：

- `card0-skeleton/_release/{out,repo,stage,sfx}`（构建产物/仓库快照）→ 删除（可再生）。
- `_cb_out/`、`card0-skeleton/_cb_out/`、`.bak-20261130-fix/`、根 `prompt-*.txt`、`card0-skeleton/prompt.txt`、`BATCH_*.txt`、`*_OK.txt` → 删除（开发过程物）。
- `card3-panel/`：先查有没有被工程/自检引用（`panel.html`、`mock.json`、`verify.js`）。有引用 → 搬进 `src/`（保持 csproj 能拷到 bin）；无引用 → 删。
- 所有 `bin/`、`obj/` → 删除（dotnet build 重建）。
- **sln / csproj / Directory.Build.props / 测试项目 / 发脚本里的路径引用全部按新树修正**（含 `tools/release/*.ps1` 的 `$qp/$proj/$stage/...` 等路径）。
- `.gitignore` 保持不跟踪 bin/obj/data/_cb_out 等。

## 三、已定决策（不要改）

| 决策 | 内容 |
|---|---|
| 命名 | 项目目录用纯项目名（`QuickNote.Core` 等），不再用 `cardN-*` 作为源码目录 |
| 单文件？ | 不是单文件工程；**发布产物/安装包不落源码树**（`tools/release/` 只放脚本） |
| 行为 | 零行为变更；只允许路径相关改动 |
| git | 在已有基线 commit 之上改；不 push；不新建 remote |
| 不动 | `data/`（用户数据）、`D:\Tools\QuickNote`（部署目录）、`Claw` 根仓 |

## 四、常见失败样子

1. sln 里项目路径没改 → `dotnet build` 报找不到项目。
2. 只搬目录忘改 csproj 里的 `Include`/`ProjectReference`/相对资源路径 → 编译过但资源/测试路径错（如 `Assets\holidays.json`、`data\preview-themes` 源）。
3. `_refs-20261128` 被删但 `card5-localcal` 的 Directory.Build.props 还在引用 → 从零构建变红。
4. 把 `docs/images` 或 README 引用搞丢。
5. 删了被自带自检读的夹具（如 card3-panel、`probe`）。

## 五、验收标准与工具（你自己验，验到 PASS 再交）

```powershell
Get-Process -Name QuickNote* -ErrorAction SilentlyContinue | Stop-Process -Force
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build QuickNote.Cs.sln -c Release
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath $exe -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st_f1.txt" -RedirectStandardError "$env:TEMP\st_f1_err.txt" -Wait
Get-Content "$env:TEMP\st_f1.txt" -Tail 12
```

- **通过条件（缺一不可）**
  1. `dotnet build QuickNote.Cs.sln -c Release` → `0 个错误`
  2. 自检末行 PASS 与改动前**同一基线**（先跑一次旧树记录基线到 VERIFY；数字原样一致，写在 VERIFY 里）
  3. 新树存在性：§二 目标树每一行路径 `Test-Path` 为 True（关键：`QuickNote.Cs.sln`、`src\QuickNote.Cs\QuickNote.Cs.csproj`、`tests\` 4 个项目、`tools\release\package.ps1`、`handoff\` 非空）
  4. `card0-skeleton` / `card1-caldav` / `card2-webdav` / `card5-localcal` / `core` / `core.tests` 等旧目录不再位于根（已吸收/删除）
- 交付物：`VERIFY-structure.txt`（落本次 CB 工作目录）= 基线自检末行 + 改后 build 尾行 + 改后自检末行 + 目标树 Test-Path 清单（逐行带 True/False）+ 删除/移动清单 + defer 项。

## 六、你的判断权与边界

- 拿不准标 `defer`；时间盒 90 分钟。
- 硬边界：不部署、不打包、不推 git、不动 `D:\Tools\QuickNote`、不动 `data\`；不新增 NuGet 依赖；不改行为。
- **本次可动的文件**：整个 `quicknote-cs/` 树的目录移动/删除（按 §二），以及 sln/csproj/props/测试/`tools/release/*.ps1`/`handoff/` 的路径修正。**不碰 `QuickNote.Cs` 的业务逻辑代码**（除资源相对路径必要修正）。
