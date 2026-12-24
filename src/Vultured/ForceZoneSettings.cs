using System.Numerics;
using Vultured.Animation;

namespace Vultured;

/// <summary>The volume of a Force zone, centred on the node and placed by its transform.</summary>
public enum ForceZoneShape
{
    /// <summary>A box of <see cref="ForceZoneSettings.Size"/>.</summary>
    Box,
    /// <summary>A sphere of <see cref="ForceZoneSettings.Radius"/>.</summary>
    Sphere,
    /// <summary>A capsule along local Y of <see cref="ForceZoneSettings.Radius"/> and <see cref="ForceZoneSettings.Height"/>.</summary>
    Capsule,
}

/// <summary>What a Force zone does to what is inside it.</summary>
public enum ForceZoneMode
{
    /// <summary>Accelerates along <see cref="ForceZoneSettings.Direction"/> by <see cref="ForceZoneSettings.Strength"/> m/s².</summary>
    Wind,
    /// <summary>Accelerates away from the centre by <see cref="ForceZoneSettings.Strength"/> m/s²; a negative strength attracts.</summary>
    Radial,
    /// <summary>Replaces the world's gravity with <see cref="ForceZoneSettings.Strength"/> m/s² along <see cref="ForceZoneSettings.Direction"/>.</summary>
    Gravity,
    /// <summary>Replaces the world's gravity with <see cref="ForceZoneSettings.Strength"/> m/s² towards the centre, as on a small planet.</summary>
    GravityWell,
    /// <summary>
    /// Makes the static and kinematic surfaces inside the zone move what rests on them along
    /// <see cref="ForceZoneSettings.Direction"/> at <see cref="ForceZoneSettings.Strength"/> m/s, through friction.
    /// The zone has to enclose the surface, not only the space above it.
    /// </summary>
    Conveyor,
    /// <summary>Slows movement and spin as thick air or mud does: <see cref="ForceZoneSettings.Strength"/> is the share of speed lost per second.</summary>
    Drag,
}

/// <summary>
/// The Force zone component: a volume that pushes the dynamic bodies, characters and particles inside it. A body is
/// inside when its centre of mass is, a character when the middle of its capsule is. Zones add up; hide the node to
/// switch one off. Scripts read it back with <c>App.GetForceZone(node)</c>.
/// </summary>
public sealed record ForceZoneSettings
{
    public ForceZoneShape Shape { get; init; }

    /// <summary>Edge lengths of the box in node units.</summary>
    public Vector3 Size { get; init; } = new(4);

    /// <summary>Radius of the sphere and the capsule in node units.</summary>
    public float Radius { get; init; } = 2;

    /// <summary>Total height of the capsule in node units, both caps included.</summary>
    public float Height { get; init; } = 6;

    public ForceZoneMode Mode { get; init; }

    /// <summary>Where wind, gravity and conveyors point, in the node's axes. The length does not matter.</summary>
    public Vector3 Direction { get; init; } = -Vector3.UnitZ;

    /// <summary>
    /// How strong the zone is, in the unit of its <see cref="Mode"/>: m/s² for wind, radial and gravity, m/s for a
    /// conveyor and 1/s for drag.
    /// </summary>
    public float Strength { get; init; } = 10;

    /// <summary>
    /// Makes a wind zone push along the scene's wind (<see cref="Scene.Wind"/>) at each point instead of
    /// <see cref="Direction"/>, by <see cref="Strength"/> m/s² until what it pushes is as fast as the wind there.
    /// </summary>
    public bool FollowWind { get; init; }

    /// <summary>Speed in m/s, along the push, beyond which wind and radial zones stop accelerating. 0 has no limit.</summary>
    public float MaxSpeed { get; init; }

    /// <summary>
    /// Share of the strength over the distance from the centre (time 0) to the edge (time 1). No keys give the full
    /// strength everywhere.
    /// </summary>
    public Keyframe[] Falloff { get; init; } = [];

    /// <summary>Physics layers of the bodies the zone acts on.</summary>
    public uint LayerMask { get; init; } = uint.MaxValue;

    /// <summary>Acts on dynamic bodies. The browser simulates none.</summary>
    public bool AffectBodies { get; init; } = true;

    /// <summary>Acts on characters, which walk against a push and are carried by it when it is stronger than their legs.</summary>
    public bool AffectCharacters { get; init; } = true;

    /// <summary>Acts on the particles of every emitter in the scene. Gravity zones replace the emitter's own gravity.</summary>
    public bool AffectParticles { get; init; } = true;

    /// <summary>Whether <see cref="Direction"/> matters to the mode.</summary>
    internal bool HasDirection => Mode is ForceZoneMode.Wind && !FollowWind || Mode is ForceZoneMode.Gravity or ForceZoneMode.Conveyor;

    public void Validate()
    {
        if (!Enum.IsDefined(Shape) || !Enum.IsDefined(Mode))
            throw new ArgumentException("Choose a valid force zone shape and mode.");
        if (!float.IsFinite(Size.LengthSquared()) || Size.X <= 0 || Size.Y <= 0 || Size.Z <= 0)
            throw new ArgumentException("The force zone box needs a positive size on every axis.");
        if (!float.IsFinite(Radius) || Radius <= 0 || !float.IsFinite(Height) || Height <= 0)
            throw new ArgumentException("The force zone radius and height must be positive.");
        if (!float.IsFinite(Direction.LengthSquared()) || Direction.LengthSquared() < 1e-12f)
            throw new ArgumentException("The force zone direction must not be zero.");
        if (!float.IsFinite(Strength) || (Mode == ForceZoneMode.Drag && Strength < 0))
            throw new ArgumentException("The force zone strength must be finite, and not negative for drag.");
        if (!float.IsFinite(MaxSpeed) || MaxSpeed < 0)
            throw new ArgumentException("The force zone speed limit must be finite and not negative.");
        if (Falloff is null || Falloff.Any(key => !float.IsFinite(key.Time) || !float.IsFinite(key.Value) || key.Time is < 0 or > 1))
            throw new ArgumentException("Falloff keys need finite values at times from 0, the centre, to 1, the edge.");
    }
}
