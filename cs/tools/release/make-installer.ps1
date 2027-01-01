param(
  [string]$Version = '3-2027-01-01'
)

# QuickNote 正规安装包（Inno Setup 6）：把 package.ps1 的 stage 目录打成 per-user 安装器。
# 前置：已跑 package.ps1 -Version <Version>（stage 在 %TEMP%\qn-release\stage\QuickNote.Cs-v<Version>-win64）。
# 输出：%TEMP%\qn-release\out\QuickNote-Setup-v<Version>.exe（源码树外）。
# 需要 Inno Setup 6 的 ISCC.exe（choco install innosetup -y 或装官方版）。

$ErrorActionPreference = 'Stop'
$rel     = Join-Path $env:TEMP 'qn-release'
$stage   = Join-Path $rel "stage\QuickNote.Cs-v$Version-win64"
$outDir  = Join-Path $rel 'out'
$setup   = Join-Path $outDir "QuickNote-Setup-v$Version.exe"
$exe     = Join-Path $stage 'QuickNote.Cs.exe'

if (-not (Test-Path $exe)) { throw "缺 stage 包：$stage（先跑 package.ps1 -Version $Version）" }
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }

$verLine = (& $exe --version 2>&1 | Select-Object -Last 1)
if ($verLine -match '(\d+\.\d+\.\d+\.\d+)') { $appVer = $Matches[1] }
else { throw "读不到 exe 版本：$verLine" }

$iscc = @($env:ISCC, 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe', 'C:\Program Files\Inno Setup 6\ISCC.exe') |
  Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) {
  $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
  if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) { throw '缺 ISCC.exe（Inno Setup 6）：先 choco install innosetup -y' }

$iss = Join-Path $PSScriptRoot 'QuickNote.iss'
Write-Output "== 1. 编译安装器（Inno Setup：$iscc）=="
& $iscc "/DStageDir=$stage" "/DAppVersion=$appVer" "/DSetupOutDir=$outDir" "/DSetupName=QuickNote-Setup-v$Version" $iss 2>&1 |
  Select-Object -Last 5
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $setup)) { throw "ISCC 失败（exit=$LASTEXITCODE）" }
Write-Output ("  {0}  {1:N2} MB" -f (Split-Path $setup -Leaf), ((Get-Item $setup).Length / 1MB))

Write-Output "== 2. 静默安装 / 卸载 自验（装到临时目录，不碰真实用户目录）=="
$testDir = Join-Path $env:TEMP ('qn-setup-test-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$log     = Join-Path $env:TEMP 'qn-setup-install.log'
$p = Start-Process -FilePath $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', "/DIR=$testDir", "/LOG=$log" -PassThru -Wait
if ($p.ExitCode -ne 0) { throw "静默安装失败 exit=$($p.ExitCode)" }
$installedExe = Join-Path $testDir 'QuickNote.Cs.exe'
$hasExe = Test-Path $installedExe
$installedVer = if ($hasExe) { (& $installedExe --version 2>&1 | Select-Object -Last 1) } else { '' }
$crit = @('Everything64.dll', 'getsel-ahk.exe', 'getsel.ahk', 'LocalCal.dll', 'card3-panel\panel.html', 'data\preview-runtime\mermaid.min.js', 'data\preview-themes')
$missing = @()
foreach ($c in $crit) { if (-not (Test-Path (Join-Path $testDir $c))) { $missing += $c } }
$ok = $hasExe -and ($installedVer -match [Regex]::Escape($appVer)) -and ($missing.Count -eq 0)
Write-Output ("  安装后 exe={0} 版本={1} 缺件={2}" -f $hasExe, $installedVer, ($missing -join ','))
if (-not $ok) { throw '安装器自验失败（缺件或版本不符）' }

$uninst = Join-Path $testDir 'unins000.exe'
if (Test-Path $uninst) {
  $pu = Start-Process -FilePath $uninst -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru -Wait
  Write-Output "  卸载 exit=$($pu.ExitCode)；残留目录=$(Test-Path $testDir)"
}
Get-Process -Name QuickNote.Cs -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$testDir*" } | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1
if (Test-Path $testDir) { Remove-Item $testDir -Recurse -Force -ErrorAction SilentlyContinue }
Write-Output ("  {0}" -f (Join-Path (Split-Path $setup -Parent) (Split-Path $setup -Leaf)))
