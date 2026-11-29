param(
  [string]$Version = '3.0.0'
)

$ErrorActionPreference = 'Stop'
$proj  = 'C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\card0-skeleton'
$rel   = Join-Path $proj '_release'
$stage = Join-Path $rel 'stage'
$sfxDir= Join-Path $rel 'sfx'
$out   = Join-Path $rel 'out'
$name  = "QuickNote.Cs-v$Version-win64"
$payDir= Join-Path $sfxDir 'payload'
$setup = Join-Path $out "QuickNote-Setup-v$Version.exe"
$sfxMod= 'C:\Program Files\7-Zip\7z.sfx'
$sevenZip = 'C:\Program Files\7-Zip\7z.exe'

if (-not (Test-Path $sevenZip)) { throw "缺 7z.exe：$sevenZip" }
if (-not (Test-Path $sfxMod))   { throw "缺 7z.sfx：$sfxMod" }
if (-not (Test-Path (Join-Path (Join-Path $stage $name) 'QuickNote.Cs.exe'))) { throw "先跑 package.ps1（stage/$name 不存在）" }

Write-Output "== 1. 组装载荷 =="
if (Test-Path $payDir) { Remove-Item $payDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $payDir | Out-Null
Copy-Item (Join-Path $stage $name) -Destination $payDir -Recurse -Force
Copy-Item (Join-Path $sfxDir 'Install.cmd')   -Destination $payDir -Force
Copy-Item (Join-Path $sfxDir 'Uninstall.cmd') -Destination (Join-Path $payDir $name) -Force

Write-Output "== 2. 打 7z 载荷 =="
$payload = Join-Path $sfxDir 'payload.7z'
if (Test-Path $payload) { Remove-Item $payload -Force }
& $sevenZip a -t7z -mx=9 $payload (Join-Path $payDir '*') | Select-Object -Last 3

Write-Output "== 3. 生成 SFX 配置 =="
$cfgPath = Join-Path $sfxDir 'sfx-config.txt'
$cfg = @"
;!@Install@!UTF-8!
Title=QuickNote.Cs v$Version 安装
BeginPrompt=安装 QuickNote.Cs v$Version 到当前用户目录？
RunProgram="Install.cmd"
GUIMode="1"
GUIFlags="8+32"
;!@InstallEnd@!
"@
# 7-Zip SFX 需要 CRLF + 无 BOM
[IO.File]::WriteAllText($cfgPath, ($cfg -replace "`r?`n", "`r`n"), (New-Object Text.UTF8Encoding($false)))

Write-Output "== 4. 拼 exe =="
New-Item -ItemType Directory -Force -Path $out | Out-Null
if (Test-Path $setup) { Remove-Item $setup -Force }
cmd /c "copy /b `"$sfxMod`" + `"$cfgPath`" + `"$payload`" `"$setup`"" | Select-Object -Last 2
"  $setup  $([int]((Get-Item $setup).Length/1MB)) MB"

Write-Output "== 5. 内容自检（解开 SFX 看结构与平台）=="
"  SFX 魔数：" + ([Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($setup)[0..1]))
"  载荷清单（前 10 行）："
& $sevenZip l $payload | Select-Object -Skip 15 -First 10
"  提示：真正安装会复制文件 + 建快捷方式 + 调 --register-md（写 HKCU\Software\Classes），"
"        这三步需要用户明确同意后再执行，本脚本只负责产出安装器。"
