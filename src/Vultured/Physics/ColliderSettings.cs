using System.Numerics;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>
/// More shapes for a physics body. On the node of the <see cref="NodeComponents.Body"/> they add to its own shape; on a node
/// below it they join the same body, posed by the nodes in between, until another body begins. Without a body on the node or
/// above it they do nothing.
/// </summary>
public sealed record CollidersSettings
{
    public ColliderSettings[] Shapes { get; init; } = [new()];

    /// <summary>What is wrong with the settings, or null.</summary>
    internal string? Problem
    {
        get
        {
            if (Shapes is not { Length: > 0 }) return "The list has no collider.";
            for (var index = 0; index < Shapes.Length; index++)
                if ((Shapes[index] is { } shape ? shape.Problem : "missing") is { } problem) return Shapes.Length == 1 ? problem : $"Collider {index}: {problem}";
            return null;
        }
    }
}

/// <summary>One shape of a physics body, in the space of the node that holds it.</summary>
public sealed record ColliderSettings
{
    /// <summary>What hits, contacts and <c>PhysicsBody.FindCollider</c> call the shape. Without one it takes the name of its node.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }
    /// <summary>A shape that is off touches nothing, is found by no query and weighs nothing.</summary>
    public bool Enabled { get; init; } = true;
    /// <summary>Any shape but <see cref="BodyShape.None"/>. The mesh shapes take the mesh the node draws.</summary>
    public BodyShape Shape { get; init; }
    public Vector3 BoxSize { get; init; } = Vector3.One;
    public float Radius { get; init; } = 0.5f;
    /// <summary>The height of a capsule with its round ends.</summary>
    public float Height { get; init; } = 2;
    public Vector3 Offset { get; init; }
    public Quaternion OffsetRotation { get; init; } = Quaternion.Identity;
    /// <summary>How <see cref="BodyShape.ConvexPieces"/> splits the mesh; null uses the defaults.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConvexDecompositionSettings? Decomposition { get; init; }
    /// <summary>Stops nothing and calls the trigger callbacks.</summary>
    public bool IsTrigger { get; init; }
    /// <summary>Collision layer, 0 to 31; null takes the body's.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Layer { get; init; }
    public float StaticFriction { get; init; } = 0.6f;
    public float DynamicFriction { get; init; } = 0.5f;
    /// <summary>Share of the speed given back, 0 to 1.</summary>
    public float Restitution { get; init; } = 0.1f;
    /// <summary>What it is made of: the asset key of a <see cref="SurfaceType"/>, or a name a script registered.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Surface { get; init; }

    /// <summary>The shape a Body component describes itself.</summary>
    internal static ColliderSettings Of(BodySettings body) => new()
    {
        Shape = body.Shape, BoxSize = body.BoxSize, Radius = body.Radius, Height = body.Height, Offset = body.Offset,
        OffsetRotation = body.OffsetRotation, Decomposition = body.Decomposition, IsTrigger = body.IsTrigger,
        StaticFriction = body.StaticFriction, DynamicFriction = body.DynamicFriction, Restitution = body.Restitution, Surface = body.Surface,
    };

    /// <summary><paramref name="body"/> with this as its own shape. A body has no name, switch or layer for its shape alone.</summary>
    internal BodySettings To(BodySettings body) => body with
    {
        Shape = Shape, BoxSize = BoxSize, Radius = Radius, Height = Height, Offset = Offset, OffsetRotation = OffsetRotation,
        Decomposition = Decomposition, IsTrigger = IsTrigger, StaticFriction = StaticFriction, DynamicFriction = DynamicFriction,
        Restitution = Restitution, Surface = Surface,
    };

    internal string? Problem =>
        !Enum.IsDefined(Shape) || Shape == BodyShape.None ? "Choose a shape."
        : !(BoxSize.X >= 0.001f && BoxSize.Y >= 0.001f && BoxSize.Z >= 0.001f && float.IsFinite(BoxSize.X + BoxSize.Y + BoxSize.Z)) ? "A box needs a positive size on every axis."
        : !(Radius >= 0.001f && float.IsFinite(Radius)) ? "The radius must be positive."
        : !(Height >= 0.001f && float.IsFinite(Height)) || Shape == BodyShape.Capsule && Height < 2 * Radius ? "A capsule is at least twice its radius high."
        : !float.IsFinite(Offset.X + Offset.Y + Offset.Z) ? "The offset must be finite."
        : !(OffsetRotation.LengthSquared() > 1e-6f && float.IsFinite(OffsetRotation.LengthSquared())) ? "The rotation needs a finite, nonzero quaternion."
        : Layer is < 0 or > 31 ? "The layer goes from 0 to 31."
        : !(StaticFriction >= 0 && DynamicFriction >= 0 && float.IsFinite(StaticFriction + DynamicFriction)) ? "Friction cannot be negative."
        : Restitution is not (>= 0 and <= 1) ? "The restitution goes from 0 to 1."
        : Shape == BodyShape.TriangleMesh && IsTrigger ? "A triangle mesh cannot be a trigger."
        : Decomposition?.Problem;
}

public enum DecompositionQuality
{
    /// <summary>32 voxels along the longest side: for rough props and previews.</summary>
    Fast,
    /// <summary>64 voxels along the longest side.</summary>
    Balanced,
    /// <summary>128 voxels along the longest side and more cuts tried: for thin walls and small gaps.</summary>
    Detailed,
}

/// <summary>How <see cref="Physics.ConvexDecomposition"/> splits a mesh into convex hulls.</summary>
public sealed record ConvexDecompositionSettings
{
    public DecompositionQuality Quality { get; init; } = DecompositionQuality.Balanced;
    /// <summary>The most hulls, 1 to 128. A simple mesh takes fewer; each one costs time in the simulation.</summary>
    public int MaxHulls { get; init; } = 16;
    /// <summary>The most vertices of one hull, 4 to 255.</summary>
    public int MaxVertices { get; init; } = 32;
    /// <summary>Voxels along the longest side of the mesh, 8 to 256, in place of what the quality chooses; 0 leaves it.</summary>
    public int Resolution { get; init; }

    internal string? Problem => !Enum.IsDefined(Quality) ? "Unknown decomposition quality."
        : MaxHulls is < 1 or > 128 ? "The most hulls goes from 1 to 128."
        : MaxVertices is < 4 or > 255 ? "The most vertices goes from 4 to 255."
        : Resolution is not (0 or >= 8 and <= 256) ? "The resolution goes from 8 to 256, or is 0 to follow the quality."
        : null;
}
