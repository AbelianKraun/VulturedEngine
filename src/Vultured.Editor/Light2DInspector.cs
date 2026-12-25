using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private static readonly Vector4 CasterColor = new(1, 0.55f, 0.3f, 0.9f);

    private sealed record OutlineDrag(Guid Node, string Component, Vector2[] Initial, (int Index, bool Added) Handle)
    {
        public bool Changed { get; set; }
    }

    /// <summary>The component whose outline shows its corners in the scene view, or null.</summary>
    private string? _outlineTool;
    private OutlineDrag? _outlineDrag;

    /// <summary>The fields of a Light 2D or a Shadow caster 2D that need more than their type.</summary>
    private bool DrawLight2DField(Node node, ComponentType type, ComponentField field, JsonObject settings)
    {
        var name = field.Name;
        var label = ComponentEditing.FieldLabel(type, name);
        switch (name)
        {
            case "cookie":
                var image = settings[name]?.GetValue<string>();
                if (AssetCombo(label, "None", ref image, hdr: false)) settings[name] = image;
                return true;
            case "region":
                var sheet = settings["cookie"]?.GetValue<string>() is { Length: > 0 } key ? _editScene.ResolveSceneTexture?.Invoke(key, false)?.Sprites : null;
                DrawRegionChoice(label, "Whole image", sheet, settings, name);
                return true;
            case "sortingLayers":
                var names = settings[name].Deserialize<string[]?>(Workspace.Json);
                if (!EditorWidgets.BeginCombo(label, Light2DEditing.Summary(names))) return true;
                foreach (var layer in SpriteLayers.Names.Concat((names ?? []).Where(each => !SpriteLayers.Contains(each))).ToArray())
                {
                    var on = names is null || names.Contains(layer);
                    if (EditorWidgets.Toggle($"{(SpriteLayers.Contains(layer) ? layer : $"Missing: {layer}")}##sorting{layer}", ref on))
                        settings[name] = JsonSerializer.SerializeToNode(Light2DEditing.Toggle(names, SpriteLayers.Names, layer), Workspace.Json);
                }
                ImGui.EndCombo();
                return true;
            case "points":
                DrawOutlineCorners(type.Name, settings, name);
                return true;
            default:
                return false;
        }
    }

    private void DrawRegionChoice(string label, string whole, SpriteSheet? sheet, JsonObject settings, string name)
    {
        var current = settings[name]?.GetValue<string>();
        var missing = current is not null && sheet?.Find(current) is null;
        if (!EditorWidgets.BeginCombo(label, current is null ? whole : missing ? $"Missing: {current}" : current)) return;
        if (EditorWidgets.SelectionRow($"{whole}##none", current is null)) settings[name] = null;
        foreach (var region in sheet?.Regions ?? [])
            if (EditorWidgets.SelectionRow($"{region.Name}##region", region.Name == current)) settings[name] = region.Name;
        ImGui.EndCombo();
    }

    private void DrawOutlineCorners(string component, JsonObject settings, string name)
    {
        var editing = _outlineTool == component;
        if (EditorWidgets.CheckProperty("Edit in the scene view", ref editing)) _outlineTool = editing ? component : null;
        ImGui.SetItemTooltip("Drag a corner to move it, or the middle of an edge to add one. Double-click a corner to remove it.");
        var points = settings[name]!.Deserialize<Vector2[]>(Workspace.Json)!;
        if (!EditorWidgets.TreeSection(EditorIcon.Layers, $"Corners ({points.Length})")) return;
        var remove = -1;
        var changed = false;
        for (var index = 0; index < points.Length; index++)
        {
            ImGui.PushID(index);
            changed |= EditorWidgets.DragFloat2($"Corner {index + 1}", ref points[index], 0.025f);
            if (points.Length > 3 && EditorWidgets.IconButton(EditorIcon.Trash2, "Remove corner")) remove = index;
            ImGui.PopID();
        }
        if (remove >= 0) points = Light2DEditing.Without(points, remove);
        if (changed || remove >= 0) settings[name] = JsonSerializer.SerializeToNode(points, Workspace.Json);
        ImGui.TreePop();
    }

    /// <summary>What the Shadow caster 2D card says under its fields.</summary>
    private void DrawCasterTools(Node node, ShadowCaster2DSettings settings)
    {
        if (Light2DEditing.Missing(node, settings) is { } missing) EditorWidgets.WrappedText(missing);
        else if (settings.Shape == ShadowCaster2DShape.Sprite && node.Runtime.ShadowCaster2D is { Outline.Count: > 0 } caster)
        {
            EditorWidgets.WrappedText($"{caster.Outline.Count} outline(s) with {caster.Outline.Sum(loop => loop.Length)} corners, from the opaque pixels.");
            if (EditorWidgets.Action("Turn into a polygon")) Try(() =>
            {
                var polygon = Light2DEditing.ToPolygon(caster);
                MutateNode($"Edit the shadow outline of {node.Name}", node, () => node.Components = node.Components! with { ShadowCaster2D = polygon });
                _outlineTool = "shadowCaster2D";
            });
        }
    }

    /// <summary>
    /// The corners of the outline being edited, as handles in the plane of <paramref name="node"/>. Returns whether it holds
    /// the mouse, so the click does not select something else.
    /// </summary>
    private bool DrawOutlineHandles(Node node, ImDrawListPtr draw, Vector2 origin, Vector2 size, Vector2 mouse, bool canStart)
    {
        if (_outlineTool is not { } component || Light2DEditing.Points(node, component) is not { } points) return false;
        var world = node.WorldMatrix;
        if (!Matrix4x4.Invert(world, out var inverse)) return false;
        var screen = new Vector2[points.Length];
        for (var index = 0; index < points.Length; index++)
        {
            var corner = _viewCamera.WorldToScreenPoint(Vector3.Transform(new Vector3(points[index], 0), world), size);
            if (!corner.InDepthRange) return false;
            screen[index] = corner.Position;
        }

        if (_outlineDrag is { } given && ImGui.IsKeyPressed(ImGuiKey.Escape, repeat: false))
        {
            _cancelEdit |= given.Changed;
            _outlineDrag = null;
        }
        var hover = canStart ? Light2DEditing.Pick(screen, mouse, 9 * Scale) : null;
        if (hover is { Added: true } && points.Length >= Light2DEditing.MaxPoints(component)) hover = null;
        if (_outlineDrag is null && hover is { } handle)
        {
            if (!handle.Added && points.Length > 3 && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            {
                Try(() => MutateNode($"Remove a corner of {node.Name}", node, () => Light2DEditing.SetPoints(node, component, Light2DEditing.Without(points, handle.Index))));
                return true;
            }
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _outlineDrag = new(node.Id, component, points, handle);
        }
        if (_outlineDrag is { } drag && LocalPoint() is { } to && (drag.Changed || ImGui.IsMouseDragging(ImGuiMouseButton.Left)))
        {
            var updated = Light2DEditing.Drag(drag.Initial, drag.Handle, to);
            if (!updated.AsSpan().SequenceEqual(points)) Try(() =>
            {
                MutateNode($"Edit the outline of {node.Name}", node, () => Light2DEditing.SetPoints(node, component, updated), mergeUndo: drag.Changed);
                drag.Changed = true;
            });
        }

        var (ink, dark) = (Color(component == "light2D" ? LightColor : CasterColor), Color(new(0.07f, 0.10f, 0.14f, 0.95f)));
        var active = _outlineDrag?.Handle ?? hover;
        for (var index = 0; index < screen.Length; index++)
        {
            var (at, middle) = (origin + screen[index], origin + (screen[index] + screen[(index + 1) % screen.Length]) / 2);
            draw.AddLine(at, origin + screen[(index + 1) % screen.Length], ink, 1.5f * Scale);
            draw.AddCircleFilled(middle, (active == (index + 1, true) ? 5 : 3) * Scale, active == (index + 1, true) ? ink : dark);
            draw.AddCircle(middle, (active == (index + 1, true) ? 5 : 3) * Scale, ink);
            draw.AddCircleFilled(at, (active == (index, false) ? 7 : 5) * Scale, ink);
            draw.AddCircle(at, (active == (index, false) ? 7 : 5) * Scale, dark);
        }
        return _outlineDrag is not null || hover is not null;

        Vector2? LocalPoint()
        {
            var ray = _viewCamera.ScreenPointToRay(mouse, size);
            var (from, along) = (Vector3.Transform(ray.Origin, inverse), Vector3.TransformNormal(ray.Direction, inverse));
            var distance = -from.Z / along.Z;
            if (!float.IsFinite(distance)) return null;
            var at = from + along * distance;
            if (_grid2D is null) return new(at.X, at.Y);
            var plane = Vector3.Transform(at, world);
            var snapped = Vector3.Transform(new Vector3(SnapPoint(new(plane.X, plane.Y)), plane.Z), inverse);
            return new(snapped.X, snapped.Y);
        }
    }

    /// <summary>The reach of a selected 2D light, in the plane it lights.</summary>
    private void Light2DOutline(Node node, Light2DSettings light, Matrix4x4 world)
    {
        var at = world.Translation;
        switch (light.Type)
        {
            case Light2DType.Point:
                DebugDraw.Circle(at, Vector3.UnitZ, light.Radius, LightColor);
                if (light.InnerRadius > 0) DebugDraw.Circle(at, Vector3.UnitZ, light.InnerRadius, LightColor with { W = 0.4f });
                break;
            case Light2DType.Spot:
                var forward = MathF.Atan2(world.M12, world.M11);
                Wedge(light.OuterAngle, LightColor);
                Wedge(light.InnerAngle, LightColor with { W = 0.4f });
                break;

                void Wedge(float half, Vector4 color)
                {
                    const int steps = 24;
                    var from = Rim(-1);
                    if (half < MathF.PI) DebugDraw.Line(at, from, color);
                    for (var step = 1; step <= steps; step++)
                    {
                        var to = Rim(step * 2f / steps - 1);
                        DebugDraw.Line(from, to, color);
                        from = to;
                    }
                    if (half < MathF.PI) DebugDraw.Line(from, at, color);

                    Vector3 Rim(float side)
                    {
                        var (sin, cos) = MathF.SinCos(forward + side * half);
                        return at + new Vector3(cos, sin, 0) * light.Radius;
                    }
                }
            case Light2DType.Freeform when _outlineTool != "light2D":
                for (var index = 0; index < light.Points.Length; index++)
                    DebugDraw.Line(Vector3.Transform(new Vector3(light.Points[index], 0), world),
                        Vector3.Transform(new Vector3(light.Points[(index + 1) % light.Points.Length], 0), world), LightColor);
                break;
            case Light2DType.Sprite when node.Runtime.Light2D is { } runtime && runtime.Image(_editScene.ResolveSceneTexture) is { } image:
                var (min, extent, _) = runtime.Frame(image);
                DrawFlatBox(node, new Aabb(new(min, 0), new(min + extent, 0)), LightColor);
                break;
        }
    }

    private void DrawCasterOutline(Node node)
    {
        if (_outlineTool == "shadowCaster2D" && Light2DEditing.Points(node, "shadowCaster2D") is not null) return;
        var depth = node.WorldMatrix.Translation.Z;
        foreach (var piece in node.Runtime.ShadowCaster2D?.Pieces(_editScene) ?? [])
            foreach (var (a, b) in piece.Edges)
                DebugDraw.Line(new(a, depth), new(b, depth), CasterColor);
    }
}
