using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>Where the transform gizmo sits for a selection: on the active node's pivot, or at the centre of the selection's bounds.</summary>
internal enum PivotMode { Pivot, Center }

internal sealed partial class EditorApp
{
    private enum NavigationDrag { None, Pan, Orbit, Zoom }

    private NavigationDrag _navigation;
    private ImGuiMouseButton _navigationButton;
    private bool _sceneViewFocused;
    private bool _hierarchyFocused;
    private Vector2 _sceneViewMin, _sceneViewSize = new(1280, 720);
    private PivotMode _pivotMode = PivotMode.Pivot;
    // Shift+F: the nodes the view follows, and where their centre was last frame.
    private Guid[]? _followed;
    private Vector3 _followedCenter;

    /// <summary>
    /// Mouse navigation without the right button, as in Unity: the middle button, or the View tool with the left, pans;
    /// Alt+left orbits the pivot; Alt+right and the wheel zoom. Returns whether a navigation drag owns the mouse.
    /// </summary>
    private bool UpdateSceneNavigation(Vector2 size, bool hovered)
    {
        var io = ImGui.GetIO();
        var flat = View2D && _transformDrag is null && _marquee is null ? Navigation2D(size, hovered) : null;
        if (_navigation == NavigationDrag.None && flat is { } pan) StartNavigation(pan, ImGui.IsMouseClicked(ImGuiMouseButton.Right) ? ImGuiMouseButton.Right : ImGuiMouseButton.Left);
        else if (_navigation == NavigationDrag.None && hovered && _transformDrag is null && _marquee is null)
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Middle)) StartNavigation(NavigationDrag.Pan, ImGuiMouseButton.Middle);
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && io.KeyAlt) StartNavigation(NavigationDrag.Orbit, ImGuiMouseButton.Left);
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && _transformTool == TransformTool.View)
                StartNavigation(NavigationDrag.Pan, ImGuiMouseButton.Left);
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Right) && io.KeyAlt) StartNavigation(NavigationDrag.Zoom, ImGuiMouseButton.Right);
        }
        if (_navigation == NavigationDrag.None)
        {
            if (hovered && _transformTool == TransformTool.View) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (hovered && !View2D && io.MouseWheel != 0 && !ImGui.IsMouseDown(ImGuiMouseButton.Right))
                SceneNavigation.Zoom(_viewCamera, _viewPivot, io.MouseWheel);
            return false;
        }
        if (!ImGui.IsMouseDown(_navigationButton))
        {
            _navigation = NavigationDrag.None;
            return true;
        }
        ImGui.SetMouseCursor(_navigation == NavigationDrag.Pan ? ImGuiMouseCursor.ResizeAll : ImGuiMouseCursor.Arrow);
        var delta = io.MouseDelta;
        if (delta == Vector2.Zero) return true;
        switch (_navigation)
        {
            case NavigationDrag.Pan:
                MoveView(SceneNavigation.PanOffset(_viewCamera, _viewPivot, delta, size.Y));
                break;
            case NavigationDrag.Orbit:
                SceneNavigation.Orbit(_viewCamera, _viewPivot, delta);
                break;
            case NavigationDrag.Zoom:
                SceneNavigation.Zoom(_viewCamera, _viewPivot, (delta.X - delta.Y) * SceneNavigation.ZoomNotchesPerPixel);
                break;
        }
        return true;
    }

    private void StartNavigation(NavigationDrag drag, ImGuiMouseButton button)
    {
        _navigation = drag;
        _navigationButton = button;
    }

    /// <summary>Moves the camera and the pivot together, and stops following the selection.</summary>
    private void MoveView(Vector3 offset)
    {
        _viewCamera.Position += offset;
        _viewPivot += offset;
        _followed = null;
    }

    private void UpdateSceneFlyCamera()
    {
        var io = ImGui.GetIO();
        if (View2D)
        {
            MoveWithArrows(io);
            FollowSelection();
            return;
        }
        var depth = MathF.Max(SceneNavigation.MinimumDistance, Vector3.Dot(_viewPivot - _viewCamera.Position, _viewCamera.Forward));
        var before = (_viewCamera.Position, _viewCamera.Yaw, _viewCamera.Pitch);
        if (_fly is { Looking: true } fly && io.MouseWheel != 0)
        {
            fly.MoveSpeed = Math.Clamp(fly.MoveSpeed * MathF.Pow(1.25f, io.MouseWheel), 0.05f, 500);
            Report(FormattableString.Invariant($"Fly speed {fly.MoveSpeed:0.##} m/s"));
        }
        _fly?.Update(Time.Delta);
        if (before.Yaw != _viewCamera.Yaw || before.Pitch != _viewCamera.Pitch) _viewCamera.ViewBasis = null;
        if (before != (_viewCamera.Position, _viewCamera.Yaw, _viewCamera.Pitch))
        {
            // The pivot rides in front of a flying camera, so orbit and zoom work from where it went.
            _viewPivot = _viewCamera.Position + _viewCamera.Forward * depth;
            if (before.Position != _viewCamera.Position) _followed = null;
        }
        MoveWithArrows(io);
        FollowSelection();
    }

    /// <summary>Arrow keys move the Scene View on the ground plane, or over the scene in the 2D mode, while it has focus; Shift moves faster.</summary>
    private void MoveWithArrows(ImGuiIOPtr io)
    {
        _moving2D = false;
        if (!_sceneViewFocused || io.WantTextInput || io.KeyCtrl || io.KeyAlt || ImGui.IsAnyItemActive()
            || ImGui.IsMouseDown(ImGuiMouseButton.Right) || _playInput?.GameFocused == true) return;
        var input = new Vector2(
            (ImGui.IsKeyDown(ImGuiKey.RightArrow) ? 1 : 0) - (ImGui.IsKeyDown(ImGuiKey.LeftArrow) ? 1 : 0),
            (ImGui.IsKeyDown(ImGuiKey.UpArrow) ? 1 : 0) - (ImGui.IsKeyDown(ImGuiKey.DownArrow) ? 1 : 0));
        if (input == Vector2.Zero) return;
        if (View2D)
        {
            // Pixel by pixel movement would be lost on a view that stands on whole pixels, so it waits for the keys.
            _moving2D = true;
            MoveView(new Vector3(Vector2.Normalize(input), 0) * _viewCamera.OrthographicSize * (io.KeyShift ? 4 : 1) * Time.UnscaledDelta);
            return;
        }
        var speed = (_fly?.MoveSpeed ?? 3) * (io.KeyShift ? _fly?.FastMultiplier ?? 4 : 1);
        MoveView(SceneNavigation.PlaneDirection(_viewCamera, input) * speed * Time.Delta);
    }

    private void StartFollowing()
    {
        var nodes = SelectedInView();
        if (nodes.Length == 0) return;
        FrameNodes(nodes);
        _followed = nodes.Select(node => node.Id).ToArray();
        _followedCenter = WorldBounds(nodes).Center;
        Report("Following the selection. Pan or fly to stop.");
    }

    private void FollowSelection()
    {
        if (_followed is not { } ids) return;
        var nodes = SceneEditing.Traverse(Scene.Root).Where(node => ids.Contains(node.Id)).ToArray();
        if (nodes.Length == 0 || !ids.All(_selection.Ids.Contains))
        {
            _followed = null;
            return;
        }
        var center = WorldBounds(nodes).Center;
        var offset = center - _followedCenter;
        _followedCenter = center;
        _viewCamera.Position += offset;
        _viewPivot += offset;
        // From the node itself: the view rounds to whole pixels, and offsets would lose the rest.
        if (View2D) _viewCamera.Position = _viewCamera.Position with { X = center.X, Y = center.Y };
    }

    /// <summary>Frames <paramref name="nodes"/> and their children's meshes, like F.</summary>
    private void FrameNodes(IReadOnlyCollection<Node> nodes)
    {
        if (nodes.Count == 0) return;
        if (View2D)
        {
            EnterView2D(_sceneViewSize);
            SceneView2D.Frame(_viewCamera, WorldBounds(nodes), _sceneViewSize, _pixelsPerUnit);
            _viewPivot = SceneView2D.Pivot(_viewCamera);
            return;
        }
        _viewPivot = SceneNavigation.Frame(_viewCamera, WorldBounds(nodes), _sceneViewSize);
    }

    /// <summary>The world box of the meshes under <paramref name="nodes"/>, or of their positions when none draws a mesh.</summary>
    /// <param name="camera">Whose picture the bounds are for, where sprites with parallax are not at their place in the world.</param>
    internal static Aabb WorldBounds(IEnumerable<Node> nodes, Camera? camera = null)
    {
        var bounds = Aabb.Empty;
        var points = Aabb.Empty;
        foreach (var node in nodes)
        {
            points = points.Encapsulate(node.WorldMatrix.Translation);
            Visit(node);
        }
        return bounds.IsEmpty ? points : bounds;

        void Visit(Node node)
        {
            if (!node.Visible) return;
            foreach (var (box, world) in DrawnBoxes(node, camera)) bounds = bounds.Encapsulate(box.Transform(world));
            foreach (var child in node.Children) Visit(child);
        }
    }

    /// <summary>The boxes of what <paramref name="node"/> itself draws and the matrices that place them: its mesh in its pose, its sprite, sprite rig, world canvas and tiles.</summary>
    /// <param name="camera">See <see cref="WorldBounds"/>.</param>
    internal static IEnumerable<(Aabb Box, Matrix4x4 World)> DrawnBoxes(Node node, Camera? camera = null)
    {
        if (PosedMesh.Place(node) is { } mesh) yield return mesh;
        if (node.Runtime.Sprite is { } sprite) yield return (sprite.LocalBox, Shifted(node.WorldMatrix, sprite.Settings));
        if (node.Runtime.SpriteRig is { Bounds.IsEmpty: false } rig) yield return (rig.Bounds, Shifted(Matrix4x4.Identity, rig.Look));
        if (node.Runtime.WorldCanvas?.Quad is { } canvas) yield return (canvas.LocalBox, node.WorldMatrix);
        if (node.Runtime.Tilemap?.LocalBox is { } tiles) yield return (tiles, node.WorldMatrix);

        Matrix4x4 Shifted(Matrix4x4 world, SpriteSettings look) => camera is null ? world : world * Matrix4x4.CreateTranslation(camera.ParallaxShift(look));
    }

    /// <summary>Where the gizmo sits: the active node's pivot, or the centre of the selection's bounds.</summary>
    private Vector3 GizmoPivot(IReadOnlyCollection<Node> roots, Node active) => _pivotMode == PivotMode.Center
        ? WorldBounds(roots).Center
        : (roots.Contains(active) ? active : roots.First()).WorldMatrix.Translation;

    /// <summary>The Scene View camera's orientation, as a node rotation whose −Z looks where the view looks.</summary>
    private Quaternion ViewRotation() =>
        Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, _viewCamera.Forward, _viewCamera.Up)));

    /// <summary>Ctrl+Shift+F: puts the selection where the Scene View camera is, facing where it looks.</summary>
    private void AlignWithView() => PlaceSelection("Align with view", _ => (_viewCamera.Position, ViewRotation()));

    /// <summary>Ctrl+Alt+F: moves the selection to the Scene View pivot, keeping its rotation.</summary>
    private void MoveToView() => PlaceSelection("Move to view", node => (_viewPivot, TransformGesture.WorldRotation(node)));

    /// <summary>Ctrl+\: rounds each selected node's world position to the move increment, or to the grid of the 2D mode.</summary>
    private void SnapSelectionToGrid() => PlaceSelection("Snap to grid",
        node => (_grid2D is { } grid && node.WorldMatrix.Translation is var at ? new Vector3(grid.Snap(new(at.X, at.Y)), at.Z)
            : TransformSnapping.ToGrid(node.WorldMatrix.Translation, _preferences.SnapMove), TransformGesture.WorldRotation(node)));

    private void PlaceSelection(string action, Func<Node, (Vector3 Position, Quaternion Rotation)> pose)
    {
        var targets = SelectedSubtrees();
        if (targets.Length == 0) return;
        Try(() => Mutate(targets.Length == 1 ? $"{action}: {targets[0].Name}" : $"{action}: {targets.Length} objects", () =>
        {
            foreach (var node in targets)
            {
                var (position, rotation) = pose(node);
                TransformGesture.SetWorldPose(node, position, rotation);
            }
        }, nodes: targets));
    }

    /// <summary>Ctrl+Shift+N: an empty node at the scene root, at the Scene View pivot, selected for naming.</summary>
    private void CreateEmptyNode() => Try(() => Mutate("Add empty", () =>
    {
        var node = SceneEditing.Add(_editScene, null, "Empty", "Empty");
        node.Transform.Position = _viewPivot;
        _selection.Replace(node.Id);
    }));

    /// <summary>Alt+Shift+A: shows or hides the selection, all following the active node's new state.</summary>
    private void ToggleSelectionActive()
    {
        var targets = SelectedSubtrees();
        if (targets.Length == 0) return;
        var active = targets.FirstOrDefault(node => node.Id == _selection.Active) ?? targets[0];
        var visible = !active.Visible;
        Try(() => Mutate(visible ? "Activate selection" : "Deactivate selection", () =>
        {
            foreach (var node in targets) node.Visible = visible;
        }, nodes: targets));
    }
}
