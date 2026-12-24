[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)] [string] $Root,
    [ValidateRange(1, 65535)] [int] $Port = 8080
)

$ErrorActionPreference = 'Stop'
$rootPath = (Resolve-Path -LiteralPath $Root).ProviderPath
if (-not (Test-Path -LiteralPath (Join-Path $rootPath 'index.html') -PathType Leaf)) {
    throw "No index.html in '$rootPath'. Pass the published site directory."
}

$mime = @{
    '.html' = 'text/html; charset=utf-8'
    '.js'   = 'text/javascript; charset=utf-8'
    '.mjs'  = 'text/javascript; charset=utf-8'
    '.css'  = 'text/css; charset=utf-8'
    '.json' = 'application/json; charset=utf-8'
    '.webmanifest' = 'application/manifest+json; charset=utf-8'
    '.wasm' = 'application/wasm'
    '.wgsl' = 'text/plain; charset=utf-8'
    '.txt'  = 'text/plain; charset=utf-8'
    '.md'   = 'text/plain; charset=utf-8'
    '.png'  = 'image/png'
    '.ico'  = 'image/x-icon'
}

function Get-EncodingQuality([string] $Header) {
    $qualities = @{}
    foreach ($item in $Header.Split(',')) {
        if ($item -match '^\s*(br|gzip|identity|\*)\s*(?:;\s*q\s*=\s*(0(?:\.\d{0,3})?|1(?:\.0{0,3})?))?\s*$') {
            $qualities[$Matches[1]] = if ($Matches.ContainsKey(2)) {
                [double]::Parse($Matches[2], [Globalization.CultureInfo]::InvariantCulture)
            } else { 1.0 }
        }
    }
    return $qualities
}

function Select-WebRepresentation([string] $Path, [string] $AcceptEncoding) {
    $qualities = Get-EncodingQuality $AcceptEncoding
    $identity = $qualities['identity'] ?? $(if ($qualities['*'] -eq 0) { 0.0 } else { 1.0 })
    # Implicit identity is the fallback. An explicit q value participates in the preference order.
    $best = $null
    $quality = if ($qualities.ContainsKey('identity')) { $identity } else { 0.0 }
    foreach ($coding in 'br', 'gzip') {
        $q = $qualities[$coding] ?? $qualities['*'] ?? 0.0
        if ($q -le 0 -or $q -lt $quality -or ($q -eq $quality -and $null -ne $best)) { continue }
        $suffix = if ($coding -eq 'br') { '.br' } else { '.gz' }
        $candidate = Get-Item -LiteralPath ($Path + $suffix) -ErrorAction SilentlyContinue
        if ($null -eq $candidate -or $candidate.PSIsContainer -or $candidate.Length -eq 0 -or
            ($candidate.Attributes -band [IO.FileAttributes]::ReparsePoint)) { continue }
        $best = @{ Path = $candidate.FullName; Encoding = $coding }
        $quality = $q
    }
    if ($null -ne $best) { return $best }
    if ($identity -gt 0) { return @{ Path = $Path; Encoding = $null } }
}

$listener = [System.Net.HttpListener]::new()
$address = "http://localhost:$Port/"
$listener.Prefixes.Add($address)
try {
    $listener.Start()
    Write-Host "Serving $rootPath at $address (Ctrl+C to stop)"
    while ($listener.IsListening) {
        $request = $listener.GetContext()
        $response = $request.Response
        try {
            if ($request.Request.HttpMethod -notin @('GET', 'HEAD')) {
                $response.StatusCode = 405
                $response.Headers['Allow'] = 'GET, HEAD'
                continue
            }

            $relative = [Uri]::UnescapeDataString($request.Request.Url.AbsolutePath).Trim('/')
            if ($relative.Length -eq 0) { $relative = 'index.html' }
            $path = $rootPath
            foreach ($part in $relative.Split('/')) {
                if ($part -in @('', '.', '..') -or $part.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or
                    $part.Contains('\') -or $part.Contains(':')) {
                    $path = $null
                    break
                }
                $path = Join-Path $path $part
                $entry = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
                if ($null -eq $entry -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                    $path = $null
                    break
                }
            }

            if ($null -eq $path -or -not [IO.File]::Exists($path)) {
                $response.StatusCode = 404
                continue
            }
            $extension = [IO.Path]::GetExtension($path)
            $response.ContentType = if ($mime.ContainsKey($extension)) { $mime[$extension] } else { 'application/octet-stream' }
            $response.Headers['Cache-Control'] = 'no-store'
            $response.Headers['Vary'] = 'Accept-Encoding'
            $representation = Select-WebRepresentation $path $request.Request.Headers['Accept-Encoding']
            if ($null -eq $representation) {
                $response.StatusCode = 406
                continue
            }
            if ($representation.Encoding) { $response.Headers['Content-Encoding'] = $representation.Encoding }
            $file = [IO.File]::OpenRead($representation.Path)
            try {
                $response.ContentLength64 = $file.Length
                if ($request.Request.HttpMethod -eq 'GET') { $file.CopyTo($response.OutputStream) }
            }
            finally { $file.Dispose() }
        }
        catch [System.IO.IOException] {
            # A client can disconnect while a resource is streaming.
        }
        finally { $response.Close() }
    }
}
finally { $listener.Close() }
