<#
.SYNOPSIS
  用程序里的 AppIcon 画法（MainWindow.cs，窗口 / 任务栏图标和左上角徽标同一份）生成 exe 图标 src\Nobu14Viewer\app.ico。

.DESCRIPTION
  图形只在 AppIcon.Create() 里画一份：这个脚本加载编译好的 Nobu14Viewer.exe，取出那张矢量图（32×32 坐标），
  按 16 / 20 / 24 / 32 / 40 / 48 / 64 / 128 / 256 各渲染一张 PNG，打包成 .ico。
  改了 AppIcon 的画法以后：先 .\build.ps1 -SkipTest 编译，再跑本脚本，再编译一次（exe 才带上新图标）。

.EXAMPLE
  .\tools\make-icon.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'src\Nobu14Viewer\bin\Release\Nobu14Viewer.exe'
$ico = Join-Path $root 'src\Nobu14Viewer\app.ico'
if (-not (Test-Path $exe)) { throw "先编译：.\build.ps1 -SkipTest（找不到 $exe）" }
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw '要在 STA 线程里跑（Windows PowerShell 5.1 默认就是）' }

Add-Type -AssemblyName PresentationCore, WindowsBase
# 读进内存再加载：不锁住 exe，之后还能重新编译
$asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
$img = $asm.GetType('Nobu14Viewer.AppIcon', $true).GetMethod('Create').Invoke($null, $null)
$drawing = $img.Drawing   # 32×32 坐标系里的矢量图

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $dv = New-Object System.Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform ($s / 32.0), ($s / 32.0)))
    $dc.DrawDrawing($drawing)
    $dc.Close()
    $rtb = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $s, $s, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $rtb.Render($dv)
    $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($rtb))
    $ms = New-Object IO.MemoryStream
    $enc.Save($ms)
    , $ms.ToArray()
}

# .ico：6 字节文件头 + 每张 16 字节目录项 + 各张 PNG（Vista 起各尺寸都可以直接放 PNG）
$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256))   # 256 记作 0
    $w.Write([byte]0); $w.Write([byte]0)                      # 调色板数、保留
    $w.Write([uint16]1); $w.Write([uint16]32)                 # 平面数、位深
    $w.Write([uint32]$len); $w.Write([uint32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Flush()
[IO.File]::WriteAllBytes($ico, $out.ToArray())
Write-Host "已生成 $ico（$($sizes -join ' / ') px，$([math]::Round($out.Length / 1KB, 1)) KB）"
