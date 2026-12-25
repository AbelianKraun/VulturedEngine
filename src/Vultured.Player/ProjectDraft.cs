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
                if (Merge(was[name], mine[name], theirs[name]) is { } value) merged[name] = value;
            return merged;
        }
        // The slots of a list of the same length, such as the names of the layers.
        if (basis is JsonArray before && draft is JsonArray edited && file is JsonArray current && before.Count == edited.Count && before.Count == current.Count)
            return new JsonArray([.. before.Select((item, index) => Merge(item, edited[index], current[index]))]);
        return draft?.DeepClone();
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
