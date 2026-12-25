using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

// Answers the play_ commands of the command line and MCP, on the main thread before the panels draw.
internal sealed partial class EditorApp
{
    private PlayLink? _playLink;
    private readonly List<PlayLink.Call> _playCalls = [];
    /// <summary>The materials changed during this Play, as the game shows them.</summary>
    private readonly Dictionary<string, JsonObject> _tunedMaterials = new(StringComparer.Ordinal);

    private void OpenPlayLink()
    {
        try { _playLink = new(_project.PathOnDisk); }
        // Another editor has the project open and answers.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Log.Info($"The play_ commands reach another editor of this project: {error.Message}"); }
    }

    private void AnswerPlayCalls()
    {
        while (_playLink?.TryTake(out var call) == true) _playCalls.Add(call);
        for (var index = 0; index < _playCalls.Count; index++)
        {
            var call = _playCalls[index];
            try
            {
                if (Answer(call) is not { } result) continue;
                call.Answer(result);
            }
            catch (Exception error) when (error is not OutOfMemoryException) { call.Fail(error.GetBaseException().Message); }
            _playCalls.RemoveAt(index--);
        }
    }

    /// <summary>The answer to a call, or null while it has to wait for the next frame.</summary>
    private object? Answer(PlayLink.Call call) => call.Command switch
    {
        "play_status" => PlayStatus(),
        "play_control" => ControlPlay(call),
        "play_inspect" => InspectPlay(call.Arguments),
        "play_set" => SetInPlay(call.Arguments),
        "play_changes" => new { playing = _play is not null, changes = DescribeChanges() },
        "play_apply" => ApplyPlayChanges(call.Arguments),
        _ => throw new ArgumentException($"Unknown command '{call.Command}'."),
    };

    private object PlayStatus() => new
    {
        playing = _play is not null, openScene = _sceneName, unsaved = HasUnsavedScenes,
        scenes = _play?.RunningScenes.ToArray(), shown = _tuned?.Name, paused = _playClock?.Paused, frame = _playClock?.Time.FrameCount,
        seconds = _playClock?.Time.Total, timeScale = _playClock?.Time.Scale, camera = _play is null ? null : _freeCamera is null ? "game" : "free",
        changes = TrackedChanges().Count, status = _status,
    };

    private object? ControlPlay(PlayLink.Call call)
    {
        var args = call.Arguments;
        var action = args.TextOrNull("action");
        if (action is not (null or "start" or "stop" or "pause" or "resume" or "step" or "step_fixed"))
            throw new ArgumentException("action is start, stop, pause, resume, step or step_fixed.");
        // Before the game starts: a call that fails must not leave it running.
        var (position, target) = (Point("cameraPosition"), Point("cameraTarget"));
        if (action == "start" && !Tuning)
        {
            if (!call.Starting)
            {
                if (_play is null)
                {
                    if (CommandUnavailable(EditorCommand.PlayStop) is { } reason) throw new InvalidOperationException(reason);
                    StartPlay();
                }
                call.Starting = true;
            }
            else if (_play is null && _job is null) throw new InvalidOperationException(_status);
            return null;
        }
        if (action == "stop")
        {
            if (_play is not null) StopPlay();
            return new { status = PlayStatus(), changes = DescribeChanges() };
        }
        if (_playClock is not { } clock || !Tuning) throw new InvalidOperationException("The game is not running. Use action=start.");
        if (call.StartedAt is not { } frame)
        {
            if (args.Number("timeScale") is { } scale) SetPlayScale(clock, scale);
            if (args.Flag("freeCamera") is { } free ? free != _freeCamera is not null : (position ?? target) is not null && _freeCamera is null) ToggleFreeCamera();
            if (_freeCamera is { } camera)
            {
                if (position is not null || target is not null) camera.ViewBasis = null;
                if (position is { } at) camera.Position = at;
                if (target is { } look) camera.LookAt(look);
            }
            if (action is "pause" or "step" or "step_fixed" != clock.Paused && action is not null and not "start") clock.TogglePause();
            if (action is not ("step" or "step_fixed")) return PlayStatus();
            if (action == "step") clock.Step();
            else StepFixed();
            call.StartedAt = clock.Time.FrameCount;
            return null;
        }
        return clock.Time.FrameCount == frame && clock.Paused ? null : PlayStatus();

        Vector3? Point(string name) => args.Vector(name) is { } values ? SceneEditing.Vector(values, name) : null;
    }

    /// <summary>Shows the running scene a call names in the panels, and returns it.</summary>
    private Scene ShowScene(JsonElement args)
    {
        if (!Tuning) throw new InvalidOperationException("The game is not running. Use play_control with action=start.");
        if (args.TextOrNull("scene") is { } name && name != _tunedName)
        {
            if (!_play!.IsRunning(name)) throw new ArgumentException($"The scene '{name}' is not running. Running: {string.Join(", ", _play.RunningScenes)}.");
            _tunedName = name;
            ShowRunningScene();
        }
        return _editScene;
    }

    private object InspectPlay(JsonElement args)
    {
        var scene = ShowScene(args);
        if (args.TextOrNull("nodeId") is null)
            return new { scene = _tunedName, nodes = SceneEditing.Traverse(scene.Root).Where(node => !node.Transient).Select(SceneEditing.Describe).ToArray() };
        var node = SceneEditing.Find(scene, args.Id("nodeId"));
        using var _ = _live!.ShowFields(_tuned!.Value.Runtime, [node]);
        return new { scene = _tunedName, node = LiveEditing.Save(node) };
    }

    private object SetInPlay(JsonElement args)
    {
        var scene = ShowScene(args);
        var command = args.Text("command");
        var given = args.GetProperty("arguments");
        if (EditorTools.IsLiveMaterial(command))
        {
            var key = given.Text("asset").Replace('\\', '/');
            var before = TunedMaterial(key);
            var after = EditorTools.PatchMaterial(before, given);
            TuneMaterial(key, before, after);
            if (_selectedAsset == key && _materialDraft is not null) _materialDraft = after.DeepClone().AsObject();
            return new { asset = key, settings = after, changes = DescribeChanges() };
        }
        var tools = new EditorTools(_project);
        Node[] nodes = [.. EditorTools.LiveTargets(given).Select(id => SceneEditing.Find(scene, id))];
        if (command == "model_variant") nodes = [.. nodes.SelectMany(SceneEditing.Traverse)];
        object? result = null;
        Tune(command, () => result = tools.EditLive(command, scene, given, _scriptFields), nodes.Length == 0 ? null : nodes, settingsOnly: nodes.Length == 0);
        _componentCards.Clear();
        return new { result, changes = DescribeChanges() };
    }

    private JsonObject TunedMaterial(string key) =>
        _tunedMaterials.TryGetValue(key, out var shown) ? shown : ProjectAssets.DescribeMaterial(_assets.ReadMaterial(key));

    /// <summary>The changes of the running game, or those that wait for an answer.</summary>
    private IReadOnlyList<PlayChange> TrackedChanges() => _live?.Changes.List() ?? _offered?.Select(item => item.Change).ToArray() ?? [];

    private object[] DescribeChanges() => [.. TrackedChanges().Select(change => (object)new
    {
        change.Id, scene = change.IsMaterial ? null : change.Scene, material = change.IsMaterial ? change.Scene : null,
        nodeId = change.Node == Guid.Empty ? (Guid?)null : change.Node, name = change.IsMaterial ? null : change.Name, change.Path, change.Label,
        spawned = change.Spawned is null ? (bool?)null : true, before = change.Authored, after = change.Value,
        kept = _live?.Changes.Pinned(change),
    })];

    private object ApplyPlayChanges(JsonElement args)
    {
        var found = TrackedChanges();
        var ids = args.TryGetProperty("ids", out var given) && given.ValueKind == JsonValueKind.Array ? given.EnumerateArray().Select(id => id.GetInt32()).ToHashSet() : null;
        if (ids?.FirstOrDefault(id => found.All(change => change.Id != id)) is { } unknown and not 0) throw new ArgumentException($"No tracked change has the ID {unknown}.");
        var chosen = found.Where(change => ids?.Contains(change.Id) != false).ToArray();
        if (_live is { } live)
        {
            if (args.Flag("save") == true) throw new InvalidOperationException("Stop Play before you save.");
            foreach (var change in found) live.Changes.Pin(change.Scene, change.Node, change.Path, chosen.Contains(change));
            return new { appliedOnStop = chosen.Length, changes = DescribeChanges() };
        }
        if (_offered is not null)
        {
            if (chosen.Length > 0) KeepChanges(chosen);
            _offered = null;
        }
        if (args.Flag("save") == true) SaveAllScenes();
        return new { applied = chosen.Length, openScene = _sceneName, unsaved = HasUnsavedScenes };
    }
}
