# Captures the README pictures from the real plugin: starts Rhino 8 with capture_rhino.py,
# waits until it is done and closes that Rhino again. compose.py then makes the GIFs.
#   powershell -ExecutionPolicy Bypass -File scripts\capture\capture_all.ps1   (after scripts\build.ps1 -Install)
# Rhino and Blender windows open on screen for a few minutes: leave them alone until it finishes.
#   -Parts collapse,live  captures only those parts (design, remove, collapse, live, open, slab)
param([string]$Raw = "", [int]$TimeoutMin = 25, [string]$Parts = "")
$ErrorActionPreference = "Stop"
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (-not $Raw) { $Raw = Join-Path $env:TEMP "breakpoint_capture" }
if (Test-Path $Raw) { Remove-Item -Recurse -Force $Raw }
New-Item -ItemType Directory -Force $Raw | Out-Null

# Rhino's /runscript cannot take a path with spaces: start a tiny launcher from the temp folder.
$launcher = Join-Path $Raw "launch.py"
$script = Join-Path $PSScriptRoot "capture_rhino.py"
@"
#! python3
import os, runpy
os.environ["BP_CAPTURE_DIR"] = r"$Raw"
if "$Parts": os.environ["BP_PARTS"] = "$Parts"
runpy.run_path(r"$script", run_name="__main__")
"@ | Set-Content -Encoding utf8 $launcher
if ($launcher -match " ") { throw "The capture folder must not contain spaces: $Raw" }

$rhino = Start-Process "C:\Program Files\Rhino 8\System\Rhino.exe" -PassThru `
    -ArgumentList "/nosplash", "/runscript=""-_RunPythonScript $launcher"""
Write-Host "Rhino started (pid $($rhino.Id)), capturing into $Raw"
$done = Join-Path $Raw "done.txt"
$t = [Diagnostics.Stopwatch]::StartNew()
while (-not (Test-Path $done) -and -not $rhino.HasExited -and $t.Elapsed.TotalMinutes -lt $TimeoutMin) { Start-Sleep 3 }
if (Test-Path (Join-Path $Raw "log.txt")) { Get-Content (Join-Path $Raw "log.txt") }
if (-not $rhino.HasExited) { Stop-Process -Id $rhino.Id -Force }
if (-not (Test-Path $done)) { throw "The capture did not finish (see the log above)" }
