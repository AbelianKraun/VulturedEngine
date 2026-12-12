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
    /// <paramref name="desiredVelocity"/> is used; gravity and jumping own the vertical motion. Returns the displacement
    /// actually made, which is shorter when something was in the way.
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
/// the character controller see. Changes write the component settings.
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
        set => Node.Components = Node.Components! with { Body = Settings with { IsTrigger = value } };
    }

    public int Layer
    {
        get => Settings.Layer;
        set => Node.Components = Node.Components! with { Body = Settings with { Layer = value } };
    }

    public Vector3 Position => Node.WorldMatrix.Translation;
    public Quaternion Rotation => Matrix4x4.Decompose(Node.WorldMatrix, out _, out var rotation, out _) ? rotation : Quaternion.Identity;
}
