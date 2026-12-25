using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Animation;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private Node? _previewNode;
    private AnimationClip? _previewClip;
    private float _previewTime;
    private bool _previewPlaying;
    // Saving events binds the model again, which would send the preview back to its start.
    private float? _keptPreviewTime;
    private (Guid Node, string Clip)? _previewChoice;
    private int _curveKey = -1;
    private uint _curveId;
    private bool _dopeSheet;
    private Vector2? _curveDragRange;

    private bool DrawClipChoice(IReadOnlyList<Node> nodes, ComponentType type, JsonObject settings)
    {
        var node = nodes[0];
        if (!MatchesPreviewModel(node, settings) ||
            _graphics.InstanceFor(node) is not { } instance) return false;
        var index = settings["clipIndex"]!.GetValue<int>();
        var named = settings["clip"]?.GetValue<string>();
        var caption = named ?? ((uint)index < (uint)instance.Clips.Count ? instance.Clips[index].Name : "Bind pose");
        if (!EditorWidgets.BeginCombo("Clip", caption)) return true;
        if (EditorWidgets.SelectionRow("Bind pose", index == -1 && named is null)) Choose(-1, null);
        for (var i = 0; i < instance.Clips.Count; i++)
            if (!instance.IsShared(i) && instance.Clips[i] != ModelInstance.Removed && EditorWidgets.SelectionRow($"{instance.Clips[i].Name}##{i}", named is null ? index == i : named == instance.Clips[i].Name)) Choose(i, null);
        foreach (var shared in SharedClips(settings["asset"]!.GetValue<string>(), instance.Data))
            if (EditorWidgets.SelectionRow($"{shared}##{shared}", named == shared)) Choose(-1, shared);
        ImGui.EndCombo();
        return true;

        // The general code writes one field of a card at a time. The name of a shared clip and the number of an own one exclude each other.
        void Choose(int own, string? shared)
        {
            if (shared is null && named is null) settings["clipIndex"] = own;
            else Try(() => Mutate($"Change the clip of {MixedValues.Subject(nodes)}", () =>
            {
                foreach (var each in nodes) type.Set(each, new() { ["clip"] = shared, ["clipIndex"] = own }, _assets);
                _graphics.Bind(_editScene);
            }, nodes: nodes));
        }
    }

    private static bool MatchesPreviewModel(Node node, JsonObject settings) =>
        node.Components?.Animator is { } animator && (settings["asset"]?.GetValue<string>() is { } asset ? asset == animator.Asset
            : animator.Asset is null && node.Components.SpriteRig is not null);

    /// <summary>Ends the previews of the Animator component and of the Animator window, before the scene changes hands.</summary>
    private void ResetAnimationPreviews()
    {
        ResetAnimationPreview();
        EndAnimatorPreview();
        StopAvatarPreview();
    }

    private void ResetAnimationPreview()
    {
        if (_previewNode is { } node && node.Components?.Animator is { } playback &&
            _graphics.InstanceFor(node) is { } instance)
        {
            _editScene.CreateAnimator(playback, instance, report: false);
        }
        _previewNode = null;
        _previewClip = null;
        _previewPlaying = false;
    }

    private void DrawAnimationPreview(Node node, JsonObject settings)
    {
        if (_play is not null)
        {
            if (_play.FindAnimator(node.Id) is { } live) DrawLiveAnimator(live);
            return;
        }
        var model = MatchesPreviewModel(node, settings) ? _graphics.InstanceFor(node) : null;
        if (model is not { Clips.Count: > 0 }) _previewChoice = null;
        else if (_previewChoice?.Node != node.Id) _previewChoice = null;
        if (settings["controller"] is not null)
        {
            // The Animator window plays its states.
            ResetAnimationPreview();
            return;
        }
        var blends = settings["blendSpace"] is not null || settings["layers"] is not null;
        var choice = _previewChoice?.Clip;
        if (blends && model is { Clips.Count: > 0 } && NameCombo("Preview", "Everything at the start time", ref choice, model.Clips.Where(item => item != ModelInstance.Removed).Select(item => item.Name)))
            _previewChoice = choice is null ? null : (node.Id, choice);
        // A blend is shown as it starts; to scrub or mark one of its clips, pick that clip.
        var shown = blends ? _previewChoice?.Clip : settings["clip"]?.GetValue<string>();
        var index = !blends && shown is null ? settings["clipIndex"]!.GetValue<int>()
            : model?.Clips.ToList().FindIndex(item => item.Name == shown) ?? -1;
        if (model is not { } instance || (uint)index >= (uint)instance.Clips.Count)
        {
            ResetAnimationPreview();
            return;
        }

        var clip = instance.Clips[index];
        if (_previewNode != node || _previewClip != clip)
        {
            ResetAnimationPreview();
            _previewNode = node;
            _previewClip = clip;
            _previewTime = Math.Clamp(_keptPreviewTime ?? settings["startTime"]!.GetValue<float>(), 0, clip.Duration);
            _keptPreviewTime = null;
        }
        if (EditorWidgets.Action(_previewPlaying ? "Pause preview" : "Play preview")) _previewPlaying = !_previewPlaying;
        ImGui.SameLine();
        if (EditorWidgets.Action("Reset preview")) { _previewTime = 0; _previewPlaying = false; }

        if (_previewPlaying && clip.Duration > 0)
        {
            _previewTime += Time.Delta * MathF.Max(0, settings["speed"]!.GetValue<float>());
            if (_previewTime >= clip.Duration)
            {
                if (settings["loop"]!.GetValue<bool>()) _previewTime %= clip.Duration;
                else { _previewTime = clip.Duration; _previewPlaying = false; }
            }
        }
        if (EditorWidgets.SliderFloat("Time (s)", ref _previewTime, 0, clip.Duration)) _previewPlaying = false;
        var draw = ImGui.GetWindowDrawList();
        var (left, right) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        foreach (var marker in clip.Events)
        {
            var x = left.X + (right.X - left.X) * (clip.Duration > 0 ? marker.Time / clip.Duration : 0);
            draw.AddTriangleFilled(new(x, right.Y - 6 * Scale), new(x - 4 * Scale, right.Y), new(x + 4 * Scale, right.Y), ImGui.GetColorU32(Warning));
        }
        if (ImGui.BeginChild("Clip channels", new Vector2(0, MathF.Min(180 * Scale, ImGui.GetTextLineHeightWithSpacing() * clip.Channels.Count + 2 * ImGui.GetStyle().WindowPadding.Y)), ImGuiChildFlags.Borders))
        {
            // The list of the child cuts what is scrolled out of it, which the one of the inspector does not.
            draw = ImGui.GetWindowDrawList();
            var labelWidth = MathF.Min(ImGui.CalcTextSize("LeftHandThumb1 Translation").X, ImGui.GetContentRegionAvail().X / 2);
            var (text, line, key, cursor) = (Paint(Palette.Text), Paint(Palette.InputBorder), ImGui.GetColorU32(Accent), ImGui.GetColorU32(Warning));
            foreach (var channel in clip.Channels)
            {
                ImGui.PushID(channel.TargetNode * 4 + (int)channel.Path);
                var origin = ImGui.GetCursorScreenPos();
                var width = MathF.Max(1, ImGui.GetContentRegionAvail().X - labelWidth);
                var height = ImGui.GetTextLineHeightWithSpacing();
                ImGui.InvisibleButton("Channel", new Vector2(width + labelWidth, height));
                var timeline = origin + new Vector2(labelWidth, height / 2);
                if (ImGui.IsItemActive())
                {
                    _previewTime = clip.Duration * Math.Clamp((ImGui.GetIO().MousePos.X - timeline.X) / width, 0, 1);
                    _previewPlaying = false;
                }
                ImGui.PopID();
                if (!ImGui.IsItemVisible()) continue;
                var name = instance.Data?.Nodes.ElementAtOrDefault(channel.TargetNode)?.Name is { Length: > 0 } known ? known : $"Node {channel.TargetNode}";
                draw.AddText(origin, text, $"{EditorWidgets.FitLabel(name, labelWidth - ImGui.CalcTextSize($" {channel.Path}").X - 8 * Scale)} {channel.Path}");
                draw.AddLine(timeline, timeline + new Vector2(width, 0), line);
                float fraction(float value) => clip.Duration > 0 ? Math.Clamp(value / clip.Duration, 0, 1) : 0;
                foreach (var time in channel.Times)
                    draw.AddCircleFilled(timeline + new Vector2(width * fraction(time), 0), 3 * Scale, key);
                var head = timeline + new Vector2(width * fraction(_previewTime), 0);
                draw.AddLine(head - new Vector2(0, height / 2), head + new Vector2(0, height / 2), cursor);
            }
        }
        ImGui.EndChild();
        instance.Sample(clip, _previewTime, loop: false);
        // The events of a shared clip are those of the model it comes from.
        if (!instance.IsShared(index)) DrawClipEvents(settings["asset"]!.GetValue<string>(), clip);
    }

    private void DrawKeyframes(JsonObject settings, string name, string label, Keyframe[] keys)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.Clock, $"{label} ({keys.Length} keys)")) return;
        // One key is selected in the whole inspector: a curve that does not hold the selection shows none.
        var curveId = ImGui.GetID("Curve");
        var selected = _curveId == curveId ? _curveKey : -1;
        var held = selected;
        var changed = false;
        if (keys.Length > 0)
        {
            EditorWidgets.CheckProperty("Dope sheet", ref _dopeSheet);
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _curveDragRange = null;
            var curve = new AnimationCurve(keys);
            var (low, high) = _curveDragRange is { } range ? (range.X, range.Y)
                : (keys.Min(key => key.Value), keys.Max(key => key.Value));
            var padding = MathF.Max((high - low) * 0.1f, 0.1f);
            var size = new Vector2(MathF.Max(48, ImGui.GetContentRegionAvail().X), _dopeSheet ? 36 : 145) * new Vector2(1, Scale);
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("Curve", size);
            var draw = ImGui.GetWindowDrawList();
            var inset = new Vector2(8 * Scale);
            var span = size - 2 * inset;
            var minimum = low - padding;
            var maximum = high + padding;
            Vector2 Point(float time, float value) => origin + inset + new Vector2(span.X * time,
                span.Y * (_dopeSheet ? 0.5f : 1 - (value - minimum) / (maximum - minimum)));
            draw.AddRectFilled(origin, origin + size, Paint(Palette.Field));
            draw.PushClipRect(origin, origin + size, true);
            for (var tick = 0; tick <= 4; tick++)
            {
                var x = origin.X + inset.X + span.X * tick / 4;
                draw.AddLine(new Vector2(x, origin.Y), new Vector2(x, origin.Y + size.Y), Paint(Palette.Border));
            }
            if (!_dopeSheet)
                for (var i = 1; i <= 96; i++)
                    draw.AddLine(Point((i - 1) / 96f, curve.Evaluate((i - 1) / 96f)),
                        Point(i / 96f, curve.Evaluate(i / 96f)), ImGui.GetColorU32(Accent), 2 * Scale);
            var mouse = ImGui.GetIO().MousePos;
            if (ImGui.IsItemClicked())
            {
                selected = Array.FindIndex(keys, key => Vector2.DistanceSquared(Point(key.Time, key.Value), mouse) < 100 * Scale * Scale);
                if (selected >= 0) _curveDragRange = new Vector2(low, high);
            }
            if (_curveDragRange is not null && ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left) &&
                (uint)selected < (uint)keys.Length)
            {
                var relative = (mouse - origin - inset) / span;
                var time = Math.Clamp(relative.X, 0, 1);
                var value = _dopeSheet ? keys[selected].Value : maximum - relative.Y * (maximum - minimum);
                if (!keys.Where((_, index) => index != selected).Any(key => key.Time == time))
                {
                    keys[selected] = keys[selected] with { Time = time, Value = value };
                    changed = true;
                }
            }
            for (var i = 0; i < keys.Length; i++)
                draw.AddCircleFilled(Point(keys[i].Time, keys[i].Value), (i == selected ? 5 : 4) * Scale,
                    i == selected ? ImGui.GetColorU32(Warning) : Paint(Palette.Text));
            draw.PopClipRect();

            if ((uint)selected < (uint)keys.Length)
            {
                var key = keys[selected];
                ImGui.TextUnformatted(FormattableString.Invariant($"{key.Time:0.000}   {key.Value:0.000}"));
                var interpolation = key.Interpolation;
                var tangents = key.Tangents;
                var incoming = key.InTangent;
                var outgoing = key.OutTangent;
                var edited = EnumCombo("Interpolation", ref interpolation);
                edited |= EnumCombo("Tangents", ref tangents);
                if (tangents == TangentMode.Free)
                {
                    edited |= EditorWidgets.DragFloat("In tangent", ref incoming, 0.02f);
                    edited |= EditorWidgets.DragFloat("Out tangent", ref outgoing, 0.02f);
                }
                if (edited)
                {
                    keys[selected] = key with { Interpolation = interpolation, Tangents = tangents,
                        InTangent = incoming, OutTangent = outgoing };
                    changed = true;
                }
                if (keys.Length > 2 && EditorWidgets.Action("Remove key", EditorTone.Danger))
                {
                    keys = [.. keys[..selected], .. keys[(selected + 1)..]];
                    selected = -1;
                    changed = true;
                }
            }
        }
        if (keys.Length < 256 && EditorWidgets.Action(keys.Length == 0 ? "Create linear curve" : "Add key"))
        {
            if (keys.Length == 0) keys = [new(0, 0), new(1, 1)];
            else
            {
                var curve = new AnimationCurve(keys);
                var boundaries = keys.Select(key => key.Time).Append(0).Append(1).Distinct().Order().ToArray();
                var gap = boundaries.Zip(boundaries.Skip(1)).MaxBy(pair => pair.Second - pair.First);
                var time = (gap.First + gap.Second) / 2;
                keys = [.. keys, new Keyframe(time, curve.Evaluate(time))];
                selected = keys.Length - 1;
            }
            changed = true;
        }
        if (keys.Length > 0)
        {
            ImGui.SameLine();
            if (EditorWidgets.Action("Clear curve", EditorTone.Danger))
            {
                keys = [];
                selected = -1;
                changed = true;
            }
        }
        if (changed) settings[name] = JsonSerializer.SerializeToNode(keys, Workspace.Json);
        if (selected != held) (_curveId, _curveKey) = (curveId, selected);
        ImGui.TreePop();
    }
}
