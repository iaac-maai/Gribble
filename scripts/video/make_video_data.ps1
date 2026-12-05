# Writes the data for the explainer video, straight from the plugin's analysis and Blender's physics:
# the demo building intact (heatmap), the same building with a ground floor column removed,
# and the simulated collapse (every frame).
#   powershell -ExecutionPolicy Bypass -File scripts\video\make_video_data.ps1   (after scripts\build.ps1)
#   -Remove -1 removes nothing; -Slab, -Column, -SpanX, -Storeys change the Frame design (defaults: 0.30, 0.45, 6, 4)
param([int]$Remove = 1, [string]$Out = "", [double]$Slab = 0.30, [double]$Column = 0.45, [double]$SpanX = 6.0,
      [int]$Storeys = 4)
$ErrorActionPreference = "Stop"
if (-not $env:BREAKPOINT_PORT) { $env:BREAKPOINT_PORT = "28771" }   # never the engine of a running Rhino
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (-not $Out) { $Out = Join-Path $root "media\video\video_data.json" }
[void][Reflection.Assembly]::LoadFrom("C:\Program Files\Rhino 8\System\Newtonsoft.Json.dll")
[void][Reflection.Assembly]::LoadFrom("$root\dist\Breakpoint\Breakpoint.gha")
$A = [Breakpoint.Building.BuildingAnalysis]
$C = [Breakpoint.Building.BuildingCollapse]
$Eng = [Breakpoint.Engine.BlenderEngine]
$J = [Newtonsoft.Json.Linq.JObject]

function New-Model {
    $spec = New-Object Breakpoint.Building.FrameSpec
    $spec.Slab = $Slab; $spec.Column = $Column; $spec.SpanX = $SpanX; $spec.Storeys = $Storeys
    $m = [Breakpoint.Building.FrameGenerator]::Model($spec)
    $m.SlabRebarPercent = 0.8
    return $m
}

# 1. Intact: the heatmap.
$m = New-Model
$r = $A::Analyse($m)
$intact = $C::Build($m, $r, 200).ToMessage(2)
$kinds = @{}
foreach ($e in $m.Elements) { $k = $e.KindName; if ($kinds.ContainsKey($k)) { $kinds[$k]++ } else { $kinds[$k] = 1 } }
$worst = $r.Elements | Sort-Object Util -Descending | Select-Object -First 1

# 2. Demolition: the same building without one ground floor column.
$m2 = New-Model
if ($Remove -ge 0) { [void]$m2.Removed.Add($Remove) }
$r2 = $A::Analyse($m2)
$plan = $C::Build($m2, $r2, 200)
$msg = $plan.ToMessage(100000)          # every frame (Blender clamps to the frame count)
$err = $Eng::EnsureRunning(); if ($err) { throw $err }
$reply = $Eng::Request($msg, 900000)
if ($reply["ok"].ToString() -ne "True") { throw ("Blender: " + $reply["error"]) }
try { [void]$Eng::Request($J::Parse('{"type":"quit"}'), 5000) } catch {}
$first = $r2.Elements | Where-Object { $_.Round -eq 0 } | Sort-Object FailUtil -Descending | Select-Object -First 1

$data = New-Object Newtonsoft.Json.Linq.JObject
$data["intact"] = $intact["pieces"]
$data["removed_pieces"] = $msg["pieces"]
if ($Remove -ge 0) {
    $gone = $m2.Elements[$Remove]
    $box = [string]::Join(",", @($gone.X0, $gone.X1, $gone.Y0, $gone.Y1, $gone.Z0, $gone.Z1 | ForEach-Object { $_.ToString([Globalization.CultureInfo]::InvariantCulture) }))
    $data["removed_box"] = [Newtonsoft.Json.Linq.JArray]::Parse("[" + $box + "]")
}
$data["frames"] = $reply["frames"]
$data["times"] = $reply["times"]
$data["floor"] = $msg["floor"]
$facts = [ordered]@{
    columns = [int]$kinds["column"]; walls = [int]$kinds["wall"]; slabs = [int]$kinds["slab"]
    elements = $m.Elements.Count
    max_util = [Math]::Round($worst.Util * 100); max_name = $worst.Element.Name; max_check = $A::Check($worst.Mode)
    removed = $Remove
    first_name = $first.Element.Name; first_util = [Math]::Round($first.FailUtil * 100); first_how = $A::Describe($first.FailMode)
    fail_count = $r2.FailCount; rounds = $r2.Rounds
    pieces = $plan.Pieces.Count; joints = $plan.Joints.Count
    verdict = $r2.Verdict
}
$data["facts"] = $J::Parse(($facts | ConvertTo-Json -Compress))
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
[IO.File]::WriteAllText($Out, $data.ToString([Newtonsoft.Json.Formatting]::None))
"Wrote $Out : {0} pieces, {1} frames; first failure {2} {3} ({4}%)" -f $plan.Pieces.Count, $reply["frames"].Count, $first.Element.Name, $facts["first_how"], $facts["first_util"]
