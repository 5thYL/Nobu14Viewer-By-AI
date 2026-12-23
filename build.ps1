<#
.SYNOPSIS
  构建 Nobu14Viewer，跑离线自测；可选截图 / 压测 / 在线自测 / 发布。

.EXAMPLE
  .\build.ps1             # 构建 + 离线自测（测试快照 + 存档副本，原件不动），十秒左右
  .\build.ps1 -Full       # 自动规划的穷举验证跑全部城（改了规划算法时用）
  .\build.ps1 -Release    # 再发布到 release\：先正常关掉正在运行的 release 版，复制，再启动新版
  .\build.ps1 -Shots      # 再把各页面截图到 out\shots\；-Only 08,11 只拍名字以这些开头的
  .\build.ps1 -Perf       # 再跑帧预算压测，报告 out\perf.txt；-Only 地图 只量画地图
  .\build.ps1 -Live       # 再连正在运行的游戏只读自测，导出 out\live_snapshot.json 并读回核对
#>
param([switch]$Release, [switch]$Shots, [switch]$Perf, [switch]$Live, [switch]$SkipTest, [switch]$Full, [string]$Only)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$exe = Join-Path $root 'src\Nobu14Viewer\bin\Release\Nobu14Viewer.exe'
$snapshot = Join-Path $root 'testdata\game_snapshot.json'
$fixture = Join-Path $root 'testdata\nobu14viewer_userdata.json'
$out = Join-Path $root 'out'
New-Item -ItemType Directory -Force $out | Out-Null

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
if (-not (Test-Path $dotnet)) { throw '找不到 dotnet：请安装 .NET SDK 8 或更新版本（只用于编译，运行只需 Windows 自带的 .NET Framework 4.8）' }

Write-Host '== 构建' -ForegroundColor Cyan
& $dotnet build (Join-Path $root 'src\Nobu14Viewer\Nobu14Viewer.csproj') -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw '构建失败' }

$pick = if ($Only) { @('--only', $Only) } else { @() }; $deep = if ($Full) { @('--full') } else { @() }
# 自检在单独的 Windows 桌面里跑，看不见、不抢键盘（App.Backstage）。
# 无头跑一次程序：用存档夹具的副本（原件不动），等它自己退出。$report = 这次要写的报告：先把旧的改名成 *.last.txt，
# 免得程序中途崩了、没写新报告时还读到上一次的结果
function Invoke-App([string]$name, [string[]]$appArgs, [string]$report, [int]$timeoutSec = 180) {
    $ud = Join-Path $out "$name`_userdata.json"
    Copy-Item $fixture $ud -Force
    if (Test-Path $report -PathType Leaf) { Move-Item $report ($report -replace '\.txt$', '.last.txt') -Force }   # 这轮被打断了，上一份还看得到
    Remove-Item $report, (Join-Path $out "$name`_userdata.savepoint.json"), (Join-Path $out "$name`_userdata.undo.json") -Recurse -Force -ErrorAction SilentlyContinue
    $p = Start-Process $exe -ArgumentList (@('--userdata', $ud) + $appArgs) -PassThru
    if (-not $p.WaitForExit($timeoutSec * 1000)) { Stop-Process -Id $p.Id -Force; throw "超时：$($appArgs -join ' ')" }
    if ($p.ExitCode -ne 0 -or -not (Test-Path $report)) { throw "程序异常退出（退出码 $($p.ExitCode)），没写出 $report" }
}
# 报告第一行是「通过 N　失败 M」：打印失败项，有失败就停
function Assert-Report([string]$report) {
    $lines = Get-Content $report -Encoding UTF8
    $lines | Where-Object { $_ -notmatch '^PASS' } | ForEach-Object { Write-Host $_ }
    if ($lines[0] -notmatch '失败 0') { throw "有失败项：$report" }
}

if (-not $SkipTest) {
    Write-Host '== 离线自测' -ForegroundColor Cyan
    Invoke-App 'selftest' (@('--snapshot', $snapshot, '--selftest', (Join-Path $out 'selftest.txt')) + $deep) (Join-Path $out 'selftest.txt')
    Assert-Report (Join-Path $out 'selftest.txt')
}
if ($Shots) {
    Write-Host '== 截图' -ForegroundColor Cyan
    Invoke-App 'shots' (@('--snapshot', $snapshot, '--shot', (Join-Path $out 'shots')) + $pick) (Join-Path $out 'shots')
    Get-Content (Join-Path $out 'shots\status.txt') -Encoding UTF8 -TotalCount 1
}
if ($Perf) {
    Write-Host '== 压测' -ForegroundColor Cyan
    Invoke-App 'perf' (@('--snapshot', $snapshot, '--perf', (Join-Path $out 'perf.txt')) + $pick) (Join-Path $out 'perf.txt') 300
    Get-Content (Join-Path $out 'perf.txt') -Encoding UTF8 | ForEach-Object { Write-Host $_ }
}
if ($Live) {
    Write-Host '== 在线自测（只读游戏内存）' -ForegroundColor Cyan
    Invoke-App 'live' @('--livetest', (Join-Path $out 'live.txt')) (Join-Path $out 'live.txt')
    Assert-Report (Join-Path $out 'live.txt')
}

if ($Release) {
    Write-Host '== 发布到 release\' -ForegroundColor Cyan
    $rel = Join-Path $root 'release'
    $target = Join-Path $rel 'Nobu14Viewer.exe'
    New-Item -ItemType Directory -Force $rel | Out-Null
    # 正常关掉正在运行的 release 版（和点关闭按钮一样，不强杀）
    foreach ($p in Get-Process Nobu14Viewer -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $target }) {
        # 有改动时关窗口会先问「保存 / 重置 / 下次继续」；换新版不问，发这个消息 = 「下次继续」（旧版不认得，就照常关）
        Add-Type -Namespace Nobu14 -Name Win -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string n); [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr a, IntPtr b);' -ErrorAction SilentlyContinue
        [void][Nobu14.Win]::PostMessage($p.MainWindowHandle, [Nobu14.Win]::RegisterWindowMessage('Nobu14Viewer.QuietClose'), [IntPtr]::Zero, [IntPtr]::Zero)
        if (-not $p.WaitForExit(3000)) { [void]$p.CloseMainWindow() }
        if (-not $p.WaitForExit(8000)) { throw "release 版（PID $($p.Id)）没有退出，可能开着对话框：处理完再发布" }
    }
    Copy-Item $exe $target -Force
    Copy-Item (Join-Path $root 'docs\使用说明.txt') (Join-Path $rel '使用说明.txt') -Force
    Copy-Item $snapshot (Join-Path $rel '示例快照-game_snapshot.json') -Force
    Start-Process $target -WorkingDirectory $rel
    Write-Host "已发布并启动（sha256 $((Get-FileHash $target).Hash.Substring(0, 12))…）"
}
Write-Host '完成' -ForegroundColor Green
