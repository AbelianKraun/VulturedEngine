# Builds the Sandbox, runs the selected scenes for a fixed number of frames without vsync,
# and prints the median and 95th percentile of each GPU pass and CPU phase (first 60 frames excluded).
param(
    [int]$Frames = 3000,
    [ValidateSet('Release', 'Debug')] [string]$Configuration = 'Release',
    # Keeps vsync on, to compare with the capped frame rate.
    [switch]$VSync,
    # Prints Markdown tables, for docs/PERFORMANCE.md.
    [switch]$Markdown,
    # Scene names to measure.
    [string[]]$Scene = @('showcase', 'lighting', 'terrain', 'animation', 'weather'),
    [int]$Width = 1280,
    [int]$Height = 720,
    [string[]]$ExtraArgs = @()
)
$ErrorActionPreference = 'Stop'
# GUI tests share one desktop: concurrent runs (e.g. parallel agents) would steal each other's focus and screen.
try { $guiLock = [Threading.Mutex]::new($false, 'Global\VulturedGuiTest') }
catch [UnauthorizedAccessException] { $guiLock = [Threading.Mutex]::new($false, 'Local\VulturedGuiTest') }
try { $null = $guiLock.WaitOne() } catch [System.Threading.AbandonedMutexException] {}
$root = Split-Path $PSScriptRoot -Parent
dotnet build (Join-Path $root 'samples\Sandbox\Sandbox.csproj') -c $Configuration --nologo -v q | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
$exe = Join-Path $root "samples\Sandbox\bin\$Configuration\net11.0\Sandbox.exe"
$log = Join-Path ([IO.Path]::GetTempPath()) "vultured-perf-$PID"

$c = [Globalization.CultureInfo]::InvariantCulture
$failed = $false
foreach ($sceneName in $Scene) {
    $arguments = @('--frames', $Frames, '--scene', $sceneName, '--width', $Width, '--height', $Height, '--borderless')
    if (-not $VSync) { $arguments += '--no-vsync' }
    $arguments += $ExtraArgs
    $p = Start-Process $exe -ArgumentList $arguments -PassThru `
        -RedirectStandardOutput "$log.out" -RedirectStandardError "$log.err"
    if (-not $p.WaitForExit(300000)) { $p.Kill(); throw "Sandbox ($sceneName) did not exit within 300 s." }
    $out = Get-Content "$log.out"
    Get-Content "$log.err" | Where-Object { $_ -notmatch 'EOSOverlayVkLayer' } | Out-Host
    Remove-Item "$log.out", "$log.err"
    if ($p.ExitCode -ne 0 -or -not ($out -match "Frames: $Frames, validation errors: 0$") -or -not ($out -like "*Scene '$sceneName' loaded*")) {
        Write-Host "FAIL $sceneName did not complete as requested."
        $failed = $true
    }

    "== $sceneName scene, $Configuration, $Frames frames, exit=$($p.ExitCode)"
    $out | Where-Object { $_ -match 'GPU:|Present mode|validation errors|Grass field:' }
    if ($sceneName -eq 'weather') { $out | Where-Object { $_ -match 'Electric arc demo:' } }
    if ($sceneName -in @('surfaces', 'lighting')) { $out | Where-Object { $_ -match 'Last frame:' } }
    $rows = foreach ($line in $out | Where-Object { $_ -match '^\[Info\] timing: ' -or $_ -match '^timing: ' }) {
        $f = ($line -replace '^.*timing: ', '') -split ' \| '
        [pscustomobject]@{ Group = $f[0]; Name = $f[1]; Median = [double]$f[2]; P95 = [double]$f[3]; Samples = [int]$f[4] }
    }
    if ($Markdown) {
        '| Gruppo | Voce | Mediana (ms) | p95 (ms) |'
        '|---|---|---:|---:|'
        foreach ($r in $rows) { [string]::Format($c, '| {0} | {1} | {2:F3} | {3:F3} |', $r.Group, $r.Name, $r.Median, $r.P95) }
    } else {
        $rows | Format-Table Group, Name, @{ L = 'Median ms'; E = { $_.Median.ToString('F3', $c) }; A = 'Right' },
            @{ L = 'p95 ms'; E = { $_.P95.ToString('F3', $c) }; A = 'Right' }, Samples -AutoSize | Out-String
    }
}
if ($failed) { exit 1 }
