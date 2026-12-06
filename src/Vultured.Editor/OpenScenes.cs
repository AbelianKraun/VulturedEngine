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
    private readonly List<PointLight> _visiblePoints = [];
    private readonly List<SpotLight> _visibleSpots = [];
    private readonly List<RectLight> _visibleRectangles = [];

    protected override (List<PointLight> Points, List<SpotLight> Spots, List<RectLight> Rectangles) RenderLights
    {
        get
        {
            if (_play is not null || _overlays.Count == 0) return base.RenderLights;
            _visiblePoints.Clear();
            _visibleSpots.Clear();
            _visibleRectangles.Clear();
            AddLights(_editScene);
            foreach (var (_, layer) in _overlays) AddLights(layer);
            return (_visiblePoints, _visibleSpots, _visibleRectangles);
        }
    }

    private void AddLights(Scene scene)
    {
        _visiblePoints.AddRange(scene.PointLights);
        _visibleSpots.AddRange(scene.SpotLights);
        _visibleRectangles.AddRange(scene.RectLights);
    }

    private bool HasUnsavedScenes => _dirty || _openScenes.Values.Any(document => document.Dirty);

    private OpenDocument CurrentDocument() => new(_editScene, _revision, _history, _selection);

    private void SwitchScene(string name, bool additive)
    {
        if (name.Equals(_sceneName, StringComparison.OrdinalIgnoreCase)) return;
        var document = _openScenes.TryGetValue(name, out var saved) ? saved : ReadDocument(name);
        if (!document.Dirty && _project.GetRevision(name) != document.Revision) document = ReadDocument(name);
        _project.LoadBakes(document.Scene);
        _graphics.Bind(document.Scene);
        _graphics.ApplyTerrain(document.Scene);
        CommitTransformDrag();
        _history.EndGesture();
        ResetAnimationPreview();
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
        _changedOnDisk = false;
        _inspected = null;
        _activeField = null;
        _lastPaint = null;
        _textureSample = null;
        _renaming = null;
        _transformDrag = null;
        _marquee = null;
        _draggedNode = null;
        _colliderEdit = null;
        _colliderMeshes.Clear();
        RefreshOverlays();
        Report($"Opened {name}");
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
        var overlays = new List<(Node Root, Scene Source)>();
        foreach (var file in AdditiveSceneFiles())
        {
            var scene = new Scene();
            scene.Root.Add(Workspace.CopyLayer(file));
            scene.PointLights.AddRange(file.Scene.PointLights);
            scene.SpotLights.AddRange(file.Scene.SpotLights);
            scene.RectLights.AddRange(file.Scene.RectLights);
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

    private void SaveAllScenes()
    {
        Save();
        foreach (var (name, document) in _openScenes.ToArray())
        {
            if (!document.Dirty) continue;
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
            ImGui.PushID(scene);
            if (EditorWidgets.SelectionRow(GitBadge(_project.ScenePath(scene)) + scene + suffix + (modified ? " *" : ""), active) && !active)
                Try(() => SwitchScene(scene, additive: false));
            if (EditorWidgets.BeginPopupContextItem("Scene actions"))
            {
                if (_gitRepository is not null && ImGui.MenuItem("Source control history"))
                    SelectGitFile(_project.ScenePath(scene));
                if (ImGui.MenuItem("Open additively", "", false, !active || !_additiveScenes.Contains(scene)))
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
