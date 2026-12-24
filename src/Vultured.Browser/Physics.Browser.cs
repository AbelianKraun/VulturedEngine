using System.Numerics;

namespace Vultured.Physics;

/// <summary>
/// The walking capsule of a node's Character component, on the browser's CPU query controller
/// (<see cref="WebCharacter"/>). It has the desktop controller's shape: each frame the caller passes the horizontal
/// velocity it wants to <see cref="Move"/> and calls <see cref="Jump"/> for a jump; the controller adds gravity, slides
/// along walls, climbs steps up to the component's step offset and keeps hold of the ground.
/// </summary>
public sealed class CharacterController
{
    private readonly Node _node;
    private readonly WebCharacter _character;
    private bool _jump;

    /// <summary>The query controller, which knows what the character touches.</summary>
    internal WebCharacter Capsule => _character;

    internal CharacterController(Node node, WebPhysics physics)
    {
        _node = node;
        _character = new WebCharacter(node, physics);
    }

    /// <summary>
    /// The options read from the node's Character component, as the desktop builds them. The browser honours
    /// <see cref="CharacterOptions.Radius"/>, <see cref="CharacterOptions.Height"/>,
    /// <see cref="CharacterOptions.SlopeLimitDegrees"/>, <see cref="CharacterOptions.StepOffset"/>,
    /// <see cref="CharacterOptions.JumpSpeed"/>, <see cref="CharacterOptions.SlideOnSteepSlopes"/> and the default
    /// crouching height; the air control, coyote, jump buffer, fall speed, ground snap and push options are not used.
    /// </summary>
    public CharacterOptions Options => CharacterOptions.From(_node.Components?.Character ?? new CharacterSettings());

    public bool IsDestroyed { get; private set; }
    public bool IsCrouching => _character.Crouching;

    /// <summary>The capsule's current total height, lower while crouched.</summary>
    public float Height => _character.Height;

    /// <summary>True when the last move ended resting on a surface.</summary>
    public bool IsGrounded => _character.Grounded;

    /// <summary>Upward speed in m/s, negative while falling. Zero on the ground.</summary>
    public float VerticalSpeed => _character.VerticalSpeed;

    /// <summary>Position of the soles of the feet: the node's origin. Setting it teleports the character.</summary>
    public Vector3 FootPosition
    {
        get
        {
            RequireLive();
            return _node.WorldMatrix.Translation;
        }
        set
        {
            RequireLive();
            var parent = _node.Parent?.WorldMatrix ?? Matrix4x4.Identity;
            if (!Matrix4x4.Invert(parent, out var inverse)) return;
            _node.Transform.Position = Vector3.Transform(value, inverse);
            _character.Halt();
        }
    }

    /// <summary>Queues a jump for the next <see cref="Move"/>.</summary>
    public void Jump() => _jump = true;

    /// <summary>
    /// Adds <paramref name="velocityChange"/> (m/s, world axes) at the next <see cref="Move"/>, for knockback and launch
    /// pads. On the ground the character regains its footing within about a second; in the air it keeps the speed.
    /// </summary>
    public void Push(Vector3 velocityChange) => _character.Push(velocityChange);

    /// <summary>Shrinks the capsule while keeping the foot position fixed.</summary>
    public void Crouch()
    {
        RequireLive();
        _character.Crouch();
    }

    /// <summary>Restores standing height if the additional space above the capsule is clear.</summary>
    public bool TryStand()
    {
        RequireLive();
        return _character.TryStand();
    }

    /// <summary>
    /// Moves the character for <paramref name="seconds"/>. Only the horizontal part of
    /// <paramref name="desiredVelocity"/> is used; gravity and jumping own the vertical motion, and the force
    /// zones the character stands in push it. Returns the displacement actually made, which is shorter when something was in the way.
    /// </summary>
    public Vector3 Move(Vector3 desiredVelocity, float seconds)
    {
        var before = FootPosition;
        _character.Move(desiredVelocity with { Y = 0 }, seconds, _jump);
        _jump = false;
        return FootPosition - before;
    }

    /// <summary>Stops the controller: the player no longer moves the node, and the other members throw, as on desktop.</summary>
    public void Destroy() => IsDestroyed = true;

    private void RequireLive() => ObjectDisposedException.ThrowIf(IsDestroyed, this);
}

/// <summary>
/// A node's Body component in the browser player, which has no rigid body simulation: the collider the CPU queries and
/// the character controller see. Changes write the component settings. The motion settings (<see cref="CollisionDetection"/>,
/// <see cref="LockedAxes"/>, <see cref="GravityScale"/>, <see cref="BuoyancyDensity"/>, damping, limits, sleep, solver passes, centre of mass and inertia)
/// keep their values so the same script runs here, but nothing simulates them: they have no effect in the browser.
/// </summary>
public sealed class PhysicsBody
{
    internal PhysicsBody(Node node) => Node = node;

    public Node Node { get; }
    private BodySettings Settings => Node.Components?.Body ?? throw new InvalidOperationException($"Node '{Node.Name}' has no Body component.");

    public bool IsDynamic => Settings.Motion == BodyMotion.Dynamic;
    public bool IsStatic => !IsDynamic;
    public bool IsKinematic => Settings.Motion == BodyMotion.Kinematic;

    /// <summary>A trigger stays in the scene but stops blocking queries that leave out triggers, and the character.</summary>
    public bool IsTrigger
    {
        get => Settings.IsTrigger;
        set => Write(Settings with { IsTrigger = value });
    }

    public int Layer
    {
        get => Settings.Layer;
        set => Write(Settings with { Layer = value });
    }

    /// <summary>What the body is made of, as on desktop: queries and footsteps report it. Friction and bounce have nothing to act on here.</summary>
    public string? Surface { get => Settings.Surface; set => Write(Settings with { Surface = string.IsNullOrEmpty(value) ? null : value }); }

    public CollisionDetection CollisionDetection { get => Settings.CollisionDetection; set => Write(Settings with { CollisionDetection = value }); }
    public BodyAxes LockedAxes { get => Settings.LockedAxes; set => Write(Settings with { LockedAxes = value }); }
    public float GravityScale { get => Settings.GravityScale; set => Write(Settings with { GravityScale = value }); }
    public float BuoyancyDensity { get => Settings.BuoyancyDensity; set => Write(Settings with { BuoyancyDensity = value }); }
    public float LinearDamping { get => Settings.LinearDamping; set => Write(Settings with { LinearDamping = value }); }
    public float AngularDamping { get => Settings.AngularDamping; set => Write(Settings with { AngularDamping = value }); }
    public float MaxLinearVelocity { get => Settings.MaxLinearVelocity; set => Write(Settings with { MaxLinearVelocity = value }); }
    public float MaxAngularVelocity { get => Settings.MaxAngularVelocity; set => Write(Settings with { MaxAngularVelocity = value }); }
    public float SleepThreshold { get => Settings.SleepThreshold; set => Write(Settings with { SleepThreshold = value }); }
    public int SolverPositionIterations => Settings.SolverPositionIterations;
    public int SolverVelocityIterations => Settings.SolverVelocityIterations;
    public void SetSolverIterations(int positionIterations, int velocityIterations) =>
        Write(Settings with { SolverPositionIterations = positionIterations, SolverVelocityIterations = velocityIterations });

    /// <summary>The component's value, not scaled with the node as the desktop's is.</summary>
    public Vector3? CenterOfMassOffset { get => Settings.CenterOfMassOffset; set => Write(Settings with { CenterOfMassOffset = value }); }
    /// <summary>Null when the component does not override it; the browser derives no inertia from the shape.</summary>
    public Vector3? InertiaTensor { get => Settings.InertiaTensor; set => Write(Settings with { InertiaTensor = value }); }

    /// <summary>True for a dynamic body: nothing moves it in the browser.</summary>
    public bool IsSleeping => IsDynamic;
    /// <summary>Does nothing in the browser.</summary>
    public void WakeUp() { }
    /// <summary>Does nothing in the browser.</summary>
    public void Sleep() { }

    private void Write(BodySettings settings) => Node.Components = Node.Components! with { Body = settings };

    public Vector3 Position => Node.WorldMatrix.Translation;
    public Quaternion Rotation => Matrix4x4.Decompose(Node.WorldMatrix, out _, out var rotation, out _) ? rotation : Quaternion.Identity;
}
