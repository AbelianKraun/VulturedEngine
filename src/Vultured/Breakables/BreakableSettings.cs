using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>Sides of an object in the space of its node, whose pieces hold on to what the object stands on or hangs from.</summary>
[Flags]
public enum AnchorSides { None = 0, Bottom = 1, Top = 2, Left = 4, Right = 8, Front = 16, Back = 32 }

/// <summary>
/// The Breakable component: an object that a hit, an explosion or a script breaks into the pieces of its
/// <see cref="Fracture"/>. It is one body until then. The pieces that come off are bodies of their own; those that still hang
/// together stay together, and those an anchor holds stay where the node is. Scripts reach it with <c>App.GetBreakable(node)</c>.
/// </summary>
public sealed record BreakableSettings
{
    /// <summary>Asset key of the <c>.fracture</c> file, or a name given to <c>App.Breakables.Register</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fracture { get; init; }
    /// <summary>The material on the faces inside, as a key of a Mesh Renderer or <c>material:</c> and a name given to <c>App.Materials.Register</c>. Null uses the one outside.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InteriorMaterial { get; init; }

    /// <summary>The impulse in N·s that tears the piece it hits off. A 5 kg ball that stops from 10 m/s gives 50.</summary>
    public float Strength { get; init; } = 20;
    /// <summary>How much longer the bonds inside a chunk of the fracture hold than those between chunks.</summary>
    public float ChunkStrength { get; init; } = 4;
    /// <summary>Metres around a hit over which it fades to nothing.</summary>
    public float Radius { get; init; } = 0.5f;
    /// <summary>
    /// The share of <see cref="Strength"/> from which a hit leaves damage that later hits add to. Weaker ones do
    /// nothing, and neither does the weight of what lies on it. At 1 only a hit that breaks something counts.
    /// </summary>
    public float DamageThreshold { get; init; } = 0.3f;

    /// <summary>
    /// The pieces on these sides stay where they are, with all that still hangs on them. Anchors count while the simulation
    /// does not move the node: without a body, or with a static or kinematic one.
    /// </summary>
    public AnchorSides AnchorSides { get; init; } = AnchorSides.Bottom;
    /// <summary>More pieces that stay, by their number in the fracture.</summary>
    public int[] Anchors { get; init; } = [];

    /// <summary>Kilograms per cubic metre of the pieces, unless the node's body is dynamic: then they share its mass.</summary>
    public float Density { get; init; } = 1500;
    /// <summary>What the pieces are made of: a surface type. Null takes that of the Body component.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Surface { get; init; }

    /// <summary>Seconds before pieces that came off go away. Zero keeps them, within <see cref="Scene.DebrisBudget"/>.</summary>
    public float DebrisLifetime { get; init; } = 10;
    /// <summary>Seconds over which they shrink to nothing at the end.</summary>
    public float DebrisFade { get; init; } = 1;

    public bool Equals(BreakableSettings? other) => other is not null && Key.Equals(other.Key) && Anchors.AsSpan().SequenceEqual(other.Anchors);
    public override int GetHashCode() => HashCode.Combine(Key, Anchors.Length);

    private ((string?, string?, string?), (float, float, float, float), AnchorSides, (float, float, float)) Key =>
        ((Fracture, InteriorMaterial, Surface), (Strength, ChunkStrength, Radius, DamageThreshold), AnchorSides, (Density, DebrisLifetime, DebrisFade));

    [JsonIgnore]
    internal string? Problem =>
        !(Strength > 0) || !float.IsFinite(Strength) ? "The strength must be positive."
        : !(ChunkStrength >= 1) || !float.IsFinite(ChunkStrength) ? "The bonds inside a chunk are at least as strong as those between chunks."
        : !(Radius > 0) || !float.IsFinite(Radius) ? "The radius of a hit must be positive."
        : DamageThreshold is not (>= 0 and <= 1) ? "The damage threshold goes from 0 to 1."
        : (AnchorSides & ~(AnchorSides)63) != 0 ? "The anchored sides are bottom, top, left, right, front and back."
        : Anchors is null || Anchors.Any(static piece => piece < 0) ? "An anchor is the number of a piece, from 0."
        : !(Density > 0) || !float.IsFinite(Density) ? "The density must be positive."
        : !(DebrisLifetime >= 0) || !(DebrisFade >= 0) || !float.IsFinite(DebrisLifetime + DebrisFade) ? "The lifetime and the fade of the debris cannot be negative." : null;

    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public void Validate()
    {
        if (Problem is { } problem) throw new ArgumentException(problem);
    }
}
