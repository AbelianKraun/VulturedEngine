using System.Text.Json;
using System.Text.Json.Nodes;
using Silk.NET.Input;

namespace Vultured.Player;

/// <summary>What the Project page of the editor edits, before it is saved. The named keys are text, one Action=Key per line.</summary>
internal sealed record ProjectDraft(string Name, string Version, string Startup, ProjectWindow Window, string Bindings, string? InputMap,
    PlayerOptionSettings Options, ProjectQuality Quality, LocalizationSettings Localization)
{
    public static ProjectDraft From(ProjectSettings settings) => new(settings.Name, settings.ReleaseVersion, settings.StartupScene, settings.Window ?? new(),
        string.Join('\n', (settings.Input ?? []).Select(binding => $"{binding.Key}={binding.Value}")), settings.InputMap,
        settings.Options ?? new(), settings.Quality ?? new(), settings.Localization ?? new());

    public Dictionary<string, Key> ParseBindings()
    {
        var bindings = new Dictionary<string, Key>(StringComparer.Ordinal);
        foreach (var line in Bindings.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || !Enum.TryParse<Key>(pair[1], ignoreCase: true, out var key) || !bindings.TryAdd(pair[0], key))
                throw new ArgumentException($"Invalid or duplicate binding '{line}'. Use Action=Key.");
        }
        return bindings;
    }
}

/// <summary>Brings together what was edited in a draft and what changed in the file since the draft was read.</summary>
internal static class DraftMerge
{
    public static bool Same<T>(T a, T b) => JsonNode.DeepEquals(Node(a), Node(b));

    /// <summary>The values of <paramref name="draft"/> that differ from <paramref name="basis"/>, and those of <paramref name="file"/> for the others.</summary>
    public static T Onto<T>(T basis, T draft, T file) => Merge(Node(basis), Node(draft), Node(file)).Deserialize<T>(Workspace.Json)!;

    private static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, Workspace.Json);

    private static JsonNode? Merge(JsonNode? basis, JsonNode? draft, JsonNode? file)
    {
        if (JsonNode.DeepEquals(basis, draft)) return file?.DeepClone();
        if (JsonNode.DeepEquals(basis, file)) return draft?.DeepClone();
        if (basis is JsonObject was && draft is JsonObject mine && file is JsonObject theirs)
        {
            var merged = new JsonObject();
            foreach (var name in mine.Concat(theirs).Select(pair => pair.Key).Distinct().ToArray())
                if ((IsText(mine[name], name) ? MergeText(was[name], mine[name], theirs[name]) : IsSlots(name) ? MergeSlots(was[name], mine[name], theirs[name])
                    : Merge(was[name], mine[name], theirs[name])) is { } value) merged[name] = value;
            return merged;
        }
        return draft is JsonArray edited && file is JsonArray current && basis is null or JsonArray ? MergeNames(basis as JsonArray ?? [], edited, current) ?? draft.DeepClone() : draft?.DeepClone();
    }

    /// <summary>Whether a list has a fixed place for each value: a layer is its number.</summary>
    private static bool IsSlots(string name) => name.Equals(nameof(ProjectLayers.Names), StringComparison.OrdinalIgnoreCase)
        || name.Equals(nameof(ProjectLayers.CollisionMasks), StringComparison.OrdinalIgnoreCase);

    private static bool IsText(JsonNode? value, string name) => name.Equals(nameof(ProjectDraft.Bindings), StringComparison.OrdinalIgnoreCase) && value is JsonValue;

    private static JsonNode? MergeSlots(JsonNode? basis, JsonNode? draft, JsonNode? file) =>
        basis is JsonArray before && draft is JsonArray edited && file is JsonArray current && before.Count == edited.Count && before.Count == current.Count
            ? new JsonArray([.. before.Select((item, index) => Merge(item, edited[index], current[index]))])
            : JsonNode.DeepEquals(basis, draft) ? file?.DeepClone() : draft?.DeepClone();

    /// <summary>The keys typed as lines of Action=Key, one action at a time.</summary>
    private static JsonNode? MergeText(JsonNode? basis, JsonNode? draft, JsonNode? file)
    {
        static JsonArray Lines(JsonNode? text) => [.. (text?.GetValue<string>() ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => new JsonObject { ["name"] = line.Split('=')[0].Trim(), ["line"] = line })];
        return JsonNode.DeepEquals(basis, draft) ? file?.DeepClone()
            : MergeNames(Lines(basis), Lines(draft), Lines(file)) is { } merged ? string.Join('\n', merged.Select(line => line!["line"]!.GetValue<string>())) : draft?.DeepClone();
    }

    /// <summary>
    /// Merges lists of names, or of things that have one. What the draft or the file added or removed is added or removed, and
    /// the order is that of the draft when it changed there. Null when a name is missing or there twice.
    /// </summary>
    private static JsonArray? MergeNames(JsonArray basis, JsonArray draft, JsonArray file)
    {
        if (Named(basis) is not { } was || Named(draft) is not { } mine || Named(file) is not { } theirs) return null;
        var moved = !was.Keys.Where(mine.ContainsKey).SequenceEqual(mine.Keys.Where(was.ContainsKey));
        var (first, second) = moved ? (mine, theirs) : (theirs, mine);
        List<string> order = [.. first.Keys];
        string? previous = null;
        foreach (var name in second.Keys)
        {
            // Next to what it follows in its own list.
            if (!first.ContainsKey(name)) order.Insert(previous is null ? 0 : order.IndexOf(previous) + 1, name);
            previous = name;
        }
        var merged = new JsonArray();
        foreach (var name in order)
        {
            var (before, edited, current) = (was.GetValueOrDefault(name), mine.GetValueOrDefault(name), theirs.GetValueOrDefault(name));
            // One side removed what the other left as it was.
            if (before is not null && (edited is null || current is null && JsonNode.DeepEquals(before, edited))) continue;
            merged.Add(current is null ? edited!.DeepClone() : edited is null ? current.DeepClone() : Merge(before, edited, current));
        }
        return merged;

        static Dictionary<string, JsonNode>? Named(JsonArray items)
        {
            var named = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
            foreach (var item in items)
                if (((item is JsonObject thing ? thing["name"] : item) as JsonValue)?.TryGetValue<string>(out var name) != true || !named.TryAdd(name!, item!)) return null;
            return named;
        }
    }
}

internal sealed partial class Workspace
{
    /// <summary>
    /// Saves what the Project page changed since <paramref name="basis"/>, the settings it started from. What another program
    /// changed meanwhile stays. Everything is checked before the one write.
    /// </summary>
    public ProjectSettings UpdateProject(ProjectDraft basis, ProjectDraft draft)
    {
        using var locked = Lock();
        var current = Settings;
        draft = DraftMerge.Onto(basis, draft, ProjectDraft.From(current));
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.Name);
        CheckVersion(draft.Version);
        CheckWindow(draft.Window);
        var input = draft.ParseBindings();
        ValidateInput(input);
        Load(draft.Startup);
        var settings = WithInputMap(current with
        {
            Name = draft.Name, ProjectVersion = draft.Version, StartupScene = draft.Startup, Window = draft.Window, Input = input,
        }, draft.InputMap);
        // The options name one of the tiers.
        settings = WithLocalization(WithOptions(WithQuality(settings, draft.Quality), draft.Options), draft.Localization);
        SaveSettings(settings);
        return settings;
    }
}
