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

    /// <summary>The speed it keeps between moves, for a rewind. Here a character only keeps its fall.</summary>
    internal (Vector3 Horizontal, float Vertical, bool Grounded) Motion
    {
        get => (Vector3.Zero, _character.VerticalSpeed, _character.Grounded);
        set => _character.Return(value.Vertical, value.Grounded);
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

    /// <summary>The component's value: nothing weighs the shapes in the browser.</summary>
    public float Mass { get => Settings.Mass; set => Write(Settings with { Mass = value }); }
    /// <summary>The component's value, or 0 when the body has an explicit mass.</summary>
    public float Density { get => Settings.Density; set => Write(Settings with { Density = value }); }

    private readonly List<PhysicsCollider> _colliders = [];
    private long _edits = -1;

    /// <summary>The shapes of the body, as on desktop: its own first, then those of the Colliders components on its node and the nodes below.</summary>
    public IReadOnlyList<PhysicsCollider> Colliders
    {
        get
        {
            if (_edits == Node.Edits) return _colliders;
            _edits = Node.Edits;
            var known = _colliders.ToArray();
            _colliders.Clear();
            foreach (var part in CompoundShapes.Of(Node))
                _colliders.Add(known.FirstOrDefault(collider => collider.Is(part)) ?? new PhysicsCollider(this, part));
            return _colliders;
        }
    }

    /// <summary>The first shape called <paramref name="name"/>, or null.</summary>
    public PhysicsCollider? FindCollider(string name) => Colliders.FirstOrDefault(collider => collider.Name == name);

    /// <summary>Adds a shape to the Colliders component of the node.</summary>
    public PhysicsCollider AddCollider(ColliderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Problem is { } problem) throw new ArgumentException(problem, nameof(settings));
        Node.Components = Node.Components! with { Colliders = new() { Shapes = [.. Node.Components.Colliders?.Shapes ?? [], settings] } };
        return Colliders.Last(collider => collider.Node == Node);
    }

    internal void Write(BodySettings settings) => Node.Components = Node.Components! with { Body = settings };

    public Vector3 Position => Node.WorldMatrix.Translation;
    public Quaternion Rotation => Matrix4x4.Decompose(Node.WorldMatrix, out _, out var rotation, out _) ? rotation : Quaternion.Identity;
}

/// <summary>
/// One shape of a <see cref="PhysicsBody"/> in the browser, with the members of the desktop's that queries, triggers and the
/// character controller use. Changes write the component that describes it.
/// </summary>
public sealed class PhysicsCollider
{
    private int _index;
    private ColliderSettings _settings;

    internal PhysicsCollider(PhysicsBody body, CompoundShapes.Part part) => (Body, Node, _index, _settings) = (body, part.Node, part.Index, part.Settings);

    public PhysicsBody Body { get; }
    /// <summary>The node whose component describes the shape, which may be below the node of the body.</summary>
    public Node Node { get; }
    /// <summary>Free slot for the caller.</summary>
    public object? Tag { get; set; }
    public bool IsDestroyed { get; private set; }

    /// <summary>Whether a component still describes this shape; when it does, the handle takes what it says now.</summary>
    internal bool Is(CompoundShapes.Part part)
    {
        if (IsDestroyed || part.Node != Node || part.Index != _index) return false;
        _settings = part.Settings;
        return true;
    }

    private ColliderSettings Settings
    {
        get
        {
            _ = Body.Colliders;
            ObjectDisposedException.ThrowIf(IsDestroyed || !Body.Colliders.Contains(this), this);
            return _settings;
        }
    }

    public string? Name { get => Settings.Name is { Length: > 0 } name ? name : Node.Name; set => Write(Settings with { Name = value }); }
    public bool Enabled { get => Settings.Enabled; set => Write(Settings with { Enabled = value }); }
    public bool IsTrigger { get => Settings.IsTrigger; set => Write(Settings with { IsTrigger = value }); }
    public int? Layer { get => Settings.Layer; set => Write(Settings with { Layer = value }); }
    public string? Surface { get => Settings.Surface; set => Write(Settings with { Surface = string.IsNullOrEmpty(value) ? null : value }); }

    /// <summary>In the space of the body, grown with the scale of its node as on desktop.</summary>
    public Vector3 Offset
    {
        get => Pose is var pose ? pose.Position + Vector3.Transform(Settings.Offset * pose.Scale, pose.Rotation) : default;
        set => Write(Settings with { Offset = Vector3.Transform(value - Pose.Position, Quaternion.Conjugate(Pose.Rotation)) / Pose.Scale });
    }

    public Quaternion OffsetRotation
    {
        get => Pose.Rotation * Settings.OffsetRotation;
        set => Write(Settings with { OffsetRotation = Quaternion.Conjugate(Pose.Rotation) * Quaternion.Normalize(value) });
    }

    /// <summary>The geometry with the scale of its node. A box, a sphere or a capsule can be assigned.</summary>
    /// <exception cref="NotSupportedException">On assigning a mesh: set the shape in the component, which takes the mesh the node draws.</exception>
    public ColliderShape Shape
    {
        get => ColliderGeometry.Shape(Node, Settings, Pose.Scale, static node => node.MeshRenderer?.Mesh?.Source, ConvexDecomposition.Cached);
        set
        {
            var extent = Vector3.Abs(Pose.Scale);
            Write(value switch
            {
                ColliderShape.Box box => Settings with { Shape = BodyShape.Box, BoxSize = box.Size / extent },
                ColliderShape.Sphere sphere => Settings with { Shape = BodyShape.Sphere, Radius = sphere.Radius / ColliderFit.RadiusScale(BodyShape.Sphere, extent) },
                ColliderShape.Capsule capsule => Settings with
                {
                    Shape = BodyShape.Capsule, Radius = capsule.Radius / ColliderFit.RadiusScale(BodyShape.Capsule, extent), Height = capsule.Height / extent.Y,
                },
                _ => throw new NotSupportedException("The browser takes the mesh of a collider from its node."),
            });
        }
    }

    /// <summary>Takes the shape out of its component, or leaves the Body component without a shape of its own.</summary>
    public void Destroy()
    {
        if (IsDestroyed) return;
        _ = Settings;
        var components = Node.Components!;
        if (_index < 0) Body.Write(components.Body! with { Shape = BodyShape.None });
        else
        {
            var shapes = components.Colliders!.Shapes;
            foreach (var other in Body.Colliders)
                if (other.Node == Node && other._index > _index) other._index--;
            Node.Components = components with { Colliders = shapes.Length == 1 ? null : new() { Shapes = [.. shapes[.._index], .. shapes[(_index + 1)..]] } };
        }
        IsDestroyed = true;
    }

    private (Vector3 Scale, Quaternion Rotation, Vector3 Position) Pose
    {
        get
        {
            var scale = Matrix4x4.Decompose(Body.Node.WorldMatrix, out var grown, out _, out _) ? grown : Vector3.One;
            return CompoundShapes.TryPose(Node, CompoundShapes.ToBody(Node, Body.Node), scale, out var pose) is { } problem ? throw new InvalidOperationException(problem) : pose;
        }
    }

    private void Write(ColliderSettings settings)
    {
        var components = Node.Components!;
        _settings = settings;
        if (_index < 0)
        {
            if (!settings.Enabled || settings.Layer is not null || settings.Name is not null)
                throw new NotSupportedException("The browser cannot switch off, name or give a layer to the shape of a Body component. Give the body the shape None and put the shape in a Colliders component.");
            Body.Write(settings.To(components.Body!));
            return;
        }
        var shapes = components.Colliders!.Shapes.ToArray();
        shapes[_index] = settings;
        Node.Components = components with { Colliders = new() { Shapes = shapes } };
    }
}
