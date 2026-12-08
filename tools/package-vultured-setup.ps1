param(
    [Parameter(Mandatory)]
    [ValidatePattern('^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')]
    [string]$Version,

    [Parameter(Mandatory)]
    [string]$ReleaseDirectory,

    [string]$CompilerArchive
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$release = (Resolve-Path -LiteralPath $ReleaseDirectory).ProviderPath
$portableName = "Vultured-$Version-win-x64.zip"
$setupName = "Vultured-$Version-win-x64-setup.exe"
$portable = Join-Path $release $portableName
$setup = Join-Path $release $setupName
$digest = (Get-FileHash -LiteralPath $portable).Hash.ToLowerInvariant()
if ((Get-Content -LiteralPath "$portable.sha256" -Raw).Trim() -cne "$digest  $portableName") {
    throw 'The verified portable ZIP and its checksum are required.'
}
if ((Test-Path -LiteralPath $setup) -or (Test-Path -LiteralPath "$setup.sha256")) {
    throw 'Setup output already exists.'
}

$work = [IO.Directory]::CreateTempSubdirectory('vultured-setup-')
try {
    if (!$CompilerArchive) {
        $CompilerArchive = Join-Path $work.FullName 'nsis.zip'
        $url = 'https://downloads.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip'
        Invoke-WebRequest -Uri $url -OutFile $CompilerArchive
    }
    if ((Get-FileHash -LiteralPath $CompilerArchive).Hash -ne 'BA63DFFC4410EE89193E1CB5A41989991BD77C61068DA17E3156D136B7B0B3D8') {
        throw 'NSIS 3.13 archive hash mismatch.'
    }
    $compiler = Join-Path $work.FullName 'nsis-3.13'
    [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $CompilerArchive).ProviderPath, $work.FullName)
    $payload = Join-Path $work.FullName 'payload'
    [IO.Compression.ZipFile]::ExtractToDirectory($portable, $payload)
    $marker = Join-Path $payload 'vultured-portable.version'
    $number = $Version.Substring(1)
    if ((Get-Content -LiteralPath $marker -Raw).Trim() -cne $number -or
        !(Test-Path -LiteralPath (Join-Path $payload 'Vultured.Editor.exe') -PathType Leaf) -or
        (Test-Path -LiteralPath (Join-Path $payload 'soft_oal.dll'))) {
        throw 'The ZIP is not the expected portable editor payload.'
    }
    Move-Item -LiteralPath $marker -Destination (Join-Path $payload 'vultured-setup.version')
    Remove-Item -LiteralPath (Join-Path $payload 'QUICKSTART.md')
    Copy-Item -LiteralPath (Join-Path $compiler 'COPYING') -Destination (Join-Path $payload 'licenses/NSIS.txt')
    @'
Vultured on Windows x64

Open Vultured from the Start menu. Windows needs a Vulkan 1.3 graphics driver.
Install the .NET 11 SDK separately if you build C# project scripts or export players.
Keep projects in a workspace outside the application folder. Setup and the
uninstaller leave your projects and editor preferences in place.

Audio is optional. To enable it, open PowerShell in this folder and run:
    .\Install-VulturedOpenAL.ps1
The script downloads OpenAL Soft from NuGet and verifies both the package and
the native library by SHA-256. No download is started by Setup. Repeat this
step after installing a new version if you use audio.

Use the editor's Check for updates button to download a verified Setup.
Close any open Vultured windows before running the new Setup. You can also
download Setup and its SHA-256 file from the project's stable GitHub Releases.
The portable ZIP has its own update channel and layout.
'@ | Set-Content -LiteralPath (Join-Path $payload 'SETUP.txt') -Encoding utf8

    $icon = Join-Path $root 'site/vultured.ico'
    if ((Get-FileHash -LiteralPath $icon).Hash -ne '6A79A3D6C996832EE53FC0D9E9F9C16690E31525F137F18E28795D4E22174C00') {
        throw 'The Windows package requires the approved multiresolution icon.'
    }
    # Generate both lists from the same reviewed payload. The uninstaller deletes no user-created paths.
    $files = [string[]]@(Get-ChildItem -LiteralPath $payload -Recurse -File | ForEach-Object FullName)
    [Array]::Sort($files, [StringComparer]::Ordinal)
    $install = [Collections.Generic.List[string]]::new()
    $remove = [Collections.Generic.List[string]]::new()
    $directories = [Collections.Generic.HashSet[string]]::new()
    $install.Add('!macro InstallPayload')
    $remove.Add('!macro RemovePayload PATH')
    $priorDirectory = $null
    foreach ($file in $files) {
        $relative = [IO.Path]::GetRelativePath($payload, $file)
        if ($relative -cnotmatch '^[A-Za-z0-9._-]+(\\[A-Za-z0-9._-]+)*$') { throw "Unexpected payload path: $relative" }
        $directory = Split-Path $relative -Parent
        if ($directory -ne $priorDirectory) {
            $install.Add(('SetOutPath "$target{0}"' -f $(if ($directory) { "\$directory" })))
            $priorDirectory = $directory
        }
        $install.Add(('File "${{PAYLOAD}}\{0}"' -f $relative))
        $remove.Add(('Delete "${{PATH}}\{0}"' -f $relative))
        while ($directory) {
            [void]$directories.Add($directory)
            $directory = Split-Path $directory -Parent
        }
    }
    $install.Add('!macroend')
    foreach ($directory in $directories | Sort-Object -Descending) {
        $remove.Add(('RMDir "${{PATH}}\{0}"' -f $directory))
    }
    $remove.Add('!macroend')
    $include = Join-Path $work.FullName 'payload.nsh'
    Set-Content -LiteralPath $include -Value ($install.ToArray() + $remove.ToArray()) -Encoding ascii
    $built = Join-Path $work.FullName $setupName
    & (Join-Path $compiler 'makensis.exe') /V2 /WX "/DVERSION=$number" "/DSETUP_FILE=$built" `
        "/DBRAND_ICON=$icon" "/DPAYLOAD=$payload" "/DPAYLOAD_INCLUDE=$include" (Join-Path $PSScriptRoot 'vultured-setup.nsi')
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $built -PathType Leaf)) { throw 'NSIS build failed.' }
    $hash = (Get-FileHash -LiteralPath $built).Hash.ToLowerInvariant()
    Copy-Item -LiteralPath $built -Destination $setup
    "$hash  $setupName" | Set-Content -LiteralPath "$setup.sha256" -Encoding ascii
    Get-Item -LiteralPath $setup, "$setup.sha256"
}
finally {
    if ($work.Parent.FullName -eq ([IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) -and
        $work.Name.StartsWith('vultured-setup-', [StringComparison]::Ordinal)) {
        $work.Delete($true)
    }
}
