# Validates the structural solver against textbook results and physical sanity checks.
# Runs outside Rhino: the solver is plain C#.
#   powershell -ExecutionPolicy Bypass -File tests\test_structure.ps1   (run scripts\build.ps1 first)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
[void][Reflection.Assembly]::LoadFrom("C:\Program Files\Rhino 8\System\Newtonsoft.Json.dll")
[void][Reflection.Assembly]::LoadFrom("$root\dist\Breakpoint\Breakpoint.gha")
$S = [Breakpoint.Structure.GrillageSolver]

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
function Add-Column($m, $x, $y) { $m.Columns.Add((New-Object Breakpoint.Structure.Point2 -ArgumentList $x, $y)) }

# 1. One-way strip on pinned supports = simply supported beam: w = 5 q L^4 / (384 E I).
$m = New-Object Breakpoint.Structure.SlabModel
$m.Lx = 6.0; $m.Ly = 0.5; $m.Thickness = 0.25; $m.ImposedLoad = 0; $m.FinishesLoad = 0
$m.FixedColumns = $false; $m.GridSpacing = 0.125
Add-Column $m 0 0; Add-Column $m 6 0; Add-Column $m 0 0.5; Add-Column $m 6 0.5
$r = $S::Solve($m)
$E = $m.Concrete.EcmMPa * 1000; $qd = 1.35 * 25 * 0.25
$expected = 5 * $qd * [math]::Pow(6, 4) * 12 / (384 * $E * [math]::Pow(0.25, 3))
$mid = $r.Node($r.Nx / 2, 0); $support = $r.Node(0, 0)
$got = $r.DeflectionUls[$mid] - $r.DeflectionUls[$support]
$err = [math]::Abs($got - $expected) / $expected
Check ($err -lt 0.01) ("beam deflection {0:0.00} mm vs theory {1:0.00} mm ({2:0.00}% off)" -f ($got*1000), ($expected*1000), ($err*100))
$mExpected = $qd * 36 / 8
$mGot = $r.Mx[$r.Node($r.Nx / 2, 1)]
$err = [math]::Abs($mGot - $mExpected) / $mExpected
Check ($err -lt 0.02) ("beam midspan moment {0:0.00} vs q L^2 / 8 = {1:0.00} kNm/m ({2:0.0}% off)" -f $mGot, $mExpected, ($err*100))

# 2. Equilibrium: column reactions carry exactly the applied load.
$m = New-Model 8 6 0.30 6 0.35 3.0 3.0
$r = $S::Solve($m)
$err = [math]::Abs($r.SumReactions - $r.TotalLoad) / $r.TotalLoad
Check ($err -lt 1e-6) ("equilibrium: reactions {0:0.0} kN = load {1:0.0} kN" -f $r.SumReactions, $r.TotalLoad)

# 3. Symmetry: square slab on 4 corner columns -> 4 equal reactions.
$m = New-Model 6 6 0.30 4 0.40 3.0 3.0
$r = $S::Solve($m)
$f = $r.Columns | ForEach-Object { $_.Force }
$spread = (($f | Measure-Object -Maximum).Maximum - ($f | Measure-Object -Minimum).Minimum) / $f[0]
Check ($spread -lt 1e-6) ("symmetry: 4 equal reactions of {0:0.0} kN" -f $f[0])

# 4. Square plate simply supported on all four edges (Navier solution, Timoshenko &
#    Woinowsky-Krieger table 8): centre deflection 0.00406 q a^4 / D. Edges are modelled
#    as pinned supports at every edge node. The grillage has no Poisson coupling in
#    bending (D = E t^3 / 12) and slightly lower torsion stiffness, so allow 5 %.
$m = New-Object Breakpoint.Structure.SlabModel
$m.Lx = 6; $m.Ly = 6; $m.Thickness = 0.30; $m.ImposedLoad = 0; $m.FinishesLoad = 0
$m.FixedColumns = $false; $m.GridSpacing = 0.25; $m.ColumnHeight = 0.5
for ($k = 0; $k -le 24; $k++) {
    $p = $k * 0.25
    Add-Column $m $p 0; Add-Column $m $p 6
    if ($k -gt 0 -and $k -lt 24) { Add-Column $m 0 $p; Add-Column $m 6 $p }
}
$r = $S::Solve($m)
$qd = 1.35 * 25 * 0.30; $D = $E * [math]::Pow(0.30, 3) / 12
$expected = 0.00406 * $qd * [math]::Pow(6, 4) / $D
$got = $r.DeflectionUls[$r.Node($r.Nx / 2, $r.Ny / 2)] - $r.DeflectionUls[$r.Node(0, 0)]
$err = [math]::Abs($got - $expected) / $expected
Check ($err -lt 0.05) ("simply supported plate {0:0.000} mm vs Navier {1:0.000} mm ({2:0.0}% off)" -f ($got*1000), ($expected*1000), ($err*100))

# 5. Mesh convergence: halving the grid spacing changes results by < 3 %.
$a = New-Model 8 6 0.30 6 0.35 3.0 3.0; $a.GridSpacing = 0.25
$b = New-Model 8 6 0.30 6 0.35 3.0 3.0; $b.GridSpacing = 0.125
$ra = $S::Solve($a); $rb = $S::Solve($b)
$err = [math]::Abs($ra.MaxDeflection - $rb.MaxDeflection) / $rb.MaxDeflection
Check ($err -lt 0.03) ("mesh convergence: deflection differs {0:0.0}% between grids" -f ($err*100))

# 6. Engineering sense: a sensible design passes, under-sized ones fail for the right reason.
#    Span/depth 5.6 / 0.28 = 20 is comfortably conservative for a flat slab.
$ok = $S::Solve((New-Model 8 6 0.28 6 0.40 3.0 3.0))
Check (-not $ok.Fails) ("sensible design (8 x 6 m, 28 cm slab, 6 columns 40 cm) passes: max {0:0}%" -f ($ok.MaxUtil*100))
#    25 cm slab on edge columns only: punching at the edge columns is borderline,
#    as an engineer would expect without shear reinforcement (hand check: 0.594 / 0.585 MPa).
$edge = $S::Solve((New-Model 9 6 0.25 6 0.35 3.0 3.0))
$c = $edge.Columns[1]
Check ([math]::Abs($c.UtilPunching - 0.594 / 0.585) -lt 0.01) ("punching matches hand calculation: {0:0.0}% vs 101.5%" -f ($c.UtilPunching*100))

$thinSlab = $S::Solve((New-Model 12 10 0.15 4 0.40 3.0 3.0))
Check ($thinSlab.Fails -and $thinSlab.MaxSlabBendingUtil -gt 1) ("15 cm slab spanning 12 x 10 m on 4 columns fails in bending ({0:0}%)" -f ($thinSlab.MaxSlabBendingUtil*100))

$thinCols = $S::Solve((New-Model 9 6 0.30 6 0.12 4.0 5.0))
Check ($thinCols.Fails -and $thinCols.MaxColumnUtil -gt 1) ("12 cm columns, 4 m tall fail ({0:0}%): {1}" -f ($thinCols.MaxColumnUtil*100), $thinCols.Governing)

#    Thinner columns buckle sooner. (Their bending utilisation can drop: a less stiff
#    column attracts less moment from the slab, moment ~ a^4 vs capacity ~ a^3.)
$b1 = ($S::Solve((New-Model 9 6 0.30 6 0.30 3.0 3.0)).Columns | Measure-Object UtilBuckling -Maximum).Maximum
$b2 = ($S::Solve((New-Model 9 6 0.30 6 0.20 3.0 3.0)).Columns | Measure-Object UtilBuckling -Maximum).Maximum
Check ($b2 -gt 4 * $b1) ("thinner columns buckle sooner: 30 cm {0:0}% -> 20 cm {1:0}% of buckling load" -f ($b1*100), ($b2*100))

$d1 = $S::Solve((New-Model 9 6 0.20 6 0.35 3.0 3.0)).MaxDeflection
$d2 = $S::Solve((New-Model 9 6 0.30 6 0.35 3.0 3.0)).MaxDeflection
Check ($d2 -lt $d1) ("thicker slab deflects less: 20 cm {0:0.0} cm -> 30 cm {1:0.0} cm" -f ($d1*100), ($d2*100))

# 7. Bad input gives a clear message, not a crash.
#    Two pinned columns in a line cannot hold a slab (it would rotate about them).
$m = New-Object Breakpoint.Structure.SlabModel
$m.FixedColumns = $false
Add-Column $m 1 1; Add-Column $m 4 1
$message = ""
try { [void]$S::Solve($m) } catch { $message = $_.Exception.InnerException.Message }
Check ($message -match "unstable") ("mechanism rejected: " + $message)

$sw = [Diagnostics.Stopwatch]::StartNew()
[void]$S::Solve((New-Model 20 15 0.30 12 0.4 3.5 3.0))
Check ($sw.ElapsedMilliseconds -lt 2000) ("20 x 15 m slab solves in {0} ms" -f $sw.ElapsedMilliseconds)

Write-Host ""
Write-Host ("Example verdict (12 cm columns):`n" + $thinCols.Verdict)
Write-Host "ALL STRUCTURE TESTS PASSED"
