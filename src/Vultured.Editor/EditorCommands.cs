using ImGuiNET;

namespace Vultured.Editor;

/// <summary>
/// The editor's keyboard commands. Preferences store a binding per command by name, so new commands go anywhere in the list.
/// </summary>
internal enum EditorCommand
{
    Save, Undo, Redo, Duplicate, Copy, Paste, Rename, Focus, Grid, PlayStop, PauseResume, Step, Delete, SelectAll, Parent, ReleaseCursor,
    ViewTool, MoveTool, RotateTool, ScaleTool, RectTool, TransformTool, FollowSelection, TogglePivot, ToggleSpace,
    NewEmpty, ToggleActive, AlignWithView, MoveToView, SnapToGrid, VertexSnap, GameFullscreen,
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
    /// <summary>
    /// The defaults' version. Preferences saved under an older one keep their own bindings except those that now take
    /// another command's default: the new default wins.
    /// </summary>
    public const int ShortcutsVersion = 2;

    public static readonly IReadOnlyList<EditorCommandInfo> All =
    [
        new(EditorCommand.Save, "Save", new(ImGuiKey.S, Ctrl: true), CommandScope.Global),
        new(EditorCommand.Undo, "Undo", new(ImGuiKey.Z, Ctrl: true), CommandScope.Global),
        new(EditorCommand.Redo, "Redo", new(ImGuiKey.Y, Ctrl: true), CommandScope.Global),
        new(EditorCommand.PlayStop, "Play / Stop", new(ImGuiKey.P, Ctrl: true), CommandScope.Global),
        new(EditorCommand.PauseResume, "Pause / Resume", new(ImGuiKey.P, Ctrl: true, Shift: true), CommandScope.Global),
        new(EditorCommand.Step, "Step", new(ImGuiKey.P, Ctrl: true, Alt: true), CommandScope.Global),
        new(EditorCommand.ReleaseCursor, "Release cursor", new(ImGuiKey.F1, Shift: true), CommandScope.Global),
        new(EditorCommand.GameFullscreen, "Game fullscreen", new(ImGuiKey.F11), CommandScope.Global),
        new(EditorCommand.NewEmpty, "New empty node", new(ImGuiKey.N, Ctrl: true, Shift: true), CommandScope.Global),
        new(EditorCommand.ToggleActive, "Toggle active", new(ImGuiKey.A, Shift: true, Alt: true), CommandScope.Global),
        new(EditorCommand.AlignWithView, "Align with view", new(ImGuiKey.F, Ctrl: true, Shift: true), CommandScope.Global),
        new(EditorCommand.MoveToView, "Move to view", new(ImGuiKey.F, Ctrl: true, Alt: true), CommandScope.Global),
        new(EditorCommand.SnapToGrid, "Snap selection to grid", new(ImGuiKey.Backslash, Ctrl: true), CommandScope.Global),
        new(EditorCommand.Parent, "Parent to active", new(ImGuiKey.G, Ctrl: true), CommandScope.Scene),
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
    ];

    private static readonly Dictionary<EditorCommand, EditorCommandInfo> ByCommand = All.ToDictionary(info => info.Command);

    public static EditorCommandInfo Info(EditorCommand command) => ByCommand[command];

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
