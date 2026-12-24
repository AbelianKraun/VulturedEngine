using System.Numerics;

namespace Vultured;

/// <summary>
/// How finely the fog follows the shadows of point and spot lights: the most samples of a light's shadow map in one cell
/// of the fog's grid. Cells near the camera are thinner and take fewer.
/// </summary>
public enum FogBeamQuality
{
    /// <summary>Lights shine through walls in the fog, as those without shadows always do.</summary>
    Off,
    /// <summary>Two samples.</summary>
    Low,
    /// <summary>Four samples.</summary>
    Medium,
    /// <summary>Eight samples, for thin bars and leaves.</summary>
    High,
}

/// <summary>Height fog and local volumes rendered between the camera's near and far planes.</summary>
public sealed class VolumetricFogSettings
{
    public const int MaxVolumes = 32;

    private FogVolume[] _volumes = [];
    internal uint HistoryVersion { get; private set; }

    public bool Enabled { get; set; }
    /// <summary>Global extinction at and below <see cref="BaseHeight"/>, in inverse world units.</summary>
    public float Density { get; set; } = 0.035f;
    /// <summary>Exponential decrease in density above <see cref="BaseHeight"/>, in inverse world units.</summary>
    public float HeightFalloff { get; set; } = 0.18f;
    public float BaseHeight { get; set; }
    /// <summary>Fraction of extinction due to scattering, in linear RGB, from 0 to 1.</summary>
    public Vector3 Albedo { get; set; } = new(0.9f);
    /// <summary>Henyey-Greenstein asymmetry, clamped to [-0.95, 0.95]. Positive values scatter forward.</summary>
    public float Anisotropy { get; set; } = 0.4f;
    /// <summary>World-space velocity of the density noise, in world units per second.</summary>
    public Vector3 Wind { get; set; } = new(0.35f, 0, 0.15f);
    /// <summary>Drifts with the scene's global wind instead of <see cref="Wind"/>. Under weather the fog always does.</summary>
    public bool FollowWind { get; set; }
    /// <summary>Amplitude of the density variation, from 0 (uniform) to 1.</summary>
    public float NoiseStrength { get; set; } = 0.35f;

    /// <summary>Light channels the fog is on: only lights that share one light it. Channel 0 by default, like a new node.</summary>
    public uint LightChannels { get; set; } = Vultured.LightChannels.Default;

    /// <summary>
    /// Stops the beams of point and spot lights at walls and objects, for the lights that have a shadow map. The browser
    /// draws no such maps and ignores it.
    /// </summary>
    public FogBeamQuality BeamQuality { get; set; } = FogBeamQuality.Medium;

    public ReadOnlySpan<FogVolume> Volumes => _volumes;

    /// <summary>Replaces all local fog volumes. The renderer copies the supplied span.</summary>
    public void SetVolumes(ReadOnlySpan<FogVolume> volumes)
    {
        if (volumes.Length > MaxVolumes)
            throw new ArgumentOutOfRangeException(nameof(volumes), $"At most {MaxVolumes} fog volumes are supported.");
        if (volumes.SequenceEqual(_volumes)) return;
        _volumes = volumes.ToArray();
        ResetHistory();
    }

    /// <summary>Whether Post volumes made these settings, which then change a little every frame while a camera moves.</summary>
    internal bool IsBlended { get; private init; }

    /// <summary>These settings with the density and albedo a camera gets from Post volumes; no density is no fog.</summary>
    internal VolumetricFogSettings Blended(float density, Vector3 albedo) => new()
    {
        Enabled = density > 0, Density = density, HeightFalloff = HeightFalloff, BaseHeight = BaseHeight, Albedo = albedo,
        Anisotropy = Anisotropy, Wind = Wind, FollowWind = FollowWind, NoiseStrength = NoiseStrength, LightChannels = LightChannels, BeamQuality = BeamQuality, _volumes = _volumes, HistoryVersion = HistoryVersion,
        IsBlended = true,
    };

    /// <summary>Discards temporal fog history on the next draw, for example after a camera cut.</summary>
    public void ResetHistory() => HistoryVersion++;
}

/// <summary>How a local fog volume combines with the fog around it.</summary>
public enum FogVolumeBlend
{
    /// <summary>Adds its density to the height fog and the other volumes.</summary>
    Add,
    /// <summary>
    /// Removes a fraction of all fog inside it, height fog and added volumes alike, for interiors and sheltered spots.
    /// Overlapping clear volumes multiply, and the order of the volumes does not matter.
    /// </summary>
    Clear,
}

/// <summary>An axis-aligned box or sphere that adds or clears fog, with a soft boundary over its outer quarter.</summary>
public readonly record struct FogVolume
{
    // Shape flags in ExtentsShape.W, read by fog_inject.comp.
    private const float SphereFlag = 1;
    private const float ClearFlag = 2;

    internal Vector4 CenterDensity { get; }
    internal Vector4 ExtentsShape { get; }

    private FogVolume(Vector3 center, Vector3 halfExtents, float amount, bool sphere, FogVolumeBlend blend)
    {
        if (!IsFinite(center)) throw new ArgumentOutOfRangeException(nameof(center));
        if (!IsFinite(halfExtents) || halfExtents.X <= 0 || halfExtents.Y <= 0 || halfExtents.Z <= 0)
            throw new ArgumentOutOfRangeException(nameof(halfExtents));
        if (!float.IsFinite(amount) || amount < 0 || (blend == FogVolumeBlend.Clear && amount > 1))
            throw new ArgumentOutOfRangeException(nameof(amount));
        if (!Enum.IsDefined(blend)) throw new ArgumentOutOfRangeException(nameof(blend));
        CenterDensity = new Vector4(center, amount);
        ExtentsShape = new Vector4(halfExtents, (sphere ? SphereFlag : 0) + (blend == FogVolumeBlend.Clear ? ClearFlag : 0));
    }

    public Vector3 Center => CenterDensity.AsVector3();
    /// <summary>Half the size along each axis; a sphere has its radius on all three.</summary>
    public Vector3 HalfExtents => ExtentsShape.AsVector3();
    public bool IsSphere => ((int)ExtentsShape.W & (int)SphereFlag) != 0;
    public FogVolumeBlend Blend => ((int)ExtentsShape.W & (int)ClearFlag) != 0 ? FogVolumeBlend.Clear : FogVolumeBlend.Add;
    /// <summary>Extinction added in inverse world units for <see cref="FogVolumeBlend.Add"/>, or the fraction of fog removed, from 0 to 1, for <see cref="FogVolumeBlend.Clear"/>.</summary>
    public float Amount => CenterDensity.W;

    /// <summary>A box that adds <paramref name="density"/> to the fog inside it.</summary>
    public static FogVolume Box(Vector3 center, Vector3 halfExtents, float density) =>
        new(center, halfExtents, density, sphere: false, FogVolumeBlend.Add);

    /// <summary>A sphere that adds <paramref name="density"/> to the fog inside it.</summary>
    public static FogVolume Sphere(Vector3 center, float radius, float density) =>
        new(center, new Vector3(radius), density, sphere: true, FogVolumeBlend.Add);

    /// <summary>A box that removes the fraction <paramref name="clearing"/> (0 to 1) of all fog inside it.</summary>
    public static FogVolume ClearBox(Vector3 center, Vector3 halfExtents, float clearing) =>
        new(center, halfExtents, clearing, sphere: false, FogVolumeBlend.Clear);

    /// <summary>A sphere that removes the fraction <paramref name="clearing"/> (0 to 1) of all fog inside it.</summary>
    public static FogVolume ClearSphere(Vector3 center, float radius, float clearing) =>
        new(center, new Vector3(radius), clearing, sphere: true, FogVolumeBlend.Clear);

    /// <summary>This volume with another position, size or amount, keeping its shape and blend.</summary>
    public FogVolume With(Vector3 center, Vector3 halfExtents, float amount) =>
        new(center, IsSphere ? new Vector3(halfExtents.X) : halfExtents, amount, IsSphere, Blend);

    /// <summary>This volume with the other blend. Switching to <see cref="FogVolumeBlend.Clear"/> limits the amount to 1.</summary>
    public FogVolume With(FogVolumeBlend blend) =>
        new(Center, HalfExtents, blend == FogVolumeBlend.Clear ? MathF.Min(Amount, 1) : Amount, IsSphere, blend);

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
