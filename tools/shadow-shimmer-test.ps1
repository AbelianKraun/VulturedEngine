# Checks that sun shadows do not shimmer when the camera moves by less than a shadow-map texel.
# Runs the Sandbox frozen (no animation, no particles) at camera offsets a fraction of a millimetre apart,
# screenshots each, and compares the floor region pixel by pixel against the first shot.
# A camera nudge this small moves the picture by well under a pixel, so changes that stand out are shadow edges.
param(
    # Sideways camera offsets in metres; the first is the reference.
    [double[]]$Offsets = @(0, 0.0005, 0.001, 0.002, 0.004, 0.02),
    # Per-channel difference (0-255) that counts as a changed pixel.
    [int]$Threshold = 24,
    # Directory for the screenshots and difference images.
    [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) 'vultured-shadow-shimmer')
)
$ErrorActionPreference = 'Stop'
# GUI tests share one desktop: concurrent runs (e.g. parallel agents) would steal each other's focus and screen.
$guiLock = New-Object System.Threading.Mutex($false, 'Global\VulturedGuiTest')
try { $null = $guiLock.WaitOne() } catch [System.Threading.AbandonedMutexException] {}
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'samples\Sandbox\bin\Debug\net11.0\Sandbox.exe'
New-Item -ItemType Directory -Force $OutDir | Out-Null

Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies ([System.Drawing.Bitmap].Assembly.Location), ([System.Drawing.Rectangle].Assembly.Location) @'
using System; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices;
public static class Win {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
public static class Compare {
    static byte[] Pixels(Bitmap b) {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var bytes = new byte[d.Stride * b.Height];
        Marshal.Copy(d.Scan0, bytes, 0, bytes.Length);
        b.UnlockBits(d);
        return bytes;
    }
    // Returns {changed pixels, changed pixels that lie on an edge of the reference, edge pixels of the reference, region pixels}
    // and writes a difference image. The region is the lower 60% of the window minus a 20 px margin: floor and props, no sky, overlay or window border.
    public static long[] Run(Bitmap reference, Bitmap other, int threshold, string diffPath) {
        int w = reference.Width, h = reference.Height, y0 = h * 40 / 100;
        var a = Pixels(reference); var c = Pixels(other);
        int stride = w * 4;
        var diff = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        long changed = 0, changedOnEdge = 0, edges = 0, region = 0;
        for (int y = y0; y < h - 20; y++)
        for (int x = 20; x < w - 20; x++) {
            int i = y * stride + x * 4, m = 0, g = 0;
            for (int k = 0; k < 3; k++) {
                m = Math.Max(m, Math.Abs(a[i + k] - c[i + k]));
                g = Math.Max(g, Math.Abs(a[i + k] - a[i + 4 + k]));
                g = Math.Max(g, Math.Abs(a[i + k] - a[i + stride + k]));
            }
            region++;
            bool edge = g > 40;
            if (edge) edges++;
            if (m > threshold) { changed++; if (edge) changedOnEdge++; diff.SetPixel(x, y, Color.Red); }
            else diff.SetPixel(x, y, Color.FromArgb(a[i + 2] / 3, a[i + 1] / 3, a[i] / 3));
        }
        diff.Save(diffPath);
        return new long[] { changed, changedOnEdge, edges, region };
    }
}
'@
[Win]::SetProcessDPIAware() | Out-Null

function Get-Shot([double]$offset, [string]$path) {
    # The Sandbox occasionally fails to start right after the previous one was killed, so retry.
    for ($try = 1; ; $try++) {
        try { return Get-ShotOnce $offset $path }
        catch { if ($try -ge 4) { throw }; Start-Sleep -Seconds 2 }
    }
}

function Get-ShotOnce([double]$offset, [string]$path) {
    $arg = $offset.ToString('0.#####', [Globalization.CultureInfo]::InvariantCulture)
    $p = Start-Process $exe -ArgumentList '--shadow-shimmer', $arg -PassThru `
        -RedirectStandardOutput (Join-Path $OutDir 'sandbox.out') -RedirectStandardError (Join-Path $OutDir 'sandbox.err')
    try {
        while ($p.MainWindowHandle -eq 0 -and -not $p.HasExited) { Start-Sleep -Milliseconds 100; $p.Refresh() }
        if ($p.HasExited) { throw "Sandbox exited early (code $($p.ExitCode))." }
        $h = $p.MainWindowHandle
        # Topmost, so nothing else on the desktop ends up in the capture.
        [Win]::SetWindowPos($h, [IntPtr]::new(-1), 60, 60, 1024, 768, 0x40) | Out-Null
        Start-Sleep -Milliseconds 3500
        [Win]::SetForegroundWindow($h) | Out-Null
        Start-Sleep -Milliseconds 500
        $r = New-Object Win+Rect
        [Win]::GetWindowRect($h, [ref]$r) | Out-Null
        $bmp = New-Object System.Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
        $g.Dispose()
        $bmp.Save($path)
        return $bmp
    }
    finally { if (-not $p.HasExited) { $p.Kill() } }
}

try {
    $shots = @()
    # Another window can still land in a capture; a shot that differs from the reference almost everywhere is retaken.
    function Get-GoodShot([double]$offset, [string]$path) {
        for ($try = 1; ; $try++) {
            $bmp = Get-Shot $offset $path
            if ($shots.Count -eq 0) { return $bmp }
            $res = [Compare]::Run($shots[0], $bmp, $Threshold, (Join-Path $OutDir 'probe.png'))
            if ($res[0] -lt $res[3] / 2 -or $try -ge 4) { return $bmp }
            Write-Host "Retaking $path (capture looked corrupted)"
        }
    }
    foreach ($o in $Offsets) {
        $name = 'shot-' + $o.ToString('0.#####', [Globalization.CultureInfo]::InvariantCulture) + '.png'
        $shots += , (Get-GoodShot $o (Join-Path $OutDir $name))
    }
    # A second capture at the reference position shows the noise floor of the method itself.
    $again = Get-GoodShot $Offsets[0] (Join-Path $OutDir 'shot-repeat.png')

    $rows = @([pscustomobject]@{ Pair = "$($Offsets[0]) vs repeat"; Changed = 0; OnEdge = 0; EdgePixels = 0; Region = 0 })
    $res = [Compare]::Run($shots[0], $again, $Threshold, (Join-Path $OutDir 'diff-repeat.png'))
    $rows[0].Changed = $res[0]; $rows[0].OnEdge = $res[1]; $rows[0].EdgePixels = $res[2]; $rows[0].Region = $res[3]
    for ($i = 1; $i -lt $Offsets.Count; $i++) {
        $res = [Compare]::Run($shots[0], $shots[$i], $Threshold, (Join-Path $OutDir "diff-$($Offsets[$i]).png"))
        $rows += [pscustomobject]@{ Pair = "$($Offsets[0]) vs $($Offsets[$i]) m"; Changed = $res[0]; OnEdge = $res[1]; EdgePixels = $res[2]; Region = $res[3] }
    }
    $rows | Format-Table -AutoSize | Out-String | Write-Host
    "Images in $OutDir"
}
finally { $guiLock.ReleaseMutex() }
