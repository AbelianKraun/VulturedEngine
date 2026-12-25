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
    /// <summary>Whether <see cref="NextProject"/> was made just now, so a cancelled close says where it is.</summary>
    private bool _createdProject;

    private void DrawEditMenu()
    {
        if (!EditorWidgets.BeginMenu("Edit")) return;
        CommandMenuItem(EditorCommand.FindCommands, "Find commands…");
        CommandMenuItem(EditorCommand.FindHierarchy);
        CommandMenuItem(EditorCommand.FindAssets);
        ImGui.Separator();
        CommandMenuItem(EditorCommand.Undo);
        CommandMenuItem(EditorCommand.Redo);
        ImGui.Separator();
        DrawNodeCommands();
        ImGui.Separator();
        CommandMenuItem(EditorCommand.SelectAll);
        CommandMenuItem(EditorCommand.Parent);
        CommandMenuItem(EditorCommand.Focus);
        CommandMenuItem(EditorCommand.FollowSelection);
        ImGui.Separator();
        CommandMenuItem(EditorCommand.NewEmpty);
        CommandMenuItem(EditorCommand.ToggleActive);
        CommandMenuItem(EditorCommand.AlignWithView);
        CommandMenuItem(EditorCommand.MoveToView);
        CommandMenuItem(EditorCommand.SnapToGrid);
        CommandMenuItem(EditorCommand.SnapToSurface);
        ImGui.MenuItem("Physics placement…", "", ref _placementOpen);
        ImGui.MenuItem("Face…", "", ref _faceOpen);
        if (ImGui.MenuItem("Animator…", "", _animatorOpen))
        {
            if (_animatorOpen) _animatorOpen = false;
            else OpenAnimator(null);
        }
        if (ImGui.MenuItem("Rig editor…", "", _rigOpen))
        {
            if (_rigOpen) _rigOpen = false;
            else Try(() => OpenRig(null));
        }
        ImGui.EndMenu();
    }

    private void DrawFileMenu()
    {
        if (ImGui.BeginMenuBar())
        {
            ImGui.SetCursorPosY((ImGui.GetFrameHeight() - 19 * Scale) / 2);
            EditorWidgets.BrandMark(19);
            if (ImGui.GetIO().DisplaySize.X > 500 * Scale)
            {
                ImGui.PushFont(EditorFonts.Semibold);
                ImGui.TextUnformatted("Vultured");
                ImGui.PopFont();
            }
            ImGui.Separator();
            if (EditorWidgets.BeginMenu("File"))
            {
                if (ImGui.MenuItem("New project…", "", false, Editing)) ShowProjectForm(create: true);
                if (ImGui.MenuItem("Open project…", "", false, Editing)) ShowProjectForm(create: false);
                if (ImGui.MenuItem("Save project as template…", "", false, Editing)) ShowTemplateDialog();
                ImGui.Separator();
                CommandMenuItem(EditorCommand.NewScene, "New scene…");
                if (EditorWidgets.BeginMenu("Open scene", Editing))
                {
                    if (ImGui.IsWindowAppearing()) Try(() => _scenes = _project.ListScenes());
                    foreach (var scene in SceneNames().ToArray())
                        if (ImGui.MenuItem(scene, "", scene == _sceneName))
                            Try(() => GoToScene(scene));
                    ImGui.EndMenu();
                }
                CommandMenuItem(EditorCommand.Save);
                CommandMenuItem(EditorCommand.SaveAll);
                if (ImGui.MenuItem("Recovery copies…", "", false, Editing && _recovery is not null))
                    Try(() => { RefreshRecovery(); _showRecovery = true; });
                if (ImGui.MenuItem("Export as glTF…", "", false, Editing)) ShowExportDialog(selection: _selection.Ids.Count > 0);
                CommandMenuItem(EditorCommand.BuildSettings, "Build settings…");
                ImGui.Separator();
                if (ImGui.MenuItem("Open save games folder"))
                    Try(() =>
                    {
                        var folder = EditorTools.SaveStorage(_project.Settings).Location;
                        Directory.CreateDirectory(folder);
                        AssetLocation.Open(folder, folder: true);
                    });
                if (ImGui.MenuItem("Open in IDE")) Try(() => ProjectIde.Open(_project));
                ImGui.EndMenu();
            }
            DrawEditMenu();
            DrawViewMenu();
            DrawDocumentTitle();
            ImGui.EndMenuBar();
        }

        if (_showProjectForm)
        {
            ImGui.OpenPopup(_projectFormTitle);
            _showProjectForm = false;
        }
        if (_projectForm is not null && EditorWidgets.BeginDialog(_projectFormTitle, _projectForm.Creates ? 900 : 540))
        {
            if (_projectForm.Draw(380 * Scale, cancel: true) is { } project)
            {
                (NextProject, _createdProject) = (project, _projectForm.Creates);
                ImGui.CloseCurrentPopup();
                CommitTransformDrag();
                CommitTerrainStroke();
                Try(SaveRig);
                MarkMissingFiles();
                if (UnsavedWork().Count > 0) _confirmClose = true;
                else
                {
                    _allowClose = true;
                    Window.Close();
                }
            }
            if (_projectForm.Cancelled) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        else if (_projectForm is { } closed)
        {
            closed.Close();
            _projectForm = null;
        }
        DrawTemplateDialog();
        DrawExportDialog();
        if (_showNewScene)
        {
            ImGui.OpenPopup("New scene");
            _showNewScene = false;
        }
        if (EditorWidgets.BeginDialog("New scene", 400))
        {
            ImGui.TextUnformatted("Scene name");
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            var enter = EditorWidgets.InputTextWithHint("##sceneName", "Name of the new scene", ref _newScene, 65,
                ImGuiInputTextFlags.EnterReturnsTrue);
            var name = _newScene.Trim();
            var issue = !Workspace.IsValidName(name) ? "Use letters, digits, hyphens or underscores. Start with a letter or digit and avoid reserved names."
                : _scenes.Contains(name, StringComparer.OrdinalIgnoreCase) ? "A scene with this name already exists." : null;
            if (issue is not null && name.Length > 0)
            {
                EditorWidgets.OutlineInvalid();
                EditorWidgets.ErrorText(issue);
            }
            if (EditorWidgets.Dialog("Create scene", EditorTone.Primary, issue is null) || enter && issue is null)
            {
                CreateScene();
                if (_newScene.Length == 0) ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (EditorWidgets.CancelDialog())
            {
                _newScene = "";
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
    }

    private void ShowProjectForm(bool create)
    {
        _projectForm = new(create ? new TemplatePicker(_templates, TemplatePreviews, _shutdown.Token) : null, create ? Directory.GetParent(_project.PathOnDisk)?.FullName ?? _project.PathOnDisk : _project.PathOnDisk);
        _projectFormTitle = create ? "New project" : "Open project";
        _showProjectForm = true;
    }
}
