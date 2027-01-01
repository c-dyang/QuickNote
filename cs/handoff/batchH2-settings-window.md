# HANDOFF — 批H2：设置窗口（域 17）

## 1 为什么做

域 17（设置，2+7+1 行为）目前只有一个空入口：`EditorWindow.xaml.cs` 里 `OnSettingsClick` → `_commands.Settings()`，而 `Settings()` 只弹气泡说"设置界面不在范围"。**21 个配置字段没有任何编辑界面**，用户只能手改 JSON。

## 2 定案（不许改）

允许修改：
- `EditorWindow.xaml.cs`（菜单接线）
- `Services/QuickNoteConfig.cs`（或等价配置类：加字段 + 保存方法）
- `SelfTestRunner.cs`

**允许新增**：
- `Views/SettingsWindow.xaml(.cs)`
- `Views/HotkeyEntry.xaml(.cs)`（热键录入控件）

**不许碰**：`Views/CodeEditor.*`、`Views/SearchBar.*`、`Views/FileTreePane.*`、`Services/TabManager.cs`、`UiTheme.cs`、`AppShell.cs`（热键重注册如需改动，只许改 `AppShell` 里已有的 `RegisterHotkeys` 方法体）、`core/`、`card1~3/`

## 3 字段清单

**权威源**：`~/.dsh/docs/2026-11-26-quicknote-behavior-spec.md` §1（21 字段全表，含类型与默认值）。按那张表做，不要自己增删字段。

分组呈现（4 个 Tab 或 4 个分组框）：

| 分组 | 字段 |
|---|---|
| 本地与远端 | `local_root` / `webdav_url` / `webdav_user` / `webdav_pass` / `webdav_root` |
| 追加摘录 | `append_targets`（列表）/ `append_target` / `template` |
| 热键 | `hotkey` / `wake_hotkey` / `preview_hotkey` / `float_hotkey` |
| 编辑器与缓存 | `font_size` / `wrap_mode` / `temp_cache_days` / 其余（照 §1 表） |

## 4 功能规格

### 4.1 窗口

- 独立 `Window`，标题 `设置`，模态（`ShowDialog`）
- 按钮：**保存**（校验通过才写）/ **取消**（丢弃改动）/ **恢复默认**
- 关闭成本为零：`Esc` = 取消

### 4.2 热键录入（`HotkeyEntry`）

- 控件聚焦后**按下组合键即录入**（如 `Ctrl+Alt+Q` 显示为 `ctrl+alt+q`）
- `Backspace` 清空
- 必须含至少一个修饰键（Ctrl/Alt/Shift/Win），否则提示无效
- **重复检测**：四个热键之间不许撞车，撞了就提示 `与 <哪个> 冲突` 且不保存

### 4.3 校验

- `local_root` 为空 → 用默认（`data/notes`），不报错
- `webdav_url` 有值但 `user`/`root` 缺 → 提示 `远端配置不完整（需要 url + user + root）`
- `template` 里如果既没有 `%content%` 也没有 `%meta%` → 提示（否则追加内容会丢）
- 密码框用 `PasswordBox`，保存时**原样写入 JSON**（明文，与 py 版一致；不要自作主张加密）

### 4.4 保存与生效

- 写入 `data/quicknote_config.json`（UTF-8，缩进 2，`\n` 换行）
- 保存后：**字号/换行立即生效**（当前编辑器实例）；**热键需要重新注册**（调 `AppShell` 的 `RegisterHotkeys`，或提示"热键将在下次启动生效"——**二选一，选后者更安全**）
- 保存成功 → 状态栏 `设置已保存`

## 5 必须扩展的 selftest（`--batch-h2`）

⚠ 加一批要**同时改 5 处**（批次字母 `H2`，旗标 `--batch-h2`）。现有：`batchb / batchE / batchC / batchD / batchE2 / batchF2 / batchG2`。

在现有 50 段后追加 5 段：

```
UI settings-open ok=true     ← 窗口能创建并 Show（不 ShowDialog，会阻塞 selftest）
UI settings-fields ok=true   ← 按 §1 的 21 字段全表逐个断言"控件存在且能读值"
UI hotkey-capture ok=true    ← HotkeyEntry 喂 "Ctrl+Alt+Q" → Text == "ctrl+alt+q"；喂 "Q" → 判定无效
UI settings-save ok=true     ← 改 font_size 后保存，重新读配置文件值一致（写临时路径，别污染真实配置）
UI settings-validate ok=true ← 造一份"webdav_url 有值但 user 缺"的配置 → 校验函数返回不通过
SELFTEST PASS 55/55
```

- `--selftest --ui --batch-h2` → 退出码 0 且 `PASS 55/55`
- **九套历史判据全部照旧**（`6/15/20/25/30/35/40/45/50`）
- ⚠ selftest 里**不要弹真模态窗**（`ShowDialog` 会阻塞消息循环导致卡死），用 `Show()` + 手动 `Close()`

## 6 验收

- build 0 错误（**先杀运行中的 QuickNote.Cs**）
- `BATCH_H2_OK.txt`，十一行：`BUILD=ok` + 九套历史 + `BATCH_H2=55/55`

## 7 判断权

- **不可改**：字段清单以规格书 §1 为准、热键重复检测必须做、selftest 不许用 `ShowDialog`
- **可自主**：分组布局、Tab 还是分组框、校验提示措辞

## 8 目录

工作目录：`quicknote-cs\card0-skeleton\`
禁止：`card1-caldav\`、`card2-webdav\`、`card3-panel\`、`core\`、`core.tests\`
