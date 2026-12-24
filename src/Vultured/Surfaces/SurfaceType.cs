using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>Sounds that stand for one thing, such as a step on gravel. Each time one of them plays, with a volume and a pitch from the ranges.</summary>
public sealed record SurfaceSoundSet
{
    /// <summary>Asset keys of the sounds. Mono files are heard from where they happen.</summary>
    public string[] Clips { get; init; } = [];
    public float MinVolume { get; init; } = 0.8f;
    public float MaxVolume { get; init; } = 1;
    public float MinPitch { get; init; } = 0.94f;
    public float MaxPitch { get; init; } = 1.06f;
    /// <summary>The mixer bus the sounds play on.</summary>
    public string Bus { get; init; } = AudioMixer.SfxBus;
    /// <summary>Metres up to which the sound keeps its volume.</summary>
    public float ReferenceDistance { get; init; } = 2;

    [JsonIgnore]
    public bool IsEmpty => Clips.Length == 0;

    internal void Validate(string name)
    {
        if (Clips is null || Clips.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException($"{name} cannot hold an empty clip.");
        if (string.IsNullOrWhiteSpace(Bus)) throw new ArgumentException($"{name} need a mixer bus.");
        if (!(MinVolume >= 0) || !(MaxVolume >= MinVolume) || !float.IsFinite(MaxVolume)) throw new ArgumentException($"The volume range of {Lower(name)} goes from 0 up, the lower value first.");
        if (!(MinPitch > 0) || !(MaxPitch >= MinPitch) || !float.IsFinite(MaxPitch)) throw new ArgumentException($"The pitch range of {Lower(name)} must be positive, the lower value first.");
        if (!(ReferenceDistance > 0) || !float.IsFinite(ReferenceDistance)) throw new ArgumentException($"The reference distance of {Lower(name)} must be positive.");
    }

    private static string Lower(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}

/// <summary>The mark something leaves where it hits a surface.</summary>
public sealed record SurfaceDecal
{
    /// <summary>Asset key of the image. Without this and <see cref="NormalTexture"/> there is no mark.</summary>
    public string? AlbedoTexture { get; init; }
    public string? NormalTexture { get; init; }
    /// <summary>Metres: width, height and how deep it reaches into the surface.</summary>
    public Vector3 Size { get; init; } = new(0.3f, 0.3f, 0.2f);
    public Vector4 Tint { get; init; } = Vector4.One;
    /// <summary>Seconds before it goes. The oldest go sooner when the scene's decal budget is full.</summary>
    public float Lifetime { get; init; } = 20;

    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrEmpty(AlbedoTexture) && string.IsNullOrEmpty(NormalTexture);

    internal void Validate()
    {
        if (!DecalProjection.ValidSize(Size)) throw new ArgumentException("The size of the decal must be positive.");
        if (!(Lifetime > 0) || !float.IsFinite(Lifetime)) throw new ArgumentException("The lifetime of the decal must be positive.");
        if (!float.IsFinite(Tint.LengthSquared())) throw new ArgumentException("The tint of the decal must be finite.");
    }
}

/// <summary>
/// What something is made of: how it grips and bounces, how it sounds, and what flies off it. Bodies, 2D colliders,
/// physics materials, tiles and terrain layers name one. Saved as a <c>.surfacetype</c> asset; a script can also make one
/// with <see cref="SurfaceTypes.Register"/>.
/// </summary>
public sealed record SurfaceType
{
    public const string Extension = ".surfacetype";

    /// <summary>The asset key or registered name it was found by.</summary>
    [JsonIgnore]
    public string Key { get; internal init; } = "";
    /// <summary>A word for scripts, such as <c>slippery</c>.</summary>
    public string Tag { get; init; } = "";
    /// <summary>A colour for scripts and particles, and for the asset's icon in the editor.</summary>
    public Vector4 Tint { get; init; } = Vector4.One;
    /// <summary>Replaces the friction of what names the surface. Null keeps it.</summary>
    public float? Friction { get; init; }
    /// <summary>Replaces the bounce, 0 to 1, of what names the surface. Null keeps it.</summary>
    public float? Bounce { get; init; }
    public SurfaceSoundSet Footsteps { get; init; } = new();
    public SurfaceSoundSet Impacts { get; init; } = new();
    /// <summary>Loops while something slides over the surface.</summary>
    public SurfaceSoundSet Slides { get; init; } = new();
    /// <summary>Plays when a Breakable of the surface breaks.</summary>
    public SurfaceSoundSet Breaks { get; init; } = new();
    /// <summary>A prefab that appears where something hits the surface, with its Y axis along the normal; usually particles.</summary>
    public string? ImpactPrefab { get; init; }
    /// <summary>A prefab that appears where a Breakable of the surface breaks, with its Y axis against the hit; usually dust or splinters.</summary>
    public string? BreakPrefab { get; init; }
    /// <summary>A prefab that appears under each step.</summary>
    public string? FootstepPrefab { get; init; }
    /// <summary>Seconds before a prefab of this surface goes back to its pool.</summary>
    public float PrefabLifetime { get; init; } = 2;
    public SurfaceDecal? ImpactDecal { get; init; }
    /// <summary>How soft the ground is under feet, wheels and bodies, with <see cref="Scene.GroundMarks"/>. Null is hard: it takes no marks.</summary>
    public SurfaceMarks? Marks { get; init; }

    /// <exception cref="InvalidDataException">The text is not a surface type.</exception>
    public static SurfaceType Parse(string json)
    {
        try
        {
            var type = JsonSerializer.Deserialize(json, SurfaceTypeJson.Default.SurfaceType) ?? throw new InvalidDataException("The surface type is empty.");
            type.Validate();
            return type;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"The surface type cannot be read. {error.Message}", error);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, SurfaceTypeJson.Default.SurfaceType);

    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public void Validate()
    {
        if (Friction is { } friction && !(friction >= 0 && float.IsFinite(friction))) throw new ArgumentException("Friction cannot be negative.");
        if (Bounce is { } bounce && !(bounce is >= 0 and <= 1)) throw new ArgumentException("Bounce goes from 0 to 1.");
        if (!float.IsFinite(Tint.LengthSquared())) throw new ArgumentException("The tint must be finite.");
        if (!(PrefabLifetime > 0) || !float.IsFinite(PrefabLifetime)) throw new ArgumentException("The lifetime of the prefabs must be positive.");
        if (Tag is null || Footsteps is null || Impacts is null || Slides is null || Breaks is null) throw new ArgumentException("The tag and the sound sets cannot be null.");
        Footsteps.Validate("Footsteps");
        Impacts.Validate("Impacts");
        Slides.Validate("Slides");
        Breaks.Validate("Breaks");
        ImpactDecal?.Validate();
        Marks?.Validate();
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true, WriteIndented = true, IncludeFields = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SurfaceType))]
internal sealed partial class SurfaceTypeJson : JsonSerializerContext;
