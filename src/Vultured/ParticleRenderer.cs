using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Draws <see cref="ParticleEmitter"/>s as instanced camera-facing quads inside the scene pass.
/// Each frame in flight owns an instance buffer, rewritten while the other frame is still on the GPU.
/// </summary>
internal sealed unsafe class ParticleRenderer : IDisposable
{
    /// <summary>Instances one frame can hold; the rest are dropped rather than overrunning the buffer.</summary>
    public const int MaxInstances = 32768;

    private const ShaderStageFlags AllStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    [StructLayout(LayoutKind.Sequential)]
    private struct Instance
    {
        public Vector4 PositionSize;
        public Vector4 Color;
        public float Rotation;
        public float SoftnessDistance;
    }

    /// <summary>Layout of the push constant block in particle.vert and particle.frag.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Matrix4x4 ViewProjection;
        public Vector4 Right;
        public Vector4 Up;
        public Vector4 Params; // x = additive, y/z = camera near/far
    }

    private readonly record struct Batch(Material Material, bool Additive, uint First, uint Count);

    private readonly record struct AlphaParticle(float DistanceSquared, int Emitter, int Index);

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _alphaPipeline;
    private readonly Pipeline _additivePipeline;
    private readonly Texture _softTexture;
    private readonly Func<Texture, Material> _createMaterial;
    private readonly Dictionary<Texture, Material> _materials = [];
    private readonly List<GpuBuffer> _instances = [];
    private readonly List<Batch> _batches = [];
    private readonly List<AlphaParticle> _alpha = [];
    private Constants _constants;
    private int _frame;

    public ParticleRenderer(GraphicsDevice gd, PipelineLayout layout, SampleCountFlags samples,
        Func<Texture, Material> createMaterial)
    {
        _gd = gd;
        _vk = gd.Vk;
        _layout = layout;
        _createMaterial = createMaterial;

        // Tested against depth so geometry hides them, but never written so particles don't cut each other out.
        var options = new PipelineOptions(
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
            _instances.Add(new GpuBuffer(_gd, (ulong)(MaxInstances * sizeof(Instance)), BufferUsageFlags.VertexBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"View particle slot {_instances.Count}"));
    }

    /// <summary>
    /// Writes this frame's instances. Alpha particles from all emitters are merged and sorted back to
    /// front; additive ones add up in any order, so they keep emitter order. Returns how many are drawn.
    /// </summary>
    public int Prepare(int frameIndex, Camera camera, in Matrix4x4 viewProjection, ReadOnlySpan<ParticleEmitter> emitters)
    {
        _frame = frameIndex;
        _batches.Clear();
        _alpha.Clear();
        if (emitters.IsEmpty && frameIndex >= _instances.Count) return 0;
        EnsureSlot(frameIndex);
        var right = camera.Right;
        _constants = new Constants
        {
            ViewProjection = viewProjection,
            Right = new Vector4(right, 0),
            Up = new Vector4(Vector3.Cross(right, camera.Forward), 0),
            Params = new Vector4(0, camera.Near, camera.Far, 0),
        };

        for (var e = 0; e < emitters.Length; e++)
        {
            if (emitters[e].Blend != ParticleBlend.Alpha) continue;
            var particles = emitters[e].Particles;
            for (var i = 0; i < particles.Length; i++)
                _alpha.Add(new AlphaParticle(Vector3.DistanceSquared(camera.Position, particles[i].Position), e, i));
        }
        _alpha.Sort(static (a, b) => b.DistanceSquared.CompareTo(a.DistanceSquared));

        var mapped = (Instance*)_instances[frameIndex].Map();
        var written = 0;
        foreach (var (_, e, i) in _alpha)
        {
            if (written == MaxInstances) break;
            var emitter = emitters[e];
            mapped[written] = ToInstance(in emitter.Particles[i], emitter.SoftnessDistance);
            AddToBatch(MaterialFor(emitter), additive: false, (uint)written);
            written++;
        }
        for (var e = 0; e < emitters.Length && written < MaxInstances; e++)
        {
            var emitter = emitters[e];
            if (emitter.Blend != ParticleBlend.Additive) continue;
            var particles = emitter.Particles;
            for (var i = 0; i < particles.Length && written < MaxInstances; i++, written++)
            {
                mapped[written] = ToInstance(in particles[i], emitter.SoftnessDistance);
                AddToBatch(MaterialFor(emitter), additive: true, (uint)written);
            }
        }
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
        foreach (var batch in _batches)
        {
            if (additive != batch.Additive)
            {
                additive = batch.Additive;
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, batch.Additive ? _additivePipeline : _alphaPipeline);
                var constants = _constants;
                constants.Params.X = batch.Additive ? 1 : 0;
                _vk.CmdPushConstants(cmd, _layout, AllStages, 0, (uint)sizeof(Constants), &constants);
            }
            if (!ReferenceEquals(batch.Material, bound))
            {
                bound = batch.Material;
                var set = batch.Material.DescriptorSet;
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 1, 1, in set, 0, null);
            }
            _vk.CmdDraw(cmd, 6, batch.Count, 0, batch.First);
        }
    }

    /// <summary>Extends the previous draw when the next instance shares its blend and texture.</summary>
    private void AddToBatch(Material material, bool additive, uint index)
    {
        if (_batches.Count > 0)
        {
            var last = _batches[^1];
            if (last.Additive == additive && ReferenceEquals(last.Material, material))
            {
                _batches[^1] = last with { Count = last.Count + 1 };
                return;
            }
        }
        _batches.Add(new Batch(material, additive, index, 1));
    }

    private Material MaterialFor(ParticleEmitter emitter)
    {
        var texture = emitter.Texture ?? _softTexture;
        if (!_materials.TryGetValue(texture, out var material))
            _materials[texture] = material = _createMaterial(texture);
        return material;
    }

    private static Instance ToInstance(in Particle particle, float softnessDistance) => new()
    {
        PositionSize = new Vector4(particle.Position, particle.Size),
        Color = particle.Color,
        Rotation = particle.Rotation,
        SoftnessDistance = softnessDistance,
    };

    /// <summary>White disc whose alpha fades smoothly to zero at the edge, so overlapping quads show no seams.</summary>
    private static Texture CreateSoftTexture(GraphicsDevice gd)
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var dx = (x + 0.5f) / size * 2 - 1;
            var dy = (y + 0.5f) / size * 2 - 1;
            var fall = Math.Clamp(1 - MathF.Sqrt(dx * dx + dy * dy), 0f, 1f);
            var alpha = fall * fall * (3 - 2 * fall); // smoothstep
            var i = (y * size + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = 255;
            pixels[i + 3] = (byte)(alpha * 255 + 0.5f);
        }
        return new Texture(gd, size, size, pixels, srgb: false);
    }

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
