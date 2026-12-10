# Builds the native PhysX 5 library the MagicPhysX binding needs and copies it to src/Vultured/native/win-x64/.
# The NuGet package ships only the managed half, so this runs once per machine (and again after -Force).
# tools/physx-patches adds PhysX Vehicle2 and Vultured's C shim (engine_vehicle_*) for VehicleBackend.PhysX.
# Needs git, cargo (Rust) and the Visual Studio C++ tools. Idempotent: reuses the clone and cargo's incremental build.
param([switch]$Force)
$ErrorActionPreference = 'Stop'

$repoUrl = 'https://github.com/Cysharp/MagicPhysX'
$tag = '1.0.0'
$commit = '241d059094c22148c2913050ca9da571eb3aed76'

$root = Split-Path $PSScriptRoot -Parent
$deps = Join-Path $env:LOCALAPPDATA 'Vultured\deps'
$clone = Join-Path $deps 'MagicPhysX'
$crate = Join-Path $clone 'src\libmagicphysx'
$patches = Join-Path $PSScriptRoot 'physx-patches'
$dest = Join-Path $root 'src\Vultured\native\win-x64\libmagicphysx.dll'

function Fail($message) { Write-Error $message -ErrorAction Stop }
function Invoke-Native($what, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE -ne 0) { Fail "$what failed (exit code $LASTEXITCODE)." }
}

if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Fail 'git is not on PATH: install Git for Windows.' }
if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
    Fail 'cargo is not on PATH: install Rust from https://rustup.rs (the stable toolchain, MSVC target) and reopen the shell.'
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = if (Test-Path $vswhere) {
    & $vswhere -latest -prerelease -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
if (-not $vs) {
    Fail 'The Visual Studio C++ toolchain was not found: install the "Desktop development with C++" workload (MSVC v14x x64/x86 build tools), then rerun.'
}

New-Item -ItemType Directory -Force $deps | Out-Null
if (-not (Test-Path (Join-Path $clone '.git'))) {
    Invoke-Native 'git clone' { git clone $repoUrl $clone }
}
$head = (git -C $clone rev-parse HEAD).Trim()
if ($head -ne $commit) {
    Invoke-Native 'git fetch' { git -C $clone fetch --tags origin }
    Invoke-Native "git checkout $tag" { git -C $clone checkout --quiet $tag }
    $head = (git -C $clone rev-parse HEAD).Trim()
    if ($head -ne $commit) { Fail "Tag $tag resolved to $head, expected $commit." }
}
"MagicPhysX $tag at $($head.Substring(0, 7)) in $clone"

# Local fixes for the archived repository, applied once (a patch that reverses cleanly is already in).
if (Test-Path $patches) {
    # A clone patched by an older version of these files goes back to the tagged sources first.
    $files = @(Get-ChildItem $patches -Filter *.patch | Sort-Object Name)
    $applied = @(foreach ($patch in $files) {
        git -C $clone apply --reverse --check --ignore-space-change $patch.FullName 2>$null
        if ($LASTEXITCODE -eq 0) { $patch.Name }
    })
    if ($applied.Count -eq $files.Count) { "Patches already applied: $($applied -join ', ')"; $files = @() }
    else { Invoke-Native 'git checkout' { git -C $clone checkout --quiet -- . } }
    foreach ($patch in $files) {
        Invoke-Native "patch $($patch.Name)" { git -C $clone apply --ignore-space-change $patch.FullName }
        "Patch $($patch.Name): applied"
    }
    # The repository gitignores Cargo.lock; ours pins the dependency versions this build was verified with.
    $lock = Join-Path $patches 'Cargo.lock'
    if (Test-Path $lock) { Copy-Item $lock (Join-Path $crate 'Cargo.lock') -Force }
    # The PhysX Vehicle2 C shim that 0001-vehicle2.patch's build.rs compiles, and the Rust module that exports it.
    $vehicle2 = Join-Path $patches 'vehicle2'
    if (Test-Path $vehicle2) {
        $target = Join-Path $crate 'vehicle2'
        New-Item -ItemType Directory -Force $target | Out-Null
        foreach ($file in Get-ChildItem $vehicle2 -File) {
            $copy = Join-Path $target $file.Name
            if ((Test-Path $copy) -and (Get-FileHash $copy).Hash -eq (Get-FileHash $file.FullName).Hash) { continue }
            Copy-Item $file.FullName $copy -Force
            # Copy-Item keeps the source's timestamp, which can be older than the last build: cargo would skip it.
            (Get-Item $copy).LastWriteTime = Get-Date
        }
    }
}

Push-Location $crate
try {
    if ($Force) { Invoke-Native 'cargo clean' { cargo clean } }
    Invoke-Native 'cargo build --release' { cargo build --release }
} finally { Pop-Location }

# The Rust crate is named "magicphysx", so cargo emits magicphysx.dll; the binding loads libmagicphysx.dll.
$built = Join-Path $crate 'target\release\magicphysx.dll'
if (-not (Test-Path $built)) { Fail "cargo succeeded but $built is missing." }
# The export name table holds each exported name as plain ASCII; the Vehicle2 backend needs all of them.
$image = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($built))
$vehicleExports = 'engine_vehicle_abi', 'engine_vehicle_create', 'engine_vehicle_destroy', 'engine_vehicle_set_params',
    'engine_vehicle_set_frictions', 'engine_vehicle_reset', 'engine_vehicle_step'
$missing = $vehicleExports | Where-Object { -not $image.Contains("$_`0") }
if ($missing) { Fail "$built lacks the PhysX Vehicle2 exports: $($missing -join ', ')." }
"PhysX Vehicle2 exports present ($($vehicleExports.Count))"
New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
Copy-Item $built $dest -Force
"Copied $dest ($([math]::Round((Get-Item $dest).Length / 1MB, 1)) MB)"

# Report what was built, from Cargo.lock and the physx-sys sources cargo unpacked.
$lockText = Get-Content (Join-Path $crate 'Cargo.lock') -Raw
$sysVersion = [regex]::Match($lockText, 'name = "physx-sys"\s+version = "([^"]+)"').Groups[1].Value
$cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $HOME '.cargo' }
$versionHeader = Get-ChildItem (Join-Path $cargoHome 'registry\src') -Directory -ErrorAction SilentlyContinue |
    ForEach-Object { Join-Path $_.FullName "physx-sys-$sysVersion\physx\physx\include\foundation\PxPhysicsVersion.h" } |
    Where-Object { Test-Path $_ } | Select-Object -First 1
$physx = if ($versionHeader) {
    $h = Get-Content $versionHeader -Raw
    ('MAJOR', 'MINOR', 'BUGFIX' | ForEach-Object { [regex]::Match($h, "PX_PHYSICS_VERSION_$_\s+(\d+)").Groups[1].Value }) -join '.'
} else { 'unknown' }
"Built physx-sys $sysVersion (NVIDIA PhysX $physx)"
