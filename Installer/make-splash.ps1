# Membuat ulang splash.png (924 x 380) dari foto avatar aplikasi. Cukup dijalankan bila tampilannya ingin diubah.
#   powershell -ExecutionPolicy Bypass -File Installer\make-splash.ps1
# Isi berada di kotak (72,110)-(852,270); installer memotong kotak itu untuk panel samping wizard.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$bitmap = New-Object System.Drawing.Bitmap 924, 380
$g = [System.Drawing.Graphics]::FromImage($bitmap)
$g.SmoothingMode = 'AntiAlias'
$g.InterpolationMode = 'HighQualityBicubic'
$g.TextRenderingHint = 'AntiAliasGridFit'
$g.Clear([System.Drawing.Color]::White)

$avatar = [System.Drawing.Image]::FromFile((Join-Path (Split-Path -Parent $PSScriptRoot) 'Resources\ai.jpeg'))
$side = [Math]::Min($avatar.Width, $avatar.Height)
$circle = New-Object System.Drawing.Drawing2D.GraphicsPath
$circle.AddEllipse(92, 120, 140, 140)
$g.SetClip($circle)
$source = New-Object System.Drawing.Rectangle (($avatar.Width - $side) / 2), (($avatar.Height - $side) / 2), $side, $side
$g.DrawImage($avatar, (New-Object System.Drawing.Rectangle 92, 120, 140, 140), $source, [System.Drawing.GraphicsUnit]::Pixel)
$g.ResetClip()
$teal = [System.Drawing.Color]::FromArgb(0, 128, 132)
$g.DrawEllipse((New-Object System.Drawing.Pen $teal, 5), 92, 120, 140, 140)

$title = New-Object System.Drawing.Font 'Segoe UI', 62, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
$small = New-Object System.Drawing.Font 'Segoe UI', 28, ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString('Open Chatter', $title, (New-Object System.Drawing.SolidBrush $teal), 258, 128)
$g.DrawString('Local AI chat - llama.cpp', $small, [System.Drawing.Brushes]::DimGray, 264, 210)

$g.Dispose()
$avatar.Dispose()
$bitmap.Save((Join-Path $PSScriptRoot 'splash.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$bitmap.Dispose()
Write-Host 'splash.png dibuat.'
