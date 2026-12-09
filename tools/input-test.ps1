# Runs the Sandbox four times with simulated input (--input-script), so it never moves the real mouse or presses real keys:
#  1. holds W, then right-drags over the 3D scene: the camera must move and turn.
#  2. right-drags starting over the ImGui "Vultured" window: the camera must do neither.
#  3. pushes a gamepad's left stick forward and right stick right: the camera must move and turn.
#  4. uses gamepad navigation to choose the next scene from the ImGui combo.
$ErrorActionPreference = 'Stop'
# GUI tests share one desktop: concurrent runs (e.g. parallel agents) would fight over focus and the screen.
$guiLock = New-Object System.Threading.Mutex($false, 'Global\VulturedGuiTest')
try { $null = $guiLock.WaitOne() } catch [System.Threading.AbandonedMutexException] {}
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'samples\Sandbox\bin\Debug\net11.0\Sandbox.exe'

# A right-drag of (200, 50) window units starting at (x, y), in small steps over several frames.
function Get-Drag([int]$X, [int]$Y) {
    "mouse $X $Y", 'wait 0.1', 'button Right down', 'wait 0.1'
    1..10 | ForEach-Object { 'mouseby 20 5'; 'wait 0.03' }
    'button Right up', 'wait 0.1'
}

# Runs the Sandbox with the given steps (the script starts on the first frame) and returns its output.
function Invoke-Sandbox([string[]]$Steps) {
    $log = Join-Path ([IO.Path]::GetTempPath()) "vultured-input-$PID"
    ($Steps + 'exit') | Set-Content "$log.script"
    # The frame limit only stops a run whose script never reaches 'exit'.
    $p = Start-Process $exe -ArgumentList '--input-script', "`"$log.script`"", '--frames', 5000 -PassThru `
        -RedirectStandardOutput "$log.out" -RedirectStandardError "$log.err"
    if (-not $p.WaitForExit(60000)) { $p.Kill(); throw 'Sandbox did not exit within 60 s.' }
    $output = Get-Content "$log.out"
    $output
    if (-not ($output -match 'validation errors: 0$')) { throw 'Sandbox did not report zero validation errors.' }
    Get-Content "$log.err" | Where-Object { $_ -notmatch 'EOSOverlayVkLayer' }
    Remove-Item "$log.script", "$log.out", "$log.err"
    if ($p.ExitCode -ne 0) { throw "Sandbox exited with $($p.ExitCode)" }
}

# Where the first scene leaves the camera when nothing touches the input, as long as the drags last.
$failed = $false
$start = Invoke-Sandbox (@('wait 0.2') + (@('wait 0.1') * 15)) | Where-Object { $_ -match 'Camera:' }
if (-not ($start -match 'Camera: (<[^>]*>) (yaw=\S+)')) { throw "No camera line in the idle run ($start)" }
$startPosition = [regex]::Escape($Matches[1])
$startYaw = [regex]::Escape($Matches[2])

'--- Run 1: W and a right-drag over the scene'
$steps = @('wait 0.2', 'key W down', 'wait 0.5', 'key W up') + (Get-Drag 640 360)
$camera = Invoke-Sandbox $steps | Where-Object { $_ -match 'Camera:' }
if ($camera -match $startPosition) { "FAIL: camera did not move ($camera)"; $failed = $true }
elseif ($camera -match $startYaw) { "FAIL: camera did not turn ($camera)"; $failed = $true }
else { 'PASS: camera moved and turned' }

'--- Run 2: right-drag starting over the ImGui window'
$camera = Invoke-Sandbox (@('wait 0.2') + (Get-Drag 100 60)) | Where-Object { $_ -match 'Camera:' }
if ($camera -notmatch $startPosition -or $camera -notmatch $startYaw) {
    "FAIL: the camera reacted to a drag over the ImGui window ($camera)"; $failed = $true
}
else { 'PASS: camera ignored a drag that started over the ImGui window' }

'--- Run 3: gamepad left stick forward and right stick right'
# Pads report a stick pushed away from you as -Y.
$steps = 'wait 0.2', 'stick left 0 -1', 'stick right 1 0', 'wait 0.5', 'stick left 0 0', 'stick right 0 0', 'wait 0.1'
$camera = Invoke-Sandbox $steps | Where-Object { $_ -match 'Camera:' }
if ($camera -match $startPosition) { "FAIL: camera did not move ($camera)"; $failed = $true }
elseif ($camera -match $startYaw) { "FAIL: camera did not turn ($camera)"; $failed = $true }
else { 'PASS: camera moved and turned' }

'--- Run 4: gamepad opens the scene combo and selects materials'
$steps = 'wait 0.6', 'pad Back down', 'wait 0.15', 'pad Back up', 'wait 0.2',
    'pad A down', 'wait 0.15', 'pad A up', 'wait 0.2',
    'pad DPadDown down', 'wait 0.15', 'pad DPadDown up', 'wait 0.2',
    'pad A down', 'wait 0.15', 'pad A up', 'wait 0.2'
$output = Invoke-Sandbox $steps
if ($output -match "Scene 'materials' loaded") { 'PASS: gamepad selected the materials scene' }
else { 'FAIL: gamepad did not select the materials scene'; $failed = $true }

$guiLock.ReleaseMutex()
if ($failed) { exit 1 }
