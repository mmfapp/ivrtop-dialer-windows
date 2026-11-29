<#
.SYNOPSIS
  Generates app icons, MSIX tiles and tray state icons from the ORIGINAL brand files
  in windows/assets/brand. The logo artwork is only resized/cropped/composited - never redrawn.

.NOTES
  Runs on Windows PowerShell 5.1 / PowerShell 7 (System.Drawing).
  Output: windows/src/IVRTOP.Dialer.App/Assets
  Keep this file ASCII-only (Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page).
#>
[CmdletBinding()]
param(
    [string]$BrandDir = (Join-Path $PSScriptRoot '..\assets\brand'),
    [string]$OutDir   = (Join-Path $PSScriptRoot '..\src\IVRTOP.Dialer.App\Assets')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $OutDir 'Tray') | Out-Null

function New-Canvas([int]$w, [int]$h) {
    $b = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    return @($b, $g)
}

function Save-Fit([System.Drawing.Image]$img, [System.Drawing.Rectangle]$crop, [int]$w, [int]$h, [double]$pad, [string]$path) {
    $c = New-Canvas $w $h; $b = $c[0]; $g = $c[1]
    $availW = $w * (1 - 2 * $pad); $availH = $h * (1 - 2 * $pad)
    $scale = [Math]::Min($availW / $crop.Width, $availH / $crop.Height)
    $dw = $crop.Width * $scale; $dh = $crop.Height * $scale
    $dest = New-Object System.Drawing.RectangleF((($w - $dw) / 2), (($h - $dh) / 2), $dw, $dh)
    $g.DrawImage($img, $dest, $crop, [System.Drawing.GraphicsUnit]::Pixel)
    $g.Dispose(); $b.Save($path, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
}

function Save-Ico([string[]]$pngPaths, [string]$icoPath) {
    # PNG-compressed ICO (supported since Windows Vista).
    $fs = [System.IO.File]::Create($icoPath); $bw = New-Object System.IO.BinaryWriter($fs)
    $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$pngPaths.Count)
    $datas = $pngPaths | ForEach-Object { ,[System.IO.File]::ReadAllBytes($_) }
    $offset = 6 + 16 * $pngPaths.Count
    for ($i = 0; $i -lt $pngPaths.Count; $i++) {
        $img = [System.Drawing.Image]::FromFile($pngPaths[$i]); $sz = $img.Width; $img.Dispose()
        $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz }))); $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
        $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([UInt16]1); $bw.Write([UInt16]32)
        $bw.Write([UInt32]$datas[$i].Length); $bw.Write([UInt32]$offset); $offset += $datas[$i].Length
    }
    foreach ($d in $datas) { $bw.Write($d) }
    $bw.Dispose(); $fs.Dispose()
}

function Get-Downscaled([System.Drawing.Bitmap]$src, [int]$max) {
    $s = [Math]::Min(1.0, $max / [Math]::Max($src.Width, $src.Height))
    $c = New-Canvas ([int]($src.Width * $s)) ([int]($src.Height * $s))
    $c[1].DrawImage($src, 0, 0, $c[0].Width, $c[0].Height); $c[1].Dispose(); return $c[0]
}

Write-Host 'Loading brand files...'
# Owner decision (2026-11-27): the app icon is the ORIGINAL "monitor on gradient" artwork AS IS (full square,
# resized only - no cropping, no background removal). The in-app logo is the ORIGINAL Ahavat Israel logo file,
# copied byte-for-byte (the UI scales it at display time).
$iconSrc = [System.Drawing.Bitmap]::FromFile((Resolve-Path (Join-Path $BrandDir 'monitor-on-gradient.png')))
$logoSrc = [System.Drawing.Bitmap]::FromFile((Resolve-Path (Join-Path $BrandDir 'logo-on-white.png')))
$icon = Get-Downscaled $iconSrc 1024
$logo = Get-Downscaled $logoSrc 1400
$iconFull = New-Object System.Drawing.Rectangle(0, 0, $icon.Width, $icon.Height)
$logoFull = New-Object System.Drawing.Rectangle(0, 0, $logo.Width, $logo.Height)

Write-Host 'Writing logo assets (exact copies of the originals)...'
Copy-Item (Join-Path $BrandDir 'logo-on-white.png')    (Join-Path $OutDir 'BrandLogo.png') -Force
Copy-Item (Join-Path $BrandDir 'logo-on-gradient.png') (Join-Path $OutDir 'BrandLogoOnGradient.png') -Force
Remove-Item (Join-Path $OutDir 'BrandLogoWide.png') -ErrorAction SilentlyContinue

Write-Host 'Writing app icon sizes...'
$iconPngs = @()
foreach ($s in 16, 20, 24, 32, 40, 48, 64, 256) {
    $p = Join-Path $OutDir "AppIcon-$s.png"; Save-Fit $icon $iconFull $s $s 0 $p; $iconPngs += $p
}
Save-Ico $iconPngs (Join-Path $OutDir 'AppIcon.ico')

# MSIX visual assets (scale-200 + targetsize variants) - same artwork, resized only
Save-Fit $icon $iconFull 88  88  0 (Join-Path $OutDir 'Square44x44Logo.scale-200.png')
foreach ($t in 16, 24, 32, 48, 256) {
    Save-Fit $icon $iconFull $t $t 0 (Join-Path $OutDir "Square44x44Logo.targetsize-$t`_altform-unplated.png")
}
Save-Fit $icon $iconFull 300 300 0 (Join-Path $OutDir 'Square150x150Logo.scale-200.png')
Save-Fit $logo $logoFull 620 300 0 (Join-Path $OutDir 'Wide310x150Logo.scale-200.png')
Save-Fit $icon $iconFull 100 100 0 (Join-Path $OutDir 'StoreLogo.png')
Save-Fit $logo $logoFull 1240 600 0 (Join-Path $OutDir 'SplashScreen.scale-200.png')
Save-Fit $icon $iconFull 48  48  0 (Join-Path $OutDir 'LockScreenLogo.scale-200.png')

Write-Host 'Writing tray state icons...'
$states = [ordered]@{
    'connected'    = [System.Drawing.Color]::FromArgb(255, 16, 178, 106)
    'connecting'   = [System.Drawing.Color]::FromArgb(255, 234, 179, 8)
    'disconnected' = [System.Drawing.Color]::FromArgb(255, 140, 140, 140)
    'incoming'     = [System.Drawing.Color]::FromArgb(255, 16, 178, 180)
    'active'       = [System.Drawing.Color]::FromArgb(255, 10, 120, 166)
    'dnd'          = [System.Drawing.Color]::FromArgb(255, 220, 38, 38)
    'missed'       = [System.Drawing.Color]::FromArgb(255, 161, 65, 143)
}
foreach ($name in $states.Keys) {
    $pngs = @()
    foreach ($s in 16, 20, 24, 32, 40, 48, 64) {
        $p = Join-Path $OutDir "Tray\tray-$name-$s.png"
        $c = New-Canvas $s $s; $b = $c[0]; $g = $c[1]
        $g.DrawImage($icon, (New-Object System.Drawing.RectangleF(0, 0, $s, $s)), $iconFull, [System.Drawing.GraphicsUnit]::Pixel)
        $d = [Math]::Max(6, [int]($s * 0.42)); $x = $s - $d; $y = $s - $d
        $g.FillEllipse((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)), $x - 1, $y - 1, $d + 1, $d + 1)
        $g.FillEllipse((New-Object System.Drawing.SolidBrush($states[$name])), $x, $y, $d - 1, $d - 1)
        $g.Dispose(); $b.Save($p, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); $pngs += $p
    }
    Save-Ico $pngs (Join-Path $OutDir "Tray\tray-$name.ico")
    $pngs | Remove-Item
}
Get-ChildItem $OutDir -Filter 'AppIcon-*.png' | Where-Object { $_.Name -ne 'AppIcon-256.png' } | Remove-Item
Write-Host "Done -> $OutDir"
