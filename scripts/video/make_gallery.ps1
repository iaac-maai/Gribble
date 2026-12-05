# Renders the README's gallery: short Blender clips of different failures, each analysed by
# the plugin and simulated by the hidden Blender (no captions), as GIFs in media/readme/.
#   powershell -ExecutionPolicy Bypass -File scripts\video\make_gallery.ps1   (after scripts\build.ps1)
param([string]$Out = "")
$ErrorActionPreference = "Stop"
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (-not $Out) { $Out = Join-Path $root "media\readme" }
$tmp = Join-Path $env:TEMP "breakpoint_gallery"
$blender = "C:\Program Files\Blender Foundation\Blender 5.1\blender.exe"
$python = Join-Path $root ".venv\Scripts\python.exe"
New-Item -ItemType Directory -Force $Out, $tmp | Out-Null

# name, then make_video_data.ps1 arguments
$scenarios = @(
    @("gallery_corner_column", @("-Remove", "0")),
    @("gallery_core_wall",     @("-Remove", "10")),
    @("gallery_thin_slabs",    @("-Remove", "-1", "-Slab", "0.18")),
    @("gallery_slender_columns", @("-Remove", "-1", "-Column", "0.22"))
)
foreach ($s in $scenarios) {
    $name, $extra = $s
    $data = Join-Path $tmp "$name.json"
    $frames = Join-Path $tmp $name
    if (Test-Path $frames) { Remove-Item -Recurse -Force $frames }
    Write-Host "== $name"
    & powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "make_video_data.ps1") -Out $data @extra
    if ($LASTEXITCODE -ne 0) { throw "make_video_data failed for $name" }
    & $blender -b --factory-startup --python (Join-Path $PSScriptRoot "render_video.py") -- --data $data --out "$frames\x.mp4" --clip $frames 2>&1 |
        Select-String "CLIP|Error|Traceback"
    & $python (Join-Path $PSScriptRoot "make_gif.py") $frames (Join-Path $Out "$name.gif") all
    # The facts line for the README caption.
    & $python -c "import json,sys; f=json.load(open(sys.argv[1]))['facts']; print('   ', f['verdict'].splitlines()[0], '| first:', f['first_name'], f['first_how'], str(f['first_util'])+'%')" $data
}
