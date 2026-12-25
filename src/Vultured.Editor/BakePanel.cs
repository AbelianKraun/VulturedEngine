using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private enum BakeKind { Navigation, Occlusion, Lightmaps }

    private sealed class BakeProgress : IProgress<float>
    {
        private float _value;
        public float Value => Volatile.Read(ref _value);
        public void Report(float value)
        {
            var old = Value;
            while (value > old)
            {
                var current = Interlocked.CompareExchange(ref _value, value, old);
                if (current == old) return;
                old = current;
            }
        }
    }

    private sealed record BakeJob(Scene Scene, string Name, string Snapshot, BakeKind Kind, CancellationTokenSource Cancel,
        BakeProgress Progress, Task<(object Result, byte[] Bytes)> Task);

    private BakeJob? _bakeJob;
    private string? _bakeStatus;

    private void DrawBakePanel()
    {
        FinishBake();
        UpdateReflectionBake();
        if (!_bakeOpen) return;
        if (_inspectorDockId != 0) ImGui.SetNextWindowDockID(_inspectorDockId, ImGuiCond.FirstUseEver);
        if (!EditorWidgets.BeginPanel(EditorDock.Bake, ref _bakeOpen))
        {
            EditorWidgets.EndPanel();
            return;
        }

        var settings = _editScene.Baking;
        var navigation = settings.Navigation;
        var occlusion = settings.Occlusion;
        var lightmaps = settings.Lightmaps;
        ImGui.BeginDisabled(!Editing || _bakeJob is not null || _reflectionBake is not null || _transformDrag is not null);
        ImGui.PushItemWidth(MathF.Min(155, ImGui.GetContentRegionAvail().X * 0.43f));
        EditorWidgets.Section(EditorIcon.Spline, "Navigation");
        Float("navigation cell size", "Cell size (m)##nav", navigation.CellSize, 0.02f, 20, (s, v) => s with { Navigation = s.Navigation with { CellSize = v } });
        Float("navigation agent radius", "Agent radius (m)", navigation.AgentRadius, 0, 20, (s, v) => s with { Navigation = s.Navigation with { AgentRadius = v } });
        Float("navigation agent height", "Agent height (m)", navigation.AgentHeight, 0.05f, 20, (s, v) => s with { Navigation = s.Navigation with { AgentHeight = v } });
        Float("navigation maximum step", "Maximum step (m)", navigation.MaxStep, 0, 10, (s, v) => s with { Navigation = s.Navigation with { MaxStep = v } });
        Float("navigation max slope", "Max slope (°)", navigation.MaxSlope, 0, 89, (s, v) => s with { Navigation = s.Navigation with { MaxSlope = v } });
        Toggle("Walk on the terrain", navigation.Terrain, v => Edit(s => s with { Navigation = s.Navigation with { Terrain = v } }));
        ImGui.SetItemTooltip("Includes the landscape without its holes. A large terrain needs a coarser cell size.");
        Toggle("Show navmesh", settings.ShowNavigation, v => Edit(s => s with { ShowNavigation = v }));
        if (EditorWidgets.Toolbar(EditorIcon.Flame, "Bake navmesh", EditorTone.Primary)) Try(() => StartBake(BakeKind.Navigation));
        if (_editScene.Navigation.Mesh is { } nav)
            ImGui.TextUnformatted(FormattableString.Invariant($"{nav.Polygons.Length:N0} polygons, {nav.RegionCount} regions"));

        EditorWidgets.Section(EditorIcon.Layers, "Occlusion");
        Float("occlusion cell size", "Cell size (m)##pvs", occlusion.CellSize, 0.1f, 100, (s, v) => s with { Occlusion = s.Occlusion with { CellSize = v } });
        Toggle("Use baked occlusion", settings.OcclusionEnabled, v => Edit(s => s with { OcclusionEnabled = v }));
        if (EditorWidgets.Toolbar(EditorIcon.Flame, "Bake occlusion", EditorTone.Primary)) Try(() => StartBake(BakeKind.Occlusion));
        if (_editScene.Occlusion is { } pvs)
            ImGui.TextUnformatted(FormattableString.Invariant($"{pvs.Cells.Length:N0} cells with occlusion, {_editScene.OcclusionCulled} culled"));

        EditorWidgets.Section(EditorIcon.Lightbulb, "Lightmaps");
        var size = lightmaps.AtlasSize;
        var density = lightmaps.TexelsPerMeter;
        var samples = lightmaps.Samples;
        DragEdit("bake atlas", EditorWidgets.DragInt("Atlas size (px)", ref size, 1, 16, 4096, "%d", ImGuiSliderFlags.AlwaysClamp),
            () => _editScene.Baking = _editScene.Baking with { Lightmaps = _editScene.Baking.Lightmaps with { AtlasSize = size } });
        DragEdit("bake density", EditorWidgets.DragInt("Texels per meter", ref density, 0.2f, 1, 512, "%d", ImGuiSliderFlags.AlwaysClamp),
            () => _editScene.Baking = _editScene.Baking with { Lightmaps = _editScene.Baking.Lightmaps with { TexelsPerMeter = density } });
        DragEdit("bake samples", EditorWidgets.DragInt("Samples per texel", ref samples, 0.2f, 1, 2048, "%d", ImGuiSliderFlags.AlwaysClamp),
            () => _editScene.Baking = _editScene.Baking with { Lightmaps = _editScene.Baking.Lightmaps with { Samples = samples } });
        Toggle("Use baked lightmaps", settings.LightmapsEnabled, v => Edit(s => s with { LightmapsEnabled = v }));
        if (EditorWidgets.Toolbar(EditorIcon.Flame, "Bake lightmaps", EditorTone.Primary)) Try(() => StartBake(BakeKind.Lightmaps));
        if (_editScene.Lightmaps is { } map) ImGui.TextUnformatted($"{map.Size} × {map.Size} HDR, {map.Bindings.Length} objects");

        EditorWidgets.Section(EditorIcon.Image, "Reflection probes");
        if (EditorWidgets.Toolbar(EditorIcon.Flame, "Bake reflection probes", EditorTone.Primary)) Try(StartReflectionBake);
        if (_editScene.Reflections is { } reflections) ImGui.TextUnformatted(reflections.Pictures.Count == 1 ? "1 picture" : $"{reflections.Pictures.Count} pictures");
        ImGui.PopItemWidth();
        ImGui.EndDisabled();

        if (_bakeJob is { } job)
        {
            ImGui.ProgressBar(job.Progress.Value, new Vector2(-1, 0));
            if (EditorWidgets.Action("Cancel")) job.Cancel.Cancel();
        }
        if (_reflectionBake is { } run)
        {
            ImGui.ProgressBar(run.Progress, new Vector2(-1, 0));
            if (EditorWidgets.Action("Cancel")) CancelReflectionBake("Bake cancelled.");
        }
        if (_bakeStatus is { } status) EditorWidgets.WrappedText(status);
        EditorWidgets.EndPanel();

        void Edit(Func<SceneBakeSettings, SceneBakeSettings> apply) =>
            Try(() => MutateSettings("Change bake settings", () => _editScene.Baking = apply(_editScene.Baking)));

        void Float(string field, string label, float value, float min, float max, Func<SceneBakeSettings, float, SceneBakeSettings> apply) =>
            DragEdit(field, EditorWidgets.DragFloat(label, ref value, 0.02f, min, max, "%.2f", ImGuiSliderFlags.AlwaysClamp),
                () => _editScene.Baking = apply(_editScene.Baking, value));

        static void Toggle(string label, bool value, Action<bool> changed)
        {
            if (EditorWidgets.CheckProperty(label, ref value)) changed(value);
        }
    }

    private void DrawBakeComponents(IReadOnlyList<Node> nodes)
    {
        EditorWidgets.Section(EditorIcon.Layers, "Baking");
        var bakeStatic = nodes[0].Components?.BakeStatic == true;
        var occluder = nodes[0].Components?.BakeOccluder == true;
        var (mixedStatic, mixedOccluder) = (nodes.Any(node => (node.Components?.BakeStatic == true) != bakeStatic),
            nodes.Any(node => (node.Components?.BakeOccluder == true) != occluder));
        if (EditorWidgets.CheckProperty("Static geometry", ref bakeStatic))
            Change("Toggle static geometry", components => components with { BakeStatic = bakeStatic });
        if (mixedStatic) EditorWidgets.MarkMixed();
        if (EditorWidgets.CheckProperty("Opaque box occluder", ref occluder))
            Change("Toggle occluder", components => components with { BakeOccluder = occluder, BakeStatic = occluder || components.BakeStatic });
        if (mixedOccluder) EditorWidgets.MarkMixed();
        if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip("Use for a closed, opaque, axis-aligned box that fills its bounds.");

        void Change(string name, Func<NodeComponents, NodeComponents> change) => Try(() => Mutate(name, () =>
        {
            foreach (var node in nodes) node.Components = change(node.Components ?? new());
        }, nodes: nodes));
    }

    private void StartBake(BakeKind kind)
    {
        if (EditingPrefab) throw new InvalidOperationException("Close the prefab first: baked data belongs to a scene.");
        var scene = _editScene;
        var settings = scene.Baking;
        var geometry = BakeGeometry.Capture(scene, Renderer.Terrain?.Heightfield);
        var cameraPosition = scene.MainCamera.Position;
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        var token = cancel.Token;
        var progress = new BakeProgress();
        var snapshot = SceneSerializer.Save(scene);
        var task = Task.Run(() =>
        {
            using var stream = new MemoryStream();
            object result;
            switch (kind)
            {
                case BakeKind.Navigation:
                    var navigation = NavMeshBaker.Bake(geometry.Navigation, settings.Navigation, token, progress);
                    BakeAssets.Write(stream, navigation);
                    result = navigation;
                    break;
                case BakeKind.Occlusion:
                    var pvs = OcclusionBaker.Bake(geometry.Meshes, settings.Occlusion, token, progress, cameraPosition);
                    BakeAssets.Write(stream, pvs);
                    result = pvs;
                    break;
                case BakeKind.Lightmaps:
                    var map = LightmapBaker.Bake(geometry, settings.Lightmaps, token, progress);
                    BakeAssets.Write(stream, map);
                    result = map;
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(kind));
            }
            token.ThrowIfCancellationRequested();
            return (result, stream.ToArray());
        }, token);
        _bakeJob = new(scene, _sceneName, snapshot, kind, cancel, progress, task);
        _bakeStatus = $"Baking {kind} for {_sceneName}…";
    }

    private void FinishBake()
    {
        if (_bakeJob is not { Task.IsCompleted: true } job) return;
        // Play, a drop or a background task holds the scene. The result waits for it, and the comparison below tells whether the scene changed.
        if (!Editing && job.Task.IsCompletedSuccessfully && !job.Cancel.IsCancellationRequested)
        {
            _bakeStatus = $"{job.Kind} baked. The result goes into {job.Name} when you are back to editing.";
            return;
        }
        _bakeJob = null;
        try
        {
            var (result, bytes) = job.Task.GetAwaiter().GetResult();
            job.Cancel.Token.ThrowIfCancellationRequested();
            if (job.Scene != _editScene || job.Snapshot != SceneSerializer.Save(_editScene))
            {
                _bakeStatus = "Scene changed while baking. Bake again to use the current scene.";
                return;
            }
            var suffix = job.Kind switch { BakeKind.Navigation => "navmesh", BakeKind.Occlusion => "pvs", _ => "lightmap" };
            var key = _project.SaveBake(job.Name, suffix, bytes);
            Mutate("Bake " + suffix, () =>
            {
                var scene = _editScene;
                switch (result)
                {
                    case NavMesh mesh:
                        scene.Navigation.Mesh = mesh;
                        scene.Baking = scene.Baking with { NavigationAsset = key };
                        break;
                    case OcclusionBake pvs:
                        scene.Occlusion = pvs;
                        scene.Baking = scene.Baking with { OcclusionAsset = key };
                        break;
                    case LightmapBake map:
                        scene.Lightmaps = map;
                        scene.Baking = scene.Baking with { LightmapAsset = key };
                        break;
                }
            });
            _bakeStatus = $"{job.Kind} saved. Save the scene to keep its asset reference.";
        }
        catch (OperationCanceledException) { _bakeStatus = "Bake cancelled."; }
        catch (Exception error)
        {
            _bakeStatus = error.Message;
            ReportFailure(error);
        }
        finally { job.Cancel.Dispose(); }
    }
}

