using System.Numerics;

namespace Vultured;

/// <summary>A point where two colliders touch, seen from the script's node.</summary>
/// <param name="Position">In world space.</param>
/// <param name="Normal">Unit vector pointing from the other node towards this one.</param>
/// <param name="Separation">Metres between the surfaces, negative where they overlap.</param>
/// <param name="Impulse">What the solver pushed this node with during the step, in N·s. Zero for characters.</param>
public readonly record struct ContactPoint(Vector3 Position, Vector3 Normal, float Separation, Vector3 Impulse)
{
    /// <summary>What the other node is made of here, or null when it names no surface.</summary>
    public SurfaceType? Surface { get; init; }

    /// <summary>What this node is made of here.</summary>
    public SurfaceType? OwnSurface { get; init; }

    /// <summary>Which shape of the other node's body touches here, by <c>PhysicsCollider.Name</c>. Null when it has no name.</summary>
    public string? Collider { get; init; }

    /// <summary>Which shape of this node's body touches here.</summary>
    public string? OwnCollider { get; init; }

    internal ContactPoint Flipped => this with
    {
        Normal = -Normal, Impulse = -Impulse, Surface = OwnSurface, OwnSurface = Surface, Collider = OwnCollider, OwnCollider = Collider,
    };
}

/// <summary>
/// What <see cref="Behaviour.OnCollisionEnter"/>, <see cref="Behaviour.OnCollisionStay"/> and
/// <see cref="Behaviour.OnCollisionExit"/> receive: the other node and the contacts of the last physics step, seen from the
/// script's node. An exit has no contacts.
/// </summary>
public sealed class Collision
{
    internal Collision(Node? other, ContactPoint[] contacts)
    {
        Other = other;
        Contacts = contacts;
        var normal = Vector3.Zero;
        var weight = 0f;
        var hardest = -1f;
        foreach (var contact in contacts)
        {
            if (contact.Impulse.LengthSquared() is var push && push > hardest) (hardest, Surface, Collider, OwnCollider) = (push, contact.Surface, contact.Collider, contact.OwnCollider);
            normal += contact.Normal;
            Impulse += contact.Impulse;
            weight += contact.Impulse.Length();
        }
        foreach (var contact in contacts)
            Point += contact.Position * (weight > 0 ? contact.Impulse.Length() / weight : 1f / contacts.Length);
        if (contacts.Length > 0) Normal = normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : contacts[0].Normal;
    }

    /// <summary>The node this one touches. Null for a body no node owns, such as the terrain or one a script made without setting its <c>Tag</c>.</summary>
    public Node? Other { get; }

    public IReadOnlyList<ContactPoint> Contacts { get; }

    /// <summary>What the other node is made of where it pushes hardest; null when it names no surface, and on exit.</summary>
    public SurfaceType? Surface { get; }

    /// <summary>The name of the other body's shape that pushes hardest; null when it has none, and on exit. See <see cref="ContactPoint.Collider"/>.</summary>
    public string? Collider { get; }

    /// <summary>The name of this node's shape that is pushed hardest.</summary>
    public string? OwnCollider { get; }

    /// <summary>The middle of the contacts in world space, nearer to those that push hardest.</summary>
    public Vector3 Point { get; }

    /// <summary>The average contact normal, pointing from the other node towards this one; zero on exit.</summary>
    public Vector3 Normal { get; }

    /// <summary>The total push on this node during the step, in N·s; the other node got the opposite. Zero for characters.</summary>
    public Vector3 Impulse { get; }
}

/// <summary>
/// Two bodies, or a character and a body, that touch or overlap. The physics side keeps it while it lasts and
/// <see cref="ScriptSession.Dispatch"/> turns it into callbacks.
/// </summary>
internal sealed class Touch(object a, object b, bool isTrigger)
{
    public object A { get; } = a;
    public object B { get; } = b;
    public bool IsTrigger { get; } = isTrigger;
    public Node? NodeA { get; set; }
    public Node? NodeB { get; set; }

    /// <summary>The collider pairs that touch now; empty once the two bodies are apart.</summary>
    public HashSet<(nint, nint)> Shapes { get; } = [];

    /// <summary>This step's contacts, seen from <see cref="A"/>.</summary>
    public List<ContactPoint> Contacts { get; } = [];

    /// <summary>The step reported the pair. A resting pair that fell asleep still touches but is not reported.</summary>
    public bool Reported { get; set; }

    /// <summary>The behaviours that got the enter callback and are owed an exit.</summary>
    public List<Behaviour> Entered { get; } = [];
}
