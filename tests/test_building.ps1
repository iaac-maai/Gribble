# Whole-building analysis and collapse, outside Rhino.
#   powershell -ExecutionPolicy Bypass -File tests\test_building.ps1   (run scripts\build.ps1 first)
# Buildings are generated here as boxes, exactly what the component gets from Rhino solids.
param([switch]$SkipBlender)
$ErrorActionPreference = "Stop"
# Own engine port, so the tests never use (or stop) the engine of a running Rhino.
if (-not $env:BREAKPOINT_PORT) { $env:BREAKPOINT_PORT = "28771" }
$root = Split-Path $PSScriptRoot -Parent
[void][Reflection.Assembly]::LoadFrom("C:\Program Files\Rhino 8\System\Newtonsoft.Json.dll")
[void][Reflection.Assembly]::LoadFrom("$root\dist\Breakpoint\Breakpoint.gha")
$A = [Breakpoint.Building.BuildingAnalysis]
$C = [Breakpoint.Building.BuildingCollapse]
$Engine = [Breakpoint.Engine.BlenderEngine]

function Check($cond, $label) {
    if ($cond) { Write-Host "PASS  $label" } else { Write-Host "FAIL  $label"; exit 1 }
}

function New-Box($m, $x0, $x1, $y0, $y1, $z0, $z1, $angle) {
    $e = New-Object Breakpoint.Building.Element
    $e.Id = $m.Elements.Count
    $e.X0 = $x0; $e.X1 = $x1; $e.Y0 = $y0; $e.Y1 = $y1; $e.Z0 = $z0; $e.Z1 = $z1; $e.Angle = $angle
    $m.Elements.Add($e)
}

# Frame building: bx x by bays of `span` m, columns at every grid point, a flat slab per floor.
# Optional core walls around the first bay. Ground floor columns can be thinner (soft storey).
# Defaults are a properly designed flat-slab frame: 30 cm slabs with 0.8 % rebar, 45 cm columns.
function New-Building($bx, $by, $span, $storeys, $h = 3.0, $t = 0.30, $col = 0.45, $angle = 0.0, $groundCol = 0, [switch]$Walls) {
    $m = New-Object Breakpoint.Building.BuildingModel
    $m.SlabRebarPercent = 0.8
    if ($groundCol -le 0) { $groundCol = $col }
    for ($s = 0; $s -lt $storeys; $s++) {
        $z = $s * $h
        $a = if ($s -eq 0) { $groundCol } else { $col }
        for ($j = 0; $j -le $by; $j++) { for ($i = 0; $i -le $bx; $i++) {
            if ($Walls -and $i -le 1 -and $j -le 1 -and -not ($i -eq 1 -and $j -eq 1)) { continue }
            $x = $i * $span; $y = $j * $span
            New-Box $m ($x - $a/2) ($x + $a/2) ($y - $a/2) ($y + $a/2) $z ($z + $h - $t) $angle
        } }
        if ($Walls) {
            New-Box $m (-0.1) 0.1 (-0.1) ($span + 0.1) $z ($z + $h - $t) $angle            # wall along y
            New-Box $m 0.1 ($span + 0.1) (-0.1) 0.1 $z ($z + $h - $t) $angle             # wall along x
        }
        New-Box $m (-$col/2) ($bx * $span + $col/2) (-$col/2) ($by * $span + $col/2) ($z + $h - $t) ($z + $h) $angle
    }
    return $m
}

function Count-Kind($m, $kind) { @($m.Elements | Where-Object { $_.Kind.ToString() -eq $kind }).Count }

# 1. Recognition: columns, walls, slabs, beams, blocks from proportions alone.
$m = New-Building 2 2 6.0 3 -Walls
$r = $A::Analyse($m)
Check ((Count-Kind $m "Column") -eq 18 -and (Count-Kind $m "Wall") -eq 6 -and (Count-Kind $m "Slab") -eq 3) `
      ("recognised {0} columns, {1} walls, {2} slabs" -f (Count-Kind $m "Column"), (Count-Kind $m "Wall"), (Count-Kind $m "Slab"))
$k = New-Object Breakpoint.Building.BuildingModel
New-Box $k 0 6 0 0.3 0 0.6 0      # beam
New-Box $k 0 4 0 4 0 3 0          # block
New-Box $k 0 0.3 0 0.3 0 3 0      # column
New-Box $k 0 5 0 0.2 0 3 0        # wall
New-Box $k 0 8 0 6 0 0.25 0       # slab
New-Box $k 0 3.1 0 6.25 0 2.9 0  # curved wall: a half ring fills 30 % of its box
$k.Elements[5].Fill = 0.3
foreach ($e in $k.Elements) { $e.Classify() }
$kinds = ($k.Elements | ForEach-Object { $_.Kind.ToString() }) -join ","
Check ($kinds -eq "Beam,Block,Column,Wall,Slab,Wall") "beam, block, column, wall, slab, curved wall recognised ($kinds)"

# 2. Load path: everything ends up in the ground. Design load = 1.35 (25 V + finishes A) + 1.5 q A.
$m = New-Building 2 2 6.0 3
$r = $A::Analyse($m)
$weight = 0.0; $floorArea = 0.0
foreach ($e in $m.Elements) {
    $weight += 1.35 * 25 * $e.Volume
    if ($e.Kind.ToString() -eq "Slab") { $floorArea += $e.Lx * $e.Ly }
}
$expected = $weight + $floorArea * (1.35 * 1.0 + 1.5 * 3.0)
$ground = 0.0; foreach ($er in $r.Elements) { if ($er.OnGround) { $ground += $er.Force } }
$err = [Math]::Abs($ground - $expected) / $expected
Check ($err -lt 0.005) ("equilibrium: ground carries {0:0} kN, applied {1:0} kN ({2:0.00}% off)" -f $ground, $expected, ($err*100))
$supports = @($r.Contacts | Where-Object { $_.Supports }).Count
Check ($supports -eq 3 * 9 + 2 * 9) ("load path: {0} support contacts (27 column tops + 18 column bases on slabs)" -f $supports)
# Ground floor corner column carries 3 floors of its quarter bay; interior column the most.
$ground0 = @($r.Elements | Where-Object { $_.OnGround } | Sort-Object Force)
Check ($ground0[-1].Element.Id -eq 4) ("interior ground column carries the most: #{0} {1:0} kN" -f $ground0[-1].Element.Id, $ground0[-1].Force)

# 3. A sensible 3-storey frame stands.
Check (-not $r.Collapses) ("3 storeys, 6 m bays, 30 cm slabs, 45 cm columns: " + $r.Verdict.Split("`n")[0])

# 4. Rotating the whole building changes nothing.
$rot = $A::Analyse((New-Building 2 2 6.0 3 -angle 0.5236))
$maxDiff = 0.0
for ($i = 0; $i -lt $r.Elements.Count; $i++) { $maxDiff = [Math]::Max($maxDiff, [Math]::Abs($r.Elements[$i].Util - $rot.Elements[$i].Util)) }
Check ($maxDiff -lt 0.01) ("rotated 30 degrees: utilisations differ by at most {0:0.000}%" -f ($maxDiff*100))

# 5. Soft storey: ground floor columns far too thin -> they fail and everything above follows.
$soft = $A::Analyse((New-Building 2 2 6.0 4 -groundCol 0.15))
$groundFails = @($soft.Elements | Where-Object { $_.OnGround -and $_.Round -eq 0 }).Count
Check ($groundFails -eq 9) ("soft storey: {0} of 9 ground columns fail first ({1})" -f $groundFails, $soft.Verdict.Split("`n")[1])
Check ($soft.FailCount -gt 20 -and $soft.Rounds -ge 2) ("progressive: {0} elements fail over {1} rounds" -f $soft.FailCount, $soft.Rounds)

# 6. Remove an interior ground column (accidental damage): the slab above now spans 12 m.
$m = New-Building 2 2 6.0 3
$m.Removed.Add(4) | Out-Null
$rem = $A::Analyse($m)
$thin = New-Building 2 2 6.0 3 -t 0.25
$thin.SlabRebarPercent = 0.5
$tr = $A::Analyse($thin)
Check ($tr.Elements[9].FailMode.ToString() -eq "Punching") ("under-designed 25 cm slab, 0.5% rebar punches (EC2 says ~130%): " + $tr.Verdict.Split("`n")[1])
Check ($rem.Collapses) ("remove interior ground column: " + $rem.Verdict.Split("`n")[0])
Check (@($rem.Elements | Where-Object { $_.Round -eq 0 -and $_.Element.Kind.ToString() -eq "Slab" }).Count -ge 1) `
      ("first floor slab is the first to go: " + $rem.Verdict.Split("`n")[2])

# 7. A slab floating in the air has nothing to stand on.
$f = New-Object Breakpoint.Building.BuildingModel
New-Box $f 0 0.3 0 0.3 0 3 0
New-Box $f -2 2 -2 2 5 5.25 0
$fr = $A::Analyse($f)
Check ($fr.Elements[1].FailMode.ToString() -eq "LosesSupport") "floating slab loses its support"

# 8. Core walls take part of the load: the frame with walls stands.
$wall = $A::Analyse((New-Building 2 2 6.0 3 -Walls))
Check (-not $wall.Collapses) ("frame with core walls stands: " + $wall.Verdict.Split("`n")[0])

# 9. Speed: 6 storeys of 4 x 3 bays.
$sw = [Diagnostics.Stopwatch]::StartNew()
$big = New-Building 4 3 6.0 6
$br = $A::Analyse($big)
$plan = $C::Build($big, $br, $C::DefaultMaxPieces)
Check ($sw.Elapsed.TotalSeconds -lt 3) ("6 storeys, {0} elements: analysed and cut into {1} pieces in {2:0.00} s" -f $big.Elements.Count, $plan.Pieces.Count, $sw.Elapsed.TotalSeconds)

# 10. The Frame component's building: the demo stands as generated, and removing a column fails.
$spec = New-Object Breakpoint.Building.FrameSpec
$fm = [Breakpoint.Building.FrameGenerator]::Model($spec)
$fm.SlabRebarPercent = 0.8
$fr = $A::Analyse($fm)
Check ($fm.Elements.Count -eq 52 -and -not $fr.Collapses) ("Frame (3 x 2 bays, 4 storeys, core): {0} elements, {1}" -f $fm.Elements.Count, $fr.Verdict.Split("`n")[0])
$fm = [Breakpoint.Building.FrameGenerator]::Model($spec)
$fm.SlabRebarPercent = 0.8
$fm.Removed.Add(1) | Out-Null
Check (($A::Analyse($fm)).Collapses) "Frame with ground floor column #1 removed collapses"

if ($SkipBlender) { Write-Host "ALL BUILDING ANALYSIS TESTS PASSED (physics skipped)"; exit 0 }

# ---- physics ----
function Invoke-Sim($m) {
    $r = $A::Analyse($m)
    $p = $C::Build($m, $r, $C::DefaultMaxPieces)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $reply = $Engine::Request($p.ToMessage(24), 900000)
    if ($reply["ok"].ToString() -ne "True") { throw ("Blender: " + $reply["error"]) }
    $last = $reply["frames"][$reply["frames"].Count - 1]
    $drops = @()
    for ($i = 0; $i -lt $p.Pieces.Count; $i++) {
        $b = $p.Pieces[$i]; $el = $m.Elements[$b.Element]
        $lx = ($b.X0 + $b.X1) / 2; $ly = ($b.Y0 + $b.Y1) / 2; $cz = ($b.Z0 + $b.Z1) / 2
        $cx = $lx * [Math]::Cos($b.Angle) - $ly * [Math]::Sin($b.Angle)
        $cy = $lx * [Math]::Sin($b.Angle) + $ly * [Math]::Cos($b.Angle)
        $o = 12 * $i
        $z = [double]$last[$o+8] * $cx + [double]$last[$o+9] * $cy + [double]$last[$o+10] * $cz + [double]$last[$o+11]
        $drops += ($cz - $z)
    }
    return [pscustomobject]@{ Result = $r; Plan = $p; Drops = $drops; Seconds = $sw.Elapsed.TotalSeconds }
}

$err = $Engine::EnsureRunning()
Check ($err -eq $null) ("hidden Blender engine running " + $err)

$ok = Invoke-Sim (New-Building 2 2 6.0 4 -angle 0.3)
$maxDrop = ($ok.Drops | Measure-Object -Maximum).Maximum
Check ($maxDrop -lt 0.05) ("sound 4-storey building stands in the physics: largest sag {0:0.0} mm ({1} pieces, {2:0.0} s)" -f ($maxDrop*1000), $ok.Plan.Pieces.Count, $ok.Seconds)

$m = New-Building 2 2 6.0 4
$m.Removed.Add(4) | Out-Null
$rm = Invoke-Sim $m
$fallen = @($rm.Drops | Where-Object { $_ -gt 1.0 }).Count
Check ($fallen -gt $rm.Plan.Pieces.Count / 4) ("column removed: {0} of {1} pieces fell more than 1 m ({2:0.0} s to simulate {3:0.0} s)" -f $fallen, $rm.Plan.Pieces.Count, $rm.Seconds, $rm.Plan.Seconds)

$sf = Invoke-Sim (New-Building 2 2 6.0 4 -groundCol 0.15)
$topFall = 0.0; for ($i = 0; $i -lt $sf.Plan.Pieces.Count; $i++) { if ($sf.Plan.Pieces[$i].Z0 -gt 11) { $topFall = [Math]::Max($topFall, $sf.Drops[$i]) } }
Check ($topFall -gt 2.0) ("soft storey: the roof comes down {0:0.0} m ({1:0.0} s to simulate)" -f $topFall, $sf.Seconds)
Write-Host "ALL BUILDING TESTS PASSED"
