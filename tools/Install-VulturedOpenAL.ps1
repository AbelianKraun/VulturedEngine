param([string]$PackagePath)

$ErrorActionPreference = 'Stop'
$packageHash = 'FCBA1D070364F3D6D756DC80E94D52C2F42754109AA75681333747AB581463EA'
$libraryHash = 'A6AB25F02BB6ED35BC301655E11DA63C8BF55614A8C51326C7E4F033041A2957'
$library = Join-Path $PSScriptRoot 'soft_oal.dll'
if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'Vultured.Editor.exe') -PathType Leaf)) {
    throw 'Run this script from the extracted portable editor folder.'
}
if (Test-Path -LiteralPath $library) {
    if ((Get-FileHash -LiteralPath $library).Hash -ne $libraryHash) { throw 'A different soft_oal.dll is already in this folder.' }
    Write-Output 'OpenAL Soft is already installed.'
    return
}

$download = if (-not $PackagePath) { [IO.Path]::GetTempFileName() }
$staged = Join-Path $PSScriptRoot "soft_oal-$([guid]::NewGuid().ToString('N')).tmp"
try {
    if ($download) {
        $uri = 'https://api.nuget.org/v3-flatcontainer/silk.net.openal.soft.native/1.23.1/silk.net.openal.soft.native.1.23.1.nupkg'
        Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $download
        $PackagePath = $download
    }
    $package = Get-Item -LiteralPath $PackagePath
    if ((Get-FileHash -LiteralPath $package.FullName).Hash -ne $packageHash) { throw 'OpenAL Soft package hash mismatch.' }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($package.FullName)
    try {
        $entry = $archive.GetEntry('runtimes/win-x64/native/soft_oal.dll')
        if (-not $entry) { throw 'The verified package is missing its Windows x64 OpenAL Soft library.' }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $staged)
    }
    finally { $archive.Dispose() }

    if ((Get-FileHash -LiteralPath $staged).Hash -ne $libraryHash) { throw 'OpenAL Soft library hash mismatch.' }
    Move-Item -LiteralPath $staged -Destination $library
    Write-Output 'Installed OpenAL Soft.'
}
finally {
    if ($download -and (Test-Path -LiteralPath $download)) { Remove-Item -LiteralPath $download }
    if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged }
}
