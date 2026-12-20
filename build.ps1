<#
.SYNOPSIS
  构建 Nobu14Viewer（WPF），跑自测，可选发布到 release\。

.EXAMPLE
  .\build.ps1                 # 构建 + 自测
  .\build.ps1 -Release        # 构建 + 自测 + 复制 exe / 使用说明 / 示例快照到 release\
  .\build.ps1 -Shots          # 额外把各页面截图到 out\shots\（用快照，不写存档）
  .\build.ps1 -Live           # 额外连正在运行的游戏做只读自测（需已载入进度）
#>
param(
    [switch]$Release,
    [switch]$SkipTest,
    [switch]$Shots,
    [switch]$Live
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'src\Nobu14Viewer\Nobu14Viewer.csproj'
$exe = Join-Path $root 'src\Nobu14Viewer\bin\Release\Nobu14Viewer.exe'
$snapshot = Join-Path $root 'viewer\data\game_snapshot.json'
$fixture = Join-Path $root 'testdata\nobu14viewer_userdata.legacy.json'
$out = Join-Path $root 'out'

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
if (-not (Test-Path $dotnet)) { throw '找不到 dotnet：请安装 .NET SDK 8 或更新版本（只用于编译，运行只需 Windows 自带的 .NET Framework 4.8）' }

Write-Host '== 构建' -ForegroundColor Cyan
& $dotnet build $proj -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw '构建失败' }

function Invoke-App([string[]]$appArgs, [int]$timeoutSec = 120) {
    $p = Start-Process $exe -ArgumentList $appArgs -PassThru
    if (-not $p.WaitForExit($timeoutSec * 1000)) { Stop-Process -Id $p.Id -Force; throw "超时：$($appArgs -join ' ')" }
    return $p.ExitCode
}

function Assert-Report([string]$report) {
    $lines = Get-Content $report -Encoding UTF8
    $lines | Where-Object { $_ -notmatch '^PASS' } | ForEach-Object { Write-Host $_ }
    if ($lines[0] -notmatch '失败 0') { throw "自测有失败项：$report" }
}

New-Item -ItemType Directory -Force $out | Out-Null
if (-not $SkipTest) {
    Write-Host '== 自测（离线快照 + 旧格式存档副本，原件不动）' -ForegroundColor Cyan
    $ud = Join-Path $out 'selftest_userdata.json'
    Copy-Item $fixture $ud -Force
    $report = Join-Path $out 'selftest.txt'
    Invoke-App @('--snapshot', $snapshot, '--userdata', $ud, '--selftest', $report) | Out-Null
    Assert-Report $report
}

$pyExe = (Get-Command python -ErrorAction SilentlyContinue).Source
if (-not $SkipTest -and $pyExe) {
    Write-Host '== 偏移核对（Python 采集端 vs LiveGame.cs）' -ForegroundColor Cyan
    & $pyExe -I (Join-Path $root 'tools\check_offsets.py')
    if ($LASTEXITCODE -ne 0) { throw '两套采集实现的内存偏移不一致（见上）' }
}

if ($Live) {
    Write-Host '== 在线自测（只读游戏内存）' -ForegroundColor Cyan
    $ud = Join-Path $out 'live_userdata.json'
    Copy-Item $fixture $ud -Force
    $report = Join-Path $out 'live.txt'
    Invoke-App @('--userdata', $ud, '--livetest', $report) | Out-Null
    Get-Content $report -Encoding UTF8 | ForEach-Object { Write-Host $_ }
    if ((Get-Content $report -Encoding UTF8 -TotalCount 1) -notmatch '失败 0') { throw "在线自测有失败项：$report" }
    $py = (Get-Command python -ErrorAction SilentlyContinue).Source
    if ($py) {
        Write-Host '== 与 Python 采集端逐字段对比' -ForegroundColor Cyan
        & $py -I (Join-Path $root 'viewer\tools\export_game_snapshot.py') (Join-Path $out 'live_py.json') | Out-Null
        & $py -I (Join-Path $root 'tools\compare_live.py') (Join-Path $out 'live_dump.json') (Join-Path $out 'live_py.json')
        if ($LASTEXITCODE -ne 0) { throw 'WPF 与 Python 采集端读到的数据不一致（见上）' }
    }
    else { Write-Host '没有 python：跳过与 Python 采集端的对比' -ForegroundColor Yellow }
}

if ($Shots) {
    Write-Host '== 截图' -ForegroundColor Cyan
    $ud = Join-Path $out 'shots_userdata.json'
    Copy-Item $fixture $ud -Force
    $dir = Join-Path $out 'shots'
    Invoke-App @('--snapshot', $snapshot, '--userdata', $ud, '--shot', $dir) | Out-Null
    Get-Content (Join-Path $dir 'status.txt') -Encoding UTF8 -TotalCount 1
}

if ($Release) {
    Write-Host '== 发布到 release\' -ForegroundColor Cyan
    $rel = Join-Path $root 'release'
    New-Item -ItemType Directory -Force $rel | Out-Null
    try { Copy-Item $exe (Join-Path $rel 'Nobu14Viewer.exe') -Force }
    catch { throw 'release\Nobu14Viewer.exe 正在运行，先关掉再发布' }
    Copy-Item (Join-Path $root 'docs\使用说明.txt') (Join-Path $rel '使用说明.txt') -Force
    Copy-Item $snapshot (Join-Path $rel '示例快照-game_snapshot.json') -Force
    $h = (Get-FileHash (Join-Path $rel 'Nobu14Viewer.exe')).Hash.Substring(0, 12)
    Write-Host "已发布 Nobu14Viewer.exe（sha256 $h…）"
}
Write-Host '完成' -ForegroundColor Green
