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
        if (!_bakeOpen) return;
        if (_inspectorDockId != 0) ImGui.SetNextWindowDockID(_inspectorDockId, ImGuiCond.FirstUseEver);
        if (!EditorWidgets.BeginPanel("Bake", ref _bakeOpen))
        {
            ImGui.End();
            return;
        }

        var settings = _editScene.Baking;
        var navigation = settings.Navigation;
        var occlusion = settings.Occlusion;
        var lightmaps = settings.Lightmaps;
        ImGui.BeginDisabled(!Editing || _bakeJob is not null || _transformDrag is not null);
        ImGui.PushItemWidth(MathF.Min(155, ImGui.GetContentRegionAvail().X * 0.43f));
        EditorWidgets.Section(EditorIcon.Spline, "Navigation");
        Float("Cell size (m)##nav", navigation.CellSize, 0.02f, 20, v => Edit(s => s with { Navigation = s.Navigation with { CellSize = v } }));
        Float("Agent radius (m)", navigation.AgentRadius, 0, 20, v => Edit(s => s with { Navigation = s.Navigation with { AgentRadius = v } }));
        Float("Agent height (m)", navigation.AgentHeight, 0.05f, 20, v => Edit(s => s with { Navigation = s.Navigation with { AgentHeight = v } }));
        Float("Maximum step (m)", navigation.MaxStep, 0, 10, v => Edit(s => s with { Navigation = s.Navigation with { MaxStep = v } }));
        Float("Maximum slope (degrees)", navigation.MaxSlope, 0, 89, v => Edit(s => s with { Navigation = s.Navigation with { MaxSlope = v } }));
        Toggle("Show navmesh", settings.ShowNavigation, v => Edit(s => s with { ShowNavigation = v }, merge: false));
        if (EditorWidgets.Toolbar(EditorIcon.Flame, "Bake navmesh", EditorTone.Primary)) Try(() => StartBake(BakeKind.Navigation));
        if (_editScene.Navigation.Mesh is { } nav)
            ImGui.Text($"{nav.Polygons.Length:N0} polygons, {nav.RegionCount} regions");

        EditorWidgets.Section(EditorIcon.Layers, "Occlusion");
        Float("Cell size (m)##pvs", occlusion.CellSize, 0.1f, 100, v => Edit(s => s with { Occlusion = s.Occlusion with { CellSize = v } }));
        Toggle("Use baked occlusion", settings.OcclusionEnabled, v => Edit(s => s with { OcclusionEnabled = v }, merge: false));
        if (EditorWidgets.Toolbar(EditorIcon.Flame, "Bake occlusion", EditorTone.Primary)) Try(() => StartBake(BakeKind.Occlusion));
        if (_editScene.Occlusion is { } pvs)
            ImGui.Text($"{pvs.Cells.Length:N0} cells with occlusion, {_editScene.OcclusionCulled} culled");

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
        Toggle("Use baked lightmaps", settings.LightmapsEnabled, v => Edit(s => s with { LightmapsEnabled = v }, merge: false));
        if (EditorWidgets.Toolbar(EditorIcon.Flame, "Bake lightmaps", EditorTone.Primary)) Try(() => StartBake(BakeKind.Lightmaps));
        if (_editScene.Lightmaps is { } map) ImGui.Text($"{map.Size} × {map.Size} HDR, {map.Bindings.Length} objects");
        ImGui.PopItemWidth();
        ImGui.EndDisabled();

        if (_bakeJob is { } job)
        {
            ImGui.ProgressBar(job.Progress.Value, new Vector2(-1, 0));
            if (EditorWidgets.Action("Cancel")) job.Cancel.Cancel();
        }
        if (_bakeStatus is { } status) ImGui.TextWrapped(status);
        ImGui.End();

        void Edit(Func<SceneBakeSettings, SceneBakeSettings> apply, bool merge = true) =>
            Try(() => Mutate("Change bake settings", () => _editScene.Baking = apply(_editScene.Baking), merge));

        void Float(string label, float value, float min, float max, Action<float> changed)
        {
            if (EditorWidgets.DragFloat(label, ref value, 0.02f, min, max, "%.2f", ImGuiSliderFlags.AlwaysClamp)) changed(value);
        }

        static void Toggle(string label, bool value, Action<bool> changed)
        {
            if (EditorWidgets.CheckProperty(label, ref value)) changed(value);
        }
    }

    private void DrawBakeComponents(Node node)
    {
        EditorWidgets.Section(EditorIcon.Layers, "Baking");
        var components = node.Components ?? new();
        var bakeStatic = components.BakeStatic;
        var occluder = components.BakeOccluder;
        if (EditorWidgets.CheckProperty("Static geometry", ref bakeStatic))
            Try(() => Mutate("Toggle static geometry", () => node.Components = components with { BakeStatic = bakeStatic }));
        if (EditorWidgets.CheckProperty("Opaque box occluder", ref occluder))
            Try(() => Mutate("Toggle occluder", () => node.Components = components with { BakeOccluder = occluder, BakeStatic = occluder || components.BakeStatic }));
        if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip("Use for a closed, opaque, axis-aligned box that fills its bounds.");
        if (components.NavAgent is not { } settings)
        {
            if (EditorWidgets.Action("Add NavAgent"))
                Try(() => Mutate("Add NavAgent", () => node.Components = components with { NavAgent = new(node.WorldMatrix.Translation) }));
            return;
        }
        if (EditorWidgets.Action("Remove NavAgent", EditorTone.Danger))
            Try(() => Mutate("Remove NavAgent", () => node.Components = components with { NavAgent = null }));
        var destination = settings.Destination;
        DragEdit("nav destination", EditorWidgets.DragFloat3("Destination", ref destination, 0.05f),
            () => Change(settings with { Destination = destination }));
        var speed = settings.Speed;
        DragEdit("nav speed", EditorWidgets.DragFloat("Speed (m/s)", ref speed, 0.05f, 0, 100, "%.2f", ImGuiSliderFlags.AlwaysClamp),
            () => Change(settings with { Speed = speed }));
        var turn = settings.TurnSpeed;
        DragEdit("nav turn", EditorWidgets.DragFloat("Turn responsiveness", ref turn, 0.05f, 0, 100, "%.2f", ImGuiSliderFlags.AlwaysClamp),
            () => Change(settings with { TurnSpeed = turn }));

        void Change(NavAgentSettings updated) => node.Components = (node.Components ?? new()) with { NavAgent = updated };
    }

    private void StartBake(BakeKind kind)
    {
        var scene = _editScene;
        var settings = scene.Baking;
        var geometry = BakeGeometry.Capture(scene);
        var cameraPosition = scene.Camera.Position;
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
        _bakeJob = null;
        try
        {
            var (result, bytes) = job.Task.GetAwaiter().GetResult();
            job.Cancel.Token.ThrowIfCancellationRequested();
            if (job.Scene != _editScene || !Editing || job.Snapshot != SceneSerializer.Save(_editScene))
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

