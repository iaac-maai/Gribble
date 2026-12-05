# Saves the Termite logo and the component icons as PNGs (media/logo/), drawn by the plugin's own code.
#   powershell -ExecutionPolicy Bypass -File scripts\make_logo.ps1   (after scripts\build.ps1)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root "media\logo"
New-Item -ItemType Directory -Force $out | Out-Null
Add-Type -AssemblyName System.Drawing
[void][System.Reflection.Assembly]::LoadFrom((Join-Path $root "dist\Termite\Termite.gha"))

foreach ($size in 512, 256, 128, 24) {
    $bmp = [Termite.Util.Icons]::Logo($size)
    $bmp.Save((Join-Path $out "termite_$size.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

# The component icons, enlarged 8x without smoothing, side by side (to check them by eye).
$icons = @([Termite.Util.Icons]::Logo(24), [Termite.Util.Icons]::Component(), [Termite.Util.Icons]::Frame(), [Termite.Util.Icons]::Building())
$sheet = New-Object System.Drawing.Bitmap (24 * 8 * $icons.Count + 16 * ($icons.Count - 1)), (24 * 8)
$g = [System.Drawing.Graphics]::FromImage($sheet)
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
$g.Clear([System.Drawing.Color]::FromArgb(212, 212, 212))     # Grasshopper's ribbon grey
for ($i = 0; $i -lt $icons.Count; $i++) {
    $g.DrawImage($icons[$i], $i * (24 * 8 + 16), 0, 24 * 8, 24 * 8)
}
$g.Dispose()
$sheet.Save((Join-Path $out "icons.png"), [System.Drawing.Imaging.ImageFormat]::Png)
Write-Host "Saved to $out"
