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
    public Vector4 Drift;        // how far the wind carried the noise in xyz
    public Vector4 Jitter;       // offset inside a cell in xyz, shadow samples per light and cell in W (0 without shadows)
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
    // The noise drifted this far before the wind became what it is now, at that time.
    private Vector3 _drifted;
    private Vector3? _wind;
    private float _windSince;
    private uint _previousVersion;
    private uint _frameNumber;
    private bool _historyValid;

    /// <summary>Starts over for another scene: its own wind has moved the noise since the start, and the jitter begins anew.</summary>
    public void Restart() => (_historyValid, _wind, _drifted, _windSince, _frameNumber) = (false, null, default, 0, 0);

    /// <summary>
    /// Fills <paramref name="uniforms"/> for this frame. Returns the frame's fog grid (slices, log depth range), or zero
    /// when neither the scene nor the weather has fog.
    /// </summary>
    /// <param name="sceneWind">The global wind, for fog that follows it.</param>
    /// <param name="detail">The size of the fog's grid.</param>
    public Vector4 Prepare(VolumetricFogSettings settings, in Matrix4x4 viewProjection, float near, float far, float time,
        WeatherState? weather, out FogUniforms uniforms, Vector2 sceneWind = default, FogDetail detail = FogDetail.Full)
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
        // The first wind counts from the start of the clock.
        _wind ??= wind;
        if (wind != _wind)
        {
            // Drifting on from where the old wind left the noise. An older time is that of a clock that started over.
            _drifted = time < _windSince ? Vector3.Zero : _drifted + _wind.Value * (time - _windSince);
            (_wind, _windSince) = (wind, time);
        }
        var volumes = settings.Volumes;
        var reuse = _historyValid && settings.HistoryVersion == _previousVersion
            && (settings.IsBlended || height == _previousHeight && albedoPhase == _previousAlbedoPhase);
        uniforms = new FogUniforms
        {
            PreviousViewProjection = _previousViewProjection,
            PreviousGrid = new Vector4(_previousGrid, reuse ? 1 : 0, volumes.Length),
            Height = height,
            AlbedoPhase = albedoPhase,
            Drift = new Vector4(_drifted + wind * (time - _windSince), 0),
            Jitter = new Vector4(FogMath.Jitter(number), FogMath.BeamSamples(settings.BeamQuality, detail)),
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
        _previousVersion = settings.HistoryVersion;
        _historyValid = true;
        return new Vector4(FogMath.Slices, grid.Y, 0, 0);
    }

    /// <summary>Drops the history, for example when the volumes that held it were recreated.</summary>
    public void Invalidate() => _historyValid = false;

    private static float FiniteClamp(float value, float min, float max) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : 0;
}
