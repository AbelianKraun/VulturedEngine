using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Where light cookies and area-light images live on the GPU: a layer index per texture, -1 when there is none.</summary>
internal interface ILightImages
{
    /// <summary>Called once per frame before the lookups below.</summary>
    void BeginFrame();
    int ImageLayer(Texture? texture);
    int CubeLayer(CubeTexture? cube);
}

/// <summary>
/// Per-frame GPU storage for clustered forward shading: every light, the light list of each cluster,
/// and the flat index list those ranges point into. Culling runs on the CPU each frame (see <see cref="ClusterAssigner"/>).
/// </summary>
internal sealed unsafe class ClusteredLights : IDisposable
{
    /// <summary>Point and spot lights shaded per frame; extra lights are ignored.</summary>
    public const int MaxLights = 1024;

    /// <summary>Total light references across all clusters. Clusters past this budget lose their lights.</summary>
    private const int MaxIndices = 1 << 18;

    private readonly record struct FrameBuffers(GpuBuffer Lights, GpuBuffer Ranges, GpuBuffer Indices);

    private readonly List<FrameBuffers> _frames = [];
    private readonly GraphicsDevice _gd;
    private readonly ClusterAssigner _assigner = new();
    private readonly GpuLight[] _gpuLights = new GpuLight[MaxLights];
    private readonly ViewSphere[] _volumes = new ViewSphere[MaxLights];
    private readonly ClusterRange[] _ranges = new ClusterRange[LightClusters.Count];
    private readonly uint[] _indices = new uint[MaxIndices];
    private bool _warnedLimit;
    private bool _warnedIndices;

    private readonly ILightImages _images;

    public ClusteredLights(GraphicsDevice gd, int framesInFlight, ILightImages images)
    {
        _gd = gd;
        _images = images;
        EnsureSlot(framesInFlight - 1);
    }

    public void EnsureSlot(int slot)
    {
        const BufferUsageFlags usage = BufferUsageFlags.StorageBufferBit;
        const MemoryPropertyFlags memory = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        while (_frames.Count <= slot)
        {
            var name = $"View light slot {_frames.Count}";
            _frames.Add(new FrameBuffers(
                new GpuBuffer(_gd, (ulong)(MaxLights * sizeof(GpuLight)), usage, memory, $"{name} lights"),
                new GpuBuffer(_gd, (ulong)(LightClusters.Count * sizeof(ClusterRange)), usage, memory, $"{name} ranges"),
                new GpuBuffer(_gd, MaxIndices * sizeof(uint), usage, memory, $"{name} indices")));
        }
    }

    /// <summary>The buffers a frame's descriptor set binds, as bindings 3, 4 and 5.</summary>
    public (GpuBuffer Lights, GpuBuffer Ranges, GpuBuffer Indices) Buffers(int frame) =>
        (_frames[frame].Lights, _frames[frame].Ranges, _frames[frame].Indices);

    /// <summary>Uploads the lights and their cluster assignment for a frame. Returns the number of lights used.</summary>
    public int Update(
        int frame, Camera camera, float aspect, ReadOnlySpan<PointLight> pointLights, ReadOnlySpan<SpotLight> spotLights,
        ReadOnlySpan<RectLight> rectLights, LocalShadowPlanner shadows)
    {
        var total = pointLights.Length + spotLights.Length + rectLights.Length;
        var count = Math.Min(total, MaxLights);
        if (total > MaxLights && !_warnedLimit)
        {
            _warnedLimit = true;
            Log.Warning($"{total} lights in the scene; only the first {MaxLights} are shaded.");
        }

        _images.BeginFrame();
        var view = camera.UseProjectionForLighting ? camera.ViewMatrix
            : Matrix4x4.CreateLookAt(camera.Position, camera.Position + camera.Forward, Vector3.UnitY);
        var n = 0;
        foreach (var light in pointLights)
        {
            if (n == count) break;
            _gpuLights[n] = LightPacking.Point(in light, _images.CubeLayer(light.Cookie),
                light.Shadow.Casts ? shadows.SlotNumber(ShadowLightKind.Point, n) : 0);
            _volumes[n++] = new ViewSphere(Vector3.Transform(light.Position, view), light.Range);
        }
        foreach (var light in spotLights)
        {
            if (n == count) break;
            _gpuLights[n] = LightPacking.Spot(in light, _images.ImageLayer(light.Cookie),
                light.Shadow.Casts ? shadows.SlotNumber(ShadowLightKind.Spot, n - pointLights.Length) : 0);
            var direction = _gpuLights[n].DirectionScale;
            var bounds = SpotCone.BoundingSphere(light.Position, new Vector3(direction.X, direction.Y, direction.Z), light.Range, light.OuterAngle);
            _volumes[n++] = bounds with { Center = Vector3.Transform(bounds.Center, view) };
        }
        foreach (var light in rectLights)
        {
            if (n == count) break;
            _gpuLights[n] = LightPacking.Rect(in light, _images.ImageLayer(light.Image),
                light.Shadow.Casts ? shadows.SlotNumber(ShadowLightKind.Area, n - pointLights.Length - spotLights.Length) : 0);
            var bounds = RectBounds.BoundingSphere(light.Position, light.Right, light.Up, light.Range);
            _volumes[n++] = bounds with { Center = Vector3.Transform(bounds.Center, view) };
        }

        var clusterView = new ClusterView(MathF.Tan(camera.FieldOfView * 0.5f), aspect, camera.Near, camera.Far,
            camera.UseProjectionForLighting && camera.Projection == ProjectionMode.Orthographic ? camera.OrthographicSize : 0);
        var used = _assigner.Assign(in clusterView, _volumes.AsSpan(0, count), _ranges, _indices);
        if (_assigner.Dropped > 0 && !_warnedIndices)
        {
            _warnedIndices = true;
            Log.Warning($"Light clusters ran out of room: {_assigner.Dropped} light references dropped (budget {MaxIndices}).");
        }

        var buffers = _frames[frame];
        buffers.Lights.Write(new ReadOnlySpan<GpuLight>(_gpuLights, 0, count));
        buffers.Ranges.Write<ClusterRange>(_ranges);
        if (used > 0) buffers.Indices.Write(new ReadOnlySpan<uint>(_indices, 0, used));
        return count;
    }

    internal void ReleaseViewSlots()
    {
        while (_frames.Count > Renderer.FramesInFlight)
        {
            var slot = _frames[^1];
            _frames.RemoveAt(_frames.Count - 1);
            slot.Lights.Dispose();
            slot.Ranges.Dispose();
            slot.Indices.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (var frame in _frames)
        {
            frame.Lights.Dispose();
            frame.Ranges.Dispose();
            frame.Indices.Dispose();
        }
    }
}
