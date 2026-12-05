# Loads the compiled Breakpoint.gha outside Rhino and drives its engine code:
# find Blender, start it hidden from the files next to the .gha, ping, quit.
#   powershell -ExecutionPolicy Bypass -File tests\test_plugin.ps1   (run scripts\build.ps1 first)
$ErrorActionPreference = "Stop"
# Own engine port, so the tests never use (or stop) the engine of a running Rhino.
if (-not $env:BREAKPOINT_PORT) { $env:BREAKPOINT_PORT = "28771" }
$root = Split-Path $PSScriptRoot -Parent
[void][Reflection.Assembly]::LoadFrom("C:\Program Files\Rhino 8\System\Newtonsoft.Json.dll")
[void][Reflection.Assembly]::LoadFrom("$root\dist\Breakpoint\Breakpoint.gha")
$E = [Breakpoint.Engine.BlenderEngine]

function Check($cond, $label) {
    if ($cond) { Write-Host "PASS  $label" } else { Write-Host "FAIL  $label"; exit 1 }
}

Check ($E::FindBlender()) ("finds Blender: " + $E::FindBlender())
Check (Test-Path ($E::EngineScript())) "engine files shipped next to the .gha"

$sw = [Diagnostics.Stopwatch]::StartNew()
$err = $E::EnsureRunning()
Check ($err -eq $null) ("starts hidden Blender in {0:0.0} s {1}" -f $sw.Elapsed.TotalSeconds, $err)
Check ($E::Ping()) "second call reuses the running engine"

[void]$E::Request([Newtonsoft.Json.Linq.JObject]::Parse('{"type":"quit"}'), 5000)
Start-Sleep -Milliseconds 1500
Check (-not $E::Ping()) "engine shuts down"
Write-Host "ALL PLUGIN TESTS PASSED"
