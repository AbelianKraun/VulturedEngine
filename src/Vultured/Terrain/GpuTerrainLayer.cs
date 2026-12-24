using System.Numerics;

namespace Vultured;

/// <summary>What terrain_surface.glsl reads of one layer.</summary>
/// <param name="Surface">Tiling, roughness, normal strength, slice of the detail array or -1.</param>
/// <param name="Tint">Linear RGB, then the flags as a number.</param>
internal readonly record struct GpuTerrainLayer(Vector4 Surface, Vector4 Tint)
{
    public const uint HasNormal = 1, HasOcclusion = 2, IsTriplanar = 4, IsAlpineRock = 8;

    /// <summary>The settings vector, then <see cref="SplatMap.MaxLayers"/> layers, laid out for the shader's buffer.</summary>
    public static Vector4[] Pack(IReadOnlyList<TerrainLayer> layers, TerrainOptions options)
    {
        var data = new Vector4[1 + 2 * SplatMap.MaxLayers];
        // A layer whose claim is this share of the strongest or less disappears where the two mix.
        data[0] = new(options.AlpineMaterials ? 0.32f : 0.6f, layers.Count, 0, 0);
        var details = 0;
        for (var i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            var cliff = LandscapeLayer.RoleAt(layer.Role, i) == TerrainLayerRole.Cliff;
            var flags = (layer.NormalMap is not null ? HasNormal : 0) | (layer.OcclusionMap is not null ? HasOcclusion : 0)
                | (layer.Triplanar ?? cliff ? IsTriplanar : 0) | (cliff && options.AlpineMaterials ? IsAlpineRock : 0);
            data[1 + 2 * i] = new(layer.Tiling, layer.Roughness, layer.NormalScale, TerrainLayerImages.HasDetail(layer) ? details++ : -1);
            data[2 + 2 * i] = new(layer.Tint, flags);
        }
        return data;
    }
}
