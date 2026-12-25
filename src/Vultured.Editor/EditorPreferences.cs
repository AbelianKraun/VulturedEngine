using ImGuiNET;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal readonly record struct EditorShortcut(ImGuiKey Key, bool Ctrl = false, bool Shift = false, bool Alt = false, bool Super = false)
{
    public static bool IsSupported(ImGuiKey key) =>
        key is >= ImGuiKey.A and <= ImGuiKey.Z or >= ImGuiKey._0 and <= ImGuiKey._9
            or >= ImGuiKey.F1 and <= ImGuiKey.F24 or ImGuiKey.Space or ImGuiKey.Insert or ImGuiKey.Delete
            or ImGuiKey.Home or ImGuiKey.End or ImGuiKey.PageUp or ImGuiKey.PageDown or ImGuiKey.Backslash or ImGuiKey.Comma;

    public bool Matches(bool ctrl, bool shift, bool alt, bool super) =>
        Ctrl == ctrl && Shift == shift && Alt == alt && Super == super;

    /// <summary>Whether the key went down this frame with exactly these modifiers held.</summary>
    public bool IsPressed()
    {
        var io = ImGui.GetIO();
        return Matches(io.KeyCtrl, io.KeyShift, io.KeyAlt, io.KeySuper) && ImGui.IsKeyPressed(Key, repeat: false);
    }

    /// <summary>Whether the key is down with exactly these modifiers held, for commands that last while held.</summary>
    public bool IsHeld()
    {
        var io = ImGui.GetIO();
        return Matches(io.KeyCtrl, io.KeyShift, io.KeyAlt, io.KeySuper) && ImGui.IsKeyDown(Key);
    }

    public override string ToString() =>
        (Ctrl ? "Ctrl+" : "") + (Shift ? "Shift+" : "") + (Alt ? "Alt+" : "") + (Super ? "Super+" : "")
        + (Key switch { ImGuiKey.Backslash => "\\", ImGuiKey.Comma => ",", _ => Key.ToString().TrimStart('_') });
}

internal sealed class EditorPreferences
{
    internal const string FileName = ".editor-preferences.json";
    internal const string BackupExtension = ".bak";
    public EditorTheme Theme { get; set; } = EditorTheme.Vultured;
    public bool AutoCompile { get; set; } = true;
    public bool HierarchyOpen { get; set; } = true;
    public bool InspectorOpen { get; set; } = true;
    public bool AssetsOpen { get; set; } = true;
    public bool ViewportOpen { get; set; } = true;
    public bool HistoryOpen { get; set; } = true;
    public bool BakeOpen { get; set; } = true;
    public bool ConsoleOpen { get; set; }
    public bool ProblemsOpen { get; set; }
    public bool TestsOpen { get; set; }
    public bool SessionsOpen { get; set; }
    public bool MixerOpen { get; set; }
    public bool StringsOpen { get; set; }
    public bool DialogueOpen { get; set; }
    public bool LogicOpen { get; set; }
    public bool ProfilerOpen { get; set; }
    public bool FrameDebuggerOpen { get; set; }
    public bool SourceControlOpen { get; set; } = true;
    internal const int MinimumAutosaveSeconds = 5;
    internal const int MaximumAutosaveSeconds = 3600;
    /// <summary>Whether unsaved scenes get recovery copies.</summary>
    public bool Autosave { get; set; } = true;
    /// <summary>Longest time an edit stays without a recovery copy.</summary>
    public int AutosaveSeconds { get; set; } = 60;
    /// <summary>Edits that trigger a copy before the interval ends.</summary>
    public int AutosaveEdits { get; set; } = 20;
    /// <summary>Absolute or relative to the project; empty for Library/Recovery.</summary>
    public string RecoveryFolder { get; set; } = "";
    public int HistoryStepLimit { get; set; } = EditHistory.DefaultStepLimit;
    public int HistoryMemoryMiB { get; set; } = (int)(EditHistory.DefaultByteBudget / (1024 * 1024));
    public float SceneFraction { get; set; } = .5f;
    /// <summary>The <see cref="EditorDock.LayoutVersion"/> of the saved dock layout; 0 for layouts saved before versions existed.</summary>
    public int LayoutVersion { get; set; }
    /// <summary>The <see cref="EditorCommands.ShortcutsVersion"/> the saved bindings were made under; 0 for files saved before versions existed.</summary>
    public int ShortcutsVersion { get; set; } = EditorCommands.ShortcutsVersion;
    /// <summary>Only the bindings the user changed; every other command uses its default.</summary>
    public Dictionary<EditorCommand, EditorShortcut> Shortcuts { get; set; } = [];
    /// <summary>Move increment in metres, for Ctrl-drag, grid snapping and Snap selection to grid.</summary>
    public float SnapMove { get; set; } = 1;
    /// <summary>Rotate increment in degrees.</summary>
    public float SnapRotate { get; set; } = 15;
    /// <summary>Scale increment, as a fraction of the starting scale.</summary>
    public float SnapScale { get; set; } = 0.1f;
    /// <summary>Whether surface snapping (Ctrl+Shift while moving) also turns the selection's up axis to the surface normal.</summary>
    public bool SnapAlignToNormal { get; set; }
    /// <summary>Asset browser zoom: 0 shows a list, 1 to 4 a grid of ever larger tiles.</summary>
    public int AssetZoom { get; set; } = AssetBrowserView.DefaultZoom;

    public EditorShortcut Shortcut(EditorCommand command) =>
        Shortcuts.TryGetValue(command, out var shortcut) && EditorShortcut.IsSupported(shortcut.Key)
            ? shortcut : EditorCommands.Info(command).Default;

    public bool Bind(EditorCommand command, EditorShortcut shortcut)
    {
        if (!EditorShortcut.IsSupported(shortcut.Key) ||
            Enum.GetValues<EditorCommand>().Any(other => other != command && Shortcut(other) == shortcut)) return false;
        Shortcuts[command] = shortcut;
        return true;
    }

    /// <summary>
    /// Reads the preferences of a project for the editor, which saves over the file later. What cannot be read goes to a copy
    /// beside it first.
    /// </summary>
    /// <param name="problem">What the user should know, or null.</param>
    public static EditorPreferences Open(string path, out string? problem)
    {
        problem = null;
        List<string> skipped = [];
        EditorPreferences preferences;
        try { preferences = Read(path, skipped); }
        // JsonNode reports a key that is there twice as an argument.
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException)
        {
            // The saved layout is another file, and most likely as good as before.
            preferences = new() { LayoutVersion = EditorDock.LayoutVersion };
            problem = $"The preferences could not be read and are back to their defaults ({error.Message})";
        }
        if (skipped.Count > 0) problem = $"Some preferences could not be read and are back to their defaults: {string.Join(", ", skipped)}.";
        if (problem is null) return preferences;
        File.Copy(path, path + BackupExtension, overwrite: true);
        problem += $" The old file is {Path.GetFileName(path)}{BackupExtension}.";
        return preferences;
    }

    /// <summary>Reads preferences, without the values that this version of the editor does not know.</summary>
    /// <param name="skipped">Receives the names of those values.</param>
    public static EditorPreferences Read(string path, List<string>? skipped = null)
    {
        if (!File.Exists(path)) return new();
        var json = JsonNode.Parse(Workspace.Read(path), new JsonNodeOptions { PropertyNameCaseInsensitive = true });
        if (json is JsonObject obj && obj["theme"] is JsonValue value &&
            value.TryGetValue<string>(out var theme) &&
            (theme.Equals("Light", StringComparison.OrdinalIgnoreCase) || theme.Equals("Classic", StringComparison.OrdinalIgnoreCase)))
            obj["theme"] = nameof(EditorTheme.Charcoal);
        if (json is not JsonObject values) throw new InvalidDataException("Missing editor preferences.");
        if (Parse(values) is not { } preferences)
        {
            DropUnreadable(values, skipped ?? []);
            preferences = values.Deserialize<EditorPreferences>(Workspace.Json)!;
        }
        if (!Enum.IsDefined(preferences.Theme)) preferences.Theme = EditorTheme.Charcoal;
        preferences.Shortcuts ??= [];
        if (json is JsonObject saved && !saved.ContainsKey("shortcutsVersion")) preferences.ShortcutsVersion = 0;
        if (preferences.ShortcutsVersion < EditorCommands.ShortcutsVersion)
        {
            EditorCommand[] commandsAddedInV3 = [EditorCommand.FindCommands, EditorCommand.Group, EditorCommand.FindHierarchy,
                EditorCommand.FindAssets, EditorCommand.NewScene, EditorCommand.SaveAll, EditorCommand.ShowConsole,
                EditorCommand.ShowInspector, EditorCommand.Preferences, EditorCommand.BuildSettings];
            foreach (var command in commandsAddedInV3)
            {
                var shortcut = EditorCommands.Info(command).Default;
                if (preferences.Shortcuts.ContainsKey(command) || !preferences.Shortcuts.ContainsValue(shortcut)) continue;
                var fallback = shortcut with { Shift = !shortcut.Shift, Alt = shortcut.Shift };
                if (preferences.Bind(command, fallback)) continue;
                foreach (var key in Enum.GetValues<ImGuiKey>())
                    if (preferences.Bind(command, fallback with { Key = key })) break;
            }
            EditorCommands.ResolveConflicts(preferences.Shortcuts);
            preferences.ShortcutsVersion = EditorCommands.ShortcutsVersion;
        }
        if (!float.IsFinite(preferences.SceneFraction)) preferences.SceneFraction = .5f;
        preferences.SceneFraction = Math.Clamp(preferences.SceneFraction, .2f, .8f);
        preferences.HistoryStepLimit = Math.Max(1, preferences.HistoryStepLimit);
        preferences.HistoryMemoryMiB = Math.Max(1, preferences.HistoryMemoryMiB);
        preferences.AutosaveSeconds = Math.Clamp(preferences.AutosaveSeconds, MinimumAutosaveSeconds, MaximumAutosaveSeconds);
        preferences.AutosaveEdits = Math.Max(1, preferences.AutosaveEdits);
        preferences.RecoveryFolder ??= "";
        preferences.SnapMove = Limit(preferences.SnapMove, 1, 0.001f, 1000);
        preferences.SnapRotate = Limit(preferences.SnapRotate, 15, 0.1f, 180);
        preferences.SnapScale = Limit(preferences.SnapScale, 0.1f, 0.001f, 10);
        preferences.AssetZoom = AssetBrowserView.ClampZoom(preferences.AssetZoom);
        return preferences;
    }

    private static EditorPreferences? Parse(JsonObject values)
    {
        try { return values.Deserialize<EditorPreferences>(Workspace.Json); }
        catch (JsonException) { return null; }
    }

    private static void DropUnreadable(JsonObject values, List<string> skipped)
    {
        foreach (var (name, value) in values.ToArray())
        {
            if (name.Equals(nameof(Shortcuts), StringComparison.OrdinalIgnoreCase) && value is JsonObject shortcuts)
                foreach (var (command, shortcut) in shortcuts.ToArray())
                {
                    if (Parse(new() { [name] = new JsonObject { [command] = shortcut?.DeepClone() } }) is not null) continue;
                    shortcuts.Remove(command);
                    skipped.Add($"shortcut of {command}");
                }
            else if (Parse(new() { [name] = value?.DeepClone() }) is null)
            {
                values.Remove(name);
                skipped.Add(name);
            }
        }
    }

    private static float Limit(float value, float fallback, float minimum, float maximum) =>
        float.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;

    public void Save(string path) => Workspace.Write(path, JsonSerializer.Serialize(this, Workspace.Json));
}
