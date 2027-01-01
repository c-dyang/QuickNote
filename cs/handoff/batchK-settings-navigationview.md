# HANDOFF — 批K：设置窗改 NavigationView 左导航（抄 RunEver 的结构）

## 1 为什么做

批H2 交付了设置窗（21 字段 + 热键录入 + 校验），但布局是"分组框堆叠"。用户要的是 **RunEver 设置窗那种结构**——实测 `runever\cs\Views\SettingsWindow.cs`（241 行，**零 MahApps**，纯标准 WPF）：**左侧 5 个页面导航 + 右侧内容区**。

**注意**：user 说的"RunEver 那个风格"指的是**这个布局结构**，不是 MahApps 皮肤（RunEver 设置窗一行 MahApps 都没用）。

本卡把 `SettingsWindow` 改成等价的左侧导航结构，用 WPF-UI 的 `ui:NavigationView`。

## 2 定案（不许改）

允许修改：
- `Views/SettingsWindow.xaml(.cs)`
- `SelfTestRunner.cs`

**允许新增**：
- `Views/SettingsPages/*.xaml(.cs)`（拆成多个页面文件）

**不许碰**：`Views/EditorWindow.*`、`Views/CodeEditor.*`、`Views/PreviewPane.*`、`Views/SearchBar.*`、`Views/FileTreePane.*`、`Services/TabManager.cs`、`UiTheme.cs`、`core/`、`card1~3/`

## 3 页面划分（5 页，对应 21 字段）

参照 `~/.dsh/docs/2026-11-26-quicknote-behavior-spec.md` §1 的 21 字段全表，分成 5 页：

| 页 | 图标 | 字段 |
|---|---|---|
| 本地与远端 | `Folder24` | `local_root` / `webdav_url` / `webdav_user` / `webdav_pass` / `webdav_root` |
| 追加摘录 | `TextAdd24` | `append_targets`（列表）/ `append_target` / `template` |
| 热键 | `Keyboard24` | `hotkey` / `wake_hotkey` / `preview_hotkey` / `float_hotkey` |
| 编辑器 | `TextFont24` | `font_size` / `wrap_mode` |
| 缓存与诊断 | `Database24` | `temp_cache_days` / 其余（照 §1 表补齐） |

**字段清单以规格书 §1 为准**，不许自己增删——批H2 已经按那张表做过一遍，本卡是**改布局不是改字段**。

## 4 改法

```xml
<ui:FluentWindow ...>   <!-- ❌ 不要用 FluentWindow，本机 Win10 不支持 Mica/圆角 -->
<Window ...>
    <Grid>
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width="Auto" />   <!-- 导航 -->
            <ColumnDefinition Width="*" />      <!-- 内容 -->
        </Grid.ColumnDefinitions>

        <ui:NavigationView x:Name="Nav" Grid.Column="0"
                           PaneDisplayMode="Left"
                           IsPaneOpen="True"
                           OpenPaneLength="180">
            <ui:NavigationView.MenuItems>
                <ui:NavigationViewItem Content="本地与远端" Icon="{ui:SymbolIcon Folder24}"
                                       TargetPageType="{x:Type pages:LocalPage}" />
                <ui:NavigationViewItem Content="追加摘录" Icon="{ui:SymbolIcon TextAdd24}"
                                       TargetPageType="{x:Type pages:AppendPage}" />
                <ui:NavigationViewItem Content="热键" Icon="{ui:SymbolIcon Keyboard24}"
                                       TargetPageType="{x:Type pages:HotkeyPage}" />
                <ui:NavigationViewItem Content="编辑器" Icon="{ui:SymbolIcon TextFont24}"
                                       TargetPageType="{x:Type pages:EditorPage}" />
                <ui:NavigationViewItem Content="缓存与诊断" Icon="{ui:SymbolIcon Database24}"
                                       TargetPageType="{x:Type pages:DiagPage}" />
            </ui:NavigationView.MenuItems>
        </ui:NavigationView>
    </Grid>
</Window>
```

要点：
- `TargetPageType` 需要 `ui:NavigationViewItem` + 页面类继承 `System.Windows.Controls.Page`
- 底部固定 **保存 / 取消 / 恢复默认** 三个按钮（`ui:Button`），不要放进页面里
- **校验逻辑原样保留**（批H2 的 `settings-validate` 段要能继续过）
- **热键冲突检测原样保留**

## 5 必须扩展的 selftest（`--batch-k`）

⚠ 加一批要**同时改 5 处**（批次字母 `K`，旗标 `--batch-k`）。现有批次到 `batchJ`。

在现有 65 段后追加 5 段：

```
UI navview ok=true         ← Nav 是 Wpf.Ui.Controls.NavigationView 实例
UI nav-items ok=true       ← MenuItems.Count == 5，且每项 TargetPageType 非 null
UI nav-navigate ok=true    ← Navigate(typeof(...)) 后内容区是目标 Page 实例
UI settings-regress ok=true ← 21 字段仍全部可读可写（沿用批H2 的字段断言，不许缩减）
UI nav-mem ok=true         ← 打开设置窗后主进程 private 增量 < 30MB（打印实测）
SELFTEST PASS 70/70
```

- `--selftest --ui --batch-k` → 退出码 0 且 `PASS 70/70`
- **十一套历史判据全部照旧**（`6/15/20/25/30/35/40/45/50/55/60/65`）
- ⚠ 仍然**不要用 `ShowDialog`**（会阻塞消息循环），用 `Show()` + 手动 Close

## 6 验收

- build 0 错误
- `BATCH_K_OK.txt`，十三行：`BUILD=ok` + 十一套历史 + `BATCH_K=70/70`
- **真截图**：设置窗左侧导航 + 任一页面内容，截一张

## 7 判断权

- **不可改**：21 字段清单、校验规则、热键冲突检测、不用 FluentWindow
- **可自主**：页面图标、OpenPaneLength、页面内控件排布

## 8 目录

工作目录：`quicknote-cs\card0-skeleton\`
只读参考：`claw-tools\runever\cs\Views\SettingsWindow.cs`（结构参考）
禁止：`card1-caldav\`、`card2-webdav\`、`card3-panel\`、`core\`、`core.tests\`、`runever\`
