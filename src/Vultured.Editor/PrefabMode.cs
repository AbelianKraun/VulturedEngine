using System.Numerics;
using System.Text.Json;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>
/// Library/PrefabMode.json: the prefab a project's editor edits on its own, or null. The window writes what it shows, and
/// follows what the command line writes.
/// </summary>
/// <param name="Node">The node to select once the prefab is open.</param>
/// <param name="Save">What closing does with unsaved changes: true saves them, false drops them, null asks in the window.</param>
internal sealed record PrefabModeState(string? Asset = null, Guid? Node = null, bool? Save = null)
{
    private static string PathFor(Workspace project) => Path.Combine(project.PathOnDisk, "Library", "PrefabMode.json");

    public static DateTime Stamp(Workspace project) => File.GetLastWriteTimeUtc(PathFor(project));

    public static PrefabModeState Read(Workspace project)
    {
        try { return JsonSerializer.Deserialize<PrefabModeState>(Workspace.Read(PathFor(project)), Workspace.Json) ?? new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Write(Workspace project)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathFor(project))!);
        Workspace.Write(PathFor(project), JsonSerializer.Serialize(this, Workspace.Json));
    }
}

/// <summary>Edits a prefab asset on its own: the open document is the prefab, lit by a neutral sun that is not part of it.</summary>
internal sealed partial class EditorApp
{
    private const string LeavePrefabDialog = "Unsaved prefab";
    internal static readonly Vector3 PreviewLightDirection = Vector3.Normalize(new(-.45f, -1, -.6f));
    private static readonly Vector3 PreviewViewDirection = Vector3.Normalize(new(-.7f, -.45f, -1));

    /// <summary>The documents the open prefab was entered from, the scene first.</summary>
    private readonly List<string> _prefabTrail = [];
    /// <summary>Where to go once the user has answered what happens to the unsaved prefab.</summary>
    private string? _leavingPrefab;
    private bool _framePrefab;
    private DateTime _prefabModeStamp;
    private (DateTime Stamp, string? Open)? _prefabModeShown;
    private double _nextPrefabModeSync;

    private bool EditingPrefab => ProjectAssets.IsPrefab(_sceneName);

    private void OpenPrefab(string asset, Guid? node = null)
    {
        asset = asset.Replace('\\', '/');
        if (_prefabTrail.Exists(name => name.Equals(asset, StringComparison.OrdinalIgnoreCase))) LeavePrefab(asset);
        else if (!asset.Equals(_sceneName, StringComparison.OrdinalIgnoreCase))
        {
            var from = _sceneName;
            SwitchScene(asset, additive: false);
            _prefabTrail.Add(from);
            Report($"Editing {asset}");
        }
        if (node is { } id && SceneEditing.Traverse(_editScene.Root).Any(item => item.Id == id)) _selection.Replace(id);
    }

    /// <summary>Goes back to <paramref name="target"/>, after asking about the prefabs with unsaved changes that this closes.</summary>
    private void LeavePrefab(string target)
    {
        if (UnsavedPrefabs(target).Length > 0) _leavingPrefab = target;
        else FinishLeavingPrefab(target);
    }

    /// <summary>The documents that stay open on the way back to <paramref name="target"/>: those it was entered from, and none when it is not in the trail.</summary>
    internal static string[] TrailTo(IReadOnlyList<string> trail, string target) =>
        trail.Contains(target, StringComparer.OrdinalIgnoreCase)
            ? [.. trail.TakeWhile(name => !name.Equals(target, StringComparison.OrdinalIgnoreCase))] : [];

    private string[] UnsavedPrefabs(string target)
    {
        var kept = TrailTo(_prefabTrail, target);
        IEnumerable<string> open = _openScenes.Where(entry => entry.Value.Dirty).Select(entry => entry.Key);
        if (_dirty) open = open.Append(_sceneName);
        return open.Where(name => ProjectAssets.IsPrefab(name) && !name.Equals(target, StringComparison.OrdinalIgnoreCase)
            && !kept.Contains(name, StringComparer.OrdinalIgnoreCase)).ToArray();
    }

    private void FinishLeavingPrefab(string target)
    {
        var trail = TrailTo(_prefabTrail, target);
        SwitchScene(target, additive: false);
        foreach (var name in _openScenes.Keys.Where(ProjectAssets.IsPrefab).Except(trail, StringComparer.OrdinalIgnoreCase).ToArray())
            _openScenes.Remove(name);
        _prefabTrail.Clear();
        if (EditingPrefab) _prefabTrail.AddRange(trail);
        UpdateInstances();
    }

    /// <summary>Brings the instances in the open document up to date with prefabs saved while it was closed.</summary>
    private void UpdateInstances()
    {
        var before = SceneSerializer.Save(_editScene);
        if (SceneSerializer.Save(_project.Prefabs.Resolve(Workspace.Decode(before))) != before) RefreshAssetResources();
    }

    /// <summary>The sun a prefab without one is shown with. It is a transient node, so it is neither saved nor listed.</summary>
    private void AddPreviewLight()
    {
        if (_editScene.SunNode is not null) return;
        var sun = _editScene.CreateSun(PreviewLightDirection, DirectionalLightSettings.Daylight, "Preview light");
        sun.Transient = true;
        _overlays.Add((sun, _editScene));
    }

    private void FramePrefab()
    {
        if (!_framePrefab || _sceneViewSize.X < 2) return;
        _framePrefab = false;
        _viewCamera.ViewBasis = null;
        _viewCamera.LookAt(_viewCamera.Position + PreviewViewDirection);
        Node[] nodes = [.. _editScene.Root.Children.Where(node => !node.Transient)];
        // Also in the 2D mode, which goes back to this view when it is turned off.
        _viewPivot = SceneNavigation.Frame(_viewCamera, WorldBounds(nodes), _sceneViewSize);
        if (View2D) FrameNodes(nodes);
    }

    /// <summary>The trail from the scene to the open prefab, over the scene view.</summary>
    private void DrawPrefabBar()
    {
        ImGui.SetCursorPos(ImGui.GetCursorPos() + new Vector2(8, 4) * Scale);
        ImGui.BeginDisabled(!Editing || _transformDrag is not null);
        ImGui.AlignTextToFramePadding();
        foreach (var name in _prefabTrail.ToArray())
        {
            var prefab = ProjectAssets.IsPrefab(name);
            var label = EditorWidgets.Label(prefab ? EditorIcon.Package : EditorIcon.Layers, DisplayName(DocumentTitle(name)));
            if (EditorWidgets.TextButton($"{label}###trail{name}", Accent, $"Back to {name}")) Try(() => LeavePrefab(name));
            ImGui.SameLine();
            EditorWidgets.ColoredText(Muted, EditorWidgets.Glyph(EditorIcon.ChevronRight));
            ImGui.SameLine();
        }
        ImGui.TextUnformatted(EditorWidgets.Label(EditorIcon.Package, DocumentTitle(_sceneName) + (_dirty ? " *" : "")));
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip($"Assets/{_sceneName}\nThe light is a preview and is not saved.");
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Save, "Save", enabled: _dirty)) Try(Save);
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Check, "Done")) Try(ClosePrefab);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip($"Back to {_prefabTrail.LastOrDefault() ?? _projectHeader.StartupScene}");
        ImGui.EndDisabled();
        ImGui.Dummy(new(0, 2 * Scale));
    }

    private void ClosePrefab() => LeavePrefab(_prefabTrail.LastOrDefault() ?? _projectHeader.StartupScene);

    /// <summary>A scene's name, or the file name of a prefab without its ending.</summary>
    internal static string DocumentTitle(string name) =>
        ProjectAssets.IsPrefab(name) ? Path.GetFileName(name)[..^PrefabAssets.Extension.Length] : name;

    private void DrawLeavePrefab()
    {
        if (_leavingPrefab is not null) ImGui.OpenPopup(LeavePrefabDialog);
        if (!EditorWidgets.BeginDialog(LeavePrefabDialog, 410)) return;
        if (_leavingPrefab is { } target)
        {
            EditorWidgets.WrappedText($"Save the changes to {string.Join(", ", UnsavedPrefabs(target).Select(DocumentTitle))}? Every instance follows a saved prefab.");
            if (EditorWidgets.Dialog("Save", EditorTone.Primary)) Answer(save: true);
            ImGui.SameLine();
            if (EditorWidgets.Dialog("Discard", EditorTone.Danger)) Answer(save: false);
            ImGui.SameLine();
            if (EditorWidgets.CancelDialog()) _leavingPrefab = null;

            void Answer(bool save)
            {
                _leavingPrefab = null;
                Try(() => LeavePrefab(target, save));
            }
        }
        if (_leavingPrefab is null) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void LeavePrefab(string target, bool save)
    {
        if (save) SaveDocuments(UnsavedPrefabs(target)).ThrowIfFailed();
        FinishLeavingPrefab(target);
    }

    /// <summary>Follows <c>prefab_open</c> and <c>prefab_close</c>, and tells them what is open.</summary>
    private void SyncPrefabMode()
    {
        if (_automated || Time.UnscaledTotal < _nextPrefabModeSync) return;
        _nextPrefabModeSync = Time.UnscaledTotal + .25;
        var stamp = PrefabModeState.Stamp(_project);
        if (stamp != _prefabModeStamp)
        {
            // Wait with a command that arrives during Play or a build.
            if (!Editing || _transformDrag is not null) return;
            _prefabModeStamp = stamp;
            var asked = PrefabModeState.Read(_project);
            Try(() =>
            {
                if (asked.Asset is { } asset) OpenPrefab(asset, asked.Node);
                else if (EditingPrefab && _prefabTrail.FirstOrDefault() is var scene)
                {
                    var target = scene ?? _projectHeader.StartupScene;
                    if (asked.Save is { } save) LeavePrefab(target, save);
                    else LeavePrefab(target);
                }
            });
        }
        WritePrefabMode();
    }

    private void WritePrefabMode()
    {
        var open = EditingPrefab ? _sceneName : null;
        // The file is read again only when it or the open prefab changed.
        if (_prefabModeShown == (_prefabModeStamp, open)) return;
        _prefabModeShown = (_prefabModeStamp, open);
        if (PrefabModeState.Read(_project).Asset == open) return;
        try { new PrefabModeState(open).Write(_project); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _prefabModeShown = null;
            return;
        }
        _prefabModeStamp = PrefabModeState.Stamp(_project);
        _prefabModeShown = (_prefabModeStamp, open);
    }
}
