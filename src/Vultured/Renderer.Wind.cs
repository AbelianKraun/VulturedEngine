using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>The wind as the shaders read it. Layout of WindField in wind_source.glsl (std140).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WindField
{
    [InlineArray(WindMath.MaxSources)]
    internal struct SourceArray { private WindSource _first; }

    /// <summary>Global velocity without gusts, and the number of zones.</summary>
    public Vector4 Mean;
    /// <inheritdoc cref="SceneWind.Gusts"/>
    public Vector4 Gusts;
    public SourceArray Sources;
}

public sealed unsafe partial class Renderer
{
    /// <summary>The wind of the active scene; the host sets it each frame. Without it only the environment's global wind blows.</summary>
    internal SceneWind? Wind { get; set; }

    private WindField _wind;

    // One set of zones for the whole frame, so that the main view, mirrors, shadows and the GPU grass bend alike.
    private void PrepareWind(in Lighting environment, Vector3 eye)
    {
        var mean = _weather is null ? environment.WindVelocity : _weatherState.Wind;
        var count = Wind?.Fill(eye, TerrainLayerMask, _wind.Sources) ?? 0;
        _wind.Mean = new(mean.X, 0, mean.Y, count);
        _wind.Gusts = Wind?.Gusts ?? default;
    }
}
