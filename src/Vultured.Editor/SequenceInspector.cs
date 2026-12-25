using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private float _keyTime;
    private float _streamRadius = 100;
    private float _retireRadius = 140;
    private string _zoneScene = "";

    private void DrawSequenceInspector()
    {
        var sequence = _editScene.Timeline ?? new SceneSequence([]);
        var loop = sequence.Loop;
        var autoplay = sequence.AutoPlay;
        EditorWidgets.CheckProperty("Loop tracks", ref loop);
        EditorWidgets.CheckProperty("Play on start", ref autoplay);
        if (loop != sequence.Loop || autoplay != sequence.AutoPlay)
            Save(sequence with { Loop = loop, AutoPlay = autoplay });
        EditorWidgets.DragFloat("Time (s)", ref _keyTime, 0.01f, 0, 86400, flags: ImGuiSliderFlags.AlwaysClamp);
        if (_selection.Active is { } id && EditorWidgets.Action("Key selected transform"))
        {
            var node = SceneEditing.Find(_editScene, id);
            var current = sequence.Tracks.FirstOrDefault(t => t.Target == id);
            var keys = (current?.Keys ?? []).Where(k => k.Seconds != _keyTime)
                .Append(TransformKey.Capture(node, _keyTime)).OrderBy(k => k.Seconds).ToArray();
            Save(sequence with { Tracks = [.. sequence.Tracks.Where(t => t.Target != id), new(id, keys)] });
        }
        if (sequence.Tracks.Length > 0 || sequence.MorphTracks.Length > 0)
        {
            if (EditorWidgets.Action("Apply pose at time"))
                Try(() => Mutate("Sample timeline", () => FaceEditing.ApplyTimeline(_editScene, sequence, _keyTime)));
            foreach (var track in sequence.Tracks)
                DrawTrack(track.Target, "", track.Keys, key => key.Seconds, keys => Save(sequence with { Tracks = sequence.Tracks
                    .Select(t => t == track ? t with { Keys = keys } : t).Where(t => t.Keys.Length != 0).ToArray() }));
            foreach (var track in sequence.MorphTracks)
                DrawTrack(track.Target, " (face)", track.Keys, key => key.Seconds, keys => Save(sequence with { MorphTracks = sequence.MorphTracks
                    .Select(t => t == track ? t with { Keys = keys } : t).Where(t => t.Keys.Length != 0).ToArray() }));
        }

        EditorWidgets.Section(EditorIcon.Layers, "Stream additive scenes");
        if (EditorWidgets.BeginCombo("Scene to stream", _zoneScene))
        {
            foreach (var name in _project.ListScenes())
                if (EditorWidgets.SelectionRow(name, _zoneScene == name)) _zoneScene = name;
            ImGui.EndCombo();
        }
        EditorWidgets.DragFloat("Load within (m)", ref _streamRadius, 1, 1, 100000, flags: ImGuiSliderFlags.AlwaysClamp);
        _retireRadius = Math.Max(_streamRadius, _retireRadius);
        EditorWidgets.DragFloat("Unload beyond (m)", ref _retireRadius, 1, _streamRadius, 200000, flags: ImGuiSliderFlags.AlwaysClamp);
        if (_zoneScene.Length > 0 && EditorWidgets.Action("Add zone at viewport camera"))
        {
            var zone = new StreamingZone(_zoneScene, _viewCamera.Position, _streamRadius, _retireRadius);
            Try(() => MutateSettings("Add streaming zone", () => _editScene.StreamingZones = [.. _editScene.StreamingZones, zone]));
        }
        var zones = _editScene.StreamingZones;
        for (var i = 0; i < zones.Length; i++)
        {
            var z = zones[i];
            EditorWidgets.WrappedText(FormattableString.Invariant($"{z.Scene} at {z.Center:F1} · {z.LoadRadius} / {z.UnloadRadius} m"));
            if (EditorWidgets.Action($"Remove zone##{i}", EditorTone.Danger))
                Try(() => MutateSettings("Remove streaming zone", () => _editScene.StreamingZones = zones.Where((_, j) => j != i).ToArray()));
        }

        void Save(SceneSequence value) => Try(() => MutateSettings("Edit timeline", () =>
            _editScene.Timeline = value.Tracks.Length == 0 && value.MorphTracks.Length == 0 && !value.Loop && value.AutoPlay ? null : value));
    }
    private void DrawTrack<T>(Guid target, string kind, T[] keys, Func<T, float> seconds, Action<T[]> keep) where T : class
    {
        ImGui.PushID(target + kind);
        var node = SceneEditing.Traverse(_editScene.Root).FirstOrDefault(n => n.Id == target);
        ImGui.TextUnformatted((node?.Name ?? "Missing node") + kind);
        for (var i = 0; i < keys.Length; i++)
        {
            ImGui.PushID(i);
            var key = keys[i];
            if (EditorWidgets.Action(FormattableString.Invariant($"{seconds(key):0.###} s"))) _keyTime = seconds(key);
            ImGui.SameLine();
            if (EditorWidgets.Action("Delete key", EditorTone.Danger)) keep([.. keys.Where(k => !ReferenceEquals(k, key))]);
            ImGui.PopID();
        }
        ImGui.PopID();
    }
}
