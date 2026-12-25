using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The Animate mode of the Rig editor: the clips, their keys on a dopesheet, and the values at the current time.</summary>
internal sealed partial class EditorApp
{
    /// <summary>The marks of the time field: keys and the playhead stand on them unless Ctrl is held.</summary>
    private const float RigFrame = 1 / 60f;

    /// <param name="PerPixel">Seconds per pixel, held through the drag so that the sheet does not stretch under the pointer.</param>
    private sealed record RigKeyDrag(SpriteRigAsset Before, (RigRow Row, float Time)[] Keys, float From, float Grabbed, float PerPixel);

    private readonly HashSet<(RigRow Row, float Time)> _rigKeys = [];
    private RigKeyDrag? _rigKeyDrag;
    private float _rigSheetScroll;

    private static float OnRigFrame(float time) => ImGui.GetIO().KeyCtrl ? time : MathF.Round(MathF.Round(time / RigFrame) * RigFrame, 4);

    /// <summary>Keys bones as the canvas shows them now, in the tracks given or in all that a pose needs. The first key starts a clip, in the same undo step.</summary>
    private void KeyRigBones(string[] bones, params RigTrack[] tracks)
    {
        var clip = _rigClip ?? "Clip";
        EditRig(rig => RigEditing.KeyPose(_rigClip is null ? RigEditing.AddClip(rig, clip) : rig, clip, _rigTime, _rigMoved, bones, tracks));
        if (_rig!.FindClip(clip) is null) return;
        _rigClip = clip;
        foreach (var bone in bones) SettleRigBone(clip, bone);
    }

    /// <summary>Lets the clip show a bone again once it holds the loose values. Until then they stay for the next key.</summary>
    private void SettleRigBone(string clip, string bone)
    {
        if (_rigMoved.TryGetValue(bone, out var values) && RigEditing.Shows(_rig!, clip, _rigTime, bone, values)) _rigMoved.Remove(bone);
    }

    private void ShowRigTime(float time)
    {
        _rigTime = MathF.Max(0, time);
        _rigPlaying = false;
        // What was posed and not keyed is lost when the time moves, as the clip takes over.
        _rigMoved.Clear();
    }

    private void DrawRigDopesheet()
    {
        var clip = _rigClip is { } name ? _rig!.FindClip(name) : null;
        if (EditorWidgets.IconButton(_rigPlaying ? EditorIcon.Pause : EditorIcon.Play, _rigPlaying ? "Pause" : "Play", clip is not null))
        {
            _rigMoved.Clear();
            _rigPlaying = !_rigPlaying;
            if (_rigPlaying && _rigTime >= clip!.Length) _rigTime = 0;
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(190 * Scale);
        if (EditorWidgets.BeginCombo("##rigClip", _rigClip ?? "No clip"))
        {
            foreach (var each in _rig!.Clips)
                if (EditorWidgets.SelectionRow($"{each.Name}##rigClip", each.Name == _rigClip)) ShowRigClip(each.Name);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Plus, "New clip", Editing))
        {
            var added = RigEditing.FreeName("Clip", _rig!.Clips.Select(each => each.Name));
            EditRig(rig => RigEditing.AddClip(rig, added));
            ShowRigClip(added);
        }
        ImGui.SameLine();
        EditorWidgets.Toggle("Key what moves", ref _rigAutoKey);
        ImGui.SetItemTooltip("Dragging a bone keys it at once. Off, a pose stays loose until Key the pose.");
        if (_rigMoved.Count > 0)
        {
            ImGui.SameLine();
            if (EditorWidgets.Action("Key the pose", EditorTone.Primary) && Editing) KeyRigBones([.. _rigMoved.Keys]);
        }
        clip = _rigClip is { } now ? _rig!.FindClip(now) : null;
        if (clip is null)
        {
            EditorWidgets.EmptyState("No clip yet. Add one, or drag a bone to start one.");
            return;
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        EditorWidgets.ColoredText(Muted, FormattableString.Invariant($"{_rigTime:0.000} / {clip.Length:0.###} s"));
        DrawRigSheet(clip);
    }

    private void ShowRigClip(string name)
    {
        _rigClip = name;
        _rigKeys.Clear();
        ShowRigTime(0);
    }

    private void DrawRigSheet(RigClip2D clip)
    {
        var size = ImGui.GetContentRegionAvail();
        if (size.X < 200 * Scale || size.Y < 30 * Scale) return;
        var (labels, row, ruler) = (170 * Scale, 18 * Scale, 20 * Scale);
        var rows = RigEditing.Rows(_rig!, clip).ToArray();
        var min = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##rigSheetArea", size, ImGuiButtonFlags.MouseButtonLeft);
        var (hovered, io, draw) = (ImGui.IsItemHovered(), ImGui.GetIO(), ImGui.GetWindowDrawList());
        var room = MathF.Max(0, rows.Length * row - (size.Y - ruler));
        if (hovered) _rigSheetScroll -= io.MouseWheel * row * 2;
        _rigSheetScroll = Math.Clamp(_rigSheetScroll, 0, room);
        var (left, width) = (min.X + labels, size.X - labels - 12 * Scale);
        // A little past the end, to key a longer clip.
        var perPixel = _rigKeyDrag?.PerPixel ?? MathF.Max(clip.Length, 0.25f) * 1.15f / width;
        var time = MathF.Max(0, (io.MousePos.X - left) * perPixel);
        float X(float at) => left + at / perPixel;

        (RigRow Row, float Time)? over = null;
        if (hovered && io.MousePos.Y > min.Y + ruler && (int)((io.MousePos.Y - min.Y - ruler + _rigSheetScroll) / row) is var line && line < rows.Length)
            foreach (var at in rows[line].Times)
                if (MathF.Abs(X(at) - io.MousePos.X) <= 6 * Scale) over = (rows[line].Row, at);
        if (ImGui.IsItemActivated())
        {
            if (over is { } key && Editing)
            {
                if (!_rigKeys.Contains(key) && !io.KeyCtrl) _rigKeys.Clear();
                if (!_rigKeys.Add(key) && io.KeyCtrl) _rigKeys.Remove(key);
                // Ctrl+click may have let go of the last one.
                if (_rigKeys.Count > 0) _rigKeyDrag = new(_rig!, [.. _rigKeys], time, key.Time, perPixel);
            }
            else if (io.MousePos.X >= left)
            {
                if (!io.KeyCtrl) _rigKeys.Clear();
            }
            else if ((int)((io.MousePos.Y - min.Y - ruler + _rigSheetScroll) / row) is >= 0 and var picked && picked < rows.Length)
            {
                var chosen = rows[picked].Row;
                if (chosen.Track is RigTrack.Rotation or RigTrack.Position or RigTrack.Scale) _rigBone = chosen.Name;
                else if (chosen.Track != RigTrack.Event) (_rigPart, _rigSprite) = (chosen.Name, null);
            }
        }
        if (_rigKeyDrag is { } drag)
        {
            var away = MathF.Abs(time - drag.From) / drag.PerPixel > 3 * Scale;
            var shift = away ? OnRigFrame(drag.Grabbed + time - drag.From) - drag.Grabbed : 0;
            if (away) Try(() =>
            {
                _rig = RigEditing.EditKeys(drag.Before, clip.Name, drag.Keys, shift);
                shift = MathF.Max(shift, -drag.Keys.Min(key => key.Time));
                _rigKeys.Clear();
                foreach (var key in drag.Keys) _rigKeys.Add((key.Row, MathF.Round(key.Time + shift, 4)));
            });
            else _rig = drag.Before;
            if (!ImGui.IsItemActive())
            {
                if (!away) ShowRigTime(drag.Grabbed);
                else if (!ReferenceEquals(_rig, drag.Before))
                {
                    KeepRigUndo(drag.Before);
                    (_rigUnsaved, _rigField) = (true, null);
                }
                _rigKeyDrag = null;
            }
            rows = RigEditing.Rows(_rig!, _rig!.FindClip(clip.Name)!).ToArray();
        }
        else if (ImGui.IsItemActive() && io.MousePos.X >= left - 6 * Scale) ShowRigTime(OnRigFrame(time));

        draw.PushClipRect(min, min + size, true);
        draw.AddRectFilled(min, min + size, ImGui.GetColorU32(EditorPalette.Color(Palette.Canvas)));
        var step = new[] { 0.05f, 0.1f, 0.25f, 0.5f, 1, 2, 5, 10, 30, 60 }.FirstOrDefault(each => each / perPixel >= 46 * Scale, 120);
        for (var mark = 0; mark * step <= width * perPixel; mark++)
        {
            draw.AddLine(new(X(mark * step), min.Y), new(X(mark * step), min.Y + size.Y), Color(new(1, 1, 1, 0.08f)));
            draw.AddText(new(X(mark * step) + 3 * Scale, min.Y + 2 * Scale), Color(Muted), (mark * step).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        }
        draw.AddRectFilled(new(X(clip.Length), min.Y), min + size, Color(new(0, 0, 0, 0.25f)));
        draw.PushClipRect(new(min.X, min.Y + ruler), min + size, true);
        for (var index = 0; index < rows.Length; index++)
        {
            var (track, times) = rows[index];
            var y = min.Y + ruler + index * row - _rigSheetScroll;
            if (y > min.Y + size.Y || y + row < min.Y + ruler) continue;
            if (index % 2 == 0) draw.AddRectFilled(new(min.X, y), new(min.X + size.X, y + row), Color(new(1, 1, 1, 0.03f)));
            var chosen = track.Name.Length > 0 && (track.Track is RigTrack.Sprite or RigTrack.Order ? track.Name == _rigPart : track.Name == _rigBone);
            draw.PushClipRect(new(min.X, y), new(left - 8 * Scale, y + row), true);
            draw.AddText(new(min.X + 6 * Scale, y + 1 * Scale), Color(chosen ? Accent : Vector4.One), track.Track == RigTrack.Event ? "Events" : $"{track.Name}  {track.Track.ToString().ToLowerInvariant()}");
            draw.PopClipRect();
            foreach (var at in times)
            {
                var center = new Vector2(X(at), y + row / 2);
                var selected = _rigKeys.Any(key => key.Row == track && MathF.Abs(key.Time - at) <= RigEditing.SameTime);
                var reach = (selected || over == (track, at) ? 5.5f : 4.5f) * Scale;
                draw.AddQuadFilled(center - new Vector2(reach, 0), center - new Vector2(0, reach), center + new Vector2(reach, 0), center + new Vector2(0, reach),
                    Color(selected ? Accent : track.Track == RigTrack.Event ? new(1, 0.78f, 0.3f, 1) : new(0.85f, 0.88f, 0.92f, 1)));
            }
        }
        draw.PopClipRect();
        draw.AddLine(new(X(_rigTime), min.Y), new(X(_rigTime), min.Y + size.Y), Color(Accent), 1.5f * Scale);
        draw.PopClipRect();
        if (over is { } tip && _rigKeyDrag is null && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip($"{Describe(clip, tip.Row, tip.Time)}\nDrag to move it, Delete to remove it.");

        static string Describe(RigClip2D clip, RigRow row, float time)
        {
            bool At(float each) => MathF.Abs(each - time) <= RigEditing.SameTime;
            var bone = clip.Bones.FirstOrDefault(track => track.Bone == row.Name);
            var part = clip.Parts.FirstOrDefault(track => track.Part == row.Name);
            return FormattableString.Invariant($"{time:0.###} s: ") + row.Track switch
            {
                RigTrack.Rotation => FormattableString.Invariant($"{bone?.Rotation.FirstOrDefault(key => At(key.Time)).Angle:0.#}°"),
                RigTrack.Position => FormattableString.Invariant($"{bone?.Position.FirstOrDefault(key => At(key.Time)).X:0.###}, {bone?.Position.FirstOrDefault(key => At(key.Time)).Y:0.###}"),
                RigTrack.Scale => FormattableString.Invariant($"{bone?.Scale.FirstOrDefault(key => At(key.Time)).X:0.###}, {bone?.Scale.FirstOrDefault(key => At(key.Time)).Y:0.###}"),
                RigTrack.Sprite => part?.Sprites.FirstOrDefault(key => At(key.Time)).Sprite ?? "nothing",
                RigTrack.Order => $"order {part?.Order.FirstOrDefault(key => At(key.Time)).Order}",
                _ => string.Join(", ", clip.Events.Where(marker => At(marker.Time)).Select(marker => marker.Name)),
            };
        }
    }

    private void DrawRigClipSettings()
    {
        EditorWidgets.Section(EditorIcon.Film, _rigClip ?? "Clip");
        if (_rigClip is not { } name || _rig!.FindClip(name) is not { } clip) return;
        var title = name;
        if (CommitText("Name", ref title) && title.Trim() is { Length: > 0 } typed && typed != name)
        {
            EditRig(rig => RigEditing.SetClip(rig, name, each => each with { Name = typed }));
            if (_rig!.FindClip(typed) is not null) _rigClip = typed;
            return;
        }
        var loop = clip.Loop;
        if (EditorWidgets.CheckProperty("Loop", ref loop)) EditRig(rig => RigEditing.SetClip(rig, name, each => each with { Loop = loop }));
        var duration = clip.Duration ?? clip.Length;
        if (EditorWidgets.DragFloat("Lasts at least (s)", ref duration, 0.01f, 0, 600)) EditRig(rig => RigEditing.SetClip(rig, name, each => each with { Duration = MathF.Max(0, duration) }), "duration");
        if (EditorWidgets.Action("Copy clip"))
        {
            var copied = RigEditing.FreeName(name, _rig!.Clips.Select(each => each.Name));
            EditRig(rig => RigEditing.AddClip(rig, copied, clip));
            ShowRigClip(copied);
            return;
        }
        ImGui.SameLine();
        if (EditorWidgets.Action("Remove clip", EditorTone.Danger))
        {
            EditRig(rig => rig with { Clips = [.. rig.Clips.Where(each => each.Name != name)] });
            _rigClip = null;
            _rigKeys.Clear();
            return;
        }
        var at = _rigTime;
        if (EditorWidgets.DragFloat("Time (s)", ref at, 0.01f, 0, 600)) ShowRigTime(at);
        var marker = "";
        if (CommitText("Add event", ref marker) && marker.Trim() is { Length: > 0 } called) EditRig(rig => RigEditing.AddEvent(rig, name, _rigTime, called));
        if (_rigBone is { } bone && _rig!.FindBone(bone) is not null) DrawRigBoneKeys(name, bone);
        if (_rigPart is { } part && _rig!.FindPart(part) is { } found) DrawRigPartKeys(name, found);
    }

    private void DrawRigBoneKeys(string clip, string bone)
    {
        EditorWidgets.Section(EditorIcon.Bone, bone);
        var values = RigEditing.Values(RigEditing.Pose(_rig!, clip, _rigTime, _rigMoved), RigEditing.BoneIndex(_rig!, bone));
        var (angle, position, scale) = (values.Angle, values.Position, values.Scale);
        if (EditorWidgets.DragFloat("Rotation (°)", ref angle, 0.5f)) Set(values with { Angle = angle }, RigTrack.Rotation);
        if (EditorWidgets.DragFloat2("Position", ref position, 0.005f)) Set(values with { Position = position }, RigTrack.Position);
        if (EditorWidgets.DragFloat2("Scale", ref scale, 0.01f)) Set(values with { Scale = scale }, RigTrack.Scale);
        if (EditorWidgets.Action("Key rotation")) KeyRigBones([bone], RigTrack.Rotation);
        ImGui.SameLine();
        if (EditorWidgets.Action("Key all")) KeyRigBones([bone], RigTrack.Rotation, RigTrack.Position, RigTrack.Scale);
        if (_rig!.FindClip(clip)?.Bones.FirstOrDefault(each => each.Bone == bone) is not { } track) return;
        var ease = track.Ease;
        if (EnumCombo("Between keys", ref ease)) EditRig(rig => RigEditing.SetClip(rig, clip, each => each with { Bones = [.. each.Bones.Select(own => own.Bone == bone ? own with { Ease = ease } : own)] }));

        void Set(BoneValues changed, RigTrack key)
        {
            // Loose values cover the clip, so they follow the field also while it keys.
            if (!_rigAutoKey || _rigMoved.ContainsKey(bone)) _rigMoved[bone] = changed;
            if (!_rigAutoKey) return;
            EditRig(rig => RigEditing.KeyBone(rig, clip, _rigTime, bone, changed, key), "key " + key);
            SettleRigBone(clip, bone);
        }
    }

    private void DrawRigPartKeys(string clip, RigPart2D part)
    {
        EditorWidgets.Section(EditorIcon.Layers, part.Name);
        var pose = RigEditing.Pose(_rig!, clip, _rigTime).Parts[RigEditing.PartIndex(_rig!, part.Name)];
        var sprite = pose.Swapped ? pose.Sprite : part.Sprite;
        if (sprite is "") sprite = null;
        if (NameCombo("Shows from now", "Nothing", ref sprite, SpritesOf(part))) EditRig(rig => RigEditing.KeySprite(rig, clip, _rigTime, part.Name, sprite));
        var order = pose.Ordered ? pose.Order : part.Order ?? RigEditing.PartIndex(_rig!, part.Name);
        if (EditorWidgets.DragInt("Order from now", ref order, 0.1f)) EditRig(rig => RigEditing.KeyOrder(rig, clip, _rigTime, part.Name, order), "order key");
    }
}
