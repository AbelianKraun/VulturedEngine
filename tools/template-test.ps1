# Makes a project from each 2D template and runs it for real: compiles the scripts, checks the Problems list, runs its tests, plays
# 300 frames with validation, exports it for the desktop and runs the exported game. The platformer is also played to
# the end with tests/templates/2d-platformer.input, compared with its reference image and exported for the web.
# -FromGit makes the projects from a Git repository with the same templates, as a user's own template would.
# Build first: dotnet build Vultured.slnx
param(
    [string[]]$Template = @('2d-empty', '2d-platformer'),
    [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) 'vultured-template-test'),
    [switch]$Update,
    [switch]$SkipExport,
    [switch]$FromGit
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$editor = Join-Path $root 'src/Vultured.Editor/bin/Debug/net11.0/Vultured.Editor.exe'
$compare = Join-Path $root 'tools/RenderCompare/bin/Debug/net11.0/RenderCompare.dll'
$references = Join-Path $root 'tests/render-references'
foreach ($file in $editor, $compare) { if (-not (Test-Path $file)) { throw "Missing $file. Run dotnet build first." } }

$failed = @()
function Check([string]$Name, [bool]$Pass, [string]$Detail) {
    Write-Host "$(if ($Pass) { 'PASS' } else { 'FAIL' }) $Name $Detail"
    if (-not $Pass) { $script:failed += $Name }
}
function Invoke-Editor { (& $editor @args 2>&1 | Out-String) }
function Test-Run([string]$Name, [string]$Log, [int]$Frames = 300) {
    # A window that was closed early drew fewer frames.
    $pass = $LASTEXITCODE -eq 0 -and $Log -match "Frames: $Frames, validation errors: 0\b"
    Check $Name $pass ([regex]::Match($Log, 'Frames: .*').Value.Trim())
    if (-not $pass) { Show-End $Log }
}
# What the program said last, which is where it says why it stopped.
function Show-End([string]$Log) { ($Log.Trim() -split '\r?\n' | Select-Object -Last 25) | ForEach-Object { Write-Host "    $_" } }

$guiLock = New-Object System.Threading.Mutex($false, 'Global\VulturedGuiTest')
try { $null = $guiLock.WaitOne() } catch [System.Threading.AbandonedMutexException] {}
$muted = $env:VULTURED_MUTE
try {
    $env:VULTURED_MUTE = '1'
    if ($FromGit) {
        $source = Join-Path $OutDir "source-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
        New-Item -ItemType Directory -Force $source | Out-Null
        foreach ($id in $Template) { Copy-Item (Join-Path $root "templates/$id") $source -Recurse }
        git -C $source init --quiet
        git -C $source add --all
        git -C $source -c user.name=Test -c user.email=test@localhost commit --quiet -m Templates
        if ($LASTEXITCODE -ne 0) { throw 'The repository with the templates could not be made.' }
    }
    foreach ($id in $Template) {
        # A new folder each run, so nothing has to be deleted first.
        $project = Join-Path $OutDir "$id-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
        $from = $FromGit ? @('--template', $source, '--folder', $id) : @('--template', $id)
        $log = Invoke-Editor init $project 'Template Test' @from
        if ($LASTEXITCODE -ne 0) { throw $log }

        $log = Invoke-Editor call $project script_compile '{}'
        Check "$id scripts" ($log -match '0 Warning\(s\)' -and $log -match '0 Error\(s\)') 'compile without warnings'
        $log = Invoke-Editor call $project problems_list '{}'
        Check "$id problems" ($log -match '"problems":\[\]') 'the list is empty'

        $log = Invoke-Editor call $project tests_run '{"validation":true}'
        $pass = $LASTEXITCODE -eq 0
        Check "$id tests" $pass ([regex]::Match($log, '"total":\d+,"passed":\d+').Value)
        if (-not $pass) { Show-End $log }

        $shot = Join-Path $project 'first-screen.png'
        Test-Run "$id play" (Invoke-Editor play $project --frames 300 --size 1280x720 --validation --screenshot $shot)
        Check "$id play problems" ((Get-Content (Join-Path $project 'Library/problems.json') -Raw).Trim() -eq '[]') 'none while it runs'

        $reference = Join-Path $references "template-$id.png"
        if ($Update) { Copy-Item $shot $reference -Force; Write-Host "UPDATED $reference" }
        else {
            $result = dotnet $compare $reference $shot --diff (Join-Path $project 'first-screen.diff.png')
            Check "$id first screen" ($LASTEXITCODE -eq 0) $result
        }

        if ($id -eq '2d-platformer') {
            $log = Invoke-Editor play $project --frames 1000 --size 1280x720 --validation --input-script (Join-Path $root 'tests/templates/2d-platformer.input')
            Test-Run "$id walkthrough" $log 1000
            Check "$id completed" ($log -match 'Level complete: 18 of 18') ([regex]::Match($log, 'Level complete.*').Value.Trim())
        }
        if ($SkipExport) { continue }

        $log = Invoke-Editor call $project build_export '{"output":"Builds/Windows","runtime":"win-x64","configuration":"Release"}'
        $game = Join-Path $project 'Builds/Windows/Template Test.exe'
        Check "$id desktop export" ($LASTEXITCODE -eq 0 -and $log -match '"warnings":\[\]' -and (Test-Path $game)) $game
        if (Test-Path $game) { Test-Run "$id exported game" (& $game --frames 300 --validation 2>&1 | Out-String) }

        if ($id -eq '2d-platformer') {
            $log = Invoke-Editor call $project build_export '{"output":"Builds/Web","runtime":"browser-wasm","configuration":"Release"}'
            $page = Join-Path $project 'Builds/Web/index.html'
            Check "$id web export" ($LASTEXITCODE -eq 0 -and $log -match '"warnings":\[\]' -and (Test-Path $page)) $page
        }
    }
}
finally {
    $env:VULTURED_MUTE = $muted
    $guiLock.ReleaseMutex()
    $guiLock.Dispose()
}
if ($failed) { Write-Host "`nFailed: $($failed -join ', ')"; exit 1 }
Write-Host "`nAll template checks passed."
