using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>The bones that every person has, whatever a model calls its own. Left and right are the character's.</summary>
public enum HumanoidBone
{
    Hips, Spine, Chest, UpperChest, Neck, Head,
    LeftShoulder, LeftUpperArm, LeftLowerArm, LeftHand,
    RightShoulder, RightUpperArm, RightLowerArm, RightHand,
    LeftUpperLeg, LeftLowerLeg, LeftFoot, LeftToes,
    RightUpperLeg, RightLowerLeg, RightFoot, RightToes,
    LeftThumb1, LeftThumb2, LeftThumb3, LeftIndex1, LeftIndex2, LeftIndex3, LeftMiddle1, LeftMiddle2, LeftMiddle3,
    LeftRing1, LeftRing2, LeftRing3, LeftLittle1, LeftLittle2, LeftLittle3,
    RightThumb1, RightThumb2, RightThumb3, RightIndex1, RightIndex2, RightIndex3, RightMiddle1, RightMiddle2, RightMiddle3,
    RightRing1, RightRing2, RightRing3, RightLittle1, RightLittle2, RightLittle3,
}

/// <summary>The bone of a model that is one of a person.</summary>
public sealed record HumanoidBoneMap
{
    public HumanoidBone Part { get; init; }
    /// <summary>The bone of the model, by name.</summary>
    public string Bone { get; init; } = "";
    /// <summary>How the bone is turned, relative to the one above it, in the reference pose. Null is as the model is at rest.</summary>
    public Quaternion? Rotation { get; init; }
}

/// <summary>
/// Says which bones of a model are those of a person, and how they are turned when the character stands with its arms out to
/// the sides (the reference pose). Clips move from one character to another through it. The editor keeps one in an
/// <c>.avatar</c> asset that the import settings of a model name; <see cref="Create"/> makes one from the names of the bones.
/// </summary>
public sealed record HumanoidAvatar
{
    public const string Extension = ".avatar";

    /// <summary>The bones without which a character does not count as humanoid. Hands and feet are better there, and not required.</summary>
    public static IReadOnlyList<HumanoidBone> Required { get; } = Array.AsReadOnly(
    [
        HumanoidBone.Hips, HumanoidBone.Spine, HumanoidBone.Head,
        HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm,
        HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg,
    ]);

    /// <summary>The model whose bones the editor offers and checks. The game does not read it.</summary>
    public string? Model { get; init; }
    /// <summary>The way the character looks, in the space of the model.</summary>
    public Vector3 Forward { get; init; } = Vector3.UnitZ;
    /// <summary>
    /// Bends the legs of a clip made for another character so that its feet go where the other's go, by the length of the
    /// legs, and a planted foot does not slide.
    /// </summary>
    public bool PlantFeet { get; init; } = true;
    public HumanoidBoneMap[] Bones { get; init; } = [];

    /// <summary>
    /// The avatar of <paramref name="model"/>, in a T-pose. It reads the names that the ragdoll wizard knows, and which bone
    /// carries which. A part it does not find is left out; <see cref="Missing"/> lists the ones that matter.
    /// </summary>
    /// <param name="bones">Corrections of what it finds. Null or an empty name leaves the part out.</param>
    /// <exception cref="ArgumentException">The model has no such bone or two with that name, or a bone is two parts.</exception>
    public static HumanoidAvatar Create(ImportedModel model, IReadOnlyDictionary<HumanoidBone, string?>? bones = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var rig = new AnimationRig(model);
        var (found, forward) = HumanoidMapping.Find(model, rig);
        var named = found.ToDictionary(entry => entry.Key, entry => rig.Names[entry.Value]);
        foreach (var (part, bone) in bones ?? new Dictionary<HumanoidBone, string?>())
        {
            if (!Enum.IsDefined(part)) throw new ArgumentException("Give the bone of a known part.", nameof(bones));
            // A corrected bone leaves the part it was taken for.
            foreach (var other in named.Where(entry => entry.Value == bone).Select(static entry => entry.Key).ToArray()) named.Remove(other);
            if (string.IsNullOrEmpty(bone)) named.Remove(part);
            else named[part] = bone;
        }
        var avatar = new HumanoidAvatar { Forward = forward, Bones = [.. named.OrderBy(static entry => entry.Key).Select(static entry => new HumanoidBoneMap { Part = entry.Key, Bone = entry.Value })] };
        return avatar.WithTPose(model);
    }

    /// <summary>The bone of the model that is <paramref name="part"/>, or null.</summary>
    public string? Find(HumanoidBone part) => Array.Find(Bones, bone => bone.Part == part)?.Bone;

    /// <summary>This avatar with another bone for a part, as the model has it at rest, or without the part for null.</summary>
    public HumanoidAvatar With(HumanoidBone part, string? bone)
    {
        var others = Bones.Where(other => other.Part != part);
        return this with { Bones = string.IsNullOrEmpty(bone) ? [.. others] : [.. others.Append(new() { Part = part, Bone = bone }).OrderBy(static other => other.Part)] };
    }

    /// <summary>This avatar with the reference pose made anew: the model at rest with its arms turned to the sides and its legs straight down.</summary>
    /// <exception cref="ArgumentException">The model has no bone that the avatar names, or two of that name.</exception>
    public HumanoidAvatar WithTPose(ImportedModel model) => HumanoidRig.TPose(model, WithRestPose());

    /// <summary>This avatar with the model at rest as its reference pose, for one that is made in a T-pose already.</summary>
    public HumanoidAvatar WithRestPose() => this with { Bones = [.. Bones.Select(static bone => bone with { Rotation = null })] };

    /// <summary>The bones of <see cref="Required"/> that it lacks.</summary>
    [JsonIgnore]
    public IReadOnlyList<HumanoidBone> Missing => [.. Required.Where(part => Find(part) is null)];

    /// <summary>How many degrees each upper and lower limb is off a T-pose in the reference pose.</summary>
    /// <exception cref="ArgumentException">The model has no bone that the avatar names, or two of that name.</exception>
    public IReadOnlyDictionary<HumanoidBone, float> CheckPose(ImportedModel model) => new HumanoidRig(model, this).OffTPose();

    /// <summary>What keeps clips from looking right on a character, in words. Empty when nothing does.</summary>
    /// <param name="model">The model to check the bones with, or null for the avatar alone.</param>
    public IReadOnlyList<string> Problems(ImportedModel? model)
    {
        var problems = new List<string>();
        if (Missing is { Count: > 0 } missing) problems.Add($"The avatar has no bone for {string.Join(", ", missing.Select(Label))}.");
        if (model is null) return problems;
        var names = model.Nodes.Select(static node => node.Name).ToArray();
        foreach (var bone in Bones)
            if (names.Count(name => name == bone.Bone) is not 1 and var count)
                problems.Add(count == 0 ? $"The model has no bone '{bone.Bone}' for {Label(bone.Part)}." : $"The model has {count} bones called '{bone.Bone}'.");
        if (problems.Count > 0 && Bones.Any(bone => names.Count(name => name == bone.Bone) != 1)) return problems;
        var rig = new HumanoidRig(model, this);
        if (rig.Crossed) problems.Add("The bones of the left side are on the right side of the character. Swap the sides, or turn the forward direction.");
        else if (rig.OffTPose() is { Count: > 0 } off && off.MaxBy(static entry => entry.Value) is { Value: > 15 } worst)
            problems.Add(FormattableString.Invariant($"The reference pose is no T-pose: {Label(worst.Key)} is {worst.Value:0} degrees off."));
        return problems;
    }

    /// <summary>"left upper arm" for <see cref="HumanoidBone.LeftUpperArm"/>.</summary>
    internal static string Label(HumanoidBone part) => string.Concat(part.ToString().Select((letter, index) =>
        index > 0 && !char.IsLower(letter) ? $" {char.ToLowerInvariant(letter)}" : char.ToLowerInvariant(letter).ToString()));

    /// <exception cref="ArgumentException">A value is out of range, or two entries share a bone or a part.</exception>
    public void Validate()
    {
        if (!(new Vector2(Forward.X, Forward.Z).LengthSquared() > 1e-8f) || !float.IsFinite(Forward.LengthSquared())) throw new ArgumentException("The forward direction of an avatar cannot be zero or straight up.");
        if (Bones is null) throw new ArgumentException("The bones of an avatar cannot be null.");
        var (names, parts) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<HumanoidBone>());
        foreach (var bone in Bones)
        {
            if (bone is null || string.IsNullOrWhiteSpace(bone.Bone) || !Enum.IsDefined(bone.Part)) throw new ArgumentException("Each entry of an avatar needs a known part and the name of a bone.");
            if (!parts.Add(bone.Part)) throw new ArgumentException($"Two bones are the {Label(bone.Part)}.");
            if (!names.Add(bone.Bone)) throw new ArgumentException($"The bone '{bone.Bone}' cannot be two parts.");
            if (bone.Rotation is { } turn && !(MathF.Abs(turn.Length() - 1) < 0.01f)) throw new ArgumentException($"The reference pose of '{bone.Bone}' must be a rotation.");
        }
    }

    /// <exception cref="InvalidDataException">The text is not an avatar, or a value is out of range.</exception>
    public static HumanoidAvatar Parse(string json)
    {
        try
        {
            var avatar = JsonSerializer.Deserialize(json, HumanoidJson.Default.HumanoidAvatar) ?? throw new InvalidDataException("The avatar is empty.");
            avatar.Validate();
            return avatar;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"The avatar cannot be read. {error.Message}", error);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, HumanoidJson.Default.HumanoidAvatar);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true, WriteIndented = true, IncludeFields = true,
    IgnoreReadOnlyProperties = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HumanoidAvatar))]
internal sealed partial class HumanoidJson : JsonSerializerContext;
