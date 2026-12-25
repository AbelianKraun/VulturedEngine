using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal static class AnimatorConstraintEditing
{
    /// <summary>Refuses what the running Animator would leave out. A target that was deleted since is allowed, or its Animator could not be edited.</summary>
    public static void Check(AnimatorSettings settings, ImportedModel? model)
    {
        var names = new HashSet<string>();
        foreach (var constraint in settings.Constraints ?? [])
        {
            if (string.IsNullOrWhiteSpace(constraint.Name) || !names.Add(constraint.Name))
                throw new ArgumentException($"Each constraint needs a name of its own; '{constraint.Name}' does not work.");
            foreach (var id in new[] { constraint.TargetNode, constraint.PoleNode })
                if (id is not null && !Guid.TryParse(id, out _)) throw new ArgumentException($"Constraint '{constraint.Name}': '{id}' is not a node ID.");
            try
            {
                var made = constraint.Create(_ => null);
                if (model is not null) made.Bind(new AnimationRig(model));
            }
            catch (ArgumentException error) { throw new ArgumentException($"Constraint '{constraint.Name}': {error.Message}", error); }
        }
    }

    /// <summary>A constraint that works on this rig, on the bones its usual names suggest; null when no bone will do.</summary>
    public static AnimatorConstraintSettings? Suggest(AnimatorConstraintKind kind, string name, AnimationRig rig)
    {
        var limbs = Enumerable.Range(0, rig.Count).Where(bone => rig.Names[bone].Length > 0 && Above(bone) >= 2).ToArray();
        switch (kind)
        {
            case AnimatorConstraintKind.LookAt:
                var head = Named(Enumerable.Range(0, rig.Count), "head").DefaultIfEmpty(rig.RootBone).First();
                return head < 0 ? null : new() { Name = name, Kind = kind, Bone = rig.Names[head], Bones = Above(head) >= 1 ? 2 : 1 };
            case AnimatorConstraintKind.TwoBoneIk:
                if (limbs.Length == 0) return null;
                var hand = Named(limbs, "hand", "wrist", "foot", "ankle").DefaultIfEmpty(limbs[^1]).First();
                return new() { Name = name, Bone = rig.Names[hand], Bend = rig.Flat ? -Vector3.UnitY : Vector3.UnitZ };
            case AnimatorConstraintKind.Chain:
                if (limbs.Length == 0) return null;
                var tip = Named(limbs, "tail", "scarf", "rope", "chain", "tentacle").LastOrDefault(limbs.MaxBy(Above));
                return new() { Name = name, Kind = kind, Bone = rig.Names[tip], Bones = Math.Min(Above(tip), 3), Bend = rig.Flat ? Vector3.UnitY : Vector3.UnitZ };
            default:
                if (rig.Flat || limbs.Length == 0 || rig.RootBone < 0) return null;
                var feet = Named(limbs, "foot", "ankle").Take(2).Select(bone => rig.Names[bone]).ToArray();
                return new() { Name = name, Kind = kind, Feet = feet.Length > 0 ? feet : [rig.Names[limbs[^1]]] };
        }

        // Whole words first: "Head" before "HeadTop_End".
        IEnumerable<int> Named(IEnumerable<int> bones, params string[] words) => bones
            .Where(bone => words.Any(word => rig.Names[bone].Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(bone => rig.Names[bone].Length);

        int Above(int bone)
        {
            var count = 0;
            for (var parent = rig.Parents[bone]; parent >= 0; parent = rig.Parents[parent]) count++;
            return count;
        }
    }
}

internal sealed partial class EditorApp
{
    private readonly ConditionalWeakTable<Node, ConstraintPreview> _constraintPreviews = new();
    private readonly Dictionary<Node, Animator> _previewAnimators = [];
    private readonly List<SpringBones> _previewSprings = [];
    private readonly SceneNodeList _posedNodes = new(node => node.Components is { SpringBones: not null } or { Animator: not null });
    private WebPhysics? _previewGround;

    private sealed record ConstraintPreview(AnimatorSettings Settings, ModelInstance Model, Animator Animator);

    /// <summary>
    /// Applies the constraints to the pose each Animator shows in Edit mode, so moving a target moves the hand at once.
    /// The feet stand on the authored colliders and the terrain. Spring bones swing over that pose, in the skin alone.
    /// </summary>
    private void UpdateConstraintPreview()
    {
        _previewAnimators.Clear();
        _previewSprings.Clear();
        var nodes = _posedNodes.Of(_editScene, SceneVersion);
        foreach (var node in nodes)
            if (node.Runtime.SpringBones is { } springs && springs.Refresh()) _previewSprings.Add(springs);
        foreach (var node in nodes)
        {
            if (node.Components?.Animator is not { } settings || _graphics.InstanceFor(node) is not { } model) continue;
            // An Animator that had springs a moment ago still has to take the swing off.
            var known = _constraintPreviews.TryGetValue(node, out var preview);
            if (!known && settings.Constraints is not { Length: > 0 } && _previewSprings.Count == 0) continue;
            if (!known || preview!.Settings != settings || preview.Model != model)
            {
                var animator = new Animator(model) { Ground = ProbePreviewGround };
                settings.AddConstraints(animator, static _ => { });
                _constraintPreviews.AddOrUpdate(node, preview = new(settings, model, animator));
            }
            preview.Animator.Springs.Clear();
            _previewAnimators.Add(node, preview.Animator);
        }
        foreach (var springs in _previewSprings)
        {
            springs.Attach(_previewAnimators);
            springs.Blow(default);
            springs.Host?.Springs.Add(springs);
            // Plain nodes are the scene being edited, and swing only in Play.
            springs.Look();
        }
        foreach (var animator in _previewAnimators.Values) animator.SolveConstraints(Time.Delta);
    }

    private bool ProbePreviewGround(Vector3 origin, float distance, uint layers, Node self, out Vector3 point, out Vector3 normal)
    {
        _previewGround ??= new(() => [_editScene]);
        var found = _previewGround.ProbeGround(origin, distance, layers, self, out point, out normal);
        if (Renderer.Terrain is not { } terrain || !terrain.Heightfield.FindBelow(origin, distance, out var land, out var slope)
            || found && land.Y <= point.Y) return found;
        (point, normal) = (land, slope);
        return true;
    }

    private void DrawAnimatorConstraints(JsonObject settings, AnimatorSettings animator, ModelInstance? instance, string[] bones)
    {
        var constraints = animator.Constraints ?? [];
        if (!EditorWidgets.TreeSection(EditorIcon.Bone, $"Constraints ({constraints.Length})###constraints")) return;
        var next = constraints;
        for (var index = 0; index < constraints.Length; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(EditorIcon.Bone, $"{index + 1}. {constraints[index].Name}###constraint"))
            {
                var edited = DrawAnimatorConstraint(constraints[index], constraints, bones);
                if (edited != constraints[index]) next = [.. constraints[..index], edited, .. constraints[(index + 1)..]];
                if (index > 0 && EditorWidgets.Action("Apply earlier"))
                    next = [.. constraints[..(index - 1)], constraints[index], constraints[index - 1], .. constraints[(index + 1)..]];
                if (EditorWidgets.Action("Remove constraint", EditorTone.Danger)) next = [.. constraints[..index], .. constraints[(index + 1)..]];
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        ImGui.BeginDisabled(instance is null);
        foreach (var kind in Enum.GetValues<AnimatorConstraintKind>())
        {
            var label = ConstraintLabel(kind);
            if (!EditorWidgets.Action($"Add {ComponentEditing.InSentence(label)}")) continue;
            if (AnimatorConstraintEditing.Suggest(kind, Unused(label, constraints.Select(constraint => constraint.Name)), instance!.Rig) is { } added)
                next = [.. constraints, added];
            else Report("This model has no bones for that constraint.", error: true);
        }
        ImGui.EndDisabled();
        if (next != constraints) WriteArray(settings, "constraints", next);
        ImGui.TreePop();
    }

    private static string ConstraintLabel(AnimatorConstraintKind kind) => kind switch
    {
        AnimatorConstraintKind.TwoBoneIk => "Two-bone IK",
        AnimatorConstraintKind.LookAt => "Look at",
        AnimatorConstraintKind.Chain => "Chain IK",
        _ => "Foot placement",
    };

    private AnimatorConstraintSettings DrawAnimatorConstraint(AnimatorConstraintSettings constraint, AnimatorConstraintSettings[] all, string[] bones)
    {
        var edited = constraint;
        EditorWidgets.DisabledText(ConstraintLabel(constraint.Kind));
        var name = constraint.Name;
        if (CommitText("Name", ref name) && NameFits("constraint", name, all.Select(other => other.Name))) edited = edited with { Name = name };
        var weight = constraint.Weight;
        if (EditorWidgets.SliderFloat("Weight", ref weight, 0, 1)) edited = edited with { Weight = Math.Clamp(weight, 0, 1) };
        if (constraint.Kind != AnimatorConstraintKind.FootPlacement)
        {
            var bone = constraint.Bone;
            if (NameCombo("Bone", null, ref bone, bones)) edited = edited with { Bone = bone };
            var target = constraint.TargetNode;
            if (NodeCombo("Target", "None (set by script)", ref target)) edited = edited with { TargetNode = target };
        }
        switch (constraint.Kind)
        {
            case AnimatorConstraintKind.TwoBoneIk:
                var pole = constraint.PoleNode;
                if (NodeCombo("Pole", "None (bend as animated)", ref pole)) edited = edited with { PoleNode = pole };
                var match = constraint.MatchRotation;
                if (EditorWidgets.SliderFloat("Match rotation", ref match, 0, 1)) edited = edited with { MatchRotation = Math.Clamp(match, 0, 1) };
                DrawBend();
                break;
            case AnimatorConstraintKind.LookAt:
                var count = constraint.Bones;
                if (EditorWidgets.DragInt("Bones that turn", ref count, 0.05f, 1, 16)) edited = edited with { Bones = Math.Clamp(count, 1, 16) };
                var forward = constraint.Forward;
                if (EditorWidgets.DragFloat3("Forward", ref forward, 0.02f)) edited = edited with { Forward = forward };
                var yaw = constraint.MaxYaw;
                if (EditorWidgets.SliderFloat("Max to the side (°)", ref yaw, 0, 180)) edited = edited with { MaxYaw = Math.Clamp(yaw, 0, 180) };
                var pitch = constraint.MaxPitch;
                if (EditorWidgets.SliderFloat("Max up and down (°)", ref pitch, 0, 89)) edited = edited with { MaxPitch = Math.Clamp(pitch, 0, 89) };
                DrawSmoothing();
                break;
            case AnimatorConstraintKind.Chain:
                var links = constraint.Bones;
                if (EditorWidgets.DragInt("Bones in the chain", ref links, 0.05f, 1, 64)) edited = edited with { Bones = Math.Clamp(links, 1, 64) };
                DrawBend();
                break;
            default:
                var feet = constraint.Feet ?? [];
                for (var index = 0; index < feet.Length; index++)
                {
                    ImGui.PushID(index);
                    var foot = feet[index];
                    if (NameCombo("Foot", feet.Length > 1 ? "Remove foot" : null, ref foot, bones))
                        edited = edited with { Feet = [.. feet[..index], .. foot is null ? Array.Empty<string>() : [foot], .. feet[(index + 1)..]] };
                    ImGui.PopID();
                }
                string? added = null;
                if (NameCombo("Add foot", "Choose a bone", ref added, bones.Except(feet)) && added is not null) edited = edited with { Feet = [.. feet, added] };
                var pelvis = constraint.Pelvis;
                if (NameCombo("Pelvis", "Topmost joint", ref pelvis, bones)) edited = edited with { Pelvis = pelvis };
                var step = constraint.StepHeight;
                if (EditorWidgets.DragFloat("Step height (m)", ref step, 0.01f, 0, 10)) edited = edited with { StepHeight = MathF.Max(0, step) };
                var height = constraint.FootHeight;
                if (EditorWidgets.DragFloat("Foot height (m)", ref height, 0.002f, 0, 10)) edited = edited with { FootHeight = MathF.Max(0, height) };
                var tilt = constraint.MaxTilt;
                if (EditorWidgets.SliderFloat("Max tilt (°)", ref tilt, 0, 90)) edited = edited with { MaxTilt = Math.Clamp(tilt, 0, 90) };
                DrawBend();
                DrawSmoothing();
                var layers = constraint.LayerMask;
                if (EditorWidgets.MaskCombo("Stands on layers", ref layers, Physics.PhysicsLayers.Count, Layers.NameOf)) edited = edited with { LayerMask = layers };
                break;
        }
        return edited;

        void DrawBend()
        {
            var bend = constraint.Bend;
            if (EditorWidgets.DragFloat3("Bend when straight", ref bend, 0.02f)) edited = edited with { Bend = bend };
        }

        void DrawSmoothing()
        {
            var smoothing = constraint.Smoothing;
            if (EditorWidgets.DragFloat("Smoothing (s)", ref smoothing, 0.005f, 0, 10)) edited = edited with { Smoothing = MathF.Max(0, smoothing) };
        }
    }

    /// <summary>A choice among the nodes of the scene, stored by ID.</summary>
    private bool NodeCombo(string label, string none, ref string? value)
    {
        var id = value;
        if (!EditorWidgets.BeginCombo(label, id is null ? none : _nodeLookup.Find(_editScene.Root, id)?.Name ?? $"Missing: {id}")) return false;
        var picked = id;
        if (EditorWidgets.SelectionRow(none, id is null)) picked = null;
        foreach (var node in SceneEditing.Traverse(_editScene.Root).Skip(1))
            if (EditorWidgets.SelectionRow($"{node.Name}##{node.Id}", node.Id.ToString() == id)) picked = node.Id.ToString();
        ImGui.EndCombo();
        if (picked == id) return false;
        value = picked;
        return true;
    }
}
