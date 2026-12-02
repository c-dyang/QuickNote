# Vendored CalDAVNet

来源：https://github.com/SeppPenner/CalDAVNet （MIT，见 `LICENSE.txt`），commit `5db48f5f828eee1cfa86eeeff78bbbc9e7b43700`（v1.1.0，2026-11-25）。

## 为什么放在仓库里

上游 NuGet 包 `HaemmerElectronics.SeppPenner.CalDAVNet` 1.1.0 只提供 `net10.0;net11.0`，
1.0.4 提供 `net8.0;net10.0`，`Semisoft.CalDAVNet` 只有 `net10.0`。本卡要求 net48，无法引用任何
一个已发布版本，因此把源码降到 `netstandard2.0`（net48 可引用）。

## 相对上游源码的改动（仅此 6 处，均与 CalDAV 协议无关）

| 文件 | 改动 | 原因 |
| --- | --- | --- |
| `CalDAVNet.csproj` | 新建，`TargetFrameworks` → `netstandard2.0` | 上游是 net10/net11 |
| `VendorGlobalUsings.cs` | 新建，补 `System`、`System.Linq`、`System.Net.Http`、`System.Threading.Tasks` 等 | 上游依赖 SDK 的 ImplicitUsings |
| `Client.cs`、`Client.Calendar.cs`、`Extensions/XElementExtensions.cs` | `[GeneratedRegex]` 分部方法 → `static readonly Regex` | `GeneratedRegex` 需要 .NET 7+ |
| `Client.Events.cs` | `ArgumentNullException.ThrowIfNull` → 手写判空 | .NET 6+ API |
| `CalDAVClient.cs`、`Extensions/XDocumentExtensions.cs` | `MediaTypeNames.Application.Xml` → `"application/xml"` | netstandard2.0 无此成员 |
| `Model/ResourceResponse.cs` | 去掉 `[NotNullWhen(true)]` | netstandard2.0 中该特性不可访问 |

另外在 csproj 里加了 `<InternalsVisibleTo Include="CalDavService" />`，让服务层能把测试用的
`HttpClient`（mock handler）注入 `Client`；上游自己的测试也是用这个 internal 构造函数。

**没有改动的部分**：请求 XML、PROPFIND/REPORT 流程、calendar-home-set 发现、Depth/Prefer 头、
响应解析、事件序列化。升级上游时按上表重放即可。
