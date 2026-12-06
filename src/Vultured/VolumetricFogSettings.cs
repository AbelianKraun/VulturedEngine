using System.Numerics;

namespace Vultured;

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
    /// <summary>Amplitude of the density variation, from 0 (uniform) to 1.</summary>
    public float NoiseStrength { get; set; } = 0.35f;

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

    /// <summary>Discards temporal fog history on the next draw, for example after a camera cut.</summary>
    public void ResetHistory() => HistoryVersion++;
}

/// <summary>An axis-aligned box or sphere of additional extinction, with a soft boundary.</summary>
public readonly record struct FogVolume
{
    internal Vector4 CenterDensity { get; }
    internal Vector4 ExtentsShape { get; }

    private FogVolume(Vector3 center, Vector3 halfExtents, float density, bool sphere)
    {
        if (!IsFinite(center)) throw new ArgumentOutOfRangeException(nameof(center));
        if (!IsFinite(halfExtents) || halfExtents.X <= 0 || halfExtents.Y <= 0 || halfExtents.Z <= 0)
            throw new ArgumentOutOfRangeException(nameof(halfExtents));
        if (!float.IsFinite(density) || density < 0) throw new ArgumentOutOfRangeException(nameof(density));
        CenterDensity = new Vector4(center, density);
        ExtentsShape = new Vector4(halfExtents, sphere ? 1f : 0f);
    }

    public static FogVolume Box(Vector3 center, Vector3 halfExtents, float density) =>
        new(center, halfExtents, density, sphere: false);

    public static FogVolume Sphere(Vector3 center, float radius, float density) =>
        new(center, new Vector3(radius), density, sphere: true);

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
