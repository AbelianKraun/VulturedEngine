using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>The fog block of fog_inject.comp and of the WebGPU fog pass (std140 and WGSL uniform layout alike).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct FogUniforms
{
    [InlineArray(2 * VolumetricFogSettings.MaxVolumes)]
    internal struct VolumeVectors { private Vector4 _first; }

    public Matrix4x4 PreviousViewProjection;
    public Vector4 PreviousGrid; // previous near, previous log(far / near), history valid, number of volumes
    public Vector4 Height;       // density, falloff, base height, noise strength
    public Vector4 AlbedoPhase;  // scattering albedo in RGB, anisotropy in A
    public Vector4 WindTime;     // noise velocity in xyz, simulation seconds in w
    public Vector4 Jitter;
    public VolumeVectors Volumes;
}

/// <summary>
/// The CPU half of one view's volumetric fog: clamps the settings into <see cref="FogUniforms"/> and remembers the
/// previous frame, whose froxels the inject pass reprojects while the settings and weather stay the same.
/// </summary>
internal sealed class FogHistory
{
    private Matrix4x4 _previousViewProjection;
    private Vector2 _previousGrid;
    private Vector4 _previousHeight;
    private Vector4 _previousAlbedoPhase;
    private Vector3 _previousWind;
    private uint _previousVersion;
    private uint _frameNumber;
    private bool _historyValid;

    /// <summary>
    /// Fills <paramref name="uniforms"/> for this frame. Returns the frame's fog grid (slices, log depth range), or zero
    /// when neither the scene nor the weather has fog.
    /// </summary>
    /// <param name="sceneWind">The global wind, for fog that follows it.</param>
    public Vector4 Prepare(VolumetricFogSettings settings, in Matrix4x4 viewProjection, float near, float far, float time,
        WeatherState? weather, out FogUniforms uniforms, Vector2 sceneWind = default)
    {
        var number = _frameNumber++;
        uniforms = default;
        if (!settings.Enabled && weather is not { FogDensity: > 0 })
        {
            _historyValid = false;
            return default;
        }

        var grid = new Vector2(near, FogMath.LogDepthRange(near, far));
        var height = new Vector4(FiniteClamp(FogMath.Density(settings, weather), 0, 10), FiniteClamp(settings.HeightFalloff, 0, 10),
            FiniteClamp(settings.BaseHeight, -float.MaxValue, float.MaxValue), FiniteClamp(settings.NoiseStrength, 0, 1));
        var albedoPhase = new Vector4(FiniteClamp(settings.Albedo.X, 0, 1), FiniteClamp(settings.Albedo.Y, 0, 1),
            FiniteClamp(settings.Albedo.Z, 0, 1), FiniteClamp(settings.Anisotropy, -0.95f, 0.95f));
        var wind = new Vector3(FiniteClamp(settings.Wind.X, -1000, 1000), FiniteClamp(settings.Wind.Y, -1000, 1000),
            FiniteClamp(settings.Wind.Z, -1000, 1000));
        if (weather is { } state) wind = new Vector3(state.Wind.X, 0, state.Wind.Y);
        else if (settings.FollowWind) wind = new Vector3(FiniteClamp(sceneWind.X, -1000, 1000), 0, FiniteClamp(sceneWind.Y, -1000, 1000));
        var volumes = settings.Volumes;
        var reuse = _historyValid && settings.HistoryVersion == _previousVersion
            && (settings.IsBlended || height == _previousHeight && albedoPhase == _previousAlbedoPhase) && wind == _previousWind;
        uniforms = new FogUniforms
        {
            PreviousViewProjection = _previousViewProjection,
            PreviousGrid = new Vector4(_previousGrid, reuse ? 1 : 0, volumes.Length),
            Height = height,
            AlbedoPhase = albedoPhase,
            WindTime = new Vector4(wind, time),
            Jitter = new Vector4(FogMath.Jitter(number), 0),
        };
        for (var i = 0; i < volumes.Length; i++)
        {
            uniforms.Volumes[2 * i] = volumes[i].CenterDensity;
            uniforms.Volumes[2 * i + 1] = volumes[i].ExtentsShape;
        }
        _previousViewProjection = viewProjection;
        _previousGrid = grid;
        _previousHeight = height;
        _previousAlbedoPhase = albedoPhase;
        _previousWind = wind;
        _previousVersion = settings.HistoryVersion;
        _historyValid = true;
        return new Vector4(FogMath.Slices, grid.Y, 0, 0);
    }

    /// <summary>Drops the history, for example when the volumes that held it were recreated.</summary>
    public void Invalidate() => _historyValid = false;

    private static float FiniteClamp(float value, float min, float max) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : 0;
}
