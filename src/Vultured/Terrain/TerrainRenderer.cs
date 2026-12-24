using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>What the terrain passes drew last frame.</summary>
/// <param name="Chunks">Terrain chunks drawn in the camera view.</param>
/// <param name="Triangles">Terrain triangles drawn in the camera view, skirts included.</param>
/// <param name="ShadowChunks">Chunk draws across all shadow cascades.</param>
/// <param name="GrassBlades">Grass blades drawn in the camera view.</param>
/// <param name="Vegetation">Trees and bushes drawn in the camera view.</param>
public readonly record struct TerrainStats(int Chunks, int Triangles, int ShadowChunks, int GrassBlades = 0, int Vegetation = 0);

/// <summary>
/// Draws a <see cref="Terrain"/> inside the scene and shadow passes of the <see cref="Renderer"/>,
/// with the same pipeline layout as meshes and particles.
/// </summary>
internal sealed unsafe class TerrainRenderer : IDisposable
{
    private const ShaderStageFlags AllStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    /// <summary>Mirror of the Object push constant block in common.glsl; the terrain shaders reuse its fields.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Push
    {
        public Vector4 A;
        public Vector4 B;
        public Vector4 C;
        public int ShadowCascade;
    }

    private readonly record struct Visible(int Chunk, int Lod, float Morph);

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _pipeline;
    private readonly Pipeline _prepass;
    private readonly Pipeline _shadowPipeline;
    private readonly GrassRenderer _grass;
    private readonly SampleCountFlags _samples;
    private GrassFieldRenderer? _grassField;
    private Scene? _grassScene;
    private readonly VegetationRenderer _vegetation;
    private VegetationSet? _vegetationSet;
    private readonly List<Visible> _weather = [];
    private readonly List<Visible> _localShadow = [];
    private readonly List<Visible> _visible = [];
    // Chunks whose triangles follow the ground marks. _visible holds the others.
    private readonly List<Visible> _marked = [];
    private Pipeline _markedPipeline, _markedPrepass;
    private readonly List<Visible>[] _shadow = new List<Visible>[ShadowCascades.Count];
    private readonly Func<DescriptorSet> _allocateMaterialSet;
    private readonly Action<DescriptorSet> _releaseMaterialSet;
    private readonly Action<DescriptorSet, uint, Sampler, ImageView> _writeImage;
    private readonly DebugPipelines _debug;
    private readonly PipelineOptions _options;
    private Terrain? _terrain;
    private DescriptorSet _materialSet;
    private Vector3[] _min = [], _max = [];
    private int _shapeVersion;
    private TerrainStats _stats;

    public TerrainStats Stats => _stats;
    public (int Near, int Mid, int Far) GrassLodCounts => DenseGrassEnabled ? _grassField?.Counts ?? default : default;
    public int GrassOccludedTiles => DenseGrassEnabled ? _grassField?.OccludedTiles ?? 0 : 0;
    private (GrassSettings? Authored, float Bias, GrassSettings? Drawn) _biasedGrass;

    /// <summary>The quality tier's factor for the distances of every level of detail.</summary>
    internal float LodBias { get; set; } = 1;
    /// <summary>The quality tier's factor for the distance at which plants cast shadows.</summary>
    internal float ShadowDistance { get; set; } = 1;

    /// <summary>Where ground marks are drawn: centre in world X and Z, and radius. Null while there are none.</summary>
    internal (Vector2 Center, float Range)? Marks { get; set; }

    private GrassSettings? ActiveGrass
    {
        get
        {
            var authored = _grassScene is { } scene && (scene.Landscape is not null || scene.OverridesProceduralGrass) ? scene.Grass : _terrain?.Grass;
            if (LodBias == 1 || authored is null) return authored;
            // The grass renderers rebuild their tiles for other settings, so the copy is kept.
            if (!ReferenceEquals(authored, _biasedGrass.Authored) || LodBias != _biasedGrass.Bias)
                _biasedGrass = (authored, LodBias, authored with
                {
                    NearLodDistance = authored.NearLodDistance * LodBias, FarLodDistance = authored.FarLodDistance * LodBias,
                    FullDensityDistance = authored.FullDensityDistance * LodBias, MaxDistance = authored.MaxDistance * LodBias,
                });
            return _biasedGrass.Drawn;
        }
    }

    internal bool DenseGrassEnabled => _terrain is not null && _gd.GraphicsQueueSupportsCompute
        && ActiveGrass is { GpuDriven: true, Density: > 0, MaxDistance: > 0 };
    internal bool GrassNeedsHiZ => DenseGrassEnabled && ActiveGrass!.OcclusionCulling;

    internal void ApplySceneGrass(Scene scene) => _grassScene = scene;

    public Terrain? Terrain
    {
        get => _terrain;
        set
        {
            if (ReferenceEquals(_terrain, value)) return;
            _terrain = value;
            _grass.SetTerrain(value);
            _grassField?.SetTerrain(value);
            if (_materialSet.Handle != 0) _releaseMaterialSet(_materialSet);
            _materialSet = default;
            _vegetationSet = null;
            _vegetation.SetSet(null);
            if (value is null) return;
            BuildMaterial(value);
            Measure(value);
        }
    }

    private void Measure(Terrain terrain)
    {
        _shapeVersion = terrain.ShapeVersion;
        var geometry = terrain.Geometry;
        var side = geometry.ChunkCells;
        _min = new Vector3[geometry.Chunks.Length];
        _max = new Vector3[geometry.Chunks.Length];
        for (var i = 0; i < geometry.Chunks.Length; i++)
        {
            var chunk = geometry.Chunks[i];
            var first = geometry.Vertices[chunk.VertexOffset].Position;
            var last = geometry.Vertices[chunk.VertexOffset + (side + 1) * (side + 1) - 1].Position;
            _min[i] = new Vector3(first.X, chunk.MinY, first.Z);
            _max[i] = new Vector3(last.X, chunk.MaxY, last.Z);
        }
    }

    private void Refresh(Terrain terrain)
    {
        terrain.Refresh();
        if (_shapeVersion != terrain.ShapeVersion) Measure(terrain);
    }

    /// <param name="allocateMaterialSet">Allocates a descriptor set of the renderer's material layout (five image samplers).</param>
    /// <param name="releaseMaterialSet">Gives such a set back once the frames in flight are done with it.</param>
    public TerrainRenderer(GraphicsDevice gd, PipelineLayout layout, SampleCountFlags samples, DebugPipelines debug,
        Func<DescriptorSet> allocateMaterialSet, Action<DescriptorSet> releaseMaterialSet,
        Action<DescriptorSet, uint, Sampler, ImageView> writeImage)
    {
        _allocateMaterialSet = allocateMaterialSet;
        _releaseMaterialSet = releaseMaterialSet;
        _writeImage = writeImage;
        _gd = gd;
        _vk = gd.Vk;
        _layout = layout;
        _samples = samples;
        _debug = debug;
        for (var i = 0; i < _shadow.Length; i++) _shadow[i] = [];
        _grass = new GrassRenderer(gd, layout, samples, debug);
        _vegetation = new VegetationRenderer(gd, layout, samples, debug);
        var options = _options = new PipelineOptions(
            "terrain.vert", "terrain.frag", VertexInput.Surface, RenderTarget.HdrFormat, samples,
            CompareOp.Less, DepthWrite: true, CullModeFlags.BackBit);
        _pipeline = PipelineFactory.Create(gd, layout, options);
        _prepass = PipelineFactory.Create(gd, layout, ScreenSpacePasses.PrepassOptions(options), "Terrain screen-space prepass");
        _shadowPipeline = PipelineFactory.Create(gd, layout, new PipelineOptions(
            "terrain_shadow.vert", null, VertexInput.PositionTangent, ColorFormat: null, SampleCountFlags.Count1Bit,
            CompareOp.Less, DepthWrite: true, CullModeFlags.BackBit, DepthBias: true));
    }

    /// <summary>
    /// Bindings 0 to 3 are the weights, the layers' colours, their other maps and the layers of each patch; the last one holds
    /// their settings. The push constants keep C.y = morph factor, C.z = grid stride, C.w = vertices per chunk side.
    /// </summary>
    private void BuildMaterial(Terrain terrain)
    {
        _materialSet = _allocateMaterialSet();
        var material = terrain.Material;
        _writeImage(_materialSet, 0, terrain.SplatTexture.Sampler, terrain.SplatTexture.View);
        _writeImage(_materialSet, 1, material.Sampler, material.Colors.View);
        _writeImage(_materialSet, 2, material.Sampler, material.Details.View);
        _writeImage(_materialSet, 3, terrain.PatchTexture.Sampler, terrain.PatchTexture.View);
        var buffer = new DescriptorBufferInfo(material.Settings.Handle, 0, material.Settings.Size);
        var write = new WriteDescriptorSet(StructureType.WriteDescriptorSet, dstSet: _materialSet, dstBinding: Renderer.LayerDataBinding,
            descriptorCount: 1, descriptorType: DescriptorType.StorageBuffer, pBufferInfo: &buffer);
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    /// <summary>Chooses each chunk's level of detail and which chunks the camera and each sun cascade can see.</summary>
    public void Prepare(int frameIndex, Vector3 cameraPosition, in Frustum cameraView, ReadOnlySpan<Frustum> cascadeViews, Frustum? weatherView = null)
    {
        _visible.Clear();
        _marked.Clear();
        _weather.Clear();
        foreach (var list in _shadow) list.Clear();
        _stats = default;
        if (_terrain is not { } terrain) return;

        Refresh(terrain);
        var geometry = terrain.Geometry;
        var triangles = 0;
        for (var i = 0; i < geometry.Chunks.Length; i++)
        {
            var bounds = geometry.Chunks[i].Bounds;
            var nearest = Vector3.Clamp(cameraPosition, _min[i], _max[i]);
            var distance = Vector3.Distance(cameraPosition, nearest);
            var (lod, morph) = TerrainGeometry.SelectLod(distance, terrain.Options.LodDistance * LodBias, geometry.LodCount);
            var entry = new Visible(i, lod, morph);
            if (weatherView is { } exposed && exposed.Intersects(bounds)) _weather.Add(entry);
            if (cameraView.Intersects(bounds))
            {
                (TakesMarks(i) ? _marked : _visible).Add(entry);
                triangles += (terrain.TryGetCut(i, out var cut) ? cut.TotalCount : geometry.Lods[lod].TotalIndexCount) / 3;
            }
            for (var c = 0; c < cascadeViews.Length; c++)
                if (cascadeViews[c].Intersects(bounds)) _shadow[c].Add(entry);
        }
        _grass.Prepare(cameraPosition, in cameraView, DenseGrassEnabled ? null : ActiveGrass);
        if (!ReferenceEquals(terrain.Vegetation, _vegetationSet))
        {
            _vegetationSet = terrain.Vegetation;
            _vegetation.SetSet(_vegetationSet);
        }
        _vegetation.Prepare(frameIndex, cameraPosition, in cameraView, cascadeViews, LodBias, ShadowDistance);
        var (near, mid, far) = GrassLodCounts;
        _stats = new TerrainStats(_visible.Count + _marked.Count, triangles, _shadow.Sum(static s => s.Count), _grass.Instances + near + mid + far, _vegetation.Instances);
    }

    private bool TakesMarks(int chunk)
    {
        if (Marks is not { } marks || !_gd.SupportsTessellation) return false;
        var nearest = Vector2.Clamp(marks.Center, new(_min[chunk].X, _min[chunk].Z), new(_max[chunk].X, _max[chunk].Z));
        return Vector2.DistanceSquared(nearest, marks.Center) <= marks.Range * marks.Range;
    }

    internal void RecordUploads(CommandBuffer cmd, int frameIndex)
    {
        if (_terrain is not { } terrain) return;
        Refresh(terrain);
        terrain.RecordUploads(cmd, frameIndex);
        terrain.SplatTexture.RecordUpload(cmd, frameIndex, terrain.Splat.Texels);
        terrain.PatchTexture.RecordUpload(cmd, frameIndex, MemoryMarshal.AsBytes(terrain.Splat.Patches));
    }

    internal void RecordGrassInteraction(CommandBuffer cmd, int frameIndex, float delta, in WindField wind, GpuProfiler profiler)
    {
        if (DenseGrassEnabled && _grassField is null)
        {
            _grassField = new GrassFieldRenderer(_gd, _layout, _samples, _debug);
            _grassField.SetTerrain(_terrain);
        }
        _grassField?.BeginFrame(cmd, frameIndex, DenseGrassEnabled ? ActiveGrass : null, _grassScene?.GrassInteractions, delta, in wind, profiler);
    }

    internal void RecordGrassGeneration(CommandBuffer cmd, in Renderer.FrameUniforms uniforms, GpuProfiler profiler,
        ImageView hiZ = default, Sampler sampler = default, bool readCounts = true)
    {
        if (!DenseGrassEnabled) return;
        _grassField!.RecordGeneration(cmd, in uniforms.ViewProjection, uniforms.CameraPosition.AsVector3(),
            uniforms.CloudWind, ActiveGrass!.MaxDistance, hiZ, sampler, readCounts, profiler);
    }

    internal void AppendGrassPrepass(CommandBuffer cmd, GpuProfiler profiler)
    {
        var scope = profiler.Begin(cmd, "Grass screen prepass");
        _grassField!.RecordDraw(cmd, prepass: true);
        profiler.End(cmd, scope);
    }

    internal void Record(CommandBuffer cmd, GpuProfiler? profiler, bool prepass = false)
    {
        if (_terrain is not { } terrain) return;
        var scope = profiler?.Begin(cmd, "Terrain") ?? -1;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, prepass ? _prepass : _debug.Select(_pipeline, _layout, _options));
        var set = _materialSet;
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 1, 1, in set, 0, null);
        var push = new Push();
        DrawChunks(cmd, terrain, _visible, push, includeSkirts: true);
        if (_marked.Count > 0)
        {
            var options = _options with { TessellationControl = "terrain_marks.tesc", TessellationEvaluation = "terrain_marks.tese" };
            if (_markedPipeline.Handle == 0)
            {
                _markedPipeline = PipelineFactory.Create(_gd, _layout, options, "Terrain with ground marks");
                _markedPrepass = PipelineFactory.Create(_gd, _layout, ScreenSpacePasses.PrepassOptions(options), "Terrain with ground marks, screen-space prepass");
            }
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, prepass ? _markedPrepass : _debug.Select(_markedPipeline, _layout, options));
            DrawChunks(cmd, terrain, _marked, push, includeSkirts: true);
        }
        profiler?.End(cmd, scope);
        scope = profiler?.Begin(cmd, "Grass") ?? -1;
        if (DenseGrassEnabled)
        {
            if (!prepass) _grassField!.RecordDraw(cmd, prepass: false);
        }
        else _grass.Record(cmd, ref push, prepass);
        profiler?.End(cmd, scope);
        scope = profiler?.Begin(cmd, "Vegetation") ?? -1;
        _vegetation.Record(cmd, ref push, prepass);
        profiler?.End(cmd, scope);
    }

    /// <summary>
    /// Draws what the cascade can see: terrain chunks with their own shadow pipeline (the vertices are already
    /// in world space, so the renderer's per-object one does not fit), then plants with theirs. Leaves either bound.
    /// </summary>
    public void RecordShadow(CommandBuffer cmd, int cascade)
    {
        if (_terrain is not { } terrain) return;
        var push = new Push { ShadowCascade = cascade };
        if (_shadow[cascade].Count > 0)
        {
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _shadowPipeline);
            DrawChunks(cmd, terrain, _shadow[cascade], push, includeSkirts: false);
        }
        _vegetation.RecordShadow(cmd, cascade, ref push);
    }

    internal bool IntersectsLocalShadow(Vector3 position, float range)
    {
        if (_terrain is not { } terrain) return false;
        var field = terrain.Heightfield;
        var min = new Vector3(field.Origin.X, field.MinHeight, field.Origin.Y);
        var max = new Vector3(min.X + field.WorldSize, field.MaxHeight, min.Z + field.WorldSize);
        return Vector3.DistanceSquared(position, Vector3.Clamp(position, min, max)) <= range * range;
    }

    internal void RecordLocalShadow(CommandBuffer cmd, int projection, in Frustum view)
    {
        if (_terrain is not { } terrain) return;
        _localShadow.Clear();
        for (var i = 0; i < _min.Length; i++)
            if (view.Intersects(new Aabb(_min[i], _max[i])))
                _localShadow.Add(new Visible(i, 0, 0));

        if (_localShadow.Count == 0) return;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _shadowPipeline);
        DrawChunks(cmd, terrain, _localShadow, new Push { ShadowCascade = projection }, includeSkirts: false);
    }

    internal void RecordWeatherDepth(CommandBuffer cmd)
    {
        if (_terrain is not { } terrain || _weather.Count == 0) return;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _shadowPipeline);
        DrawChunks(cmd, terrain, _weather, new Push { ShadowCascade = -1 }, includeSkirts: false);
    }

    private void DrawChunks(CommandBuffer cmd, Terrain terrain, List<Visible> chunks, Push push, bool includeSkirts)
    {
        var vertices = terrain.VertexBuffer;
        ulong offset = 0;
        _vk.CmdBindVertexBuffers(cmd, 0, 1, in vertices, in offset);
        _vk.CmdBindIndexBuffer(cmd, terrain.IndexBuffer, 0, IndexType.Uint16);
        var geometry = terrain.Geometry;
        push.C.W = geometry.ChunkCells + 1;
        foreach (var (chunk, lod, morph) in chunks)
        {
            // Full detail, whatever the distance: a coarser grid could not follow the edge of the hole.
            if (terrain.TryGetCut(chunk, out var cut))
            {
                if (cut.Indices is null) continue;
                push.C.Y = 0;
                push.C.Z = 1;
                _vk.CmdPushConstants(cmd, _layout, AllStages, 0, (uint)sizeof(Push), &push);
                _vk.CmdBindIndexBuffer(cmd, cut.Indices.Handle, 0, IndexType.Uint16);
                _vk.CmdDrawIndexed(cmd, (uint)(includeSkirts ? cut.TotalCount : cut.GridCount), 1, 0, geometry.Chunks[chunk].VertexOffset, 0);
                _vk.CmdBindIndexBuffer(cmd, terrain.IndexBuffer, 0, IndexType.Uint16);
                continue;
            }
            push.C.Y = morph;
            push.C.Z = 1 << lod;
            _vk.CmdPushConstants(cmd, _layout, AllStages, 0, (uint)sizeof(Push), &push);
            var range = geometry.Lods[lod];
            var count = includeSkirts ? range.TotalIndexCount : range.GridIndexCount;
            _vk.CmdDrawIndexed(cmd, (uint)count, 1, (uint)range.FirstIndex, geometry.Chunks[chunk].VertexOffset, 0);
        }
    }

    internal void ReleaseViewSlots() => _vegetation.ReleaseViewSlots();

    public void Dispose()
    {
        _grass.Dispose();
        _grassField?.Dispose();
        _vegetation.Dispose();
        _vk.DestroyPipeline(_gd.Device, _pipeline, null);
        _vk.DestroyPipeline(_gd.Device, _prepass, null);
        _vk.DestroyPipeline(_gd.Device, _shadowPipeline, null);
        _vk.DestroyPipeline(_gd.Device, _markedPipeline, null);
        _vk.DestroyPipeline(_gd.Device, _markedPrepass, null);
    }
}
