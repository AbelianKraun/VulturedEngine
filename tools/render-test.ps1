# Renders named Sandbox scenes in deterministic mode, reads each frame back from the swapchain, and compares it
# with the reference PNG in tests/render-references/. Fails (exit 1) when a scene is missing a reference, fails
# the comparison, or the app reports validation errors. -Update writes the references instead of comparing.
# Comparison limits and the references' dependence on the GPU are explained in the README ("Render tests").
param(
    # Scenes to run; default all. Names are the keys of $scenes below.
    [string[]]$Scene,
    # Rewrite the reference images from this run.
    [switch]$Update,
    # A pixel differs when a colour channel is off by more than this (0-255).
    [int]$Threshold = 8,
    # Largest fraction of differing pixels that still passes.
    [double]$MaxFraction = 0.002,
    # Lowest PSNR in dB that still passes.
    [double]$MinPsnr = 35,
    # Extra Sandbox arguments for every scene, e.g. '--exposure','1.3' to check the test notices a change.
    [string[]]$ExtraArgs = @(),
    # Where the fresh renders and difference images go.
    [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) 'vultured-render-test')
)
$ErrorActionPreference = 'Stop'
# GUI tests share one desktop: concurrent runs (e.g. parallel agents) would steal each other's focus and screen.
try { $guiLock = [Threading.Mutex]::new($false, 'Global\VulturedGuiTest') }
catch [UnauthorizedAccessException] { $guiLock = [Threading.Mutex]::new($false, 'Local\VulturedGuiTest') }
try { $null = $guiLock.WaitOne() } catch [System.Threading.AbandonedMutexException] {}

try {
    $root = Split-Path $PSScriptRoot -Parent
    $exe = Join-Path $root 'samples\Sandbox\bin\Debug\net11.0\Sandbox.exe'
    $compare = Join-Path $root 'tools\RenderCompare\bin\Debug\net11.0\RenderCompare.dll'
    $references = Join-Path $root 'tests\render-references'
    foreach ($file in $exe, $compare) {
        if (-not (Test-Path $file)) { throw "Missing ${file}: run 'dotnet build' first." }
    }

    # One entry per Sandbox scene (samples/Sandbox/Scenes), plus the effects scene aimed at the sun.
    $scenes = [ordered]@{
        'showcase'    = @('--scene', 'showcase', '--frames', '120')
        'materials'   = @('--scene', 'materials', '--frames', '60')
        'shared-materials' = @('--scene', 'shared-materials', '--frames', '60')
        'decals' = @('--scene', 'decals', '--frames', '60',
            '--input-script', '"wait 0.1;key F down;wait 0.1;key F up"')
        'projectors' = @('--scene', 'projectors', '--frames', '60',
            '--input-script', '"wait 0.1;key F down;wait 0.1;key F up"')
        'asset-formats' = @('--scene', 'asset-formats', '--frames', '60',
            '--input-script', '"wait 0.1;key M down;wait 0.1;key M up;wait 0.1;key M down;wait 0.1;key M up"')
        'compressed-textures' = @('--scene', 'compressed-textures', '--frames', '60')
        'compressed-textures-heatmap' = @('--scene', 'compressed-textures', '--frames', '60',
            '--input-script', '"wait 0.1;key H down;wait 0.1;key H up"')
        'displacement' = @('--scene', 'displacement', '--frames', '90')
        'advanced-materials' = @('--scene', 'advanced-materials', '--frames', '60')
        'custom-shaders' = @('--scene', 'custom-shaders', '--frames', '75')
        'lights'      = @('--scene', 'lights', '--frames', '60')
        'area-lights' = @('--scene', 'area-lights', '--frames', '60')
        'raytracing'  = @('--scene', 'raytracing', '--frames', '120')
        'shadows'     = @('--scene', 'shadows', '--frames', '30')
        'point-shadows' = @('--scene', 'point-shadows', '--frames', '90')
        'effects'     = @('--scene', 'effects', '--frames', '120')
        'sun'         = @('--scene', 'effects', '--look-at-sun', '--frames', '60')
        'terrain'     = @('--scene', 'terrain', '--frames', '60')
        'grass-field' = @('--scene', 'grass-field', '--frames', '120')
        'physics'     = @('--scene', 'physics', '--frames', '180')
        'ecs'         = @('--scene', 'ecs', '--frames', '60')
        'audio-ui'    = @('--scene', 'audio-ui', '--frames', '60')
        'video'       = @('--scene', 'video', '--frames', '60')
        'joints'      = @('--scene', 'joints', '--frames', '180')
        'colliders'   = @('--scene', 'colliders', '--frames', '180')
        'queries'     = @('--scene', 'queries', '--frames', '90')
        'web-queries' = @('--scene', 'web-queries', '--frames', '60')
        'splines'     = @('--scene', 'splines', '--frames', '90')
        'trails'      = @('--scene', 'trails', '--frames', '160')
        'animation'   = @('--scene', 'animation', '--frames', '60')
        'gui'         = @('--scene', 'gui', '--frames', '60')
        'painting'    = @('--scene', 'painting', '--frames', '60')
        'skinning'    = @('--scene', 'skinning', '--frames', '75')
        'ragdoll'     = @('--scene', 'ragdoll', '--frames', '75')
        'sky'         = @('--scene', 'sky', '--frames', '60')
        'fog'         = @('--scene', 'fog', '--frames', '60')
        'fog-clearing' = @('--scene', 'fog-clearing', '--frames', '90')
        'water'       = @('--scene', 'water', '--frames', '180')
        'ocean'       = @('--scene', 'ocean', '--frames', '180')
        'water-shapes' = @('--scene', 'water-shapes', '--frames', '240')
        'text3d'      = @('--scene', 'text3d', '--frames', '60')
        'cameras'     = @('--scene', 'cameras', '--frames', '60')
        'mirrors'     = @('--scene', 'mirrors', '--frames', '120')
        'screen-space'= @('--scene', 'screen-space', '--frames', '60')
        'post'        = @('--scene', 'post', '--frames', '90')
        # Still camera, no depth of field: only the spinning objects carry motion blur.
        'post-static' = @('--scene', 'post', '--frames', '90', '--input-script',
            '"wait 0.1;key C down;wait 0.05;key C up;key D down;wait 0.05;key D up"')
        'character'   = @('--scene', 'character', '--frames', '60')
        'weather'     = @('--scene', 'weather', '--frames', '90')
        # Snow settled (the preset blends over 3 s) under the thin cable: no dotted line of bare squares beneath it.
        'weather-snow' = @('--scene', 'weather', '--frames', '240',
            '--input-script', '"wait 0.1;key Number3 down;wait 0.1;key Number3 up"')
        'electric-arcs' = @('--scene', 'electric-arcs', '--frames', '150',
            '--input-script', '"wait 0.1;key K down;wait 0.1;key K up"')
        'authored-components' = @('--scene', 'authored-components', '--frames', '150')
        'vehicles'    = @('--scene', 'vehicles', '--frames', '90')
        'cloth'       = @('--scene', 'cloth', '--frames', '180')
        'toon'        = @('--scene', 'toon', '--frames', '60')
        'scripting'   = @('--scene', 'scripting', '--frames', '300')
        'entities'    = @('--scene', 'entities', '--frames', '90')
        'entities-overhead' = @('--scene', 'entities', '--frames', '90',
            '--input-script', '"wait 0.1;key C down;wait 0.1;key C up"')
        'runtime-meshes' = @('--scene', 'runtime-meshes', '--frames', '150')
        'runtime-meshes-terraced' = @('--scene', 'runtime-meshes', '--frames', '150',
            '--input-script', '"wait 0.5;key T down;wait 0.1;key T up"')
        'scene-loading' = @('--scene', 'scene-loading', '--frames', '60')
        'baking' = @('--scene', 'baking', '--frames', '120')
    }
    $names = if ($Scene) { $Scene } else { $scenes.Keys }
    foreach ($name in $names) { if (-not $scenes.Contains($name)) { throw "Unknown scene '$name'. Known: $($scenes.Keys -join ', ')" } }

    New-Item -ItemType Directory -Force $OutDir, $references | Out-Null
    $failed = @()

    foreach ($name in $names) {
        $shot = Join-Path $OutDir "$name.png"
        $log = Join-Path $OutDir "$name.log"
        Remove-Item $shot -ErrorAction Ignore
        $sandboxArgs = @($scenes[$name]) + @('--deterministic', '--screenshot', $shot) + $ExtraArgs

        # The Sandbox occasionally fails to start right after the previous one exited, so retry.
        for ($try = 1; ; $try++) {
            $p = Start-Process $exe -ArgumentList $sandboxArgs -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err"
            if (-not $p.WaitForExit(120000)) { $p.Kill(); throw "${name}: Sandbox did not exit within 120 s." }
            if (Test-Path $shot) { break }
            if ($try -ge 3) { Get-Content $log, "$log.err"; throw "${name}: Sandbox produced no screenshot (exit $($p.ExitCode))." }
            Start-Sleep -Seconds 2
        }
        $output = Get-Content $log -Raw
        $validation = if ($output -match 'validation errors: (\d+)') { [int]$Matches[1] } else { -1 }
        if ($p.ExitCode -ne 0 -or $validation -ne 0) {
            Write-Host "FAIL $name : Sandbox exit $($p.ExitCode), validation errors: $validation"
            $failed += $name
            continue
        }

        if ($name -eq 'asset-formats' -and $output -notmatch 'Asset format demo: mesh swap completed') {
            Write-Host "FAIL $name : the Behaviour did not swap the mesh"
            $failed += $name
            continue
        }
        if ($name -eq 'decals' -and ($output -notmatch 'Decal demo: Behaviour spawned an impact' -or
                $output -notmatch 'Last frame: .*VisibleDecals = 5\b')) {
            Write-Host "FAIL $name : expected four authored decals and one impact from the Behaviour"
            $failed += $name
            continue
        }

        if ($name -eq 'projectors' -and ($output -notmatch 'Projector demo: Behaviour set FoV 30 and intensity 520' -or
                $output -notmatch 'Last frame: .*VisibleProjectors = 2, ProjectorShadowMaps = 2\b')) {
            Write-Host "FAIL $name : expected the Behaviour optics change and two rendered projector shadow maps"
            $failed += $name
            continue
        }
        if ($name -eq 'fog-clearing' -and $output -notmatch 'Fog clearing demo: Behaviour added a Clear box clearing 0\.95 of the fog\.') {
            Write-Host "FAIL $name : expected the Behaviour to add the clearing volume"
            $failed += $name
            continue
        }
        if ($name -eq 'electric-arcs' -and $output -notmatch 'Electric arc demo: 144 rendered segments\.') {
            Write-Host "FAIL $name : expected three arcs with branches after the Behaviour disabled sparks"
            $failed += $name
            continue
        }

        $reference = Join-Path $references "$name.png"
        if ($Update) {
            Copy-Item $shot $reference -Force
            Write-Host "UPDATED $name -> $reference"
            continue
        }
        if (-not (Test-Path $reference)) {
            Write-Host "FAIL $name : no reference at $reference (run with -Update)"
            $failed += $name
            continue
        }
        $diff = Join-Path $OutDir "$name.diff.png"
        $line = & dotnet $compare $reference $shot --diff $diff --threshold $Threshold --max-fraction $MaxFraction --min-psnr $MinPsnr
        $code = $LASTEXITCODE
        Write-Host "$line  [$name; validation errors: $validation]"
        if ($code -ne 0) { $failed += $name }
    }

    Write-Host "Images in $OutDir"
    if ($failed) { Write-Host "Render test FAILED: $($failed -join ', ')"; exit 1 }
    Write-Host $(if ($Update) { 'References updated.' } else { 'Render test passed.' })
}
finally { $guiLock.ReleaseMutex() }
