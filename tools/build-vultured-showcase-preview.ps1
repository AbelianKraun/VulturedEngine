param([string]$OutputDirectory = 'artifacts/vultured-showcase-review')

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Choose a new preview output directory.' }

$build = Join-Path $output 'editor'
dotnet build (Join-Path $root 'src/Vultured.Editor') --artifacts-path $build -warnaserror
if ($LASTEXITCODE) { throw 'Vultured Editor build failed.' }
$editor = Join-Path $build 'bin/Vultured.Editor/debug/Vultured.Editor.dll'
$pages = New-Item -ItemType Directory -Force -Path (Join-Path $output 'VulturedEngine')
$site = Join-Path $root 'site'
if ((Get-FileHash -LiteralPath (Join-Path $site 'vultured.svg')).Hash -ne '391E221570996A4588ED22DDFE9B05F8981601F34D293D643B21E11846512616') {
    throw 'The preview requires the approved Vultured logo.'
}
foreach ($file in 'index.html', 'styles.css', 'showcases.js', 'vultured.svg') {
    Copy-Item -LiteralPath (Join-Path $site $file) -Destination $pages.FullName
}
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $pages.FullName
$media = New-Item -ItemType Directory -Path (Join-Path $pages.FullName 'media')
foreach ($file in 'logo.webp', 'lighting.webp', 'vesper-lane.webp', 'sunday-garage.webp', 'liquid.webp', 'editor.webp', 'release-0-2-0.webp') {
    Copy-Item -LiteralPath (Join-Path $site "media/$file") -Destination $media.FullName
}

$titles = @{ Logo = 'Vultured in 3D'; Lighting = 'Light switch' }
$reviewedAssemblies = @(
    'Silk.NET.Input.Common.dll', 'StbImageSharp.dll', 'StbTrueTypeSharp.dll', 'Vultured.Browser.dll', 'Vultured.Web.dll',
    'System.Collections.dll', 'System.Collections.Immutable.dll', 'System.Console.dll', 'System.IO.Compression.dll',
    'System.IO.Pipelines.dll', 'System.Linq.dll', 'System.Memory.dll',
    'System.Runtime.InteropServices.JavaScript.dll', 'System.Security.Cryptography.dll',
    'System.Text.Encodings.Web.dll', 'System.Text.Json.dll', 'System.Text.RegularExpressions.dll',
    'System.Threading.Tasks.Parallel.dll', 'System.Private.CoreLib.dll', 'System.Private.Uri.dll'
)
$noticeRoot = Join-Path $root 'licenses/portable'
$notices = (Get-Content -LiteralPath (Join-Path $noticeRoot 'manifest.json') -Raw | ConvertFrom-Json -AsHashtable).licenses
$playerFiles = @(
    'index.html', 'game.pack.json', 'player.json', 'LICENSE', 'THIRD_PARTY_NOTICES.md',
    'vultured.js', 'vultured-runtime.js', 'media.js', 'audio.js', 'captures.js', 'frames.js', 'storage.js', 'window.js', 'input.js', 'page.js', 'mesh.wgsl', 'webgpu.js', 'Inter-Regular.ttf', 'OFL-Inter.txt',
    'licenses/dotnet/LICENSE.TXT', 'licenses/dotnet/THIRD-PARTY-NOTICES.TXT',
    '_framework/assemblies.txt', '_framework/dotnet.js', '_framework/dotnet.native.js',
    '_framework/dotnet.runtime.js', '_framework/vultured.wasm'
)
foreach ($name in 'Logo', 'Lighting') {
    $project = Join-Path $root "samples/WebShowcases/$name"
    $export = Join-Path $output "exports/$name"
    $options = @{ output = $export; runtime = 'browser-wasm'; configuration = 'Release' } | ConvertTo-Json -Compress
    $previousWebProject = $env:VULTURED_WEB_PROJECT
    try {
        $env:VULTURED_WEB_PROJECT = Join-Path $root 'src/Vultured.Web/Vultured.Web.csproj'
        dotnet $editor call $project build_export $options
        if ($LASTEXITCODE) { throw "Vultured could not export $name." }
    }
    finally { $env:VULTURED_WEB_PROJECT = $previousWebProject }

    $destination = Join-Path $pages.FullName "demos/$($name.ToLowerInvariant())"
    $assemblies = @(Get-Content -LiteralPath (Join-Path $export '_framework/assemblies.txt'))
    if (!$assemblies.Count -or (Compare-Object $reviewedAssemblies $assemblies -CaseSensitive)) {
        throw "Unexpected runtime assembly manifest for $name."
    }
    $parts = @((Get-Content -LiteralPath (Join-Path $export 'game.pack.json') -Raw | ConvertFrom-Json).parts.file)
    $files = $playerFiles + $parts + @($assemblies | ForEach-Object { "_framework/$_" })
    $unlisted = @(Get-ChildItem -LiteralPath $export -Filter '*.js' -File | Where-Object { $_.Name -cnotin $files })
    if ($unlisted) { throw "The player has scripts that `$playerFiles does not list: $($unlisted.Name -join ', ')." }
    foreach ($file in $files) {
        $source = Get-Item -LiteralPath (Join-Path $export $file)
        if ($source.PSIsContainer -or ($source.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected web export file: $file"
        }
        $target = Join-Path $destination $file
        New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent) | Out-Null
        Copy-Item -LiteralPath $source.FullName -Destination $target
    }
    foreach ($notice in 'silk-net.txt', 'stb.txt') {
        $source = Join-Path $noticeRoot $notice
        if ((Get-FileHash -LiteralPath $source).Hash -ne $notices[$notice].sha256) {
            throw "Unexpected license text: $notice"
        }
        Copy-Item -LiteralPath $source -Destination (Join-Path $destination "licenses/$notice")
    }

    # Keep the exported player and its inputs. Add the showcase title, favicon and portrait canvas layout.
    $index = Join-Path $destination 'index.html'
    $html = Get-Content -LiteralPath $index -Raw
    $title = $titles[$name]
    $html = $html.Replace('<title>Vultured Web</title>', "<title>$title</title>")
    $html = $html.Replace('  <style>', @'
  <link rel="icon" href="./vultured.svg" type="image/svg+xml">
  <style>
    @media (orientation: portrait) {
      body main { height: auto; grid-template-rows: auto auto; }
      body main canvas { height: auto; aspect-ratio: 16 / 10; }
    }
    /* The player hides its bar on phones; the showcase's button is in it. */
    .handheld body main footer { position: static; width: auto; height: auto; overflow: visible; clip-path: none; }
    #toggle-light { padding: .55rem .85rem; border: 0; background: #d3fa71; color: #141611; font-weight: 650; }
    /* ?embed: the site's hero shows only the canvas, without the loading panel and the footer. */
    .embed main { grid-template-rows: 1fr; }
    .embed footer, .embed #loading { display: none; }
'@)
    $html = $html.Replace('<body>', '<body><script>if (new URLSearchParams(location.search).has("embed")) document.documentElement.classList.add("embed");</script>')
    $html = $html.Replace('aria-label="App viewport"', "aria-label=`"$title viewport`"")
    $html = $html.Replace('<button type="button" disabled>', '<button type="button" hidden disabled>')
    if ($name -eq 'Lighting') {
        $html = $html.Replace('</footer>', '<button id="toggle-light" type="button" disabled>Toggle point light</button></footer>')
        $html = $html.Replace('</body>', '<script type="module" src="./showcase-light.js"></script></body>')
        Copy-Item -LiteralPath (Join-Path $site 'showcase-light.js') -Destination $destination
    }
    Set-Content -LiteralPath $index -Value $html -NoNewline -Encoding utf8
    Copy-Item -LiteralPath (Join-Path $site 'vultured.svg') -Destination $destination
}

Write-Output $pages.FullName
