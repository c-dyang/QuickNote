param(
  [string]$Version = '3.0.0',
  [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
# 卡F1：脚本位于 quicknote-cs\tools\release；源码树根 = 上两级。
# 发布产物/安装包输出到源码树外（默认 %TEMP%\qn-release），不落仓内。
$qp     = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$bin    = Join-Path $qp 'src\QuickNote.Cs\bin\Release'
$panel  = Join-Path $qp 'src\card3-panel'
$rel    = Join-Path $env:TEMP 'qn-release'
$stage  = Join-Path $rel 'stage'
$outDir = Join-Path $rel 'out'
$name   = "QuickNote.Cs-v$Version-win64"
$root   = Join-Path $stage $name
$zip    = Join-Path $outDir "QuickNote-v$Version-win64.zip"

$evdll  = 'C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote\everything_sdk\dll\Everything64.dll'
$getselDir = 'C:\Users\HTPC\WorkBuddy\Claw\tools\QuickNote'

Write-Output "== 1. 构建 =="
if (-not $SkipBuild) {
  Push-Location $qp
  dotnet build src\QuickNote.Cs\QuickNote.Cs.csproj -c Release 2>&1 | Select-String -Pattern '警告|错误|已成功生成' | Select-Object -Last 3
  Pop-Location
}

Write-Output "== 2. 准备 stage =="
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $root | Out-Null
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

Write-Output "== 3. 拷运行时 =="
Get-ChildItem $bin -File | Where-Object { $_.Extension -in @('.exe', '.config', '.dll') } |
  Copy-Item -Destination $root -Force
if (Test-Path (Join-Path $bin 'runtimes')) {
  Copy-Item (Join-Path $bin 'runtimes') -Destination $root -Recurse -Force
}
"  顶层文件 $((Get-ChildItem $root -File).Count) 个"

# 2026-12-01：预览主题必须随包（数据在 data\preview-themes，用户主题 preview-custom 不随包）。
# 旧版只挑 bin 顶层 exe/config/dll，子目录被整段漏掉 ⇒ 2026.11.29 那版发布包没有 css。
# 交付结构：<包根>\data\preview-themes\*.css（与 exe 同级 data，运行时按 exe 同级解析）。
$themesSrc = Join-Path $bin 'data\preview-themes'
if (-not (Test-Path $themesSrc)) { throw "缺随包主题目录：$themesSrc（先 dotnet build）" }
$themesDst = Join-Path $root 'data\preview-themes'
New-Item -ItemType Directory -Force -Path $themesDst | Out-Null
Copy-Item (Join-Path $themesSrc '*.css') -Destination $themesDst -Force
$cssCount = (Get-ChildItem $themesDst -File -Filter '*.css').Count
if ($cssCount -lt 3) { throw "随包主题不足 3 个 .css（实际 $cssCount，检查 $themesSrc）" }
"  随包主题 $cssCount 个 .css → data\preview-themes"

# 卡AE：Mermaid 10 运行时随包（打印 HTML 与 web 预览都从这里拷/读，禁 CDN）
$mermaidSrc = Join-Path $bin 'data\preview-runtime\mermaid.min.js'
if (-not (Test-Path $mermaidSrc)) { throw "缺 Mermaid 运行时：$mermaidSrc（先 dotnet build）" }
$mermaidDst = Join-Path $root 'data\preview-runtime'
New-Item -ItemType Directory -Force -Path $mermaidDst | Out-Null
Copy-Item $mermaidSrc -Destination (Join-Path $mermaidDst 'mermaid.min.js') -Force
"  Mermaid 运行时 → data\preview-runtime\mermaid.min.js（$((Get-Item $mermaidSrc).Length) B）"

# 卡N：本机日历库与它的 ICS 依赖必须在包里（03:34 那版就是漏了 LocalCal.dll）
$calendarDlls = @('LocalCal.dll', 'Ical.Net.dll', 'NodaTime.dll', 'Portable.System.DateTimeOnly.dll')
$missingCal = @()
foreach ($d in $calendarDlls) {
  if (-not (Test-Path (Join-Path $root $d))) { $missingCal += $d }
}
if ($missingCal.Count -gt 0) { throw "包里缺日历层依赖：$($missingCal -join ', ')（先 dotnet build）" }
"  日历层依赖齐全：$($calendarDlls -join ', ')"

Write-Output "== 4. 拷面板 / Everything / getsel =="
Copy-Item $panel -Destination (Join-Path $root 'card3-panel') -Recurse -Force
# 交付件不带编辑期备份（card3-panel 里可能有 *.bak-*）
Get-ChildItem (Join-Path $root 'card3-panel') -Recurse -File -Filter '*.bak-*' -ErrorAction SilentlyContinue |
  Remove-Item -Force
# 2026-11-28（③-2）：查看器随包分发 —— 预览渲染交给 preview.exe（独立进程，自带 WebView2）
$previewer = 'C:\Users\HTPC\.dsh\projects\previewer\preview.exe'
if (Test-Path $previewer) {
  Copy-Item $previewer (Join-Path $root 'preview.exe') -Force
  Write-Output "  已随包 preview.exe（查看器渲染）"
} else {
  Write-Output "  [WARN] 没找到 preview.exe：$previewer —— 预览将回落 MdXaml"
}

if (-not (Test-Path $evdll)) { throw "缺 Everything64.dll：$evdll" }
Copy-Item $evdll -Destination $root -Force                 # 与 exe 同目录（候选路径第一位）
foreach ($f in @('getsel-ahk.exe', 'getsel.ahk')) {
  $src = Join-Path $getselDir $f
  if (-not (Test-Path $src)) { throw "缺 $f：$src" }
  Copy-Item $src -Destination $root -Force
}

Write-Output "== 5. README =="
$readme = @"
QuickNote.Cs v$Version（C# 重写版，Windows x64）
================================================

运行要求
  · Windows 10 1809+ / Windows 11（x64）
  · .NET Framework 4.8（Windows 10 1903+ 自带）
  · Microsoft Edge WebView2 Runtime（预览面板与日历面板需要；没装会降级，不影响编辑）
  · Everything 32/64 位服务（可选；「搜索文件」与临时条目定位用，没装则该功能提示不可用）

快速开始
  1) 双击 QuickNote.Cs.exe（首次会在 exe 目录下生成 data\\quicknote_config.json 与 data\\notes\\）
  2) 默认全局热键：
        Ctrl+Alt+Q   摘录选中文本（需要同目录的 getsel-ahk.exe）
        Ctrl+Shift+F 搜索文件（Everything）
        Ctrl+P       预览当前标签
        Ctrl+Alt+C   日历面板
        Ctrl+Alt+F1  唤醒主窗口
        Ctrl+Shift+T 悬浮速记（编辑当前标签对应的文件，Ctrl+S 写回）
  3) 设置 → 本地/远端：填 WebDAV 地址、账号、密码、根目录（远端树用）
  4) 设置 → 热键：六个热键都可改；留空即禁用（文件搜索留空回落 Ctrl+Shift+F）

已知限制
  · 个别机器上 WPF 硬件呈现会整块不绘制（窗口在、内容全白）。现象出现时：
        QuickNote.Cs.exe --software-render
    或在 data\\quicknote_config.json 里设 "software_render": true。
    程序在检测到 RenderCapability.Tier == 0 时也会自动降级（"auto_software_render": false 可关）。
  · 亚克力（Acrylic）背景在部分驱动/远程桌面下会让客户区不上屏，可用 --no-acrylic 关掉。
  · 与 py 版共用同一个 .md 关联 ProgID（QuickNote.md）：装本版后双击 .md 打开的是本版；
    卸载时用 --unregister-md 可恢复安装前的关联。

命令行
  --version / -v          打印版本
  --check-update          检查更新（退出码 0=有新版 1=已最新 2=检查失败）
  --register-md           把 .md 关联指向本程序（HKCU，写前自动导出 .reg 备份）
  --unregister-md         按最近一次备份恢复 .md 关联
  --selftest [--ui] [--batch-r|s|t|u|v|w|x|y|z]   自检（开发用）
  --software-render       强制软件呈现
  --no-acrylic            跳过亚克力背景
  --autostart             开机自启模式（只出托盘，不弹主窗）
"@
Set-Content -Path (Join-Path $root 'README.txt') -Value $readme -Encoding utf8

Write-Output "== 6. 敏感信息扫描（包里不许有用户凭据）=="
$bad = @('REDACTED-PWD', 'REDACTED-PWD', 'demo', '192.168.99.13', 'Notes')
$hits = @()
foreach ($pat in $bad) {
  Get-ChildItem $root -Recurse -File | Where-Object { $_.Length -lt 2MB -and $_.Extension -in @('.txt','.json','.xml','.config','.html','.md','.cs') } | ForEach-Object {
    $m = Select-String -Path $_.FullName -Pattern ([Regex]::Escape($pat)) -SimpleMatch -ErrorAction SilentlyContinue
    if ($m) { $hits += "$pat → $($_.FullName) ($($m.Count) 处)" }
  }
}
if ($hits.Count -gt 0) { Write-Output "!! 命中："; $hits | ForEach-Object { Write-Output "   $_" }; throw "包里有敏感字符串，停止打包" }
Write-Output "  干净：$($bad.Count) 个模式全部未命中"

Write-Output "== 7. 打 zip =="
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $root -DestinationPath $zip -CompressionLevel Optimal
"  $zip  $([int]((Get-Item $zip).Length/1MB)) MB"

Write-Output "== 8. 解包自验 =="
$tmp = Join-Path $env:TEMP ('qn-pkg-' + [guid]::NewGuid().ToString('N').Substring(0,8))
Expand-Archive -Path $zip -DestinationPath $tmp -Force
$exe = Get-ChildItem $tmp -Recurse -Filter 'QuickNote.Cs.exe' | Select-Object -First 1
"  解包 exe: $($exe.FullName)"
$verOut = & $exe.FullName --version 2>&1
"  --version → $verOut"
$selfOut = & $exe.FullName --selftest 2>&1
"  --selftest → $($selfOut | Select-Object -Last 1)"
Write-Output "  解包目录文件数 = $((Get-ChildItem $tmp -Recurse -File).Count)，总大小 = $('{0:N1}' -f ((Get-ChildItem $tmp -Recurse -File | Measure-Object Length -Sum).Sum/1MB)) MB"
# --selftest 退出后进程可能还没完全释放 exe 句柄，直接删会 Access denied
Get-Process QuickNote.Cs -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
Remove-Item $tmp -Recurse -Force
