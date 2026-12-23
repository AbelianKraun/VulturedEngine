using Vultured.Physics;

namespace Vultured.Player;

internal sealed record ProjectLayers(string[] Names, string[] Tags, uint[]? CollisionMasks = null)
{
    /// <summary>The sprite sorting layers from back to front. Null is the Default layer alone.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SortingLayers { get; init; }

    public SortingLayers Sorting() => SortingLayers is null ? new() : new(SortingLayers);
    public static ProjectLayers Default => new(["Default"], []);
    public CollisionMatrix Matrix() => CollisionMasks is null ? new() : new(CollisionMasks);
    public string NameOf(int index) => index < Names.Length && Names[index].Length > 0 ? Names[index] : $"Layer {index}";

    public void Validate()
    {
        if (Names is null || Tags is null || Names.Length > PhysicsLayers.Count ||
            !ValidNames(Names, allowEmpty: true) || !ValidNames(Tags, allowEmpty: false))
            throw new ArgumentException("Enter unique layer names and tags, each at most 64 characters. There are 32 layer slots.");
        _ = Matrix();
        _ = Sorting();
    }

    private static bool ValidNames(string[] names, bool allowEmpty) =>
        names.All(name => name is not null && name.Length <= 64 && name == name.Trim() && (allowEmpty || name.Length != 0)) &&
        names.Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Count() == names.Count(name => name.Length > 0);
}
