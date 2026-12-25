using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The preview of flipbook clips in the inspector, with a timeline to scrub and to set how long each frame stays.</summary>
internal sealed partial class EditorApp
{
    /// <summary>Applies an edit of a clip. The field and whether it changed go with the ImGui item just drawn.</summary>
    private delegate void EditClip(string field, bool changed, Func<SpriteClip> edited);

    /// <param name="PerPixel">Seconds per pixel, held through the drag so that the strip does not shrink under the pointer.</param>
    private sealed record ClipEdgeDrag(SpriteClip Clip, int Frame, float PerPixel)
    {
        public SpriteClip Edited { get; set; } = Clip;
    }

    private ClipEdgeDrag? _clipEdge;

    private TilePalette ClipImage => field ??= Own(new TilePalette(Device, Ui));

    /// <summary>Plays <paramref name="clips"/> and shows the timeline of one. <paramref name="edit"/> gives what writes a clip, or null for one that belongs elsewhere.</summary>
    private void DrawClipPlayer(SpriteClip[] clips, string? first, float speed, SpriteSheet sheet, nint image, Func<SpriteClip, EditClip?> edit)
    {
        _clipNode ??= new Node("Clip preview") { Components = new() { Sprite = new(), SpriteAnimator = new() { Play = false } } };
        var preview = _clipNode.Runtime.SpriteAnimator!;
        // Only the clips and the speed: the preview keeps the clip the user picked.
        if (!preview.Settings.Clips.SequenceEqual(clips)) preview.Settings = preview.Settings with { Clips = clips };
        preview.Speed = speed;
        var name = clips.Any(clip => clip.Name == preview.Clip) ? preview.Clip : first ?? clips[0].Name;
        if (NameCombo("Preview", null, ref name, clips.Select(clip => clip.Name)) || preview.Clip != name)
        {
            preview.Play(name!, restart: true);
            preview.Stop();
        }
        if (Array.Find(clips, clip => clip.Name == name) is not { Frames.Length: > 0 } shown) return;
        if (EditorWidgets.IconButton(preview.Playing ? EditorIcon.Pause : EditorIcon.Play, preview.Playing ? "Pause preview" : "Play preview"))
        {
            if (preview.Playing) preview.Stop();
            else if (preview.Finished || preview.Clip is null) preview.Play(name!, restart: true);
            else preview.Resume();
        }
        preview.Advance(Time.UnscaledDelta);
        var frame = Math.Min(preview.Frame, shown.Frames.Length - 1);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(FormattableString.Invariant($"Frame {frame} of {shown.Frames.Length}   {SpriteClipEditing.Start(shown, frame):0.###} / {SpriteClipEditing.Length(shown):0.###} s"));
        var write = edit(shown);
        if (DrawTimeline(shown, frame, sheet, image, write) is { } scrubbed)
        {
            preview.Stop();
            preview.Frame = frame = scrubbed;
        }
        var current = shown.Frames[frame];
        if (write is not null)
        {
            var duration = current.Duration;
            write("Frame duration", EditorWidgets.DragFloat("Frame duration (s)", ref duration, 0.005f, SpriteClipEditing.ShortestFrame, SpriteClipEditing.LongestFrame),
                () => SpriteClipEditing.With(shown, frame, current with { Duration = Math.Clamp(duration, SpriteClipEditing.ShortestFrame, SpriteClipEditing.LongestFrame) }));
            var marker = current.Event ?? "";
            write("Frame event", CommitText("Frame event", ref marker), () => SpriteClipEditing.With(shown, frame, current with { Event = string.IsNullOrWhiteSpace(marker) ? null : marker.Trim() }));
        }
        else if (current.Event is { Length: > 0 } marker) EditorWidgets.WrappedText($"Event: {marker}");
        if (sheet.Find(current.Region) is { } region) DrawRegion(image, sheet, region, shown.Frames.Select(each => sheet.Find(each.Region)).OfType<SpriteRegion>().ToArray());
        else EditorWidgets.ErrorText($"The texture has no region '{current.Region}'.");
    }

    /// <summary>The frames side by side, each as wide as it lasts. Returns the frame that a press on the strip shows.</summary>
    private int? DrawTimeline(SpriteClip clip, int frame, SpriteSheet sheet, nint image, EditClip? edit)
    {
        var size = new Vector2(MathF.Max(40 * Scale, ImGui.GetContentRegionAvail().X), 46 * Scale);
        var min = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##timeline", size);
        var (hovered, active, pointer) = (ImGui.IsItemHovered(), ImGui.IsItemActive(), ImGui.GetMousePos().X - min.X);
        if (_clipEdge is not null && (!active || _clipEdge.Clip.Name != clip.Name))
        {
            var done = _clipEdge;
            _clipEdge = null;
            if (done.Clip.Name == clip.Name) edit?.Invoke("Frame duration", done.Edited != done.Clip, () => done.Edited);
        }
        var shown = _clipEdge?.Edited ?? clip;
        var perPixel = _clipEdge?.PerPixel ?? SpriteClipEditing.Length(clip) / size.X;

        int? edge = null;
        if (edit is not null && _clipEdge is null && hovered)
            for (var index = 0; index < clip.Frames.Length; index++)
                if (MathF.Abs(SpriteClipEditing.Start(clip, index + 1) / perPixel - pointer) <= 4 * Scale) edge = index;
        if (edge is not null || _clipEdge is not null) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
        if (edge is { } grabbed && ImGui.IsItemActivated()) _clipEdge = new(clip, grabbed, perPixel);
        if (_clipEdge is { } drag) shown = drag.Edited = SpriteClipEditing.DragEdge(drag.Clip, drag.Frame, pointer * perPixel);
        int? scrubbed = active && _clipEdge is null ? FrameAt(pointer * perPixel) : _clipEdge?.Frame;

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(min, min + size, true);
        draw.AddRectFilled(min, min + size, ImGui.GetColorU32(EditorPalette.Color(Palette.Canvas)));
        var texel = Vector2.One / new Vector2(sheet.Width, sheet.Height);
        var start = 0f;
        for (var index = 0; index < shown.Frames.Length; index++)
        {
            var each = shown.Frames[index];
            var (left, right) = (min.X + start / perPixel, min.X + (start + each.Duration) / perPixel);
            start += each.Duration;
            if (index == (scrubbed ?? frame)) draw.AddRectFilled(new(left, min.Y), new(right, min.Y + size.Y), Color(Accent with { W = 0.35f }));
            if (image != 0 && sheet.Find(each.Region) is { } region && right - left > 6 * Scale)
            {
                var room = new Vector2(right - left - 4 * Scale, size.Y - 12 * Scale);
                var fit = MathF.Min(room.X / region.Width, room.Y / region.Height);
                var half = new Vector2(region.Width, region.Height) * fit / 2;
                var center = new Vector2((left + right) / 2, min.Y + size.Y / 2 + 3 * Scale);
                draw.AddImage(image, center - half, center + half, new Vector2(region.X, region.Y) * texel, new Vector2(region.X + region.Width, region.Y + region.Height) * texel);
            }
            draw.AddLine(new(right, min.Y), new(right, min.Y + size.Y), Color(edge == index || _clipEdge?.Frame == index ? Vector4.One : new(1, 1, 1, 0.25f)), Scale);
            if (each.Event is not null)
                draw.AddTriangleFilled(new(left + Scale, min.Y), new(left + 9 * Scale, min.Y), new(left + 5 * Scale, min.Y + 7 * Scale), Color(new(1, 0.78f, 0.3f, 1)));
        }
        draw.PopClipRect();
        if (hovered && !active && FrameAt(pointer * perPixel) is var over && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip(FormattableString.Invariant($"{over}. {clip.Frames[over].Region}, {clip.Frames[over].Duration:0.###} s{(clip.Frames[over].Event is { } marker ? $"\nEvent: {marker}" : "")}")
                + (edit is null ? "" : "\nDrag its right edge to change how long it stays."));
        else if (_clipEdge is { } held) EditorWidgets.SetTooltip(FormattableString.Invariant($"{held.Edited.Frames[held.Frame].Duration:0.###} s"));
        return scrubbed;

        int FrameAt(float time)
        {
            for (var index = 0; index < clip.Frames.Length - 1; index++)
                if ((time -= clip.Frames[index].Duration) < 0) return index;
            return clip.Frames.Length - 1;
        }
    }

    /// <summary>The clips in the import draft of an image, on its regions as they were last saved.</summary>
    private SpriteClip[] DrawImportPreview(string key, SpriteClip[] clips)
    {
        if (clips.Length == 0 || !ClipImage.Show(key, _assets) || ClipImage.Sheet is not { } sheet) return clips;
        var result = clips;
        DrawClipPlayer(clips, null, 1, sheet, ClipImage.Image, _ => (_, changed, edited) =>
        {
            if (changed) result = SpriteClipEditing.Replace(result, edited());
        });
        return result;
    }
}
