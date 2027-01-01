# cardF2 · 动态根：当前文档所在文件夹 = 文件树根（+草稿关闭静默）

> 前置：cardF1 已完成（目录已重组：源码在 `quicknote-cs/src/QuickNote.Cs/`，sln 在 `quicknote-cs/` 根）。
> 权威设计：`~/.dsh/docs/2027-01-01-quicknote-notepad-upgrade-design.md`（§三、§六、§八）。

## 一、为什么做这件事

QuickNote 重新定位为 **notepad 升级版**（出手是文本框，不是 IDE）。
此前「文件树根」= 设置里手工绑定的本地根 `local_root`（并常驻侧栏）；用户要求：

- **不强制绑定本地根**（删本地库概念）；
- 根改为**动态根**：**当前文档所在文件夹 = 根**（打开 `资料清单.md`，侧边栏就是它所在目录的同级文件 + 子目录）；
- 非 md/txt（docx/xlsx/图片/压缩包）可见，但**交给系统默认程序打开**（各自窗口 Alt+Tab），不进 QuickNote 标签；
- 文件树可隐藏；**白板（草稿）/临时标签没有用户路径 → 不得把 `data\` 暴露为根**；
- 草稿不可关闭的**弹窗要删掉**（改静默拒绝 + 状态栏一句）。

## 二、要做成什么样（行为契约）

1. **动态根**：`当前文档`（当前激活标签）决定侧边栏根：
   - 当前文档是本地文件 → 根 = 该文件的目录（`store=LocalFileStore` + 目录路径）；
   - 当前文档是 WebDAV 文件 → 根 = 该文件在 WebDAV 上的目录（`store=WebDavFileStore` + 目录路径；本地与 WebDAV 路径不混用）；
   - 当前文档是草稿（`IsDraft`）或临时标签（`IsScratch`，`Store==null`）→ **无根**：文件树隐藏/空，不显示 `data\`；
   - 切换标签 → 根跟随切换（不必手工打开文件夹）；异步加载带 generation（或等价），旧居目录的异步结果不得覆盖新根。
2. **文件树**：显示当前根目录的**真实文件**（含子目录；可展开）；`md/txt` 双击 → QuickNote 编辑器；**其他扩展名 → 系统默认程序**（ShellExecute / ProcessStartInfo UseShellExecute=true），不进标签页；外部程序改动后刷新（本地已有 `FileSystemWatcher` 可复用/回焦刷新）。
3. **可隐藏**：文件树有开关（菜单/快捷键或现有 toggle），可收起；**无根时自动隐藏**；打开文档回来时根据设置恢复。
4. **新建/新建目录**：有根时落到根目录（原 `CreateInLocalRoot` 改走动态根上下文）；无根时禁用/Toast「没有根」；`Ctrl+N` 维持新建**临时标签**（未命名N，`IsScratch`）。
5. **另存为默认目录**：当前有根 → 根目录；否则上次另存目录；否则桌面。
6. **草稿关闭**：`TabManager.CloseAsync` 的 `IsDraft` 分支删掉 `Warn(...)` 弹窗，保留 `Report("草稿不可关闭（常驻标签）")`（状态栏）+ `return false`。
7. 删除本地根遗留入口：`LocalRootBox`/根设置（如已在 F3 做则不重复；本卡只保证“无根/无 local_root 也能跑”）。

## 三、已定决策（不要改）

| 决策 | 内容 |
|---|---|
| 根的名称 | 不叫库/工作区/保存库——“动态根”=当前文档所在目录（后端 + 目录） |
| 不暴露 data | 白板/临时标签无用户路径 → 不得把 `data` 当根 |
| 不渲染非文本 | 不做预览/缩略图/解析；只 ShellExecute 系统打开，不进标签 |
| 不解析清单 | `资料清单.md` 只是用户手写的入口文档，不解析其内容决定显示什么 |
| 拼接 | 本地与 WebDAV 的后端身份（`IFileStore` Root）不能混；`KeyOf(store,path)`/`FindByPath` 已有此语义，沿用它 |
| 极端内存 | 保留现有回收策略，不为本卡改内存行为 |

## 四、常见失败样子

1. 把 `data\`（草稿/临时标签的存储目录）当成动态根显示给用户 → 违背契约。
2. 切到 WebDAV 文档但树仍是本地目录（后端没跟着换），或搜索/新建仍用旧上下文。
3. 异步加载旧结果覆盖新根（无 generation）。
4. 非文本被塞进 QuickNote 标签或尝试渲染 → 违背设计。
5. 无根时新建文件崩溃 / Toast 后还写盘；另存默认目录未按「根→上次→桌面」。
6. 删弹窗时连 `return false` 一起删了 → 草稿被真的关掉（大错）。
7. 改动自检断言（旧断言期望被改坏）→ 只许新增断言，不许改旧期望。

## 五、验收标准与工具

```powershell
Get-Process -Name QuickNote* -ErrorAction SilentlyContinue | Stop-Process -Force
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs
dotnet build QuickNote.Cs.sln -c Release
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath $exe -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st_f2.txt" -RedirectStandardError "$env:TEMP\st_f2_err.txt" -Wait
Get-Content "$env:TEMP\st_f2.txt" -Tail 16
```

- **通过条件（缺一不可）**
  1. `dotnet build` → `0 个错误`
  2. 自检末行 PASS ≥ 基线（在 VERIFY 写明基线；本卡新增断言数 N，末行应为 基线+N），且旧断言一个不许红
  3. 新增断言 `ok=true`（命名可按实现微调，但能力要对上）：
     - `dynroot-follows-current-doc`（打开本地文件 A→根= A 目录；再开另一目录文件 B→根=B 目录）
     - `dynroot-no-dataroot-for-scratch`（草稿/临时标签时根为空且文件树不显示 `data`）
     - `dynroot-webdav-backend`（打开 WebDAV 文件→根是 WebDAV 同目录，store 身份不串本地）
     - `tree-nontext-shell-open`（非 md/txt 走系统打开、不进标签）
     - `tree-toggle-hidden`（文件树可隐藏；无根自动隐藏）
     - `saveas-default-dir`（根→上次目录→桌面 的顺序）
     - `draft-close-silent`（关草稿不弹窗、状态栏有提示、草稿仍在）
  4. 无根状态：开程序（草稿）→ 文件树隐藏/空，不出现 `data\` 路径
- 交付物：`VERIFY-dynroot.txt` = build 尾 3 行 + 自检末 16 行 + 新断言原样行 + 改动文件清单（+/- 行数）+ defer 项。

## 六、你的判断权与边界

- 拿不准标 `defer`；时间盒 60 分钟；2 轮无果的最短路径 = 写 defer 交回（不硬改）。
- 硬边界：不部署、不打包、不推 git、不动 `D:\Tools\QuickNote`、不动 `data\`；不增 NuGet 依赖。
- **本次只碰这些文件**（`quicknote-cs/src/QuickNote.Cs/` 下）：
  - `EditorWindow.xaml.cs`（当前文档→根上下文、Tree 跟随、新建/另存目录、无根状态）
  - `Views/FileTreePane.xaml.cs` / `Views/FileTreePane.xaml`（动态根来源、非文本显示、ShellExecute、toggle、隐藏）
  - `Views/FileTreePane` 相关的树节点/打开逻辑（同文件内）
  - `Services/TabManager.cs`（草稿关弹窗删除 `Warn`；如需暴露“当前文档变更/无根”信息可加小回调）
  - `SelfTestRunner.cs`（新增 7 条断言 + total/分母同步；不动旧断言）
  - （若需要新的小而独立的上下文类型文件，可新增 `Services/DynamicRootContext.cs` 一类，须在 VERIFY 列出）
  - **搜索 scope 与设置/配置解耦不在本卡**（→ cardF3）
