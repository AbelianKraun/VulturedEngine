using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private sealed record OpenDocument(Scene Scene, string Revision, EditHistory History, EditorSelection Selection)
    {
        public bool Dirty => History.IsDirty;
    }

    private readonly Dictionary<string, OpenDocument> _openScenes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _additiveScenes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(Node Root, Scene Source)> _overlays = [];

    private bool HasUnsavedScenes => _dirty || _openScenes.Values.Any(document => document.Dirty);

    /// <summary>What closing the editor would lose, as sentences for the dialog that asks. The rig saves itself, so it counts only when that failed.</summary>
    private List<string> UnsavedWork()
    {
        var unsaved = new List<string>();
        if (HasUnsavedScenes) unsaved.Add("Open scenes or prefabs have unsaved changes.");
        if (SlicerDirty) unsaved.Add($"The regions of {_slicerKey} in the Sprite slicer are not applied.");
        if (_rigUnsaved) unsaved.Add($"The sprite rig {_rigKey} could not be saved.");
        return unsaved;
    }

    private OpenDocument CurrentDocument() => new(_editScene, _revision, _history, _selection);

    private void SwitchScene(string name, bool additive)
    {
        if (name.Equals(_sceneName, StringComparison.OrdinalIgnoreCase)) return;
        CommitTerrainStroke();
        // The scene that stays open in memory keeps its objects where they were.
        FinishDrop(keep: false);
        var document = _openScenes.TryGetValue(name, out var saved) ? saved : ReadDocument(name);
        if (!document.Dirty && _project.GetRevision(name) != document.Revision) document = ReadDocument(name);
        _project.LoadBakes(document.Scene);
        _graphics.Bind(document.Scene);
        _graphics.ApplyTerrain(document.Scene);
        CommitTransformDrag();
        _history.EndGesture();
        ResetAnimationPreviews();
        StopAudioPreview();
        ClearOverlays();
        _openScenes[_sceneName] = CurrentDocument();
        _openScenes.Remove(name);
        if (additive)
        {
            _additiveScenes.Add(_sceneName);
            _additiveScenes.Add(name);
        }
        (_editScene, _revision, _history, _selection) = document;
        Scene = _editScene;
        _sceneName = name;
        ResetView();
        LoadViewBookmarks();
        PruneSelection();
        if (EditingPrefab) _framePrefab = true;
        else _prefabTrail.Clear();
        _changedOnDisk = false;
        _hierarchySearch = "";
        _activeField = null;
        _lastPaint = null;
        _textureSample = null;
        _renaming = null;
        _renameFocus = false;
        _transformDrag = null;
        _marquee = null;
        _draggedNode = null;
        _colliderEdit = null;
        _colliderMeshes.Clear();
        RefreshOverlays();
        Report($"Opened {name}");
    }

    /// <summary>Opens a scene the user chose, after asking about an unsaved prefab.</summary>
    private void GoToScene(string name)
    {
        if (EditingPrefab) LeavePrefab(name);
        else SwitchScene(name, additive: false);
    }

    private OpenDocument ReadDocument(string name)
    {
        var file = _project.Load(name);
        return new(file.Scene, file.Revision, CreateHistory(file.Scene), new EditorSelection());
    }

    private IEnumerable<SceneFile> AdditiveSceneFiles() => _additiveScenes
        .Where(name => !name.Equals(_sceneName, StringComparison.OrdinalIgnoreCase) && _openScenes.ContainsKey(name))
        .Order(StringComparer.OrdinalIgnoreCase)
        .Select(name => new SceneFile(name, _openScenes[name].Scene, _openScenes[name].Revision));

    private void ClearOverlays()
    {
        foreach (var (overlay, _) in _overlays)
        {
            overlay.Parent?.Remove(overlay);
            _graphics.ReleasePaint(overlay);
        }
        _overlays.Clear();
    }

    private void RefreshOverlays()
    {
        if (EditingPrefab)
        {
            ClearOverlays();
            AddPreviewLight();
            return;
        }
        var overlays = new List<(Node Root, Scene Source)>();
        foreach (var file in AdditiveSceneFiles())
        {
            var scene = new Scene();
            scene.Root.Add(Workspace.CopyLayer(file));
            _project.Prefabs.Resolve(scene);
            _graphics.Bind(scene);
            var group = scene.Root.Children[0];
            group.Transient = true;
            overlays.Add((group, scene));
        }
        ClearOverlays();
        foreach (var (group, source) in overlays) _overlays.Add((_editScene.Root.Add(group), source));
    }

    private void CheckInactiveScenes()
    {
        var refresh = false;
        foreach (var (name, document) in _openScenes.ToArray())
        {
            if (document.Dirty) continue;
            if (!File.Exists(_project.ScenePath(name)))
            {
                _openScenes.Remove(name);
                refresh |= _additiveScenes.Remove(name);
                continue;
            }
            if (_project.GetRevision(name) == document.Revision) continue;
            _openScenes[name] = ReadDocument(name);
            refresh |= _additiveScenes.Contains(name);
        }
        if (refresh) RefreshOverlays();
    }

    private void SaveAllScenes() => SaveDocuments([.. _openScenes.Keys, _sceneName]);

    private void SaveDocuments(IReadOnlyCollection<string> names)
    {
        if (names.Contains(_sceneName)) Save();
        foreach (var name in names)
        {
            if (!_openScenes.TryGetValue(name, out var document) || !document.Dirty) continue;
            var revision = _project.Save(name, document.Scene, document.Revision);
            document.History.MarkSaved(document.Scene);
            _openScenes[name] = document with { Revision = revision };
        }
    }

    private void DrawOpenScenes()
    {
        foreach (var scene in _scenes)
        {
            var active = scene == _sceneName;
            var opened = _openScenes.TryGetValue(scene, out var document);
            var modified = active ? _dirty : document?.Dirty == true;
            var suffix = _additiveScenes.Contains(scene) ? " +" : opened ? " (open)" : "";
            if (scene == _projectHeader.StartupScene) suffix += " (startup)";
            ImGui.PushID(scene);
            if (EditorWidgets.SelectionRow(GitBadge(_project.ScenePath(scene)) + scene + suffix + (modified ? " *" : ""), active) && !active)
                Try(() => GoToScene(scene));
            if (EditorWidgets.BeginPopupContextItem("Scene actions"))
            {
                if (_gitRepository is not null && ImGui.MenuItem("Source control history"))
                    SelectGitFile(_project.ScenePath(scene));
                if (ImGui.MenuItem("Open additively", "", false, !EditingPrefab && (!active || !_additiveScenes.Contains(scene))))
                    Try(() =>
                    {
                        if (active) { _additiveScenes.Add(scene); RefreshOverlays(); }
                        else SwitchScene(scene, additive: true);
                    });
                if (ImGui.MenuItem("Show alongside active scene", "", _additiveScenes.Contains(scene), opened))
                    Try(() =>
                    {
                        if (!_additiveScenes.Remove(scene)) _additiveScenes.Add(scene);
                        RefreshOverlays();
                    });
                if (ImGui.MenuItem("Close scene", "", false, opened && !modified))
                    Try(() =>
                    {
                        _openScenes.Remove(scene);
                        _additiveScenes.Remove(scene);
                        RefreshOverlays();
                    });
                ImGui.EndPopup();
            }
            ImGui.PopID();
        }
        if (_openScenes.Count > 0 && EditorWidgets.Action("Save all scenes")) Try(SaveAllScenes);
    }
}
