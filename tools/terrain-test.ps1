# Copy of resize-test.ps1 that also accepts -ExtraArgs for the Sandbox (e.g. --scene terrain).
# Runs the Sandbox, resizes/minimizes/restores its window while it renders,
# optionally saves a screenshot, and fails if the app reports validation errors.
param(
    # Must outlast the script's own steps (about 4 s) at the monitor's refresh rate.
    [int]$Frames = 1500,
    [string]$Screenshot,
    # Extra Sandbox arguments, e.g. --scene terrain.
    [string[]]$ExtraArgs = @()
)
$ErrorActionPreference = 'Stop'
# GUI tests share one desktop: concurrent runs (e.g. parallel agents) would steal each other's focus and screen.
$guiLock = New-Object System.Threading.Mutex($false, 'Global\VulturedGuiTest')
try { $null = $guiLock.WaitOne() } catch [System.Threading.AbandonedMutexException] {}
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'samples\Sandbox\bin\Debug\net11.0\Sandbox.exe'
$log = Join-Path ([IO.Path]::GetTempPath()) "vultured-terrain-$PID"

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Win {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
[Win]::SetProcessDPIAware() | Out-Null

$p = Start-Process $exe -ArgumentList (@('--frames', $Frames) + $ExtraArgs) -PassThru `
    -RedirectStandardOutput "$log.out" -RedirectStandardError "$log.err"
while ($p.MainWindowHandle -eq 0 -and -not $p.HasExited) { Start-Sleep -Milliseconds 100; $p.Refresh() }
$h = $p.MainWindowHandle

foreach ($size in @(800, 600), @(1600, 900), @(320, 200), @(1024, 768)) {
    [Win]::SetWindowPos($h, [IntPtr]::Zero, 60, 60, $size[0], $size[1], 0x4) | Out-Null
    Start-Sleep -Milliseconds 300
}
[Win]::ShowWindow($h, 6) | Out-Null   # minimize
Start-Sleep -Milliseconds 500
[Win]::ShowWindow($h, 9) | Out-Null   # restore
Start-Sleep -Milliseconds 500

if ($p.HasExited) {
    Get-Content "$log.out", "$log.err"
    throw "Sandbox exited before the window steps finished: raise -Frames (it was $Frames)."
}

if ($Screenshot) {
    [Win]::SetForegroundWindow($h) | Out-Null
    Start-Sleep -Milliseconds 500
    $r = New-Object Win+Rect
    [Win]::GetWindowRect($h, [ref]$r) | Out-Null
    $bmp = New-Object System.Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
    [System.Drawing.Graphics]::FromImage($bmp).CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
    $bmp.Save($Screenshot)
}

if (-not $p.WaitForExit(60000)) { $p.Kill(); throw 'Sandbox did not exit within 60 s.' }
Get-Content "$log.out"
Get-Content "$log.err" | Where-Object { $_ -notmatch 'EOSOverlayVkLayer' }
"exit=$($p.ExitCode)"
Remove-Item "$log.out", "$log.err"
exit $p.ExitCode
