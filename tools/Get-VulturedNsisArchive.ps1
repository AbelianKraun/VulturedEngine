param([Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$file = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$hash = 'BA63DFFC4410EE89193E1CB5A41989991BD77C61068DA17E3156D136B7B0B3D8'
if (Test-Path -LiteralPath $file) {
    if ((Get-FileHash -LiteralPath $file).Hash -ne $hash) { throw 'Existing NSIS archive hash mismatch.' }
    return
}

$mirrors = @(
    'https://netix.dl.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip',
    'https://phoenixnap.dl.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip',
    'https://master.dl.sourceforge.net/project/nsis/NSIS%203/3.13/nsis-3.13.zip?viasf=1',
    'https://fossies.org/windows/misc/nsis-3.13.zip'
)
$partial = "$file.download"
try {
    foreach ($url in $mirrors) {
        & curl.exe --fail --location --silent --show-error --proto '=https' --proto-redir '=https' `
            --connect-timeout 10 --max-time 45 --output $partial -- $url
        if ($LASTEXITCODE -eq 0 -and (Get-FileHash -LiteralPath $partial).Hash -eq $hash) {
            Move-Item -LiteralPath $partial -Destination $file
            return
        }
        Write-Warning "NSIS archive unavailable or invalid from $(([Uri]$url).Host)."
    }
    throw 'No mirror returned the reviewed NSIS 3.13 archive.'
}
finally {
    if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial }
}
