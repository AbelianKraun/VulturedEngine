using System.Numerics;
using System.Text.Json;

namespace Vultured;

/// <summary>
/// Reads the JSON that Aseprite writes beside an exported sprite sheet, as a hash or an array of frames. Each frame
/// becomes a region and each tag a clip with its direction, repeat count and frame durations. The user data of a cel
/// names an event of its frame.
/// </summary>
public static class AsepriteSheet
{
    /// <param name="pivot">Pivot of the whole canvas, from (0, 0) at the bottom left; the centre without it. Trimmed frames keep it in place.</param>
    /// <exception cref="InvalidDataException">The text is not an Aseprite sheet, or the sheet uses rotated frames.</exception>
    public static SpriteSheet Parse(string json, Vector2? pivot = null)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var meta = root.GetProperty("meta");
            var size = meta.GetProperty("size");
            var frames = root.GetProperty("frames") is { ValueKind: JsonValueKind.Array } list
                ? list.EnumerateArray().Select(frame => ReadFrame(frame.GetProperty("filename").GetString()!, frame, pivot ?? new(0.5f))).ToArray()
                : [.. root.GetProperty("frames").EnumerateObject().Select(frame => ReadFrame(frame.Name, frame.Value, pivot ?? new(0.5f)))];
            if (frames.Length == 0) throw new InvalidDataException("The Aseprite sheet has no frames.");
            foreach (var (frame, name) in Events(meta))
                if (frame >= 0 && frame < frames.Length && frames[frame].Frame.Event is null)
                    frames[frame].Frame = frames[frame].Frame with { Event = name };
            return new(size.GetProperty("w").GetInt32(), size.GetProperty("h").GetInt32(), frames.Select(frame => frame.Region),
                Clips(meta, [.. frames.Select(frame => frame.Frame)]));
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new InvalidDataException($"Invalid Aseprite sheet: {error.Message}", error);
        }
    }

    private struct Entry
    {
        public SpriteRegion Region;
        public SpriteFrame Frame;
    }

    private static Entry ReadFrame(string file, JsonElement frame, Vector2 pivot)
    {
        var name = Path.GetExtension(file).ToLowerInvariant() is ".aseprite" or ".ase" or ".png" ? file[..file.LastIndexOf('.')] : file;
        if (frame.TryGetProperty("rotated", out var rotated) && rotated.ValueKind == JsonValueKind.True)
            throw new InvalidDataException($"Frame '{name}' is rotated. Export the sheet without rotation.");
        var (x, y, width, height) = Rect(frame.GetProperty("frame"));
        // A trimmed frame is a part of the canvas: its pivot moves so that every frame stays aligned.
        if (frame.TryGetProperty("spriteSourceSize", out var part) && frame.TryGetProperty("sourceSize", out var canvas))
        {
            var (left, top, _, _) = Rect(part);
            var (canvasWidth, canvasHeight) = (canvas.GetProperty("w").GetInt32(), canvas.GetProperty("h").GetInt32());
            pivot = new((pivot.X * canvasWidth - left) / width, (pivot.Y * canvasHeight - (canvasHeight - top - height)) / height);
        }
        var milliseconds = frame.TryGetProperty("duration", out var duration) ? duration.GetSingle() : 100;
        return new()
        {
            Region = new(name, x, y, width, height) { Pivot = pivot },
            Frame = new() { Region = name, Duration = Math.Clamp(milliseconds / 1000, 0.001f, 3600) },
        };
    }

    private static (int X, int Y, int Width, int Height) Rect(JsonElement rect) => (rect.GetProperty("x").GetInt32(), rect.GetProperty("y").GetInt32(),
        rect.GetProperty("w").GetInt32(), rect.GetProperty("h").GetInt32());

    private static IEnumerable<(int Frame, string Name)> Events(JsonElement meta)
    {
        if (!meta.TryGetProperty("layers", out var layers)) yield break;
        foreach (var layer in layers.EnumerateArray())
            if (layer.TryGetProperty("cels", out var cels))
                foreach (var cel in cels.EnumerateArray())
                    if (cel.TryGetProperty("data", out var data) && data.GetString()?.Trim() is { Length: > 0 } name)
                    {
                        // User data is free text: a note is not an event.
                        if (SpriteClip.IsName(name)) yield return (cel.GetProperty("frame").GetInt32(), name);
                        else Log.Warning($"An Aseprite cel of frame {cel.GetProperty("frame").GetInt32()} has user data that is no event name, up to 200 characters on one line. It raises no event.");
                    }
    }

    private static List<SpriteClip> Clips(JsonElement meta, SpriteFrame[] frames)
    {
        var clips = new List<SpriteClip>();
        if (meta.TryGetProperty("frameTags", out var tags))
            foreach (var tag in tags.EnumerateArray())
            {
                var (from, to) = (tag.GetProperty("from").GetInt32(), tag.GetProperty("to").GetInt32());
                var name = tag.GetProperty("name").GetString()!;
                if (clips.Any(clip => clip.Name == name))
                {
                    var number = 2;
                    while (clips.Any(clip => clip.Name == $"{name} {number}")) number++;
                    Log.Warning($"Two Aseprite tags are named '{name}'. The second one becomes the clip '{name} {number}'.");
                    name = $"{name} {number}";
                }
                if (from < 0 || to < from || to >= frames.Length) throw new InvalidDataException($"The tag '{name}' names frames the sheet does not have.");
                var span = frames[from..(to + 1)];
                var direction = tag.TryGetProperty("direction", out var way) ? way.GetString() : "forward";
                if (direction is "reverse" or "pingpong_reverse") Array.Reverse(span);
                var pingPong = direction is "pingpong" or "pingpong_reverse";
                var repeat = tag.TryGetProperty("repeat", out var times) ? times.ValueKind == JsonValueKind.Number ? times.GetInt32()
                    : int.Parse(times.GetString()!, System.Globalization.CultureInfo.InvariantCulture) : 0;
                clips.Add(repeat < 1 ? new() { Name = name, Frames = span, Loop = pingPong ? SpriteLoop.PingPong : SpriteLoop.Loop }
                    : new() { Name = name, Frames = Repeat(span, repeat, pingPong), Loop = SpriteLoop.Once });
            }
        if (clips.Count == 0) clips.Add(new() { Name = "Default", Frames = frames });
        return clips;
    }

    /// <summary>A clip that plays a fixed number of times, written out. Each way of a ping-pong counts as one, as in Aseprite.</summary>
    private static SpriteFrame[] Repeat(SpriteFrame[] span, int times, bool pingPong)
    {
        if ((long)span.Length * times > SpriteClip.MaxFrames) throw new InvalidDataException($"A tag repeats into more than {SpriteClip.MaxFrames} frames.");
        var frames = new List<SpriteFrame>();
        for (var turn = 0; turn < times; turn++)
        {
            var backward = pingPong && turn % 2 == 1;
            // The frame a ping-pong turns on shows once.
            for (var index = pingPong && turn > 0 && span.Length > 1 ? 1 : 0; index < span.Length; index++) frames.Add(span[backward ? span.Length - 1 - index : index]);
        }
        return [.. frames];
    }
}
