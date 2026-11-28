# HANDOFF — 卡3：日历面板（纯静态 HTML/CSS/JS）

## 1 为什么做

用户在 Windows 桌面右下角有一个「点时钟 → 弹出月历 → 看今天 + 哪天有事 + 直接记一条 → 点外面就消失」的习惯。这个入口随微软「邮件和日历」UWP 于 **2024-12-31 停止支持**而消失，至今没有等价物。

本卡做一个**纯前端面板**，将来由 C# + WebView2 宿主以热键呼出（宿主由甲方另做，不在本卡范围）。**不要写 C#、不要写后端**，只交静态资源 + 一个 mock 数据文件 + 一个自检脚本。

## 2 定案（不许改）

- 技术：**无框架、无 CDN、无构建**。原生 HTML + CSS + JS。**不要 ES module**（`<script type="module">` 禁止），用普通 `<script>`，因为宿主是 WebView2 加载本地文件
- 文件：`panel.html`（可内联 CSS/JS）、`mock.json`、`verify.js`（Node 运行）
- 尺寸：面板宽 **360px**，高度自适应，最大 560px。要能在 1280×720 屏幕上完整显示
- 视觉：跟随系统深浅色（`prefers-color-scheme`），字号 ≥13px，**不引入任何字体文件**

## 3 界面与交互规格（逐条实现）

### 布局三段（从上到下）

1. **头部**：`‹  2026年11月  ›` + 右侧一个「今天」按钮
2. **月历点阵**：7 列 × 6 行 = **42 个 `.day` 元素**，每格显示日号。非本月的格子加 `.out` 类（淡显但仍占格）
   - 有事件的格子下方显示 **1~3 个小圆点**（`.dot`），超过 3 条只显示 3 个点
   - 今天加 `.today` 类（描边高亮）
   - 被选中的日期加 `.sel` 类
3. **当日区**：
   - `#list` 容器：列出所选日期的事件（`allDay` 的显示「全天」，带时间的显示 `09:00`）
   - 底部一行输入：`<input id="q" placeholder="记一条…">` + 一个提交按钮

### 交互（每条都要实现）

- 点击任意 `.day` → 该格加 `.sel`、刷新 `#list`、**`#q` 自动 `focus()`**
- `#q` 里按 `Enter` → 调 `POST /api/panel/event` → 成功后在 `#list` 追加一条、对应格子补一个点、`#q` 清空并保持聚焦
- 按 `Esc` → 调 `window.close()`；若 `window.close()` 无效（WebView2 里可能被拦），改为 `window.chrome?.webview?.postMessage({type:'close'})` 兜底
- 点击面板之外（document 上的 pointerdown 且 `event.target` 不在 `#panel` 内）→ 同上关闭逻辑
- 「今天」按钮 → 切回当月并选中今天
- `‹ ›` → 上一月 / 下一月

### 启动时

`DOMContentLoaded` 后调 `GET /api/panel/bootstrap?from=<当月首日>&to=<当月末日>`，用返回数据渲染。**请求失败时**（例如单独打开 mock）要静默降级：读不到数据就渲染空月历，不要白屏、不要弹 alert。

## 4 数据契约（后端由甲方另实现，你按此 mock）

`GET /api/panel/bootstrap?from=2026-11-01&to=2026-11-30`

```json
{
  "today": "2026-11-26",
  "events": [
    { "uid": "a1", "calendarId": "ai", "summary": "医院复查", "date": "2026-11-27", "allDay": false, "start": "09:00" },
    { "uid": "a2", "calendarId": "ai", "summary": "交年终材料", "date": "2026-12-05", "allDay": true, "start": null }
  ],
  "dots": { "2026-11-27": 1, "2026-12-05": 1 },
  "calendars": [ { "id": "ai", "name": "AI" }, { "id": "jfqtfq", "name": "个人" } ]
}
```

`POST /api/panel/event`

```json
{ "calendarId": "ai", "summary": "买牛奶", "date": "2026-11-26", "allDay": true, "start": null }
```

返回 `{ "ok": true, "uid": "..." }`。

## 5 上次怎么挂的

无，本仓库第一次派卡。

## 6 验收与工具（机械判据）

`verify.js` 用 Node 内置 `fs` 读三个文件做**正则/字符串断言**（别装依赖），输出每项一行 `PASS/FAIL 名称`，最后一行 `RESULT=<通过数>/<总数>`，全部通过时退出码 0。

至少 8 条断言：

1. `panel.html` 含 `id="q"`
2. `panel.html` 含 `id="list"`
3. `panel.html` 含 `class="day"` 的模板/生成逻辑，且源码里出现 **42**（六行七列）这个数字
4. `panel.html`（或内联脚本）含 `fetch(` 且出现 `/api/panel/bootstrap`
5. 含 `POST` / `/api/panel/event`
6. 含 `prefers-color-scheme`
7. `mock.json` 可 `JSON.parse`，且含 `today` / `events` / `dots` 三个键
8. 源码**不含** `type="module"`，**不含** `http://` 或 `https://` 的资源引用（禁 CDN）

交付物：`panel.html`、`mock.json`、`verify.js`、`PANEL_OK.txt`

`PANEL_OK.txt` 恰好三行：

```
VERIFY=<通过数>/<总数>
MOCK=ok
NOTE=<一句话，写 Esc 与点外部关闭是怎么实现的>
```

## 7 判断权

- **不可改**：42 格结构、数据契约的字段名、无框架无 CDN、`PANEL_OK.txt` 格式
- **可自主**：CSS 细节、颜色、圆点样式、动画（轻微即可）
- 拿不准字段含义时按第 4 段字面实现，**不要自行增删字段**

## 8 目录

工作目录 `TempSave\qn-rewrite\card3-panel\`，只在其中建文件。**禁止读写 `C:\Users\HTPC\WorkBuddy\Claw\` 下任何文件。**
