using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Player;

namespace Vultured.Editor;

internal static class HitboxEditing
{
    /// <summary>The hitboxes made from the model of the Animator on <paramref name="node"/>.</summary>
    /// <exception cref="ArgumentException">There is no Animator with a model.</exception>
    public static HitboxSettings[] Fit(Node node, ProjectAssets assets) => node.Components?.Animator?.Asset is { } asset
        ? HitboxFit.ToModel(assets.Read(asset)) : throw new ArgumentException($"'{node.Name}' has no Animator with a model whose hitboxes could be made.");

    /// <summary>One hitbox with the size of the skin its bone moves; its name, group and bone stay.</summary>
    public static HitboxSettings Fit(HitboxSettings hitbox, IReadOnlyList<HitboxSettings> made)
    {
        var like = made.FirstOrDefault(other => other.Bone == hitbox.Bone)
            ?? throw new ArgumentException($"The bone '{hitbox.Bone}' moves too little of the skin for a hitbox of its own.");
        return hitbox.With(like.Collider);
    }

    /// <summary>
    /// Where the bones of a model are drawn while its nodes stay where the scene has them, as in Edit mode: the skins alone
    /// take the pose there.
    /// </summary>
    public sealed class ShownBones(ModelInstance model)
    {
        private readonly Dictionary<Node, (int Skin, int Joint, Matrix4x4 Bind)> _joints = Joints(model);

        private static Dictionary<Node, (int, int, Matrix4x4)> Joints(ModelInstance model)
        {
            var found = new Dictionary<Node, (int, int, Matrix4x4)>();
            if (model.Data is not { } data) return found;
            var nodes = ModelHierarchy.Match(data, model.Root);
            var drawn = Enumerable.Range(0, data.Skins.Count).Where(skin => data.Nodes.Select((node, id) => (node, id)).Any(each => each.node.Skin == skin && nodes[each.id] is not null)).ToArray();
            for (var skin = 0; skin < Math.Min(drawn.Length, model.Skins.Length); skin++)
                for (var joint = 0; joint < data.Skins[drawn[skin]].Joints.Count; joint++)
                    if (nodes[data.Skins[drawn[skin]].Joints[joint]] is { } bone && Matrix4x4.Invert(data.Skins[drawn[skin]].InverseBindMatrices[joint], out var bind))
                        found.TryAdd(bone, (skin, joint, bind));
            return found;
        }

        public Matrix4x4? Of(Node bone) => _joints.TryGetValue(bone, out var at)
            ? at.Bind * model.Skins[at.Skin].JointMatrices[at.Joint] * model.Root.WorldMatrix : null;
    }
}

internal sealed partial class EditorTools
{
    private Operation[] HitboxTools() =>
    [
        Change("hitbox_fit", "Give a character the Hitboxes component with a shape for each larger bone, made from the skin of its Animator's model and named after the bones, or size one hitbox again.", (scene, args) =>
        {
            var node = SceneEditing.Find(scene, args.Id("nodeId"));
            var made = HitboxEditing.Fit(node, Assets);
            var settings = node.Components!.Hitboxes ?? new();
            var shapes = settings.Shapes ?? [];
            if (args.TextOrNull("name") is { } name)
            {
                var index = Array.FindIndex(shapes, shape => shape.Name == name);
                if (index < 0) throw new ArgumentException($"'{node.Name}' has no hitbox '{name}'.");
                shapes = [.. shapes[..index], HitboxEditing.Fit(shapes[index], made), .. shapes[(index + 1)..]];
            }
            else shapes = made;
            node.Components = node.Components with { Hitboxes = settings with { Shapes = shapes } };
            return new { nodeId = node.Id, shapes };
        }, [NodeId(), Value("name", "The hitbox to size again. Without it all the hitboxes are replaced.", false)]),
    ];
}

internal sealed partial class EditorApp
{
    private readonly ConditionalWeakTable<ModelInstance, HitboxEditing.ShownBones> _shownBones = new();
    private SceneHitboxes? _editHitboxes;
    private Scene? _editHitboxesScene;
    private bool _showHitboxHandles;
    /// <summary>The place in the Hitboxes component of the shape with the handles.</summary>
    private int _hitbox;

    private SceneHitboxes EditHitboxes
    {
        get
        {
            if (_editHitboxes is null || _editHitboxesScene != _editScene) (_editHitboxes, _editHitboxesScene) = (new(_editScene, ShownBone), _editScene);
            return _editHitboxes;
        }
    }

    private Matrix4x4 ShownBone(Node bone)
    {
        for (var above = bone; above is not null; above = above.Parent)
            if (above.Components?.Animator is not null && _graphics.InstanceFor(above) is { } model)
                return _shownBones.GetValue(model, static each => new(each)).Of(bone) ?? bone.WorldMatrix;
        return bone.WorldMatrix;
    }

    /// <summary>The list of the Hitboxes component. False leaves the field to the general code.</summary>
    private bool DrawHitboxesField(Node node, string field, JsonObject settings)
    {
        if (field == "layer")
        {
            var layer = settings[field]!.GetValue<int>();
            if (SelectLayer("Hitbox layer", Layers, ref layer)) settings[field] = layer;
            return true;
        }
        if (field != "shapes") return false;
        var shapes = settings["shapes"]?.Deserialize<HitboxSettings[]>(Workspace.Json) ?? [];
        var next = shapes;
        var bones = SpringBoneNames(node);
        if (EditorWidgets.TreeSection(EditorIcon.Atom, $"Hitboxes ({shapes.Length})###hitboxes"))
        {
            for (var index = 0; index < shapes.Length; index++)
            {
                ImGui.PushID(index);
                if (EditorWidgets.TreeSection(EditorIcon.Atom, $"{shapes[index].Name} ({shapes[index].Group}{(shapes[index].Enabled ? "" : ", off")})###hitbox"))
                {
                    var edited = DrawHitbox(node, shapes[index], bones, shapes);
                    if (edited != shapes[index])
                    {
                        next = [.. shapes[..index], edited, .. shapes[(index + 1)..]];
                        _hitbox = index;
                    }
                    if (EditorWidgets.Action("Duplicate"))
                        next = [.. shapes[..(index + 1)], shapes[index] with { Name = Unused(shapes[index].Name, shapes.Select(shape => shape.Name)) }, .. shapes[(index + 1)..]];
                    ImGui.SameLine();
                    if (EditorWidgets.Action("Remove hitbox", EditorTone.Danger)) next = [.. shapes[..index], .. shapes[(index + 1)..]];
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }
            if (EditorWidgets.Action("Add hitbox"))
                next = [.. shapes, new() { Name = Unused("Hitbox", shapes.Select(shape => shape.Name)), Bone = bones.FirstOrDefault(bone => shapes.All(shape => shape.Bone != bone)) ?? "" }];
            ImGui.TreePop();
        }
        if (node.Components?.Animator?.Asset is not null && EditorWidgets.Action(shapes.Length == 0 ? "Make from the skeleton" : "Make again from the skeleton"))
            Try(() => next = HitboxEditing.Fit(node, _assets));
        if (next != shapes) WriteArray(settings, "shapes", next);
        return true;
    }

    private HitboxSettings DrawHitbox(Node node, HitboxSettings hitbox, string[] bones, HitboxSettings[] all)
    {
        var name = hitbox.Name;
        if (CommitText("Name", ref name) && !string.IsNullOrWhiteSpace(name) && all.All(other => other.Name != name.Trim())) hitbox = hitbox with { Name = name.Trim() };
        var enabled = hitbox.Enabled;
        if (EditorWidgets.CheckProperty("Enabled", ref enabled)) hitbox = hitbox with { Enabled = enabled };
        var bone = hitbox.Bone.Length > 0 ? hitbox.Bone : null;
        if (NameCombo("Bone", "This object", ref bone, bones)) hitbox = hitbox with { Bone = bone ?? "" };
        string? group = hitbox.Group;
        if (NameCombo("Known groups", null, ref group, new[] { HitboxGroups.Head, HitboxGroups.Body, HitboxGroups.Arms, HitboxGroups.Legs }.Union(all.Select(other => other.Group)))
            && group is not null) hitbox = hitbox with { Group = group };
        var typed = hitbox.Group;
        if (CommitText("Damage group", ref typed)) hitbox = hitbox with { Group = typed.Trim() };
        var shape = hitbox.Shape;
        if (EnumCombo("Shape", ref shape)) hitbox = hitbox with { Shape = shape, Height = MathF.Max(hitbox.Height, 2 * hitbox.Radius) };
        var size = hitbox.BoxSize;
        if (shape == HitboxShape.Box && EditorWidgets.DragFloat3("Size (m)", ref size, 0.005f)) hitbox = hitbox with { BoxSize = Vector3.Max(size, new(0.001f)) };
        if (shape != HitboxShape.Box && Number("Radius (m)", hitbox.Radius, 0.002f, 0.001f, 100) is { } radius)
            hitbox = hitbox with { Radius = radius, Height = MathF.Max(hitbox.Height, 2 * radius) };
        if (shape == HitboxShape.Capsule && Number("Height (m)", hitbox.Height, 0.005f, 0.002f, 100) is { } height)
            hitbox = hitbox with { Height = MathF.Max(height, 2 * hitbox.Radius) };
        var offset = hitbox.Offset;
        if (EditorWidgets.DragFloat3("Offset (m)", ref offset, 0.005f)) hitbox = hitbox with { Offset = offset };
        var rotation = hitbox.OffsetRotation;
        if (shape != HitboxShape.Sphere && EditorWidgets.RotationField("Rotation (°)", ref rotation)) hitbox = hitbox with { OffsetRotation = rotation };
        if (node.Components?.Animator?.Asset is not null && EditorWidgets.Action("Fit to the bone's skin"))
            Try(() => hitbox = HitboxEditing.Fit(hitbox, HitboxEditing.Fit(node, _assets)));
        return hitbox;
    }

    private void DrawHitboxTools(Node node)
    {
        if (node.Components?.Hitboxes?.Shapes is not { Length: > 0 } shapes) return;
        if (EditorWidgets.CheckProperty("Hitbox gizmo", ref _showHitboxHandles) && _showHitboxHandles) (_showColliderHandles, _showRagdollHandles) = (false, false);
        if (!_showHitboxHandles) return;
        EnumCombo("Hitbox tool", ref _colliderMode);
        _hitbox = Math.Clamp(_hitbox, 0, shapes.Length - 1);
        if (!EditorWidgets.BeginCombo("Edited hitbox", shapes[_hitbox].Name)) return;
        for (var index = 0; index < shapes.Length; index++)
            if (EditorWidgets.SelectionRow($"{shapes[index].Name}##{index}", index == _hitbox)) _hitbox = index;
        ImGui.EndCombo();
    }

    private static bool HasHitboxes(Node? node) => node?.Components?.Hitboxes?.Shapes is { Length: > 0 };

    /// <summary>The handles of one hitbox. A click on another one gives it the handles.</summary>
    private bool DrawHitboxHandles(Node node, Vector2 mouse, Vector2 windowSize, bool overView)
    {
        var shapes = node.Components!.Hitboxes!.Shapes!;
        _hitbox = Math.Clamp(_hitbox, 0, shapes.Length - 1);
        EditHitboxes.Draw(node);
        var part = _hitbox;
        var frame = EditHitboxes.Frames(node).FirstOrDefault(each => ReferenceEquals(each.Hitbox, shapes[part]));
        var captured = false;
        if (frame.Hitbox is not null)
        {
            var settings = frame.Hitbox.Collider;
            var shape = Physics.ColliderGeometry.Shape(node, settings, frame.Scale, static _ => null, Physics.ConvexDecomposition.Cached);
            var center = frame.Center + Vector3.Transform(settings.Offset * frame.Scale, frame.Rotation);
            captured = DrawColliderHandles(node, part, settings, shape, (frame.Scale, frame.Rotation), center,
                frame.Rotation * Quaternion.Normalize(settings.OffsetRotation), mouse, windowSize, overView, (edited, merge) =>
                    MutateNode($"Edit hitbox of {node.Name}", node, () => SetHitbox(node, part, edited), mergeUndo: merge));
        }
        if (captured || !overView || !ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return captured;
        var ray = _viewCamera.ScreenPointToRay(mouse, windowSize);
        if (!EditHitboxes.Raycast(ray, _viewCamera.Far, out var hit) || hit.Node != node) return false;
        _hitbox = Array.FindIndex(shapes, each => each.Name == hit.Name);
        return true;
    }

    private static void SetHitbox(Node node, int part, ColliderSettings shape)
    {
        var hitboxes = node.Components!.Hitboxes!;
        node.Components = node.Components with { Hitboxes = hitboxes with { Shapes = [.. hitboxes.Shapes!.Select((each, index) => index == part ? each.With(shape) : each)] } };
    }

    /// <summary>The update rates of an Animator, by distance.</summary>
    private static void DrawUpdateRates(JsonObject settings, AnimatorUpdateRate[] rates)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.Eye, $"Update rates ({rates.Length})###updateRates")) return;
        var next = rates;
        for (var index = 0; index < rates.Length; index++)
        {
            ImGui.PushID(index);
            var rate = rates[index];
            if (Number("Beyond (m)", rate.Distance, 0.2f, 0, 100000) is { } distance) rate = rate with { Distance = distance };
            if (Number("Poses per second", rate.Rate, 0.1f, 0.1f, 1000) is { } poses) rate = rate with { Rate = poses };
            if (rate != rates[index]) next = [.. rates[..index], rate, .. rates[(index + 1)..]];
            if (EditorWidgets.Action("Remove rate", EditorTone.Danger)) next = [.. rates[..index], .. rates[(index + 1)..]];
            ImGui.PopID();
        }
        if (EditorWidgets.Action("Add rate"))
            next = [.. rates, rates.Length == 0 ? new(20, 20) : new(rates.Max(rate => rate.Distance) * 2, MathF.Max(1, rates.Min(rate => rate.Rate) / 2))];
        if (next != rates) WriteArray(settings, "updateRates", next);
        ImGui.TreePop();
    }
}
