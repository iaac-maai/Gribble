# Builds the plugin and runs every automated test (no Rhino needed, about 2 minutes).
#   powershell -ExecutionPolicy Bypass -File tests\run_all.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$py = Join-Path $root ".venv\Scripts\python.exe"
if (-not (Test-Path $py)) { $py = "python" }

$steps = @(
    @("Build",            { powershell -ExecutionPolicy Bypass -File "$root\scripts\build.ps1" }),
    @("Blender engine",   { & $py "$root\tests\test_engine.py" }),
    @("Open in Blender",  { & $py "$root\tests\test_export.py" }),
    @("Live Blender",     { & $py "$root\tests\test_live.py" }),
    @("Plugin <-> engine",{ powershell -ExecutionPolicy Bypass -File "$root\tests\test_plugin.ps1" }),
    @("Structural solver",{ powershell -ExecutionPolicy Bypass -File "$root\tests\test_structure.ps1" }),
    @("Collapse",         { powershell -ExecutionPolicy Bypass -File "$root\tests\test_collapse.ps1" }),
    @("Building",         { powershell -ExecutionPolicy Bypass -File "$root\tests\test_building.ps1" })
)
foreach ($s in $steps) {
    Write-Host "`n=== $($s[0]) ===" -ForegroundColor Cyan
    & $s[1]
    if ($LASTEXITCODE -ne 0) { Write-Host "STOPPED: $($s[0]) failed" -ForegroundColor Red; exit 1 }
}
Write-Host "`nEVERYTHING PASSED" -ForegroundColor Green
