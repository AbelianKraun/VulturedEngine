using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <summary>A row of numbered regions, the clip that "Add clip from a strip" makes.</summary>
    private (string Prefix, int First, int Count, float Rate) _strip = ("", 0, 4, 10);
    /// <summary>Plays the previewed clip with the same code as the game, on a node of no scene.</summary>
    private Node? _clipNode;
    private Texture? _clipTexture;
    private nint _clipImage;

    /// <summary>The Sprite animator fields that need the regions and clips of the sprite's texture. False leaves the field to the general code.</summary>
    private bool DrawSpriteAnimatorField(Node node, ComponentType type, string name, JsonObject settings)
    {
        if (name is not ("clips" or "clip")) return false;
        var sheet = SheetOnNode(node);
        var clips = settings["clips"].Deserialize<SpriteClip[]>(Workspace.Json) ?? [];
        if (name == "clip")
        {
            var start = settings[name]?.GetValue<string>();
            var names = clips.Concat(sheet?.Clips ?? []).Select(clip => clip.Name).Distinct();
            if (NameCombo(ComponentEditing.FieldLabel(type, name), "First clip", ref start, names)) settings[name] = start;
            return true;
        }
        var edited = DrawSpriteClips("Clips", clips, sheet);
        // A list that is not set reads as an empty one, so it is never written as null.
        if (edited != clips) settings[name] = JsonSerializer.SerializeToNode(edited, Workspace.Json);
        if (sheet is { Clips.Count: > 0 })
            ImGui.TextWrapped($"From the texture: {string.Join(", ", sheet.Clips.Select(clip => clip.Name))}. A clip here replaces one of the same name.");
        return true;
    }

    private SpriteSheet? SheetOnNode(Node node) => node.Runtime.Sprite is { } sprite ? SpriteTexture(sprite)?.Sprites : null;

    private Texture? SpriteTexture(Sprite sprite) => sprite.Texture ?? sprite.DrawnTexture
        ?? (sprite.Settings.Texture is { Length: > 0 } key ? _editScene.ResolveSceneTexture?.Invoke(key, false) : null);

    /// <summary>The clips of a component or of an image's import settings. Returns <paramref name="clips"/> itself when nothing changed.</summary>
    private SpriteClip[] DrawSpriteClips(string title, SpriteClip[] clips, SpriteSheet? sheet)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.Film, $"{title} ({clips.Length})###clips")) return clips;
        var next = clips;
        var regions = sheet?.Regions.Select(region => region.Name).ToArray() ?? [];
        for (var index = 0; index < clips.Length; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(EditorIcon.Film, $"{clips[index].Name} ({clips[index].Frames.Length})###clip"))
            {
                var clip = DrawSpriteClip(clips[index], clips, regions);
                if (clip != clips[index]) next = [.. clips[..index], clip, .. clips[(index + 1)..]];
                if (EditorWidgets.Action("Remove clip", EditorTone.Danger)) next = [.. clips[..index], .. clips[(index + 1)..]];
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (regions.Length == 0) ImGui.TextWrapped("Give the sprite a texture cut into regions, in its import settings or with an atlas, to choose frames from.");
        else
        {
            if (EditorWidgets.Action("Add clip"))
                next = [.. clips, new() { Name = Unused("Clip", clips.Select(clip => clip.Name)), Frames = [new() { Region = regions[0] }] }];
            if (EditorWidgets.TreeSection(EditorIcon.Film, "Add clip from a strip###strip"))
            {
                if (DrawStrip(regions) is { } frames)
                    next = [.. clips, SpriteClip.Create(Unused(_strip.Prefix.Split('/')[^1].Trim('_', '-', ' ') is { Length: > 0 } word ? word : "Clip",
                        clips.Select(clip => clip.Name)), frames, _strip.Rate)];
                ImGui.TreePop();
            }
        }
        ImGui.TreePop();
        return next;
    }

    /// <summary>The regions of the strip once the user adds it.</summary>
    private string[]? DrawStrip(string[] regions)
    {
        var prefixes = regions.Select(name => name.TrimEnd([.. "0123456789"])).Distinct().ToArray();
        string? prefix = prefixes.Contains(_strip.Prefix) ? _strip.Prefix : prefixes[0];
        if (prefixes.Length > 1) NameCombo("Regions", null, ref prefix, prefixes);
        var first = Whole("First number", _strip.First, 0, 1 << 20);
        var count = Whole("Frames", _strip.Count, 1, SpriteClip.MaxFrames);
        var rate = _strip.Rate;
        EditorWidgets.DragFloat("Frames per second", ref rate, 0.1f, 0.1f, 1000);
        _strip = (prefix!, first, count, Math.Clamp(rate, 0.1f, 1000));
        var known = regions.ToHashSet();
        // Cells that the grid left out as empty are not frames.
        var frames = Enumerable.Range(first, count).Select(number => FormattableString.Invariant($"{prefix}{number}")).Where(known.Contains).ToArray();
        ImGui.BeginDisabled(frames.Length == 0);
        var add = EditorWidgets.Action($"Add {frames.Length} frames");
        ImGui.EndDisabled();
        return add ? frames : null;
    }

    private SpriteClip DrawSpriteClip(SpriteClip clip, SpriteClip[] clips, string[] regions)
    {
        var edited = clip;
        var name = clip.Name;
        if (CommitText("Name", ref name) && !string.IsNullOrWhiteSpace(name) && clips.All(other => other.Name != name)) edited = edited with { Name = name };
        var loop = clip.Loop;
        if (EnumCombo("Loop mode", ref loop)) edited = edited with { Loop = loop };
        var frames = clip.Frames;
        for (var index = 0; index < frames.Length; index++)
        {
            ImGui.PushID(index);
            var frame = frames[index];
            string? region = frame.Region;
            if (NameCombo($"Frame {index}", null, ref region, regions)) Write(index, [frame with { Region = region! }]);
            var duration = frame.Duration;
            if (EditorWidgets.DragFloat("Duration (s)", ref duration, 0.005f, 0.001f, 3600)) Write(index, [frame with { Duration = Math.Clamp(duration, 0.001f, 3600) }]);
            var marker = frame.Event ?? "";
            if (CommitText("Event", ref marker)) Write(index, [frame with { Event = string.IsNullOrWhiteSpace(marker) ? null : marker }]);
            if (EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move earlier", index > 0))
                edited = edited with { Frames = [.. frames[..(index - 1)], frame, frames[index - 1], .. frames[(index + 1)..]] };
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.ChevronDown, "Move later", index < frames.Length - 1))
                edited = edited with { Frames = [.. frames[..index], frames[index + 1], frame, .. frames[(index + 2)..]] };
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.Copy, "Repeat frame", frames.Length < SpriteClip.MaxFrames)) Write(index, [frame, frame with { Event = null }]);
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.Trash2, "Remove frame")) Write(index, []);
            ImGui.PopID();
        }
        if (regions.Length > 0 && frames.Length < SpriteClip.MaxFrames && EditorWidgets.Action("Add frame"))
        {
            // The region after the last frame's is the usual next one.
            var after = frames.Length == 0 ? 0 : (Array.IndexOf(regions, frames[^1].Region) + 1) % regions.Length;
            Write(frames.Length, [new() { Region = regions[after], Duration = frames.LastOrDefault()?.Duration ?? 0.1f }]);
        }
        return edited;

        void Write(int index, SpriteFrame[] replacement) => edited = edited with { Frames = [.. frames[..index], .. replacement, .. frames[Math.Min(frames.Length, index + 1)..]] };
    }

    /// <summary>Plays the clips of the selected node in the inspector. The scene is not touched.</summary>
    private void DrawSpritePreview(Node node)
    {
        if (_play is not null)
        {
            if (SceneEditing.Traverse(Scene.Root).FirstOrDefault(other => other.Id == node.Id)?.Runtime.SpriteAnimator is { Clip: { } current } live)
                ImGui.TextWrapped($"Playing {current}, frame {live.Frame}{(live.Finished ? ", finished" : live.Playing ? "" : ", held")}");
            return;
        }
        if (node.Runtime is not { Sprite: { } sprite, SpriteAnimator: { } animator } || SpriteTexture(sprite) is not { Sprites: { } sheet } texture) return;
        var clips = animator.Clips.ToArray();
        if (clips.Length == 0) return;
        _clipNode ??= new Node("Clip preview") { Components = new() { Sprite = new(), SpriteAnimator = new() { Play = false } } };
        var preview = _clipNode.Runtime.SpriteAnimator!;
        // Only the clips and the speed: the preview keeps the clip the user picked.
        if (!preview.Settings.Clips.SequenceEqual(clips)) preview.Settings = preview.Settings with { Clips = clips };
        preview.Speed = animator.Speed;
        var name = clips.Any(clip => clip.Name == preview.Clip) ? preview.Clip : animator.Settings.Clip ?? clips[0].Name;
        if (NameCombo("Preview", null, ref name, clips.Select(clip => clip.Name)) || preview.Clip != name)
        {
            preview.Play(name!, restart: true);
            preview.Stop();
        }
        if (Array.Find(clips, clip => clip.Name == name) is not { Frames.Length: > 0 } shown) return;
        if (EditorWidgets.Action(preview.Playing ? "Pause preview" : "Play preview"))
        {
            if (preview.Playing) preview.Stop();
            else if (preview.Finished || preview.Clip is null) preview.Play(name!, restart: true);
            else preview.Resume();
        }
        preview.Advance(Time.UnscaledDelta);
        var frame = Math.Min(preview.Frame, shown.Frames.Length - 1);
        if (shown.Frames.Length > 1 && EditorWidgets.SliderInt("Frame", ref frame, 0, shown.Frames.Length - 1))
        {
            preview.Stop();
            preview.Frame = frame;
        }
        if (shown.Frames[frame].Event is { Length: > 0 } marker) ImGui.TextWrapped($"Event: {marker}");
        if (sheet.Find(shown.Frames[frame].Region) is not { } region)
        {
            EditorWidgets.ErrorText($"The texture has no region '{shown.Frames[frame].Region}'.");
            return;
        }
        DrawRegion(texture, sheet, region, shown.Frames.Select(each => sheet.Find(each.Region)).OfType<SpriteRegion>().ToArray());
    }

    /// <summary>Draws one region at a whole multiple of its size when it fits, with its pivot where the pivots of <paramref name="all"/> meet.</summary>
    private void DrawRegion(Texture texture, SpriteSheet sheet, SpriteRegion region, SpriteRegion[] all)
    {
        if (texture.View.Handle == 0) return;
        if (_clipImage == 0) _clipImage = Ui.RegisterTexture(texture);
        else if (!ReferenceEquals(_clipTexture, texture)) Ui.ReplaceTexture(_clipImage, texture);
        _clipTexture = texture;
        // Room around the pivot for every frame, so the picture does not jump when their sizes differ.
        var (before, after) = (Vector2.Zero, Vector2.One);
        foreach (var each in all.Append(region))
        {
            before = Vector2.Max(before, Corner(each));
            after = Vector2.Max(after, new Vector2(each.Width, each.Height) - Corner(each));
        }
        var room = new Vector2(ImGui.GetContentRegionAvail().X, 160 * Scale);
        var fit = MathF.Min(room.X / (before.X + after.X), room.Y / (before.Y + after.Y));
        if (fit >= 1) fit = MathF.Floor(fit);
        var start = ImGui.GetCursorScreenPos();
        var size = (before + after) * fit;
        ImGui.Dummy(size);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + size, ImGui.GetColorU32(EditorPalette.Color(Palette.Canvas)));
        var min = start + (before - Corner(region)) * fit;
        var texel = Vector2.One / new Vector2(sheet.Width, sheet.Height);
        draw.AddImage(_clipImage, min, min + new Vector2(region.Width, region.Height) * fit,
            new Vector2(region.X, region.Y) * texel, new Vector2(region.X + region.Width, region.Y + region.Height) * texel);

        static Vector2 Corner(SpriteRegion region) => new(region.Pivot.X * region.Width, (1 - region.Pivot.Y) * region.Height);
    }

    /// <summary>The level bounds and the dead zone of a 2D camera, at the depth of what it follows.</summary>
    private static void DrawCamera2D(Node node, Camera2DSettings settings)
    {
        var center = node.WorldMatrix.Translation;
        var depth = node.Runtime.Camera2D?.Target?.WorldMatrix.Translation.Z ?? 0;
        if (settings.Confine) Box(settings.BoundsMin, settings.BoundsMax, new(1, 0.75f, 0.25f, 1));
        if (settings.DeadZone != Vector2.Zero)
        {
            var middle = new Vector2(center.X, center.Y);
            Box(middle - settings.DeadZone / 2, middle + settings.DeadZone / 2, new(0.45f, 0.9f, 0.5f, 1));
        }

        void Box(Vector2 min, Vector2 max, Vector4 color)
        {
            ReadOnlySpan<Vector3> corners = [new(min, depth), new(max.X, min.Y, depth), new(max, depth), new(min.X, max.Y, depth)];
            for (var i = 0; i < corners.Length; i++) DebugDraw.Line(corners[i], corners[(i + 1) % corners.Length], color);
        }
    }
}
