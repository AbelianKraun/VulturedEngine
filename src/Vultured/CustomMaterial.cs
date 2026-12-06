using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

internal enum MeshPass { Forward, Transparent, Prepass, Shadow, ShadowMask, SkinnedPrepass }

/// <summary>A PBR material whose surface and optional vertex displacement are evaluated by a GLSL file.</summary>
public sealed class CustomMaterial : Material
{
    private readonly WatchedShader<Pipeline[]> _shader;
    private readonly ShaderParameterBindings _bindings;
    private readonly Action<CustomMaterial> _remove;
    private bool _disposed;

    public ShaderParameters Parameters => _bindings.Parameters;
    public string ShaderPath => _shader.Path;
    public int ShaderVersion => _shader.Version;
    public string? ShaderError => _shader.Error;

    /// <summary>Maximum extra radius in world metres for culling displaced geometry.</summary>
    public float VertexBoundsPadding { get; set; }

    internal CustomMaterial(Texture albedo, Texture? normalMap, Vector4 color, DescriptorSet set,
        Action<DescriptorSet> release, WatchedShader<Pipeline[]> shader, ShaderParameterBindings bindings,
        Action<CustomMaterial> remove) : base(albedo, normalMap, color, set, release)
    {
        _shader = shader;
        _bindings = bindings;
        _remove = remove;
    }

    internal Pipeline Pipeline(MeshPass pass) => _shader.Current[(int)pass];
    internal DescriptorSet ParameterSet(int frame) => _bindings.Set(frame);

    internal void Prepare(int frame)
    {
        _shader.Poll();
        _bindings.Prepare(frame);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _remove(this);
        _shader.Dispose();
        _bindings.Dispose();
        base.Dispose();
    }
}
