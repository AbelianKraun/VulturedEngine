using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Draws <see cref="ParticleEmitter"/>s as instanced camera-facing quads, or streaks along each particle's velocity, inside the scene pass.
/// Each frame in flight owns an instance buffer, rewritten while the other frame is still on the GPU.
/// </summary>
internal sealed unsafe class ParticleRenderer : IDisposable
{
    /// <summary>Instances one frame can hold; the rest are dropped rather than overrunning the buffer.</summary>
    public const int MaxInstances = ParticleBatcher<Texture>.MaxInstances;

    private const ShaderStageFlags AllStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    /// <summary>Layout of the push constant block in particle.vert and particle.frag.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Matrix4x4 ViewProjection;
        public Vector4 Right;
        public Vector4 Up;
        public Vector4 Params; // x = additive, y/z = camera near/far
        public Vector4 Eye;
    }

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _alphaPipeline;
    private readonly Pipeline _additivePipeline;
    private readonly DebugPipelines _debug;
    private readonly PipelineOptions _options;
    private readonly Texture _softTexture;
    private readonly Func<Texture, Material> _createMaterial;
    private readonly Dictionary<Texture, Material> _materials = [];
    private readonly List<GpuBuffer> _instances = [];
    private readonly ParticleBatcher<Texture> _batcher = new(static emitter => emitter.DrawnTexture);
    private readonly List<(Material Material, ParticleBatch<Texture> Batch)> _batches = [];
    private Constants _constants;
    private int _frame;

    public ParticleRenderer(GraphicsDevice gd, PipelineLayout layout, SampleCountFlags samples, DebugPipelines debug,
        Func<Texture, Material> createMaterial)
    {
        _gd = gd;
        _vk = gd.Vk;
        _layout = layout;
        _debug = debug;
        _createMaterial = createMaterial;

        // Tested against depth so geometry hides them, but never written so particles don't cut each other out.
        var options = _options = new PipelineOptions(
            "particle.vert", "particle.frag", VertexInput.ParticleInstance, RenderTarget.HdrFormat, samples,
            CompareOp.Less, DepthWrite: false, CullModeFlags.None);
        _alphaPipeline = PipelineFactory.Create(gd, layout, options with { Blend = BlendMode.Alpha });
        _additivePipeline = PipelineFactory.Create(gd, layout, options with { Blend = BlendMode.Additive });
        _softTexture = CreateSoftTexture(gd);
        EnsureSlot(Renderer.FramesInFlight - 1);
    }

    private void EnsureSlot(int slot)
    {
        while (_instances.Count <= slot)
            _instances.Add(new GpuBuffer(_gd, (ulong)(MaxInstances * sizeof(ParticleInstance)), BufferUsageFlags.VertexBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"View particle slot {_instances.Count}"));
    }

    /// <summary>Writes this frame's instances, packed and batched by <see cref="ParticleBatcher{TSprite}"/>. Returns how many are drawn.</summary>
    public int Prepare(int frameIndex, Camera camera, in Matrix4x4 viewProjection, ReadOnlySpan<ParticleEmitter> emitters)
    {
        _frame = frameIndex;
        _batches.Clear();
        if (emitters.IsEmpty && frameIndex >= _instances.Count) return 0;
        EnsureSlot(frameIndex);
        var right = camera.Right;
        _constants = new Constants
        {
            ViewProjection = viewProjection,
            Right = new Vector4(right, 0),
            Up = new Vector4(Vector3.Cross(right, camera.Forward), 0),
            Params = new Vector4(0, camera.Near, camera.Far, 0),
            Eye = camera.Projection == ProjectionMode.Orthographic ? new Vector4(-camera.Forward, 0) : new Vector4(camera.Position, 1),
        };

        var written = _batcher.Prepare(camera.Position, emitters);
        _batcher.Instances.CopyTo(new Span<ParticleInstance>(_instances[frameIndex].Map(), MaxInstances));
        foreach (var batch in _batcher.Batches) _batches.Add((MaterialFor(batch.Sprite ?? _softTexture), batch));
        return written;
    }

    public void Record(CommandBuffer cmd)
    {
        if (_batches.Count == 0) return;

        var buffer = _instances[_frame].Handle;
        ulong offset = 0;
        _vk.CmdBindVertexBuffers(cmd, 0, 1, in buffer, in offset);

        bool? additive = null;
        Material? bound = null;
        foreach (var (material, batch) in _batches)
        {
            if (additive != batch.Additive)
            {
                additive = batch.Additive;
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _debug.SelectEffect(batch.Additive ? _additivePipeline : _alphaPipeline, _layout, _options));
                var constants = _constants;
                constants.Params.X = batch.Additive ? 1 : 0;
                _vk.CmdPushConstants(cmd, _layout, AllStages, 0, (uint)sizeof(Constants), &constants);
            }
            if (!ReferenceEquals(material, bound))
            {
                bound = material;
                var set = material.DescriptorSet;
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 1, 1, in set, 0, null);
            }
            _vk.CmdDraw(cmd, 6, (uint)batch.Count, 0, (uint)batch.First);
        }
    }

    private Material MaterialFor(Texture texture)
    {
        if (!_materials.TryGetValue(texture, out var material))
            _materials[texture] = material = _createMaterial(texture);
        return material;
    }

    private static Texture CreateSoftTexture(GraphicsDevice gd) =>
        new(gd, ParticleBatcher<Texture>.SoftSpriteSize, ParticleBatcher<Texture>.SoftSpriteSize, ParticleBatcher<Texture>.SoftSprite(), srgb: false);

    internal void ReleaseViewSlots()
    {
        while (_instances.Count > Renderer.FramesInFlight)
        {
            var slot = _instances[^1];
            _instances.RemoveAt(_instances.Count - 1);
            slot.Dispose();
        }
    }

    public void Dispose()
    {
        _vk.DestroyPipeline(_gd.Device, _alphaPipeline, null);
        _vk.DestroyPipeline(_gd.Device, _additivePipeline, null);
        foreach (var buffer in _instances) buffer.Dispose();
        _softTexture.Dispose();
    }
}
