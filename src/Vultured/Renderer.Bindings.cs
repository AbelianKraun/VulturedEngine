using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>What the shaders of a scene pass bind. <see cref="DeviceRequirements"/> counts it before anything is created.</summary>
public sealed unsafe partial class Renderer
{
    /// <summary>Set 0 of every scene pass.</summary>
    /// <param name="tessellationStages">The tessellation stages, or none on a GPU without them.</param>
    internal static (DescriptorType Type, ShaderStageFlags Stages)[] FrameBindings(ShaderStageFlags tessellationStages) =>
    [
        (DescriptorType.UniformBuffer, AllStages | ShaderStageFlags.ComputeBit | tessellationStages),
        (DescriptorType.CombinedImageSampler, FogLightStages),
        (DescriptorType.StorageBuffer, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit | tessellationStages), // 2: per-object data (instancing).
        (DescriptorType.StorageBuffer, FogLightStages), // 3: lights.
        (DescriptorType.StorageBuffer, FogLightStages), // 4: cluster ranges.
        (DescriptorType.StorageBuffer, FogLightStages), // 5: cluster light indices.
        // Image-based lighting.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 6: opaque refraction snapshot.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 7: prefiltered specular cube.
        (DescriptorType.CombinedImageSampler, FogLightStages),                 // 8: irradiance cube.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 9: BRDF table.
        // Light cookies, area-light images and the LTC tables (see LightImages).
        (DescriptorType.CombinedImageSampler, FogLightStages),                 // 10: cookie and image array.
        (DescriptorType.CombinedImageSampler, FogLightStages),                 // 11: point cookie cube array.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 12: LTC matrix and magnitude tables.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 13: opaque scene depth.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 14: cloud shape noise volume.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 15: cloud detail noise volume.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 16: atmosphere sky view.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 17: aerial radiance.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 18: aerial transmittance.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 19: integrated fog volume.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 20: GTAO.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 21: SSR.
        (DescriptorType.CombinedImageSampler, AllStages),                      // 22: precipitation depth.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 23: RT shadow visibility.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 24: prepass depth for ray effects.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 25: probe irradiance.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 26: probe distance moments.
        (DescriptorType.CombinedImageSampler, AllStages),                     // 27: probe relocation and classification.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 28: RT reflections.
        (DescriptorType.CombinedImageSampler, FogLightStages),                 // 29: point, spot and area shadow atlas.
        (DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),         // 30: visible decals.
        (DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),         // 31: decal tile lists.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 32: decal albedo layers.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 33: decal normal layers.
        (DescriptorType.CombinedImageSampler, FogLightStages),                 // 34: projector shadow atlas.
        (DescriptorType.CombinedImageSampler, FogLightStages),                 // 35–38: projector sources.
        (DescriptorType.CombinedImageSampler, FogLightStages),
        (DescriptorType.CombinedImageSampler, FogLightStages),
        (DescriptorType.CombinedImageSampler, FogLightStages),
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 39: the shadow atlas as plain depth.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit), // 40: reflection probe pictures.
        (DescriptorType.StorageBuffer, FogLightStages), // 41: light profile tables.
        (DescriptorType.CombinedImageSampler, FogLightStages), // 42: cloud shadows.
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit | tessellationStages), // 43: ground marks.
    ];

    /// <summary>How many descriptors of a type one set 0 takes from its pool.</summary>
    internal static uint PerFrame(DescriptorType type) => (uint)FrameBindings(0).Count(binding => binding.Type == type);

    /// <summary>Set 1, one per material.</summary>
    internal static (DescriptorType Type, ShaderStageFlags Stages)[] MaterialBindings(ShaderStageFlags tessellationStages)
    {
        var bindings = new (DescriptorType, ShaderStageFlags)[LayerDataBinding + 1];
        Array.Fill(bindings, (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit));
        for (var binding = 0; binding < 5; binding++)
            bindings[binding].Item2 = AllStages;
        bindings[HeightMapBinding].Item2 |= tessellationStages & ShaderStageFlags.TessellationEvaluationBit;
        bindings[LightmapUvsBindingSlot] = (DescriptorType.StorageBuffer, ShaderStageFlags.VertexBit);
        bindings[LayerDataBinding] = (DescriptorType.StorageBuffer, AllStages);
        return bindings;
    }

    /// <summary>Set 2, the parameters and textures of a custom shader.</summary>
    internal static (DescriptorType Type, ShaderStageFlags Stages)[] CustomParameterBindings()
    {
        var bindings = new (DescriptorType, ShaderStageFlags)[1 + ShaderParameters.MaxTextures];
        Array.Fill(bindings, (DescriptorType.CombinedImageSampler, AllStages));
        bindings[0] = (DescriptorType.UniformBuffer, AllStages);
        return bindings;
    }

    /// <summary>Set 3, a planar reflection.</summary>
    internal static readonly (DescriptorType Type, ShaderStageFlags Stages)[] MirrorBindings =
    [
        (DescriptorType.UniformBuffer, ShaderStageFlags.FragmentBit),
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
    ];
}
