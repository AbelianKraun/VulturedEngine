using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Player;

/// <summary>
/// Material instances on disk: a material file with a <c>parent</c> holds only the properties it overrides, and reading it
/// fills in the rest from the chain of parents.
/// </summary>
internal sealed partial class ProjectAssets
{
    private static readonly string ParentField = JsonNamingPolicy.CamelCase.ConvertName(nameof(SurfaceSettings.Parent));
    private static readonly string OverriddenField = JsonNamingPolicy.CamelCase.ConvertName(nameof(SurfaceSettings.Overridden));

    private static readonly string InheritedParametersField = JsonNamingPolicy.CamelCase.ConvertName(nameof(SurfaceSettings.InheritedShaderParameters));

    /// <summary>Each property of a material by the name of its JSON field.</summary>
    internal static readonly IReadOnlyDictionary<string, MaterialProperties> MaterialFields = Enum.GetValues<MaterialProperties>()
        .Where(property => System.Numerics.BitOperations.IsPow2((long)property))
        .ToDictionary(property => JsonNamingPolicy.CamelCase.ConvertName(property.ToString()), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The settings in <paramref name="document"/>. An instance overrides the properties its <c>overridden</c> field lists or,
    /// without one, those the document has.
    /// </summary>
    internal static SurfaceSettings ParseMaterial(JsonObject document)
    {
        var settings = document.Deserialize<SurfaceSettings>(Workspace.Json) ?? throw new InvalidDataException("Expected material settings.");
        if (string.IsNullOrWhiteSpace(settings.Parent)) return settings with { Parent = null, Overridden = MaterialProperties.None, InheritedShaderParameters = null };
        var overridden = document.Any(entry => entry.Key.Equals(OverriddenField, StringComparison.OrdinalIgnoreCase))
            ? settings.Overridden & MaterialProperties.All
            : document.Aggregate(MaterialProperties.None, (all, entry) => all | MaterialFields.GetValueOrDefault(entry.Key));
        return settings with { Parent = settings.Parent.Replace('\\', '/'), Overridden = OwnParameters(overridden, settings) };
    }

    /// <summary>The bit of the shader's parameters follows whether the instance sets any: each inherits on its own.</summary>
    private static MaterialProperties OwnParameters(MaterialProperties overridden, SurfaceSettings settings) => settings.ShaderParameters is null
        ? overridden & ~MaterialProperties.ShaderParameters : overridden | MaterialProperties.ShaderParameters;

    /// <summary>The document of a material file: every property, or for an instance its parent and what it overrides.</summary>
    internal static JsonObject MaterialDocument(SurfaceSettings settings)
    {
        var document = JsonSerializer.SerializeToNode(settings, Workspace.Json)!.AsObject();
        document.Remove(OverriddenField);
        document.Remove(InheritedParametersField);
        if (settings.Parent is null) return document;
        foreach (var (field, property) in MaterialFields)
            if ((OwnParameters(settings.Overridden, settings) & property) == 0) document.Remove(field);
        return document;
    }

    /// <summary>The settings of a material file, over those of its parents.</summary>
    private SurfaceSettings ReadInherited(string key, List<string> instances)
    {
        if (instances.Contains(key, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"Material '{key}' is its own parent: {string.Join(" -> ", [.. instances, key])}.");
        using var stream = Open(key);
        var settings = ParseMaterial(JsonNode.Parse(stream) as JsonObject ?? throw new InvalidDataException($"Invalid material asset '{key}'."));
        return settings.Parent is null ? settings : settings.Over(ReadParent(key, settings.Parent, instances));
    }

    /// <summary>
    /// As <see cref="ReadMaterial(string)"/>, but an instance whose parent is missing or circular reads as its own file has it,
    /// with what is wrong in <paramref name="problem"/>, so it can be given another parent.
    /// </summary>
    internal SurfaceSettings ReadMaterial(string key, out string? problem)
    {
        problem = null;
        try { return ReadMaterial(key); }
        catch (Exception error) when (error is InvalidDataException or FileNotFoundException && File.Exists(CheckedPath(key)))
        {
            using var stream = Open(key);
            if (JsonNode.Parse(stream) is not JsonObject document || ParseMaterial(document) is not { Parent: not null } own) throw;
            problem = error.Message;
            return own;
        }
    }

    private SurfaceSettings ReadParent(string key, string parent, List<string> instances)
    {
        if (!IsMaterial(parent)) throw new InvalidDataException($"The parent of '{key}' must be a {MaterialExtension} file, not '{parent}'.");
        instances.Add(key);
        try { return ReadInherited(parent, instances); }
        catch (FileNotFoundException error) when (error is not MissingParentException)
        {
            throw new MissingParentException($"Material '{key}' has no parent: '{parent}' was not found.", error);
        }
    }

    private sealed class MissingParentException(string message, Exception inner) : FileNotFoundException(message, inner);

    /// <summary>The parents of a material, nearest first.</summary>
    internal IReadOnlyList<string> MaterialParents(string key)
    {
        var parents = new List<string>();
        for (var next = ReadMaterial(key).Parent; next is not null; next = ReadMaterial(next).Parent) parents.Add(next);
        return parents;
    }

    /// <summary>
    /// <paramref name="settings"/> as they read once written to <paramref name="key"/>: an instance takes what it does not
    /// override from its parents. Fails when a parent is missing or is an instance of <paramref name="key"/>.
    /// </summary>
    internal SurfaceSettings InheritMaterial(string key, SurfaceSettings settings) =>
        settings.Parent is { } parent ? settings.Over(ReadParent(key, parent, [])) : settings;

    /// <summary>All the settings of a material and, for an instance, which of them it overrides, in the form <see cref="ParseMaterial"/> reads.</summary>
    internal static JsonObject DescribeMaterial(SurfaceSettings settings)
    {
        var document = JsonSerializer.SerializeToNode(settings, Workspace.Json)!.AsObject();
        if (settings.Parent is not null) document[OverriddenField] = OwnParameters(settings.Overridden, settings).ToString();
        return document;
    }

    /// <summary>
    /// <paramref name="settings"/> under another parent, or without one. An instance keeps its overrides; a material that
    /// had no parent overrides the values that differ from the new one's.
    /// </summary>
    internal SurfaceSettings ChangeMaterialParent(string key, SurfaceSettings settings, string? parent)
    {
        if (parent is null)
            return settings with { Parent = null, Overridden = MaterialProperties.None, ShaderParameters = settings.AllShaderParameters, InheritedShaderParameters = null };
        if (settings.Parent is not null) return InheritMaterial(key, settings with { Parent = parent });
        var own = DescribeMaterial(settings);
        var inherited = DescribeMaterial(InheritMaterial(key, new SurfaceSettings { Parent = parent }));
        return settings with
        {
            Parent = parent,
            Overridden = MaterialFields.Where(field => !JsonNode.DeepEquals(own[field.Key], inherited[field.Key]))
                .Aggregate(MaterialProperties.None, (all, field) => all | field.Value),
        };
    }

    /// <summary>Writes a material next to <paramref name="parent"/> that follows it in everything, and returns its path.</summary>
    internal string CreateMaterialInstance(string parent)
    {
        var stem = parent[..^MaterialExtension.Length] + "-instance";
        var key = stem + MaterialExtension;
        for (var number = 2; File.Exists(CheckedPath(key)); number++) key = $"{stem}-{number}{MaterialExtension}";
        WriteMaterial(key, new SurfaceSettings { Parent = parent }, overwrite: false);
        return key;
    }

    /// <summary>Makes an instance follow its parents again in <paramref name="properties"/>.</summary>
    internal SurfaceSettings RevertMaterial(string key, MaterialProperties properties)
    {
        var settings = ReadMaterial(key);
        if (settings.Parent is null) throw new ArgumentException($"'{key}' has no parent to follow.");
        WriteMaterial(key, settings with
        {
            Overridden = settings.Overridden & ~properties,
            ShaderParameters = (properties & MaterialProperties.ShaderParameters) != 0 ? null : settings.ShaderParameters,
        }, overwrite: true);
        return ReadMaterial(key);
    }

    /// <summary>Checks the values a Mesh Renderer draws in place of its material's.</summary>
    internal void ValidateOverrides(MaterialOverrides overrides) => ValidateMaterial(overrides.Over(new SurfaceSettings()) with
    {
        // Drawing clamps these two, and a saved value out of range is a mistake to report.
        Metallic = overrides.Metallic ?? 0, Roughness = overrides.Roughness ?? 0,
    });
}
