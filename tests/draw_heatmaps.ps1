# Draws plan views of the slab heatmap (the plugin's own solver and colours) to
# media/screenshots, as a visual check that hot spots sit where an engineer expects.
#   powershell -ExecutionPolicy Bypass -File tests\draw_heatmaps.ps1   (run scripts\build.ps1 first)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Add-Type -AssemblyName System.Drawing
[void][Reflection.Assembly]::LoadFrom("C:\Program Files\Rhino 8\System\Newtonsoft.Json.dll")
[void][Reflection.Assembly]::LoadFrom("$root\dist\Breakpoint\Breakpoint.gha")

function Draw($name, $lx, $ly, $t, $count, $size, $load) {
    $m = New-Object Breakpoint.Structure.SlabModel
    $m.Lx = $lx; $m.Ly = $ly; $m.Thickness = $t; $m.ColumnSize = $size; $m.ImposedLoad = $load
    $m.PlaceColumns($count)
    $r = [Breakpoint.Structure.GrillageSolver]::Solve($m)
    $px = 60; $w = [int]($lx * $px) + 40; $h = [int]($ly * $px) + 70
    $bmp = New-Object Drawing.Bitmap $w, $h
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.Clear([Drawing.Color]::White)
    for ($j = 0; $j -lt $r.Ny; $j++) {
        for ($i = 0; $i -lt $r.Nx; $i++) {
            $u = ($r.Util[$r.Node($i,$j)] + $r.Util[$r.Node($i+1,$j)] + $r.Util[$r.Node($i,$j+1)] + $r.Util[$r.Node($i+1,$j+1)]) / 4
            $b = New-Object Drawing.SolidBrush ([Breakpoint.Util.Heatmap]::Of($u))
            $x0 = 20 + $r.Xs[$i] * $px; $y0 = 20 + ($ly - $r.Ys[$j+1]) * $px
            $g.FillRectangle($b, [float]$x0, [float]$y0, [float](($r.Xs[$i+1]-$r.Xs[$i]) * $px + 1), [float](($r.Ys[$j+1]-$r.Ys[$j]) * $px + 1))
            $b.Dispose()
        }
    }
    foreach ($c in $r.Columns) {
        $b = New-Object Drawing.SolidBrush ([Breakpoint.Util.Heatmap]::Of($c.Util))
        $s = $size * $px
        $g.FillRectangle($b, [float](20 + $c.X * $px - $s/2), [float](20 + ($ly - $c.Y) * $px - $s/2), [float]$s, [float]$s)
        $g.DrawRectangle([Drawing.Pens]::Black, [float](20 + $c.X * $px - $s/2), [float](20 + ($ly - $c.Y) * $px - $s/2), [float]$s, [float]$s)
        $b.Dispose()
    }
    $font = New-Object Drawing.Font "Segoe UI", 10
    $g.DrawString(($r.Verdict.Split("`n")[0]), $font, [Drawing.Brushes]::Black, 20, [float]($ly * $px + 30))
    $out = Join-Path $root "media\screenshots\$name.png"
    $bmp.Save($out); $g.Dispose(); $bmp.Dispose()
    Write-Host "$out  ->  $($r.Verdict.Split("`n")[0])"
}

Draw "heatmap_sound_8x6_t28_6col" 8 6 0.28 6 0.40 3.0
Draw "heatmap_thin_slab_12x10_t15_4col" 12 10 0.15 4 0.40 3.0
Draw "heatmap_9x6_t25_6col_punching" 9 6 0.25 6 0.35 3.0
