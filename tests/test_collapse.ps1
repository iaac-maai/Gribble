# End-to-end: solver -> collapse plan -> hidden Blender -> motions back, outside Rhino.
#   powershell -ExecutionPolicy Bypass -File tests\test_collapse.ps1   (run scripts\build.ps1 first)
# A sound structure must stand still in the physics; failing ones must actually come down.
$ErrorActionPreference = "Stop"
# Own engine port, so the tests never use (or stop) the engine of a running Rhino.
if (-not $env:BREAKPOINT_PORT) { $env:BREAKPOINT_PORT = "28771" }
$root = Split-Path $PSScriptRoot -Parent
[void][Reflection.Assembly]::LoadFrom("C:\Program Files\Rhino 8\System\Newtonsoft.Json.dll")
[void][Reflection.Assembly]::LoadFrom("$root\dist\Breakpoint\Breakpoint.gha")
$S = [Breakpoint.Structure.GrillageSolver]
$Plan = [Breakpoint.Collapse.CollapsePlan]
$E = [Breakpoint.Engine.BlenderEngine]

function Check($cond, $label) {
    if ($cond) { Write-Host "PASS  $label" } else { Write-Host "FAIL  $label"; exit 1 }
}
function New-Model($lx, $ly, $t, $count, $size, $height, $load) {
    $m = New-Object Breakpoint.Structure.SlabModel
    $m.Lx = $lx; $m.Ly = $ly; $m.Thickness = $t; $m.ColumnSize = $size
    $m.ColumnHeight = $height; $m.ImposedLoad = $load
    $m.PlaceColumns($count)
    return $m
}

# Simulate and return, per piece, how far its centre moved down (m) by the end.
function Invoke-Collapse($model, [switch]$Force) {
    $r = $S::Solve($model)
    $p = $Plan::Build($model, $r)
    $reply = $E::Request($p.ToMessage(4.0, 24), 600000)
    if ($reply["ok"].ToString() -ne "True") { throw ("Blender: " + $reply["error"]) }
    $last = $reply["frames"][$reply["frames"].Count - 1]
    $drops = @()
    for ($i = 0; $i -lt $p.Pieces.Count; $i++) {
        $b = $p.Pieces[$i]
        $cx = ($b.X0 + $b.X1) / 2; $cy = ($b.Y0 + $b.Y1) / 2; $cz = ($b.Z0 + $b.Z1) / 2
        $o = 12 * $i
        $z = [double]$last[$o+8] * $cx + [double]$last[$o+9] * $cy + [double]$last[$o+10] * $cz + [double]$last[$o+11]
        $drops += ($cz - $z)
    }
    return [pscustomobject]@{ Result = $r; Plan = $p; Drops = $drops; Seconds = [double]$reply["ms"] / 1000 }
}

$err = $E::EnsureRunning()
Check ($err -eq $null) ("hidden Blender engine running " + $err)

# 1. Sound design: no joint is scheduled to fail, and the glued structure stands still.
$ok = Invoke-Collapse (New-Model 8 6 0.28 6 0.40 3.0 3.0)
Check ($ok.Plan.FailingJoints -eq 0) ("sound design: 0 failing joints ({0} pieces, {1} joints)" -f $ok.Plan.Pieces.Count, $ok.Plan.Joints.Count)
$maxDrop = ($ok.Drops | Measure-Object -Maximum).Maximum
Check ($maxDrop -lt 0.03) ("sound design stands: largest sag {0:0.0} mm after 4 s ({1:0.0} s to simulate)" -f ($maxDrop*1000), $ok.Seconds)

# 2. Columns far too thin: columns fail, the slab comes down to the ground.
$thin = Invoke-Collapse (New-Model 8 6 0.28 6 0.12 3.0 5.0)
$slabDrops = @(); for ($i = 0; $i -lt $thin.Plan.Pieces.Count; $i++) { if ($thin.Plan.Pieces[$i].Label -eq "slab") { $slabDrops += $thin.Drops[$i] } }
$avg = ($slabDrops | Measure-Object -Average).Average
Check ($thin.Result.Fails) ("thin columns fail in the analysis: " + $thin.Result.Governing)
Check ($avg -gt 2.0) ("slab collapses: tiles fell {0:0.00} m on average (columns 3 m tall)" -f $avg)

# 3. Slab far too thin for its span: it breaks up and falls between the columns.
$weak = Invoke-Collapse (New-Model 12 10 0.15 4 0.40 3.0 3.0)
Check ($weak.Plan.FailingJoints -gt 0) ("weak slab: {0} joints scheduled to break" -f $weak.Plan.FailingJoints)
$fallen = @($weak.Drops | Where-Object { $_ -gt 1.0 }).Count
Check ($fallen -gt $weak.Plan.Pieces.Count / 4) ("weak slab breaks up: {0} of {1} pieces fell more than 1 m" -f $fallen, $weak.Plan.Pieces.Count)

[void]$E::Request([Newtonsoft.Json.Linq.JObject]::Parse('{"type":"quit"}'), 5000)
Write-Host "ALL COLLAPSE TESTS PASSED"
