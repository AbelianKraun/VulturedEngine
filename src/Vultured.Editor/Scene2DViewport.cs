using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The 2D mode of the scene view: its camera, grids, snapping, picking, sorting layers and physics overlay.</summary>
internal sealed partial class EditorApp
{

    /// <summary>The 3D view to go back to.</summary>
    private (SceneViewPose Pose, Vector3 Pivot)? _pose3D;
    private Vector2 _origin2D;
    private Vector2 _size2D;
    private float _wheel2D;
    private bool _moving2D;
    /// <summary>What the 2D mode snaps to this frame. Null when it does not snap, and always outside the 2D mode.</summary>
    private Grid2D? _grid2D;
    private Grid2D? _tiles2D;
    private float _pixelsPerUnit = SpriteSettings.DefaultPixelsPerUnit;
    /// <summary>Where the last click selected something, for the next one there to go below it.</summary>
    private Vector2? _picked2D;
    private readonly List<(float Pixel, bool Major)> _gridLines = [];
    private readonly HashSet<int> _hiddenLayers = [];

    private bool View2D => _sceneViewState.Mode2D ?? _projectHeader.SceneView2D == true;

    private void ToggleView2D() => SetSceneView(_sceneViewState with { Mode2D = !View2D == (_projectHeader.SceneView2D == true) ? null : !View2D });

    /// <summary>Keeps the camera where the mode wants it, whatever moved it since: a scene that opened, a bookmark or a framed node.</summary>
    private void UpdateView2D(Vector2 origin, Vector2 size)
    {
        _origin2D = origin;
        if (!View2D)
        {
            if (_pose3D is { } back)
            {
                back.Pose.Apply(_viewCamera);
                _viewPivot = back.Pivot;
                _pose3D = null;
            }
            _grid2D = _tiles2D = null;
            return;
        }
        // A drag keeps the grid it began with, also when it moves the tilemap that gives it.
        if (_transformDrag is null)
        {
            var scene = Editing ? _editScene : Scene;
            var selected = _selection.Active is { } id ? SceneEditing.Traverse(scene.Root).FirstOrDefault(node => node.Id == id) : null;
            _pixelsPerUnit = _sceneViewState.PixelsPerUnit ?? SceneView2D.PixelsPerUnit(scene);
            _tiles2D = SceneView2D.Tiles(scene, selected);
            _grid2D = SceneView2D.Grid(scene, selected, _sceneViewState.Snap2D, _pixelsPerUnit);
        }
        if (_pose3D is null || !SceneView2D.Shows(_viewCamera))
        {
            _pose3D ??= (SceneViewPose.Read(_viewCamera), _viewPivot);
            EnterView2D(size);
        }
        else if (_size2D != size && _size2D.Y > 0) _viewCamera.OrthographicSize *= size.Y / _size2D.Y;
        _size2D = size;
        if (!_moving2D) SceneView2D.Align(_viewCamera, size);
        _viewPivot = SceneView2D.Pivot(_viewCamera);
    }

    private void EnterView2D(Vector2 size)
    {
        _viewPivot = SceneView2D.Enter(_viewCamera, _viewPivot);
        SceneView2D.SetZoom(_viewCamera, size, SceneView2D.Fit(SceneView2D.Zoom(_viewCamera, size.Y, _pixelsPerUnit)), _pixelsPerUnit);
    }

    /// <summary>Middle and right button, Alt+left, or the View tool pan; the wheel zooms by whole steps at the pointer.</summary>
    private NavigationDrag? Navigation2D(Vector2 size, bool hovered)
    {
        var io = ImGui.GetIO();
        if (!hovered) return null;
        if (_navigation == NavigationDrag.None && io.MouseWheel != 0)
        {
            // A touchpad scrolls in parts of a notch.
            if (MathF.Sign(io.MouseWheel) != MathF.Sign(_wheel2D)) _wheel2D = 0;
            _wheel2D += io.MouseWheel;
            var notches = (int)_wheel2D;
            _wheel2D -= notches;
            if (notches != 0)
            {
                _followed = null;
                SceneView2D.ZoomAt(_viewCamera, size, io.MousePos - _origin2D, notches, _pixelsPerUnit);
                _viewPivot = SceneView2D.Pivot(_viewCamera);
            }
        }
        return ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsMouseClicked(ImGuiMouseButton.Left) && io.KeyAlt ? NavigationDrag.Pan : null;
    }

    /// <summary>The cells of the tilemap and, close up, the pixels of the images.</summary>
    private void DrawGrid2D(ImDrawListPtr draw, Vector2 min, Vector2 size)
    {
        var perPixel = 2 * _viewCamera.OrthographicSize / size.Y;
        if (_sceneViewState.PixelGrid && 1 / (_pixelsPerUnit * perPixel) >= 8)
            Lines(new(new Vector2(1 / _pixelsPerUnit), Vector2.Zero), 8, new(0.6f, 0.72f, 0.8f, 0.13f), new(0.6f, 0.72f, 0.8f, 0.13f));
        if (_sceneViewState.TileGrid)
            Lines(_tiles2D ?? new(Vector2.One, Vector2.Zero), 8, new(0.55f, 0.72f, 0.84f, 0.15f), new(0.55f, 0.72f, 0.84f, 0.3f));
        // The axes of the scene.
        var zero = new Vector2(-_viewCamera.Position.X, _viewCamera.Position.Y) / perPixel + size / 2;
        if (zero.X >= 0 && zero.X <= size.X) draw.AddLine(min + new Vector2(zero.X, 0), min + new Vector2(zero.X, size.Y), Color(Axes[1].Color with { W = 0.55f }));
        if (zero.Y >= 0 && zero.Y <= size.Y) draw.AddLine(min + new Vector2(0, zero.Y), min + new Vector2(size.X, zero.Y), Color(Axes[0].Color with { W = 0.55f }));

        void Lines(Grid2D grid, float closest, Vector4 minor, Vector4 major)
        {
            var corner = SceneView2D.Point(_viewCamera, Vector2.Zero, size);
            SceneView2D.Lines(corner.X, perPixel, size.X, grid.Step.X, grid.Origin.X, closest, _gridLines);
            foreach (var (x, thick) in _gridLines) draw.AddLine(min + new Vector2(x, 0), min + new Vector2(x, size.Y), Color(thick ? major : minor));
            SceneView2D.Lines(corner.Y, -perPixel, size.Y, grid.Step.Y, grid.Origin.Y, closest, _gridLines);
            foreach (var (y, thick) in _gridLines) draw.AddLine(min + new Vector2(0, y), min + new Vector2(size.X, y), Color(thick ? major : minor));
        }
    }

    /// <summary>Whether moves snap: to the grid of the 2D mode unless Ctrl is held, and else as rotations and scales do.</summary>
    private bool SnapMoves => _grid2D is null ? SnapIncrements : ImGui.GetIO() is not { KeyCtrl: true, KeyShift: false };

    /// <summary>The step and origin a move along a world axis snaps to.</summary>
    private (float Step, float Origin) SnapAlong(Vector3 axis) => _grid2D is not { } grid ? (_preferences.SnapMove, 0)
        : MathF.Abs(axis.X) > 0.9999f ? (grid.Step.X, grid.Origin.X * axis.X)
        : MathF.Abs(axis.Y) > 0.9999f ? (grid.Step.Y, grid.Origin.Y * axis.Y) : (grid.Step.X, 0);

    /// <summary>The value along <paramref name="axis"/> after a move by <paramref name="amount"/>, on a step. Local axes step from the start, unless they are those of the 2D grid.</summary>
    private float SnapAmount(Vector3 axis, float start, float amount)
    {
        var (step, origin) = SnapAlong(axis);
        if (_localAxes && (_grid2D is null || MathF.Max(MathF.Abs(axis.X), MathF.Abs(axis.Y)) <= 0.9999f)) return TransformSnapping.Increment(amount, step);
        return origin + TransformSnapping.Increment(start + amount - origin, step) - start;
    }

    /// <summary>A point of the plane, on the 2D grid when points snap.</summary>
    private Vector2 SnapPoint(Vector2 point) => _grid2D is { } grid && SnapMoves ? grid.Snap(point) : point;

    /// <summary>
    /// What a click selects. In the 2D mode the topmost sprite, and the next one below when the click repeats at the same
    /// place; hidden and locked sorting layers are passed over.
    /// </summary>
    private void SelectAt(Vector2 mouse, Vector2 size, Guid? icon, SelectionMode mode)
    {
        var ray = _viewCamera.ScreenPointToRay(mouse, size);
        var limit = (_viewCamera.Far - _viewCamera.Near) / Vector3.Dot(ray.Direction, _viewCamera.Forward);
        var stack = new List<Guid>();
        if (icon is { } id) stack.Add(id);
        if (icon is null || View2D)
            foreach (var picked in SpriteEditing.PickAll(_editScene, _viewCamera, ray, limit, skip: View2D ? _sceneViewState.Skips : null))
                if (AuthoredOwner(picked) is { Parent: not null } owner && !stack.Contains(owner.Id)) stack.Add(owner.Id);
        var again = View2D && mode == SelectionMode.Replace && _picked2D is { } last && Vector2.DistanceSquared(last, mouse) <= 16 * Scale * Scale;
        _picked2D = View2D ? mouse : null;
        var chosen = again ? SpriteEditing.Below(stack, _selection.Active) : stack.Count > 0 ? stack[0] : (Guid?)null;
        _selection.Apply(chosen is { } one ? [one] : [], mode);
    }

    /// <summary>The rectangle of the one selected sprite that the Rect tool edits by its own sides. Null for anything else.</summary>
    private (Vector2 Min, Vector2 Size)? FlatSprite(Node[] roots) =>
        View2D && roots is [{ Components.Sprite: not null } node] && node.WorldMatrix is { M13: var x, M23: var y } && MathF.Abs(x) < 1e-4f && MathF.Abs(y) < 1e-4f
        && SpriteEditing.Rectangle(_editScene, node) is { Size: { X: > 0, Y: > 0 } } box ? box : null;

    private static Vector3[] Corners(Node node, (Vector2 Min, Vector2 Size) box) =>
        [.. new[] { Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY }.Select(corner => Vector3.Transform(new Vector3(box.Min + box.Size * corner, 0), node.WorldMatrix))];

    private void MoveSpriteOrder(SpriteOrderMove move) => OrderSprites(move switch
    {
        SpriteOrderMove.Forward => "Bring forward", SpriteOrderMove.Backward => "Send backward", SpriteOrderMove.Front => "Bring to front", _ => "Send to back",
    }, SpriteOrder.Targets(SelectedInEditScene()), nodes =>
    {
        _editScene.SortingLayers = SpriteLayers;
        if (SpriteOrder.Move(_editScene, nodes, move).Length == 0) Report(move is SpriteOrderMove.Forward or SpriteOrderMove.Front ? "Nothing in the sorting layer is in front of it." : "Nothing in the sorting layer is behind it.");
    });

    private void OrderSprites(string action, Node[] nodes, Action<Node[]> change, bool merge = false)
    {
        if (nodes.Length == 0) return;
        Try(() => Mutate(nodes.Length == 1 ? $"{action}: {nodes[0].Name}" : $"{action}: {nodes.Length} sprites", () => change(nodes), merge, nodes));
    }

    /// <summary>The toggle of the 2D mode, and beside it what the mode shows and snaps to.</summary>
    private bool DrawView2DMenu()
    {
        if (EditorWidgets.Segment("##view2d", EditorIcon.Image, View2D
            ? $"2D mode: the view is locked to the XY plane. Click for 3D ({ShortcutLabel(EditorCommand.View2D)})"
            : $"Click for the 2D mode ({ShortcutLabel(EditorCommand.View2D)})", selected: View2D)) ToggleView2D();
        EditorWidgets.NextSegment(0);
        if (EditorWidgets.SegmentChevron("##view2dMenu", "2D grids, snapping and sorting layers")) ImGui.OpenPopup("##view2dSettings");
        ImGui.SetNextWindowPos(new(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + 8 * Scale), ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(new(250 * Scale, 0), new(float.MaxValue));
        if (!EditorWidgets.BeginPopup("##view2dSettings")) return false;
        var state = _sceneViewState;
        ImGui.BeginDisabled(!View2D);
        var snap = state.Snap2D;
        if (EnumCombo("Snap to", ref snap)) state = state with { Snap2D = snap };
        ImGui.SetItemTooltip("Moves, sides and points go to whole pixels or to the cells of the tilemap. Hold Ctrl to move freely.");
        var pixels = state.PixelGrid;
        if (EditorWidgets.CheckProperty("Pixel grid", ref pixels)) state = state with { PixelGrid = pixels };
        ImGui.SetItemTooltip("Shows when an image pixel covers at least 8 screen pixels.");
        var tiles = state.TileGrid;
        if (EditorWidgets.CheckProperty("Tile grid", ref tiles)) state = state with { TileGrid = tiles };
        var own = state.PixelsPerUnit is not null;
        if (EditorWidgets.CheckProperty("Fixed pixels/unit", ref own)) state = state with { PixelsPerUnit = own ? _pixelsPerUnit : null };
        if (state.PixelsPerUnit is { } density && EditorWidgets.DragFloat("Pixels per unit", ref density, 1, 1, 10000, "%.0f", ImGuiSliderFlags.AlwaysClamp)) state = state with { PixelsPerUnit = density };
        ImGui.EndDisabled();
        var labels = state.SortingLabels;
        if (EditorWidgets.CheckProperty("Sorting in hierarchy", ref labels)) state = state with { SortingLabels = labels };
        var physics = state.Physics2D;
        if (EditorWidgets.CheckProperty("2D physics", ref physics)) state = state with { Physics2D = physics };
        ImGui.SetItemTooltip("Outlines the colliders of bodies and tilemaps, and the joints and contacts of the running game.");

        EditorWidgets.Section(EditorIcon.Layers, "Sorting layers");
        // What is in front comes first, as it lies on the screen.
        foreach (var layer in SpriteLayers.Names.Reverse())
        {
            ImGui.PushID(layer);
            var (hidden, locked) = (state.Hides(layer), state.LockedLayers?.Contains(layer) == true);
            if (EditorWidgets.IconButton(hidden ? EditorIcon.EyeOff : EditorIcon.Eye, hidden ? "Show in the scene view" : "Hide in the scene view"))
                state = state with { HiddenLayers = SceneViewState.With(state.HiddenLayers, layer, !hidden) };
            ImGui.SameLine();
            if (EditorWidgets.IconButton(locked ? EditorIcon.Lock : EditorIcon.LockOpen, locked ? "Let clicks select it" : "Keep clicks from selecting it"))
                state = state with { LockedLayers = SceneViewState.With(state.LockedLayers, layer, !locked) };
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            if (hidden) ImGui.TextDisabled(layer);
            else ImGui.TextUnformatted(layer);
            ImGui.PopID();
        }
        SetSceneView(state);
        ImGui.EndPopup();
        return true;
    }

    /// <summary>The sorting layers the scene view leaves out, by their place in the project's list. Null draws all.</summary>
    private IReadOnlySet<int>? HiddenSortingLayers()
    {
        _hiddenLayers.Clear();
        foreach (var name in _sceneViewState.HiddenLayers ?? [])
            if (SpriteLayers.Contains(name)) _hiddenLayers.Add(SpriteLayers.IndexOf(name));
        return _hiddenLayers.Count > 0 ? _hiddenLayers : null;
    }

    /// <summary>The node whose sorting popup is open in the hierarchy.</summary>
    private Guid? _sortingNode;

    private static string SortingLabel(SpriteSettings sprite) => sprite.SortingLayer == SortingLayers.Default
        ? $"{sprite.OrderInLayer}" : $"{sprite.SortingLayer} · {sprite.OrderInLayer}";

    /// <summary>The sorting layer and order of a sprite at the end of its hierarchy row. Returns whether the pointer is on it.</summary>
    private bool DrawSortingLabel(string label, float width)
    {
        if (!ImGui.IsItemVisible()) return false;
        var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        var right = max.X - EditorWidgets.RowHeight * Scale;
        var over = ImGui.IsItemHovered() && ImGui.GetMousePos().X is var x && x >= right - width && x < right;
        ImGui.GetWindowDrawList().AddText(new(right - width + 4 * Scale, (min.Y + max.Y - ImGui.GetFontSize()) / 2),
            over ? ImGui.GetColorU32(ImGuiCol.NavCursor) : ImGui.GetColorU32(EditorPalette.Muted), label);
        if (over && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip("Sorting layer and order in it. Click to change them.");
        return over;
    }

    private void DrawSortingPopup()
    {
        if (_sortingNode is { } opening)
        {
            if (!_selection.Ids.Contains(opening)) _selection.Replace(opening);
            _sortingNode = null;
            ImGui.OpenPopup("##sorting");
        }
        ImGui.SetNextWindowSizeConstraints(new(240 * Scale, 0), new(float.MaxValue));
        if (!EditorWidgets.BeginPopup("##sorting")) return;
        var nodes = SpriteOrder.Targets(SelectedInEditScene());
        if (nodes.Length == 0) ImGui.CloseCurrentPopup();
        else
        {
            var sprite = nodes[^1].Components!.Sprite!;
            if (EditorWidgets.BeginCombo("Sorting layer", sprite.SortingLayer))
            {
                foreach (var layer in SpriteLayers.Names)
                    if (EditorWidgets.SelectionRow($"{layer}##layer", layer == sprite.SortingLayer))
                        OrderSprites("Change sorting layer", nodes, all => { foreach (var node in all) SpriteOrder.Set(node, layer, null); });
                ImGui.EndCombo();
            }
            var order = (int)sprite.OrderInLayer;
            DragEdit("Order in layer", EditorWidgets.DragInt("Order in layer", ref order, 0.2f, short.MinValue, short.MaxValue),
                () => { foreach (var node in nodes) SpriteOrder.Set(node, null, (short)order); }, nodes);
            ImGui.Separator();
            DrawOrderCommands();
        }
        ImGui.EndPopup();
    }

    private void DrawOrderCommands()
    {
        CommandMenuItem(EditorCommand.BringForward);
        CommandMenuItem(EditorCommand.SendBackward);
        CommandMenuItem(EditorCommand.BringToFront);
        CommandMenuItem(EditorCommand.SendToBack);
    }
}
