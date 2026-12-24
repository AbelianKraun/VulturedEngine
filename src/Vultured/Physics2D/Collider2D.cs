using System.Numerics;

namespace Vultured.Physics2D;

/// <summary>How a surface slides and bounces.</summary>
/// <param name="Friction">Grip: 0 is ice. Two surfaces use the square root of their product.</param>
/// <param name="Bounce">Share of the speed given back, 0 to 1. Two surfaces use the larger one.</param>
public readonly record struct PhysicsMaterial2D(float Friction, float Bounce)
{
    public static PhysicsMaterial2D Default { get; } = new(0.6f, 0);

    /// <summary>
    /// What it is made of: a name of the world's <see cref="PhysicsWorld2D.Surfaces"/>, such as the asset key of a
    /// <see cref="SurfaceType"/>, or null. A friction or a bounce of the type takes the place of these.
    /// </summary>
    public string? Surface { get; init; }

    internal void Validate()
    {
        if (!(Friction >= 0) || !float.IsFinite(Friction)) throw new ArgumentException("Friction cannot be negative.");
        if (!(Bounce is >= 0 and <= 1)) throw new ArgumentException("Bounce goes from 0 to 1.");
    }
}

/// <summary>What a collider takes part in. Tilemaps use one outline to slide on and solid pieces to find.</summary>
[Flags]
internal enum ColliderUse { Contacts = 1, Queries = 2, Both = 3 }

/// <summary>One shape of a <see cref="PhysicsBody2D"/>. Add it with <see cref="PhysicsBody2D.AddCollider"/>.</summary>
public sealed class Collider2D
{
    private Shape2D _shape;
    private Vector2 _offset;
    private float _angle;
    private PhysicsMaterial2D _material;
    private bool _isTrigger, _oneWay;

    internal Collider2D(PhysicsBody2D body, Shape2D shape, Vector2 offset, float angle, PhysicsMaterial2D material)
    {
        (Body, _shape, _offset, _angle, _material) = (body, shape, offset, angle, material);
    }

    public PhysicsBody2D Body { get; }
    public bool IsDestroyed { get; internal set; }
    internal List<Fixture2D> Fixtures { get; } = [];
    internal ColliderUse Use { get; init; } = ColliderUse.Both;

    /// <summary>The outline. Assigning another keeps the mass of the body and spreads it over the new shape.</summary>
    public Shape2D Shape
    {
        get => _shape;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            _shape = value;
            Body.Rebuild(this);
        }
    }

    /// <summary>Where the shape's origin is from the body's position, turned with the body.</summary>
    public Vector2 Offset { get => _offset; set { _offset = value; Body.Rebuild(this); } }

    /// <summary>Radians the shape is turned by on the body.</summary>
    public float Angle { get => _angle; set { _angle = value; Body.Rebuild(this); } }

    public PhysicsMaterial2D Material
    {
        get => _material;
        set
        {
            value.Validate();
            _material = value;
        }
    }

    /// <summary>The type the material names, or null.</summary>
    public SurfaceType? Surface => _material.Surface is { } name ? Body.World.Surfaces.Get(name) : null;

    /// <summary>The friction and bounce in use, from the surface or the material.</summary>
    internal (float Friction, float Bounce) Grip => Surface is { } type ? (type.Friction ?? _material.Friction, type.Bounce ?? _material.Bounce) : (_material.Friction, _material.Bounce);

    /// <summary>Stops nothing and reports what comes in.</summary>
    public bool IsTrigger
    {
        get => _isTrigger;
        set
        {
            if (_isTrigger == value) return;
            _isTrigger = value;
            Body.Rebuild(this);
        }
    }

    /// <summary>Stops only what comes down on its upper side, the way a platform is jumped through from below.</summary>
    public bool OneWay
    {
        get => _oneWay;
        set
        {
            if (_oneWay == value) return;
            _oneWay = value;
            Body.Rebuild(this);
        }
    }

    /// <summary>The direction a one-way collider pushes towards, in the body's space.</summary>
    internal Vector2 Up { get; private set; } = Vector2.UnitY;

    internal void CreateFixtures()
    {
        var pose = new Pose2(_offset, Rot2.From(_angle));
        Up = pose.Q.Apply(Vector2.UnitY);
        foreach (var (hull, link) in _shape.Pieces())
            Fixtures.Add(new(this, hull.Transformed(pose), link is null ? null
                : new(link.Before is { } before ? pose.Apply(before) : null, link.After is { } after ? pose.Apply(after) : null, link.TwoSided)));
    }

    public void Destroy() => Body.Remove(this);
}

/// <summary>A convex piece of a collider, in the space of its body.</summary>
internal sealed class Fixture2D(Collider2D collider, Hull2D hull, ChainLink? link)
{
    public Collider2D Collider { get; } = collider;
    public PhysicsBody2D Body => Collider.Body;
    public Hull2D Hull { get; } = hull;
    public ChainLink? Link { get; } = link;
    public int Id { get; set; }
    public int Leaf { get; set; } = -1;
    /// <summary>Waits for the next step to look for new neighbours.</summary>
    public bool Moved { get; set; }

    /// <summary>
    /// How far above the one-way surface the lowest point of <paramref name="other"/> is, and that surface's normal in the
    /// world.
    /// </summary>
    public float AboveOneWay(Hull2D other, in Pose2 otherPose, in Pose2 pose, out int face, out Vector2 normal)
    {
        if (Hull.Points.Length < 2)
        {
            (face, normal) = (0, pose.Q.Apply(Collider.Up));
            return Lowest(other, otherPose, normal) - Math2D.Dot(normal, pose.Apply(Hull.Points[0])) - Hull.Radius;
        }
        face = Hull.Facing(Collider.Up);
        normal = pose.Q.Apply(Hull.Normals[face]);
        return Lowest(other, otherPose, normal) - Math2D.Dot(normal, pose.Apply(Hull.Points[face])) - Hull.Radius;

        static float Lowest(Hull2D hull, in Pose2 pose, Vector2 normal) =>
            Math2D.Dot(normal, pose.Apply(hull.Points[hull.Support(pose.Q.Unapply(-normal))])) - hull.Radius;
    }
}
