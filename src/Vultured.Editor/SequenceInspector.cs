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
        EditorWidgets.DragFloat("Time (s)", ref _keyTime, 0.01f, 0, 86400);
        if (_selection.Active is { } id && EditorWidgets.Action("Key selected transform"))
        {
            var node = SceneEditing.Find(_editScene, id);
            var current = sequence.Tracks.FirstOrDefault(t => t.Target == id);
            var keys = (current?.Keys ?? []).Where(k => k.Seconds != _keyTime)
                .Append(TransformKey.Capture(node, _keyTime)).OrderBy(k => k.Seconds).ToArray();
            Save(sequence with { Tracks = [.. sequence.Tracks.Where(t => t.Target != id), new(id, keys)] });
        }
        if (sequence.Tracks.Length > 0)
        {
            if (EditorWidgets.Action("Apply pose at time"))
                Try(() => Mutate("Sample timeline", () => sequence.Seek(_editScene, _keyTime)));
            foreach (var track in sequence.Tracks)
            {
                ImGui.PushID(track.Target.ToString());
                var node = SceneEditing.Traverse(_editScene.Root).FirstOrDefault(n => n.Id == track.Target);
                ImGui.TextUnformatted(node?.Name ?? "Missing node");
                for (var i = 0; i < track.Keys.Length; i++)
                {
                    ImGui.PushID(i);
                    var key = track.Keys[i];
                    if (EditorWidgets.Action($"{key.Seconds:0.###} s")) _keyTime = key.Seconds;
                    ImGui.SameLine();
                    if (EditorWidgets.Action("Delete key"))
                    {
                        var keys = track.Keys.Where(k => k != key).ToArray();
                        Save(sequence with { Tracks = sequence.Tracks.Select(t => t == track ? t with { Keys = keys } : t)
                            .Where(t => t.Keys.Length != 0).ToArray() });
                    }
                    ImGui.PopID();
                }
                ImGui.PopID();
            }
        }

        EditorWidgets.Section(EditorIcon.Layers, "Stream additive scenes");
        if (EditorWidgets.BeginCombo("Scene to stream", _zoneScene))
        {
            foreach (var name in _project.ListScenes())
                if (EditorWidgets.SelectionRow(name, _zoneScene == name)) _zoneScene = name;
            ImGui.EndCombo();
        }
        EditorWidgets.DragFloat("Load within (m)", ref _streamRadius, 1, 1, 100000);
        _retireRadius = Math.Max(_streamRadius, _retireRadius);
        EditorWidgets.DragFloat("Unload beyond (m)", ref _retireRadius, 1, _streamRadius, 200000);
        if (_zoneScene.Length > 0 && EditorWidgets.Action("Add zone at viewport camera"))
        {
            var zone = new StreamingZone(_zoneScene, _viewCamera.Position, _streamRadius, _retireRadius);
            Try(() => MutateSettings("Add streaming zone", () => _editScene.StreamingZones = [.. _editScene.StreamingZones, zone]));
        }
        var zones = _editScene.StreamingZones;
        for (var i = 0; i < zones.Length; i++)
        {
            var z = zones[i];
            ImGui.TextWrapped($"{z.Scene} at {z.Center:F1} · {z.LoadRadius} / {z.UnloadRadius} m");
            if (EditorWidgets.Action($"Remove zone##{i}"))
                Try(() => MutateSettings("Remove streaming zone", () => _editScene.StreamingZones = zones.Where((_, j) => j != i).ToArray()));
        }

        void Save(SceneSequence value) => Try(() => MutateSettings("Edit timeline", () =>
            _editScene.Timeline = value.Tracks.Length == 0 && !value.Loop && value.AutoPlay ? null : value));
    }
}
