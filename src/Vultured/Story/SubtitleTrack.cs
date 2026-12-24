using System.Globalization;
using System.Text.RegularExpressions;

namespace Vultured;

/// <summary>A text shown from <paramref name="Start"/> to <paramref name="End"/>, in seconds of the sound it belongs to.</summary>
public sealed record SubtitleCue(double Start, double End, string Text)
{
    /// <summary>Who says it, when the file names them: <c>&lt;v Anna&gt;Hello</c>.</summary>
    public string? Speaker { get; init; }
}

/// <summary>The subtitles of a sound: a SubRip (.srt) or WebVTT (.vtt) file, or cues made by a script.</summary>
public sealed partial class SubtitleTrack
{
    public static readonly string[] Extensions = [".srt", ".vtt"];

    /// <param name="name">The first part of the keys of its texts in the translations.</param>
    public SubtitleTrack(string name, IEnumerable<SubtitleCue> cues)
    {
        Name = name;
        Cues = [.. cues.OrderBy(cue => cue.Start)];
    }

    public string Name { get; }
    /// <summary>By start time.</summary>
    public IReadOnlyList<SubtitleCue> Cues { get; }
    /// <summary>When the last cue ends.</summary>
    public double Duration => Cues.Count == 0 ? 0 : Cues.Max(cue => cue.End);

    /// <summary>The key of a cue's text in the translations: the track's name and the cue's number, from 1.</summary>
    public string KeyOf(int cue) => $"{Name}.{cue + 1}";

    /// <summary>The key of a speaker's name, such as <c>Audio/halt.speaker.Anna</c>.</summary>
    public string KeyOfSpeaker(string speaker) => $"{Name}.speaker.{speaker}";

    public static bool Is(string path) => Extensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    /// <exception cref="InvalidDataException">A time cannot be read, or the file has no cues; the message has the line.</exception>
    public static SubtitleTrack Parse(string text, string name = "subtitles")
    {
        var cues = new List<SubtitleCue>();
        var lines = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        for (var at = 0; at < lines.Length; at++)
        {
            if (!lines[at].Contains("-->", StringComparison.Ordinal)) continue;
            var parts = lines[at].Split("-->");
            // WebVTT puts layout settings after the end time.
            if (parts.Length != 2 || Seconds(parts[0].Trim()) is not { } start || Seconds(parts[1].Trim().Split(' ')[0]) is not { } end)
                throw new InvalidDataException($"{name}: line {at + 1} is not a pair of times like 00:00:01,000 --> 00:00:03,500.");
            if (end <= start) throw new InvalidDataException($"{name}: line {at + 1} ends before it starts.");
            var said = new List<string>();
            while (at + 1 < lines.Length && lines[at + 1].Trim().Length > 0) said.Add(lines[++at].Trim());
            var body = string.Join('\n', said);
            var voice = Voice().Match(body);
            body = Tag().Replace(body, "").Replace("&lt;", "<", StringComparison.Ordinal).Replace("&gt;", ">", StringComparison.Ordinal).Replace("&amp;", "&", StringComparison.Ordinal);
            if (body.Length > 0) cues.Add(new(start, end, body) { Speaker = voice.Success ? voice.Groups[1].Value.Trim() : null });
        }
        return cues.Count > 0 ? new(name, cues) : throw new InvalidDataException($"{name}: there are no subtitles in it.");
    }

    [GeneratedRegex(@"<v(?:\.[^\s>]*)?\s+([^>]+)>")]
    private static partial Regex Voice();

    [GeneratedRegex("</?[^>]+>")]
    private static partial Regex Tag();

    private static double? Seconds(string text)
    {
        var parts = text.Replace(',', '.').Split(':');
        if (parts.Length is < 2 or > 3) return null;
        var total = 0.0;
        foreach (var part in parts)
        {
            if (!double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return null;
            total = total * 60 + value;
        }
        return double.IsFinite(total) ? total : null;
    }
}
