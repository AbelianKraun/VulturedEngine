using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private readonly Dictionary<PipelineOptions, Pipeline> _displacementPipelines = [];
    internal bool TessellationAvailable => _gd.SupportsTessellation;
    internal int ParallaxObjects { get; private set; }
    internal int TessellatedObjects { get; private set; }
    private bool HasDisplacedObjects => ParallaxObjects + TessellatedObjects > 0;

    private readonly PipelineOptions _shadowOptions, _shadowMaskOptions;
    private Dictionary<object, (Texture Map, Vector4 Parameters)> _currentDisplacement = new(ReferenceEqualityComparer.Instance);
    private Dictionary<object, (Texture Map, Vector4 Parameters)> _previousDisplacement = new(ReferenceEqualityComparer.Instance);

    private Vector4 EffectiveDisplacement(Material material) => material.Displacement.Pack(
        material.HeightMap is not null && material is not CustomMaterial && material.Projection == TextureProjection.Uv,
        _gd.SupportsTessellation);

    internal static TextureMapping Mapping(Material material, double seconds, MaterialOverrides? overrides = null) =>
        TextureMapping.Pack(overrides?.Over(material.Uv) ?? material.Uv, material.NormalUv, material.Projection,
         material.TriplanarScale, material.TriplanarSharpness, seconds, material.VertexColors);

    private void WriteHeightMap(DescriptorSet set, Texture? map)
    {
        var texture = map ?? _whiteTexture;
        WriteImage(set, HeightMapBinding, texture.Sampler, texture.View);
    }

    private Pipeline DisplacementPipeline(PipelineOptions options, Vector4 relief, MeshPass pass, bool doubleSided = false)
    {
        var tessellated = relief.W == 3;
        var shadow = pass is MeshPass.Shadow or MeshPass.ShadowMask;
        if (shadow && !tessellated) return pass == MeshPass.Shadow ? _shadowPipeline : _shadowMaskPipeline;
        options = DisplacementOptions(options, relief, shadow, doubleSided);
        if (!_displacementPipelines.TryGetValue(options, out var pipeline))
        {
            pipeline = PipelineFactory.Create(_gd, _pipelineLayout, options);
            _displacementPipelines.Add(options, pipeline);
        }
        return pipeline;
    }

    private static PipelineOptions DisplacementOptions(PipelineOptions options, Vector4 relief, bool shadow, bool doubleSided)
    {
        var tessellated = relief.W == 3;
        if (!shadow)
        {
            var fragment = options.FragmentShader!;
            options = options with { FragmentShader = (relief.W == 2 ? "displaced_depth_" : "displaced_") + fragment };
        }
        var previousSkin = options.VertexInput == VertexInput.FullWithPreviousPosition;
        return options with
        {
            VertexShader = tessellated
                ? shadow ? "displacement_shadow.vert" : previousSkin
                    ? "displacement_skin.vert" : "displacement.vert"
                : previousSkin ? "displaced_mesh_skin_motion.vert" : "displaced_mesh.vert",
            VertexInput = previousSkin
                ? tessellated ? VertexInput.FullWithPreviousSurface : VertexInput.FullWithPreviousPosition
                : VertexInput.Full,
            TessellationEvaluation = tessellated ? shadow ? "displacement_shadow.tese" : "displacement.tese" : null,
            CullMode = doubleSided && !shadow ? CullModeFlags.None : options.CullMode,
        };
    }
}
