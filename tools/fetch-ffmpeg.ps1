# Downloads the FFmpeg 8.1 shared libraries (LGPL build, no GPL parts) and copies them to src/Vultured/native/win-x64/.
# FFmpeg.AutoGen 8.1.0 binds exactly these library versions (avcodec-62, avformat-62, avutil-60, swscale-9,
# swresample-6). Idempotent: skips the download when the DLLs are already in place, unless -Force.
# BtbN prunes its daily autobuilds after about two weeks and keeps the one from the last day of each month,
# so pin a month-end build. When the pinned URL is gone, pass -Url with a newer
# ffmpeg-n8.1-*-win64-lgpl-shared-8.1.zip from https://github.com/BtbN/FFmpeg-Builds/releases and -Sha256 ''.
param(
    [switch]$Force,
    [string]$Url = 'https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-11-30-12-45/ffmpeg-n8.1.3-1018-g945159fc5b-win64-lgpl-shared-8.1.zip',
    [string]$Sha256 = 'EE25BBE9F737686B2184FF119CADA3F3DB3371E73D9A5839C63FEAEE84537D4E'
)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$dest = Join-Path $root 'src\Vultured\native\win-x64'
$libs = 'avcodec-62', 'avdevice-62', 'avfilter-11', 'avformat-62', 'avutil-60', 'swresample-6', 'swscale-9'

if (-not $Force -and -not ($libs | Where-Object { -not (Test-Path (Join-Path $dest "$_.dll")) })) {
    Write-Host "FFmpeg already in $dest (use -Force to download again)."
    return
}

$work = Join-Path ([IO.Path]::GetTempPath()) ("vultured-ffmpeg-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $work | Out-Null
try {
    $zip = Join-Path $work 'ffmpeg.zip'
    Write-Host "Downloading $Url"
    Invoke-WebRequest $Url -OutFile $zip
    if ($Sha256) {
        $actual = (Get-FileHash $zip -Algorithm SHA256).Hash
        if ($actual -ne $Sha256) { Write-Error "SHA-256 mismatch: expected $Sha256, got $actual." -ErrorAction Stop }
    }
    Expand-Archive $zip (Join-Path $work 'x')
    $bin = Get-ChildItem (Join-Path $work 'x') -Recurse -Directory -Filter bin | Select-Object -First 1
    $license = Get-ChildItem (Join-Path $work 'x') -Recurse -Filter LICENSE.txt | Select-Object -First 1
    if (-not $bin -or -not $license) { Write-Error 'Unexpected archive layout: bin/ or LICENSE.txt missing.' -ErrorAction Stop }
    if ((Get-Content $license.FullName -TotalCount 1) -notmatch 'LESSER') {
        Write-Error 'The archive is not an LGPL build: use a *-lgpl-shared-* archive.' -ErrorAction Stop
    }
    New-Item -ItemType Directory -Force $dest | Out-Null
    foreach ($lib in $libs) { Copy-Item (Join-Path $bin.FullName "$lib.dll") $dest -Force }
    Copy-Item $license.FullName (Join-Path $dest 'ffmpeg-LICENSE.txt') -Force
    Write-Host "FFmpeg libraries copied to $dest."
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
