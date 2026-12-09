<#
.SYNOPSIS
    Compiles IPLeak Desktop Guard into a single zero-dependency native Windows executable (~120 KB).
.DESCRIPTION
    Generates the embedded vector shield icon (assets/generated.ico) and invokes Windows' built-in
    C# compiler (csc.exe) with /optimize+ to produce dist/IPLeakWidget.exe.
#>
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

New-Item -ItemType Directory -Force -Path "$root\dist" | Out-Null
Add-Type -AssemblyName System.Drawing

# 1. Generate 64x64 anti-aliased PNG-embedded Windows .ico (Obsidian Tactical Shield)
$bmp = New-Object System.Drawing.Bitmap(64, 64)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([System.Drawing.Color]::Transparent)

$bgBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 10, 12, 16))
$borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 38, 46, 60), 2.5)
$g.FillEllipse($bgBrush, 3, 3, 58, 58)
$g.DrawEllipse($borderPen, 3, 3, 58, 58)

$pts = [System.Drawing.PointF[]]@(
    (New-Object System.Drawing.PointF(32, 12)),
    (New-Object System.Drawing.PointF(48, 18)),
    (New-Object System.Drawing.PointF(46, 36)),
    (New-Object System.Drawing.PointF(32, 51)),
    (New-Object System.Drawing.PointF(18, 36)),
    (New-Object System.Drawing.PointF(16, 18))
)
$shieldBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(42, 16, 185, 129))
$shieldPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 16, 185, 129), 2.8)
$g.FillPolygon($shieldBrush, $pts)
$g.DrawPolygon($shieldPen, $pts)

$checkPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 248, 250, 252), 3.0)
$checkPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$checkPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$checkPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
$checkPts = [System.Drawing.PointF[]]@(
    (New-Object System.Drawing.PointF(24, 31)),
    (New-Object System.Drawing.PointF(30, 37)),
    (New-Object System.Drawing.PointF(41, 25))
)
$g.DrawLines($checkPen, $checkPts)

$msPng = New-Object System.IO.MemoryStream
$bmp.Save($msPng, [System.Drawing.Imaging.ImageFormat]::Png)
$pngBytes = $msPng.ToArray()

$icoPath = Join-Path $root "dist\app.ico"
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]1)
$bw.Write([byte]64)
$bw.Write([byte]64)
$bw.Write([byte]0)
$bw.Write([byte]0)
$bw.Write([uint16]1)
$bw.Write([uint16]32)
$bw.Write([uint32]$pngBytes.Length)
$bw.Write([uint32]22)
$bw.Write($pngBytes)
$bw.Flush()
$fs.Close()
$g.Dispose()
$bmp.Dispose()

# 2. Compile standalone native executable
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "Could not find built-in .NET Framework C# compiler at $csc"
}

$outExe = Join-Path $root "dist\IPLeakWidget.exe"
$sources = Get-ChildItem "$root\src\*.cs" | ForEach-Object { $_.FullName }

& $csc /nologo /target:winexe /optimize+ /out:$outExe /win32icon:$icoPath `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Net.Http.dll `
    /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll `
    /r:System.Web.Extensions.dll `
    /r:Microsoft.CSharp.dll `
    $sources

if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

# Sync root binary if unlocked (convenience for local runtime)
try {
    Copy-Item $outExe (Join-Path $root "IPLeakWidget.exe") -Force -ErrorAction SilentlyContinue
} catch {}

Get-Item $outExe | Select-Object Name, Length, LastWriteTime
