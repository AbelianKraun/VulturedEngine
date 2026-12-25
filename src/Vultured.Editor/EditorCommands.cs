using ImGuiNET;

namespace Vultured.Editor;

/// <summary>
/// The editor's keyboard commands. Preferences store a binding per command by name, so new commands go anywhere in the list.
/// </summary>
internal enum EditorCommand
{
    Save, Undo, Redo, Duplicate, Copy, Paste, Rename, Focus, Grid, PlayStop, PauseResume, Step, StepFixed, FreeCamera, Delete, SelectAll, Parent, ReleaseCursor,
    ViewTool, MoveTool, RotateTool, ScaleTool, RectTool, TransformTool, FollowSelection, TogglePivot, ToggleSpace,
    NewEmpty, ToggleActive, AlignWithView, MoveToView, SnapToGrid, VertexSnap, GameFullscreen, FindCommands, Group,
    View2D, BringForward, SendBackward, BringToFront, SendToBack,
    NewScene, SaveAll, FindHierarchy, FindAssets, ShowInspector, ShowConsole, Preferences, BuildSettings,
    SettleSelection, SnapToSurface,
}

/// <summary>Where a command's key works.</summary>
internal enum CommandScope
{
    /// <summary>Anywhere in the editor, unless a text field has the keyboard.</summary>
    Global,

    /// <summary>Only while the Scene View or the hierarchy has focus, like Unity's scene tools.</summary>
    Scene,
}

internal sealed record EditorCommandInfo(EditorCommand Command, string Label, EditorShortcut Default, CommandScope Scope);

/// <summary>
/// The default binding, scope and label of every command. The defaults follow Unity, so a Unity user's hands already know them.
/// </summary>
internal static class EditorCommands
{
    public const int ShortcutsVersion = 4;

    public static readonly IReadOnlyList<EditorCommandInfo> All =
    [
        new(EditorCommand.FindCommands, "Find commands", new(ImGuiKey.K, Ctrl: true), CommandScope.Global),
        new(EditorCommand.Save, "Save", new(ImGuiKey.S, Ctrl: true), CommandScope.Global),
        new(EditorCommand.Undo, "Undo", new(ImGuiKey.Z, Ctrl: true), CommandScope.Global),
        new(EditorCommand.Redo, "Redo", new(ImGuiKey.Y, Ctrl: true), CommandScope.Global),
        new(EditorCommand.PlayStop, "Play / Stop", new(ImGuiKey.P, Ctrl: true), CommandScope.Global),
        new(EditorCommand.PauseResume, "Pause / Resume", new(ImGuiKey.P, Ctrl: true, Shift: true), CommandScope.Global),
        new(EditorCommand.Step, "Step", new(ImGuiKey.P, Ctrl: true, Alt: true), CommandScope.Global),
        new(EditorCommand.StepFixed, "Fixed step", new(ImGuiKey.P, Ctrl: true, Shift: true, Alt: true), CommandScope.Global),
        new(EditorCommand.FreeCamera, "Free camera in Play", new(ImGuiKey.F8), CommandScope.Global),
        new(EditorCommand.ReleaseCursor, "Release cursor", new(ImGuiKey.F1, Shift: true), CommandScope.Global),
        new(EditorCommand.GameFullscreen, "Game fullscreen", new(ImGuiKey.F11), CommandScope.Global),
        new(EditorCommand.NewEmpty, "New empty node", new(ImGuiKey.N, Ctrl: true, Shift: true), CommandScope.Global),
        new(EditorCommand.ToggleActive, "Toggle active", new(ImGuiKey.A, Shift: true, Alt: true), CommandScope.Global),
        new(EditorCommand.AlignWithView, "Align with view", new(ImGuiKey.F, Ctrl: true, Shift: true), CommandScope.Global),
        new(EditorCommand.MoveToView, "Move to view", new(ImGuiKey.F, Ctrl: true, Alt: true), CommandScope.Global),
        new(EditorCommand.SnapToGrid, "Snap selection to grid", new(ImGuiKey.Backslash, Ctrl: true), CommandScope.Global),
        new(EditorCommand.SnapToSurface, "Snap to surface", new(ImGuiKey.End), CommandScope.Scene),
        new(EditorCommand.SettleSelection, "Drop with physics", new(ImGuiKey.End, Shift: true), CommandScope.Scene),
        new(EditorCommand.Parent, "Parent to active", new(ImGuiKey.G, Ctrl: true), CommandScope.Scene),
        new(EditorCommand.Group, "Group selection", new(ImGuiKey.G, Ctrl: true, Shift: true), CommandScope.Scene),
        new(EditorCommand.Duplicate, "Duplicate", new(ImGuiKey.D, Ctrl: true), CommandScope.Scene),
        new(EditorCommand.Copy, "Copy", new(ImGuiKey.C, Ctrl: true), CommandScope.Scene),
        new(EditorCommand.Paste, "Paste", new(ImGuiKey.V, Ctrl: true), CommandScope.Scene),
        new(EditorCommand.Rename, "Rename", new(ImGuiKey.F2), CommandScope.Scene),
        new(EditorCommand.Delete, "Delete", new(ImGuiKey.Delete), CommandScope.Scene),
        new(EditorCommand.SelectAll, "Select all", new(ImGuiKey.A, Ctrl: true), CommandScope.Scene),
        new(EditorCommand.Focus, "Frame selection", new(ImGuiKey.F), CommandScope.Scene),
        new(EditorCommand.FollowSelection, "Follow selection", new(ImGuiKey.F, Shift: true), CommandScope.Scene),
        new(EditorCommand.ViewTool, "View tool", new(ImGuiKey.Q), CommandScope.Scene),
        new(EditorCommand.MoveTool, "Move tool", new(ImGuiKey.W), CommandScope.Scene),
        new(EditorCommand.RotateTool, "Rotate tool", new(ImGuiKey.E), CommandScope.Scene),
        new(EditorCommand.ScaleTool, "Scale tool", new(ImGuiKey.R), CommandScope.Scene),
        new(EditorCommand.RectTool, "Rect tool", new(ImGuiKey.T), CommandScope.Scene),
        new(EditorCommand.TransformTool, "Transform tool", new(ImGuiKey.Y), CommandScope.Scene),
        new(EditorCommand.TogglePivot, "Pivot / Center", new(ImGuiKey.Z), CommandScope.Scene),
        new(EditorCommand.ToggleSpace, "Local / Global", new(ImGuiKey.X), CommandScope.Scene),
        new(EditorCommand.VertexSnap, "Vertex snap (hold)", new(ImGuiKey.V), CommandScope.Scene),
        new(EditorCommand.Grid, "Toggle grid", new(ImGuiKey.G), CommandScope.Scene),
        new(EditorCommand.View2D, "2D mode", new(ImGuiKey._2), CommandScope.Scene),
        new(EditorCommand.BringForward, "Bring forward", new(ImGuiKey.PageUp, Ctrl: true), CommandScope.Scene),
        new(EditorCommand.SendBackward, "Send backward", new(ImGuiKey.PageDown, Ctrl: true), CommandScope.Scene),
        new(EditorCommand.BringToFront, "Bring to front", new(ImGuiKey.PageUp, Ctrl: true, Shift: true), CommandScope.Scene),
        new(EditorCommand.SendToBack, "Send to back", new(ImGuiKey.PageDown, Ctrl: true, Shift: true), CommandScope.Scene),
        new(EditorCommand.FindHierarchy, "Find in hierarchy", new(ImGuiKey.F, Ctrl: true), CommandScope.Global),
        new(EditorCommand.FindAssets, "Find assets", new(ImGuiKey.L, Ctrl: true), CommandScope.Global),
        new(EditorCommand.ShowInspector, "Show inspector", new(ImGuiKey.I, Ctrl: true), CommandScope.Global),
        new(EditorCommand.NewScene, "New scene", new(ImGuiKey.N, Ctrl: true), CommandScope.Global),
        new(EditorCommand.SaveAll, "Save all scenes", new(ImGuiKey.S, Ctrl: true, Shift: true), CommandScope.Global),
        new(EditorCommand.ShowConsole, "Show console", new(ImGuiKey.C, Ctrl: true, Shift: true), CommandScope.Global),
        new(EditorCommand.Preferences, "Preferences", new(ImGuiKey.Comma, Ctrl: true), CommandScope.Global),
        new(EditorCommand.BuildSettings, "Build settings", new(ImGuiKey.B, Ctrl: true, Shift: true), CommandScope.Global),
    ];

    private static readonly Dictionary<EditorCommand, EditorCommandInfo> ByCommand = All.ToDictionary(info => info.Command);

    public static EditorCommandInfo Info(EditorCommand command) => ByCommand[command];

    public static IEnumerable<EditorCommandInfo> Search(string query, EditorPreferences preferences)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var item in All)
        {
            if (item.Command is EditorCommand.FindCommands or EditorCommand.VertexSnap or EditorCommand.ReleaseCursor) continue;
            var shortcut = preferences.Shortcut(item.Command).ToString();
            if (terms.All(term => TextFilter.Matches(item.Label, term) || TextFilter.Matches(shortcut, term))) yield return item;
        }
    }

    /// <summary>
    /// Drops saved bindings that collide with the binding another command uses, keeping that command's default: the
    /// migration for bindings saved before <see cref="ShortcutsVersion"/>. Repeats until no two commands share a key.
    /// </summary>
    public static void ResolveConflicts(Dictionary<EditorCommand, EditorShortcut> saved)
    {
        while (true)
        {
            var effective = All.Select(info => (info.Command,
                Binding: saved.TryGetValue(info.Command, out var custom) && EditorShortcut.IsSupported(custom.Key) ? custom : info.Default)).ToArray();
            var losers = effective.Where(entry => saved.ContainsKey(entry.Command)
                && effective.Any(other => other.Command != entry.Command && other.Binding == entry.Binding)).Select(entry => entry.Command).ToArray();
            if (losers.Length == 0) return;
            foreach (var command in losers) saved.Remove(command);
        }
    }
}
