using System.Numerics;

namespace Vultured;

/// <summary>
/// How a scene's global wind varies, in <see cref="SceneWind.Settings"/>. Its velocity is <see cref="SceneWind.Velocity"/>.
/// The defaults blow evenly, as scenes from before wind zones do.
/// </summary>
public sealed record WindSettings
{
    /// <summary>How far gusts raise and lower the speed, as a share of it: 0 blows evenly, 1 swings between nothing and double.</summary>
    public float Gustiness { get; init; }

    /// <summary>Gusts per second that pass a point.</summary>
    public float GustFrequency { get; init; } = 0.25f;

    /// <summary>Speed of the eddies in every direction, as a share of the wind's speed.</summary>
    public float Turbulence { get; init; }

    public void Validate() => WindMath.CheckGusts("wind", Gustiness, GustFrequency, Turbulence);
}

/// <summary>How the air moves in a Wind zone.</summary>
public enum WindZoneMode
{
    /// <summary>Along <see cref="WindZoneSettings.Direction"/> in a box of <see cref="WindZoneSettings.Size"/>: a fan, a draught, a wind tunnel.</summary>
    Directional,
    /// <summary>Away from the centre in a sphere of <see cref="WindZoneSettings.Radius"/>: a blast or a rotor's downwash. A negative strength sucks in.</summary>
    Radial,
    /// <summary>Around the node's Y axis in a cylinder of <see cref="WindZoneSettings.Radius"/> and <see cref="WindZoneSettings.Height"/>.</summary>
    Vortex,
}

/// <summary>
/// The Wind zone component: air that moves inside a volume, on top of the scene's global wind. Zones add up. Grass, plants,
/// cloth, particles and force zones that follow the wind all feel it; <see cref="SceneWind.At"/> reads it. Hide the node to switch it off.
/// </summary>
public sealed record WindZoneSettings
{
    public WindZoneMode Mode { get; init; }

    /// <summary>Edge lengths of a directional zone's box, in node units.</summary>
    public Vector3 Size { get; init; } = new(4, 4, 8);

    /// <summary>Radius of a radial zone's sphere and a vortex's cylinder, in node units.</summary>
    public float Radius { get; init; } = 4;

    /// <summary>Height of a vortex's cylinder, in node units.</summary>
    public float Height { get; init; } = 8;

    /// <summary>Where a directional zone blows, in the node's axes. The length does not matter.</summary>
    public Vector3 Direction { get; init; } = -Vector3.UnitZ;

    /// <summary>Speed of the air in m/s at full weight. A negative one blows the other way.</summary>
    public float Strength { get; init; } = 8;

    /// <summary>Share of the way from the edge to the centre over which the wind rises to full strength. 0 starts at once.</summary>
    public float Falloff { get; init; } = 0.5f;

    /// <summary>Upward speed in m/s along a vortex's axis.</summary>
    public float Lift { get; init; }

    /// <summary>Speed in m/s towards a vortex's axis.</summary>
    public float Pull { get; init; }

    /// <inheritdoc cref="WindSettings.Gustiness"/>
    public float Gustiness { get; init; } = 0.2f;

    /// <inheritdoc cref="WindSettings.GustFrequency"/>
    public float GustFrequency { get; init; } = 0.5f;

    /// <inheritdoc cref="WindSettings.Turbulence"/>
    public float Turbulence { get; init; } = 0.1f;

    /// <summary>Layers of the nodes that feel the zone. Grass and plants are on the terrain's layer.</summary>
    public uint LayerMask { get; init; } = uint.MaxValue;

    public void Validate()
    {
        if (!Enum.IsDefined(Mode)) throw new ArgumentException("Choose a valid wind zone mode.");
        if (!float.IsFinite(Size.LengthSquared()) || Size.X <= 0 || Size.Y <= 0 || Size.Z <= 0)
            throw new ArgumentException("The wind zone box needs a positive size on every axis.");
        if (!float.IsFinite(Radius) || Radius <= 0 || !float.IsFinite(Height) || Height <= 0)
            throw new ArgumentException("The wind zone radius and height must be positive.");
        if (!float.IsFinite(Direction.LengthSquared()) || Direction.LengthSquared() < 1e-12f)
            throw new ArgumentException("The wind zone direction must not be zero.");
        if (!float.IsFinite(Strength) || !float.IsFinite(Lift) || !float.IsFinite(Pull))
            throw new ArgumentException("The wind zone strength, lift and pull must be finite.");
        if (!(Falloff is >= 0 and <= 1)) throw new ArgumentException("The wind zone falloff must be from 0 to 1.");
        WindMath.CheckGusts("wind zone", Gustiness, GustFrequency, Turbulence);
    }
}
