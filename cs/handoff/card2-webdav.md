# HANDOFF — 卡2：WebDAV 文件层（C# 类库）

## 1 为什么做

QuickNote（Python/tkinter 单文件 3980 行）要迁到 C#/WPF。它的文件树同时支持**本地根**与 **WebDAV 远端**两套后端，接口完全同构（Python 里是 `LocalBackend` 9 个方法 / `WebDavBackend` 11 个方法）。

本卡只做**数据层**：把「本地 + WebDAV 同构的文件操作」封装成一个可单测的 .NET 类库。不碰 UI、不碰文件树控件。

## 2 定案（不许改）

- 目标框架：**net48**（与现有 WPF 项目一致），可加 `netstandard2.0`
- 远端库：`WebDAVClient`（NuGet，作者 `saguiitay/WebDAVClient`，MIT，134★，80 个测试文件，工业级）——**当黑盒用，不要读它源码**
- 本地：`System.IO`
- 测试：xunit；本地后端可用临时目录真测；远端后端**用 mock / fake 实现（接口注入 `IWebDavTransport`）**，禁止连真服务器

## 3 接口（落盘为 `src/FileStore/IFileStore.cs`，逐字照抄）

```csharp
namespace FileStore;

public record FileEntry(
    string Name,
    string Path,          // 相对根的全路径，正斜杠，无前导 /
    bool IsDirectory,
    long Size,
    DateTimeOffset Modified);

public interface IFileStore
{
    string Root { get; }
    Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default);
    Task<string> ReadTextAsync(string path, CancellationToken ct = default);
    Task WriteTextAsync(string path, string content, CancellationToken ct = default);
    Task AppendTextAsync(string path, string content, CancellationToken ct = default);
    Task<bool> DeleteAsync(string path, CancellationToken ct = default);
    Task<bool> RenameAsync(string from, string to, CancellationToken ct = default);
    Task<bool> MkDirAsync(string path, CancellationToken ct = default);
}

public interface IFileStoreFactory
{
    IFileStore CreateLocal(string rootPath);
    IFileStore CreateWebDav(string baseUrl, string user, string password, string rootPath);
}
```

行为契约（照做）：
- `Path` 一律**相对根**、正斜杠、无前导 `/`；根用空字符串 `""`
- 读不存在的文件 → 抛 `FileNotFoundException`（远端映射 404）
- `Delete` / `Rename` / `MkDir` 返回 `bool`：已成/成功 `true`，目标不存在 `false`（**不抛异常**）
- `AppendTextAsync`：远端无原生 append，实现为「读 → 拼 → 覆盖写」，必须在代码注释里写明这一取舍

## 4 关键坑（Python 版踩过，别重犯）

Python 的 `WebDavBackend._url()` 对路径做 `quote(safe='/')`。C# 侧必须等价：**中文目录/文件名进 URL 前做百分号编码，且 `/` 不编码**。测试里必须有中文路径用例。

## 5 上次怎么挂的

无，本仓库第一次派卡。

## 6 验收与工具（机械判据）

- `dotnet build` 退出码 0
- `dotnet test` 全绿，**测试条数 ≥ 14**
- 必测六类：
  1. 本地后端：建→写→读→改名→删 全链路（用 `Path.GetTempPath()` 下的临时目录，测完清掉）
  2. 本地后端：读不存在文件抛 `FileNotFoundException`
  3. **中文文件名 + 中文目录** 本地往返不乱码
  4. 远端后端：用 fake transport 断言**请求 URL 里中文已百分号编码、`/` 未被编码**
  5. 远端后端：404 → `ReadTextAsync` 抛 `FileNotFoundException`；`DeleteAsync` 返回 false
  6. `AppendTextAsync` 在远端上报出的写请求体 = 原文 + 追加内容
- 交付物：`src/FileStore/`、`tests/FileStore.Tests/`、根目录 `WEBDAV_OK.txt`
- `WEBDAV_OK.txt` 恰好三行：
  ```
  BUILD=ok
  TESTS=<实际通过条数>
  NOTE=<一句话，写中文编码怎么处理的>
  ```

## 7 判断权

- **不可改**：接口签名、net48、库选型、`WEBDAV_OK.txt` 格式、上面五条行为契约
- **可自主**：异常类型细化、内部缓存、测试组织
- 不确定 `WebDAVClient` 的某个 API 名 → **读它的 README**（`https://github.com/saguiitay/WebDAVClient`），不要猜

## 8 目录

工作目录 `TempSave\qn-rewrite\card2-webdav\`，只在此目录内建工程。**禁止读写 `C:\Users\HTPC\WorkBuddy\Claw\` 下任何文件。**
