using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

// The terrain on WebGPU: one mesh with every chunk, whose levels of detail are ranges of its indices, and a material of
// texture arrays that terrain.wgsl blends (TerrainRenderer.cs and TerrainMaterial.cs on desktop).
internal sealed partial class WebGpuRenderer
{
    private sealed class GpuTerrain
    {
        public int Id, Mesh, Build, HoleVersion;
        /// <summary>The indices of the chunks that holes cut, which follow those all chunks share.</summary>
        public Dictionary<int, (int First, int Count)> Cuts { get; } = [];
    }

    private static int _terrainShader;
    private static bool _terrainShaderReady;
    private GpuTerrain? _terrain;

    /// <summary>Draws the ground of the active scene, and frees it once the scene has none.</summary>
    internal void DrawTerrain(WebTerrain? terrain, Camera camera, float aspect)
    {
        if (terrain is null)
        {
            ReleaseTerrain();
            return;
        }
        if (!TerrainShaderReady()) return;
        var moved = terrain.RefreshHeights();
        if (_terrain?.Build != terrain.Build)
        {
            ReleaseTerrain();
            _terrain = UploadTerrain(terrain);
            moved.Clear();
        }
        var gpu = _terrain!;
        foreach (var chunk in moved)
        {
            var size = terrain.Geometry.VerticesPerChunk;
            var vertices = Vertices(terrain.Geometry.Vertices.AsSpan(chunk * size, size));
            UpdateMeshRange(gpu.Mesh, chunk * vertices.Length, vertices);
        }
        UploadSplat(gpu.Id, terrain.Splat, terrain.Splat.TakeDirty());
        if (gpu.HoleVersion != terrain.Heightfield.Holes.Version) UploadIndices(gpu, terrain);

        var geometry = terrain.Geometry;
        var frustum = new Frustum(camera.ViewProjection(aspect));
        var (all, seen) = (new List<int>(geometry.Chunks.Length * 3), new List<int>());
        var cells = geometry.ChunkCells + 1;
        for (var i = 0; i < geometry.Chunks.Length; i++)
        {
            var chunk = geometry.Chunks[i];
            var (low, high) = (geometry.Vertices[chunk.VertexOffset].Position, geometry.Vertices[chunk.VertexOffset + cells * cells - 1].Position);
            var nearest = Vector3.Clamp(camera.Position, low with { Y = chunk.MinY }, high with { Y = chunk.MaxY });
            var lod = geometry.Lods[TerrainGeometry.SelectLod(Vector3.Distance(camera.Position, nearest), terrain.Options.LodDistance, geometry.LodCount).Level];
            var (first, count) = gpu.Cuts.TryGetValue(i, out var cut) ? cut : (lod.FirstIndex, lod.TotalIndexCount);
            if (count == 0) continue;
            ReadOnlySpan<int> range = [first, count, chunk.VertexOffset];
            all.AddRange(range);
            if (frustum.Intersects(chunk.Bounds)) seen.AddRange(range);
        }
        if (all.Count == 0) return;
        var surface = new SurfaceSettings { Metallic = 0 };
        var data = new DrawData(Matrix4x4.Identity, NormalMatrix.Compute(Matrix4x4.Identity), Vector4.One, new(0, 1, -1, 0), new(0, 0, 0, 1),
            new(0, BitConverter.UInt32BitsToSingle(uint.MaxValue), GraphRow(null), BitConverter.UInt32BitsToSingle(LightChannels.All)),
            ShadingConstants.Toon(surface, false), default, ShadingConstants.Coat(surface), ShadingConstants.Sheen(surface),
            ShadingConstants.Relief(surface, false), ShadingConstants.Mapping(surface, _seconds).WithGroundMarks(true));
        UseTerrain(_terrainShader, gpu.Id, Ranges(seen), Ranges(all));
        Draw(gpu.Mesh, 0, 0, 0, 0, 0, 0, 0, Bytes(data), [], false, false, 0, "", WeatherView is not null, 0, -1, 0, 0, 0, 0);

        static int[] Ranges(List<int> ranges) => [.. ranges];
    }

    private static bool TerrainShaderReady()
    {
        if (_terrainShaderReady) return true;
        if (_terrainShader == 0)
        {
            using var reader = new StreamReader(typeof(WebGpuRenderer).Assembly.GetManifestResourceStream("terrain.wgsl")!);
            _terrainShader = AddTerrainShader(WebShader.SourceMarker + "\n" + reader.ReadToEnd().ReplaceLineEndings("\n"), WebShader.SourceMarker);
        }
        if (ShaderState(_terrainShader) is not { } problem) return false;
        if (problem.Length > 0) throw new InvalidOperationException($"The terrain's shader does not compile: {problem}");
        return _terrainShaderReady = true;
    }

    private static GpuTerrain UploadTerrain(WebTerrain terrain)
    {
        var (splat, layers, geometry) = (terrain.Splat, terrain.Layers, terrain.Geometry);
        var side = TerrainLayerImages.Side(layers, terrain.Options.LayerResolution);
        var details = layers.Where(TerrainLayerImages.HasDetail).ToArray();
        var id = AddTerrain(MemoryMarshal.AsBytes(GpuTerrainLayer.Pack(layers, terrain.Options).AsSpan()).ToArray(),
            splat.Resolution, splat.SliceCount, splat.PatchesPerSide, side, layers.Length, details.Length);
        for (var i = 0; i < layers.Length; i++) TerrainImage(id, false, i, TerrainLayerImages.Color(layers[i], side));
        for (var i = 0; i < details.Length; i++) TerrainImage(id, true, i, TerrainLayerImages.Detail(details[i], side));
        splat.TakeDirty();
        UploadSplat(id, splat, new(0, 0, splat.Resolution, splat.Resolution));

        var gpu = new GpuTerrain { Id = id, Build = terrain.Build, Mesh = AddMesh(Vertices(geometry.Vertices), new byte[4]) };
        UploadIndices(gpu, terrain);
        return gpu;
    }

    /// <summary>No morph between levels here, so the tangents that hold it on desktop become the axis that terrain.wgsl expects.</summary>
    private static byte[] Vertices(ReadOnlySpan<Vertex> source)
    {
        var vertices = new SkinVertex[source.Length];
        for (var i = 0; i < vertices.Length; i++) vertices[i] = new(source[i] with { Tangent = new(1, 0, 0, 1) }, default);
        return MemoryMarshal.AsBytes(vertices.AsSpan()).ToArray();
    }

    private static void UploadIndices(GpuTerrain gpu, WebTerrain terrain)
    {
        var (geometry, holes) = (terrain.Geometry, terrain.Heightfield.Holes);
        var indices = new List<uint>(geometry.Indices.Length);
        foreach (var index in geometry.Indices) indices.Add(index);
        gpu.Cuts.Clear();
        for (var i = 0; i < geometry.Chunks.Length && holes.Count > 0; i++)
        {
            var (x, z) = (geometry.Chunks[i].X, geometry.Chunks[i].Z);
            if (!geometry.IsCut(holes, x, z)) continue;
            var cut = geometry.CutIndices(holes, x, z).Indices;
            gpu.Cuts[i] = (indices.Count, cut.Length);
            foreach (var index in cut) indices.Add(index);
        }
        UpdateMesh(gpu.Mesh, [], MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(indices)).ToArray());
        gpu.HoleVersion = holes.Version;
    }

    private static void UploadSplat(int terrain, SplatMap splat, TexelRect rect)
    {
        if (rect.IsEmpty) return;
        for (var slice = 0; slice < splat.SliceCount; slice++)
        {
            var texels = splat.Slice(slice);
            var rows = new byte[rect.Width * rect.Height * 4];
            for (var y = 0; y < rect.Height; y++)
                texels.Slice(((rect.Y + y) * splat.Resolution + rect.X) * 4, rect.Width * 4).CopyTo(rows.AsSpan(y * rect.Width * 4));
            TerrainWeights(terrain, slice, rect.X, rect.Y, rect.Width, rect.Height, rows);
        }
        TerrainPatches(terrain, splat.PatchesPerSide, MemoryMarshal.AsBytes(splat.Patches).ToArray());
    }

    private void ReleaseTerrain()
    {
        if (_terrain is not { } terrain) return;
        RemoveTerrain(terrain.Id);
        ReleaseMesh(terrain.Mesh);
        _terrain = null;
    }

    [JSImport("addTerrainShader", "vulturedWeb")]
    private static partial int AddTerrainShader(string code, string marker);
    /// <summary>The next <c>drawMesh</c> draws these ranges of the terrain: first index, count and base vertex of each.</summary>
    [JSImport("useTerrain", "vulturedWeb")]
    private static partial void UseTerrain(int shader, int terrain, int[] seen, int[] all);
    [JSImport("addTerrain", "vulturedWeb")]
    private static partial int AddTerrain(byte[] settings, int resolution, int slices, int patches, int side, int colors, int details);
    /// <summary>Overwrites part of a mesh's vertices, from a byte on.</summary>
    [JSImport("updateMeshRange", "vulturedWeb")]
    private static partial void UpdateMeshRange(int mesh, int offset, byte[] vertices);
    [JSImport("terrainImage", "vulturedWeb")]
    private static partial void TerrainImage(int terrain, bool detail, int layer, byte[] rgba);
    [JSImport("terrainWeights", "vulturedWeb")]
    private static partial void TerrainWeights(int terrain, int slice, int x, int y, int width, int height, byte[] rgba);
    [JSImport("terrainPatches", "vulturedWeb")]
    private static partial void TerrainPatches(int terrain, int side, byte[] masks);
    [JSImport("removeTerrain", "vulturedWeb")]
    private static partial void RemoveTerrain(int terrain);
}
