using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>
/// Reads and writes the script field values a node saves, checked against the fields of the compiled script. Shared by the
/// inspector and the CLI.
/// </summary>
internal static class ScriptFieldEditing
{
    /// <summary>
    /// Saves <paramref name="value"/> on the node. Null or the script's own default saves nothing, so the field follows the
    /// script when its initialiser changes.
    /// </summary>
    /// <exception cref="ArgumentException">The value does not fit the field; the node keeps its previous value.</exception>
    public static void Set(Scene scene, Node node, string type, ScriptField field, JsonNode? value, ProjectAssets assets)
    {
        if (!node.Behaviours.Contains(type)) throw new ArgumentException($"'{node.Name}' has no behaviour {type}.");
        if (value is null)
        {
            node.ClearBehaviourField(type, field.Name);
            return;
        }
        var parsed = field.Parse(value, entered: true);
        CheckReference(scene, field, parsed, assets);
        if (IsDefault(field, parsed)) node.ClearBehaviourField(type, field.Name);
        else node.StoreBehaviourField(type, field.Name, parsed);
    }

    private static bool IsDefault(ScriptField field, JsonNode value) => field.Default is { } initial
        ? initial.ToJsonString() == value.ToJsonString()
        : field.Kind == ScriptFieldKind.Asset && (string)ScriptValue.Read(field.Kind, value) == "";

    private static void CheckReference(Scene scene, ScriptField field, JsonNode value, ProjectAssets assets)
    {
        if (field.Kind == ScriptFieldKind.Node && SceneEditing.Traverse(scene.Root).All(node => node.Id != (Guid)ScriptValue.Read(field.Kind, value)))
            throw new ArgumentException($"{field.Name}: the scene has no node {value[ScriptValue.NodeKey]}.");
        if (field.Kind == ScriptFieldKind.Asset && ScriptValue.Read(field.Kind, value) is string { Length: > 0 } key
            && !Assets(field.Asset!.Value, assets).Contains(key, StringComparer.Ordinal))
            throw new ArgumentException($"{field.Name}: Assets has no {field.Asset.ToString()!.ToLowerInvariant()} '{key}'.");
    }

    public static string[] Assets(AssetKind kind, ProjectAssets assets) => kind switch
    {
        AssetKind.Texture => assets.ListImages(),
        AssetKind.Material => assets.ListMaterials(),
        AssetKind.Model => assets.ListModels(),
        AssetKind.Prefab => assets.ListPrefabs(),
        _ => assets.ListAudio(),
    };

    /// <summary>The value the script starts with: the saved one while it fits, otherwise the script's default.</summary>
    public static JsonNode? Value(Node node, string type, ScriptField field)
    {
        if (node.StoredBehaviourField(type, field.Name) is not { } stored) return field.Initial;
        try { return field.Parse(stored, entered: false); }
        catch (ArgumentException) { return field.Initial; }
    }

    /// <summary>The saved values the script cannot use, each with the reason: its field was removed, renamed or changed type.</summary>
    public static IReadOnlyList<(string Field, string Reason)> Unused(Node node, string type, ScriptField[] fields)
    {
        var unused = new List<(string, string)>();
        foreach (var (name, value) in node.BehaviourFields?.GetValueOrDefault(type) ?? [])
        {
            if (Array.Find(fields, field => field.Name == name) is not { } field)
            {
                unused.Add((name, $"{name}: the script has no such field."));
                continue;
            }
            try { _ = field.Parse(value, entered: false); }
            catch (ArgumentException error) { unused.Add((name, error.Message)); }
        }
        return unused;
    }
}
