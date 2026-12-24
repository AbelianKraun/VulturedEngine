using System.Numerics;
using Vultured.Physics;

namespace Vultured;

public enum HitboxShape
{
    /// <summary>A rounded bar along the hitbox's own Y axis.</summary>
    Capsule,
    Sphere,
    Box,
}

/// <summary>
/// One shape on a bone that shots, blades and touches are tested against. Lengths are metres of the model at scale 1 and
/// follow the axes of the bone, so the shape goes wherever the pose takes the bone.
/// </summary>
public sealed record HitboxSettings
{
    /// <summary>What a hit calls the shape, such as "Head" or "Visor".</summary>
    public string Name { get; init; } = "Hitbox";
    /// <summary>The bone that carries it, by name. Empty is the component's own node.</summary>
    public string Bone { get; init; } = "";
    /// <summary>What the game takes the damage by, such as "Head", "Body" or "Legs". Several hitboxes may share one.</summary>
    public string Group { get; init; } = HitboxGroups.Body;
    /// <summary>A hitbox that is off is found by no query, such as one of a limb that is gone.</summary>
    public bool Enabled { get; init; } = true;
    public HitboxShape Shape { get; init; }
    public Vector3 BoxSize { get; init; } = new(0.2f);
    public float Radius { get; init; } = 0.1f;
    /// <summary>The height of a capsule with its round ends.</summary>
    public float Height { get; init; } = 0.4f;
    /// <summary>The centre, from the bone.</summary>
    public Vector3 Offset { get; init; }
    public Quaternion OffsetRotation { get; init; } = Quaternion.Identity;

    internal ColliderSettings Collider => new()
    {
        Name = Name, Shape = Shape switch { HitboxShape.Box => BodyShape.Box, HitboxShape.Sphere => BodyShape.Sphere, _ => BodyShape.Capsule },
        BoxSize = BoxSize, Radius = Radius, Height = Height, Offset = Offset, OffsetRotation = OffsetRotation,
    };

    /// <summary>These settings with the shape, size and place of <paramref name="collider"/>.</summary>
    internal HitboxSettings With(ColliderSettings collider) => this with
    {
        Shape = collider.Shape switch { BodyShape.Box => HitboxShape.Box, BodyShape.Sphere => HitboxShape.Sphere, _ => HitboxShape.Capsule },
        BoxSize = collider.BoxSize, Radius = collider.Radius, Height = collider.Height, Offset = collider.Offset, OffsetRotation = collider.OffsetRotation,
    };

    internal string? Problem => !Enum.IsDefined(Shape) ? "Choose a capsule, a sphere or a box."
        : string.IsNullOrWhiteSpace(Name) ? "Give it a name."
        : Bone is null || Group is null ? "The bone and the group cannot be null."
        : Collider.Problem;
}

/// <summary>The damage groups that <see cref="HitboxFit"/> gives out. A game may use any other names.</summary>
public static class HitboxGroups
{
    public const string Head = "Head", Body = "Body", Arms = "Arms", Legs = "Legs";
}

/// <summary>
/// The Hitboxes component: simple shapes on the bones of a character, for shots and blows that need to know what they hit.
/// Put it on the node of the Animator, or above any nodes that move. No physics body feels the shapes and they cost nothing
/// until a query asks. Scripts ask with <c>App.Hitboxes</c>.
/// </summary>
public sealed record HitboxesSettings
{
    /// <summary>False hides the whole character from the queries.</summary>
    public bool Enabled { get; init; } = true;
    /// <summary>Layer 0 to 31 that <see cref="HitboxFilter.LayerMask"/> picks.</summary>
    public int Layer { get; init; }
    public HitboxSettings[]? Shapes { get; init; }

    /// <exception cref="ArgumentException">A setting is missing or out of range, or two hitboxes share a name.</exception>
    public void Validate()
    {
        if (Layer is < 0 or >= PhysicsLayers.Count) throw new ArgumentException("The hitbox layer goes from 0 to 31.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var shape in Shapes ?? [])
        {
            if (shape is null) throw new ArgumentException("A hitbox is missing.");
            if (shape.Problem is { } problem) throw new ArgumentException($"Hitbox '{shape.Name}': {problem}");
            if (!names.Add(shape.Name)) throw new ArgumentException($"Two hitboxes are called '{shape.Name}'.");
        }
    }
}
