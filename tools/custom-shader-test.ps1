# Rewrites disposable copies of the GLSL files while the Sandbox renders.
param(
    [switch]$Hdr,
    [switch]$NoFxaa
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'samples/Sandbox/bin/Debug/net11.0/Sandbox.exe'
$compare = Join-Path $root 'tools/RenderCompare/bin/Debug/net11.0/RenderCompare.dll'
$mode = if ($Hdr) { 'hdr' } elseif ($NoFxaa) { 'ldr-no-fxaa' } else { 'ldr' }
$output = Join-Path $root "artifacts/custom-shaders/reload-$mode"
$sources = Join-Path $root 'samples/Sandbox/Assets/Shaders'
foreach ($file in $exe, $compare) {
    if (-not (Test-Path $file)) { throw "Missing $file. Run dotnet build first." }
}

$guiLock = New-Object System.Threading.Mutex($false, 'Global\VulturedGuiTest')
try { $null = $guiLock.WaitOne() } catch [System.Threading.AbandonedMutexException] {}
try {
    $folder = Join-Path $output 'sources'
    New-Item -ItemType Directory -Force $folder | Out-Null
    $material = Join-Path $folder 'dissolve.glsl'
    $post = Join-Path $folder 'crt.glsl'
    $materialSource = [IO.File]::ReadAllText((Join-Path $sources 'dissolve.glsl'))
    $postSource = [IO.File]::ReadAllText((Join-Path $sources 'crt.glsl'))

    function Wait-Log($process, $log, $pattern) {
        $deadline = [Diagnostics.Stopwatch]::StartNew()
        while ($deadline.Elapsed.TotalSeconds -lt 30) {
            if ((Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue) -match $pattern) { return }
            if ($process.HasExited) { break }
            Start-Sleep -Milliseconds 35
        }
        throw "Expected '$pattern' in $log"
    }

    function Run-Scene($name, [switch]$BreakShaders, [switch]$RecoverShaders) {
        Copy-Item (Join-Path $sources '*.glsl') $folder -Force
        $shot = Join-Path $output "$name.png"
        $stdout = Join-Path $output "$name.log"
        $stderr = Join-Path $output "$name.err.log"
        Remove-Item -LiteralPath $shot -ErrorAction SilentlyContinue
        # The materials scene's shader station, with its CRT filter turned on.
        $arguments = @('--scene', 'materials', '--frames', '240', '--deterministic',
            '--input-script', '"wait 0.1;key Number4 down;wait 0.1;key Number4 up;wait 0.1;key C down;wait 0.1;key C up"',
            '--custom-shader-dir', "`"$folder`"", '--screenshot', "`"$shot`"")
        if ($Hdr) { $arguments += '--custom-post-hdr' }
        if ($NoFxaa) { $arguments += '--no-fxaa' }
        $process = Start-Process $exe -ArgumentList $arguments -PassThru `
            -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        try {
            if ($BreakShaders) {
                Wait-Log $process $stdout "Scene 'materials' loaded"
                [IO.File]::WriteAllText($material, "`n`n`nnot_valid_glsl`n$materialSource")
                [IO.File]::WriteAllText($post, "`n`nnot_valid_glsl`n$postSource")
                Wait-Log $process $stderr 'dissolve\.glsl:4:'
                Wait-Log $process $stderr 'crt\.glsl:3:'
                if ($RecoverShaders) {
                    [IO.File]::WriteAllText($material, $materialSource.Replace('o.albedo *= 0.6 + 0.65 * noise;',
                        'o.albedo = vec3(0.05, 0.8, 0.3);'))
                    [IO.File]::WriteAllText($post, $postSource.Replace(' * mask, 1.0);', ' * mask * vec3(0.6, 1.0, 0.75), 1.0);'))
                    Wait-Log $process $stdout 'Reloaded custom shader .*dissolve\.glsl.*version 2'
                    Wait-Log $process $stdout 'Reloaded custom shader .*crt\.glsl.*version 2'
                }
            }
            if (-not $process.WaitForExit(60000)) { throw 'Sandbox did not finish in 60 seconds.' }
            if ($process.ExitCode -ne 0 -or -not (Test-Path $shot) -or
                (Get-Content -LiteralPath $stdout -Raw) -notmatch 'Frames: 240, validation errors: 0') {
                throw "Sandbox verification failed (exit $($process.ExitCode)). See $stdout and $stderr."
            }
            if ($BreakShaders -and -not $RecoverShaders -and (Get-Content -LiteralPath $stdout -Raw) -match 'Reloaded custom shader') {
                throw 'An invalid edit replaced a pipeline.'
            }
        }
        finally {
            if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
            $process.Dispose()
        }
        return $shot
    }

    $baseline = Run-Scene baseline
    $broken = Run-Scene broken -BreakShaders
    $reloaded = Run-Scene reloaded -BreakShaders -RecoverShaders
    & dotnet $compare $baseline $broken --threshold 0 --max-fraction 0
    if ($LASTEXITCODE -ne 0) { throw 'An invalid edit changed the captured image.' }
    $difference = & dotnet $compare $baseline $reloaded --threshold 8 --max-fraction 0.05 --min-psnr 0
    if ($LASTEXITCODE -ne 1) { throw 'The reloaded image did not differ enough from the baseline.' }
    Write-Host ($difference -replace '^FAIL', 'Changed')
    Write-Host "Custom shader reload passed ($mode, 0 validation errors). Images and diagnostics in $output"
}
finally {
    if ($folder) { Copy-Item (Join-Path $sources '*.glsl') $folder -Force }
    $guiLock.ReleaseMutex()
    $guiLock.Dispose()
}
