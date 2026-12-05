# Measures how long the collapse simulation takes for different slab sizes.
#   powershell -ExecutionPolicy Bypass -File tests\bench_collapse.ps1   (run scripts\build.ps1 first)
$ErrorActionPreference = "Stop"
# Own engine port, so the tests never use (or stop) the engine of a running Rhino.
if (-not $env:BREAKPOINT_PORT) { $env:BREAKPOINT_PORT = "28771" }
$root = Split-Path $PSScriptRoot -Parent
[void][Reflection.Assembly]::LoadFrom("C:\Program Files\Rhino 8\System\Newtonsoft.Json.dll")
[void][Reflection.Assembly]::LoadFrom("$root\dist\Breakpoint\Breakpoint.gha")
$E = [Breakpoint.Engine.BlenderEngine]

$sw = [Diagnostics.Stopwatch]::StartNew()
$err = $E::EnsureRunning(); if ($err) { throw $err }
Write-Host ("engine start: {0:0.0} s" -f $sw.Elapsed.TotalSeconds)

foreach ($case in @(@(9, 6, 6), @(15, 10, 8), @(24, 18, 12))) {
    $m = New-Object Breakpoint.Structure.SlabModel
    $m.Lx = $case[0]; $m.Ly = $case[1]; $m.Thickness = 0.20; $m.ColumnSize = 0.12; $m.ImposedLoad = 5
    $m.PlaceColumns($case[2])
    $sw.Restart(); $r = [Breakpoint.Structure.GrillageSolver]::Solve($m); $tSolve = $sw.Elapsed.TotalMilliseconds
    $p = [Breakpoint.Collapse.CollapsePlan]::Build($m, $r)
    $msg = $p.ToMessage(4.0, 72)
    $sw.Restart(); $reply = $E::Request($msg, 600000); $tSim = $sw.Elapsed.TotalSeconds
    Write-Host ("{0,2} x {1,2} m, {2,2} columns: solve {3,4:0} ms | {4,3} pieces {5,3} joints | collapse {6,5:0.0} s (Blender {7:0.0} s)" -f `
        $case[0], $case[1], $case[2], $tSolve, $p.Pieces.Count, $p.Joints.Count, $tSim, ([double]$reply["ms"] / 1000))
}
[void]$E::Request([Newtonsoft.Json.Linq.JObject]::Parse('{"type":"quit"}'), 5000)
