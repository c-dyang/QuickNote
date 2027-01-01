# HANDOFF — 批G2：Markdown 预览（域 12）

## 1 为什么做

域 12（预览，14 行为）现在只有接口空壳：`IWebHostService.ShowMarkdown` 有调用点，但 **grep `rewriteImg|DownloadImg|imageCache` = 0 处**，实际没渲染、没图片改写。py 版对应的是 `BrowserPreview`（315 行，13 个方法），它是 Markdown 笔记工具的"眼睛"，不能缺。

## 2 定案（不许改）

允许修改：
- `Services/WebHostService.cs`（增加预览渲染入口）
- `AppShell.cs`（`ctrl+p` 抢回给预览）
- `EditorWindow.xaml.cs`（菜单项 `预览当前标签` 接线）
- `SelfTestRunner.cs`、csproj

**允许新增**：
- `Views/PreviewWindow.xaml(.cs)`（独立预览窗）
- `Services/MarkdownRenderer.cs`
- `Services/RemoteImageCache.cs`

**不许碰**：`Views/CodeEditor.*`、`Views/SearchBar.*`、`Views/FileTreePane.*`、`Services/TabManager.cs`、`UiTheme.cs`、`core/`、`card1~3/`

> ⚠ **热键边界**：本卡只抢回 `ctrl+p`（现在错绑在"暂停"，py 版语义是预览）。`ctrl+alt+q`（批F2 摘录）、`ctrl+alt+f1`（批E2 唤醒）、`ctrl+shift+t`（批E2 置顶）**一律别动**。
>
> **必须做的收口动作**：删掉 `AppShell.RegisterHotkeys` 里的整段
> ```csharp
> // AppShell.cs 约 L108-112
> _hotkeys.Register("pause", PauseHotkey, delegate
> {
>     if (_tray != null) _tray.SetPaused(!_tray.IsPaused);
> });
> ```
> 然后把 `ctrl+p` 注册给**预览**。"暂停"只留托盘菜单项（`TrayService` 里已有），不占全局热键（py 版也无暂停热键）。`PauseHotkey` 常量可保留不删。
>
> **为什么必须删**：`RegisterHotKey` 对同一个键只能成功一次。若不删，预览这条会静默失败——而 `RegisterFailed` 只弹气泡，很容易被当成"预览功能没做好"。

## 3 依赖（本卡唯一新增 NuGet）

```xml
<PackageReference Include="Markdig" Version="1.6.0" />
```

理由：纯托管、无 native 依赖、**提供 `.NETFramework4.6.2` asset**（net48 可用，已核实 nuget.org：1.6.0 的 targetFramework 含 `.NETFramework4.6.2` / `.NETStandard2.0` / `.NETStandard2.1` / `net8.0`），单 DLL 约 400 KB。**不要**引 `Markdig.Wpf`（那会带一整套 WPF 渲染控件，与本卡用 WebView2 的方案冲突）。

## 4 功能规格

### 4.1 预览窗

- 独立 `Window`（**不要**塞进主窗），标题 `预览 - <文件名>`
- 内嵌 **WebView2**，加载渲染后的 HTML（直接 `NavigateToString`，不用落临时文件）
- 尺寸 800×900，`CenterScreen`
- 关闭即释放 WebView2（`Dispose`），**不要让它常驻**（内存纪律：QuickNote 主进程现在 54 MB，WebView2 一旦常驻就是 +150 MB 起）

### 4.2 MD → HTML

- `MarkdownPipeline` 用 `UseAdvancedExtensions()`（表格/脚注/任务列表）
- 输出的 HTML 外面套一层最小样式（`<meta charset="utf-8">` + 系统字体 + `max-width: 860px` 居中 + 代码块浅灰底 + 表格边框）
- **必须显式 UTF-8**，否则中文乱码

### 4.3 远端图片改写（本卡最硬的一块）

笔记里会有 `![](http://192.168.99.13:5005/notes/img/a.png)` 这类 WebDAV 图片。直接让 WebView2 加载会失败（`NavigateToString` 的 origin 是 `about:blank`，跨域 + 混合内容都会被拦）。

做法：
1. 正则抠出所有 `<img>` 的 `src`（渲染后从 HTML 找）
2. 对**远端 URL**（`http://`/`https://` 且 host 是配置里的 WebDAV 主机）：
   - 下载字节 → 存 `%LOCALAPPDATA%\QuickNote\imgcache\<sha1(url)>.<ext>`
   - 命中缓存不重复下载
   - 把 `src` 换成本地 `file:///` 绝对路径（正斜杠）
3. 对**本地相对路径**（`![](img/a.png)`）：按当前笔记所在目录解析成绝对路径再换 `file:///`
4. 下载失败：图片 `src` 保持不变，**不阻断整篇渲染**（记一条日志即可）

⚠ WebView2 默认不允许 `file://` 访问？`NavigateToString` 的文档可以加载 `file://` 资源，但**要显式设置**：
```csharp
coreWebView2.Settings.IsWebMessageEnabled = false;
coreWebView2.SetVirtualHostNameToFolderMapping(...) // 可选，比 file:// 更稳
```
**推荐用 `SetVirtualHostNameToFolderMapping("qnimg", 缓存目录, CoreWebView2HostResourceAccessKind.Allow)`**，然后把 `src` 写成 `https://qnimg/<hash>.<ext>`——这样绕开 `file://` 的各种策略问题，是 WebView2 官方推荐做法。

### 4.4 触发与刷新

- 菜单 `视图 → 预览当前标签`（`ctrl+p`）
- 已有预览窗时再次触发：**复用同一窗**，重新渲染（标题跟随当前标签）
- 当前标签是"草稿"（无文件）时：能预览，但相对图片路径无法解析 → 跳过图片处理

## 5 必须扩展的 selftest（`--batch-g2`）

⚠ 加一批要**同时改 5 处**（批次字母 `G2`，旗标 `--batch-g2`）。现有：`batchb / batchE / batchC / batchD / batchE2 / batchF2`。

在现有 45 段后追加 5 段：

```
UI md-render ok=true        ← MarkdownRenderer.Render("# 标题\n\n**粗体**") 含 <h1> 与 <strong>
UI img-rewrite ok=true      ← 给一段含 http 图片的 md，RemoteImageCache 把 src 改成 https://qnimg/... 且缓存文件落地
UI img-cache-hit ok=true    ← 同一 URL 第二次调用不重复下载（缓存命中计数 +1，网络调用 0）
UI preview-open ok=true     ← 打开预览窗，WebView2 就绪且标题正确
UI preview-close ok=true    ← 关闭后 WebView2 被释放（再次打开能重建，不抛异常）
SELFTEST PASS 50/50
```

- `--selftest --ui --batch-g2` → 退出码 0 且 `PASS 50/50`
- **八套历史判据全部照旧**（`6/15/20/25/30/35/40/45`）
- ⚠ WebView2 在 selftest 里要能起来（块0 已有成功先例：`WEBVIEW2 core=ready`）；若 CI 环境没有 Runtime，本卡允许 `SKIP` 但要打印 `SKIP` 字样而不是 `FAIL`

## 6 验收

- build 0 错误（**先杀运行中的 QuickNote.Cs**）
- `BATCH_G2_OK.txt`，十行：`BUILD=ok` + 八套历史 + `BATCH_G2=50/50`
- **内存纪律**：交付前实测一次"预览关闭后主进程 WorkingSet 回到 60 MB 以内"（WebView2 释放干净），把数字写进 OK 文件最后一行 `MEM_AFTER_CLOSE=<n>MB`

## 7 判断权

- **不可改**：MD 渲染用 Markdig、图片走虚拟主机映射（不要用裸 `file://`）、WebView2 关闭必须释放
- **可自主**：HTML 样式、缓存目录结构、哈希算法

## 8 目录

工作目录：`quicknote-cs\card0-skeleton\`
只读参考：`claw-tools\quicknote\quicknote.py`（`BrowserPreview` 类，`_rewrite_webdav_imgs`）
禁止：`card1-caldav\`、`card2-webdav\`、`card3-panel\`、`core\`、`core.tests\`
