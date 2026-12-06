# Writes samples/Sandbox/Assets/pyramid.gltf: a textured pyramid with a smaller,
# untextured child pyramid that has no normals. It exercises node hierarchy,
# 16-bit indices, external textures, colour factors and normal generation.
$ErrorActionPreference = 'Stop'
$out = Join-Path (Split-Path $PSScriptRoot -Parent) 'samples\Sandbox\Assets\pyramid.gltf'

$A = -0.5, 0, 0.5; $B = 0.5, 0, 0.5; $C = 0.5, 0, -0.5; $D = -0.5, 0, -0.5; $P = 0, 1, 0
$triangles = @(, @($A, $B, $P)) + @(, @($B, $C, $P)) + @(, @($C, $D, $P)) + @(, @($D, $A, $P)) +
             @(, @($A, $D, $C)) + @(, @($A, $C, $B))
$triangleUvs = @(0, 1), @(1, 1), @(0.5, 0)

$positions = [System.Collections.Generic.List[single]]::new()
$normals = [System.Collections.Generic.List[single]]::new()
$uvs = [System.Collections.Generic.List[single]]::new()
foreach ($t in $triangles) {
    $u = 0..2 | ForEach-Object { $t[1][$_] - $t[0][$_] }
    $v = 0..2 | ForEach-Object { $t[2][$_] - $t[0][$_] }
    $n = ($u[1] * $v[2] - $u[2] * $v[1]), ($u[2] * $v[0] - $u[0] * $v[2]), ($u[0] * $v[1] - $u[1] * $v[0])
    $len = [Math]::Sqrt($n[0] * $n[0] + $n[1] * $n[1] + $n[2] * $n[2])
    for ($i = 0; $i -lt 3; $i++) {
        $positions.AddRange([single[]]$t[$i])
        $normals.AddRange([single[]]($n | ForEach-Object { $_ / $len }))
        $uvs.AddRange([single[]]$triangleUvs[$i])
    }
}
$vertexCount = $positions.Count / 3
[uint16[]]$indices = 0..($vertexCount - 1)

function Get-Bytes($array, $size) {
    $bytes = [byte[]]::new($array.Count * $size)
    [Buffer]::BlockCopy($array, 0, $bytes, 0, $bytes.Length)
    , $bytes
}
$pb = Get-Bytes $positions.ToArray() 4
$nb = Get-Bytes $normals.ToArray() 4
$ub = Get-Bytes $uvs.ToArray() 4
$ib = Get-Bytes $indices 2
[byte[]]$buffer = $pb + $nb + $ub + $ib

$gltf = [ordered]@{
    asset       = @{ version = '2.0'; generator = 'tools/make-sample-model.ps1' }
    scene       = 0
    scenes      = @(@{ nodes = @(0) })
    nodes       = @(
        [ordered]@{ name = 'Pyramid'; mesh = 0; children = @(1) },
        [ordered]@{ name = 'Tip'; mesh = 1; translation = @(0, 1.15, 0); scale = @(0.35, 0.35, 0.35); rotation = @(0, 0.3826834, 0, 0.9238795) }
    )
    meshes      = @(
        @{ primitives = @(@{ attributes = [ordered]@{ POSITION = 0; NORMAL = 1; TEXCOORD_0 = 2 }; indices = 3; material = 0 }) },
        @{ primitives = @(@{ attributes = @{ POSITION = 0 }; indices = 3; material = 1 }) }
    )
    materials   = @(
        [ordered]@{ name = 'Checker'; pbrMetallicRoughness = @{ baseColorTexture = @{ index = 0 } } },
        [ordered]@{ name = 'Gold'; pbrMetallicRoughness = @{ baseColorFactor = @(1.0, 0.75, 0.2, 1.0) } }
    )
    textures    = @(@{ source = 0 })
    images      = @(@{ uri = 'checker.png' })
    accessors   = @(
        [ordered]@{ bufferView = 0; componentType = 5126; count = $vertexCount; type = 'VEC3'; min = @(-0.5, 0, -0.5); max = @(0.5, 1, 0.5) },
        [ordered]@{ bufferView = 1; componentType = 5126; count = $vertexCount; type = 'VEC3' },
        [ordered]@{ bufferView = 2; componentType = 5126; count = $vertexCount; type = 'VEC2' },
        [ordered]@{ bufferView = 3; componentType = 5123; count = $vertexCount; type = 'SCALAR' }
    )
    bufferViews = @(
        [ordered]@{ buffer = 0; byteOffset = 0; byteLength = $pb.Length; target = 34962 },
        [ordered]@{ buffer = 0; byteOffset = $pb.Length; byteLength = $nb.Length; target = 34962 },
        [ordered]@{ buffer = 0; byteOffset = $pb.Length + $nb.Length; byteLength = $ub.Length; target = 34962 },
        [ordered]@{ buffer = 0; byteOffset = $pb.Length + $nb.Length + $ub.Length; byteLength = $ib.Length; target = 34963 }
    )
    buffers     = @(@{ byteLength = $buffer.Length; uri = 'data:application/octet-stream;base64,' + [Convert]::ToBase64String($buffer) })
}
$gltf | ConvertTo-Json -Depth 10 | Set-Content $out -Encoding utf8
"Wrote $out ($vertexCount vertices)"
