using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Player;

namespace Vultured.Editor;

internal static class RagdollEditing
{
    /// <summary>The model whose bones a Ragdoll component on <paramref name="node"/> uses.</summary>
    /// <exception cref="ArgumentException">There is no Animator with a model.</exception>
    public static string ModelOf(Node node) => node.Components?.Animator?.Asset
        ?? throw new ArgumentException($"'{node.Name}' has no Animator with a model whose bones could fall.");

    /// <summary>
    /// Makes a ragdoll for the model of a node and saves it: in the file the node uses already, else beside the model. A
    /// file that something else uses stays, unless <paramref name="key"/> names it.
    /// </summary>
    public static (string Key, RagdollProfile Profile) Create(Node node, ProjectAssets assets, RagdollFitOptions options, string? key)
    {
        var model = ModelOf(node);
        var profile = RagdollFit.Create(assets.Read(model), options);
        if (key is null)
        {
            var stem = Path.ChangeExtension(model, null);
            key = node.Components!.CharacterRagdoll?.Profile is { } own && ProjectAssets.IsRagdoll(own) ? own : stem + RagdollProfile.Extension;
            for (var number = 2; key != node.Components.CharacterRagdoll?.Profile && File.Exists(assets.TextureFile(key)); number++) key = $"{stem}_{number}{RagdollProfile.Extension}";
        }
        assets.WriteRagdoll(key, profile, overwrite: true);
        node.Components = node.Components! with { CharacterRagdoll = (node.Components.CharacterRagdoll ?? new()) with { Profile = key } };
        return (key, profile);
    }

    public static void Check(RagdollSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        // Anything else is a name that a script registers.
        if (ProjectAssets.IsRagdoll(settings.Profile)) assets.ReadRagdoll(settings.Profile);
    }

    /// <summary>Lets two bones collide, or pass through each other.</summary>
    public static RagdollProfile Collide(RagdollProfile profile, string a, string b, bool collide)
    {
        if (a == b || profile.Find(a) is null || profile.Find(b) is null) throw new ArgumentException($"The ragdoll has no two bones '{a}' and '{b}'.");
        var others = profile.Ignored.Where(pair => !(pair.A == a && pair.B == b || pair.A == b && pair.B == a));
        return profile with { Ignored = collide ? [.. others] : [.. others, new(a, b)] };
    }
}

internal sealed partial class EditorTools
{
    private Operation[] RagdollTools() =>
    [
        Sync("ragdoll_bones", "Read which bones of a model the ragdoll wizard takes for the parts of a body, and the names of all its bones. Pass a corrected mapping to ragdoll_create.", true, a =>
        {
            var model = Assets.Read(a.Text("asset"));
            return new { bones = RagdollFit.FindBones(model), names = new AnimationRig(model).Names };
        }, [AssetPath()]),
        Change("ragdoll_create", "Make a ragdoll for the model of a node's Animator: a body per main bone sized from the skin, joints with the limits of a person and masses from the volume. Saves it as a .ragdoll asset and gives the node a Ragdoll component that uses it.", (scene, a) =>
        {
            var node = SceneEditing.Find(scene, a.Id("nodeId"));
            Dictionary<RagdollPart, string>? bones = null;
            if (a.TryGetProperty("bones", out var given) && given.ValueKind == JsonValueKind.Object)
            {
                bones = RagdollFit.FindBones(Assets.Read(RagdollEditing.ModelOf(node)));
                foreach (var entry in given.EnumerateObject())
                {
                    if (!Enum.TryParse<RagdollPart>(entry.Name, ignoreCase: true, out var part)) throw new ArgumentException($"'{entry.Name}' is no part of a body. Use one of {string.Join(", ", Enum.GetNames<RagdollPart>().Skip(1))}.");
                    if (entry.Value.GetString() is { Length: > 0 } bone) bones[part] = bone;
                    else bones.Remove(part);
                }
            }
            var (key, profile) = RagdollEditing.Create(node, Assets, new() { Bones = bones, Mass = a.Number("mass"), Density = a.Number("density") ?? 985 }, a.TextOrNull("asset"));
            return new { nodeId = node.Id, asset = key, ragdoll = node.Components!.CharacterRagdoll, profile };
        }, [NodeId(), new Parameter("bones", "object", "Corrections of the mapping that ragdoll_bones shows, such as {\"Chest\": \"spine_03\", \"LeftHand\": null}. Null leaves a part without a body.", false),
            Number("mass", "Kilograms of the whole character. Without it the volume decides."), Number("density", "Kilograms per cubic metre when mass is not given; 985 by default."),
            Value("asset", $"Path relative to Assets, ending in {RagdollProfile.Extension}. Without it the file goes beside the model.", false)]),
        Sync("ragdoll_read", "Read a .ragdoll asset: its bodies, joints and the pairs that pass through each other.", true, a => new { asset = a.Text("asset"), profile = Assets.ReadRagdoll(a.Text("asset")) }, [AssetPath()]),
        Sync("ragdoll_set", "Change a .ragdoll asset: one body and its joint, or what collides.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var profile = Assets.ReadRagdoll(key);
            if (a.TextOrNull("bone") is { } name)
            {
                var bone = profile.Find(name) ?? throw new ArgumentException($"The ragdoll has no bone '{name}'. It has {string.Join(", ", profile.Bones.Select(static each => each.Bone))}.");
                if (a.Flag("remove") == true) profile = profile with { Bones = [.. profile.Bones.Where(each => each.Bone != name)], Ignored = [.. profile.Ignored.Where(pair => pair.A != name && pair.B != name)] };
                else
                {
                    if (a.TryGetProperty("body", out var body)) bone = Merge(bone, body) with { Bone = name, Joint = bone.Joint };
                    if (a.TryGetProperty("joint", out var joint)) bone = bone with { Joint = Merge(bone.Joint ?? throw new ArgumentException($"'{name}' is the topmost bone and has no joint."), joint) };
                    if (a.TextOrNull("passThrough") is { } through) profile = RagdollEditing.Collide(profile, name, through, collide: false);
                    if (a.TextOrNull("collideWith") is { } with) profile = RagdollEditing.Collide(profile, name, with, collide: true);
                    profile = profile.With(bone);
                }
            }
            if (a.Flag("selfCollision") is { } own) profile = profile with { SelfCollision = own };
            Assets.WriteRagdoll(key, profile, overwrite: true);
            return new { asset = key, profile };
        }, [AssetPath(), Value("bone", "The body to change, by its bone.", false),
            new Parameter("body", "object", "shape (Capsule, Box), boxSize {x, y, z}, radius, height, offset {x, y, z}, offsetRotation {x, y, z, w}, mass in kg, part.", false),
            new Parameter("joint", "object", "twistMin, twistMax, swingY, swingZ in degrees; axis, swingAxis {x, y, z} and center {x, y, z, w} along the bone's axes.", false),
            Value("passThrough", "Another bone that this one passes through.", false), Value("collideWith", "Another bone that this one collides with again.", false),
            Flag("remove", "Takes the body away.", false), Flag("selfCollision", "Whether the limbs collide with each other at all.", false)]),
    ];
}

/// <summary>The .ragdoll files being edited, by asset key. Nothing reaches a file before it is saved, and nothing but a save or a discard drops a change.</summary>
internal sealed class RagdollDrafts
{
    private readonly Dictionary<string, (DateTime Written, RagdollProfile Saved, RagdollProfile Draft, bool Changed)> _open = [];

    /// <summary>The draft of a file, read when it is new here or was written since.</summary>
    /// <param name="conflict">Whether the file was written under a changed draft. The draft stays, and discarding it gives the new file.</param>
    public RagdollProfile Open(string key, DateTime written, Func<RagdollProfile> read, out bool conflict)
    {
        conflict = false;
        if (_open.TryGetValue(key, out var open) && open.Written == written) return open.Draft;
        var saved = read();
        conflict = open.Changed && Differ(open.Draft, saved);
        _open[key] = (written, saved, conflict ? open.Draft : saved, conflict);
        return _open[key].Draft;
    }

    public RagdollProfile Saved(string key) => _open[key].Saved;

    public void Set(string key, RagdollProfile draft)
    {
        if (_open.TryGetValue(key, out var open)) _open[key] = open with { Draft = draft, Changed = Differ(draft, open.Saved) };
    }

    public void Forget(string key) => _open.Remove(key);

    public bool Changed(string key) => _open.TryGetValue(key, out var open) && open.Changed;

    /// <summary>The files with changes that are not saved, and the changed profiles.</summary>
    public (string Key, RagdollProfile Draft)[] Unsaved() => [.. _open.Where(entry => entry.Value.Changed).Select(entry => (entry.Key, entry.Value.Draft))];

    private static bool Differ(RagdollProfile draft, RagdollProfile saved) => !ReferenceEquals(draft, saved) && draft.ToJson() != saved.ToJson();
}

internal sealed partial class EditorApp
{
    private static readonly RagdollPart[][] RagdollParts =
    [
        [RagdollPart.Pelvis, RagdollPart.Spine, RagdollPart.Chest, RagdollPart.Neck, RagdollPart.Head],
        [RagdollPart.LeftUpperArm, RagdollPart.LeftLowerArm, RagdollPart.LeftHand, RagdollPart.RightUpperArm, RagdollPart.RightLowerArm, RagdollPart.RightHand],
        [RagdollPart.LeftUpperLeg, RagdollPart.LeftLowerLeg, RagdollPart.LeftFoot, RagdollPart.RightUpperLeg, RagdollPart.RightLowerLeg, RagdollPart.RightFoot],
    ];

    private bool _showRagdollHandles;
    /// <summary>The bone whose body has the handles.</summary>
    private string? _ragdollBone;
    private readonly RagdollDrafts _ragdollDrafts = new();
    private (string Key, DateTime Written)? _brokenRagdoll;
    /// <summary>What the wizard has for a model: the bones to use and the weight to reach.</summary>
    private (string Model, Dictionary<RagdollPart, string> Bones, float Mass)? _ragdollWizard;
    private readonly Dictionary<string, AnimationRig> _ragdollRigs = [];

    private RagdollProfile? RagdollDraft(string? key)
    {
        if (key is null || !ProjectAssets.IsRagdoll(key)) return null;
        var written = File.GetLastWriteTimeUtc(_assets.TextureFile(key));
        if (_brokenRagdoll == (key, written)) return null;
        try
        {
            var draft = _ragdollDrafts.Open(key, written, () => _assets.ReadRagdoll(key), out var conflict);
            if (conflict) Report($"{key} changed on disk. Your unsaved changes stay: save them over the file, or discard them for its new content.", error: true);
            return draft;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or KeyNotFoundException)
        {
            _brokenRagdoll = (key, written);
            Report(error.Message, error: true);
            return null;
        }
    }

    /// <summary>The changed ragdolls whose files are still there.</summary>
    private (string Key, RagdollProfile Draft)[] UnsavedRagdolls() => [.. _ragdollDrafts.Unsaved().Where(open => File.Exists(_assets.TextureFile(open.Key)))];

    private void SaveRagdolls()
    {
        foreach (var (key, draft) in UnsavedRagdolls()) SaveRagdoll(key, draft);
    }

    private void SaveRagdoll(string key, RagdollProfile profile)
    {
        using (_project.Lock()) _assets.WriteRagdoll(key, profile, overwrite: true);
        _ragdollDrafts.Forget(key);
    }

    /// <summary>The fields of the Ragdoll component that need more than the general code. False leaves the field to it.</summary>
    private bool DrawRagdollField(Node node, string field, JsonObject settings)
    {
        switch (field)
        {
            case "profile":
                string? key = settings[field]!.GetValue<string>() is { Length: > 0 } named ? named : null;
                if (PickAsset("Ragdoll asset", "Made from the model", ref key, _assetFiles.Where(ProjectAssets.IsRagdoll))) settings[field] = key ?? "";
                return true;
            case "layer":
                var layer = settings[field]!.GetValue<int>();
                if (SelectLayer("Ragdoll layer", Layers, ref layer)) settings[field] = layer;
                return true;
            case "faceUpClip" or "faceDownClip":
                string? clip = settings[field]!.GetValue<string>() is { Length: > 0 } known ? known : null;
                string[] clips = node.Components?.Animator?.Asset is { } asset && _graphics.InstanceFor(node)?.Data is { } model ? [.. model.Animations.Select(static each => each.Name), .. SharedClips(asset, model)] : [];
                if (NameCombo(field == "faceUpClip" ? "Get up from the back" : "Get up from the front", "Blend into the animation", ref clip, clips)) settings[field] = clip ?? "";
                return true;
            default: return false;
        }
    }

    /// <summary>The wizard and the bodies below the Ragdoll component.</summary>
    private void DrawRagdollTools(Node node)
    {
        if (node.Components?.Animator?.Asset is not { } asset)
        {
            ImGui.TextWrapped("Add an Animator with a skinned model to this object: the ragdoll moves its bones.");
            return;
        }
        var key = node.Components.CharacterRagdoll!.Profile;
        var own = ProjectAssets.IsRagdoll(key);
        if (EditorWidgets.TreeSection(EditorIcon.PersonStanding, own ? "Make the ragdoll again###ragdollWizard" : "Create a ragdoll###ragdollWizard"))
        {
            DrawRagdollWizard(node, asset, own);
            ImGui.TreePop();
        }
        if (!own)
        {
            if (key.Length == 0) ImGui.TextWrapped("The scene makes a ragdoll from the model as it starts. Create one to tune its bodies and joints.");
            return;
        }
        if (RagdollDraft(key) is not { } profile) return;
        if (EditorWidgets.CheckProperty("Ragdoll gizmo", ref _showRagdollHandles) && _showRagdollHandles) (_showColliderHandles, _showHitboxHandles) = (false, false);
        if (_showRagdollHandles) EnumCombo("Ragdoll tool", ref _colliderMode);
        DrawRagdollProfile(key, profile);
    }

    private void DrawRagdollWizard(Node node, string asset, bool replaces)
    {
        if (_ragdollWizard is not { } wizard || wizard.Model != asset)
        {
            Dictionary<RagdollPart, string> found = [];
            Try(() => found = RagdollFit.FindBones(_assets.Read(asset)));
            _ragdollWizard = wizard = (asset, found, 0);
        }
        if (wizard.Bones.Count == 0) ImGui.TextWrapped("No bone carries a name that says its part. Choose them, or create the ragdoll as it is: every larger bone then gets a body and a joint that bends to all sides.");
        var names = SpringBoneNames(node);
        for (var group = 0; group < RagdollParts.Length; group++)
        {
            if (group > 0) ImGui.Spacing();
            foreach (var part in RagdollParts[group])
            {
                var bone = wizard.Bones.GetValueOrDefault(part);
                if (!NameCombo(ComponentEditing.FieldLabel(part.ToString()), "No body", ref bone, names)) continue;
                if (bone is null) wizard.Bones.Remove(part);
                else wizard.Bones[part] = bone;
            }
        }
        if (Number("Total mass (kg)", wizard.Mass, 0.5f, 0, 100000) is { } mass) wizard.Mass = mass;
        ImGui.SetItemTooltip("0 weighs the character by its volume.");
        _ragdollWizard = wizard;
        if (EditorWidgets.Action("Find the bones again")) _ragdollWizard = null;
        ImGui.SameLine();
        if (!EditorWidgets.Action(replaces ? "Replace the ragdoll" : "Create ragdoll", EditorTone.Primary)) return;
        Try(() =>
        {
            var key = "";
            var options = new RagdollFitOptions { Bones = wizard.Bones.Count >= 2 ? wizard.Bones : null, Mass = wizard.Mass > 0 ? wizard.Mass : null };
            using (_project.Lock()) MutateNode($"Create a ragdoll for {node.Name}", node, () => key = RagdollEditing.Create(node, _assets, options, null).Key);
            _ragdollDrafts.Forget(key);
            (_brokenRagdoll, _showRagdollHandles) = (null, true);
            RefreshAssetResources();
            Report($"Saved {key}");
        });
    }

    /// <summary>The bodies, joints and collisions of the open .ragdoll file, for its asset and for the components that use it.</summary>
    private void DrawRagdollProfile(string key, RagdollProfile profile)
    {
        var next = profile;
        var chosen = profile.Bones.FirstOrDefault(bone => bone.Bone == _ragdollBone) ?? profile.Bones[0];
        if (EditorWidgets.BeginCombo("Edited body", chosen.Bone))
        {
            foreach (var bone in profile.Bones)
                if (EditorWidgets.SelectionRow(FormattableString.Invariant($"{bone.Bone} ({ComponentEditing.FieldLabel(bone.Part.ToString())}, {bone.Mass:0.#} kg)##{bone.Bone}"), bone == chosen)) chosen = bone;
            ImGui.EndCombo();
        }
        _ragdollBone = chosen.Bone;
        var edited = DrawRagdollBody(chosen);
        if (edited.Joint is { } joint) edited = edited with { Joint = DrawRagdollJoint(joint) };
        if (edited != chosen) next = next.With(edited);

        var self = next.SelfCollision;
        if (EditorWidgets.CheckProperty("Limbs collide with each other", ref self)) next = next with { SelfCollision = self };
        if (self && EditorWidgets.TreeSection(EditorIcon.Link, $"{chosen.Bone} collides with###ragdollPairs"))
        {
            foreach (var other in profile.Bones.Where(bone => bone.Bone != chosen.Bone))
            {
                var collides = next.Collides(chosen.Bone, other.Bone);
                if (EditorWidgets.CheckProperty($"{other.Bone}##pair", ref collides)) next = RagdollEditing.Collide(next, chosen.Bone, other.Bone, collides);
            }
            ImGui.TextWrapped("Bones that a joint connects never collide.");
            ImGui.TreePop();
        }
        if (!ReferenceEquals(next, profile)) _ragdollDrafts.Set(key, next);

        string? problem = null;
        try { next.Validate(); }
        catch (ArgumentException error) { problem = error.Message; }
        if (problem is not null) EditorWidgets.ErrorText(problem);
        var changed = _ragdollDrafts.Changed(key);
        ImGui.BeginDisabled(problem is not null || !changed);
        if (EditorWidgets.Action("Save ragdoll", EditorTone.Primary)) Try(() =>
        {
            SaveRagdoll(key, next);
            RefreshAssetResources();
            Report($"Saved {key}");
        });
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!changed);
        if (EditorWidgets.Action("Discard changes")) _ragdollDrafts.Set(key, _ragdollDrafts.Saved(key));
        ImGui.EndDisabled();
    }

    private static RagdollBone DrawRagdollBody(RagdollBone bone)
    {
        var shape = bone.Shape;
        if (EnumCombo("Body shape", ref shape)) bone = bone with { Shape = shape, Height = MathF.Max(bone.Height, 2 * bone.Radius) };
        var size = bone.BoxSize;
        if (shape == RagdollShape.Box && EditorWidgets.DragFloat3("Body size (m)", ref size, 0.005f)) bone = bone with { BoxSize = Vector3.Max(size, new(0.001f)) };
        if (shape == RagdollShape.Capsule && Number("Body radius (m)", bone.Radius, 0.002f, 0.001f, 100) is { } radius) bone = bone with { Radius = radius, Height = MathF.Max(bone.Height, 2 * radius) };
        if (shape == RagdollShape.Capsule && Number("Body height (m)", bone.Height, 0.005f, 0.002f, 100) is { } height) bone = bone with { Height = MathF.Max(height, 2 * bone.Radius) };
        var offset = bone.Offset;
        if (EditorWidgets.DragFloat3("Body offset (m)", ref offset, 0.005f)) bone = bone with { Offset = offset };
        var rotation = bone.OffsetRotation;
        if (EditorWidgets.RotationField("Body rotation (°)", ref rotation)) bone = bone with { OffsetRotation = rotation };
        if (Number("Mass (kg)", bone.Mass, 0.05f, 0.001f, 100000) is { } mass) bone = bone with { Mass = mass };
        return bone;
    }

    private static RagdollJoint DrawRagdollJoint(RagdollJoint joint)
    {
        if (Number("Twist from (°)", joint.TwistMin, 0.5f, -180, 179) is { } low) joint = joint with { TwistMin = MathF.Min(low, joint.TwistMax - 1) };
        if (Number("Twist to (°)", joint.TwistMax, 0.5f, -179, 180) is { } high) joint = joint with { TwistMax = MathF.Max(high, joint.TwistMin + 1) };
        ImGui.SetItemTooltip("The blue arc. For a knee or an elbow it is the way the joint bends.");
        if (Number("Swing Y (°)", joint.SwingY, 0.5f, 1, 179) is { } y) joint = joint with { SwingY = y };
        if (Number("Swing Z (°)", joint.SwingZ, 0.5f, 1, 179) is { } z) joint = joint with { SwingZ = z };
        ImGui.SetItemTooltip("The orange cone, to either side of its middle.");
        var center = joint.Center;
        if (EditorWidgets.RotationField("Middle (°)", ref center)) joint = joint with { Center = center };
        ImGui.SetItemTooltip("Turns the cone and the arc away from the pose of the model at rest.");
        if (EditorWidgets.TreeSection(EditorIcon.Settings, "Joint axes###ragdollAxes"))
        {
            var (axis, swing) = (joint.Axis, joint.SwingAxis);
            if (EditorWidgets.DragFloat3("Twist axis", ref axis, 0.01f) && axis.LengthSquared() > 1e-6f) joint = joint with { Axis = axis };
            if (EditorWidgets.DragFloat3("Swing Y axis", ref swing, 0.01f)) joint = joint with { SwingAxis = swing };
            ImGui.TreePop();
        }
        return joint;
    }

    private void DrawRagdollAsset(string key)
    {
        EditorWidgets.Section(EditorIcon.PersonStanding, "Ragdoll");
        if (RagdollDraft(key) is not { } profile) return;
        EditorWidgets.WrappedText(FormattableString.Invariant($"{profile.Bones.Length} bodies, {profile.Bones.Sum(static bone => bone.Mass):0.#} kg. Select a character that uses it to see and drag them in the scene."));
        DrawRagdollProfile(key, profile);
    }

    private bool HasRagdoll(Node? node) => node?.Components is { Animator.Asset: not null, CharacterRagdoll.Profile: var key } && ProjectAssets.IsRagdoll(key);

    /// <summary>The pose, the bones and the profile to draw a selected character's ragdoll by.</summary>
    private (RagdollProfile Profile, AnimationRig Rig, Func<string, BonePose?> Pose, float Scale)? ShownRagdoll(Node node)
    {
        if (!HasRagdoll(node) || RagdollDraft(node.Components!.CharacterRagdoll!.Profile) is not { } profile || _graphics.InstanceFor(node)?.Data is not { } model) return null;
        var asset = node.Components.Animator!.Asset!;
        if (!_ragdollRigs.TryGetValue(asset, out var rig) || rig.Names.Length != model.Nodes.Count) _ragdollRigs[asset] = rig = new(model);
        return (profile, rig, Pose, CharacterRagdoll.ScaleOf(node));

        BonePose? Pose(string bone) => node.Find(bone) is { } found && Matrix4x4.Decompose(ShownBone(found), out _, out var rotation, out var position)
            ? new(position, Quaternion.Normalize(rotation)) : null;
    }

    private void DrawRagdollOutline(Node node)
    {
        if (ShownRagdoll(node) is var (profile, rig, pose, scale)) RagdollGizmo.Draw(profile, rig, pose, scale, _showRagdollHandles ? _ragdollBone ?? profile.Bones[0].Bone : null);
    }

    /// <summary>The handles of one body. A click on another one gives it the handles.</summary>
    private bool DrawRagdollHandles(Node node, Vector2 mouse, Vector2 windowSize, bool overView)
    {
        DrawRagdollOutline(node);
        if (ShownRagdoll(node) is not var (profile, _, pose, scale)) return false;
        var part = Array.FindIndex(profile.Bones, bone => bone.Bone == _ragdollBone);
        if (part < 0) part = 0;
        var chosen = profile.Bones[part];
        var captured = false;
        if (pose(chosen.Bone) is { } at)
        {
            var settings = chosen.Collider;
            var shape = Physics.ColliderGeometry.Shape(node, settings, new(scale), static _ => null, Physics.ConvexDecomposition.Cached);
            var placed = RagdollGizmo.Place(chosen, at, scale);
            var key = node.Components!.CharacterRagdoll!.Profile;
            captured = DrawColliderHandles(node, part, settings, shape, (new(scale), at.Rotation), placed.Center, placed.Rotation, mouse, windowSize, overView,
                (edited, _) => _ragdollDrafts.Set(key, profile.With(chosen.With(edited))), () => _ragdollDrafts.Set(key, profile));
        }
        if (captured || !overView || !ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return captured;
        var ray = _viewCamera.ScreenPointToRay(mouse, windowSize);
        var nearest = _viewCamera.Far;
        string? hit = null;
        foreach (var bone in profile.Bones)
            if (pose(bone.Bone) is { } place && RagdollGizmo.Place(bone, place, scale).Hit(ray, nearest, out var distance, out _)) (nearest, hit) = (distance, bone.Bone);
        if (hit is null) return false;
        _ragdollBone = hit;
        return true;
    }
}
