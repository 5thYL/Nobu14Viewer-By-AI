<#
.SYNOPSIS
  从旧版 NobuViewer 迁到 Nobu14Viewer：复制用户数据，再清理旧版留在系统里的目录。

.DESCRIPTION
  1. 在这些位置找旧版用户数据 nobu_userdata.json，取最新修改的那份：
       <OldRoot>\release\        旧版 exe 旁边
       <OldRoot>\                旧版仓库根
       <OldRoot>\viewer\         旧版 Python 界面
       %USERPROFILE%\.nobuviewer\  旧版写不了 exe 目录时的备用位置
       桌面\NobuViewer\           桌面上的数据副本
  2. 复制到新版 exe 旁边：<NewRoot>\release\nobu14viewer_userdata.json，并核对内容一致。
     新位置已经有数据时不覆盖（加 -Force 才覆盖）。
  3. 删除旧版留下的两个目录：
       %LOCALAPPDATA%\NobuViewer   （窗口位置记忆）
       %USERPROFILE%\.nobuviewer   （备用用户数据目录）
     只在新位置的数据就绪后才删。
  旧项目目录 <OldRoot> 和 桌面\NobuViewer 不会被删，只在最后列出来，要不要删由你自己决定。

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\migrate-from-old-version.ps1 -DryRun
  先看一遍会做什么（什么都不改）。
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\migrate-from-old-version.ps1
  真正执行。
#>
[CmdletBinding()]
param(
    [string]$NewRoot = 'C:\Claude\Nobu14Viewer-By-AI',
    [string]$OldRoot = 'C:\Claude\NobuViewer',
    [switch]$DryRun,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$OldName = 'nobu_userdata.json'
$NewName = 'nobu14viewer_userdata.json'
$desktop = [Environment]::GetFolderPath('Desktop')
$oldFallback = Join-Path $env:USERPROFILE '.nobuviewer'
$oldLocal = Join-Path $env:LOCALAPPDATA 'NobuViewer'
$desktopCopy = Join-Path $desktop 'NobuViewer'

function Say([string]$tag, [string]$msg) {
    $prefix = if ($DryRun) { '[演练] ' } else { '' }
    Write-Host ("{0}{1,-6} {2}" -f $prefix, $tag, $msg)
}

# ---- 1. 找旧数据 ----
$candidates = @(
    (Join-Path $OldRoot "release\$OldName"),
    (Join-Path $OldRoot $OldName),
    (Join-Path $OldRoot "viewer\$OldName"),
    (Join-Path $oldFallback $OldName),
    (Join-Path $desktopCopy $OldName)
)
$found = @()
foreach ($c in $candidates) {
    if (Test-Path -LiteralPath $c -PathType Leaf) {
        $item = Get-Item -LiteralPath $c
        $found += $item
        Say '找到' ("{0}  （{1:yyyy-MM-dd HH:mm:ss}，{2} 字节）" -f $item.FullName, $item.LastWriteTime, $item.Length)
    } else {
        Say '跳过' "$c（不存在）"
    }
}

# ---- 2. 复制到新位置 ----
$destDir = Join-Path $NewRoot 'release'
$dest = Join-Path $destDir $NewName
$dataReady = $false

if (Test-Path -LiteralPath $dest -PathType Leaf) {
    if (-not $Force) {
        Say '保留' "$dest 已经存在，不覆盖（要覆盖请加 -Force）"
        $dataReady = $true
    }
}

if (-not $dataReady) {
    if ($found.Count -eq 0) {
        Say '提示' '没有找到旧版用户数据，不复制。'
    } else {
        $src = $found | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        Say '复制' "$($src.FullName) -> $dest"
        if (-not $DryRun) {
            if (-not (Test-Path -LiteralPath $destDir)) { New-Item -ItemType Directory -Path $destDir | Out-Null }
            Copy-Item -LiteralPath $src.FullName -Destination $dest -Force
            $h1 = (Get-FileHash -LiteralPath $src.FullName).Hash
            $h2 = (Get-FileHash -LiteralPath $dest).Hash
            if ($h1 -ne $h2) { throw "复制后内容不一致，已停止，没有删除任何东西：$dest" }
            Say '核对' '内容一致'
        }
        $dataReady = $true
    }
}

# ---- 3. 清理旧版目录 ----
$fallbackHasData = Test-Path -LiteralPath (Join-Path $oldFallback $OldName) -PathType Leaf
foreach ($dir in @($oldLocal, $oldFallback)) {
    if (-not (Test-Path -LiteralPath $dir)) { Say '跳过' "$dir（不存在）"; continue }
    if ($dir -eq $oldFallback -and $fallbackHasData -and -not $dataReady) {
        Say '保留' "$dir 里有用户数据，但新位置还没有数据，先不删"
        continue
    }
    Get-ChildItem -LiteralPath $dir -Recurse -Force | ForEach-Object { Say '删除' $_.FullName }
    Say '删除' $dir
    if (-not $DryRun) { Remove-Item -LiteralPath $dir -Recurse -Force }
}

# ---- 4. 只列出、不删除 ----
Write-Host ''
Write-Host '下面这些没有动，确认不再需要后可以自己手动删除：'
foreach ($p in @($OldRoot, $desktopCopy)) {
    if (Test-Path -LiteralPath $p) { Write-Host "  $p" } else { Write-Host "  $p（不存在）" }
}
if ($DryRun) { Write-Host ''; Write-Host '这是演练，什么都没改。去掉 -DryRun 再运行一次才会真正执行。' }
