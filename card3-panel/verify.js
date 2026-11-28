'use strict';
/* 卡3 自检：Node 内置 fs，零依赖
   用法：node verify.js
   输出：每项一行 PASS/FAIL，末行 RESULT=<通过数>/<总数>，全通过退出码 0 */

var fs = require('fs');
var path = require('path');

var ROOT = __dirname;
var pass = 0;
var fail = 0;
var total = 0;

function read(name) {
  try {
    return fs.readFileSync(path.join(ROOT, name), 'utf8');
  } catch (e) {
    return null;
  }
}

function assert(name, fn) {
  total++;
  var ok = false;
  var why = '';
  try {
    var r = fn();
    ok = (r === true);
    if (!ok && typeof r === 'string') why = r;
  } catch (e) {
    ok = false;
    why = e.message;
  }
  if (ok) {
    pass++;
    console.log('PASS ' + name);
  } else {
    fail++;
    console.log('FAIL ' + name + (why ? '  <- ' + why : ''));
  }
}

var html = read('panel.html');
var mockText = read('mock.json');
var okText = read('PANEL_OK.txt');

var H = html || '';

var mock = null;
try { mock = mockText ? JSON.parse(mockText) : null; } catch (e) { mock = null; }

/* 1 */
assert('panel.html 可读且非空', function () {
  return H.length > 0 || 'panel.html 缺失或为空';
});

/* 2 */
assert('含 id="q" 输入框', function () {
  return /id\s*=\s*["']q["']/.test(H) || '缺少 id="q"';
});

/* 3 */
assert('含 id="list" 当日列表容器', function () {
  return /id\s*=\s*["']list["']/.test(H) || '缺少 id="list"';
});

/* 4 */
assert('含 class="day" 模板 + 42 格常量', function () {
  if (!/class\s*=\s*["']day["']/.test(H)) return '缺少 class="day" 的模板/生成逻辑';
  if (!/(^|[^\d])42([^\d]|$)/.test(H)) return '源码中没有出现数字 42';
  return true;
});

/* 5 */
assert('含 fetch( 且请求 /api/panel/bootstrap', function () {
  if (!/fetch\s*\(/.test(H)) return '缺少 fetch(';
  if (H.indexOf('/api/panel/bootstrap') < 0) return '缺少 /api/panel/bootstrap';
  if (!/from=/.test(H) || !/to=/.test(H)) return 'bootstrap 缺 from/to 参数';
  return true;
});

/* 6 */
assert('含 POST /api/panel/event', function () {
  if (H.indexOf('/api/panel/event') < 0) return '缺少 /api/panel/event';
  if (!/method\s*:\s*['"]POST['"]/i.test(H) && H.indexOf('POST') < 0) return '缺少 POST 方法';
  return true;
});

/* 7 */
assert('含 prefers-color-scheme 深浅色适配', function () {
  return H.indexOf('prefers-color-scheme') >= 0 || '缺少 prefers-color-scheme';
});

/* 8 */
assert('mock.json 可 JSON.parse 且含 today/events/dots', function () {
  if (!mock) return 'mock.json 无法解析';
  if (typeof mock.today !== 'string') return '缺少 today';
  if (!Array.isArray(mock.events)) return '缺少 events 数组';
  if (!mock.dots || typeof mock.dots !== 'object') return '缺少 dots 对象';
  return true;
});

/* 9 */
assert('mock 事件字段齐全（uid/calendarId/summary/date/allDay/start）', function () {
  if (!mock || !Array.isArray(mock.events) || !mock.events.length) return 'events 为空';
  var keys = ['uid', 'calendarId', 'summary', 'date', 'allDay', 'start'];
  for (var i = 0; i < mock.events.length; i++) {
    var ev = mock.events[i];
    for (var k = 0; k < keys.length; k++) {
      if (!(keys[k] in ev)) return '第 ' + i + ' 条事件缺字段 ' + keys[k];
    }
    if (!/^\d{4}-\d{2}-\d{2}$/.test(ev.date)) return '第 ' + i + ' 条 date 不合法: ' + ev.date;
  }
  return true;
});

/* 10 */
assert('含 .out/.dot/.today/.sel 四个状态样式', function () {
  var need = ['.out', '.dot', '.today', '.sel'];
  for (var i = 0; i < need.length; i++) {
    if (H.indexOf(need[i]) < 0) return '缺少 ' + need[i];
  }
  return true;
});

/* 11 */
assert('DOMContentLoaded 后启动并拉取数据', function () {
  return H.indexOf('DOMContentLoaded') >= 0 || '缺少 DOMContentLoaded';
});

/* 12 */
assert('Esc 与外部 pointerdown 关闭逻辑', function () {
  if (H.indexOf('Escape') < 0) return '缺少 Escape 键处理';
  if (H.indexOf('pointerdown') < 0) return '缺少 pointerdown 外部点击处理';
  if (H.indexOf('window.close') < 0) return '缺少 window.close';
  if (H.indexOf('postMessage') < 0) return '缺少 webview postMessage 兜底';
  return true;
});

/* 13 */
assert('尺寸 360px 宽 / 560px 最大高', function () {
  if (!/width\s*:\s*360px/.test(H)) return '缺少 width:360px';
  if (!/max-height\s*:\s*560px/.test(H)) return '缺少 max-height:560px';
  return true;
});

/* 14 */
assert('禁令：不含 type="module"', function () {
  if (H.indexOf('type="module"') >= 0) return '发现 type="module"';
  if (H.indexOf("type='module'") >= 0) return "发现 type='module'";
  return true;
});

/* 15 */
assert('禁令：不含外部 http(s):// 资源引用', function () {
  var re = /https?:\/\//;
  if (re.test(H)) return 'panel.html 含 http(s):// 引用';
  if (re.test(mockText || '')) return 'mock.json 含 http(s):// 引用';
  return true;
});

/* 16 */
assert('PANEL_OK.txt 恰好三行且格式正确', function () {
  var t = (okText || '').replace(/\r\n/g, '\n').replace(/\s+$/, '');
  if (!t) return 'PANEL_OK.txt 缺失或为空';
  var lines = t.split('\n');
  if (lines.length !== 3) return '行数为 ' + lines.length + '（应为 3）';
  if (!/^VERIFY=\d+\/\d+$/.test(lines[0])) return '第一行应为 VERIFY=n/m';
  if (lines[1] !== 'MOCK=ok') return '第二行应为 MOCK=ok';
  if (!/^NOTE=.+/.test(lines[2])) return '第三行应为 NOTE=...';
  return true;
});

console.log('RESULT=' + pass + '/' + total);
process.exit(pass === total && fail === 0 ? 0 : 1);
