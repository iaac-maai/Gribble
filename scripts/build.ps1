# Builds dist\Gribble\ : Gribble.gha + the Blender engine it starts.
#   powershell -ExecutionPolicy Bypass -File scripts\build.ps1 [-Install]
# -Install also copies it into Grasshopper's Libraries folder (restart Rhino after).
# Needs only Rhino 8 and Windows' built-in C# compiler (C# 5 syntax); no Visual Studio.
param([switch]$Install)
$ErrorActionPreference = "Stop"

$root  = Split-Path $PSScriptRoot -Parent
$rhino = "C:\Program Files\Rhino 8\System"
$gh    = "C:\Program Files\Rhino 8\Plug-ins\Grasshopper"
$fw    = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$out   = Join-Path $root "dist\Gribble"

if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force "$out\blender" | Out-Null

$refs = @("$rhino\RhinoCommon.dll", "$gh\Grasshopper.dll", "$gh\GH_IO.dll",
          "$rhino\Newtonsoft.Json.dll", "$fw\netstandard.dll",
          "System.dll", "System.Core.dll", "System.Drawing.dll", "System.Windows.Forms.dll")
$sources = Get-ChildItem "$root\src\grasshopper" -Recurse -Filter *.cs | ForEach-Object { $_.FullName }
$cscArgs = @("-nologo", "-target:library", "-optimize+", "-out:$out\Gribble.gha") +
           ($refs | ForEach-Object { "-r:$_" }) + $sources
& "$fw\csc.exe" @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Compile failed" }

# Ship the Blender engine next to the .gha (without Python caches).
Copy-Item "$root\src\blender\*" "$out\blender\" -Recurse -Force
Get-ChildItem "$out\blender" -Recurse -Directory -Filter __pycache__ | Remove-Item -Recurse -Force
Write-Host "Built $out"

if ($Install) {
    $lib = Join-Path $env:APPDATA "Grasshopper\Libraries\Gribble"
    New-Item -ItemType Directory -Force $lib | Out-Null
    # The plugin used to be called Breakpoint, then Termite: an old copy would load the same components twice.
    foreach ($oldName in "Breakpoint", "Termite") {
        $legacy = Join-Path $env:APPDATA "Grasshopper\Libraries\$oldName"
        if (Test-Path $legacy) {
            Get-ChildItem $legacy -Filter "*.gha" | ForEach-Object {
                try { Remove-Item $_.FullName -Force -ErrorAction Stop }
                catch { Rename-Item $_.FullName ($_.Name + ".old-" + (Get-Date -Format "yyyyMMddHHmmss")) }
            }
            Remove-Item -Recurse -Force $legacy -ErrorAction SilentlyContinue
            Write-Host "Removed the old $oldName install"
        }
    }
    # Clear old copies. A loaded plugin (Rhino, or a background Rhino.Compute) cannot be deleted,
    # but it can be renamed: Grasshopper only loads *.gha, so a renamed copy is ignored.
    Get-ChildItem $lib -Filter "*.gha.old-*" | ForEach-Object { Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue }
    $gha = Join-Path $lib "Gribble.gha"
    if (Test-Path $gha) {
        try { Remove-Item $gha -Force -ErrorAction Stop }
        catch { Rename-Item $gha ("Gribble.gha.old-" + (Get-Date -Format "yyyyMMddHHmmss")); Write-Host "Old plugin in use: moved aside" }
    }
    $engineDir = Join-Path $lib "blender"
    if (Test-Path $engineDir) { Remove-Item -Recurse -Force $engineDir }
    Copy-Item "$out\*" $lib -Recurse -Force
    Write-Host "Installed to $lib  (restart Rhino to load it)"
}
