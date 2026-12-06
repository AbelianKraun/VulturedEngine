using System.Numerics;

namespace Vultured.Tests;

public class MaterialLayerTests
{
    [Fact]
    public void Default_layers_need_neither_lighting_variant_nor_snapshot()
    {
        Assert.False(new MaterialLayers().HasLightingLayers);
        Assert.False(new MaterialLayers().Refracts);
        Assert.False((new MaterialLayers { Transmission = 1, ThinTransmission = true }).Refracts);
        Assert.True((new MaterialLayers { Transmission = 1 }).Refracts);
        Assert.False((new MaterialLayers { Subsurface = true }).HasLightingLayers);
    }

    [Fact]
    public void Packed_volume_parameters_preserve_channel_order_and_default_infinite_distance()
    {
        var packed = MaterialLayers.PackAttenuation(new Vector3(1, 0.5f, 0));
        Assert.Equal(1023u, packed & 1023);
        Assert.Equal(512u, (packed >> 10) & 1023);
        Assert.Equal(0u, (packed >> 20) & 1023);

        var defaults = MaterialLayers.PackRefraction(1.5f, float.MaxValue);
        Assert.Equal(1.5f, (float)BitConverter.UInt16BitsToHalf((ushort)defaults));
        Assert.True(float.IsPositiveInfinity(DecodeDistance(defaults)));
        var volume = MaterialLayers.PackRefraction(1.625f, 2.25f);
        Assert.Equal(1.625f, (float)BitConverter.UInt16BitsToHalf((ushort)volume));
        Assert.InRange(DecodeDistance(volume), 2.247f, 2.253f);
        Assert.InRange(DecodeDistance(MaterialLayers.PackRefraction(1.5f, 1e8f)), 0.99e8f, 1.01e8f);

        static float DecodeDistance(uint value) => MathF.Pow(2, (float)BitConverter.UInt16BitsToHalf((ushort)(value >> 16)));
    }
}
