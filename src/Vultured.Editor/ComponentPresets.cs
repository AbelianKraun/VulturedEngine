using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>Named values for one component type, kept in a <c>.preset.json</c> file under Assets.</summary>
/// <param name="Key">The file, relative to Assets.</param>
/// <param name="Default">Whether a new component of this type starts with these values.</param>
internal sealed record ComponentPreset(string Key, ComponentType Type, bool Default, JsonObject Values)
{
    public string Name => NameOf(Key);

    public static string NameOf(string key) => Path.GetFileName(key)[..^ProjectAssets.PresetExtension.Length];
}

/// <summary>
/// Reads and writes component presets. The values sit under the section name a scene uses, so moving an asset updates the
/// presets that refer to it. The default flag lives in the preset itself, so moving or deleting the file needs no other edit.
/// </summary>
internal static class ComponentPresets
{
    public const string Folder = "Presets";
    private static readonly JsonSerializerOptions Formatted = new(Workspace.Json) { WriteIndented = true };

    public static ComponentPreset Read(ProjectAssets assets, string key)
    {
        if (!ProjectAssets.IsPreset(key)) throw new ArgumentException($"Expected an Assets path ending in {ProjectAssets.PresetExtension}.");
        try
        {
            var document = JsonNode.Parse(Workspace.Read(assets.TextureFile(key))) as JsonObject;
            var type = ComponentEditing.Find(document?["component"]?.GetValue<string>() ?? "");
            var values = document!["components"]?[type.Section] as JsonObject
                ?? throw new ArgumentException($"The file has no {type.Section} values.");
            return new(key, type, document["default"]?.GetValue<bool>() == true, values.DeepClone().AsObject());
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException($"Invalid preset '{key}': {error.Message}", error);
        }
    }

    /// <summary>Every readable preset, by path. One that cannot be read is logged and left out.</summary>
    public static ComponentPreset[] List(ProjectAssets assets)
    {
        var presets = new List<ComponentPreset>();
        foreach (var key in assets.ListPresets())
            try { presets.Add(Read(assets, key)); }
            catch (InvalidDataException error) { Log.Warning(error.Message); }
        return [.. presets];
    }

    /// <summary>The preset at the path <paramref name="name"/>, or the only one with that name.</summary>
    public static ComponentPreset Find(ProjectAssets assets, string name)
    {
        var keys = assets.ListPresets();
        var matches = keys.Contains(name, StringComparer.Ordinal) ? [name]
            : keys.Where(key => ComponentPreset.NameOf(key).Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches switch
        {
            [var key] => Read(assets, key),
            [] => throw new ArgumentException($"No preset is named '{name}'."),
            _ => throw new ArgumentException($"Several presets are named '{name}'. Use a path: {string.Join(", ", matches)}."),
        };
    }

    public static ComponentPreset? DefaultFor(ComponentType type, ProjectAssets assets) =>
        assets.ListPresets().Length == 0 ? null : List(assets).FirstOrDefault(preset => preset.Default && preset.Type == type);

    public static string KeyFor(string name) => ProjectAssets.InFolder(Folder, name + ProjectAssets.PresetExtension);

    /// <summary>
    /// Saves <paramref name="settings"/> as <c>Presets/name.preset.json</c>. References to other nodes and
    /// the painted cells of a tilemap stay out: they belong to one place, and applying the preset keeps the ones a node has.
    /// </summary>
    public static ComponentPreset Save(ProjectAssets assets, string name, ComponentType type, object settings, bool overwrite)
    {
        name = name.Trim();
        if (name.Length > 120 || name.StartsWith('.') || name.EndsWith('.') || name.Any(char.IsControl))
            throw new ArgumentException("Name the preset with up to 120 printable characters.");
        ProjectAssets.CheckFileSegment(name);
        var key = KeyFor(name);
        var previous = assets.ListPresets().Contains(key, StringComparer.OrdinalIgnoreCase) ? Read(assets, key) : null;
        if (previous is not null && previous.Type != type)
            throw new ArgumentException($"'{name}' is a preset for {previous.Type.Label}. Choose another name.");
        if (previous is not null && !overwrite) throw new IOException($"A preset named '{name}' already exists.");
        var values = type.Serialize(settings);
        foreach (var (holder, reference) in PrefabAssets.NodeReferences(type.Section, values).ToArray())
            if (holder == values) values.Remove(reference);
            // A graph without the value uses its own default.
            else if (reference == ScriptValue.NodeKey) holder.Parent!.AsObject().Remove(holder.GetPropertyName());
            else holder[reference] = null;
        if (settings is TilemapSettings) TilemapEditing.WithoutTiles(values["layers"]);
        Directory.CreateDirectory(assets.TextureFile(Folder));
        var preset = new ComponentPreset(key, type, previous?.Default == true, values);
        Write(assets, preset);
        return preset;
    }

    /// <summary>Makes <paramref name="preset"/> the start of every new component of <paramref name="type"/>; null goes back to the built-in defaults.</summary>
    public static void SetDefault(ProjectAssets assets, ComponentType type, ComponentPreset? preset)
    {
        if (preset is not null && preset.Type != type) throw new ArgumentException($"'{preset.Name}' is a preset for {preset.Type.Label}.");
        foreach (var other in List(assets))
            if (other.Type == type && other.Default != (other.Key == preset?.Key))
                Write(assets, other with { Default = !other.Default });
    }

    private static void Write(ProjectAssets assets, ComponentPreset preset)
    {
        var document = new JsonObject
        {
            ["version"] = 1,
            ["component"] = preset.Type.Name,
            ["default"] = preset.Default,
            ["components"] = new JsonObject { [preset.Type.Section] = preset.Values.DeepClone() },
        };
        Workspace.Write(assets.TextureFile(preset.Key), document.ToJsonString(Formatted));
        _ = assets.Metadata(preset.Key);
    }
}
