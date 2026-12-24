using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vultured.Physics;

namespace Vultured;

/// <summary>The parts of a body that a ragdoll knows the joints of.</summary>
public enum RagdollPart
{
    /// <summary>Any other bone, such as a tail: it bends the same way to every side.</summary>
    Other,
    Pelvis, Spine, Chest, Neck, Head,
    LeftUpperArm, LeftLowerArm, LeftHand, RightUpperArm, RightLowerArm, RightHand,
    LeftUpperLeg, LeftLowerLeg, LeftFoot, RightUpperLeg, RightLowerLeg, RightFoot,
}

public enum RagdollShape
{
    /// <summary>A rounded bar along its own Y axis.</summary>
    Capsule,
    Box,
}

/// <summary>
/// How far a bone turns against the one that carries it. The bone twists about <see cref="Axis"/> and swings about the two
/// axes across it. Angles are degrees and count from <see cref="Center"/>.
/// </summary>
public sealed record RagdollJoint
{
    /// <summary>What the bone twists about, along its own axes: the length of a thigh, or the hinge of a knee.</summary>
    public Vector3 Axis { get; init; } = Vector3.UnitY;
    /// <summary>What <see cref="SwingY"/> turns about. The part across <see cref="Axis"/> counts.</summary>
    public Vector3 SwingAxis { get; init; } = Vector3.UnitX;
    /// <summary>The turn of the bone, from the model at rest, to the middle of its reach.</summary>
    public Quaternion Center { get; init; } = Quaternion.Identity;
    public float TwistMin { get; init; } = -25;
    public float TwistMax { get; init; } = 25;
    /// <summary>The farthest swing about <see cref="SwingAxis"/> to either side.</summary>
    public float SwingY { get; init; } = 35;
    /// <summary>The farthest swing about the axis across the other two.</summary>
    public float SwingZ { get; init; } = 35;

    /// <summary>The frame of the joint along the bone's axes: X is the twist and Y the first swing.</summary>
    internal Quaternion Frame
    {
        get
        {
            var x = Vector3.Normalize(Axis);
            var y = SwingAxis - Vector3.Dot(SwingAxis, x) * x;
            y = Vector3.Normalize(y.LengthSquared() > 1e-8f ? y : Vector3.Cross(x, MathF.Abs(x.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            var z = Vector3.Cross(x, y);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
        }
    }

    internal string? Problem =>
        !(Axis.LengthSquared() > 1e-8f) || !float.IsFinite(Axis.LengthSquared()) || !float.IsFinite(SwingAxis.LengthSquared()) ? "The joint axis cannot be zero."
        : !(MathF.Abs(Center.Length() - 1) < 0.01f) ? "The middle of the joint must be a rotation."
        : !(TwistMin >= -180 && TwistMax <= 180 && TwistMin < TwistMax) ? "The twist goes from a smaller to a larger angle within -180 and 180 degrees."
        : !(SwingY is >= 1 and < 180 && SwingZ is >= 1 and < 180) ? "The swings go from 1 to 179 degrees."
        : null;
}

/// <summary>
/// One body of a ragdoll. Lengths are metres of the model at scale 1 and follow the axes of the bone, as those of a
/// <see cref="HitboxSettings"/> do.
/// </summary>
public sealed record RagdollBone
{
    /// <summary>The bone of the model, by name.</summary>
    public string Bone { get; init; } = "";
    public RagdollPart Part { get; init; }
    public RagdollShape Shape { get; init; }
    public Vector3 BoxSize { get; init; } = new(0.2f);
    public float Radius { get; init; } = 0.08f;
    /// <summary>The height of a capsule with its round ends.</summary>
    public float Height { get; init; } = 0.4f;
    /// <summary>The centre of the shape, from the bone.</summary>
    public Vector3 Offset { get; init; }
    public Quaternion OffsetRotation { get; init; } = Quaternion.Identity;
    /// <summary>Kilograms at scale 1. A character twice as large weighs eight times as much.</summary>
    public float Mass { get; init; } = 1;
    /// <summary>What holds the bone to the nearest one above it in the ragdoll. The topmost bone has none.</summary>
    public RagdollJoint? Joint { get; init; }

    internal ColliderSettings Collider => new()
    {
        Name = Bone, Shape = Shape == RagdollShape.Box ? BodyShape.Box : BodyShape.Capsule,
        BoxSize = BoxSize, Radius = Radius, Height = Height, Offset = Offset, OffsetRotation = OffsetRotation,
    };

    /// <summary>These settings with the shape, size and place of <paramref name="collider"/>.</summary>
    internal RagdollBone With(ColliderSettings collider) => this with
    {
        Shape = collider.Shape == BodyShape.Box ? RagdollShape.Box : RagdollShape.Capsule,
        BoxSize = collider.BoxSize, Radius = collider.Radius, Height = collider.Height, Offset = collider.Offset, OffsetRotation = collider.OffsetRotation,
    };

    /// <summary>The shape in the space of the bone.</summary>
    internal RoundedBox Rounded => Shape == RagdollShape.Box ? new(Offset, OffsetRotation, BoxSize / 2, 0)
        : new(Offset, OffsetRotation, new(0, MathF.Max(0, Height / 2 - Radius), 0), Radius);

    internal string? Problem => string.IsNullOrWhiteSpace(Bone) ? "Name the bone."
        : !Enum.IsDefined(Part) || !Enum.IsDefined(Shape) ? "Choose a known part, and a capsule or a box."
        : !(Mass > 0) || !float.IsFinite(Mass) ? "The mass must be above zero."
        : Collider.Problem ?? Joint?.Problem;
}

/// <summary>Two bones of a ragdoll that pass through each other.</summary>
public sealed record RagdollPair(string A, string B)
{
    internal bool Is(string a, string b) => A == a && B == b || A == b && B == a;
}

/// <summary>
/// What turns a skinned character into a ragdoll: a body for each of its main bones and the joints between them. The editor
/// keeps one in a <c>.ragdoll</c> asset; a script makes one with <see cref="RagdollFit.Create"/> or
/// <c>App.Ragdolls.Create</c>. Several characters of one model share it.
/// </summary>
public sealed record RagdollProfile
{
    public const string Extension = ".ragdoll";

    /// <summary>The name or asset key it was found by, or null.</summary>
    [JsonIgnore]
    public string? Key { get; init; }
    /// <summary>The way the character looks, in the space of the model. It tells whether it lies on its back.</summary>
    public Vector3 Forward { get; init; } = Vector3.UnitZ;
    /// <summary>Whether bones that no joint connects collide with each other, except the pairs in <see cref="Ignored"/>.</summary>
    public bool SelfCollision { get; init; } = true;
    public RagdollBone[] Bones { get; init; } = [];
    public RagdollPair[] Ignored { get; init; } = [];

    /// <summary>The body on the bone called <paramref name="name"/>, or null.</summary>
    public RagdollBone? Find(string name) => Array.Find(Bones, bone => bone.Bone == name);

    /// <summary>The body of a part, or null when the character has none.</summary>
    public RagdollBone? Find(RagdollPart part) => part == RagdollPart.Other ? null : Array.Find(Bones, bone => bone.Part == part);

    /// <summary>This profile with a body in place of the one on the same bone, or added.</summary>
    public RagdollProfile With(RagdollBone bone)
    {
        ArgumentNullException.ThrowIfNull(bone);
        var index = Array.FindIndex(Bones, other => other.Bone == bone.Bone);
        return this with { Bones = index < 0 ? [.. Bones, bone] : [.. Bones[..index], bone, .. Bones[(index + 1)..]] };
    }

    /// <summary>Whether two bones collide with each other, apart from those a joint connects.</summary>
    public bool Collides(string a, string b) => SelfCollision && !Array.Exists(Ignored, pair => pair.Is(a, b));

    /// <exception cref="ArgumentException">A value is out of range, or two bodies share a bone or a part.</exception>
    public void Validate()
    {
        if (!(Forward.LengthSquared() > 1e-8f) || !float.IsFinite(Forward.LengthSquared())) throw new ArgumentException("The forward direction of a ragdoll cannot be zero.");
        if (Bones is null || Ignored is null) throw new ArgumentException("The bones and the ignored pairs cannot be null.");
        if (Bones.Length is < 2 or > MaxBones) throw new ArgumentException($"A ragdoll has 2 to {MaxBones} bones.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var parts = new HashSet<RagdollPart>();
        foreach (var bone in Bones)
        {
            if (bone is null) throw new ArgumentException("A bone is missing.");
            if (bone.Problem is { } problem) throw new ArgumentException($"Ragdoll bone '{bone.Bone}': {problem}");
            if (!names.Add(bone.Bone)) throw new ArgumentException($"Two bodies sit on the bone '{bone.Bone}'.");
            if (bone.Part != RagdollPart.Other && !parts.Add(bone.Part)) throw new ArgumentException($"Two bones are the part {bone.Part}.");
        }
        if (Ignored.Any(pair => pair is null || pair.A is null || pair.B is null)) throw new ArgumentException("An ignored pair names two bones.");
    }

    /// <summary>One bit for each bone in the collision filter, with one left for the character's capsule.</summary>
    internal const int MaxBones = 31;

    /// <exception cref="InvalidDataException">The text is not a ragdoll, or a value is out of range.</exception>
    public static RagdollProfile Parse(string json)
    {
        try
        {
            var profile = JsonSerializer.Deserialize(json, RagdollJson.Default.RagdollProfile) ?? throw new InvalidDataException("The ragdoll is empty.");
            profile.Validate();
            return profile;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"The ragdoll cannot be read. {error.Message}", error);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, RagdollJson.Default.RagdollProfile);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true, WriteIndented = true, IncludeFields = true,
    IgnoreReadOnlyProperties = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RagdollProfile))]
internal sealed partial class RagdollJson : JsonSerializerContext;
