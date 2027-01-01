# cardAB · 配置备份 / 还原（纯快照，可选加密）

## 一、为什么做这件事

QuickNote 的配置只有一个 `quicknote_config.json`（`data\` 目录，与 exe 同级），含：WebDAV/CalDAV 地址与**明文口令**、日记目录、热键、主题、预览、追加目标、窗口几何等几十项。一旦换机、误删、或换目录，用户等于从零重配。

用户 2026-11-29 定的口径：**这块记录想同步极其简单，WebDAV 反正有了，再补一个路径用于配置备份和找回**。

关键约束（前几轮已讨论并定案，别再翻）：
- **不做**应用内笔记内容加密（QuickNote 是远端直读直写，远端即唯一真身，加密会让"密钥不可用 = 全部笔记打不开"）。本卡的加密**只针对配置备份这一个快照文件**，风险等级完全不同。
- **不做**原子写/并发加固：群晖与坚果云的 WebDAV 都有多版本，写坏了靠版本回滚，顶多后期再拉版本信息。
- 备份包**默认不含凭据**（`webdav.password` / `caldav.password` 两个字段），要含必须显式勾选并设主口令加密。

## 二、要做成什么样

新增设置页 `Views/SettingsPages/BackupPage.xaml(.cs)`，挂在 `SettingsWindow` 导航（`NavigationCacheMode="Required"`；`PageProvider` 用 `params object[]`，加一个实例即可，别改它的构造签名）。

配置节（写进 `quicknote_config.json`）：

```json
"backup": {
  "remote_path": "",          // 相对 WebDAV 根的路径，空 = 只备份到本地
  "last_export": "",          // ISO 时间戳，仅展示
  "include_secrets": false,
  "keep_local_copies": 5      // 本地保留份数
}
```

**导出**：
- 生成 `quicknote-config-<yyyyMMdd-HHmmss>.qnbak`（UTF-8 JSON，含 `format:"QNB1"`, `version:1`, `exported_at`, `app_version`, `payload:{…原配置非敏感字段…}`）。
- `include_secrets=false`（默认）：`payload` 里剔除 `webdav.password`、`caldav.password`（连同 `webdav`/`caldav` 子对象里其它 `*pass*` 字段，一律白名单式拷贝而不是黑名单删除）。
- `include_secrets=true`：整个 `.qnbak` 走加密（见下），未设主口令则拒绝导出并提示。
- 落盘位置：`%LOCALAPPDATA%\QuickNote\backups\`，按 `keep_local_copies` 轮转（旧的自删）；若 `remote_path` 非空，再 PUT 一份到 `WebDAV/<remote_path>/`，失败只记日志，**不影响本地导出**。

**加密（可选，勾选才用）**：
- net48 **没有 `AesGcm`**。用 `PBKDF2-SHA256`（`Rfc2898DeriveBytes`，迭代 100 000，salt 32B 随机）+ `AES-256-CBC`（随机 IV 16B）+ `HMAC-SHA256`（encrypt-then-MAC，MAC key 与 enc key 分开派生）。
- 封装格式：`QNB1` magic(4) + `version`(1) + `kdf`(1: 1=pbkdf2-sha256-100k) + `salt`(32) + `iv`(16) + `ciphertext`(N) + `hmac`(32)，整体 base64 后作为 `.qnbak` 的 `encrypted` 字段（或直接二进制落盘，二选一，写清即可）。
- 校验顺序：magic → 版本 → hmac → 解密 → JSON 解析。**任何一步失败都不许动现有配置**。

**还原**：
1. 选 `.qnbak` → 校验/解密 → 展示摘要（导出时间、app_version、含不含凭据）。
2. **先把当前配置另存为 `quicknote_config.json.bak-<时间戳>`**。
3. 写入 → 提示「重启后生效」。

## 三、用户已定的决策（不要替他改）

| 决策 | 内容 |
|---|---|
| 加密范围 | **只加密这个备份快照**；笔记内容加密不做 |
| 默认含凭据 | **否**。含凭据必须显式勾选 + 主口令加密 |
| 原子写/并发 | **不做**，靠 NAS 多版本回滚 |
| 密码学 | 不引入 BouncyCastle 等大依赖；用 .NET 自带 PBKDF2 + AES-CBC + HMAC（encrypt-then-MAC） |
| 视觉验收 | 用户本人做；本卡禁止截图判断 UI |

## 四、常见失败长什么样

1. **黑名单式剔除凭据**：漏一个字段就把口令写进备份。必须**白名单拷贝**：只拷贝已知的非敏感键，其余忽略并在 VERIFY 里列出被忽略的键名。
2. **导出后不轮转**：`backups\` 无限膨胀。按 `keep_local_copies` 删除最旧的。
3. **还原失败还写了盘**：校验（含 HMAC）必须全部通过后才允许覆盖；覆盖前必须已生成 `.bak`。
4. **CBC 不带 MAC** 或 **MAC 后校验**（先解密再验 MAC）→ 直接算错。顺序固定：验 MAC → 解密。
5. **远端 PUT 失败当成导出失败** → 本地已成功却报错。远端失败只 WARN。
6. **三处字面量只改一处** → 自检必红。上一张卡（cardAA-diary）交付后分母预期 **248**；本卡加 5 条 → **253**。三处：`SelfTestRunner.cs` 的 `total`、`batchZOk` 期望值、`Fail()` 兜底里的同一个数。
7. **动到别的既有断言** —— 一条都不许动。

## 五、验收标准与工具

```powershell
Get-Process -Name QuickNote* -ErrorAction SilentlyContinue | Stop-Process -Force
cd C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\card0-skeleton
dotnet build QuickNote.Cs.sln -c Release          # 期望 0 个错误
$exe = "src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe"
Start-Process -FilePath $exe -ArgumentList '--selftest','--ui','--batch-z' `
  -RedirectStandardOutput "$env:TEMP\st_ab.txt" -RedirectStandardError "$env:TEMP\st_ab_err.txt" -Wait
Get-Content "$env:TEMP\st_ab.txt" -Tail 15
```

- **通过条件（缺一不可）**
  1. `dotnet build` → `0 个错误`
  2. 末行 `SELFTEST PASS 253/253`（248 + 5；若实测基线不是 248，以「实测基线 + 5」为准并在 VERIFY 写明基线值）
  3. 下列 5 条断言 `ok=true`：
     - `backup-export-excludes-secrets`（默认导出包里 `payload` 不含 `webdav.password` / `caldav.password` 任一键，也不含任何 `*pass*` 键）
     - `backup-export-import-roundtrip`（导出 → 还原到临时配置 → 所有非敏感设置键值一致，含中文路径与热键字符串）
     - `backup-encrypted-roundtrip`（`include_secrets=true` + 主口令导出，正确口令可还原出原口令字段）
     - `backup-wrong-pass-rejected`（错口令/被篡改的包 → 明确失败，且现有配置文件的 mtime 与内容不变）
     - `backup-restore-leaves-bak`（还原成功后同目录存在 `quicknote_config.json.bak-*`，且其内容等于还原前配置）
- 交付物：`VERIFY-backup.txt`，内容 = build 尾 3 行 + 自检末 12 行 + 5 条断言原样行 + 改动文件清单（+/- 行数）+ 被忽略的配置键名列表 + `defer` 项。

## 六、你的判断权与边界

- 拿不准标 `defer`；时间盒 **60 分钟**。
- 硬边界：不部署、不打包、不推 git、不动 `D:\Tools\QuickNote`；不引入新的 NuGet 依赖；不碰笔记读写路径（`IWebDavTransport` / `WebDavNameIndex` / 日记任何代码）。
- **本次只碰这些文件**：
  - 新增 `src\QuickNote.Cs\Views\SettingsPages\BackupPage.xaml` / `.xaml.cs`
  - 新增 `src\QuickNote.Cs\Services\ConfigBackupService.cs`（导出/加密/还原的纯逻辑，便于自检直调）
  - 修改 `src\QuickNote.Cs\Views\SettingsWindow.xaml` / `.xaml.cs`（挂页，最小行数）
  - 修改 `src\QuickNote.Cs\SelfTestRunner.cs`（5 条断言 + 三处字面量）
  - 必要时最小改动配置读写处（找出 `quicknote_config.json` 的读取/写回单一入口再加 `backup` 节）
