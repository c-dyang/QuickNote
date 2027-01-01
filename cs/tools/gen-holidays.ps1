# ============================================================================
# gen-holidays.ps1 — 生成 QuickNote 面板用的法定节假日/调休表（Assets\holidays.json）
#
# 定位：一年跑一次的「取数 + 三源交叉校验」入口。数据随包内嵌（csproj 的 Resource），
#       不进 data\（stage-repo 排除 data，放那儿既进不了 GitHub 也进不了 zip）。
#
# 三源（全部公网，禁写内网地址 —— package.ps1 的敏感扫描会拦 192.168.99.13 等）：
#   1. holiday-cn  https://cdn.jsdelivr.net/gh/NateScarlet/holiday-cn@master/<年>.json
#      → 主源：days[]{name,date,isOffDay} + papers[]（官方 gov.cn 链接）
#   2. chinese-days https://cdn.jsdelivr.net/npm/chinese-days/dist/years/<年>.json
#      → 校验源：holidays{} / workdays{} 两段
#   3. timor.tech   https://timor.tech/api/holiday/year/<年>
#      → 校验源：holiday=true/false + 补班 target
#
# 判据：三源的「休息日集合」「补班日集合」必须完全一致，否则**不写盘**并报差异。
#       错标的代价是不去上班/白跑一趟，宁可停下让人核官方原文。
#
# 用法：
#   .\gen-holidays.ps1                      # 生成 2025-2027 到 Assets\holidays.json
#   .\gen-holidays.ps1 -CheckOnly           # 只校验不写盘（看三源是否一致）
#   .\gen-holidays.ps1 -Years 2027,2028     # 指定年份（增量补一年用这个）
# ============================================================================
param(
  [int[]]$Years = @(2025, 2026, 2027),
  [string]$Out  = '',
  [switch]$CheckOnly
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

if ([string]::IsNullOrWhiteSpace($Out)) {
  $Out = Join-Path $PSScriptRoot '..\src\QuickNote.Cs\Assets\holidays.json'
  $Out = [IO.Path]::GetFullPath($Out)
}

function Get-Json([string]$url) {
  try { return Invoke-RestMethod -Uri $url -TimeoutSec 25 -UseBasicParsing }
  catch { throw "取数失败：$url`n  $($_.Exception.Message)" }
}

$days   = [ordered]@{}   # yyyyMMdd -> 1(休) / 2(班)
$names  = [ordered]@{}   # yyyyMMdd -> 节日名（仅休息日）
$papers = [ordered]@{}   # 年 -> 官方原文 URL
$sources = [System.Collections.Generic.List[string]]::new()
$problems = [System.Collections.Generic.List[string]]::new()

foreach ($y in $Years) {
  Write-Host "== $y =="
  $cn = Get-Json "https://cdn.jsdelivr.net/gh/NateScarlet/holiday-cn@master/$y.json"
  $cd = Get-Json "https://cdn.jsdelivr.net/npm/chinese-days/dist/years/$y.json"
  $tt = Get-Json "https://timor.tech/api/holiday/year/$y"

  $off  = @{}; $work = @{}; $nm = @{}
  foreach ($d in $cn.days) {
    $k = $d.date -replace '-', ''
    if ($d.isOffDay) { $off[$k] = 1; $nm[$k] = $d.name } else { $work[$k] = 1 }
  }
  $cdOff = @{}; $cdWork = @{}
  foreach ($p in $cd.holidays.PSObject.Properties) { $cdOff[($p.Name -replace '-', '')] = 1 }
  foreach ($p in $cd.workdays.PSObject.Properties) { $cdWork[($p.Name -replace '-', '')] = 1 }
  $ttOff = @{}; $ttWork = @{}
  foreach ($p in $tt.holiday.PSObject.Properties) {
    $k = $p.Value.date -replace '-', ''
    if ($p.Value.holiday) { $ttOff[$k] = 1 } else { $ttWork[$k] = 1 }
  }

  function Test-SameSet([string]$label, $a, $b, $c) {
    $union = @($a.Keys + $b.Keys + $c.Keys) | Sort-Object -Unique
    $bad = @()
    foreach ($k in $union) {
      $n = 0
      if ($a.ContainsKey($k)) { $n++ }
      if ($b.ContainsKey($k)) { $n++ }
      if ($c.ContainsKey($k)) { $n++ }
      if ($n -ne 3) { $bad += "$k(命中$n/3)" }
    }
    if ($bad.Count -gt 0) { $script:problems.Add("$y $label 三源不一致：$($bad -join ', ')"); return $false }
    Write-Host ("  {0,-6} {1,3} 条  三源一致" -f $label, $union.Count)
    return $true
  }

  $okOff  = Test-SameSet '休息日' $off  $cdOff  $ttOff
  $okWork = Test-SameSet '补班日' $work $cdWork $ttWork
  if (-not ($okOff -and $okWork)) { continue }

  foreach ($k in $off.Keys)  { $days[$k] = 1; if ($nm.ContainsKey($k)) { $names[$k] = $nm[$k] } }
  foreach ($k in $work.Keys) { $days[$k] = 2 }
  if ($cn.papers -and $cn.papers.Count -gt 0) { $papers["$y"] = $cn.papers[0] }
  $sources.Add("https://cdn.jsdelivr.net/gh/NateScarlet/holiday-cn@master/$y.json")
}

if ($problems.Count -gt 0) {
  Write-Host ""
  Write-Host "!! 三源不一致，拒绝写盘（人工核官方原文后再跑）：" -ForegroundColor Red
  $problems | ForEach-Object { Write-Host "   $_" -ForegroundColor Red }
  exit 2
}

$sortedDays  = [ordered]@{}
$sortedNames = [ordered]@{}
foreach ($k in ($days.Keys | Sort-Object))    { $sortedDays[$k]  = $days[$k] }
foreach ($k in ($names.Keys | Sort-Object))   { $sortedNames[$k] = $names[$k] }

$obj = [ordered]@{
  schema  = 1
  updated = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ssK')
  years   = $Years
  sources = $sources
  papers  = $papers
  days    = $sortedDays
  names   = $sortedNames
}

Write-Host ""
Write-Host ("休息日 {0} 条 / 补班 {1} 条 / 名称 {2} 条" -f `
  ($sortedDays.Values | Where-Object { $_ -eq 1 }).Count, `
  ($sortedDays.Values | Where-Object { $_ -eq 2 }).Count, `
  $sortedNames.Count)

if ($CheckOnly) { Write-Host "(-CheckOnly：不写盘)"; exit 0 }

$dir = Split-Path $Out -Parent
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
$json = $obj | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText($Out, $json, (New-Object Text.UTF8Encoding($false)))
Write-Host ("已写入 {0}  ({1:N1} KB)" -f $Out, ((Get-Item $Out).Length / 1KB))
