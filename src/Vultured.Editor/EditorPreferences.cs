using ImGuiNET;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal enum EditorCommand { Save, Undo, Redo, Duplicate, Copy, Paste, Rename, Focus, Grid, PlayStop, PauseResume, Step, Delete, SelectAll, Parent, ReleaseCursor }

internal readonly record struct EditorShortcut(ImGuiKey Key, bool Ctrl = false, bool Shift = false, bool Alt = false, bool Super = false)
{
    public static bool IsSupported(ImGuiKey key) =>
        key is >= ImGuiKey.A and <= ImGuiKey.Z or >= ImGuiKey._0 and <= ImGuiKey._9
            or >= ImGuiKey.F1 and <= ImGuiKey.F24 or ImGuiKey.Space or ImGuiKey.Insert or ImGuiKey.Delete
            or ImGuiKey.Home or ImGuiKey.End or ImGuiKey.PageUp or ImGuiKey.PageDown;

    public bool Matches(bool ctrl, bool shift, bool alt, bool super) =>
        Ctrl == ctrl && Shift == shift && Alt == alt && Super == super;

    /// <summary>Whether the key went down this frame with exactly these modifiers held.</summary>
    public bool IsPressed()
    {
        var io = ImGui.GetIO();
        return Matches(io.KeyCtrl, io.KeyShift, io.KeyAlt, io.KeySuper) && ImGui.IsKeyPressed(Key, repeat: false);
    }

    public override string ToString() =>
        (Ctrl ? "Ctrl+" : "") + (Shift ? "Shift+" : "") + (Alt ? "Alt+" : "") + (Super ? "Super+" : "")
        + Key.ToString().TrimStart('_');
}

internal sealed class EditorPreferences
{
    internal const string FileName = ".editor-preferences.json";
    public EditorTheme Theme { get; set; } = EditorTheme.Charcoal;
    public bool AutoCompile { get; set; } = true;
    public bool HierarchyOpen { get; set; } = true;
    public bool InspectorOpen { get; set; } = true;
    public bool AssetsOpen { get; set; } = true;
    public bool ViewportOpen { get; set; } = true;
    public bool HistoryOpen { get; set; } = true;
    public bool BakeOpen { get; set; } = true;
    public bool ConsoleOpen { get; set; }
    public bool ProfilerOpen { get; set; }
    public bool SourceControlOpen { get; set; } = true;
    public int HistoryStepLimit { get; set; } = EditHistory.DefaultStepLimit;
    public int HistoryMemoryMiB { get; set; } = (int)(EditHistory.DefaultByteBudget / (1024 * 1024));
    public float SceneFraction { get; set; } = .5f;
    /// <summary>The <see cref="EditorDock.LayoutVersion"/> of the saved dock layout; 0 for layouts saved before versions existed.</summary>
    public int LayoutVersion { get; set; }
    public Dictionary<EditorCommand, EditorShortcut> Shortcuts { get; set; } = [];

    public EditorShortcut Shortcut(EditorCommand command) =>
        Shortcuts.TryGetValue(command, out var shortcut) && EditorShortcut.IsSupported(shortcut.Key)
            ? shortcut : DefaultShortcut(command);

    public bool Bind(EditorCommand command, EditorShortcut shortcut)
    {
        if (!EditorShortcut.IsSupported(shortcut.Key) ||
            Enum.GetValues<EditorCommand>().Any(other => other != command && Shortcut(other) == shortcut)) return false;
        Shortcuts[command] = shortcut;
        return true;
    }

    private static EditorShortcut DefaultShortcut(EditorCommand command) => command switch
    {
        EditorCommand.Save => new(ImGuiKey.S, Ctrl: true),
        EditorCommand.Undo => new(ImGuiKey.Z, Ctrl: true),
        EditorCommand.Redo => new(ImGuiKey.Y, Ctrl: true),
        EditorCommand.Duplicate => new(ImGuiKey.D, Ctrl: true),
        EditorCommand.Copy => new(ImGuiKey.C, Ctrl: true),
        EditorCommand.Paste => new(ImGuiKey.V, Ctrl: true),
        EditorCommand.Rename => new(ImGuiKey.F2),
        EditorCommand.Focus => new(ImGuiKey.F),
        EditorCommand.Grid => new(ImGuiKey.G),
        EditorCommand.PlayStop => new(ImGuiKey.F5),
        EditorCommand.PauseResume => new(ImGuiKey.F6),
        EditorCommand.Step => new(ImGuiKey.F7),
        EditorCommand.Delete => new(ImGuiKey.Delete),
        EditorCommand.SelectAll => new(ImGuiKey.A, Ctrl: true),
        EditorCommand.Parent => new(ImGuiKey.P, Ctrl: true),
        EditorCommand.ReleaseCursor => new(ImGuiKey.F1, Shift: true),
        _ => throw new ArgumentOutOfRangeException(nameof(command)),
    };

    public static EditorPreferences Read(string path)
    {
        if (!File.Exists(path)) return new();
        var json = JsonNode.Parse(Workspace.Read(path), new JsonNodeOptions { PropertyNameCaseInsensitive = true });
        // The previous Light and Classic styles both migrate to the new default.
        if (json is JsonObject obj && obj["theme"] is JsonValue value &&
            value.TryGetValue<string>(out var theme) &&
            (theme.Equals("Light", StringComparison.OrdinalIgnoreCase) || theme.Equals("Classic", StringComparison.OrdinalIgnoreCase)))
            obj["theme"] = nameof(EditorTheme.Charcoal);
        var preferences = json.Deserialize<EditorPreferences>(Workspace.Json)
            ?? throw new InvalidDataException("Missing editor preferences.");
        if (!Enum.IsDefined(preferences.Theme)) preferences.Theme = EditorTheme.Charcoal;
        preferences.Shortcuts ??= [];
        if (!float.IsFinite(preferences.SceneFraction)) preferences.SceneFraction = .5f;
        preferences.SceneFraction = Math.Clamp(preferences.SceneFraction, .2f, .8f);
        preferences.HistoryStepLimit = Math.Max(1, preferences.HistoryStepLimit);
        preferences.HistoryMemoryMiB = Math.Max(1, preferences.HistoryMemoryMiB);
        return preferences;
    }

    public void Save(string path) => Workspace.Write(path, JsonSerializer.Serialize(this, Workspace.Json));
}
