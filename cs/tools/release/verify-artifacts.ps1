param(
  [string]$Version = '3.0.0'
)

$ErrorActionPreference = 'Stop'
$rel   = Join-Path $env:TEMP 'qn-release'
$zip   = Join-Path $rel "out\QuickNote-v$Version-win64.zip"
$setup = Join-Path $rel "out\QuickNote-Setup-v$Version.exe"
$sevenZip = 'C:\Program Files\7-Zip\7z.exe'

$script:fails = 0
function Assert([bool]$ok, [string]$what, [string]$detail) {
  Write-Host ("[{0}] {1}  {2}" -f ($(if($ok){'PASS'}else{'FAIL'})), $what, $detail)
  if (-not $ok) { $script:fails++ }
}

Write-Output "== 1. 便携 zip =="
foreach ($f in @($zip, $setup)) {
  if (-not (Test-Path $f)) { throw "缺产物：$f" }
  Write-Output ("  {0}  {1:N2} MB" -f (Split-Path $f -Leaf), ((Get-Item $f).Length/1MB))
}

$tmp = Join-Path $env:TEMP ('qn-verify-' + [guid]::NewGuid().ToString('N').Substring(0,8))
Expand-Archive -Path $zip -DestinationPath $tmp -Force
$exe = (Get-ChildItem $tmp -Recurse -Filter 'QuickNote.Cs.exe' | Select-Object -First 1).FullName
Assert (Test-Path $exe) 'zip 里有 exe' $exe

$cases = @(
  @{ a = '--version';       expect = '3.0.0' },
  @{ a = '--selftest';      expect = '6/6' },
  @{ a = '--selftest --ui --batch-x'; expect = '147/147' }
)
foreach ($c in $cases) {
  $of = Join-Path $env:TEMP ('qn-v-' + [guid]::NewGuid().ToString('N').Substring(0,6) + '.txt')
  cmd /c "`"$exe`" $($c.a) > `"$of`" 2>&1"
  $code = $LASTEXITCODE
  $last = (Get-Content $of -Encoding utf8 | Select-Object -Last 1)
  $ok = ($code -eq 0) -and ($last -match [Regex]::Escape($c.expect))
  Assert $ok ("包内 exe " + $c.a) ("exit=$code  $last")
  Remove-Item $of -Force -ErrorAction SilentlyContinue
}

# 关键随包文件
foreach ($need in @('Everything64.dll', 'getsel-ahk.exe', 'getsel.ahk', 'README.txt',
                    'LocalCal.dll', 'Ical.Net.dll', 'NodaTime.dll', 'Portable.System.DateTimeOnly.dll')) {
  Assert (Test-Path (Join-Path (Split-Path $exe -Parent) $need)) "随包文件 $need" ''
}
$panelOk = Test-Path (Join-Path (Split-Path $exe -Parent) 'card3-panel\panel.html')
Assert $panelOk '随包 card3-panel\panel.html' ''
# 2026-12-01：预览主题是运行时资源，必须随包（2026.11.29 那版漏过，写法见 package.ps1 第 3 节）
$themeDir = Join-Path (Split-Path $exe -Parent) 'data\preview-themes'
$cssCount = if (Test-Path $themeDir) { @(Get-ChildItem $themeDir -File -Filter '*.css' -ErrorAction SilentlyContinue).Count } else { 0 }
Assert ($cssCount -ge 3) "随包 data\preview-themes\*.css（实际 $cssCount 个，要求 ≥3）" ''
# 卡AE：Mermaid 运行时也必须随包（打印 HTML / web 预览的图渲染依赖它）
$mermaidPath = Join-Path (Split-Path $exe -Parent) 'data\preview-runtime\mermaid.min.js'
$mermaidSize = if (Test-Path $mermaidPath) { (Get-Item $mermaidPath).Length } else { 0 }
Assert ($mermaidSize -eq 3337857) "随包 data\preview-runtime\mermaid.min.js（实际 $mermaidSize B，要求 3337857）" ''
# 用户自定义主题绝不随包（升级不覆盖）
$customLeak = Test-Path (Join-Path (Split-Path $exe -Parent) 'data\preview-custom')
Assert (-not $customLeak) '包里没有用户主题（data\preview-custom）' ''
$cfgLeak = Test-Path (Join-Path (Split-Path $exe -Parent) 'data\quicknote_config.json')
Assert (-not $cfgLeak) '包里没有用户配置（data\quicknote_config.json）' ''

Get-Process QuickNote.Cs -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
Assert (-not (Test-Path $tmp)) '临时解包目录已清理' ''

Write-Output "== 2. SFX 安装器（只解载荷，不安装）=="
$sfxTmp = Join-Path $env:TEMP ('qn-sfx-' + [guid]::NewGuid().ToString('N').Substring(0,8))
& $sevenZip x -y "-o$sfxTmp" $setup | Select-Object -Last 2
$lay = Get-ChildItem $sfxTmp -Recurse -File | Where-Object { $_.Name -in @('Install.cmd', 'Uninstall.cmd') -and $_.FullName -notmatch 'QuickNote.Cs-v' } | Select-Object -First 2
Assert ($lay.Count -ge 1) 'SFX 载荷含 Install.cmd' (($lay | ForEach-Object { $_.Name }) -join ',')
$inner = Get-ChildItem $sfxTmp -Recurse -Filter 'QuickNote.Cs.exe' | Select-Object -First 1
Assert ($inner -ne $null) 'SFX 载荷含 exe' ($(if($inner){$inner.FullName}else{''}))
if ($inner) {
  $of = Join-Path $env:TEMP 'qn-sfx-ver.txt'
  cmd /c "`"$($inner.FullName)`" --version > `"$of`" 2>&1"
  $v = (Get-Content $of -Encoding utf8 | Select-Object -Last 1)
  $baseVer = ($Version -split '-')[0]   # 2026-11-28：产物名用日期版，exe 版本号仍是基础版
  Assert ($v -match [Regex]::Escape($baseVer)) 'SFX 内 exe --version' $v
  Remove-Item $of -Force -ErrorAction SilentlyContinue
}
Get-Process QuickNote.Cs -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
Remove-Item $sfxTmp -Recurse -Force -ErrorAction SilentlyContinue

Write-Output ""
Write-Host ("TOTAL " + $(if ($script:fails -eq 0) { 'PASS（0 失败）' } else { "FAIL（$script:fails 项失败）" }))
