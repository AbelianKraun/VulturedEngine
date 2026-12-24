using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private readonly PipelineOptions _meshPipelineOptions, _transparentOptions;
    private readonly Dictionary<(int Pass, bool DoubleSided), Pipeline> _layerPipelines = [];
    private RenderTarget? _refractionSnapshot;
    private bool _needsRefraction, _needsSubsurface, _needsSheen;

    private void WriteToonRamp(DescriptorSet set, Texture? ramp)
    {
        var texture = ramp ?? _whiteTexture;
        WriteImage(set, ToonRampBinding, texture.Sampler, texture.View);
    }

    private static bool UsesMaterialLayers(Material material) =>
        material is not CustomMaterial && material.ShadingModel == ShadingModel.Lit;

    private static bool UsesSubsurface(Material material) =>
        UsesMaterialLayers(material) && material.Layers.Subsurface;

    private void WriteLayerMaps(DescriptorSet set, MaterialLayerMaps? maps)
    {
        if (maps is null)
        {
            for (uint binding = 5; binding < 5 + MaterialLayerMaps.Count; binding++)
                WriteImage(set, binding, _whiteTexture.Sampler, _whiteTexture.View);
            return;
        }

        Texture?[] textures = [maps.ClearCoat, maps.ClearCoatRoughness, maps.ClearCoatNormal,
            maps.SheenColor, maps.SheenRoughness, maps.Anisotropy, maps.Transmission, maps.Thickness,
            maps.Iridescence, maps.IridescenceThickness];
        for (var i = 0; i < textures.Length; i++)
        {
            var texture = textures[i] ?? _whiteTexture;
            WriteImage(set, (uint)(5 + i), texture.Sampler, texture.View);
        }
    }

    private static void FillLayerConstants(Material material, ref ObjectConstants constants)
    {
        var layers = material.Layers;
        constants.Features |= (layers.ClearCoat > 0 ? 1u : 0u)
            | (layers.SheenColor != Vector3.Zero ? 2u : 0u)
            | (layers.Anisotropy != 0 ? 4u : 0u)
            | (layers.Transmission > 0 ? 8u : 0u)
            | (layers.Iridescence > 0 ? 16u : 0u)
            | (layers.ThinTransmission ? 32u : 0u)
            | (material.LayerMaps?.Anisotropy is not null ? 64u : 0u)
            | (layers.DoubleSided ? 128u : 0u)
            | (layers.ObjectSpaceThickness ? 256u : 0u)
            | (material.LayerMaps?.ClearCoatNormal?.IsBc5 == true ? 1024u : 0u);
        constants.Attenuation = MaterialLayers.PackAttenuation(layers.AttenuationColor);
        constants.Refraction = MaterialLayers.PackRefraction(layers.IndexOfRefraction, layers.AttenuationDistance);
        constants.Coat = new Vector4(layers.ClearCoat, layers.ClearCoatRoughness,
            material.LayerMaps?.ClearCoatNormal is null ? 0f : layers.ClearCoatNormalStrength, 0);
        constants.Sheen = new Vector4(layers.SheenColor, layers.SheenRoughness);
        constants.Transport = new Vector4(layers.Anisotropy, layers.AnisotropyRotation, layers.Transmission, layers.Thickness);
        constants.Film = new Vector4(layers.Iridescence, layers.IridescenceIndexOfRefraction,
            layers.IridescenceThicknessMinimum, layers.IridescenceThicknessMaximum);
    }

    /// <param name="pass">The specialization constant of the shaders: 0 opaque, 2 blended, 3 subsurface; 4 refracts and 5 is weighted transparency.</param>
    private PipelineOptions LayerOptions(int pass, bool doubleSided) => pass == 5 ? _weightedOptions with
    {
        FragmentShader = "mesh_layers_weighted.frag",
        CullMode = doubleSided ? CullModeFlags.None : CullModeFlags.BackBit,
    } : _meshPipelineOptions with
    {
        FragmentShader = pass == 4 ? "mesh_refraction.frag" : "mesh_layers.frag",
        FragmentVariant = pass == 4 ? 2 : pass,
        CullMode = doubleSided ? CullModeFlags.None : CullModeFlags.BackBit,
        DepthWrite = pass == 0,
        DepthCompare = pass == 3 ? CompareOp.Equal : CompareOp.Less,
        Blend = pass is 2 or 4 ? BlendMode.Alpha : BlendMode.Opaque,
    };

    private Pipeline LayerPipeline(int pass, bool doubleSided, Vector4 relief)
    {
        var options = LayerOptions(pass, doubleSided);
        if (relief.W != 0) return DisplacementPipeline(options, relief, MeshPass.Forward, doubleSided);
        if (_layerPipelines.TryGetValue((pass, doubleSided), out var pipeline)) return pipeline;
        pipeline = PipelineFactory.Create(_gd, _pipelineLayout, options, $"Material layers pass {pass}, two-sided={doubleSided}");
        _layerPipelines.Add((pass, doubleSided), pipeline);
        return pipeline;
    }

    private void DrawSurfaceBatches(CommandBuffer cmd, List<DrawBatch<RenderItem>> batches, MeshPass pass)
    {
        var transparent = pass != MeshPass.Forward;
        var options = pass switch { MeshPass.Weighted => _weightedOptions, MeshPass.Transparent => _transparentOptions, _ => _meshPipelineOptions };
        Material? material = null;
        Mesh? mesh = null;
        Pipeline bound = default;
        foreach (var batch in batches)
        {
            var surface = batch.Representative.Material;
            var mirrorNode = batch.Representative.MirrorNode;
            var mirror = mirrorNode?.Mirror;
            var layers = surface.Layers;
            var layered = mirror is null && UsesMaterialLayers(surface) && layers.HasLightingLayers;
            var relief = EffectiveDisplacement(surface);
            var layerPass = layers.Refracts ? 4 : pass switch { MeshPass.Weighted => 5, MeshPass.Transparent => 2, _ => 0 };
            var pipeline = _debug.View != DebugView.Lit ? DebugSurfacePipeline(surface, mirror is not null, layered ? layerPass : null, relief, transparent)
                : mirror is not null ? MirrorPipeline() : surface is CustomMaterial custom
                ? pass == MeshPass.Weighted ? WeightedPipeline(custom.Pipelines) : custom.Pipeline(pass)
                : layered ? LayerPipeline(layerPass, layers.DoubleSided, relief)
                : relief.W != 0 ? DisplacementPipeline(options, relief, pass)
                : pass switch { MeshPass.Weighted => WeightedPipeline(), MeshPass.Transparent => _transparentPipeline, _ => _opaquePipeline };
            if (pipeline.Handle != bound.Handle)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
                bound = pipeline;
            }
            if (mirrorNode is not null) BindMirror(cmd, mirrorNode);
            DrawBatch(cmd, batch, bindMaterial: true, ref material, ref mesh, layered: layered, mirror: mirror);
        }
    }

    // The descriptor is written before the view first binds the frame set.
    private RenderTarget? PrepareRefraction(DescriptorSet frameSet, Extent2D extent, ref RenderTarget? fallback, bool reflection = false)
    {
        RenderTarget? snapshot = null;
        if (_needsRefraction)
        {
            if (!reflection && UsesOpaqueInputs)
                snapshot = OpaqueInputs.Prepare(extent);
            else
            {
                if (fallback is null || !fallback.Extent.Equals(extent))
                {
                    fallback?.Dispose();
                    fallback = RenderTarget.OpaqueSnapshot(_gd, extent, RenderTarget.HdrFormat,
                        _samples != SampleCountFlags.Count1Bit, "Opaque refraction snapshot");
                }
                snapshot = fallback;
            }
        }
        WriteImage(frameSet, 6, _post.Sampler, snapshot?.View ?? _whiteTexture.View);
        return snapshot;
    }
}
