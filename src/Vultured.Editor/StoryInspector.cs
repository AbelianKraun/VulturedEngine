using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Player;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <summary>The fields of the Dialogue, Subtitles and Cutscene components that name files, dialogue nodes and steps.</summary>
    private bool DrawStoryField(Node node, ComponentType type, string name, JsonObject settings)
    {
        var label = ComponentEditing.FieldLabel(type, name);
        var value = settings[name] is JsonValue text && text.TryGetValue<string>(out var known) ? known : null;
        switch (type.Name, name)
        {
            case ("dialogue", "asset"):
                if (PickAsset(label, "None", ref value, _assetFiles.Where(ProjectAssets.IsDialogue))) settings[name] = value;
                if (value is { Length: > 0 } && EditorWidgets.Action("Open the graph")) Try(() => OpenDialogue(value));
                return true;
            case ("dialogue", "startAt"):
                if (PickDialogueNode(label, settings["asset"]?.GetValue<string>(), ref value)) settings[name] = value;
                return true;
            case ("dialogue", "action" or "prompt" or "promptKey"):
                var typed = value ?? "";
                if (CommitText(label, ref typed)) settings[name] = name == "action" && string.IsNullOrWhiteSpace(typed) ? null : typed.Trim();
                return true;
            case ("subtitles", "track"):
                if (PickAsset(label, "None", ref value, _assetFiles.Where(ProjectAssets.IsSubtitleTrack))) settings[name] = value;
                return true;
            case ("subtitles", "speaker"):
                var speaker = value ?? "";
                if (CommitText(label, ref speaker)) settings[name] = string.IsNullOrWhiteSpace(speaker) ? null : speaker.Trim();
                return true;
            case ("cutscene", "steps"):
                DrawCutsceneSteps(node, settings);
                return true;
            default: return false;
        }
    }

    private readonly Dictionary<string, (string Key, DateTime Written, DialogueAsset? Dialogue, IReadOnlyList<DialogueProblem> Problems, SubtitleTrack? Track)> _stories = [];

    /// <summary>The dialogue or the subtitles in a file, read again only when the file was written.</summary>
    private (string Key, DateTime Written, DialogueAsset? Dialogue, IReadOnlyList<DialogueProblem> Problems, SubtitleTrack? Track) ReadStory(string key)
    {
        var written = File.GetLastWriteTimeUtc(_assets.TextureFile(key));
        if (_stories.TryGetValue(key, out var known) && known.Written == written) return known;
        var story = ProjectAssets.IsDialogue(key) ? (key, written, _assets.ReadDialogue(key, out var problems), problems, null)
            : (key, written, (DialogueAsset?)null, (IReadOnlyList<DialogueProblem>)[], (SubtitleTrack?)_assets.ReadSubtitles(key));
        return _stories[key] = story;
    }

    private bool PickDialogueNode(string label, string? asset, ref string? value)
    {
        string[] names = [];
        // A file that is missing or damaged offers nothing; the Problems list names it.
        if (asset is { Length: > 0 } && _assetFiles.Contains(asset))
            try { names = [.. ReadStory(asset).Dialogue!.Nodes.Select(node => node.Name)]; }
            catch (IOException) { }
        return NameCombo(label, "The first", ref value, names);
    }

    private void DrawCutsceneSteps(Node owner, JsonObject settings)
    {
        var steps = settings["steps"]!.Deserialize<CutsceneStep[]>(Workspace.Json)!.ToList();
        var before = steps.ToArray();
        if (!EditorWidgets.TreeSection(EditorIcon.Film, $"Steps ({steps.Count})###steps")) return;
        for (var index = 0; index < steps.Count; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(CutsceneIcon(steps[index].Action), $"{index + 1}. {StoryEditing.Describe(steps[index], NameOf)}###step"))
            {
                steps[index] = DrawCutsceneStep(steps[index]);
                if (EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move up", index > 0)) (steps[index - 1], steps[index]) = (steps[index], steps[index - 1]);
                ImGui.SameLine();
                if (EditorWidgets.IconButton(EditorIcon.ChevronDown, "Move down", index < steps.Count - 1)) (steps[index + 1], steps[index]) = (steps[index], steps[index + 1]);
                ImGui.SameLine();
                if (EditorWidgets.IconButton(EditorIcon.Copy, "Duplicate")) steps.Insert(index + 1, steps[index]);
                ImGui.SameLine();
                if (EditorWidgets.IconButton(EditorIcon.Trash2, "Remove")) steps.RemoveAt(index);
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (EditorWidgets.BeginCombo("Add step", "Choose an action"))
        {
            foreach (var action in Enum.GetValues<CutsceneAction>())
                if (EditorWidgets.SelectionRow(action.ToString())) steps.Add(new() { Action = action, Seconds = action == CutsceneAction.Line ? 0 : 1 });
            ImGui.EndCombo();
        }
        if (!steps.SequenceEqual(before)) settings["steps"] = JsonSerializer.SerializeToNode(steps.ToArray(), Workspace.Json);
        ImGui.TreePop();

        string? NameOf(string? id) => id is null ? null : id == owner.Id.ToString() ? owner.Name
            : _nodeLookup.Find(_editScene.Root, id)?.Name;
    }

    private CutsceneStep DrawCutsceneStep(CutsceneStep step)
    {
        var action = step.Action;
        if (EnumCombo("Action", ref action)) step = step with { Action = action };
        if (Uses(nameof(step.TargetNode)))
        {
            var target = step.TargetNode;
            if (NodeCombo(action == CutsceneAction.Shot ? "Virtual camera" : "Node", action == CutsceneAction.Shot ? "The game's camera" : "This node", ref target)) step = step with { TargetNode = target };
        }
        if (Uses(nameof(step.ToNode)))
        {
            var to = step.ToNode;
            if (NodeCombo("Move to", "Choose a node", ref to)) step = step with { ToNode = to };
        }
        if (Uses(nameof(step.Clip))) step = step with { Clip = Written("Clip or state", step.Clip) };
        if (Uses(nameof(step.Dialogue)))
        {
            var (dialogue, start) = (step.Dialogue, step.StartAt);
            if (PickAsset("Dialogue file", "The node's own", ref dialogue, _assetFiles.Where(ProjectAssets.IsDialogue))) step = step with { Dialogue = dialogue };
            if (dialogue is not null && PickDialogueNode("Start at node", dialogue, ref start)) step = step with { StartAt = start };
        }
        if (Uses(nameof(step.Text)))
        {
            var (text, voice) = (step.Text ?? "", step.Voice);
            if (EditorWidgets.InputTextMultiline("Text", ref text, 4096, new(ImGui.GetContentRegionAvail().X * 0.62f, 54 * Scale))) step = step with { Text = text.Length == 0 ? null : text };
            step = step with { Speaker = Written("Speaker", step.Speaker), Key = Written("Key", step.Key) };
            if (PickAsset("Voice", "None", ref voice, _audioClips)) step = step with { Voice = voice };
        }
        if (Uses(nameof(step.Cover)))
        {
            var cover = step.Cover;
            if (EditorWidgets.SliderFloat("Cover", ref cover, 0, 1)) step = step with { Cover = Math.Clamp(cover, 0, 1) };
            ImGui.SetItemTooltip("1 covers the picture, 0 uncovers it.");
        }
        if (Uses(nameof(step.Color)))
        {
            var color = step.Color;
            if (EditorWidgets.ColorEdit3("Color", ref color)) step = step with { Color = System.Numerics.Vector3.Clamp(color, default, System.Numerics.Vector3.One) };
        }
        if (Uses(nameof(step.Parameter)))
        {
            step = step with { Parameter = Written("Parameter", step.Parameter), Value = Written("Value", step.Value), State = Written("Wait for state", step.State) };
            ImGui.SetItemTooltip("Goes on when the controller is in this state. Empty goes on at once.");
        }
        if (Uses(nameof(step.Event))) step = step with { Event = Written("Event", step.Event), Argument = Written("Argument", step.Argument) };
        if (Uses(nameof(step.Seconds)))
        {
            var seconds = step.Seconds;
            if (EditorWidgets.DragFloat("Seconds", ref seconds, 0.02f, 0, 3600)) step = step with { Seconds = MathF.Max(0, seconds) };
            if (action == CutsceneAction.Line) ImGui.SetItemTooltip("0 uses the voice, or the time it takes to read.");
        }
        if (Uses(nameof(step.Ease)))
        {
            var ease = step.Ease;
            if (EnumCombo("Curve", ref ease)) step = step with { Ease = ease };
        }
        if (Uses(nameof(step.WaitForEnd)))
        {
            var wait = step.WaitForEnd;
            if (EditorWidgets.CheckProperty("Wait for the end", ref wait)) step = step with { WaitForEnd = wait };
            ImGui.SetItemTooltip("Off: the next step begins together with this one.");
        }
        return step;

        bool Uses(string field) => StoryEditing.Uses(action, field);

        string? Written(string label, string? text)
        {
            var typed = text ?? "";
            return !CommitText(label, ref typed) ? text : typed.Trim() is { Length: > 0 } kept ? kept : null;
        }
    }

    private static EditorIcon CutsceneIcon(CutsceneAction action) => action switch
    {
        CutsceneAction.Shot => EditorIcon.Camera,
        CutsceneAction.Move => EditorIcon.Move,
        CutsceneAction.Animate or CutsceneAction.Parameter => EditorIcon.PersonStanding,
        CutsceneAction.Line => EditorIcon.Captions,
        CutsceneAction.Dialogue => EditorIcon.MessageCircle,
        CutsceneAction.Fade => EditorIcon.Square,
        CutsceneAction.Call => EditorIcon.Zap,
        _ => EditorIcon.Clock,
    };

    /// <summary>What the Assets panel shows of a selected dialogue or subtitle track.</summary>
    private void DrawStoryAsset(string key)
    {
        if (ProjectAssets.IsDialogue(key)) Try(() =>
        {
            var (_, _, dialogue, problems, _) = ReadStory(key);
            EditorWidgets.Section(EditorIcon.MessageCircle, "Dialogue");
            EditorWidgets.WrappedText(StoryEditing.Counts(dialogue!));
            if (EditorWidgets.Action("Open the graph", EditorTone.Primary)) OpenDialogue(key);
            foreach (var problem in problems.Where(problem => problem.Level >= LogLevel.Warning))
                if (EditorWidgets.TextButton(problem.ToString(), problem.Level == LogLevel.Error ? EditorPalette.Red : EditorPalette.Warning, "Show it in the graph")) OpenDialogue(key, problem.Line);
        });
        else if (ProjectAssets.IsSubtitleTrack(key)) Try(() =>
        {
            var track = ReadStory(key).Track!;
            EditorWidgets.Section(EditorIcon.Captions, "Subtitles");
            foreach (var cue in track.Cues) EditorWidgets.WrappedText(FormattableString.Invariant($"{cue.Start:0.00}–{cue.End:0.00}  {(cue.Speaker is { } speaker ? speaker + ": " : "")}{cue.Text}"));
        });
    }
}
