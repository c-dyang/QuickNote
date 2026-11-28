# HANDOFF — 卡Q：本机日历服务（ICS + IFileStore，ICalendarService 的第二个实现）

> 工作目录（CB 的 cwd）= `C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs`
> 本卡只写 `card5-localcal/**`，产物写 `card0-skeleton\_cb_out\cardQ\**`。

## 一、为什么做这件事

QuickNote C# 版（`card0-skeleton/src/QuickNote.Cs`）的日历面板（`Ctrl+Alt+C`）现在**没有日历层**：
`PanelApiBridge` 拦 `https://quicknote.invalid/api/panel/*` 就地应答，唯一事件源是 `Services/MdJournalSource.cs`（扫 `journal_dir` 下的 md 文件名当日期）。后果两条：

1. 面板不是"日历"：条目只有文件名日期，没有真实起止时间，全天的与两小时的看起来一样。
2. CalDAV 客户端早就写好了却没人用：`card1-caldav/src/CalDavService/ICalendarService.cs`（5 个方法，23 单测 + 真机建读改删全通），但 app 里**零调用**（卡P3 派卡时明确写了"不动 card1-caldav"）。

用户 2026-11-28 08:46 / 08:51 拍板 PIM 的方向：**md 绑定日历，日历层可插拔** —— 有 CalDAV 用 CalDAV；没有 CalDAV/WebDAV 也必须有完整的本机日历库（不允许出现"离线就只能看"）；WebDAV 在位时用 ICS 放 WebDAV 实现跨设备。

本卡只做**其中一块**：`ICalendarService` 的 ICS 实现，存储位置由 `IFileStore` 决定 —— 一份代码，本地目录（= 本机日历库）与 WebDAV（= 跨设备）都跑。

## 二、要做成什么样

新建工程 `card5-localcal/`：

```
card5-localcal/
  LocalCal.sln
  src/LocalCal/LocalCal.csproj        net48 / LangVersion latest / x64
  src/LocalCal/LocalCalService.cs     public sealed class LocalCalService : CalDavService.ICalendarService
  src/LocalCal/LocalCalServiceFactory.cs
  src/LocalCal/CalDtoFactory.cs       静态构造 CalendarEventDto 的工厂（见下"为什么需要"）
  tests/LocalCal.Tests/               测试工程（任意框架，xunit/nunit 均可）
```

**存储布局（契约，不许改）**

| 项 | 约定 |
|---|---|
| 根 | `IFileStore.Root`（本地目录或 WebDAV 根，由工厂决定） |
| 日历 | **目录即日历**：根下每个子目录 = 一个日历，目录名 = `calendarId`（跳过 `.` 开头的） |
| 日历名 | `<dir>/displayname.txt` 第一行 = `DisplayName`；文件缺失则用目录名 |
| 事件 | **一事件一文件**：`<dir>/<uid>.ics`，内容 = 单事件 `VCALENDAR`（RFC 5545，用 `Ical.Net` 序列化），UID = 文件名去 `.ics` |
| 目录不存在 | `Create` 时 `MkDirAsync` 自动建（允许），`Get`/`Delete` 不建 |
| 更新 | 整文件重写（`IFileStore` 没有部分写） |
| 删除 | `DeleteAsync`，返回是否删掉 |

**方法语义**

- `ListCalendarsAsync()` → 根下子目录 → `CalendarInfo(Id=目录名, Href=目录名, DisplayName=displayname.txt 首行或目录名)`
- `GetEventsAsync(calId, from, to)` → `ListAsync(calId)` 只要 `.ics` → 解析 → 按 `Start` 是否落在 `[from, to]` 过滤（`IsAllDay` 的按日期比较）
- `CreateEventAsync(calId, ev)` → `uid` 为空则生成 `qn-local:<yyyy-MM-dd>-<slug>`（slug：非字母数字转 `-`，连续 `-` 合一，去首尾 `-`，空则 `无题`）；写文件；返回 uid
- `UpdateEventAsync(calId, ev)` → 覆盖同 uid 文件；文件不存在 ⇒ 抛 `InvalidOperationException`（要能被上层看见）
- `DeleteEventAsync(calId, uid)` → `DeleteAsync`，返回成败

**为什么需要 `CalDtoFactory`**：`CalendarEventDto` 的成员是 `init`-only（C# 9 `record`）。调用方 `card0-skeleton`（C# LangVersion latest 但没引 `IsExternalInit` shim）构造它可能报错。所以由本工程提供静态工厂：

```csharp
public static class CalDtoFactory {
    public static CalendarEventDto CreateEvent(string uid, string summary, DateTime start, DateTime end,
                                               bool isAllDay, string description);
}
```

`LocalCalService` 内部也用它，保证只有一个构造入口。

**明确不做**：CalDAV 网络协议（那是 `card1-caldav`）、跨设备同步、文件锁/冲突解决、SQLite（用户明确否掉"本机数据库作真相源"）、日历层与 md 的绑定（那是并行的卡T）。

## 三、用户/上级已定的决策（不要替他改）

| 决策 | 内容 |
|---|---|
| 格式恒 ICS | 本地与 WebDAV 同一格式，**位置**可插拔。禁止引入 SQLite 作真相源 |
| 目录即日历 | 一子目录一日历，`displayname.txt` 存名字 |
| 一事件一 .ics | 对齐 CalDAV 资源模型，避免整文件重写互相踩 |
| 无新 NuGet | `Ical.Net` 已随 `_refs-20261128` 提供；`FileStore` 由 `_refs-20261128/FileStore.dll` 引用 |
| 引用方式 | **不要 project reference 到 `card2-webdav` / `card1-caldav`**（同一时刻另有卡在构建 card0，会撞 obj/bin 锁）；用 `<Reference Include=...><HintPath>..\..\_refs-20261128\*.dll</HintPath></Reference>` |
| 语法 | net48；与既有卡一致：不用 `using var` / `string?` / `is not` / target-typed new（`init` DTO 的构造只在 `CalDtoFactory` 内部出现） |

**参考 DLL（只读，已为你备好）**：`_refs-20261128/` 下有 `FileStore.dll` `CalDavService.dll` `CalDAVNet.dll` `Ical.Net.dll` `NodaTime.dll` `Portable.System.DateTimeOnly.dll`。运行期这些 DLL 必须能被拷到测试输出。

## 四、上一轮/常见失败长什么样

- **读自己写的产物再"补全"** → 内容翻倍。每文件写一次，禁回读自己的产物。
- **声称 PASS 但只在它自己环境过** → 主 agent 会独立复跑；交 `test-output.txt`（命令原文 + 尾 30 行）。
- **拿真实 WebDAV 当单测依赖** → 本卡单测**只用临时目录 + 内存 IFileStore**（自己写个 5 行 fake 即可），真实 WebDAV 留给集成卡。
- **时区打架** → `DateTimeOffset` 用本机时区偏移；`IsAllDay` 事件 Start/End 用当天 00:00 + 次日 00:00。
- **改了别人的工程** → 只写 `card5-localcal/**`；`_refs-20261128/` 只读。

## 五、验收标准与工具（你自己验，验到 PASS 再交）

- 命令：`dotnet build card5-localcal/LocalCal.sln -c Release` 然后 `dotnet test card5-localcal/LocalCal.sln -c Release`
- 通过条件：**build 0 错误；测试断言 ≥ 28 条、全过、exit=0**（把断言条数写进 `VERIFY.txt`）
- 必测清单（漏一条算未完成，逐条在 VERIFY.txt 里给 ok 行）：
  1. 空根 ⇒ `ListCalendarsAsync` 返回 0，不抛
  2. 目录 + `displayname.txt` ⇒ DisplayName 读对；缺文件 ⇒ 用目录名
  3. `Create` 到不存在的日历 ⇒ 自动建目录并成功
  4. `Create` → `Get` 读回：Summary / Start / End / IsAllDay / Description 逐字段相等
  5. 同 uid 二次 `Create` ⇒ 文件数守恒 1→1（幂等）
  6. `Update` 改 Summary+Start ⇒ `Get` 读回新值，文件数守恒
  7. `Update` 不存在的 uid ⇒ 抛 `InvalidOperationException`
  8. `Delete` ⇒ 文件消失返回 true；再删同一 uid ⇒ false
  9. 范围过滤：3 个不同日期事件，`from..to` 只命中 1 个
  10. 全天事件 `IsAllDay` 往返不丢
  11. **抽象验证**：同一套用例跑在"临时目录 IFileStore"与"内存 IFileStore"两种实现上，结果一致 ⇒ 证明不绑死本地路径（WebDAV 可复用）
  12. `CalDtoFactory` 产出的 DTO 能被 `LocalCalService` 接受并落盘
- 交付物（落 `card0-skeleton\_cb_out\cardQ\`）：`VERIFY.txt`（**出现即算交付**）、`NOTES.txt`、`DIFF.txt`（新增文件清单）、`test-output.txt`

## 六、你的判断权与边界

- 规范没写到的细节：按「五年后还成立吗 / 别人能不能照做」判断，别为整齐牺牲语义。
- 拿不准：标 `defer` + 理由写进 NOTES，**宁可少做一处，不要做错一处**。
- 本次**只碰这些**：`card5-localcal/**`（新建）、`card0-skeleton\_cb_out\cardQ/**`（产物）。
- 一律不改：`card0-skeleton/src/**`、`card1-caldav/**`、`card2-webdav/**`、`_refs-20261128/**`、py 版、`~/.dsh/docs/**`。
- 不写注册表、不装软件、不改版本号、不打包。
