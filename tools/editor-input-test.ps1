#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$editor = Join-Path $root 'src/Vultured.Editor/bin/Debug/net11.0/Vultured.Editor.exe'
if (!(Test-Path $editor)) { throw "Build Vultured.slnx in Debug first. Missing $editor" }
$work = Join-Path $root "artifacts/editor-input-test/$([guid]::NewGuid().ToString('N'))"
$project = Join-Path $work 'Editor Test'
$profilePath = Join-Path $work 'AppData'
$recent = Join-Path $profilePath 'Vultured Editor/recent-projects.json'
$null = [IO.Directory]::CreateDirectory((Split-Path $recent -Parent))
Write-Host "Testing $editor"
Write-Host "Projects, input scripts, logs and screenshots in $work"

function Invoke-EditorProcess([string]$Name, [string[]]$Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new($editor)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.Environment['VULTURED_LOCAL_APP_DATA'] = $profilePath
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $timedOut = !$process.WaitForExit(90000)
        if ($timedOut) { $process.Kill($true); $process.WaitForExit() }
        $log = $stdout.Result + $stderr.Result
        $log | Set-Content -LiteralPath "$work/$Name.log"
        Write-Host "$Name (exit $($process.ExitCode))"
        if ($timedOut) { throw "$Name timed out after 90 seconds." }
        if ($process.ExitCode -ne 0) { throw "$Name failed. See $work/$Name.log" }
        $errors = $log -split '\r?\n' | Where-Object { $_ -match '^\[Error\]' -and $_ -notmatch 'EOSOverlayVkLayer' }
        if ($errors) { throw "$Name reported errors. $errors" }
        return $log
    }
    finally { $process.Dispose() }
}

function Get-EditorSteps([string[]]$Steps) {
    $holdThreeFrames = @('wait 0') * 3
    'wait 0.1'
    foreach ($step in $Steps) {
        if ($step -match '^click (\d+ \d+)$') {
            "mouse $($Matches[1])", 'wait 0.04', 'button Left down'
            $holdThreeFrames
            'button Left up', 'wait 0.05'
        }
        elseif ($step -match '^type ') { $step, 'wait 0.04' }
        elseif ($step -match '^(wait|mouse|button) ') { $step }
        else {
            $keys = $step.Split('+')
            foreach ($key in $keys) { "key $key down" }
            $holdThreeFrames
            [array]::Reverse($keys)
            foreach ($key in $keys) { "key $key up" }
            'wait 0.04'
        }
    }
}

function Test-EditorInput([string]$Name, [string[]]$Steps, [string[]]$Expect,
    [string]$Size = '1440x900', [switch]$Play, [switch]$Launcher) {
    $file = Join-Path $work $Name
    Get-EditorSteps $Steps | Set-Content -LiteralPath "$file.input"
    $arguments = if ($Launcher) { @('launcher') } else { @('edit', $project, 'Main') }
    $arguments = @($arguments) + @('--size', $Size, '--validation', '--frames', '100', '--input-script', "$file.input", '--screenshot', "$file.png")
    if ($Play) { $arguments += '--play-on-start' }
    $log = Invoke-EditorProcess $Name $arguments
    foreach ($pattern in $Expect + @('Frames: 100, validation errors: 0', "Screenshot: .+\($Size\)")) {
        if ($log -cnotmatch $pattern) { throw "$Name missing '$pattern'. See $file.log" }
    }
    if ((Get-Item -LiteralPath "$file.png").Length -eq 0) { throw "$Name has an empty screenshot." }
    if ($Launcher -and ([regex]::Matches($log, 'Frames: \d+, validation errors: 0')).Count -ne 2) {
        throw 'Expected both the launcher window and the editor to exit cleanly.'
    }
}

$guiLock = [Threading.Mutex]::new($false, 'Global\VulturedGuiTest')
try { $null = $guiLock.WaitOne() } catch [Threading.AbandonedMutexException] {}
try {
    $null = Invoke-EditorProcess 'init' @('init', $project, 'Editor Test')
    '{"autoCompile":false}' | Set-Content -LiteralPath "$project/.editor-preferences.json"
    $cube = 'click 78 256'
    $rename = @($cube, 'click 1169 141', 'ControlLeft+A', 'type Atlas Station')
    Test-EditorInput 'rename' ($rename + 'click 1118 172') @('Selected: Atlas Station at', 'Nodes: 7, undo steps: 1')
    Test-EditorInput 'cancel' ($rename + 'Escape') @('Selected: Cube at', 'Nodes: 7, undo steps: 0')
    Test-EditorInput 'undo' ($rename + @('click 1118 172', 'ControlLeft+Z')) @('Selected: Cube at', 'undo steps: 0')
    Test-EditorInput 'delete-cancel' @($cube, 'Delete', 'Escape', 'ControlLeft+D') 'Nodes: 8, undo steps: 1'
    Test-EditorInput 'command' @('ControlLeft+K', 'type tool', 'Down', 'Down', 'Enter') 'tool Rotate,'
    Test-EditorInput 'find-node-keyboard-only' @('ControlLeft+F', 'type cube', 'Enter') @('Selected: Cube at', 'Inspector: Object')
    Test-EditorInput 'find-script-keyboard-only' @('ControlLeft+L', 'type rotate', 'Enter') @('Inspector: Asset', 'Asset: Assets/Scripts/Rotate.cs') -Size 480x320
    Test-EditorInput 'inspect-keyboard-only' @(
        'ControlLeft+F', 'type cube', 'Enter', 'ControlLeft+I', 'ControlLeft+F', 'type ground', 'Enter', 'ControlLeft+I'
    ) @('Selected: Ground at', 'Inspector: Object') -Size 600x480
    Test-EditorInput 'group' @(
        'click 85 140', 'type t:mesh', 'click 85 191', 'ControlLeft+A', 'ControlLeft+K', 'type group', 'Enter'
    ) @('Selected: Group at .+, children 4', 'Nodes: 8, undo steps: 1')
    Test-EditorInput 'play' @(
        'ControlLeft+P', 'wait 0.1', 'ControlLeft+P', 'wait 0.5', 'ControlLeft+ShiftLeft+P', 'ControlLeft+AltLeft+P'
    ) @('Returned to editing', 'Play frames: [1-9]\d*, paused: True') -Play
    Test-EditorInput 'build' @('click 505 45', 'click 310 92', 'ControlLeft+A', 'type Test export', 'click 109 442') 'Build settings saved' -Size 600x480
    $manifest = Get-ChildItem -LiteralPath $project -Filter '*.vulturedproj'
    if ((Get-Content -LiteralPath $manifest.FullName -Raw | ConvertFrom-Json).build.name -cne 'Test export') {
        throw 'The compact build form did not persist the product name.'
    }

    # The window shows a new layer in the frame that adds it.
    $controller = "$project/Assets/Hero.animator"
    '{}' | Set-Content -LiteralPath $controller
    Test-EditorInput 'animator-layer' @('click 377 750', 'click 377 750', 'wait 0.2', 'click 204 273', 'wait 0.2') 'undo steps: 0'
    if (@((Get-Content -LiteralPath $controller -Raw | ConvertFrom-Json).layers).Count -ne 1) { throw 'The animator controller has no new layer.' }
    Remove-Item -LiteralPath $controller

    $broken = [IO.Directory]::CreateDirectory("$work/Broken").FullName
    '{"name":"Broken","startupScene":"Main","version":999}' | Set-Content -LiteralPath "$broken/Broken.vulturedproj"
    @(@{ name = 'Broken'; folder = $broken }, @{ name = 'Editor Test'; folder = $project }) |
        ConvertTo-Json | Set-Content -LiteralPath $recent
    Test-EditorInput 'launcher' @(
        'ControlLeft+F', 'type Broken', 'Enter', 'ControlLeft+F', 'ControlLeft+A', 'type Editor Test', 'Enter'
    ) 'Nodes: 7, undo steps: 0' -Size 1100x680 -Launcher

    Test-EditorInput 'material' @('click 32 690', 'type Sapphire', 'click 94 585') 'Created Assets/Sapphire.material.json'
    if (!(Test-Path -LiteralPath "$project/Assets/Sapphire.material.json")) { throw 'Material missing on disk.' }
    Test-EditorInput 'drag-undo' @(
        'ControlLeft+L', 'type Sapphire', 'mouse 283 751', 'wait 0.04', 'button Left down', 'wait 0.06',
        'mouse 305 716', 'wait 0.08', 'mouse 660 364', 'wait 0.18', 'button Left up', 'wait 0.08', 'ControlLeft+Z'
    ) @('Assigned Sapphire.material.json to Cube', 'Nodes: 7, undo steps: 0')
    Test-EditorInput 'scene' @('click 166 112', 'click 55 166', 'type Dusk', 'Enter') 'Opened Dusk'
    if (!(Test-Path -LiteralPath "$project/Scenes/Dusk.scene.json")) { throw 'Scene missing on disk.' }

    $terrain = @('click 1151 108', 'click 1170 139', 'type terrain', 'click 1112 200', 'wait 0.1', 'click 1290 228', 'ControlLeft+A')
    Test-EditorInput 'invalid-samples' ($terrain + @('type 128', 'Enter')) 'Nodes: 7, undo steps: 1'
    Test-EditorInput 'terrain' ($terrain + @('type 257', 'Enter', 'ControlLeft+S')) 'Nodes: 7, undo steps: 2'
    if ((Get-Content -LiteralPath "$project/Scenes/Main.scene.json" -Raw | ConvertFrom-Json).landscape.samples -ne 257) {
        throw 'The saved scene does not contain the new terrain resolution.'
    }
    $count = (Get-ChildItem -LiteralPath $work -Filter '*.input').Count
    if ($count -ne 18) { throw "Expected 18 input scenarios, ran $count." }
    Write-Host "PASS $count editor input scenarios"
}
finally {
    $guiLock.ReleaseMutex()
    $guiLock.Dispose()
}
