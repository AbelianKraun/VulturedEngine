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
        DrawNodeCommands(node);
        ImGui.EndPopup();
    }

    /// <summary>The node commands shared by the hierarchy menu and Edit, labelled with the user's current shortcuts.</summary>
    private void DrawNodeCommands(Node? target = null)
    {
        if (target is null) CommandMenuItem(EditorCommand.Rename);
        else if (ImGui.MenuItem("Rename", ShortcutLabel(EditorCommand.Rename), false, target.Parent is not null)) BeginRename(target.Id);
        CommandMenuItem(EditorCommand.Duplicate);
        CommandMenuItem(EditorCommand.Copy);
        CommandMenuItem(EditorCommand.Paste, "Paste as child");
        CommandMenuItem(EditorCommand.Group);
        if (ImGui.BeginMenu("Sprite order", SpriteOrder.Targets(SelectedInEditScene()).Length > 0))
        {
            DrawOrderCommands();
            ImGui.EndMenu();
        }
        CommandMenuItem(EditorCommand.SettleSelection);
        if (ImGui.MenuItem("Export as glTF…", "", false, Editing && SelectedSubtrees().Length > 0)) ShowExportDialog(selection: true);
        ImGui.Separator();
        CommandMenuItem(EditorCommand.Delete);
    }

    private string ShortcutLabel(EditorCommand command) => _preferences.Shortcut(command).ToString();

    private void BeginRename(Guid id)
    {
        var node = SceneEditing.Find(_editScene, id);
        if (node.Parent is null) return;
        _hierarchyOpen = true;
        _hierarchySearch = "";
        _selection.Replace(id);
        _renaming = id;
        _renameText = node.Name;
        _renameFocus = true;
    }

    private const string NodeNameRule = "Use 1–120 printable characters.";

    private void DrawRenameField(Node node)
    {
        ImGui.SetNextItemWidth(-1);
        if (_renameFocus)
        {
            ImGui.SetKeyboardFocusHere();
            _renameFocus = false;
        }
        var entered = EditorWidgets.InputText("##rename", ref _renameText, 481,
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        var valid = SceneEditing.IsValidName(_renameText);
        if (!valid)
        {
            EditorWidgets.OutlineInvalid();
            if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip(NodeNameRule);
        }
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) _renaming = null;
        else if (entered && !valid) _renameFocus = true;
        else if (entered || ImGui.IsItemDeactivated())
        {
            _renaming = null;
            if (!valid) Report($"{node.Name} keeps its name. {NodeNameRule}", error: true);
            if (!valid || _renameText.Trim() == node.Name) return;
            Try(() => MutateNode($"Rename {node.Name}", node, () => SceneEditing.Update(_editScene, node.Id, name: _renameText)));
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
            // A scripted run leaves the clipboard of the person at the computer alone.
            if (!_automated) ImGui.SetClipboardText(_clipboard);
            Report($"Copied {targets.Length} object(s)");
        });
    }

    private Node[] SelectedSubtrees()
    {
        var nodes = SceneEditing.Traverse(_editScene.Root)
            .Where(node => node.Parent is not null && _selection.Ids.Contains(node.Id)).ToArray();
        return EditorSelection.Roots(nodes, nodes.Select(node => node.Id).ToHashSet()).ToArray();
    }

    private void SelectAll() => _selection.Replace(HierarchyFilter.Selectable(_editScene.Root,
        _hierarchyVisible ? _hierarchySearch : ""));

    private void GroupSelection()
    {
        var roots = SelectedSubtrees();
        Try(() => Mutate($"Group {roots.Length} objects", () =>
        {
            var group = EditorSelection.GroupSiblings(roots);
            _hierarchySearch = "";
            _selection.Replace(group.Id);
        }));
    }

    /// <summary>Moves the other selected nodes under the active one, the node selected last, like dropping them on it in the hierarchy.</summary>
    private void ParentSelectionToActive()
    {
        if (_selection.Active is not { } id) return;
        var parent = SceneEditing.Find(_editScene, id);
        var children = SelectedSubtrees().Where(node => node != parent).ToArray();
        Reparent(children, parent, children.Length == 1 ? $"Parent {children[0].Name} to {parent.Name}" : $"Parent {children.Length} objects to {parent.Name}");
    }

    private void Reparent(Node[] nodes, Node parent, string step)
    {
        if (nodes.Length == 0) return;
        Try(() => Mutate(step, () =>
        {
            foreach (var node in nodes) SceneEditing.Reparent(_editScene, node.Id, parent.Id);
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
        if ((NodeClipboard.ReadGroup(_automated ? null : SystemClipboard()) ?? NodeClipboard.ReadGroup(_clipboard)) is not { } copies)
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
