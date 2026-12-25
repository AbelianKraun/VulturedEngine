using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>Checks and fields of the Dialogue, Subtitles and Cutscene components.</summary>
internal static class StoryEditing
{
    /// <summary>How much a dialogue holds, in a sentence.</summary>
    public static string Counts(DialogueAsset dialogue)
    {
        return $"{Count(dialogue.Nodes.Count, "node", "nodes")}, {Count(dialogue.Texts().Count() - dialogue.Speakers.Count, "line or choice", "lines and choices")}, {Count(dialogue.Speakers.Count, "speaker", "speakers")}.";

        static string Count(int number, string one, string many) => $"{number} {(number == 1 ? one : many)}";
    }

    public static void Check(Node node, DialogueSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        if (settings.Asset is { Length: > 0 } asset) assets.ValidateDialogue(asset);
        // A player that was deleted since must not stand in the way of the other settings.
        if (settings.ActorNode is { } id && id != node.Components?.Dialogue?.ActorNode && ComponentEditing.FindReference(node, id) is null)
            throw new ArgumentException("Choose a node of this scene as the player.");
    }

    public static void Check(SubtitlesSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        if (settings.Track is { Length: > 0 } track) assets.ValidateSubtitles(track);
    }

    public static void Check(CutsceneSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        foreach (var step in settings.Steps)
        {
            if (step.Dialogue is { Length: > 0 } dialogue) assets.ValidateDialogue(dialogue);
            if (step.Voice is { Length: > 0 } voice) assets.ValidateVoice(voice);
        }
    }

    public static bool Shows(string name, JsonObject settings)
    {
        var interact = settings["trigger"]?.GetValue<string>() == nameof(DialogueTrigger.Interact);
        var box = settings["presentation"]?.GetValue<string>() is null or nameof(DialoguePresentation.Box);
        return name switch
        {
            "distance" or "actorNode" or "action" or "key" or "prompt" or "promptKey" => interact,
            "once" => settings["trigger"]?.GetValue<string>() is not (null or nameof(DialogueTrigger.Script)),
            "charactersPerSecond" or "autoAdvance" => box,
            // Subtitles open the box for the choices.
            "place" or "boxWidth" => settings["presentation"]?.GetValue<string>() != nameof(DialoguePresentation.Script),
            _ => true,
        };
    }

    public static string? Help(Type settings) => settings == typeof(DialogueSettings)
        ? "A conversation this node can have. Scripts start it with App.Dialogue.Start(node), and its events reach the node's scripts as OnStoryEvent."
        : settings == typeof(SubtitlesSettings) ? "Shows the track in time with the Audio source of this node. The player turns subtitles on and off and sets their size in the settings menu."
        : settings == typeof(CutsceneSettings) ? "Steps from top to bottom. Scripts play them with App.Cutscenes.Play(node)."
        : null;

    /// <summary>What a step of each kind uses, besides the action itself.</summary>
    public static bool Uses(CutsceneAction action, string field) => field switch
    {
        nameof(CutsceneStep.Seconds) => action is not (CutsceneAction.Dialogue or CutsceneAction.Call or CutsceneAction.Parameter),
        nameof(CutsceneStep.WaitForEnd) => action is not (CutsceneAction.Wait or CutsceneAction.Call),
        nameof(CutsceneStep.TargetNode) => action is not (CutsceneAction.Wait or CutsceneAction.Fade),
        nameof(CutsceneStep.ToNode) => action == CutsceneAction.Move,
        nameof(CutsceneStep.Ease) => action is CutsceneAction.Move or CutsceneAction.Shot,
        nameof(CutsceneStep.Clip) => action == CutsceneAction.Animate,
        nameof(CutsceneStep.Dialogue) or nameof(CutsceneStep.StartAt) => action == CutsceneAction.Dialogue,
        nameof(CutsceneStep.Speaker) or nameof(CutsceneStep.Text) or nameof(CutsceneStep.Key) or nameof(CutsceneStep.Voice) => action == CutsceneAction.Line,
        nameof(CutsceneStep.Cover) => action == CutsceneAction.Fade,
        nameof(CutsceneStep.Color) => action is CutsceneAction.Fade or CutsceneAction.Line,
        nameof(CutsceneStep.Parameter) or nameof(CutsceneStep.Value) or nameof(CutsceneStep.State) => action == CutsceneAction.Parameter,
        nameof(CutsceneStep.Event) or nameof(CutsceneStep.Argument) => action == CutsceneAction.Call,
        _ => true,
    };

    /// <summary>A step as a heading of the list.</summary>
    public static string Describe(CutsceneStep step, Func<string?, string?> nameOf) => step.Action switch
    {
        CutsceneAction.Shot => step.TargetNode is null ? "Back to the game's camera" : $"Shot: {nameOf(step.TargetNode) ?? "missing node"}",
        CutsceneAction.Move => $"Move {nameOf(step.TargetNode) ?? "this node"} to {nameOf(step.ToNode) ?? "…"}",
        CutsceneAction.Animate => $"Animate: {step.Clip ?? "…"}",
        CutsceneAction.Line => $"Line: {step.Text ?? "…"}",
        CutsceneAction.Dialogue => $"Dialogue: {(step.Dialogue is { } key ? Path.GetFileNameWithoutExtension(key) : nameOf(step.TargetNode) ?? "this node's")}",
        CutsceneAction.Fade => step.Cover > 0 ? "Fade out" : "Fade in",
        CutsceneAction.Parameter => $"Animator: {string.Join(", then ", new[] { step.Parameter is { Length: > 0 } name ? step.Value is { Length: > 0 } value ? $"{name} = {value}" : name : null, step.State is { Length: > 0 } state ? $"wait for {state}" : null }.OfType<string>().DefaultIfEmpty("…"))}",
        CutsceneAction.Call => $"Call: {step.Event ?? "…"}",
        _ => FormattableString.Invariant($"Wait {step.Seconds:0.##} s"),
    };
}

/// <summary>What the Problems list says of dialogues, and of the nodes of a scene that lead to nothing in them.</summary>
internal static class StoryScan
{
    /// <summary>Reads every dialogue, adds what is wrong in them and returns them by key.</summary>
    public static Dictionary<string, DialogueAsset> Dialogues(ProjectAssets assets, List<Problem> problems)
    {
        var found = new Dictionary<string, DialogueAsset>(StringComparer.Ordinal);
        foreach (var key in assets.ListDialogues())
            try
            {
                found[key] = assets.ReadDialogue(key, out var wrong);
                problems.AddRange(wrong.Where(problem => problem.Level >= LogLevel.Warning).Select(problem =>
                    new Problem(ProblemOrigin.Scan, ProblemSource.Assets, problem.Level, problem.Message) { Asset = key, File = $"{ScriptSources.Root}/{key}", Line = problem.Line }));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                problems.Add(new(ProblemOrigin.Scan, ProblemSource.Assets, LogLevel.Error, $"Cannot read the dialogue: {error.Message}") { Asset = key });
            }
        return found;
    }

    /// <summary>Start nodes, camera shots and cutscene steps of a scene that name something which is not there. The game runs all the same.</summary>
    public static IEnumerable<Problem> Links(Scene scene, Dictionary<string, DialogueAsset> dialogues)
    {
        var nodes = SceneEditing.Traverse(scene.Root).ToArray();
        var shots = nodes.Where(node => node.Components?.VirtualCamera is not null).SelectMany(node => new[] { node.Name, node.Id.ToString() }).ToHashSet(StringComparer.Ordinal);
        var ids = nodes.ToDictionary(node => node.Id.ToString());
        foreach (var node in nodes)
        {
            if (node.Components?.Dialogue is { } talk)
                foreach (var message in Talk(talk.Asset, talk.StartAt)) yield return At(node, $"Dialogue: {message}");
            if (node.Components is { Subtitles: { Track.Length: > 0 }, Audio: null }) yield return At(node, "Subtitles: the node has no Audio source to follow.", LogLevel.Warning);
            var number = 0;
            foreach (var step in node.Components?.Cutscene?.Steps ?? [])
            {
                number++;
                foreach (var message in Step(node, step)) yield return At(node, $"Cutscene, step {number}: {message}");
            }
        }

        IEnumerable<string> Step(Node owner, CutsceneStep step)
        {
            var target = owner;
            if (StoryEditing.Uses(step.Action, nameof(CutsceneStep.TargetNode)) && step.TargetNode is { } id)
            {
                if (!ids.TryGetValue(id, out var found))
                {
                    yield return "the node it names is not in the scene.";
                    yield break;
                }
                target = found;
            }
            switch (step.Action)
            {
                case CutsceneAction.Shot when step.TargetNode is not null && target.Components?.VirtualCamera is null: yield return $"'{target.Name}' has no Virtual camera."; break;
                case CutsceneAction.Move when step.ToNode is null || !ids.ContainsKey(step.ToNode): yield return "choose the node to move to."; break;
                case CutsceneAction.Parameter when string.IsNullOrEmpty(step.Parameter) && string.IsNullOrEmpty(step.State): yield return "name a parameter of the controller, or a state to wait for."; break;
                case CutsceneAction.Animate or CutsceneAction.Parameter when target.Components?.Animator is null: yield return $"'{target.Name}' has no Animator."; break;
                case CutsceneAction.Line when string.IsNullOrEmpty(step.Text): yield return "the line has no text."; break;
                case CutsceneAction.Call when string.IsNullOrEmpty(step.Event): yield return "name the event to call."; break;
                case CutsceneAction.Dialogue when step.Dialogue is { Length: > 0 } asset:
                    foreach (var message in Talk(asset, step.StartAt)) yield return message;
                    break;
                case CutsceneAction.Dialogue when target.Components?.Dialogue?.Asset is not { Length: > 0 }: yield return $"'{target.Name}' has no Dialogue with a file."; break;
            }
        }

        IEnumerable<string> Talk(string? asset, string? start)
        {
            // A file that is missing has its own entry.
            if (string.IsNullOrEmpty(asset) || !dialogues.TryGetValue(asset, out var dialogue)) yield break;
            if (!string.IsNullOrEmpty(start) && dialogue.Node(start) is null) yield return $"{asset} has no node '{start}' to start at.";
            foreach (var shot in dialogue.Nodes.SelectMany(each => each.Steps).OfType<DialogueLine>().Select(line => line.Shot).OfType<string>().Distinct())
                if (shot != "none" && !shots.Contains(shot)) yield return $"{asset} shows the camera '{shot}', and the scene has no Virtual camera on a node of that name or ID.";
        }

        static Problem At(Node node, string message, LogLevel level = LogLevel.Error) =>
            new(ProblemOrigin.Scan, ProblemSource.Scenes, level, message) { NodeId = node.Id, Node = node.Name };
    }
}
