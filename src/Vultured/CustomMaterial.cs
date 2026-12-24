using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

internal enum MeshPass { Forward, Transparent, Prepass, Shadow, ShadowMask, SkinnedPrepass, Weighted }

/// <summary>The pipelines of one version of a custom shader, and the modules its debug views are built from.</summary>
internal sealed class CustomMeshPipelines
{
    internal readonly Pipeline[] Passes = new Pipeline[(int)MeshPass.Weighted + 1];
    internal readonly Dictionary<PipelineOptions, Pipeline> Debug = [];
    internal ShaderModule Vertex, Fragment;
    /// <summary>Compiles the fragment shader of <see cref="MeshPass.Weighted"/>, whose pipeline is built when first drawn.</summary>
    internal required Func<ShaderModule> CompileWeighted;
    /// <summary>What a shader asset declares; null for a shader whose creator declares the parameters.</summary>
    internal ShaderAsset? Asset;
    /// <summary>The shader has a <c>vertexOffset</c> function, which needs the vertices of the full mesh.</summary>
    internal bool MovesVertices;
}

/// <summary>A PBR material whose surface and optional vertex displacement are evaluated by a GLSL file.</summary>
public sealed class CustomMaterial : Material
{
    private readonly WatchedShader<CustomMeshPipelines> _shader;
    private readonly Action<CustomMaterial> _remove;
    private int _declared;
    private bool _disposed;

    public override ShaderParameters Parameters { get; }
    public string ShaderPath => _shader.Path;
    public int ShaderVersion => _shader.Version;
    /// <summary>What is wrong with the shader's file, with its line; null when it draws as written.</summary>
    public string? ShaderError => _shader.Error;

    /// <summary>
    /// Maximum extra radius in world metres for culling displaced geometry. A shader asset sets it with <c>#pragma bounds</c>.
    /// </summary>
    public float VertexBoundsPadding { get; set; }

    internal CustomMaterial(Texture albedo, Texture? normalMap, Vector4 color, DescriptorSet set,
        Action<DescriptorSet> release, WatchedShader<CustomMeshPipelines> shader, ShaderParameters parameters,
        Action<CustomMaterial> remove) : base(albedo, normalMap, color, set, release)
    {
        _shader = shader;
        Parameters = parameters;
        _remove = remove;
        TakeDeclarations();
    }

    internal Pipeline Pipeline(MeshPass pass) => _shader.Current.Passes[(int)pass];
    internal CustomMeshPipelines Pipelines => _shader.Current;
    internal bool MovesVertices => _shader.Current.MovesVertices;

    /// <summary>Takes a new version of the file.</summary>
    internal void Prepare()
    {
        _shader.Poll();
        if (_declared != _shader.Version) TakeDeclarations();
    }

    private void TakeDeclarations()
    {
        _declared = _shader.Version;
        if (_shader.Current.Asset is not { } asset) return;
        Parameters.Relayout(asset.Layout);
        VertexBoundsPadding = asset.BoundsPadding;
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _remove(this);
        _shader.Dispose();
        base.Dispose();
    }
}
