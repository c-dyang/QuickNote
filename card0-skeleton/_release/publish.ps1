param(
  [string]$Version = '3.0.0',
  [switch]$Publish,          # 不带这个开关 = 只演练（clone/拷贝/列 status，不 commit、不 push、不发 release）
  [string]$WorkDir = "$env:TEMP\qn-publish"
)

$ErrorActionPreference = 'Continue'
$repoUrl = 'https://github.com/c-dyang/QuickNote'
$csSrc   = 'C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\card0-skeleton\_release\repo\cs'
$notes   = 'C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\card0-skeleton\_release\RELEASE-NOTES-v3.0.0.md'
$zip     = "C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\card0-skeleton\_release\out\QuickNote-v$Version-win64.zip"
$setup   = "C:\Users\HTPC\WorkBuddy\Claw\claw-tools\quicknote-cs\card0-skeleton\_release\out\QuickNote-Setup-v$Version.exe"
$tag     = "v$Version"

function Step([string]$t) { Write-Host ""; Write-Host "== $t ==" }

Step "0. 前置检查"
foreach ($f in @($notes, $zip, $setup)) {
  if (-not (Test-Path $f)) { throw "缺文件：$f" }
  Write-Host ("  OK {0}  {1:N2} MB" -f (Split-Path $f -Leaf), ((Get-Item $f).Length / 1MB))
}
if (-not (Test-Path $csSrc)) { throw "缺源码树：$csSrc（先跑 stage-repo.ps1）" }
Write-Host ("  源码树 {0} 文件 / {1:N2} MB" -f (Get-ChildItem $csSrc -Recurse -File | Measure-Object).Count,
  ((Get-ChildItem $csSrc -Recurse -File | Measure-Object Length -Sum).Sum / 1MB))
$mode = if ($Publish) { 'PUBLISH（真的会 push + 发 release）' } else { 'DRY-RUN（不动远端）' }
Write-Host "  模式：$mode"

Step "1. 克隆仓库到临时目录"
if (Test-Path $WorkDir) {
  # 超长路径安全清理
  $empty = Join-Path $env:TEMP ('qn-e-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
  New-Item -ItemType Directory -Force -Path $empty | Out-Null
  robocopy $empty $WorkDir /MIR /NFL /NDL /NJH /NJS /NP /R:0 /W:0 | Out-Null
  Remove-Item $empty -Recurse -Force -ErrorAction SilentlyContinue
  if (Test-Path $WorkDir) { cmd /c "rmdir /S /Q `"$WorkDir`"" | Out-Null }
}
git clone --depth 1 $repoUrl $WorkDir 2>&1 | Select-Object -Last 2
if (-not (Test-Path (Join-Path $WorkDir '.git'))) { throw "clone 失败：$WorkDir 没有 .git" }
Write-Host ("  HEAD = " + (git -C $WorkDir log --oneline -1 2>&1))

Step "2. 放入 cs/ 源码树"
$csDst = Join-Path $WorkDir 'cs'
if (Test-Path $csDst) { Remove-Item $csDst -Recurse -Force }
robocopy $csSrc $csDst /E /NFL /NDL /NJH /NJS /NP | Out-Null
Write-Host ("  cs/ = {0} 文件" -f (Get-ChildItem $csDst -Recurse -File | Measure-Object).Count)

Step "3. 凭据/禁品复查（推之前最后一道）"
$badPatterns = @('Cq19960117', 'CQ199601170015', 'driveto')
$leak = 0
foreach ($p in $badPatterns) {
  Get-ChildItem $csDst -Recurse -File | Where-Object { $_.Length -lt 5MB -and $_.Extension -in @('.cs','.md','.txt','.json','.xml','.config','.html','.xaml','.csproj','.ps1','.cmd','.sln') } | ForEach-Object {
    if (Select-String -Path $_.FullName -Pattern ([Regex]::Escape($p)) -SimpleMatch -Quiet -ErrorAction SilentlyContinue) { $leak++ }
  }
}
if ($leak -gt 0) { throw "cs/ 里仍有 $leak 处凭据，停止发布" }
Write-Host "  OK：0 处凭据"
$junk = Get-ChildItem $csDst -Recurse -File | Where-Object { $_.FullName -match '\\(bin|obj)\\' -or $_.Extension -in @('.exe','.pdb','.zip','.7z') }
if (($junk | Measure-Object).Count -gt 0) { throw "cs/ 里混入了二进制/构建产物，停止发布" }
Write-Host "  OK：无二进制/构建产物"

Step "4. git status（这是将要提交的差异）"
git -C $WorkDir add -A
$status = git -C $WorkDir status --porcelain
$files = ($status | Measure-Object).Count
Write-Host "  变更文件数 = $files"
$status | Select-Object -First 12 | ForEach-Object { Write-Host "    $_" }
if ($files -gt 12) { Write-Host "    …（其余 $($files - 12) 个省略）" }

if (-not $Publish) {
  Step "DRY-RUN 结束"
  Write-Host "  临时克隆保留在：$WorkDir（可自行检查）"
  Write-Host "  真正发布：加 -Publish 重跑（会 commit + push main + tag $tag + gh release create 并上传两个附件）"
  exit 0
}

Step "5. commit + push"
git -C $WorkDir -c user.name='c-dyang' -c user.email='c-dyang@users.noreply.github.com' `
  commit -m "cs: QuickNote C# 重写版 v$Version 源码（WPF/net48，含卡片验收记录）" 2>&1 | Select-Object -Last 3
if ($LASTEXITCODE -ne 0) { throw "git commit 失败（exit=$LASTEXITCODE）" }
git -C $WorkDir push origin HEAD:main 2>&1 | Select-Object -Last 3
if ($LASTEXITCODE -ne 0) { throw "git push 失败（exit=$LASTEXITCODE）" }

Step "6. tag + release"
git -C $WorkDir tag -a $tag -m "QuickNote $tag（C# 重写）" 2>&1 | Select-Object -Last 2
git -C $WorkDir push origin $tag 2>&1 | Select-Object -Last 2
gh release create $tag --repo c-dyang/QuickNote --title "QuickNote $tag（C# 重写）" --notes-file $notes $zip $setup 2>&1 | Select-Object -Last 3

Step "7. 结果"
gh release view $tag --repo c-dyang/QuickNote --json tagName,name,url,assets 2>&1
Write-Host "仓库里的 cs/：" (gh api repos/c-dyang/QuickNote/contents/cs --jq '.[].name' 2>&1 | Select-Object -First 8)
