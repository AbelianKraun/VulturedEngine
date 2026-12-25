using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Physics;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private sealed record HullSplit(Task<IReadOnlyList<MeshData>> Task, Stopwatch Clock);

    private readonly Dictionary<(MeshData Mesh, ConvexDecompositionSettings Settings), HullSplit> _hullSplits = [];
    private bool _colorHulls = true;

    private static Vector4 HullColor(int hull)
    {
        // Steps of the golden angle keep neighbours in the list apart.
        ImGui.ColorConvertHSVtoRGB(hull * 0.618034f % 1, 0.65f, 1, out var r, out var g, out var b);
        return new(r, g, b, 1);
    }

    /// <summary>The hulls of a mesh from the project's Library, or null while a thread of the pool works them out or when it failed.</summary>
    private IReadOnlyList<MeshData>? Hulls(MeshData mesh, ConvexDecompositionSettings? settings)
    {
        var key = (mesh, settings ?? new());
        if (_hullSplits.TryGetValue(key, out var split)) return split.Task.IsCompletedSuccessfully ? split.Task.Result : null;
        // One at a time: while a slider moves, the settings in between are not worth the wait.
        if (key.Item2.Problem is not null || _hullSplits.Values.Any(other => !other.Task.IsCompleted)) return null;
        if (_hullSplits.Count >= 64) _hullSplits.Clear();
        var clock = Stopwatch.StartNew();
        _hullSplits[key] = new(Task.Run(() =>
        {
            var hulls = _assets.SplitConvex(mesh, key.Item2);
            clock.Stop();
            return hulls;
        }), clock);
        return null;
    }

    /// <summary>The list of shapes of a Colliders component.</summary>
    private void DrawColliders(Node node, JsonObject settings)
    {
        var shapes = settings["shapes"].Deserialize<ColliderSettings[]>(Workspace.Json)!;
        var next = shapes;
        for (var index = 0; index < shapes.Length; index++)
        {
            ImGui.PushID(index);
            var title = shapes[index].Name is { Length: > 0 } name ? name : ComponentEditing.FieldLabel(shapes[index].Shape.ToString());
            if (EditorWidgets.TreeSection(EditorIcon.Atom, $"{index}. {title}{(shapes[index].Enabled ? "" : " (off)")}###collider"))
            {
                if (DrawColliderSettings(node, shapes[index]) is var edited && edited != shapes[index])
                {
                    next = [.. shapes[..index], edited, .. shapes[(index + 1)..]];
                    _colliderPart = index;
                }
                if (EditorWidgets.Action("Duplicate")) next = [.. shapes[..(index + 1)], .. shapes[index..]];
                ImGui.SameLine();
                if (shapes.Length > 1 && EditorWidgets.Action("Remove collider", EditorTone.Danger)) next = [.. shapes[..index], .. shapes[(index + 1)..]];
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (EditorWidgets.Action("Add collider")) next = [.. shapes, new()];
        if (next != shapes) WriteArray(settings, "shapes", next);
    }

    private ColliderSettings DrawColliderSettings(Node node, ColliderSettings collider)
    {
        var name = collider.Name ?? "";
        if (EditorWidgets.InputText("Name", ref name, 64)) collider = collider with { Name = name.Length == 0 ? null : name };
        var enabled = collider.Enabled;
        if (EditorWidgets.CheckProperty("Enabled", ref enabled)) collider = collider with { Enabled = enabled };
        var shape = collider.Shape;
        if (EnumCombo("Shape", ref shape) && shape != BodyShape.None)
            collider = collider with { Shape = shape, Height = shape == BodyShape.Capsule ? MathF.Max(collider.Height, 2 * collider.Radius) : collider.Height };
        shape = collider.Shape;
        var size = collider.BoxSize;
        if (shape == BodyShape.Box && EditorWidgets.DragFloat3("Size (m)", ref size, 0.02f)) collider = collider with { BoxSize = Vector3.Max(size, new(0.001f)) };
        var radius = collider.Radius;
        if (shape is BodyShape.Sphere or BodyShape.Capsule && EditorWidgets.DragFloat("Radius (m)", ref radius, 0.01f))
        {
            radius = MathF.Max(0.001f, radius);
            collider = collider with { Radius = radius, Height = shape == BodyShape.Capsule ? MathF.Max(collider.Height, 2 * radius) : collider.Height };
        }
        var height = collider.Height;
        if (shape == BodyShape.Capsule && EditorWidgets.DragFloat("Height (m)", ref height, 0.02f)) collider = collider with { Height = MathF.Max(height, 2 * collider.Radius) };
        if (shape == BodyShape.ConvexPieces)
        {
            var decomposition = collider.Decomposition;
            if (DrawDecomposition(node, ref decomposition)) collider = collider with { Decomposition = decomposition };
        }
        var offset = collider.Offset;
        if (EditorWidgets.DragFloat3("Offset (m)", ref offset, 0.02f)) collider = collider with { Offset = offset };
        var rotation = collider.OffsetRotation;
        if (shape != BodyShape.Sphere && EditorWidgets.RotationField("Rotation (°)", ref rotation)) collider = collider with { OffsetRotation = rotation };
        var trigger = collider.IsTrigger;
        if (EditorWidgets.CheckProperty("Trigger", ref trigger)) collider = collider with { IsTrigger = trigger };
        var layered = collider.Layer is not null;
        if (EditorWidgets.CheckProperty("Own layer", ref layered)) collider = collider with { Layer = layered ? CompoundShapes.BodyOf(node)?.Components?.Body?.Layer ?? 0 : null };
        if (collider.Layer is { } layer && SelectLayer("Collision layer", Layers, ref layer)) collider = collider with { Layer = layer };
        if (collider.IsTrigger) return collider;
        var surface = collider.Surface;
        if (PickSurface(ref surface)) collider = collider with { Surface = surface };
        var (rest, slide, bounce) = (collider.StaticFriction, collider.DynamicFriction, collider.Restitution);
        if (EditorWidgets.DragFloat("Static friction", ref rest, 0.01f)) collider = collider with { StaticFriction = MathF.Max(0, rest) };
        if (EditorWidgets.DragFloat("Dynamic friction", ref slide, 0.01f)) collider = collider with { DynamicFriction = MathF.Max(0, slide) };
        if (EditorWidgets.DragFloat("Restitution", ref bounce, 0.01f)) collider = collider with { Restitution = Math.Clamp(bounce, 0, 1) };
        return collider;
    }

    /// <summary>How a mesh splits into hulls, with what came of it.</summary>
    private bool DrawDecomposition(Node node, ref ConvexDecompositionSettings? settings)
    {
        var before = settings ?? new();
        var next = before;
        var quality = next.Quality;
        if (EnumCombo("Quality", ref quality)) next = next with { Quality = quality };
        var hulls = next.MaxHulls;
        if (EditorWidgets.DragInt("Most hulls", ref hulls, 0.2f, 1, 128)) next = next with { MaxHulls = Math.Clamp(hulls, 1, 128) };
        var vertices = next.MaxVertices;
        if (EditorWidgets.DragInt("Vertices per hull", ref vertices, 0.2f, 4, 255)) next = next with { MaxVertices = Math.Clamp(vertices, 4, 255) };
        var resolution = next.Resolution;
        if (EditorWidgets.DragInt("Resolution (0 = quality)", ref resolution, 0.5f, 0, 256)) next = next with { Resolution = resolution <= 0 ? 0 : Math.Clamp(resolution, 8, 256) };
        EditorWidgets.CheckProperty("Color the hulls", ref _colorHulls);
        if (node.MeshRenderer?.Mesh?.Source is { } source)
        {
            var made = Hulls(source, next);
            var split = _hullSplits.GetValueOrDefault((source, next));
            if (split?.Task.Exception is { } error) EditorWidgets.ErrorText(error.GetBaseException().Message);
            else if (made is null) ImGui.TextWrapped("Splitting the mesh...");
            else EditorWidgets.WrappedText($"{made.Count} {(made.Count == 1 ? "hull" : "hulls")} with {made.Sum(hull => hull.Vertices.Select(vertex => vertex.Position).Distinct().Count())} vertices from {source.Indices.Count / 3} triangles{SplitTime(split!.Clock.Elapsed.TotalSeconds)}.");
        }
        if (next == before) return false;
        settings = next;
        return true;
    }

    private static string SplitTime(double seconds) => seconds < 0.05 ? ", kept in the Library" : FormattableString.Invariant($", in {seconds:0.0} s");

    /// <summary>The scene view tools of a node's shapes, and which shapes its body is made of.</summary>
    private void DrawColliderTools(Node node, bool ofBody)
    {
        var shapes = NodeColliders(node);
        if (shapes.Length > 0) DrawShapeTools(node, shapes, ofBody);
        if (!ofBody) return;
        var parts = CompoundShapes.Of(node).ToArray();
        if (parts.Length == 0) ImGui.TextWrapped("The body has no shape. Add a Colliders component here or on the objects below.");
        if (parts.Length < 2 && parts.All(part => part.Node == node) || !EditorWidgets.TreeSection(EditorIcon.Atom, $"Shapes of the body ({parts.Length})###compound")) return;
        foreach (var part in parts)
        {
            var label = $"{part.Name}: {ComponentEditing.FieldLabel(part.Settings.Shape.ToString()).ToLowerInvariant()}"
                + (part.Settings.Enabled ? "" : ", off") + (part.Settings.IsTrigger ? ", trigger" : "");
            if (!EditorWidgets.SelectionRow($"{label}##{part.Node.Id}/{part.Index}", part.Node == node && part.Index == ActiveCollider(shapes))) continue;
            _colliderPart = part.Index;
            if (part.Node != node) _selection.Replace(part.Node.Id);
        }
        ImGui.TreePop();
    }

    private void DrawShapeTools(Node node, (int Part, ColliderSettings Settings)[] shapes, bool ofBody)
    {
        EditorWidgets.CheckProperty("Collider gizmo", ref _showColliderHandles);
        var active = ActiveCollider(shapes);
        if (_showColliderHandles)
        {
            EnumCombo("Collider tool", ref _colliderMode);
            if (shapes.Length > 1 && EditorWidgets.BeginCombo("Edited shape", Title(active)))
            {
                foreach (var (part, _) in shapes)
                    if (EditorWidgets.SelectionRow($"{Title(part)}##{part}", part == active)) _colliderPart = part;
                ImGui.EndCombo();
            }
        }
        var settings = shapes.First(shape => shape.Part == active).Settings;
        if (settings.Shape is BodyShape.Box or BodyShape.Sphere or BodyShape.Capsule && (active < 0 == ofBody))
        {
            ImGui.BeginDisabled(!Editing);
            if (EditorWidgets.Action(shapes.Length > 1 ? $"Fit {Title(active)} to mesh" : "Fit to mesh"))
                Try(() =>
                {
                    var fitted = ColliderEditing.Fit(node, settings, each => each.MeshRenderer?.Mesh?.Source);
                    MutateNode($"Fit collider of {node.Name}", node, () => SetCollider(node, active, fitted));
                });
            ImGui.EndDisabled();
        }

        string Title(int part) => part < 0 ? "Body shape" : $"{part}. {(shapes.First(shape => shape.Part == part).Settings is { Name.Length: > 0 } named ? named.Name : "Collider")}";
    }
}
