using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private ProjectForm? _projectForm;
    private bool _showProjectForm;
    private bool _showNewScene;
    private string _projectFormTitle = "";
    public Workspace? NextProject { get; private set; }

    private void DrawEditMenu()
    {
        if (!EditorWidgets.BeginMenu("Edit", Editing)) return;
        if (ImGui.MenuItem("Undo", ShortcutLabel(EditorCommand.Undo))) Try(() => Undo(redo: false));
        if (ImGui.MenuItem("Redo", ShortcutLabel(EditorCommand.Redo))) Try(() => Undo(redo: true));
        ImGui.Separator();
        var selected = _selection.Ids.Count > 0;
        var rename = _selection.Active is { } id && SceneEditing.Find(_editScene, id).Parent is not null ? id : (Guid?)null;
        DrawNodeCommands(selected, rename);
        ImGui.Separator();
        if (ImGui.MenuItem("Select all", ShortcutLabel(EditorCommand.SelectAll))) SelectAll();
        if (ImGui.MenuItem("Parent to active", ShortcutLabel(EditorCommand.Parent), false, _selection.Ids.Count > 1)) ParentSelectionToActive();
        if (_selection.Ids.Count <= 1 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            EditorWidgets.SetTooltip("Select the children, then the new parent last.");
        if (ImGui.MenuItem("Frame selection", ShortcutLabel(EditorCommand.Focus), false, selected)) FrameNodes(SelectedInView());
        if (ImGui.MenuItem("Follow selection", ShortcutLabel(EditorCommand.FollowSelection), false, selected)) StartFollowing();
        ImGui.Separator();
        if (ImGui.MenuItem("New empty node", ShortcutLabel(EditorCommand.NewEmpty))) CreateEmptyNode();
        if (ImGui.MenuItem("Toggle active", ShortcutLabel(EditorCommand.ToggleActive), false, selected)) ToggleSelectionActive();
        if (ImGui.MenuItem("Align with view", ShortcutLabel(EditorCommand.AlignWithView), false, selected)) AlignWithView();
        if (ImGui.MenuItem("Move to view", ShortcutLabel(EditorCommand.MoveToView), false, selected)) MoveToView();
        if (ImGui.MenuItem("Snap selection to grid", ShortcutLabel(EditorCommand.SnapToGrid), false, selected)) SnapSelectionToGrid();
        ImGui.EndMenu();
    }

    private void DrawFileMenu()
    {
        if (ImGui.BeginMenuBar())
        {
            if (EditorWidgets.BeginMenu("File"))
            {
                if (ImGui.MenuItem("New project...", "", false, Editing)) ShowProjectForm(create: true);
                if (ImGui.MenuItem("Open project...", "", false, Editing)) ShowProjectForm(create: false);
                ImGui.Separator();
                if (ImGui.MenuItem("New scene...", "", false, Editing)) _showNewScene = true;
                if (EditorWidgets.BeginMenu("Open scene", Editing))
                {
                    foreach (var scene in _project.ListScenes())
                        if (ImGui.MenuItem(scene, "", scene == _sceneName))
                            Try(() => SwitchScene(scene, additive: false));
                    ImGui.EndMenu();
                }
                if (ImGui.MenuItem("Save", ShortcutLabel(EditorCommand.Save), false, Editing)) Try(Save);
                if (ImGui.MenuItem("Save all scenes", "", false, Editing)) Try(SaveAllScenes);
                ImGui.Separator();
                if (ImGui.MenuItem("Open in IDE")) Try(() => ProjectIde.Open(_project));
                ImGui.EndMenu();
            }
            DrawEditMenu();
            DrawViewMenu();
            ImGui.EndMenuBar();
        }

        if (_showProjectForm)
        {
            ImGui.OpenPopup(_projectFormTitle);
            _showProjectForm = false;
        }
        if (_projectForm is not null && ImGui.IsPopupOpen(_projectFormTitle))
            ImGui.SetNextWindowSize(new Vector2(620 * Scale, 0), ImGuiCond.Appearing);
        if (_projectForm is not null && EditorWidgets.BeginPopupModal(_projectFormTitle, ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (_projectForm.Draw() is { } project)
            {
                NextProject = project;
                ImGui.CloseCurrentPopup();
                CommitTransformDrag();
                if (HasUnsavedScenes) _confirmClose = true;
                else
                {
                    _allowClose = true;
                    Window.Close();
                }
            }
            ImGui.SameLine();
            if (EditorWidgets.Dialog("Cancel")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        if (_showNewScene)
        {
            ImGui.OpenPopup("New scene");
            _showNewScene = false;
        }
        if (EditorWidgets.BeginPopupModal("New scene", ImGuiWindowFlags.AlwaysAutoResize))
        {
            EditorWidgets.InputText("Scene name", ref _newScene, 64);
            if (EditorWidgets.Action("Create"))
            {
                CreateScene();
                if (_newScene.Length == 0) ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (EditorWidgets.Dialog("Cancel")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

    private void ShowProjectForm(bool create)
    {
        _projectForm = new(create, create ? Directory.GetParent(_project.PathOnDisk)?.FullName ?? _project.PathOnDisk : _project.PathOnDisk);
        _projectFormTitle = create ? "New project" : "Open project";
        _showProjectForm = true;
    }
}
