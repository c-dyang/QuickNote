param(
  [switch]$SkipBuildCheck
)

$ErrorActionPreference = 'Stop'
$qp   = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
# 卡F1：源码树快照与发布产物统一输出到仓外（%TEMP%\qn-release），不落源码树。
$rel  = Join-Path $env:TEMP 'qn-release'
$cs   = Join-Path $rel 'repo\cs'
$dirs = @('src', 'tests', 'tools', 'docs', 'handoff')
# 卡F1：LocalCal 的 Directory.Build.props 用 refs 里的预构建 DLL（FileStore/CalDavService/CalDAVNet），
# 不带上它，从零构建会红。refs 只有 6 个 DLL，没有配置/缓存。
$refsDir = 'refs'
# ★ 必须排除 _cb_out：开发过程物不进公开源码快照。
$xd = @('bin', 'obj', 'data', '.vs', 'node_modules', '_cb_out')
$xf = @('*.bak-*', '*.user', '*.suo')

function Write-Step([string]$t) { Write-Host ""; Write-Host "== $t ==" }

Write-Step "1. 清空目标（超长路径安全）"
if (Test-Path $cs) {
  $empty = Join-Path $env:TEMP ('qn-empty-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
  New-Item -ItemType Directory -Force -Path $empty | Out-Null
  robocopy $empty $cs /MIR /NFL /NDL /NJH /NJS /NP /R:0 /W:0 | Out-Null
  Remove-Item $empty -Recurse -Force -ErrorAction SilentlyContinue
  if (Test-Path $cs) { cmd /c "rmdir /S /Q `"$cs`"" | Out-Null }
  if (Test-Path $cs) { throw "无法清空 $cs" }
}
New-Item -ItemType Directory -Force -Path $cs | Out-Null
Write-Host "  已清空"

Write-Step "2. 收录源码"
foreach ($d in $dirs) {
  $src = Join-Path $qp $d
  if (-not (Test-Path $src)) { Write-Host "  跳过（不存在）$d"; continue }
  robocopy $src (Join-Path $cs $d) /E /XD @xd /XF @xf /NFL /NDL /NJH /NJS /NP | Out-Null
  Write-Host ("  {0,-14} {1,5} 文件" -f $d, (Get-ChildItem (Join-Path $cs $d) -Recurse -File | Measure-Object).Count)
}
if (Test-Path (Join-Path $qp $refsDir)) {
  robocopy (Join-Path $qp $refsDir) (Join-Path $cs $refsDir) /E /NFL /NDL /NJH /NJS /NP | Out-Null
  Write-Host ("  {0,-14} {1,5} 文件" -f $refsDir, (Get-ChildItem (Join-Path $cs $refsDir) -Recurse -File | Measure-Object).Count)
} else { throw "缺 $refsDir（LocalCal 的预构建 DLL 引用）" }

Write-Step "2b. Mermaid 运行时随仓（卡AE，data\ 默认被排除）"
# 公开源码树从零构建时，csproj 的 <Content Include="data\preview-runtime\mermaid.min.js"> 必须找得到文件；
# 同时构建产物 --batch-x 的 preview-mermaid / preview-mermaid-error 断言依赖这份运行时。
$mrSrc = Join-Path $qp 'src\QuickNote.Cs\data\preview-runtime\mermaid.min.js'
if (-not (Test-Path $mrSrc)) { throw "缺 Mermaid 运行时：$mrSrc" }
$mrDst = Join-Path $cs 'src\QuickNote.Cs\data\preview-runtime\mermaid.min.js'
New-Item -ItemType Directory -Force -Path (Split-Path $mrDst -Parent) | Out-Null
Copy-Item $mrSrc $mrDst -Force
Write-Host ("  随仓 Mermaid 运行时 mermaid.min.js（{0} B）" -f (Get-Item $mrDst).Length)

Write-Step "3. 根文档（README / LICENSE / .gitignore）"
# 卡F1：_cb_out 验收记录已从源码树清理，不再打包；源码树只保留正式工程结构。
foreach ($doc in @('README.md', 'LICENSE', '.gitignore')) {
  $docSrc = Join-Path $qp $doc
  if (Test-Path $docSrc) { Copy-Item $docSrc (Join-Path $cs $doc) -Force; Write-Host "  已拷 $doc" }
  else { Write-Host "  !! 缺 $docSrc" }
}

Write-Step "4. 脱敏（公网仓库不能带真实凭据）"
$map = @{
  'REDACTED-PWD'     = 'REDACTED-PWD'
  'REDACTED-PWD' = 'REDACTED-PWD'
  '192.168.99.13'   = '192.168.99.13'
  'Notes'     = 'Notes'
  'demo'        = 'demo'
  'example.com'     = 'example.com'
}
# 2027-01-01（卡F1 后 release 脚本随源码树进 tools/release）：.ps1/.cmd 也脱敏 ——
# 发布脚本里本身写着检查用的口令字面量/内网地址，公开仓库不能带。
$exts = @('.md','.txt','.html','.ps1','.cmd')   # .cs 等源码不动（自检把私有网段样本当输入用）
$changed = 0
Get-ChildItem $cs -Recurse -File | Where-Object { $_.Extension -in $exts -and $_.Length -lt 5MB } | ForEach-Object {
  $raw = [IO.File]::ReadAllText($_.FullName, [Text.Encoding]::UTF8)
  $new = $raw
  foreach ($k in $map.Keys) { $new = $new.Replace($k, $map[$k]) }
  if ($new -ne $raw) { [IO.File]::WriteAllText($_.FullName, $new, (New-Object Text.UTF8Encoding($false))); $changed++ }
}
Write-Host "  脱敏 $changed 个文件"

Write-Step "5. 校验"
$fails = 0
function Check([bool]$ok, [string]$what, [string]$detail) {
  Write-Host ("[{0}] {1}  {2}" -f ($(if($ok){'PASS'}else{'FAIL'})), $what, $detail)
  if (-not $ok) { $script:fails++ }
}
# 5.1 不含禁品
$bad = Get-ChildItem $cs -Recurse -File | Where-Object {
  $_.FullName -match '\\(bin|obj)\\' -or $_.Name -like '*.bak-*' -or $_.Name -eq 'quicknote_config.json' -or
  $_.Extension -in @('.pdb', '.7z', '.zip', '.exe', '.lnk')
}
Check (($bad | Measure-Object).Count -eq 0) '无 bin/obj/bak/配置/二进制' (($bad | Select-Object -First 3 | ForEach-Object { $_.Name }) -join ',')
# 5.2 不含凭据
$srcExts = @('.cs','.xaml','.csproj','.json','.config','.ps1','.cmd','.sln')
$srcLeak = 0
foreach ($pwdKey in @('REDACTED-PWD','REDACTED-PWD')) {
  Get-ChildItem $cs -Recurse -File | Where-Object { $_.Extension -in $srcExts } | ForEach-Object {
    if (Select-String -Path $_.FullName -Pattern ([Regex]::Escape($pwdKey)) -SimpleMatch -Quiet -ErrorAction SilentlyContinue) { $srcLeak++ }
  }
}
Check ($srcLeak -eq 0) '源码里没有口令字面量' ("命中=$srcLeak")
$hits = 0
foreach ($p in $map.Keys) {
  Get-ChildItem $cs -Recurse -File | Where-Object { $_.Extension -in $exts -and $_.Length -lt 5MB } | ForEach-Object {
    if (Select-String -Path $_.FullName -Pattern ([Regex]::Escape($p)) -SimpleMatch -Quiet -ErrorAction SilentlyContinue) { $hits++ }
  }
}
Check ($hits -eq 0) '无真实凭据残留' ("命中=$hits")
# 5.3 含最新修复（临时标签断言看 Item.Header）
$stale = Select-String -Path "$cs\src\QuickNote.Cs\SelfTestRunner.cs" -Pattern 'Item.Header as string' -Quiet -ErrorAction SilentlyContinue
Check $stale '含最新修复（临时标签断言）' ''
# 5.4 规模
$cnt = (Get-ChildItem $cs -Recurse -File | Measure-Object).Count
$mb  = [math]::Round(((Get-ChildItem $cs -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 2)
# 2027-01-01（卡F1 结构清理后）：源码树从「分卡目录」收成标准工程（src/tests/tools/docs/handoff/refs），
# 文件数从 ~380 降到 ~260（过程物不再进快照）；规模下限相应改 200，上限不动。
Check ($cnt -gt 200 -and $cnt -lt 900) '文件规模合理' "$cnt 文件 / $mb MB"
Check (Test-Path (Join-Path $cs 'README.md')) '含 README.md' ''

Write-Step "6. 从零构建校验（红字＝源码树不自包含）"
if (-not $SkipBuildCheck) {
  $proj = Join-Path $cs 'src\QuickNote.Cs\QuickNote.Cs.csproj'
  $log  = Join-Path $env:TEMP ('qn-build-' + [guid]::NewGuid().ToString('N').Substring(0, 6) + '.txt')
  cmd /c "dotnet build `"$proj`" -c Release -t:Rebuild > `"$log`" 2>&1"
  $code = $LASTEXITCODE
  $tail = Get-Content $log -Encoding utf8 | Select-Object -Last 4
  Check ($code -eq 0) 'cs/ 从零构建' ("exit=$code  " + ($tail -join ' / '))
  $exe = Join-Path $cs 'src\QuickNote.Cs\bin\Release\QuickNote.Cs.exe'
  if (Test-Path $exe) {
    $of = Join-Path $env:TEMP ('qn-bv-' + [guid]::NewGuid().ToString('N').Substring(0,6) + '.txt')
    cmd /c "`"$exe`" --version > `"$of`" 2>&1"
    Check ($LASTEXITCODE -eq 0) '构建产物 --version' ((Get-Content $of -Encoding utf8 | Select-Object -Last 1))
    # 注意：cs/ 是脱敏后的源码树，**没有** data\quicknote_config.json，也没有 NAS 凭据。
    # 所以这里只跑不依赖真实网络的批次（-x = 147）。batch-y/z 含 WebDAV 真机读写，
    # 在公开仓库的从零构建里必然 skip，不能拿它当构建成败判据。
    cmd /c "`"$exe`" --selftest --ui --batch-x > `"$of`" 2>&1"
    Check ($LASTEXITCODE -eq 0) '构建产物 --batch-x' ((Get-Content $of -Encoding utf8 | Where-Object { $_ -match 'SELFTEST' } | Select-Object -Last 1))
    Remove-Item $of -Force -ErrorAction SilentlyContinue
  }
  # 构建产生的 bin/obj 必须清掉，别混进仓库
  Get-ChildItem $cs -Recurse -Directory | Where-Object { $_.Name -in @('bin', 'obj') } | ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
  Remove-Item $log -Force -ErrorAction SilentlyContinue
  Check ((Get-ChildItem $cs -Recurse -File | Where-Object { $_.FullName -match '\\(bin|obj)\\' } | Measure-Object).Count -eq 0) '构建后已清掉 bin/obj' ''
}

Write-Host ""
Write-Host ("TOTAL " + $(if ($script:fails -eq 0) { 'PASS（0 失败）' } else { "FAIL（$($script:fails) 项）" }))
Write-Host "输出目录：$cs"
