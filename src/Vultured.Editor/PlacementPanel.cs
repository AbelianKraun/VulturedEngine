using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

// Dropping, scattering and snapping objects in the scene view.
internal sealed partial class EditorApp
{
    /// <summary>A drop that runs now. The scene is locked until it is kept or cancelled.</summary>
    private sealed record Drop(PhysicsPlacement Placement, Scene Scene, Node[] Nodes, bool Copies);
    private Drop? _drop;
    private bool _placementOpen;
    private bool _placeBrush;
    private PlacementOptions _placeOptions = new();
    private string? _placeAsset;
    private float _placeRadius = 1.5f;
    private int _placeCount = 10;
    /// <summary>The ray under the pointer while it is over the scene, in this frame.</summary>
    private Ray? _sceneCursor;

    private void SettleSelection() => Try(() =>
    {
        CommitTransformDrag();
        StartDrop(SelectedSubtrees(), copies: false);
    });

    private void StartDrop(Node[] nodes, bool copies)
    {
        _drop = new(new(_editScene, nodes, _assets, new SceneRays(_assets).MeshFor, _placeOptions with { WaitForLanding = copies }), _editScene, nodes, copies);
        Report(copies ? $"Dropping {nodes.Length} copies" : nodes.Length == 1 ? $"Dropping {nodes[0].Name}" : $"Dropping {nodes.Length} objects");
    }

    private void UpdatePlacement(float seconds)
    {
        if (_drop is not { } drop) return;
        // The scene was replaced underneath, for example after the graphics device was made again.
        if (drop.Scene != _editScene)
        {
            drop.Placement.Dispose();
            _drop = null;
        }
        else if (drop.Placement.Advance(seconds)) Try(() => FinishDrop(keep: true));
    }

    /// <summary>Ends the drop. What is kept becomes one undo step.</summary>
    private void FinishDrop(bool keep)
    {
        if (_drop is not { } drop) return;
        _drop = null;
        using var placement = drop.Placement;
        var ended = keep && placement.Finished;
        // Ended by hand, the objects stay where they are, even in the air.
        var results = ended ? placement.Keep() : [.. drop.Nodes.Select(node => (Node: node, Outcome: PlacementOutcome.Settled))];
        var poses = results.Select(result => (result.Node.Transform.Position, result.Node.Transform.Rotation)).ToArray();
        // The edit starts from the scene as it was before the drop, so the undo step holds all of it.
        if (drop.Copies)
            foreach (var node in drop.Nodes) node.Parent?.Remove(node);
        else placement.Restore();

        var kept = results.Zip(poses).Where(item => item.First.Outcome != PlacementOutcome.Fell).Select(item => (item.First.Node, Pose: item.Second)).ToArray();
        if (!keep || kept.Length == 0)
        {
            if (drop.Copies) _graphics.Bind(_editScene);
            Report(!keep ? "Cancelled the drop" : drop.Nodes.Length == 1 ? $"Nothing is below {drop.Nodes[0].Name}" : "Nothing is below the objects");
            return;
        }
        var name = drop.Copies ? $"Scatter {kept.Length} copies" : kept.Length == 1 ? $"Settle {kept[0].Node.Name}" : $"Settle {kept.Length} objects";
        Mutate(name, () =>
        {
            foreach (var (node, pose) in kept)
            {
                if (drop.Copies) _editScene.Root.Add(node);
                (node.Transform.Position, node.Transform.Rotation) = pose;
            }
            if (drop.Copies) _graphics.Bind(_editScene);
        }, nodes: drop.Copies ? null : [.. kept.Select(item => item.Node)]);
        if (drop.Copies) _selection.Replace([.. kept.Select(item => item.Node.Id)]);
        var fell = results.Length - kept.Length;
        var moving = results.Count(result => result.Outcome == PlacementOutcome.Moving);
        Report(name + (fell > 0 ? $". {fell} had nothing below and {(drop.Copies ? "were removed" : "went back")}" : "") + (moving > 0 ? $". {moving} did not come to rest in time" : ""));
    }

    private void Scatter(Vector3 center) => Try(() =>
    {
        if (_placeAsset is not { } asset) throw new InvalidOperationException("Choose a prefab or a model to scatter.");
        var copies = PhysicsPlacement.Scatter(_editScene, () => AssetDrop.Instantiate(_project, _assets, _editScene, asset), center, _placeRadius, _placeCount,
            _assets, new SceneRays(_assets).MeshFor, _placeOptions.Seed);
        try
        {
            _graphics.Bind(_editScene);
            StartDrop(copies, copies: true);
        }
        catch
        {
            foreach (var copy in copies) copy.Parent?.Remove(copy);
            throw;
        }
        // The next click makes another pattern.
        _placeOptions = _placeOptions with { Seed = _placeOptions.Seed + 1 };
    });

    /// <summary>Puts the selected object on the surface under the pointer, or straight below it when the pointer is elsewhere.</summary>
    private void SnapToCursor() => Try(() =>
    {
        CommitTransformDrag();
        if (SelectedSubtrees() is not [var node]) return;
        var rays = new SceneRays(_assets);
        var ray = _sceneCursor ?? new(SurfaceSnap.Bounds(node, rays.MeshFor).Center, -Vector3.UnitY);
        if (FindSurface(rays, ray, SceneEditing.Traverse(node).ToHashSet()) is not { } hit) throw new InvalidOperationException("No surface is there.");
        MutateNode($"Snap {node.Name} to surface", node, () => SurfaceSnap.Place(node, hit.Point, hit.Normal, align: true, rays.MeshFor));
        Report($"Snapped {node.Name} to {hit.Node?.Name ?? "the terrain"}");
    });

    private (Vector3 Point, Vector3 Normal, Node? Node)? FindSurface(SceneRays rays, Ray ray, HashSet<Node> without) =>
        SurfaceSnap.Find(_editScene, ray, without, rays.Geometry, _editScene.Landscape is null ? null : Renderer.Terrain?.Heightfield);

    /// <summary>The circle that scatters copies on a click. Returns whether it takes the pointer.</summary>
    private bool HandlePlacementBrush(bool overView, Vector2 mouse, Vector2 size)
    {
        _sceneCursor = overView ? _viewCamera.ScreenPointToRay(mouse, size) : null;
        if (!_placeBrush || !_placementOpen || !Editing || _sceneCursor is not { } ray) return false;
        var surface = FirstHit(ray, new HashSet<Node>()) is { } hit ? (hit.Point, hit.Distance) : ((Vector3 Point, float Distance)?)null;
        if (_editScene.Landscape is not null && Renderer.Terrain is { } terrain && terrain.Raycast(ray.Origin, ray.Direction, _viewCamera.Far, out var distance)
            && (surface is not { } nearer || distance < nearer.Distance)) surface = (ray.GetPoint(distance), distance);
        if ((surface?.Point ?? AssetDrop.Ground(ray)) is not { } center) return true;
        DebugDraw.Circle(center + new Vector3(0, 0.02f, 0), Vector3.UnitY, _placeRadius, Accent);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) Scatter(center);
        return true;
    }

    /// <summary>The time and the two ways out, over the scene while objects fall.</summary>
    private void DrawDropStatus(Vector2 min, Vector2 size)
    {
        if (_drop is not { } drop) return;
        // A narrow view has the buttons below the time, or below each other.
        var width = MathF.Min(300 * Scale, size.X - 16 * Scale);
        var rows = width >= 300 * Scale ? 1 : width >= 230 * Scale ? 2 : 3;
        var row = ImGui.GetFrameHeightWithSpacing();
        var height = 40 * Scale + (rows - 1) * row;
        ImGui.SetCursorScreenPos(min + new Vector2((size.X - width) / 2, size.Y - 8 * Scale - height));
        if (ImGui.BeginChild("##drop", new Vector2(MathF.Max(1, width), height), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(FormattableString.Invariant($"{drop.Placement.Elapsed:0.0} / {_placeOptions.Seconds:0.#} s"));
            if (rows == 1) ImGui.SameLine(120 * Scale);
            var typing = ImGui.GetIO().WantTextInput;
            var keep = EditorWidgets.Action("Keep (Enter)", EditorTone.Primary) || !typing && ImGui.IsKeyPressed(ImGuiKey.Enter, false);
            if (rows < 3) ImGui.SameLine();
            var cancel = EditorWidgets.Action("Cancel (Esc)") || !typing && ImGui.IsKeyPressed(ImGuiKey.Escape, false);
            if (cancel || keep) Try(() => FinishDrop(keep: !cancel));
        }
        ImGui.EndChild();
    }

    private void DrawPlacement()
    {
        if (!_placementOpen) return;
        ImGui.SetNextWindowSize(new Vector2(320, 400) * Scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(ImGui.GetIO().DisplaySize * .5f, ImGuiCond.FirstUseEver, new(.5f, .5f));
        if (EditorWidgets.BeginPanel("Physics placement", ref _placementOpen, minimumWidth: 260))
        {
            ImGui.BeginDisabled(!Editing);
            EditorWidgets.Section(EditorIcon.Atom, "Drop");
            var (seconds, spin, seed, meshes) = (_placeOptions.Seconds, _placeOptions.Spin, _placeOptions.Seed, _placeOptions.Meshes);
            EditorWidgets.DragFloat("Longest time (s)", ref seconds, 0.1f, 0.1f, 60);
            EditorWidgets.DragFloat("Random spin (°/s)", ref spin, 1, 0, 1000);
            EditorWidgets.DragInt("Seed", ref seed, 1, 0, 1_000_000);
            EditorWidgets.CheckProperty("Land on any mesh", ref meshes);
            _placeOptions = new() { Seconds = Math.Clamp(seconds, 0.1f, 60), Spin = Math.Clamp(spin, 0, 1000), Seed = seed, Meshes = meshes };
            PlacementButton(EditorCommand.SettleSelection);
            PlacementButton(EditorCommand.SnapToSurface);

            EditorWidgets.Section(EditorIcon.Layers, "Scatter");
            PickAsset("Prefab or model", null, ref _placeAsset, _assetFiles.Where(asset => AssetDrop.Kind(asset) is AssetDropKind.Prefab or AssetDropKind.Model));
            EditorWidgets.DragFloat("Radius (m)", ref _placeRadius, 0.05f, 0, 1000);
            EditorWidgets.DragInt("Copies", ref _placeCount, 0.2f, 1, PhysicsPlacement.MaxCopies);
            (_placeRadius, _placeCount) = (Math.Clamp(_placeRadius, 0, 1000), Math.Clamp(_placeCount, 1, PhysicsPlacement.MaxCopies));
            if (EditorWidgets.CheckProperty("Click to scatter", ref _placeBrush) && _placeBrush) (_terrainPaint, _texturePaintEnabled, _tileTool) = (false, false, null);
            if (_placeBrush && _placeAsset is null) EditorWidgets.EmptyState("Choose a prefab or a model first.");
            ImGui.EndDisabled();
        }
        EditorWidgets.EndPanel();
    }

    private void PlacementButton(EditorCommand command)
    {
        var reason = CommandUnavailable(command);
        ImGui.BeginDisabled(reason is not null);
        if (EditorWidgets.Action($"{EditorCommands.Info(command).Label} ({ShortcutLabel(command)})")) RunCommand(command);
        ImGui.EndDisabled();
        if (reason is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip(reason);
    }
}
