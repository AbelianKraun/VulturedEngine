using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Animation;

namespace Vultured.Editor;

internal static class SpringBonesEditing
{
    private static readonly string[] Swinging = ["hair", "tail", "cape", "cloak", "strap", "braid", "skirt", "ear", "scarf"];

    /// <summary>A chain on the bones whose names say that they swing; the last bone when none does.</summary>
    public static SpringChainSettings Suggest(IReadOnlyList<string> bones, IEnumerable<SpringChainSettings> others)
    {
        var taken = others.Select(chain => chain.Root).ToHashSet();
        foreach (var word in Swinging)
            foreach (var bone in bones)
                if (bone.StartsWith(word, StringComparison.OrdinalIgnoreCase) && !taken.Contains(bone) && !taken.Contains(bone[..word.Length] + "*"))
                    return new() { Root = bone[..word.Length] + "*" };
        return new() { Root = bones.LastOrDefault(bone => !taken.Contains(bone)) ?? "Tail*" };
    }

    /// <summary>Colliders for the parts of a body that the bones' names tell: the head, the torso, the arms and the legs.</summary>
    public static SpringColliderSettings[] Body(IReadOnlyList<string> bones)
    {
        var made = new List<SpringColliderSettings>();
        if (Named(null, "head") is { } head) made.Add(new() { Bone = head, Radius = 0.12f, Offset = new(0, 0.08f, 0) });
        Bar(null, ["hips", "pelvis"], ["neck", "head"], 0.14f);
        foreach (var side in new[] { "l", "r" })
        {
            Bar(side, ["upperarm", "arm"], ["lowerarm", "forearm"], 0.06f);
            Bar(side, ["upperleg", "upleg", "thigh"], ["lowerleg", "leg", "shin", "calf"], 0.09f);
        }
        return [.. made];

        void Bar(string? side, string[] from, string[] to, float radius)
        {
            if (Named(side, from) is { } start && Named(side, to) is { } end && start != end)
                made.Add(new() { Bone = start, EndBone = end, Shape = SpringColliderShape.Capsule, Radius = radius });
        }

        // The side is a word of its own or in front: "UpperArm.L", "arm_l", "LeftArm".
        string? Named(string? side, params string[] words) => words
            .Select(word => bones.Where(bone => (side is null || Side(bone) == side) && Plain(bone).EndsWith(word, StringComparison.Ordinal)).MinBy(bone => bone.Length))
            .FirstOrDefault(bone => bone is not null);

        static string? Side(string bone)
        {
            var name = bone.ToLowerInvariant();
            foreach (var (word, letter) in new[] { ("left", "l"), ("right", "r") })
                if (name.Contains(word) || name.EndsWith("." + letter) || name.EndsWith("_" + letter)) return letter;
            return null;
        }

        static string Plain(string bone)
        {
            var name = bone.ToLowerInvariant().Replace("left", "").Replace("right", "");
            if (name.EndsWith(".l") || name.EndsWith(".r") || name.EndsWith("_l") || name.EndsWith("_r")) name = name[..^2];
            return name.Replace("_", "").Replace(" ", "");
        }
    }
}

internal sealed partial class EditorApp
{
    /// <summary>The lists of the Spring bones component. False leaves the field to the general code.</summary>
    private bool DrawSpringBonesField(Node node, string name, JsonObject settings)
    {
        if (name is not ("chains" or "colliders")) return false;
        var bones = SpringBoneNames(node);
        if (name == "chains") DrawSpringChains(settings, bones);
        else DrawSpringColliders(settings, bones);
        return true;
    }

    /// <summary>The bones the component can name: those of the Animator on the node, above it or below it, else the nodes below.</summary>
    private string[] SpringBoneNames(Node node)
    {
        ModelInstance? model = null;
        for (var above = node; above is not null && model is null; above = above.Parent) model = Posed(above);
        model ??= SceneEditing.Traverse(node).Select(Posed).FirstOrDefault(found => found is not null);
        return [.. (model?.Bones ?? SceneEditing.Traverse(node).Skip(1).Select(child => child.Name)).Where(bone => bone.Length > 0).Distinct()];

        ModelInstance? Posed(Node owner) => owner.Components?.Animator is null ? null : _graphics.InstanceFor(owner);
    }

    private void DrawSpringChains(JsonObject settings, string[] bones)
    {
        var chains = settings["chains"]?.Deserialize<SpringChainSettings[]>(Workspace.Json) ?? [];
        if (!EditorWidgets.TreeSection(EditorIcon.Bone, $"Chains ({chains.Length})###chains")) return;
        var next = chains;
        for (var index = 0; index < chains.Length; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(EditorIcon.Bone, $"{chains[index].Root}###chain"))
            {
                var edited = DrawSpringChain(chains[index], bones);
                if (edited != chains[index]) next = [.. chains[..index], edited, .. chains[(index + 1)..]];
                if (EditorWidgets.Action("Remove chain", EditorTone.Danger)) next = [.. chains[..index], .. chains[(index + 1)..]];
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (EditorWidgets.Action("Add chain")) next = [.. chains, SpringBonesEditing.Suggest(bones, chains)];
        if (next != chains) WriteArray(settings, "chains", next);
        ImGui.TreePop();
    }

    private SpringChainSettings DrawSpringChain(SpringChainSettings chain, string[] bones)
    {
        var edited = chain;
        string? picked = chain.Root;
        if (NameCombo("First bone", null, ref picked, bones) && picked is not null) edited = edited with { Root = picked };
        var root = chain.Root;
        if (CommitText("Name or pattern", ref root) && !string.IsNullOrWhiteSpace(root)) edited = edited with { Root = root.Trim() };
        var exclude = string.Join(", ", chain.Exclude ?? []);
        if (CommitText("Leave out", ref exclude))
        {
            var names = exclude.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            edited = edited with { Exclude = names.Length > 0 ? names : null };
        }

        if (Number("Stiffness (swings/s)", chain.Stiffness, 0.02f, 0, 30) is { } stiffness) edited = edited with { Stiffness = stiffness };
        if (Number("Damping", chain.Damping, 0.01f, 0, 10) is { } damping) edited = edited with { Damping = damping };
        if (Number("Drag (1/s)", chain.Drag, 0.02f, 0, 1000) is { } drag) edited = edited with { Drag = drag };
        if (Number("Gravity (m/s²)", chain.Gravity, 0.05f, -1000, 1000) is { } gravity) edited = edited with { Gravity = gravity };
        var direction = chain.GravityDirection;
        if (EditorWidgets.DragFloat3("Gravity direction", ref direction, 0.02f) && direction.LengthSquared() > 1e-12f) edited = edited with { GravityDirection = direction };
        var (move, turn) = (chain.MoveInertia, chain.TurnInertia);
        if (EditorWidgets.SliderFloat("Lag when moving", ref move, 0, 1)) edited = edited with { MoveInertia = Math.Clamp(move, 0, 1) };
        if (EditorWidgets.SliderFloat("Lag when turning", ref turn, 0, 1)) edited = edited with { TurnInertia = Math.Clamp(turn, 0, 1) };
        var (angle, stretch) = (chain.MaxAngle, chain.Stretch);
        if (EditorWidgets.SliderFloat("Max bend (°)", ref angle, 0, 180)) edited = edited with { MaxAngle = Math.Clamp(angle, 0, 180) };
        if (EditorWidgets.SliderFloat("Stretch", ref stretch, 0, 1)) edited = edited with { Stretch = Math.Clamp(stretch, 0, 1) };
        if (Number("Last bone length (m)", chain.EndLength, 0.002f, 0, 100) is { } length) edited = edited with { EndLength = length };
        var collides = chain.Collides;
        if (EditorWidgets.CheckProperty("Collides", ref collides)) edited = edited with { Collides = collides };
        if (collides && Number("Radius (m)", chain.Radius, 0.001f, 0, 100) is { } radius) edited = edited with { Radius = radius };

        // The curve editor works on JSON fields, so the chain goes through one.
        var fields = JsonSerializer.SerializeToNode(edited, Workspace.Json)!.AsObject();
        var before = fields.ToJsonString();
        DrawKeyframes(fields, "stiffnessCurve", "Stiffness along the chain", chain.StiffnessCurve?.ToArray() ?? []);
        DrawKeyframes(fields, "dampingCurve", "Damping along the chain", chain.DampingCurve?.ToArray() ?? []);
        DrawKeyframes(fields, "dragCurve", "Drag along the chain", chain.DragCurve?.ToArray() ?? []);
        DrawKeyframes(fields, "gravityCurve", "Gravity along the chain", chain.GravityCurve?.ToArray() ?? []);
        DrawKeyframes(fields, "radiusCurve", "Radius along the chain", chain.RadiusCurve?.ToArray() ?? []);
        return fields.ToJsonString() == before ? edited : fields.Deserialize<SpringChainSettings>(Workspace.Json)!;
    }

    private void DrawSpringColliders(JsonObject settings, string[] bones)
    {
        var colliders = settings["colliders"]?.Deserialize<SpringColliderSettings[]>(Workspace.Json) ?? [];
        if (!EditorWidgets.TreeSection(EditorIcon.Atom, $"Colliders ({colliders.Length})###colliders")) return;
        var next = colliders;
        for (var index = 0; index < colliders.Length; index++)
        {
            ImGui.PushID(index);
            var collider = colliders[index];
            if (EditorWidgets.TreeSection(EditorIcon.Atom, $"{(collider.Bone.Length > 0 ? collider.Bone : "This object")}###collider"))
            {
                var edited = DrawSpringCollider(collider, bones);
                if (edited != collider) next = [.. colliders[..index], edited, .. colliders[(index + 1)..]];
                if (EditorWidgets.Action("Remove collider", EditorTone.Danger)) next = [.. colliders[..index], .. colliders[(index + 1)..]];
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (EditorWidgets.Action("Add collider"))
            next = [.. colliders, new() { Bone = bones.FirstOrDefault(bone => bone.Contains("head", StringComparison.OrdinalIgnoreCase)) ?? "" }];
        if (colliders.Length == 0 && SpringBonesEditing.Body(bones) is { Length: > 0 } body && EditorWidgets.Action("Add body colliders")) next = body;
        if (next != colliders) WriteArray(settings, "colliders", next);
        ImGui.TreePop();
    }

    private static SpringColliderSettings DrawSpringCollider(SpringColliderSettings collider, string[] bones)
    {
        var edited = collider;
        var bone = collider.Bone.Length > 0 ? collider.Bone : null;
        if (NameCombo("Bone", "This object", ref bone, bones)) edited = edited with { Bone = bone ?? "" };
        var shape = collider.Shape;
        if (EnumCombo("Shape", ref shape)) edited = edited with { Shape = shape };
        if (Number("Radius (m)", collider.Radius, 0.002f, 0.001f, 100) is { } radius) edited = edited with { Radius = radius };
        var offset = collider.Offset;
        if (EditorWidgets.DragFloat3("Offset (m)", ref offset, 0.005f)) edited = edited with { Offset = offset };
        if (shape != SpringColliderShape.Capsule) return edited;
        var end = collider.EndBone;
        if (NameCombo("Ends at", "The same bone", ref end, bones)) edited = edited with { EndBone = end };
        var endOffset = collider.EndOffset;
        if (EditorWidgets.DragFloat3("End offset (m)", ref endOffset, 0.005f)) edited = edited with { EndOffset = endOffset };
        return edited;
    }

    private static float? Number(string label, float value, float speed, float low, float high) =>
        EditorWidgets.DragFloat(label, ref value, speed, low, high) ? Math.Clamp(value, low, high) : null;
}
