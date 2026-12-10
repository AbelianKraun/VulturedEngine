param(
    [Parameter(Mandatory)][string]$PreviousSetup,
    [Parameter(Mandatory)][string]$CurrentSetup,
    [switch]$Graphics,
    [switch]$DefaultLocation
)

$ErrorActionPreference = 'Stop'
$key = 'HKCU:/Software/Microsoft/Windows/CurrentVersion/Uninstall/Vultured'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Vultured.lnk'
if ((Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $shortcut)) {
    throw 'The Setup test requires a profile without an existing Vultured installation.'
}
$previous = (Resolve-Path -LiteralPath $PreviousSetup).ProviderPath
$current = (Resolve-Path -LiteralPath $CurrentSetup).ProviderPath
foreach ($file in $previous, $current) {
    $sha = ((Get-Content -LiteralPath "$file.sha256" -Raw) -split '\s+')[0]
    if ((Get-FileHash -LiteralPath $file).Hash -ne $sha) { throw 'Setup checksum mismatch.' }
}
$work = [IO.Directory]::CreateTempSubdirectory('vultured-setup-test-')
$install = if ($DefaultLocation) {
    Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs/Vultured'
} else {
    Join-Path $work.FullName 'application'
}
$install = [IO.Path]::GetFullPath($install)
if ($DefaultLocation -and (Test-Path -LiteralPath $install)) { throw 'The default install folder already exists.' }
$project = Join-Path $work.FullName 'project'
$profile = Join-Path $work.FullName 'profile'
$priorProfile = $env:VULTURED_LOCAL_APP_DATA
$env:VULTURED_LOCAL_APP_DATA = $profile
$shell = New-Object -ComObject WScript.Shell

function Invoke-Setup([string]$Path, [switch]$Reject) {
    $arguments = if ($DefaultLocation) { '/S' } else { "/S /D=$install" }
    $process = Start-Process -FilePath $Path -ArgumentList $arguments -PassThru -Wait
    if (($process.ExitCode -eq 0) -eq $Reject.IsPresent) {
        throw "Unexpected Setup exit code: $($process.ExitCode)"
    }
}

function Get-InstalledEditor([string]$Setup) {
    $registration = Get-ItemProperty -LiteralPath $key
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Setup).ProductVersion
    $location = Join-Path $install $version
    $editor = Join-Path $location 'Vultured.Editor.exe'
    if ($registration.DisplayVersion -cne $version -or $registration.InstallLocation -ne $location -or
        ($shell.CreateShortcut($shortcut)).TargetPath -ne $editor -or
        -not (Test-Path -LiteralPath (Join-Path $location 'Uninstall.exe') -PathType Leaf) -or
        (Test-Path -LiteralPath (Join-Path $location 'vultured-portable.version')) -or
        (Get-Content -LiteralPath (Join-Path $location 'vultured-setup.version') -Raw) -cne $version) {
        throw "The $version installation is missing its managed layout or Start shortcut."
    }
    return $editor
}

function Remove-Installation {
    if (!(Test-Path -LiteralPath $key)) { return }
    $location = (Get-ItemProperty -LiteralPath $key).InstallLocation
    if ([IO.Path]::GetDirectoryName($location) -ne $install) { throw 'The registration does not belong to this test.' }
    $uninstaller = Join-Path $location 'Uninstall.exe'
    $process = Start-Process -FilePath $uninstaller -ArgumentList '/S' -PassThru -Wait
    if ($process.ExitCode -ne 0) { throw "Uninstall exited with $($process.ExitCode)." }
}

function Get-SavedHashes {
    $files = @(Get-ChildItem -LiteralPath $project -Recurse -File |
        Where-Object { $_.Extension -in '.vulturedproj', '.json', '.cs' -and $_.FullName -notmatch '[\\/]\.vultured[\\/]' })
    $files += Get-Item -LiteralPath (Join-Path $profile 'preferences.fixture')
    $files += @(Get-ChildItem -LiteralPath $profile -Recurse -Filter '*.json' -File)
    return ($files | Sort-Object FullName | Get-FileHash).Hash
}

function Start-Editor([string]$Editor, [string]$Version) {
    if ($Graphics) {
        $image = Join-Path $work.FullName "$Version.png"
        & $Editor edit $project --frames 300 --validation --size 800x540 --screenshot $image
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $image -PathType Leaf) -or
            !(Select-String -LiteralPath (Join-Path $profile 'Vultured Editor/editor.log') -SimpleMatch 'validation errors: 0')) {
            throw 'The installed editor did not render the test project.'
        }
    }
    else {
        & $Editor --help
        if ($LASTEXITCODE -ne 0) { throw 'The installed editor did not start.' }
    }
}

try {
    Invoke-Setup $previous
    $oldEditor = Get-InstalledEditor $previous
    & $oldEditor init $project 'SetupSmoke'
    if ($LASTEXITCODE -ne 0) { throw 'The previous installation could not create a project.' }
    New-Item -ItemType Directory -Force -Path $profile | Out-Null
    Set-Content -LiteralPath (Join-Path $profile 'preferences.fixture') -Value 'preserve this profile'
    if ($Graphics -and [Diagnostics.FileVersionInfo]::GetVersionInfo($previous).ProductVersion -eq '0.1.0') {
        & (Join-Path (Split-Path $oldEditor -Parent) 'Install-VulturedOpenAL.ps1')
    }
    Start-Editor $oldEditor 'previous'
    $hashes = Get-SavedHashes
    $nextVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($current).ProductVersion
    $blocker = New-Item -ItemType Directory -Path (Join-Path $install $nextVersion)
    $keep = Join-Path $blocker.FullName 'keep.txt'
    Set-Content -LiteralPath $keep -Value 'user file'
    Invoke-Setup $current -Reject
    if ((Get-InstalledEditor $previous) -ne $oldEditor -or (Get-Content -LiteralPath $keep) -ne 'user file') {
        throw 'A rejected upgrade changed the previous installation or the conflicting file.'
    }
    Remove-Item -LiteralPath $keep
    $blocker.Delete()
    Invoke-Setup $current
    $newEditor = Get-InstalledEditor $current
    $audio = Join-Path (Split-Path $newEditor -Parent) 'runtimes/win-x64/native/soft_oal.dll'
    $manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../licenses/portable/manifest.json') -Raw | ConvertFrom-Json -AsHashtable
    if (!(Test-Path -LiteralPath $audio -PathType Leaf) -or (Get-FileHash -LiteralPath $audio).Hash -ne $manifest.native['soft_oal.dll'].sha256) {
        throw 'The upgrade did not install the reviewed OpenAL Soft library.'
    }
    $physx = Join-Path (Split-Path $audio -Parent) 'libmagicphysx.dll'
    if (!(Test-Path -LiteralPath $physx -PathType Leaf)) { throw 'The upgrade did not install the PhysX library.' }
    if (Test-Path -LiteralPath $oldEditor) { throw 'The upgrade left the previous app files installed.' }
    Invoke-Setup $previous -Reject
    if ((Get-InstalledEditor $current) -ne $newEditor) { throw 'The rejected downgrade changed the installation.' }
    if (Compare-Object $hashes (Get-SavedHashes)) { throw 'Upgrade changed the project or profile.' }
    Start-Editor $newEditor 'current'
    $hashes = Get-SavedHashes
    Remove-Installation
    if ((Test-Path -LiteralPath $shortcut) -or (Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $newEditor) -or (Test-Path -LiteralPath $audio) -or (Test-Path -LiteralPath $physx)) {
        throw 'Uninstall left the installed program or its registration.'
    }
    if (Compare-Object $hashes (Get-SavedHashes)) { throw 'Uninstall changed the project or profile.' }
    'Setup install, first start, upgrade, bundled audio and PhysX, downgrade rejection, Start link, uninstall, and data preservation passed.'
}
finally {
    $env:VULTURED_LOCAL_APP_DATA = $priorProfile
    Remove-Installation
    if ($DefaultLocation -and (Test-Path -LiteralPath $install)) {
        [IO.Directory]::Delete($install)
    }
    if ($work.Parent.FullName -eq ([IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) -and
        $work.Name.StartsWith('vultured-setup-test-', [StringComparison]::Ordinal)) {
        $work.Delete($true)
    }
}
