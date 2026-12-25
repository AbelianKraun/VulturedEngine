using System.Numerics;
using System.Text.Json;
using ImGuiNET;
using Vultured.Player;

namespace Vultured.Editor;

internal static class AvatarEditing
{
    /// <summary>Makes an avatar of a model from the names of its bones, saves it and gives it to the model.</summary>
    /// <param name="key">Null is the avatar that the model has, else one beside it. A file that something else uses stays unless it is named here.</param>
    public static (string Key, HumanoidAvatar Avatar) Create(string model, ProjectAssets assets, IReadOnlyDictionary<HumanoidBone, string?>? bones, string? key)
    {
        var avatar = HumanoidAvatar.Create(assets.Read(model), bones) with { Model = model };
        if (avatar.Find(HumanoidBone.Hips) is null) throw new ArgumentException($"No bone of '{model}' has a name that says it is the hips. Name the bones, as in {{\"Hips\": \"root\"}}.");
        var own = assets.ImportSettings(model).Avatar;
        if (key is null)
        {
            var stem = Path.ChangeExtension(model, null);
            key = own ?? stem + HumanoidAvatar.Extension;
            for (var number = 2; key != own && File.Exists(assets.TextureFile(key)); number++) key = $"{stem}_{number}{HumanoidAvatar.Extension}";
        }
        assets.WriteAvatar(key, avatar, overwrite: true);
        assets.SetAvatar(model, key);
        return (key, avatar);
    }

    /// <summary>
    /// Makes a clip of one character for the skeleton of another and saves it as a .glb or .gltf that has no meshes. The file
    /// gets the avatar of the target, so its clip is shared like any other.
    /// </summary>
    /// <param name="key">Null is a new file beside the target.</param>
    public static (string Key, AnimationClip Clip) Bake(string shared, string target, ProjectAssets assets, string? key, string? name)
    {
        if (AnimationLibrary.Split(shared) is not var (source, clip)) throw new ArgumentException($"'{shared}' does not name a model and a clip, as in Models/Walks.glb#Walk.");
        if (!ProjectAssets.IsModel(target)) throw new ArgumentException($"'{target}' is not a model.");
        if (string.IsNullOrWhiteSpace(name)) name = null;
        var baked = new HumanoidClip(assets.Read(source), clip).Bake(assets.Read(target), name: name);
        if (key is null)
        {
            var stem = $"{Path.ChangeExtension(target, null)}_{string.Concat((name ?? clip).Select(static letter => char.IsLetterOrDigit(letter) || letter is '-' or '_' ? letter : '_'))}";
            key = stem + ".glb";
            for (var number = 2; File.Exists(assets.TextureFile(key)); number++) key = $"{stem}_{number}.glb";
        }
        var container = ModelExport.ContainerOf(key);
        if (string.Equals(key, target, StringComparison.OrdinalIgnoreCase) || string.Equals(key, source, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException($"The clip cannot replace the model '{key}'.");
        var path = assets.TextureFile(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        GltfWriter.Write(baked, new() { Container = container }).Save(path);
        _ = assets.Metadata(key);
        if (assets.ImportSettings(target).Avatar is { } avatar) assets.SetAvatar(key, avatar);
        // The events of a clip are import settings, which the file does not hold.
        if (baked.Animations[0].Events is { Count: > 0 } events) assets.SetAnimationEvents(key, baked.Animations[0].Name, events);
        return (key, baked.Animations[0]);
    }

    /// <summary>
    /// What keeps the avatars of a project from working: bones that are missing, a reference pose that is no T-pose, and an
    /// avatar that does not fit the model it is given to. One that cannot be read is an import problem.
    /// </summary>
    public static IEnumerable<Problem> Problems(ProjectAssets assets)
    {
        foreach (var key in assets.ListAvatars())
            if (Read(key) is { } avatar)
                foreach (var problem in avatar.Problems(Model(avatar.Model))) yield return Entry(key, problem);
        foreach (var model in assets.ListModels())
        {
            string? key;
            // A damaged .meta file has its own entry.
            try { key = assets.ImportSettings(model).Avatar; }
            catch (Exception error) when (error is not OutOfMemoryException) { continue; }
            if (key is null) continue;
            if (!assets.Has(key)) yield return Entry(model, $"The avatar '{key}' is missing. Its bones are told by their names instead.");
            // The model it was made for is checked above.
            else if (Read(key) is { } avatar && avatar.Model != model)
                foreach (var problem in avatar.Problems(Model(model))) yield return Entry(model, $"{key}: {problem}");
        }

        static Problem Entry(string asset, string message) => new(ProblemOrigin.Scan, ProblemSource.Assets, LogLevel.Warning, message) { Asset = asset };

        HumanoidAvatar? Read(string key)
        {
            try { return assets.ReadAvatar(key); }
            catch (Exception error) when (error is not OutOfMemoryException) { return null; }
        }

        ImportedModel? Model(string? key)
        {
            try { return key is not null && ProjectAssets.IsModel(key) ? assets.Read(key) : null; }
            catch (Exception error) when (error is not OutOfMemoryException) { return null; }
        }
    }

    /// <summary>A clip that holds a model in the reference pose of an avatar.</summary>
    public static AnimationClip Pose(HumanoidAvatar avatar, ImportedModel model)
    {
        var channels = new List<AnimationChannel>();
        foreach (var bone in avatar.Bones)
            for (var node = 0; node < model.Nodes.Count; node++)
                if (model.Nodes[node].Name == bone.Bone)
                    channels.Add(new RotationChannel(node, AnimationInterpolation.Linear, [0], [bone.Rotation ?? model.Nodes[node].Rotation]));
        return new("Reference pose", channels);
    }

    public static HumanoidBone Part(string name) => Enum.TryParse<HumanoidBone>(name, ignoreCase: true, out var part) && Enum.IsDefined(part) ? part
        : throw new ArgumentException($"'{name}' is no bone of a humanoid. Use one of {string.Join(", ", Enum.GetNames<HumanoidBone>())}.");
}

internal sealed partial class EditorTools
{
    private Operation[] AvatarTools() =>
    [
        Sync("avatar_create", "Make a model humanoid, so that it plays the clips of other humanoids: finds which bones are those of a person from their names and the hierarchy, turns them into a T-pose as the reference, saves a .avatar asset and names it in the import settings of the model. A model whose bones have usual names is humanoid without one.", false, a =>
        {
            using var locked = project.Lock();
            var (key, avatar) = AvatarEditing.Create(a.Text("model"), Assets, Corrections(a), a.TextOrNull("asset"));
            return DescribeAvatar(key, avatar);
        }, [Value("model", "Model path relative to Assets."), Bones(false),
            Value("asset", $"Path relative to Assets, ending in {HumanoidAvatar.Extension}. Without it the file goes beside the model.", false)]),
        Sync("avatar_read", "Read a .avatar asset, how many degrees each limb of its reference pose is off a T-pose, and what is wrong with it. For a model, read the avatar it would play with.", true, a =>
        {
            var key = a.Text("asset");
            if (!ProjectAssets.IsModel(key)) return DescribeAvatar(key, Assets.ReadAvatar(key));
            var model = Assets.Read(key);
            return DescribeAvatar(Assets.ImportSettings(key).Avatar, (model.Avatar ?? HumanoidAvatar.Create(model)) with { Model = key });
        }, [Value("asset", "A .avatar or a model, relative to Assets.")]),
        Sync("avatar_set", "Change a .avatar asset: the bones, the reference pose, the way the character faces, or whether its feet are planted.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var avatar = Assets.ReadAvatar(key);
            if (a.TextOrNull("model") is { } model)
            {
                if (!ProjectAssets.IsModel(model)) throw new ArgumentException($"'{model}' is not a model.");
                avatar = avatar with { Model = model };
            }
            if (Corrections(a) is { } bones)
            {
                var names = avatar.Model is { } own ? Assets.Read(own).Nodes.Select(static node => node.Name).ToHashSet() : null;
                foreach (var (part, bone) in bones)
                {
                    if (bone is not null && names?.Contains(bone) == false) throw new ArgumentException($"The model '{avatar.Model}' has no bone '{bone}'.");
                    avatar = avatar.With(part, bone);
                }
            }
            if (a.Vector("forward") is { } forward) avatar = avatar with { Forward = new(forward[0], forward[1], forward[2]) };
            if (a.Flag("plantFeet") is { } plant) avatar = avatar with { PlantFeet = plant };
            avatar.Validate();
            avatar = a.TextOrNull("pose")?.ToLowerInvariant() switch
            {
                null => avatar,
                "tpose" => avatar.WithTPose(Assets.Read(avatar.Model ?? throw new ArgumentException("The avatar names no model to take the pose of. Pass model."))),
                "rest" => avatar.WithRestPose(),
                var other => throw new ArgumentException($"'{other}' is no pose. Use TPose or Rest."),
            };
            Assets.WriteAvatar(key, avatar, overwrite: true);
            return DescribeAvatar(key, avatar);
        }, [AssetPath(), Bones(true), Value("pose", "TPose turns the limbs straight out and the legs straight down; Rest takes the pose of the model as it is.", false),
            Vector("forward", "The way the character faces at rest, [0,0,1] for +Z.", false), Flag("plantFeet", "Whether shared clips move the feet with inverse kinematics to where those of the source are, scaled by the length of the legs.", false),
            Value("model", "The model whose bones it names, relative to Assets.", false)]),
        Sync("animation_library", "List the clips that any humanoid character can play, by the names an Animator, a blend space or an animator controller takes.", true, _ =>
            new { clips = Assets.SharedClips().Select(static clip => new { clip.Name, clip.Clip.Duration, clip.Clip.Loop }).ToArray() }, []),
        Sync("animation_bake", "Make a clip of one humanoid for the skeleton of another and save it as a .glb or .gltf without meshes. A character plays shared clips without this too: a bake is for editing the result in another program.", false, a =>
        {
            using var locked = project.Lock();
            var (key, clip) = AvatarEditing.Bake(a.Text("clip"), a.Text("model"), Assets, a.TextOrNull("asset"), a.TextOrNull("name"));
            return new { asset = key, clip = $"{key}#{clip.Name}", clip.Duration, channels = clip.Channels.Count };
        }, [Value("clip", "A clip as animation_library names it, such as Models/Walks.glb#Walk."), Value("model", "The model to make it for, relative to Assets."),
            Value("asset", "The .glb or .gltf to write, relative to Assets. Without it the file goes beside the model.", false), Value("name", "What the new clip is called.", false)]),
    ];

    private static Parameter Bones(bool set) => new("bones", "object", $"Bones by part, such as {{\"UpperChest\": \"spine_03\", \"LeftToes\": null}}. {(set ? "Parts left out stay" : "Parts left out are found by name")}; null leaves a part without a bone.", false);

    private static Dictionary<HumanoidBone, string?>? Corrections(JsonElement a) =>
        a.TryGetProperty("bones", out var given) && given.ValueKind == JsonValueKind.Object
            ? given.EnumerateObject().ToDictionary(static entry => AvatarEditing.Part(entry.Name), static entry => entry.Value.GetString() is { Length: > 0 } bone ? bone : null) : null;

    private object DescribeAvatar(string? key, HumanoidAvatar avatar)
    {
        var model = avatar.Model is { } own && Assets.Has(own) ? Assets.Read(own) : null;
        return new
        {
            asset = key, avatar.Model, avatar.Forward, avatar.PlantFeet, bones = avatar.Bones.ToDictionary(static bone => bone.Part.ToString(), static bone => bone.Bone),
            offTPose = model is not null && avatar.Bones.All(bone => model.Nodes.Count(node => node.Name == bone.Bone) == 1)
                ? avatar.CheckPose(model).ToDictionary(static limb => limb.Key.ToString(), static limb => MathF.Round(limb.Value, 1)) : null,
            problems = avatar.Problems(model),
        };
    }
}

internal sealed partial class EditorApp
{
    private static readonly HumanoidBone[][] AvatarParts =
    [
        [HumanoidBone.Hips, HumanoidBone.Spine, HumanoidBone.Chest, HumanoidBone.UpperChest, HumanoidBone.Neck, HumanoidBone.Head],
        [HumanoidBone.LeftShoulder, HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand,
            HumanoidBone.RightShoulder, HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, HumanoidBone.RightHand],
        [HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot, HumanoidBone.LeftToes,
            HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot, HumanoidBone.RightToes],
    ];

    /// <summary>The .avatar file being edited. Nothing reaches it before Save.</summary>
    private sealed record AvatarDraft(string Key, DateTime Written, HumanoidAvatar Saved, HumanoidAvatar Draft)
    {
        /// <summary>The model whose bones it names, or null while it names none that can be read.</summary>
        public ImportedModel? Model { get; init; }
        public string[] Problems { get; init; } = [];
        /// <summary>Whether the draft differs from the file.</summary>
        public bool Changed { get; init; }
        public (HumanoidBone Part, float Degrees)[] Pose { get; init; } = [];
    }

    private AvatarDraft? _avatarDraft;
    private (string Key, DateTime Written)? _brokenAvatar;
    /// <summary>What the selected character shows of the avatar, on nodes that go back where the scene has them after each draw.</summary>
    private (Node Node, ModelInstance Source, ModelInstance Shown, HumanoidAvatar Avatar, string? Clip, AnimationClip Made)? _avatarPreview;
    private string? _avatarClip;
    private float _avatarTime;
    private bool _avatarPlaying;
    private Task<string[]>? _sharedClips;
    private (ImportedModel Model, bool Humanoid)? _sharedFor;

    /// <summary>The clips of other characters that a model can play, by the names an Animator takes. The first call reads the models of the project in the background.</summary>
    private IEnumerable<string> SharedClips(string? own, ImportedModel? model)
    {
        if (model is null) return [];
        if (_sharedFor?.Model != model)
        {
            var humanoid = true;
            try { _ = HumanoidRig.Of(model); }
            catch (ArgumentException) { humanoid = false; }
            _sharedFor = (model, humanoid);
        }
        if (!_sharedFor.Value.Humanoid) return [];
        _sharedClips ??= Task.Run(() => _assets.SharedClips().Select(static clip => clip.Name).ToArray());
        return _sharedClips.IsCompletedSuccessfully ? _sharedClips.Result.Where(name => own is null || !name.StartsWith(own + "#", StringComparison.Ordinal)) : [];
    }

    private AvatarDraft? OpenAvatar(string key)
    {
        var written = File.GetLastWriteTimeUtc(_assets.TextureFile(key));
        if (_avatarDraft is { } open && open.Key == key && open.Written == written) return open;
        if (_brokenAvatar == (key, written)) return null;
        try
        {
            var saved = _assets.ReadAvatar(key);
            return _avatarDraft = Measure(new(key, written, saved, saved));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
        {
            _brokenAvatar = (key, written);
            Report(error.Message, error: true);
            return null;
        }
    }

    /// <summary>Reads the model of a draft and what is wrong with it, once per change.</summary>
    private AvatarDraft Measure(AvatarDraft draft)
    {
        ImportedModel? model = null;
        var problems = new List<string>();
        if (draft.Draft.Model is not { } key) problems.Add("Choose the model whose bones these are.");
        else
            try { model = _assets.Read(key); }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or NotSupportedException) { problems.Add(error.Message); }
        try
        {
            draft.Draft.Validate();
            problems.AddRange(draft.Draft.Problems(model));
        }
        catch (ArgumentException error) { problems.Add(error.Message); }
        var complete = model is not null && draft.Draft.Bones.All(bone => model.Nodes.Count(node => node.Name == bone.Bone) == 1);
        return draft with
        {
            Model = model, Problems = [.. problems], Changed = draft.Draft.ToJson() != draft.Saved.ToJson(),
            Pose = complete ? [.. draft.Draft.CheckPose(model!).Select(static limb => (limb.Key, limb.Value))] : [],
        };
    }

    private void DrawAvatarAsset(string key)
    {
        EditorWidgets.Section(EditorIcon.PersonStanding, "Avatar");
        if (OpenAvatar(key) is not { } open) return;
        var next = open.Draft;
        var model = next.Model;
        if (PickAsset("Model", null, ref model, _models) && model is not null) next = next with { Model = model };
        ImGui.SetItemTooltip("The model whose bones are chosen from here. Others with the same bones can use the avatar too.");
        foreach (var problem in open.Problems) EditorWidgets.ErrorText(problem);
        if (open.Model is { } bones)
        {
            string[] names = [.. bones.Nodes.Select(static node => node.Name).Where(static name => name.Length > 0).Distinct()];
            DrawAvatarBones("Body", AvatarParts[0]);
            DrawAvatarBones("Arms", AvatarParts[1]);
            DrawAvatarBones("Legs", AvatarParts[2]);
            DrawAvatarBones("Fingers", [.. Enum.GetValues<HumanoidBone>().Where(static part => part >= HumanoidBone.LeftThumb1)]);
            if (EditorWidgets.Action("Find the bones again")) Try(() => next = HumanoidAvatar.Create(bones) with { Model = next.Model, PlantFeet = next.PlantFeet });

            void DrawAvatarBones(string label, HumanoidBone[] parts)
            {
                if (!EditorWidgets.TreeSection(EditorIcon.Bone, $"{label} ({parts.Count(part => next.Find(part) is not null)} of {parts.Length})###avatar{label}")) return;
                foreach (var part in parts)
                {
                    var bone = next.Find(part);
                    var required = HumanoidAvatar.Required.Contains(part);
                    if (NameCombo(ComponentEditing.FieldLabel(part.ToString()), required ? "Choose a bone" : "None", ref bone, names)) next = next.With(part, bone);
                    if (required && bone is null) EditorWidgets.OutlineInvalid();
                }
                ImGui.TreePop();
            }

            EditorWidgets.Section(EditorIcon.PersonStanding, "Reference pose");
            var worst = open.Pose.Length == 0 ? default : open.Pose.MaxBy(static limb => limb.Degrees);
            if (open.Pose.Length > 0)
                EditorWidgets.WrappedText(worst.Degrees < 1 ? "A T-pose: arms straight out, legs straight down."
                    : FormattableString.Invariant($"{ComponentEditing.FieldLabel(worst.Part.ToString())} is {worst.Degrees:0} degrees off a T-pose."));
            if (worst.Degrees >= 1 && EditorWidgets.TreeSection(EditorIcon.List, "Off a T-pose###avatarPose"))
            {
                foreach (var (part, degrees) in open.Pose) EditorWidgets.WrappedText(FormattableString.Invariant($"{ComponentEditing.FieldLabel(part.ToString())}: {degrees:0.#}°"));
                ImGui.TreePop();
            }
            ImGui.BeginDisabled(open.Pose.Length == 0);
            if (EditorWidgets.Action("Enforce T-pose")) Try(() => next = next.WithTPose(bones));
            ImGui.SameLine();
            if (EditorWidgets.Action("Use the pose at rest")) next = next.WithRestPose();
            ImGui.EndDisabled();
        }
        var forward = next.Forward;
        if (EditorWidgets.DragFloat3("Forward", ref forward, 0.01f) && new Vector2(forward.X, forward.Z).LengthSquared() > 1e-4f) next = next with { Forward = forward };
        ImGui.SetItemTooltip("The way the character faces at rest.");
        var plant = next.PlantFeet;
        if (EditorWidgets.CheckProperty("Plant feet", ref plant)) next = next with { PlantFeet = plant };
        ImGui.SetItemTooltip("Shared clips bring the feet where those of the source are, by the length of the legs. Off, the legs only turn as those of the source do.");
        if (!ReferenceEquals(next, open.Draft)) _avatarDraft = open = Measure(open with { Draft = next });

        var changed = open.Changed;
        var valid = true;
        try { next.Validate(); }
        catch (ArgumentException) { valid = false; }
        ImGui.BeginDisabled(!changed || !valid);
        if (EditorWidgets.Action("Save avatar", EditorTone.Primary)) Try(() =>
        {
            using (_project.Lock()) _assets.WriteAvatar(key, next, overwrite: true);
            _avatarDraft = null;
            RefreshAssetResources();
            Report($"Saved {key}");
        });
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!changed);
        if (EditorWidgets.Action("Discard changes")) _avatarDraft = Measure(open with { Draft = open.Saved });
        ImGui.EndDisabled();
        if (next.Model is { } target && open.Model is not null && open.Model.Avatar is null)
        {
            EditorWidgets.WrappedText($"{target} does not use this avatar yet.");
            if (EditorWidgets.Action("Give it to the model")) Try(() =>
            {
                using (_project.Lock()) _assets.SetAvatar(target, key);
                _avatarDraft = null;
                RefreshAssetResources();
                Report($"{target} uses {key}");
            });
        }
        DrawAvatarPreview(open);
    }

    /// <summary>Shows the reference pose or a clip on the selected character, by the avatar as it is being edited.</summary>
    private void DrawAvatarPreview(AvatarDraft open)
    {
        EditorWidgets.Section(EditorIcon.Play, "Preview");
        var character = AnimatorCharacter();
        var asset = character?.Components?.Animator?.Asset;
        if (character is null || open.Model is not { } model || asset != open.Draft.Model)
        {
            ImGui.TextWrapped("Select a character of the scene with an Animator that uses the model.");
            StopAvatarPreview();
            return;
        }
        string[] clips = [.. model.Animations.Select(clip => $"{asset}#{clip.Name}"), .. SharedClips(asset, model)];
        NameCombo("Shows", "Reference pose", ref _avatarClip, clips);
        if (EditorWidgets.Action(_avatarPreview is null ? "Show on the character" : "Stop preview"))
        {
            if (_avatarPreview is null) (_avatarTime, _avatarPlaying) = (0, true);
            else
            {
                StopAvatarPreview();
                return;
            }
        }
        else if (_avatarPreview is null) return;
        if (_avatarPreview is not { } shown || shown.Node != character || shown.Avatar != open.Draft || shown.Clip != _avatarClip || _graphics.InstanceFor(character) != shown.Source)
            try
            {
                if (_graphics.InstanceFor(character) is not { } source) return;
                var made = _avatarClip is null ? AvatarEditing.Pose(open.Draft, model)
                    : AnimationLibrary.Split(_avatarClip) is var (from, clip) ? new HumanoidClip(_assets.Read(from), clip).For(model, open.Draft) : throw new ArgumentException($"'{_avatarClip}' does not name a clip.");
                StopAvatarPreview();
                EndAnimatorPreview();
                _avatarPreview = (character, source, source is { HasSkins: false, Data: { } data } ? ModelInstance.Bind(data, character) : source, open.Draft, _avatarClip, made);
            }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException)
            {
                StopAvatarPreview();
                Report(error.Message, error: true);
                return;
            }
        var length = _avatarPreview!.Value.Made.Duration;
        if (_avatarClip is null) return;
        if (EditorWidgets.Action(_avatarPlaying ? "Pause" : "Play")) _avatarPlaying = !_avatarPlaying;
        if (_avatarPlaying && length > 0) _avatarTime = (_avatarTime + Time.Delta) % length;
        if (EditorWidgets.SliderFloat("Time (s)", ref _avatarTime, 0, length)) _avatarPlaying = false;
        ImGui.BeginDisabled(open.Changed || model.Avatar is null);
        if (EditorWidgets.Action("Bake for this model")) Try(() =>
        {
            string baked;
            using (_project.Lock()) baked = AvatarEditing.Bake(_avatarClip, asset!, _assets, null, null).Key;
            RefreshAssetResources();
            Report($"Saved {baked}");
        });
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Saves the clip for this skeleton as a .glb, by the saved avatar. Characters play shared clips without it.");
    }

    /// <summary>Leaves the pose of the preview on the nodes for the draw, as the one of the Animator window does.</summary>
    private void ShowAvatarPreview()
    {
        if (_avatarPreview is not { } preview) return;
        if (!Editing || _selectedAsset is not { } key || !ProjectAssets.IsAvatar(key) || _graphics.InstanceFor(preview.Node) != preview.Source)
        {
            StopAvatarPreview();
            return;
        }
        foreach (var node in SceneEditing.Traverse(preview.Node))
            _animatorPreviewRest.Add((node, node.Transform.Position, node.Transform.Rotation, node.Transform.Scale));
        preview.Shown.Sample(preview.Made, _avatarTime, loop: false);
    }

    private void StopAvatarPreview()
    {
        if (_avatarPreview is not { } preview) return;
        _avatarPreview = null;
        if (_graphics.InstanceFor(preview.Node) is { } model && preview.Node.Components?.Animator is { } settings) _editScene.CreateAnimator(settings, model, report: false);
    }

    /// <summary>The avatar of a model among its import settings.</summary>
    private void DrawModelAvatar(string key)
    {
        var avatar = _importDraft!.Avatar;
        if (PickAsset("Avatar", "From the names of the bones", ref avatar, _assetFiles.Where(ProjectAssets.IsAvatar))) _importDraft = _importDraft with { Avatar = string.IsNullOrEmpty(avatar) ? null : avatar };
        ImGui.SetItemTooltip("Which bones are those of a person. With it the model plays the clips of other humanoids, and they play its clips.");
        if (EditorWidgets.Action(avatar is null ? "Create avatar" : "Open avatar")) Try(() =>
        {
            if (avatar is null)
            {
                using (_project.Lock()) avatar = AvatarEditing.Create(key, _assets, null, null).Key;
                RefreshAssetResources();
                Report($"Saved {avatar}");
            }
            SelectAsset(avatar);
        });
    }
}
