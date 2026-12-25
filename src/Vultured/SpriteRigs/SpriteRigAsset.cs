using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>A bone of a <see cref="SpriteRigAsset"/>, at rest in the space of the bone above it. It points along its own +X.</summary>
public sealed record RigBone2D
{
    public required string Name { get; init; }
    /// <summary>The bone it hangs from, or null for one at the top.</summary>
    public string? Parent { get; init; }
    /// <summary>In world units, measured by the parent's axes.</summary>
    public Vector2 Position { get; init; }
    /// <summary>Degrees, counterclockwise.</summary>
    public float Rotation { get; init; }
    public Vector2 Scale { get; init; } = Vector2.One;
    /// <summary>How far the bone reaches along its +X. Automatic weights and the editor use it; the game does not.</summary>
    public float Length { get; init; }
}

/// <summary>How much one bone moves each vertex of a <see cref="RigMesh2D"/>.</summary>
public sealed record RigWeights2D
{
    public required string Bone { get; init; }
    /// <summary>One value per vertex. The values of a vertex need not add up to 1.</summary>
    public required float[] Values { get; init; }
}

/// <summary>Triangles that cover the visible part of an image, and the bones that bend them.</summary>
public sealed record RigMesh2D
{
    /// <summary>The most vertices one mesh holds.</summary>
    public const int MaxVertices = 4096;

    /// <summary>In pixels from the lower left corner of the region.</summary>
    public required Vector2[] Vertices { get; init; }
    /// <summary>Three vertex numbers per triangle.</summary>
    public required int[] Triangles { get; init; }
    /// <summary>A vertex uses its four largest weights. One without any follows the bone of the part.</summary>
    public RigWeights2D[] Weights { get; init; } = [];
}

/// <summary>An image a part can show, and where it sits on the part's bone.</summary>
public sealed record RigSprite2D
{
    /// <summary>What clips and scripts call it. Null uses <see cref="Region"/>.</summary>
    public string? Name { get; init; }
    /// <summary>A region of the rig's texture. Null shows the whole texture.</summary>
    public string? Region { get; init; }
    /// <summary>Where the pivot of the region is, in the space of the bone.</summary>
    public Vector2 Position { get; init; }
    /// <summary>Degrees, counterclockwise.</summary>
    public float Rotation { get; init; }
    public Vector2 Scale { get; init; } = Vector2.One;
    /// <summary>Null draws the rectangle of the region, stiff on its bone.</summary>
    public RigMesh2D? Mesh { get; init; }

    [JsonIgnore] public string Key => Name ?? Region ?? "";
}

/// <summary>A piece of the character: a place on a bone that shows one of its sprites at a time.</summary>
public sealed record RigPart2D
{
    public required string Name { get; init; }
    public required string Bone { get; init; }
    /// <summary>The sprite shown at rest, one of <see cref="Sprites"/> or a region of the texture. Null shows none.</summary>
    public string? Sprite { get; init; }
    /// <summary>Parts with a higher order are in front; equal ones follow the list. Null is the place in the list, from 0.</summary>
    public int? Order { get; init; }
    public RigSprite2D[] Sprites { get; init; } = [];
}

/// <summary>How a bone track goes from one key to the next.</summary>
public enum RigEase2D { Linear, Step, Smooth }

/// <summary>An angle at a moment: degrees, counterclockwise. A step of more than half a turn goes the long way round.</summary>
public readonly record struct RigAngleKey2D(float Time, float Angle);
/// <summary>A position or a scale at a moment.</summary>
public readonly record struct RigVectorKey2D(float Time, float X, float Y);
/// <summary>The sprite a part shows from a moment on. A null or empty name shows none.</summary>
public readonly record struct RigSpriteKey2D(float Time, string? Sprite);
/// <summary>The order of a part from a moment on, on the scale of <see cref="RigPart2D.Order"/>.</summary>
public readonly record struct RigOrderKey2D(float Time, int Order);

/// <summary>What a clip does to one bone. Each value takes the place of the bone's own.</summary>
public sealed record RigBoneTrack2D
{
    public required string Bone { get; init; }
    public RigEase2D Ease { get; init; }
    public RigAngleKey2D[] Rotation { get; init; } = [];
    public RigVectorKey2D[] Position { get; init; } = [];
    public RigVectorKey2D[] Scale { get; init; } = [];
}

/// <summary>What a clip does to one part. The values change at once: sprites and orders do not blend.</summary>
public sealed record RigPartTrack2D
{
    public required string Part { get; init; }
    public RigSpriteKey2D[] Sprites { get; init; } = [];
    public RigOrderKey2D[] Order { get; init; } = [];
}

/// <summary>An animation of a rig, in seconds. The Animator plays it as an <see cref="AnimationClip"/>.</summary>
public sealed record RigClip2D
{
    public required string Name { get; init; }
    public bool Loop { get; init; } = true;
    /// <summary>Seconds the clip lasts. Null ends it at the last key.</summary>
    public float? Duration { get; init; }
    public RigBoneTrack2D[] Bones { get; init; } = [];
    public RigPartTrack2D[] Parts { get; init; } = [];
    public AnimationMarker[] Events { get; init; } = [];

    /// <summary>The time of the last key, event or the set <see cref="Duration"/>, whichever is later.</summary>
    [JsonIgnore]
    public float Length => Keys().Concat(Events.Select(marker => marker.Time)).Append(Duration ?? 0).Max();

    private IEnumerable<float> Keys() => Bones.SelectMany(track => track.Rotation.Select(key => key.Time)
            .Concat(track.Position.Select(key => key.Time)).Concat(track.Scale.Select(key => key.Time)))
        .Concat(Parts.SelectMany(track => track.Sprites.Select(key => key.Time).Concat(track.Order.Select(key => key.Time))));
}

/// <summary>
/// A character of several sprites on one set of 2D bones, with its clips. Saved as a <c>.rig2d</c> asset that the Sprite rig
/// component names; a script can also make one, or change one with <c>with</c>, and give it to <see cref="SpriteRig.Rig"/>.
/// </summary>
public sealed record SpriteRigAsset
{
    public const string Extension = ".rig2d";
    public const int MaxBones = 256, MaxParts = 256;

    /// <summary>The image or atlas of the parts, relative to Assets.</summary>
    public string? Texture { get; init; }
    /// <summary>Tangent-space normal map with the same layout as the texture, for a lit rig.</summary>
    public string? NormalMap { get; init; }
    /// <summary>Colours of the emission, with the same layout as the texture. Null uses the texture's own.</summary>
    public string? EmissionMap { get; init; }
    /// <summary>Texture pixels that make one world unit.</summary>
    public float PixelsPerUnit { get; init; } = SpriteSettings.DefaultPixelsPerUnit;
    public RigBone2D[] Bones { get; init; } = [];
    /// <summary>From back to front, where <see cref="RigPart2D.Order"/> does not say otherwise.</summary>
    public RigPart2D[] Parts { get; init; } = [];
    public RigClip2D[] Clips { get; init; } = [];

    /// <exception cref="InvalidDataException">The text is not a rig.</exception>
    public static SpriteRigAsset Parse(string json)
    {
        try
        {
            var rig = JsonSerializer.Deserialize(json, SpriteRigJson.Default.SpriteRigAsset) ?? throw new InvalidDataException("The sprite rig is empty.");
            rig.Validate();
            return rig;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"The sprite rig cannot be read. {error.Message}", error);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, SpriteRigJson.Default.SpriteRigAsset);

    /// <summary>Reads each rig once, so that a crowd shares it.</summary>
    internal static Func<string, SpriteRigAsset> Cached(Func<string, Stream> open)
    {
        var loaded = new Dictionary<string, SpriteRigAsset>(StringComparer.Ordinal);
        return key =>
        {
            if (loaded.TryGetValue(key, out var rig)) return rig;
            using var reader = new StreamReader(open(key));
            return loaded[key] = Parse(reader.ReadToEnd());
        };
    }

    public RigBone2D? FindBone(string name) => Bones.FirstOrDefault(bone => bone.Name == name);
    public RigPart2D? FindPart(string name) => Parts.FirstOrDefault(part => part.Name == name);
    public RigClip2D? FindClip(string name) => Clips.FirstOrDefault(clip => clip.Name == name);

    /// <summary>The numbers of the bones, each after the one above it.</summary>
    internal int[] BoneOrder()
    {
        var index = Enumerable.Range(0, Bones.Length).ToDictionary(bone => Bones[bone].Name, StringComparer.Ordinal);
        return [.. Enumerable.Range(0, Bones.Length).OrderBy(bone =>
        {
            var depth = 0;
            for (var parent = Bones[bone].Parent; parent is not null; parent = Bones[index[parent]].Parent) depth++;
            return depth;
        })];
    }

    /// <summary>Where each bone is at rest, in the space of the rig.</summary>
    internal Matrix3x2[] RestPose()
    {
        var index = Enumerable.Range(0, Bones.Length).ToDictionary(bone => Bones[bone].Name, StringComparer.Ordinal);
        var rest = new Matrix3x2[Bones.Length];
        foreach (var bone in BoneOrder())
            rest[bone] = Place(Bones[bone].Position, Bones[bone].Rotation, Bones[bone].Scale)
                * (Bones[bone].Parent is { } parent ? rest[index[parent]] : Matrix3x2.Identity);
        return rest;
    }

    internal static Matrix3x2 Place(Vector2 position, float degrees, Vector2 scale) =>
        Matrix3x2.CreateScale(scale) * Matrix3x2.CreateRotation(degrees * (MathF.PI / 180)) * Matrix3x2.CreateTranslation(position);

    /// <exception cref="ArgumentException">A name is missing, unknown or used twice, a bone hangs from itself, or a value is out of range.</exception>
    public void Validate()
    {
        if (Bones is null || Parts is null || Clips is null) throw new ArgumentException("The bones, parts and clips cannot be null.");
        if (!(PixelsPerUnit > 0) || !float.IsFinite(PixelsPerUnit)) throw new ArgumentException("Pixels per unit must be positive.");
        if (Bones.Length is 0 or > MaxBones) throw new ArgumentException($"A sprite rig needs 1 to {MaxBones} bones.");
        if (Parts.Length > MaxParts) throw new ArgumentException($"A sprite rig has at most {MaxParts} parts.");
        Distinct("bone", Bones.Select(bone => bone?.Name));
        Distinct("part", Parts.Select(part => part?.Name));
        Distinct("clip", Clips.Select(clip => clip?.Name));
        var bones = Bones.ToDictionary(bone => bone.Name, StringComparer.Ordinal);
        foreach (var bone in Bones)
        {
            if (bone.Parent is { } parent && !bones.ContainsKey(parent)) throw new ArgumentException($"Bone '{bone.Name}' hangs from '{parent}', which is not a bone.");
            Finite($"Bone '{bone.Name}'", bone.Position.X, bone.Position.Y, bone.Rotation, bone.Scale.X, bone.Scale.Y, bone.Length);
            if (bone.Scale.X * bone.Scale.Y == 0) throw new ArgumentException($"Bone '{bone.Name}' has a scale of zero.");
            if (bone.Length < 0) throw new ArgumentException($"The length of bone '{bone.Name}' cannot be negative.");
            var steps = 0;
            for (var above = bone.Parent; above is not null; above = bones[above].Parent)
                if (++steps > Bones.Length) throw new ArgumentException($"Bone '{bone.Name}' hangs from itself.");
        }
        foreach (var part in Parts)
        {
            if (part.Bone is null || !bones.ContainsKey(part.Bone)) throw new ArgumentException($"Part '{part.Name}' is on '{part.Bone}', which is not a bone.");
            if (part.Sprites is null) throw new ArgumentException($"The sprites of part '{part.Name}' cannot be null.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sprite in part.Sprites)
            {
                if (sprite is null || !names.Add(sprite.Key)) throw new ArgumentException($"Two sprites of part '{part.Name}' are called '{sprite?.Key}'.");
                Finite($"Sprite '{sprite.Key}' of part '{part.Name}'", sprite.Position.X, sprite.Position.Y, sprite.Rotation, sprite.Scale.X, sprite.Scale.Y);
                if (sprite.Mesh is { } mesh) Check(mesh, $"the mesh of sprite '{sprite.Key}' of part '{part.Name}'");
            }
        }
        foreach (var clip in Clips) CheckClip(clip);

        void Check(RigMesh2D mesh, string name)
        {
            if (mesh.Vertices is not { Length: >= 3 and <= RigMesh2D.MaxVertices } || mesh.Triangles is not { Length: >= 3 } || mesh.Triangles.Length % 3 != 0 || mesh.Weights is null)
                throw new ArgumentException($"There are 3 to {RigMesh2D.MaxVertices} vertices and whole triangles in a mesh, and not in {name}.");
            foreach (var vertex in mesh.Vertices) Finite(name, vertex.X, vertex.Y);
            foreach (var index in mesh.Triangles)
                if ((uint)index >= (uint)mesh.Vertices.Length) throw new ArgumentException($"A triangle in {name} names vertex {index}, which is not there.");
            Distinct($"bone of the weights in {name}", mesh.Weights.Select(weights => weights?.Bone));
            foreach (var weights in mesh.Weights)
            {
                if (!bones.ContainsKey(weights.Bone)) throw new ArgumentException($"The weights in {name} name '{weights.Bone}', which is not a bone.");
                if (weights.Values?.Length != mesh.Vertices.Length) throw new ArgumentException($"Bone '{weights.Bone}' needs one weight per vertex in {name}.");
                foreach (var value in weights.Values)
                    if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentException($"A weight of bone '{weights.Bone}' in {name} is negative.");
            }
        }

        void CheckClip(RigClip2D clip)
        {
            var name = $"clip '{clip.Name}'";
            if (clip.Bones is null || clip.Parts is null || clip.Events is null) throw new ArgumentException($"The tracks of {name} cannot be null.");
            if (clip.Duration is { } duration && !(duration >= 0 && float.IsFinite(duration))) throw new ArgumentException($"The duration of {name} cannot be negative.");
            Distinct($"bone track of {name}", clip.Bones.Select(track => track?.Bone));
            Distinct($"part track of {name}", clip.Parts.Select(track => track?.Part));
            foreach (var track in clip.Bones)
            {
                if (!bones.ContainsKey(track.Bone)) throw new ArgumentException($"The {name} moves '{track.Bone}', which is not a bone.");
                if (!Enum.IsDefined(track.Ease) || track.Rotation is null || track.Position is null || track.Scale is null) throw new ArgumentException($"The track of bone '{track.Bone}' in {name} is not valid.");
                Rising(track.Rotation.Select(key => key.Time), track.Bone);
                Rising(track.Position.Select(key => key.Time), track.Bone);
                Rising(track.Scale.Select(key => key.Time), track.Bone);
                foreach (var key in track.Rotation) Finite($"The rotation of '{track.Bone}' in {name}", key.Angle);
                foreach (var key in track.Position.Concat(track.Scale)) Finite($"The track of '{track.Bone}' in {name}", key.X, key.Y);
            }
            foreach (var track in clip.Parts)
            {
                if (FindPart(track.Part) is null) throw new ArgumentException($"The {name} changes '{track.Part}', which is not a part.");
                if (track.Sprites is null || track.Order is null) throw new ArgumentException($"The track of part '{track.Part}' in {name} is not valid.");
                Rising(track.Sprites.Select(key => key.Time), track.Part);
                Rising(track.Order.Select(key => key.Time), track.Part);
            }
            foreach (var marker in clip.Events)
                if (string.IsNullOrWhiteSpace(marker?.Name) || !(marker.Time >= 0 && float.IsFinite(marker.Time))) throw new ArgumentException($"An event of {name} needs a name and a time.");

            void Rising(IEnumerable<float> times, string track)
            {
                var last = -1f;
                foreach (var time in times)
                {
                    if (!(time >= 0 && time > last) || !float.IsFinite(time)) throw new ArgumentException($"The keys of '{track}' in {name} must follow each other in time, from 0.");
                    last = time;
                }
            }
        }

        static void Finite(string what, params ReadOnlySpan<float> values)
        {
            foreach (var value in values)
                if (!float.IsFinite(value)) throw new ArgumentException($"{what} has a value that is not a number.");
        }

        static void Distinct(string kind, IEnumerable<string?> names)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in names)
                if (string.IsNullOrWhiteSpace(name) || !seen.Add(name)) throw new ArgumentException($"Each {kind} needs a name of its own; '{name}' does not work.");
        }
    }
}

/// <summary>Vectors as <c>[x, y]</c>, so that a mesh stays readable. An object with x and y is read too.</summary>
internal sealed class RigVectorConverter : JsonConverter<Vector2>
{
    public override Vector2 Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var value = Vector2.Zero;
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            var count = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (count == 2) throw new JsonException("A vector has two numbers.");
                value[count++] = reader.GetSingle();
            }
            return count == 2 ? value : throw new JsonException("A vector has two numbers.");
        }
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Write a vector as [x, y].");
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var axis = reader.GetString();
            reader.Read();
            if (string.Equals(axis, "x", StringComparison.OrdinalIgnoreCase)) value.X = reader.GetSingle();
            else if (string.Equals(axis, "y", StringComparison.OrdinalIgnoreCase)) value.Y = reader.GetSingle();
            else throw new JsonException($"A vector has no '{axis}'.");
        }
        return value;
    }

    public override void Write(Utf8JsonWriter writer, Vector2 value, JsonSerializerOptions options) =>
        writer.WriteRawValue(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[{value.X:R}, {value.Y:R}]"));
}

/// <summary>Weights and triangles on one line each.</summary>
internal sealed class RigFloatsConverter : JsonConverter<float[]>
{
    public override float[] Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Expected a list of numbers.");
        var values = new List<float>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) values.Add(reader.GetSingle());
        return [.. values];
    }

    public override void Write(Utf8JsonWriter writer, float[] value, JsonSerializerOptions options) =>
        writer.WriteRawValue("[" + string.Join(", ", value.Select(each => each.ToString("R", System.Globalization.CultureInfo.InvariantCulture))) + "]");
}

/// <summary>As <see cref="RigFloatsConverter"/>, for whole numbers.</summary>
internal sealed class RigIntegersConverter : JsonConverter<int[]>
{
    public override int[] Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Expected a list of numbers.");
        var values = new List<int>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) values.Add(reader.GetInt32());
        return [.. values];
    }

    public override void Write(Utf8JsonWriter writer, int[] value, JsonSerializerOptions options) => writer.WriteRawValue("[" + string.Join(", ", value) + "]");
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true, WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    Converters = [typeof(RigVectorConverter), typeof(RigFloatsConverter), typeof(RigIntegersConverter)])]
[JsonSerializable(typeof(SpriteRigAsset))]
internal sealed partial class SpriteRigJson : JsonSerializerContext;
