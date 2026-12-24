using System.Numerics;
using System.Text.Json.Serialization;
using Vultured.Physics;
using Vultured.Physics2D;

namespace Vultured;

/// <summary>
/// A rigid body in the scene's XY plane. The position, the turn about Z and the scale of the node set the pose; its Z is kept
/// for drawing. Scripts reach the running body through <c>App.GetBody2D(node)</c>.
/// </summary>
public sealed record RigidBody2DSettings
{
    public BodyMotion Motion { get; init; } = BodyMotion.Dynamic;
    /// <summary>Kilograms, spread over the area of the colliders.</summary>
    public float Mass { get; init; } = 1;
    public float LinearDamping { get; init; }
    public float AngularDamping { get; init; } = 0.05f;
    /// <summary>Share of <see cref="Scene.Gravity2D"/> the body feels.</summary>
    public float GravityScale { get; init; } = 1;
    /// <summary>Keeps the body upright whatever hits it.</summary>
    public bool FixedRotation { get; init; }
    /// <summary>Stops the body at other moving bodies however fast it goes. Static and kinematic ones always stop it.</summary>
    public bool Continuous { get; init; }
    /// <summary>Lets the body rest without being simulated once it stands still.</summary>
    public bool CanSleep { get; init; } = true;
    /// <summary>Waits where it is until something touches it.</summary>
    public bool StartAsleep { get; init; }
    /// <summary>Collision layer, 0 to 31.</summary>
    public int Layer { get; init; }
    /// <summary>The layers this body meets, one bit each.</summary>
    public uint CollidesWith { get; init; } = PhysicsLayers.All;
    public Collider2DSettings[] Colliders { get; init; } = [new()];

    /// <summary>What is wrong with the settings, or null.</summary>
    internal string? Problem
    {
        get
        {
            if (!(Mass > 0) || !float.IsFinite(Mass)) return "The mass must be positive.";
            if (!(LinearDamping >= 0) || !(AngularDamping >= 0)) return "Damping cannot be negative.";
            if (!float.IsFinite(GravityScale)) return "The gravity scale must be finite.";
            if (Layer is < 0 or > 31) return "The layer goes from 0 to 31.";
            if (Colliders is not { Length: > 0 }) return "The body has no collider.";
            for (var index = 0; index < Colliders.Length; index++)
                if ((Colliders[index]?.Problem ?? (Colliders[index] is null ? "missing" : null)) is { } problem)
                    return Colliders.Length == 1 ? problem : $"Collider {index}: {problem}";
            return null;
        }
    }
}

public enum Collider2DShape { Box, Circle, Capsule, Polygon, Edge }

/// <summary>One shape of a <see cref="RigidBody2DSettings"/>, in the space of the node.</summary>
public sealed record Collider2DSettings
{
    public Collider2DShape Shape { get; init; }
    /// <summary>The size of a box.</summary>
    public Vector2 Size { get; init; } = Vector2.One;
    /// <summary>The radius of a circle or a capsule.</summary>
    public float Radius { get; init; } = 0.5f;
    /// <summary>The height of a capsule with its round ends.</summary>
    public float Height { get; init; } = 2;
    /// <summary>The corners of a polygon or the points of an edge.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Vector2[]? Points { get; init; }
    /// <summary>Joins the last point of an edge to the first.</summary>
    public bool Loop { get; init; }
    public Vector2 Offset { get; init; }
    /// <summary>Degrees the shape is turned by, counterclockwise.</summary>
    public float Angle { get; init; }
    public float Friction { get; init; } = 0.6f;
    /// <summary>Share of the speed given back, 0 to 1.</summary>
    public float Bounce { get; init; }
    /// <summary>What it is made of: the asset key of a <see cref="SurfaceType"/>, or a name a script registered.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Surface { get; init; }
    /// <summary>Stops nothing and calls the trigger callbacks.</summary>
    public bool IsTrigger { get; init; }
    /// <summary>Stops only what comes down on its upper side.</summary>
    public bool OneWay { get; init; }

    private static readonly Vector2[] DefaultPolygon = [new(-0.5f, -0.5f), new(0.5f, -0.5f), new(0, 0.5f)];
    private static readonly Vector2[] DefaultEdge = [new(-1, 0), new(1, 0)];

    /// <summary>The points in use: those authored, or a triangle or a line to start from.</summary>
    [JsonIgnore]
    public Vector2[] Outline => Points is { Length: > 0 } ? Points : Shape == Collider2DShape.Edge ? DefaultEdge : DefaultPolygon;

    /// <summary>The shape on a node scaled by <paramref name="scale"/>, which may mirror it.</summary>
    internal Shape2D ToShape(Vector2 scale)
    {
        var size = Vector2.Abs(scale);
        return Shape switch
        {
            Collider2DShape.Box => new Shape2D.Box(Size * size),
            Collider2DShape.Circle => new Shape2D.Circle(Radius * MathF.Max(size.X, size.Y)),
            Collider2DShape.Capsule => new Shape2D.Capsule(Radius * size.X, MathF.Max(Height * size.Y, 2 * Radius * size.X)),
            // The points carry the offset and the angle, so a scale that is not even skews nothing.
            Collider2DShape.Polygon => new Shape2D.Polygon(Placed(scale)),
            Collider2DShape.Edge => new Shape2D.Edge(Placed(scale), Loop),
            _ => throw new ArgumentOutOfRangeException(nameof(Shape)),
        };
    }

    private Vector2[] Placed(Vector2 scale)
    {
        var pose = new Pose2(Offset, Rot2.From(float.DegreesToRadians(Angle)));
        return [.. Outline.Select(point => pose.Apply(point) * scale)];
    }

    /// <summary>Where the shape sits on a body whose node is scaled by <paramref name="scale"/>.</summary>
    internal (Vector2 Offset, float Angle) Place(Vector2 scale)
    {
        if (Shape is Collider2DShape.Polygon or Collider2DShape.Edge) return default;
        var angle = float.DegreesToRadians(Angle);
        return (Offset * scale, scale.X * scale.Y < 0 ? -angle : angle);
    }

    internal string? Problem => !Math2D.IsFinite(Offset) || !float.IsFinite(Angle) ? "The offset and the angle must be finite."
        : !(Friction >= 0) ? "Friction cannot be negative."
        : Bounce is not (>= 0 and <= 1) ? "Bounce goes from 0 to 1."
        : ToShape(Vector2.One).Problem;
}

public enum Joint2DKind { Distance, Hinge, Slider, Spring, Wheel, Fixed }

/// <summary>
/// Holds two 2D bodies together. It works from the pose the bodies have when the scene starts. Scripts reach the running
/// joint through <c>App.GetJoint2D(node)</c>.
/// </summary>
public sealed record Joint2DSettings
{
    public Joint2DKind Kind { get; init; } = Joint2DKind.Hinge;
    /// <summary>The node of the first body. Without one, the node of the joint if it has a body, else the world.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BodyA { get; init; }
    /// <summary>The node of the second body. Without one, the world.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BodyB { get; init; }
    /// <summary>Where the joint holds, from the node of the joint.</summary>
    public Vector2 Anchor { get; init; }
    /// <summary>The other end of a distance or spring joint, from the node of the second body or in the world.</summary>
    public Vector2 ConnectedAnchor { get; init; }
    /// <summary>The way a slider or a wheel's suspension moves, in the space of the joint's node.</summary>
    public Vector2 Axis { get; init; } = Vector2.UnitY;
    public bool CollideConnected { get; init; }
    /// <summary>Metres of a rod or of a spring at rest. 0 takes the distance the anchors start at.</summary>
    public float Length { get; init; }
    /// <summary>Keeps the joint between <see cref="Lower"/> and <see cref="Upper"/>.</summary>
    public bool Limit { get; init; }
    /// <summary>Degrees for a hinge, metres for the others. A distance joint counts them as lengths, like a rope.</summary>
    public float Lower { get; init; }
    public float Upper { get; init; } = 1;
    public bool Motor { get; init; }
    /// <summary>Degrees per second for a hinge or a wheel, metres per second for a slider.</summary>
    public float MotorSpeed { get; init; } = 90;
    /// <summary>The most the motor pushes with, in N·m for a hinge or a wheel and in newtons for a slider.</summary>
    public float MaxMotorForce { get; init; } = 100;
    /// <summary>Swings per second of a spring or a wheel's suspension.</summary>
    public float Frequency { get; init; } = 3;
    /// <summary>1 comes to rest without swinging back.</summary>
    public float DampingRatio { get; init; } = 0.5f;
    /// <summary>Newtons the joint breaks above; 0 never breaks it.</summary>
    public float BreakForce { get; init; }

    internal string? Problem =>
        !Math2D.IsFinite(Anchor) || !Math2D.IsFinite(ConnectedAnchor) ? "The anchors must be finite."
        : Kind is Joint2DKind.Slider or Joint2DKind.Wheel && (!Math2D.IsFinite(Axis) || Axis.LengthSquared() < 1e-8f) ? "The axis needs a direction."
        : !(Length >= 0) || !(Frequency >= 0) || !(DampingRatio >= 0) || !(MaxMotorForce >= 0) || !(BreakForce >= 0)
            ? "Length, frequency, damping, motor force and break force cannot be negative."
        : Limit && !(Lower <= Upper) ? "The lower limit is above the upper one."
        : Limit && Kind == Joint2DKind.Distance && !(Lower >= 0) ? "A length cannot be negative."
        : null;
}

/// <summary>
/// A character that walks, jumps and stands on slopes in the XY plane, for platformers. The node is at its feet. Scripts
/// reach the running one through <c>App.GetCharacter2D(node)</c>.
/// </summary>
public sealed record Character2DSettings
{
    public float Radius { get; init; } = 0.3f;
    /// <summary>Height with both round ends.</summary>
    public float Height { get; init; } = 1;
    public float MoveSpeed { get; init; } = 5;
    /// <summary>A, D and the arrows walk, Space jumps, and S or down drops through a one-way platform.</summary>
    public bool Keyboard { get; init; } = true;
    public float JumpSpeed { get; init; } = 9;
    /// <summary>Share of the scene's downward 2D gravity.</summary>
    public float GravityScale { get; init; } = 2;
    /// <summary>The steepest ground it stands on, in degrees.</summary>
    public float SlopeLimit { get; init; } = 50;
    /// <summary>The highest edge it walks up without a jump.</summary>
    public float StepOffset { get; init; } = 0.15f;
    /// <summary>How far it is pulled down to keep to the ground over slopes and steps.</summary>
    public float GroundSnap { get; init; } = 0.2f;
    /// <summary>Seconds after leaving an edge in which it can still jump.</summary>
    public float CoyoteTime { get; init; } = 0.1f;
    /// <summary>Seconds a jump asked for in the air waits for the ground.</summary>
    public float JumpBuffer { get; init; } = 0.12f;
    public float MaxFallSpeed { get; init; } = 20;
    /// <summary>How fast it reaches its speed on the ground and in the air, in m/s².</summary>
    public float Acceleration { get; init; } = 60;
    public float AirAcceleration { get; init; } = 35;
    /// <summary>The most it pushes bodies with, in newtons. 0 pushes nothing.</summary>
    public float PushForce { get; init; } = 60;
    /// <summary>Kilograms it weighs on the bodies it stands on.</summary>
    public float Mass { get; init; } = 60;
    /// <summary>Collision layer, 0 to 31.</summary>
    public int Layer { get; init; }
    /// <summary>The layers it meets, one bit each.</summary>
    public uint CollidesWith { get; init; } = PhysicsLayers.All;

    internal string? Problem =>
        new Shape2D.Capsule(Radius, Height).Problem
        ?? (!(MoveSpeed >= 0) || !(JumpSpeed >= 0) || !(StepOffset >= 0) || !(GroundSnap >= 0) || !(CoyoteTime >= 0) || !(JumpBuffer >= 0)
            || !(PushForce >= 0) || !(Mass >= 0) ? "Speeds, offsets, times and forces cannot be negative."
        : !(MaxFallSpeed > 0) || !(Acceleration > 0) || !(AirAcceleration > 0) ? "The fall speed and the accelerations must be positive."
        : SlopeLimit is not (>= 0 and < 90) ? "The slope limit goes from 0 to under 90 degrees."
        : !float.IsFinite(GravityScale) ? "The gravity scale must be finite."
        : Layer is < 0 or > 31 ? "The layer goes from 0 to 31." : null);

    internal void Validate()
    {
        if (Problem is { } problem) throw new ArgumentException(problem);
    }
}
