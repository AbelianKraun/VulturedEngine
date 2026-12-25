using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>A morph target of the meshes on an object, with the weight of the model file and the one the scene has.</summary>
internal readonly record struct FaceTarget(string Name, float Default, float Weight);

/// <summary>What the Face panel and its commands do to the Morph targets component and the timeline.</summary>
internal static class FaceEditing
{
    /// <summary>The object whose component a selection edits: the nearest with a Morph targets component, else the selected one.</summary>
    public static Node Owner(Node selected)
    {
        for (var node = selected; node is not null; node = node.Parent)
            if (node.Components?.MorphTargets is not null) return node;
        return selected;
    }

    public static FaceTarget[] Targets(Node owner, Func<Node, MorphGeometry?> meshOf)
    {
        var authored = (owner.Components?.MorphTargets?.Weights ?? []).ToDictionary(weight => weight.Target, weight => weight.Weight, StringComparer.Ordinal);
        return [.. SceneEditing.Traverse(owner).Select(meshOf).OfType<MorphGeometry>()
            .SelectMany(mesh => mesh.Names.Select((name, index) => new FaceTarget(name, mesh.Defaults[index], authored.GetValueOrDefault(name, mesh.Defaults[index]))))
            .DistinctBy(target => target.Name)];
    }

    /// <summary>The meshes as the project's files have them, for commands that run without a renderer.</summary>
    public static Func<Node, MorphGeometry?> FromAssets(ProjectAssets assets)
    {
        var parts = new Dictionary<string, MorphGeometry?>(StringComparer.Ordinal);
        var read = new HashSet<string>(StringComparer.Ordinal);
        return node =>
        {
            if (node.Components?.MeshRenderer?.Mesh is not { } key || !ModelPartKey.TryParse(key, out var part)) return null;
            if (read.Add(part.Asset))
                ModelHierarchy.CreateHierarchy(assets.Read(part.Asset), part.Asset, (name, mesh, source) =>
                    parts[name] = MorphGeometry.Create(mesh.Data.Vertices.Count, mesh.MorphTargets, source.MorphWeights));
            return parts.GetValueOrDefault(key);
        };
    }

    /// <summary>Gives a target a weight, or with null the one of the model file.</summary>
    public static void SetWeight(Node owner, string target, float? weight)
    {
        var settings = Settings(owner);
        MorphWeight[] others = [.. (settings.Weights ?? []).Where(item => item.Target != target)];
        Apply(owner, settings with { Weights = weight is { } value ? [.. others, new(target, value)] : others });
    }

    /// <summary>Gives every target the weight of the model file.</summary>
    public static void Reset(Node owner) => Apply(owner, Settings(owner) with { Weights = [] });

    /// <summary>Shows an expression in place of the weights the object has.</summary>
    public static void Load(Node owner, string expression) =>
        Apply(owner, Settings(owner) with { Weights = [.. Find(owner, expression).Weights ?? []] });

    /// <summary>Keeps the weights of <paramref name="targets"/> under a name, in place of the expression that has it.</summary>
    public static MorphExpression Save(Node owner, string name, float blend, IEnumerable<FaceTarget> targets)
    {
        var expression = new MorphExpression { Name = name.Trim(), Blend = blend, Weights = Weights(targets) };
        var settings = Settings(owner);
        var known = settings.Expressions ?? [];
        var index = Array.FindIndex(known, item => item.Name == expression.Name);
        Apply(owner, settings with { Expressions = index < 0 ? [.. known, expression] : [.. known[..index], expression, .. known[(index + 1)..]] });
        return expression;
    }

    public static void Remove(Node owner, string name)
    {
        var expression = Find(owner, name);
        var settings = Settings(owner);
        Apply(owner, settings with { Expressions = [.. settings.Expressions!.Where(item => item != expression)] });
    }

    /// <summary>Puts the weights of <paramref name="targets"/> on the scene's timeline, in place of a key at the same time.</summary>
    public static void Key(Scene scene, Node owner, float seconds, IEnumerable<FaceTarget> targets)
    {
        if (!(seconds >= 0 && float.IsFinite(seconds))) throw new ArgumentException("The time of a key is 0 seconds or more.");
        var timeline = scene.Timeline ?? new SceneSequence([]);
        var track = timeline.MorphTracks.FirstOrDefault(item => item.Target == owner.Id) ?? new(owner.Id, []);
        MorphKey[] keys = [.. track.Keys.Where(key => key.Seconds != seconds).Append(new(seconds, Weights(targets))).OrderBy(key => key.Seconds)];
        scene.Timeline = timeline with { MorphTracks = [.. timeline.MorphTracks.Where(item => item.Target != owner.Id), track with { Keys = keys }] };
    }

    /// <summary>Poses the scene as the timeline has it at a time. The weights of faces go to their components, where they are edited.</summary>
    public static void ApplyTimeline(Scene scene, SceneSequence timeline, float seconds)
    {
        timeline.Seek(scene, seconds);
        foreach (var track in timeline.MorphTracks)
        {
            if (SceneEditing.Traverse(scene.Root).FirstOrDefault(node => node.Id == track.Target) is not { } node) continue;
            node.Runtime.MorphTargets.Keyed = null;
            var weights = track.Sample(timeline.Cursor);
            var settings = Settings(node);
            Apply(node, settings with { Weights = [.. (settings.Weights ?? []).Where(item => !Array.Exists(weights, weight => weight.Target == item.Target)), .. weights] });
        }
    }

    private static MorphWeight[] Weights(IEnumerable<FaceTarget> targets) =>
        [.. targets.Where(target => target.Weight != 0 || target.Default != 0).Select(target => new MorphWeight(target.Name, target.Weight))];

    private static MorphTargetsSettings Settings(Node owner) => owner.Components?.MorphTargets ?? new();

    private static MorphExpression Find(Node owner, string name) => Array.Find(Settings(owner).Expressions ?? [], item => item.Name == name)
        ?? throw new ArgumentException($"'{owner.Name}' has no expression '{name}'.");

    private static void Apply(Node owner, MorphTargetsSettings settings)
    {
        settings.Validate();
        owner.Components = (owner.Components ?? new()) with { MorphTargets = settings };
    }
}

internal sealed partial class EditorTools
{
    private Operation[] FaceTools() =>
    [
        Sync("face_targets", "List the morph targets of the meshes on an object and below it, with the weight of the model file and of the scene, and the expressions saved there.", true, args =>
        {
            var owner = FaceEditing.Owner(SceneEditing.Find(project.Load(args.Text("scene")).Scene, args.Id("nodeId")));
            return new { nodeId = owner.Id, targets = FaceEditing.Targets(owner, FaceEditing.FromAssets(Assets)), expressions = owner.Components?.MorphTargets?.Expressions ?? [] };
        }, [Scene(), NodeId()]),
        Change("face_set", "Give morph targets a weight, by name, on the object that holds their Morph targets component, which it gets if there is none. The other weights stay.", (scene, args) =>
        {
            var (owner, known) = Face(scene, args);
            foreach (var weight in Pairs(args, "weights"))
            {
                if (!known.Any(target => target.Name == weight.Target)) throw new ArgumentException($"No mesh of '{owner.Name}' has a morph target '{weight.Target}'.");
                FaceEditing.SetWeight(owner, weight.Target, weight.Weight);
            }
            return new { nodeId = owner.Id, targets = FaceEditing.Targets(owner, FaceEditing.FromAssets(Assets)) };
        }, [NodeId(), new Parameter("weights", "object", "A weight for each target name, such as {\"smile\": 0.8}. 0 is none and 1 the whole shape.")]),
        Change("face_expression_save", "Keep the weights an object's morph targets have now as a named expression, which scripts play with App.GetMorphTargets(node).Play(name).", (scene, args) =>
        {
            var (owner, known) = Face(scene, args);
            return new { nodeId = owner.Id, expression = FaceEditing.Save(owner, args.Text("name"), args.Number("blend") ?? new MorphExpression().Blend, known) };
        }, [NodeId(), Value("name", "Name of the expression. One with the same name is replaced."), Number("blend", "Seconds it takes to come and go. Defaults to 0.2.")]),
        Change("face_key", "Key the weights an object's morph targets have now on the scene's timeline.", (scene, args) =>
        {
            var (owner, known) = Face(scene, args);
            FaceEditing.Key(scene, owner, args.Number("seconds") ?? 0, known);
            return new { nodeId = owner.Id, track = scene.Timeline!.MorphTracks.First(track => track.Target == owner.Id) };
        }, [NodeId(), Number("seconds", "Time of the key. Defaults to 0.")]),
    ];

    private (Node Owner, FaceTarget[] Targets) Face(Scene scene, JsonElement args)
    {
        var owner = FaceEditing.Owner(SceneEditing.Find(scene, args.Id("nodeId")));
        var targets = FaceEditing.Targets(owner, FaceEditing.FromAssets(Assets));
        return targets.Length > 0 ? (owner, targets) : throw new ArgumentException($"No mesh of '{owner.Name}' has morph targets.");
    }

    private static IEnumerable<MorphWeight> Pairs(JsonElement args, string name) =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value.EnumerateObject().Select(item => new MorphWeight(item.Name, item.Value.GetSingle())).ToArray()
            : throw new ArgumentException($"{name} is an object with a number for each target.");
}

internal sealed partial class EditorApp
{
    private bool _faceOpen;
    private string _faceSearch = "";
    private string _expressionName = "";
    private float _expressionBlend = new MorphExpression().Blend;

    /// <summary>The lists of the Morph targets component, which the Face panel edits.</summary>
    private bool DrawMorphTargetsField(string name, JsonObject settings)
    {
        if (name == "weights") EditorWidgets.WrappedText($"{settings["weights"]?.AsArray().Count ?? 0} weights set");
        else if (name == "expressions")
        {
            var names = settings["expressions"]?.AsArray().Select(item => item?["name"]?.GetValue<string>()) ?? [];
            EditorWidgets.WrappedText($"Expressions: {string.Join(", ", names.DefaultIfEmpty("none"))}");
            if (EditorWidgets.Action("Open the Face panel")) _faceOpen = true;
        }
        else return false;
        return true;
    }

    private void DrawFace()
    {
        if (!_faceOpen) return;
        ImGui.SetNextWindowSize(new Vector2(340, 640) * Scale, ImGuiCond.FirstUseEver);
        // To the side, so that the face shows while its sliders move.
        ImGui.SetNextWindowPos(ImGui.GetIO().DisplaySize * new Vector2(.02f, .5f), ImGuiCond.FirstUseEver, new(0, .5f));
        if (EditorWidgets.BeginPanel("Face", ref _faceOpen, minimumWidth: 280))
        {
            ImGui.BeginDisabled(!Editing);
            if (_selection.Active is not { } id || SceneEditing.Traverse(_editScene.Root).FirstOrDefault(node => node.Id == id) is not { } selected)
                EditorWidgets.EmptyState("Select a mesh with morph targets.");
            else
            {
                var owner = FaceEditing.Owner(selected);
                var targets = FaceEditing.Targets(owner, static node => node.MeshRenderer?.Mesh?.Morphs);
                if (targets.Length == 0) EditorWidgets.EmptyState($"The meshes of {owner.Name} have no morph targets.");
                else DrawFace(owner, targets);
            }
            ImGui.EndDisabled();
        }
        EditorWidgets.EndPanel();
    }

    private void DrawFace(Node owner, FaceTarget[] targets)
    {
        EditorWidgets.Section(EditorIcon.Smile, owner.Name);
        EditorWidgets.Search("##faceSearch", "Search targets", ref _faceSearch, 128);
        var search = _faceSearch.Trim();
        FaceTarget[] shown = [.. targets.Where(target => target.Name.Contains(search, StringComparison.OrdinalIgnoreCase))];
        if (ImGui.BeginChild("Targets", new Vector2(0, MathF.Max(120 * Scale, ImGui.GetContentRegionAvail().Y - 250 * Scale)), ImGuiChildFlags.Borders))
        {
            foreach (var target in shown)
            {
                ImGui.PushID(target.Name);
                var weight = target.Weight;
                var changed = EditorWidgets.SliderFloat(target.Name, ref weight, MathF.Min(0, target.Weight), MathF.Max(1, target.Weight));
                DragEdit($"face/{owner.Id}/{target.Name}", changed, () => FaceEditing.SetWeight(owner, target.Name, weight), [owner], $"Set {target.Name}");
                if (ImGui.BeginPopupContextItem("Target"))
                {
                    if (ImGui.MenuItem("Reset", "", false, target.Weight != target.Default)) ChangeFace($"Reset {target.Name}", () => FaceEditing.SetWeight(owner, target.Name, null));
                    ImGui.EndPopup();
                }
                ImGui.PopID();
            }
            if (shown.Length == 0) EditorWidgets.EmptyState("No target has this name.");
        }
        ImGui.EndChild();
        ImGui.BeginDisabled(owner.Components?.MorphTargets?.Weights is not { Length: > 0 });
        if (EditorWidgets.Action("Reset all")) ChangeFace("Reset face", () => FaceEditing.Reset(owner));
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(EditingPrefab);
        if (EditorWidgets.Action(FormattableString.Invariant($"Key at {_keyTime:0.##} s"))) Try(() => MutateSettings("Key face", () => FaceEditing.Key(_editScene, owner, _keyTime, targets)));
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Keys these weights at the time of the timeline, in the Scene inspector.");

        EditorWidgets.Section(EditorIcon.Save, "Expressions");
        EditorWidgets.TextProperty("Name", ref _expressionName, 64);
        EditorWidgets.DragFloat("Blend (s)", ref _expressionBlend, 0.01f, 0, 60);
        ImGui.BeginDisabled(string.IsNullOrWhiteSpace(_expressionName));
        if (EditorWidgets.Action("Save these weights", EditorTone.Primary))
            ChangeFace("Save expression", () => FaceEditing.Save(owner, _expressionName, MathF.Max(0, _expressionBlend), targets));
        ImGui.EndDisabled();
        foreach (var expression in owner.Components?.MorphTargets?.Expressions ?? [])
        {
            ImGui.PushID(expression.Name);
            if (EditorWidgets.Action(expression.Name))
            {
                (_expressionName, _expressionBlend) = (expression.Name, expression.Blend);
                ChangeFace("Show expression", () => FaceEditing.Load(owner, expression.Name));
            }
            if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip(FormattableString.Invariant($"Shows it to look at or change. It takes {expression.Blend:0.##} s in the game."));
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.Trash2, "Remove the expression")) ChangeFace("Remove expression", () => FaceEditing.Remove(owner, expression.Name));
            ImGui.PopID();
        }

        void ChangeFace(string name, Action change) => Try(() => Mutate(name, change, nodes: [owner]));
    }
}
