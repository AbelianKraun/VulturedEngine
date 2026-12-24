using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Draws grass blades for a <see cref="Terrain"/>: one instanced draw per 16 m tile, each instance a blade
/// the vertex shader builds and bends in the wind. Tiles build their blades the first time they come into
/// range, are culled by frustum and distance, and are thinned out with distance by drawing only a prefix
/// of their (randomly ordered) blades.
/// </summary>
internal sealed unsafe class GrassRenderer : IDisposable
{
    public const float TileSize = 16f;

    /// <summary>Vertices of one blade: five triangles from a tapering strip of three quads and a tip.</summary>
    private const uint VerticesPerBlade = 15;

    private const ShaderStageFlags AllStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    private sealed class Tile
    {
        public GpuBuffer? Buffer;
        public int Count;
        public bool Built;
        public BoundingSphere Bounds;
        public Vector3 Min, Max;
    }

    private readonly record struct Draw(Tile Tile, uint Count);

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _pipeline;
    private readonly Pipeline _prepass;
    private readonly DebugPipelines _debug;
    private readonly PipelineOptions _options;
    private readonly List<Draw> _draws = [];
    private Terrain? _terrain;
    private GrassSettings? _settings;
    private Tile?[] _tiles = [];
    private int _tilesPerSide;

    /// <summary>Blades drawn last frame.</summary>
    public int Instances { get; private set; }

    public GrassRenderer(GraphicsDevice gd, PipelineLayout layout, SampleCountFlags samples, DebugPipelines debug)
    {
        _gd = gd;
        _vk = gd.Vk;
        _layout = layout;
        _debug = debug;
        var options = _options = new PipelineOptions(
            "grass.vert", "grass.frag", VertexInput.GrassInstance, RenderTarget.HdrFormat, samples,
            CompareOp.Less, DepthWrite: true, CullModeFlags.None);
        _pipeline = PipelineFactory.Create(gd, layout, options);
        _prepass = PipelineFactory.Create(gd, layout, ScreenSpacePasses.PrepassOptions(options), "Grass screen-space prepass");
    }

    public void SetTerrain(Terrain? terrain)
    {
        Unsubscribe();
        _terrain = terrain;
        ClearTiles();
        if (terrain is null) return;
        terrain.SplatChanged += OnSplatChanged;
        terrain.HolesChanged += OnHolesChanged;
        terrain.HeightsChanged += OnHeightsChanged;
        _tilesPerSide = (int)MathF.Ceiling(terrain.Heightfield.WorldSize / TileSize);
        _tiles = new Tile?[_tilesPerSide * _tilesPerSide];
    }

    /// <summary>Picks the tiles to draw and how many blades of each.</summary>
    public void Prepare(Vector3 cameraPosition, in Frustum view, GrassSettings? settings)
    {
        _draws.Clear();
        Instances = 0;
        if (!ReferenceEquals(settings, _settings))
        {
            ClearTiles();
            _settings = settings;
        }
        if (_terrain is not { } terrain || settings is null) return;

        var field = terrain.Heightfield;
        var origin = field.Origin;
        var range = settings.MaxDistance;
        var first = FloorTile((new Vector2(cameraPosition.X, cameraPosition.Z) - new Vector2(range) - origin) / TileSize);
        var last = FloorTile((new Vector2(cameraPosition.X, cameraPosition.Z) + new Vector2(range) - origin) / TileSize);
        long total = 0;
        var wanted = new List<(Tile Tile, float Count)>();
        for (var tz = Math.Max((int)first.Y, 0); tz <= Math.Min((int)last.Y, _tilesPerSide - 1); tz++)
        for (var tx = Math.Max((int)first.X, 0); tx <= Math.Min((int)last.X, _tilesPerSide - 1); tx++)
        {
            var tile = GetTile(tx, tz, terrain, settings);
            if (tile.Count == 0 || !view.Intersects(tile.Bounds)) continue;
            var distance = Vector3.Distance(cameraPosition, Vector3.Clamp(cameraPosition, tile.Min, tile.Max));
            if (distance >= range) continue;
            var keep = 1f - Smooth(settings.FullDensityDistance, range, distance);
            var count = tile.Count * keep;
            if (count < 1f) continue;
            wanted.Add((tile, count));
            total += (long)count;
        }

        var scale = total > settings.MaxInstances ? (float)settings.MaxInstances / total : 1f;
        foreach (var (tile, count) in wanted)
        {
            var n = (uint)(count * scale);
            if (n == 0) continue;
            _draws.Add(new Draw(tile, n));
            Instances += (int)n;
        }
    }

    public void Record(CommandBuffer cmd, ref TerrainRenderer.Push push, bool prepass)
    {
        if (_draws.Count == 0 || _settings is not { } settings) return;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, prepass ? _prepass : _debug.Select(_pipeline, _layout, _options));
        push.A = new Vector4(settings.FullDensityDistance, settings.MaxDistance, settings.BladeWidth, 0);
        push.B = new Vector4(settings.MinBladeHeight, settings.MaxBladeHeight - settings.MinBladeHeight, 0, 0);
        fixed (TerrainRenderer.Push* p = &push)
            _vk.CmdPushConstants(cmd, _layout, AllStages, 0, (uint)sizeof(TerrainRenderer.Push), p);
        foreach (var (tile, count) in _draws)
        {
            var buffer = tile.Buffer!.Handle;
            ulong offset = 0;
            _vk.CmdBindVertexBuffers(cmd, 0, 1, in buffer, in offset);
            _vk.CmdDraw(cmd, VerticesPerBlade, count, 0, 0);
        }
    }

    private Tile GetTile(int tx, int tz, Terrain terrain, GrassSettings settings)
    {
        var index = tz * _tilesPerSide + tx;
        var tile = _tiles[index] ??= new Tile();
        if (tile.Built) return tile;

        var field = terrain.Heightfield;
        var min = field.Origin + new Vector2(tx, tz) * TileSize;
        var blades = GrassScatter.Generate(field, terrain.Splat, settings, min, TileSize, index);
        tile.Built = true;
        tile.Count = blades.Count;
        tile.Buffer?.Dispose(); // GpuBuffer defers its own destruction past the frames in flight.
        tile.Buffer = null;
        if (blades.Count == 0) return tile;

        float low = float.MaxValue, high = float.MinValue;
        for (var i = 0; i <= 8; i++)
        for (var j = 0; j <= 8; j++)
        {
            var h = field.GetHeight(min.X + i * TileSize / 8, min.Y + j * TileSize / 8);
            low = MathF.Min(low, h);
            high = MathF.Max(high, h);
        }
        high += settings.MaxBladeHeight + 1f; // Blades sway and the ground bulges between the probes.
        low -= 1f;
        tile.Min = new Vector3(min.X, low, min.Y);
        tile.Max = new Vector3(min.X + TileSize, high, min.Y + TileSize);
        var center = (tile.Min + tile.Max) / 2;
        tile.Bounds = new BoundingSphere(center, Vector3.Distance(center, tile.Max));

        tile.Buffer = new GpuBuffer(_gd, (ulong)(blades.Count * sizeof(GrassBlade)), BufferUsageFlags.VertexBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        tile.Buffer.Write<GrassBlade>(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(blades));
        return tile;
    }

    /// <summary>Rebuilds the tiles a paint stroke touched the next time they are needed.</summary>
    private void OnSplatChanged(TexelRect rect)
    {
        if (_terrain is null) return;
        var splat = _terrain.Splat;
        // Bilinear sampling can use an edited texel up to half a texel beyond its rectangle.
        Rebuild(rect, splat.WorldSize / splat.Resolution, margin: 0.5f);
    }

    // The slope that grass grows on looks two cells away.
    private void OnHeightsChanged(TexelRect samples)
    {
        if (_terrain is not null) Rebuild(samples, _terrain.Heightfield.CellSize, margin: 2);
    }

    private void OnHolesChanged(TexelRect cells)
    {
        if (_terrain is not null) Rebuild(cells, _terrain.Heightfield.CellSize, margin: 0);
    }

    private void Rebuild(TexelRect rect, float unit, float margin)
    {
        if (_tiles.Length == 0) return;
        int tx0 = Math.Max((int)MathF.Floor((rect.X - margin) * unit / TileSize), 0);
        int tz0 = Math.Max((int)MathF.Floor((rect.Y - margin) * unit / TileSize), 0);
        int tx1 = Math.Min((int)MathF.Floor((rect.X + rect.Width + margin) * unit / TileSize), _tilesPerSide - 1);
        int tz1 = Math.Min((int)MathF.Floor((rect.Y + rect.Height + margin) * unit / TileSize), _tilesPerSide - 1);
        for (var tz = tz0; tz <= tz1; tz++)
        for (var tx = tx0; tx <= tx1; tx++)
            if (_tiles[tz * _tilesPerSide + tx] is { } tile) tile.Built = false;
    }

    private void Unsubscribe()
    {
        if (_terrain is null) return;
        _terrain.SplatChanged -= OnSplatChanged;
        _terrain.HolesChanged -= OnHolesChanged;
        _terrain.HeightsChanged -= OnHeightsChanged;
    }

    private void ClearTiles()
    {
        foreach (var tile in _tiles)
            tile?.Buffer?.Dispose();
        Array.Clear(_tiles);
        _draws.Clear();
        Instances = 0;
    }

    private static Vector2 FloorTile(Vector2 v) => new(MathF.Floor(v.X), MathF.Floor(v.Y));

    private static float Smooth(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / MathF.Max(edge1 - edge0, 1e-4f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    public void Dispose()
    {
        Unsubscribe();
        _vk.DestroyPipeline(_gd.Device, _pipeline, null);
        _vk.DestroyPipeline(_gd.Device, _prepass, null);
        foreach (var tile in _tiles) tile?.Buffer?.Dispose();
    }
}
