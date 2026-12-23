param(
    [Parameter(Mandatory)]
    [ValidatePattern('^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')]
    [string]$Version,

    [Parameter(Mandatory)]
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src/Vultured.Editor/Vultured.Editor.csproj'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Choose a new output directory: $output" }

$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
$work = New-Item -ItemType Directory -Path (Join-Path $temp "vultured-package-$([guid]::NewGuid().ToString('N'))")
try {
    $publish = Join-Path $work.FullName 'publish'
    $stage = New-Item -ItemType Directory -Path (Join-Path $work.FullName 'stage')
    $icon = Join-Path $root 'site/vultured.ico'
    if (-not (Test-Path -LiteralPath $icon -PathType Leaf)) { throw 'Missing Vultured application icon.' }
    $targets = Join-Path $work.FullName 'Vultured.Branding.targets'
    $branding = @'
<Project>
  <PropertyGroup Condition="'$(MSBuildProjectName)' == 'Vultured.Editor'">
    <ApplicationIcon>ICON_PATH</ApplicationIcon>
  </PropertyGroup>
</Project>
'@
    $branding.Replace('ICON_PATH', [Security.SecurityElement]::Escape($icon)) | Set-Content -LiteralPath $targets -Encoding utf8
    $number = $Version.Substring(1)
    dotnet publish $project -c Release -r win-x64 --self-contained true -warnaserror -o $publish `
        "-p:Version=$number" "-p:CustomAfterMicrosoftCommonTargets=$targets" `
        "-p:PathMap=$root=/_/" -p:ContinuousIntegrationBuild=true -p:DebugType=None
    if ($LASTEXITCODE -ne 0) { throw 'Editor publish failed.' }

    $expected = @(
        'Vultured.Editor.exe', 'Vultured.Player.exe',
        'Vultured.Editor.deps.json', 'Vultured.Player.deps.json',
        'Vultured.Editor.runtimeconfig.json', 'Vultured.Player.runtimeconfig.json',
        'LICENSE', 'THIRD_PARTY_NOTICES.md'
    )
    $noticeRoot = Join-Path $root 'licenses/portable'
    $noticeManifest = Get-Content -LiteralPath (Join-Path $noticeRoot 'manifest.json') -Raw | ConvertFrom-Json -AsHashtable
    $allowed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $packages = @{}
    foreach ($file in $expected) {
        if (-not (Test-Path -LiteralPath (Join-Path $publish $file) -PathType Leaf)) { throw "Missing publish file: $file" }
        [void]$allowed.Add($file)
    }
    foreach ($app in 'Vultured.Editor', 'Vultured.Player') {
        $deps = Get-Content -LiteralPath (Join-Path $publish "$app.deps.json") -Raw | ConvertFrom-Json -AsHashtable
        $target = $deps.targets[$deps.runtimeTarget.name]
        if ($deps.runtimeTarget.name -notlike '*/win-x64' -or -not $target) { throw "Unexpected runtime target for $app." }
        foreach ($library in $target.GetEnumerator()) {
            $metadata = $deps.libraries[$library.Key]
            $shipsFiles = $false
            foreach ($kind in 'runtime', 'native') {
                foreach ($asset in $library.Value[$kind].Keys) {
                    $name = [IO.Path]::GetFileName($asset)
                    [void]$allowed.Add($name)
                    $file = Join-Path $publish $name
                    if (-not [IO.File]::Exists($file)) { continue }
                    $shipsFiles = $true
                    if ($kind -eq 'native' -and $metadata.type -eq 'package' -and
                        (Get-FileHash -LiteralPath $file).Hash -ne $noticeManifest.native[$name].sha256) {
                        throw "Native file differs from the reviewed build: $name"
                    }
                }
            }
            if ($metadata.type -eq 'package' -and $shipsFiles) { $packages[$library.Key] = $metadata.path }
        }
    }
    foreach ($item in Get-ChildItem -LiteralPath $publish -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked publish item: $($item.Name)" }
        if ($item.Name -in 'Fonts', 'ffmpeg', 'licenses', 'runtimes', 'Templates' -or $item.Extension -eq '.pdb') { continue }
        if ($item.PSIsContainer -or -not $allowed.Contains($item.Name)) { throw "Unreviewed publish item: $($item.Name)" }
        Copy-Item -LiteralPath $item.FullName -Destination $stage.FullName
    }
    # Portable editors v0.1.0 to v0.1.3 refuse an update ZIP with soft_oal.dll at its root, so the library ships where
    # Silk.NET also looks for it: runtimes/win-x64/native beside the editor.
    $audio = Join-Path $stage.FullName 'soft_oal.dll'
    if (-not (Test-Path -LiteralPath $audio -PathType Leaf)) { throw 'The publish output has no soft_oal.dll.' }
    $nativeFolder = New-Item -ItemType Directory -Path (Join-Path $stage.FullName 'runtimes/win-x64/native')
    Move-Item -LiteralPath $audio -Destination $nativeFolder.FullName
    # PhysX is built from source by tools/build-physx.ps1, so no hash can be pinned; loading it proves it is usable.
    $physx = Join-Path $publish 'runtimes/win-x64/native/libmagicphysx.dll'
    if (-not (Test-Path -LiteralPath $physx -PathType Leaf)) { throw 'The publish output has no libmagicphysx.dll: run tools/build-physx.ps1.' }
    Copy-Item -LiteralPath $physx -Destination $nativeFolder.FullName
    $library = [Runtime.InteropServices.NativeLibrary]::Load((Join-Path $nativeFolder.FullName 'libmagicphysx.dll'))
    try { [void][Runtime.InteropServices.NativeLibrary]::GetExport($library, 'engine_vehicle_abi') }
    finally { [Runtime.InteropServices.NativeLibrary]::Free($library) }
    $fonts = New-Item -ItemType Directory -Path (Join-Path $stage.FullName 'Fonts')
    foreach ($name in 'Inter-Regular.ttf', 'Inter-SemiBold.ttf', 'JetBrainsMono-Regular.ttf', 'lucide.ttf', 'OFL-Inter.txt', 'OFL-JetBrainsMono.txt', 'ISC-Lucide.txt') {
        $font = Get-Item -LiteralPath (Join-Path $publish "Fonts/$name")
        if ($font.PSIsContainer -or ($font.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unexpected font file: $name" }
        if ($font.Extension -eq '.ttf' -and (Get-FileHash -LiteralPath $font.FullName).Hash -ne $noticeManifest.fonts[$name].sha256) {
            throw "Font differs from the reviewed build: $name"
        }
        Copy-Item -LiteralPath $font.FullName -Destination $fonts.FullName
    }

    # Only the reviewed template files: whatever else an open template left in the checkout must not ship.
    foreach ($path in git -C $root ls-files -- templates) {
        $relative = $path.Substring('templates/'.Length)
        if ($relative -notlike '*/*') { continue }
        $target = Join-Path $stage.FullName "Templates/$relative"
        [void](New-Item -ItemType Directory -Force -Path (Split-Path $target))
        Copy-Item -LiteralPath (Join-Path $publish "Templates/$relative") -Destination $target
    }
    if (-not (Test-Path -LiteralPath (Join-Path $stage.FullName 'Templates/starter-3d/template.json'))) { throw 'The package has no project templates.' }

    $assets = Get-Content -LiteralPath (Join-Path (Split-Path $project) 'obj/project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
    $licenses = New-Item -ItemType Directory -Path (Join-Path $stage.FullName 'licenses')
    foreach ($name in 'MagicPhysX-LICENSE.md', 'PhysX-LICENSE.md') {
        Copy-Item -LiteralPath (Join-Path $root "licenses/$name") -Destination $licenses.FullName
    }
    $config = Get-Content -LiteralPath (Join-Path $publish 'Vultured.Editor.runtimeconfig.json') -Raw | ConvertFrom-Json
    $runtime = $config.runtimeOptions.includedFrameworks | Where-Object name -EQ 'Microsoft.NETCore.App'
    if (-not $runtime.version) { throw 'The portable editor must include the .NET runtime.' }
    $runtimePackage = "microsoft.netcore.app.runtime.win-x64/$($runtime.version)"
    $packages[$runtimePackage] = $runtimePackage
    $reviewed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($package in $packages.GetEnumerator()) {
        $packageRoot = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $package.Value } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
        if (-not $packageRoot) { throw "Missing restored package: $($package.Key)" }
        $texts = Get-ChildItem -LiteralPath $packageRoot -File |
            Where-Object Name -Match '^(license|copying|notice|third[-_]party[-_]notices)([.-]|$)'
        if ($package.Key -eq $runtimePackage -and ('LICENSE.TXT' -notin $texts.Name -or 'THIRD-PARTY-NOTICES.TXT' -notin $texts.Name)) {
            throw 'The .NET runtime license and third-party notices must accompany the portable editor.'
        }
        $supplement = $noticeManifest.packages[$package.Key]
        if (-not $texts -and -not $supplement) { throw "Missing license text for $($package.Key)." }
        foreach ($name in $supplement) { [void]$reviewed.Add($name) }
        if ($texts) {
            $destination = New-Item -ItemType Directory -Path (Join-Path $licenses.FullName ($package.Key.Replace('/', '-')))
            $texts | Copy-Item -Destination $destination.FullName
        }
    }
    $supplements = New-Item -ItemType Directory -Path (Join-Path $licenses.FullName 'portable-dependencies')
    foreach ($name in $reviewed) {
        $file = Join-Path $noticeRoot $name
        if ($name -ne [IO.Path]::GetFileName($name) -or
            (Get-FileHash -LiteralPath $file).Hash -ne $noticeManifest.licenses[$name].sha256) {
            throw "License text differs from the reviewed source: $name"
        }
        Copy-Item -LiteralPath $file -Destination $supplements.FullName
    }
    Copy-Item -LiteralPath (Join-Path $noticeRoot 'manifest.json') -Destination $supplements.FullName
    $number | Set-Content -LiteralPath (Join-Path $stage.FullName 'vultured-portable.version') -Encoding ascii -NoNewline
    @'
# Vultured portable editor

1. Extract the complete ZIP to its own writable Windows x64 folder.
2. Install a GPU driver with Vulkan 1.3 support.
3. Open Vultured.Editor.exe to create or open a project.

The editor includes the .NET runtime. For building C# project scripts or
exporting players, install the .NET 11 SDK. The editor executable is unsigned.
Audio uses the included OpenAL Soft 1.23.1 library,
runtimes\win-x64\native\soft_oal.dll, under
LGPL-2.0-or-later. You may replace it with another compatible build. Its
license and source are listed in licenses/portable-dependencies/.
PhysX is included as runtimes\win-x64\native\libmagicphysx.dll. Its licenses are
licenses/PhysX-LICENSE.md and licenses/MagicPhysX-LICENSE.md.
Video playback needs the FFmpeg libraries separately.

In the launcher, select Check for updates. Confirm with Install and open.
The new version opens from a sibling folder. The previous version stays
available in its original folder, and your project files stay in place.

Run Get-FileHash -Algorithm SHA256 on the downloaded ZIP and compare the Hash
with the adjacent .sha256 file. See LICENSE, THIRD_PARTY_NOTICES.md and licenses/.
'@ | Set-Content -LiteralPath (Join-Path $stage.FullName 'QUICKSTART.md') -Encoding utf8

    & (Join-Path $stage.FullName 'Vultured.Editor.exe') --help
    if ($LASTEXITCODE -ne 0) { throw 'Portable editor failed its CLI smoke test.' }

    $name = "Vultured-$Version-win-x64.zip"
    $archive = Join-Path $work.FullName $name
    $zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $files = [string[]]@(Get-ChildItem -LiteralPath $stage.FullName -Recurse -File | ForEach-Object FullName)
        [Array]::Sort($files, [StringComparer]::Ordinal)
        foreach ($file in $files) {
            $relative = [IO.Path]::GetRelativePath($stage.FullName, $file).Replace('\', '/')
            $entry = $zip.CreateEntry($relative)
            $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $inputFile = [IO.File]::OpenRead($file)
            try {
                $entryStream = $entry.Open()
                try { $inputFile.CopyTo($entryStream) }
                finally { $entryStream.Dispose() }
            }
            finally { $inputFile.Dispose() }
        }
    }
    finally { $zip.Dispose() }
    $hash = (Get-FileHash -LiteralPath $archive).Hash.ToLowerInvariant()
    "$hash  $name" | Set-Content -LiteralPath "$archive.sha256" -Encoding ascii
    New-Item -ItemType Directory -Path $output | Out-Null
    Copy-Item -LiteralPath $archive, "$archive.sha256" -Destination $output
    Get-ChildItem -LiteralPath $output
}
finally {
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($work.FullName)) -eq $temp -and
        $work.Name -match '^vultured-package-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $work.FullName -Recurse -Force
    }
}
