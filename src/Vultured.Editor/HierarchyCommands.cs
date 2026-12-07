using System.Runtime.InteropServices;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private string? _clipboard;
    private Guid? _renaming;
    private string _renameText = "";
    private bool _renameFocus;

    private void DrawNodeMenu(Node node)
    {
        if (!EditorWidgets.BeginPopupContextItem()) return;
        if (!_selection.Ids.Contains(node.Id)) _selection.Replace(node.Id);
        var child = node.Parent is not null;
        DrawNodeCommands(child, child ? node.Id : null);
        ImGui.EndPopup();
    }

    /// <summary>The node commands shared by the hierarchy menu and Edit, labelled with the user's current shortcuts.</summary>
    private void DrawNodeCommands(bool enabled, Guid? renameTarget)
    {
        if (ImGui.MenuItem("Rename", ShortcutLabel(EditorCommand.Rename), false, renameTarget is not null)) BeginRename(renameTarget!.Value);
        if (ImGui.MenuItem("Duplicate", ShortcutLabel(EditorCommand.Duplicate), false, enabled)) DuplicateSelection();
        if (ImGui.MenuItem("Copy", ShortcutLabel(EditorCommand.Copy), false, enabled)) CopySelection();
        if (ImGui.MenuItem("Paste as child", ShortcutLabel(EditorCommand.Paste))) Paste();
        ImGui.Separator();
        if (ImGui.MenuItem("Delete", ShortcutLabel(EditorCommand.Delete), false, enabled)) RequestGroupDelete();
    }

    private string ShortcutLabel(EditorCommand command) => _preferences.Shortcut(command).ToString();

    private void BeginRename(Guid id)
    {
        var node = SceneEditing.Find(_editScene, id);
        if (node.Parent is null) return;
        _selection.Replace(id);
        _renaming = id;
        _renameText = node.Name;
        _renameFocus = true;
    }

    private void DrawRenameField(Node node)
    {
        ImGui.SetNextItemWidth(-1);
        if (_renameFocus)
        {
            ImGui.SetKeyboardFocusHere();
            _renameFocus = false;
        }
        var entered = EditorWidgets.InputText("##rename", ref _renameText, 121,
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) _renaming = null;
        else if (entered || ImGui.IsItemDeactivated())
        {
            _renaming = null;
            if (_renameText.Trim() == node.Name) return;
            Try(() => MutateNode($"Rename {node.Name}", node, () => SceneEditing.Update(_editScene, node.Id, name: _renameText)));
            _inspected = null;
        }
    }

    private void DuplicateSelection()
    {
        var targets = SelectedSubtrees();
        if (targets.Length == 0) return;
        Try(() => Mutate(targets.Length == 1 ? $"Duplicate {targets[0].Name}" : $"Duplicate {targets.Length} objects", () =>
        {
            var copies = NodeClipboard.Duplicate(_editScene, targets);
            _graphics.Bind(_editScene);
            _selection.Replace(copies.Select(copy => copy.Id).ToArray());
        }));
    }

    private void CopySelection()
    {
        var targets = SelectedSubtrees();
        if (targets.Length == 0) return;
        Try(() =>
        {
            _clipboard = NodeClipboard.Copy(_editScene, targets);
            ImGui.SetClipboardText(_clipboard);
            Report($"Copied {targets.Length} object(s)");
        });
    }

    private Node[] SelectedSubtrees()
    {
        var nodes = SceneEditing.Traverse(_editScene.Root)
            .Where(node => node.Parent is not null && _selection.Ids.Contains(node.Id)).ToArray();
        return EditorSelection.Roots(nodes, nodes.Select(node => node.Id).ToHashSet()).ToArray();
    }

    private void SelectAll() =>
        _selection.Replace([.. SceneEditing.Traverse(_editScene.Root).Where(node => node.Parent is not null && !node.Transient).Select(node => node.Id)]);

    /// <summary>Moves the other selected nodes under the active one, the node selected last, like dropping them on it in the hierarchy.</summary>
    private void ParentSelectionToActive()
    {
        if (_selection.Active is not { } id) return;
        var parent = SceneEditing.Find(_editScene, id);
        var children = SelectedSubtrees().Where(node => node != parent).ToArray();
        if (children.Length == 0) return;
        Try(() => Mutate(children.Length == 1 ? $"Parent {children[0].Name} to {parent.Name}" : $"Parent {children.Length} objects to {parent.Name}", () =>
        {
            foreach (var child in children) SceneEditing.Reparent(_editScene, child.Id, id);
        }));
    }

    private void RequestGroupDelete()
    {
        var targets = SelectedSubtrees();
        if (targets.Length != 0) _pendingDelete = targets.Select(node => node.Id).ToArray();
    }

    /// <summary>Pastes a node copied in this or another editor, falling back to the last copy here when the system clipboard holds other text.</summary>
    private void Paste()
    {
        if ((NodeClipboard.ReadGroup(SystemClipboard()) ?? NodeClipboard.ReadGroup(_clipboard)) is not { } copies)
        {
            Report("The clipboard holds no copied node.");
            return;
        }
        Try(() => Mutate(copies.Length == 1 ? $"Paste {copies[0].Name}" : $"Paste {copies.Length} objects", () =>
        {
            foreach (var copy in copies) NodeClipboard.Paste(_editScene, _selection.Active, copy);
            _graphics.Bind(_editScene);
            _selection.Replace(copies.Select(copy => copy.Id).ToArray());
        }));
    }

    // ImGui.GetClipboardText dereferences the null that ImGui returns for an empty or non-text clipboard.
    private static unsafe string? SystemClipboard()
    {
        var text = ImGuiNative.igGetClipboardText();
        return text is null ? null : Marshal.PtrToStringUTF8((nint)text);
    }
}
