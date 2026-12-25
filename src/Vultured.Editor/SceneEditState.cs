using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal enum SceneEditPart { Settings, Node, Placement }

/// <param name="Node">The node, or for sculpted heights the edit layer of the terrain that has them; empty for its base.</param>
/// <param name="Tile">A tile of the terrain's sculpted heights, kept by itself so that a stroke records only the ground it moved.</param>
internal readonly record struct SceneEditKey(SceneEditPart Part, Guid Node, string? Setting = null, int? Tile = null);

/// <summary>Authored scene data split into independently captured and restored sections.</summary>
internal sealed class SceneEditState : Dictionary<SceneEditKey, string>
{
    public static SceneEditState Capture(Scene scene, IReadOnlyList<Node>? nodes = null, bool settingsOnly = false)
    {
        var state = new SceneEditState();
        if (nodes is not null) return Capture(nodes);
        if (settingsOnly) state.AddSettings(scene);
        else state.Complete(scene);
        return state;
    }

    /// <summary>The fields of <paramref name="nodes"/> alone, for an edit that cannot touch the hierarchy or the scene settings.</summary>
    public static SceneEditState Capture(IReadOnlyList<Node> nodes)
    {
        var state = new SceneEditState();
        foreach (var node in nodes)
            state[new(SceneEditPart.Node, node.Id)] = SceneSerializer.SaveNodeFields(node);
        return state;
    }

    // Keep captured values when filling in the rest of the scene for rollback.
    public void Complete(Scene scene, bool hasSettings = false)
    {
        if (!hasSettings) AddSettings(scene);
        AddTree(scene.Root);
    }

    private void AddSettings(Scene scene)
    {
        foreach (var setting in SceneSerializer.SaveSettings(scene).EnumerateObject())
            Add(new(SceneEditPart.Settings, Guid.Empty, setting.Name), setting.Value.GetRawText());
        if (scene.Landscape is not { } landscape) return;
        AddSculpt(landscape.Sculpt, landscape.Sculpt?.Touched ?? []);
        foreach (var layer in landscape.EditLayers ?? []) AddSculpt(layer.Sculpt, layer.Sculpt?.Touched ?? [], layer.Id);
    }

    /// <summary>Some tiles of the sculpted heights, with the samples per side that number them. None of it for null.</summary>
    /// <param name="layer">The edit layer, or empty for the base.</param>
    public void AddSculpt(TerrainSculpt? sculpt, IEnumerable<int> tiles, Guid layer = default)
    {
        if (sculpt is null) return;
        var key = SculptSamples with { Node = layer };
        Add(key, sculpt.Samples.ToString(CultureInfo.InvariantCulture));
        // A step to or from another resolution names tiles that this one may lack.
        var count = sculpt.TilesPerSide * sculpt.TilesPerSide;
        foreach (var tile in tiles)
            if (tile < count && sculpt.Json(tile) is { } json) Add(key with { Tile = tile }, json);
    }

    public static bool IsSculpt(SceneEditKey key) => key.Setting == SculptSamples.Setting;

    /// <summary><paramref name="current"/> with the given tiles as this state has them.</summary>
    public TerrainSculpt? Sculpt(TerrainSculpt? current, IEnumerable<int> tiles, Guid layer = default)
    {
        var key = SculptSamples with { Node = layer };
        if (!TryGetValue(key, out var text)) return null;
        var samples = int.Parse(text, CultureInfo.InvariantCulture);
        // A step between two resolutions holds every tile of both.
        var kept = current?.Samples == samples ? current : new(samples);
        return kept.WithJson(tiles.Select(tile => (Tile: tile, Json: this.GetValueOrDefault(key with { Tile = tile })))
            .Where(tile => tile.Json is not null || tile.Tile < kept.TilesPerSide * kept.TilesPerSide));
    }

    private static readonly SceneEditKey SculptSamples = new(SceneEditPart.Settings, Guid.Empty, "landscape.sculpt");

    private void AddTree(Node node)
    {
        var key = new SceneEditKey(SceneEditPart.Node, node.Id);
        if (!ContainsKey(key)) Add(key, SceneSerializer.SaveNodeFields(node));
        var previous = Guid.Empty;
        foreach (var child in node.Children)
        {
            if (child.Transient) continue;
            // A sibling link keeps inserting or deleting one child from changing every following child.
            Add(new(SceneEditPart.Placement, child.Id), $"\"{node.Id:N}{previous:N}\"");
            AddTree(child);
            previous = child.Id;
        }
    }

    public string ToSceneJson()
    {
        var document = new JsonObject();
        var nodes = new Dictionary<Guid, JsonObject>();
        var next = new Dictionary<(Guid Parent, Guid Previous), Guid>();
        var children = new HashSet<Guid>();
        var sculpts = new Dictionary<Guid, JsonObject>();
        foreach (var (key, value) in this)
        {
            switch (key.Part)
            {
                case SceneEditPart.Settings when IsSculpt(key):
                    if (!sculpts.TryGetValue(key.Node, out var sculpt)) sculpts.Add(key.Node, sculpt = new() { ["tiles"] = new JsonObject() });
                    if (key.Tile is { } tile) sculpt["tiles"]!.AsObject().Add(tile.ToString(CultureInfo.InvariantCulture), JsonNode.Parse(value));
                    else sculpt["samples"] = JsonNode.Parse(value);
                    break;
                case SceneEditPart.Settings:
                    document.Add(key.Setting!, JsonNode.Parse(value));
                    break;
                case SceneEditPart.Node:
                    nodes.Add(key.Node, JsonNode.Parse(value)!.AsObject());
                    break;
                case SceneEditPart.Placement:
                    next.Add((Guid.ParseExact(value.AsSpan(1, 32), "N"), Guid.ParseExact(value.AsSpan(33, 32), "N")), key.Node);
                    children.Add(key.Node);
                    break;
            }
        }
        if (document["landscape"] is JsonObject landscape)
        {
            foreach (var owner in (landscape["editLayers"] as JsonArray ?? []).Prepend(landscape))
                if (sculpts.TryGetValue(owner == landscape ? Guid.Empty : owner!["id"]!.GetValue<Guid>(), out var heights) && heights.ContainsKey("samples")) owner!["sculpt"] = heights;
        }
        var root = nodes.Keys.Single(id => !children.Contains(id));
        var visited = 0;
        document.Add("root", Build(root));
        if (visited != nodes.Count) throw new InvalidDataException("History contains an incomplete hierarchy.");
        return document.ToJsonString();

        JsonObject Build(Guid id)
        {
            var node = nodes[id];
            visited++;
            var siblings = new JsonArray();
            var previous = Guid.Empty;
            while (next.TryGetValue((id, previous), out var child))
            {
                // Removing each link also prevents reusing the same child in a cycle.
                next.Remove((id, previous));
                siblings.Add(Build(child));
                previous = child;
            }
            node.Add("children", siblings);
            return node;
        }
    }
}
