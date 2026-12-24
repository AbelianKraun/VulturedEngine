using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>A subtitle on the screen. It goes by itself after its time, or with <see cref="Hide"/>.</summary>
public sealed class Subtitle
{
    private readonly (string Key, string Text)? _text, _speaker;
    private string _said = "", _named = "";

    /// <param name="text">The text, or the key it has in the translations and the one written in the project.</param>
    internal Subtitle((string? Key, string Text) text, (string? Key, string Text) speaker, Vector3 color)
    {
        (Text, Speaker, Color) = (text.Text, speaker.Text, color);
        if (text.Key is { } key) _text = (key, text.Text);
        if (speaker is { Key: { } name, Text.Length: > 0 }) _speaker = (name, speaker.Text);
    }

    /// <summary>Takes the texts from the translations, except those that a script changed since.</summary>
    internal void Translate(Func<string, string, string> say)
    {
        if (_text is { } text && (_said.Length == 0 || _said == Text)) Text = _said = say(text.Key, text.Text);
        if (_speaker is { } speaker && (_named.Length == 0 || _named == Speaker)) Speaker = _named = say(speaker.Key, speaker.Text);
    }

    public string Text { get; set; }
    /// <summary>The name shown before the text, or "".</summary>
    public string Speaker { get; set; }
    /// <summary>The speaker's colour, sRGB 0..1.</summary>
    public Vector3 Color { get; set; }
    /// <summary>Shows it also to a player who turned subtitles off, for a text that nobody speaks aloud.</summary>
    public bool Always { get; set; }
    internal double Left { get; set; }
    public bool IsOver => !(Left > 0);

    public void Hide() => Left = 0;
}

/// <summary>A track going on, with or without a sound.</summary>
public sealed class SubtitlePlayback
{
    private readonly Subtitles _owner;
    private readonly Subtitle?[] _shown;
    private bool _over;

    internal SubtitlePlayback(Subtitles owner, SubtitleTrack track) => (_owner, Track, _shown) = (owner, track, new Subtitle?[track.Cues.Count]);

    public SubtitleTrack Track { get; }
    /// <summary>Seconds since the sound began. Set it to follow a sound of your own that jumps.</summary>
    public double Time { get; set; }
    /// <summary>The name and colour for the cues that name nobody.</summary>
    public string Speaker { get; init; } = "";
    public Vector3 Color { get; init; } = Vector3.One;
    public bool IsOver => _over;
    /// <summary>Hides the cues without stopping their clock, such as while the speaker is far away.</summary>
    public bool Muted { get; set; }

    internal StoryVoice? Voice { get; init; }
    /// <summary>Someone else moves <see cref="Time"/> and ends it.</summary>
    internal bool Driven { get; init; }

    public void Stop()
    {
        if (_over) return;
        _over = true;
        Voice?.Dispose();
        foreach (var subtitle in _shown) subtitle?.Hide();
    }

    internal void Update(float seconds)
    {
        if (_over) return;
        Voice?.Update(seconds);
        if (Voice is not null) Time = Voice.Elapsed;
        else if (!Driven) Time += seconds;
        for (var index = 0; index < _shown.Length; index++)
        {
            var cue = Track.Cues[index];
            var due = !Muted && Time >= cue.Start && Time < cue.End;
            if (due == (_shown[index] is { IsOver: false })) continue;
            _shown[index]?.Hide();
            _shown[index] = due ? _owner.Show((Track.KeyOf(index), cue.Text), (Track.KeyOfSpeaker(cue.Speaker ?? Speaker), cue.Speaker ?? Speaker), Color, float.PositiveInfinity) : null;
        }
        if (Voice?.IsFinished ?? !Driven && Time >= Track.Duration) Stop();
    }
}

/// <summary>
/// The subtitles of a scene, as <c>App.Subtitles</c>: single ones, tracks from .srt and .vtt files, and sounds played
/// together with their track. The player turns them on and off and sets their size, background and names in the settings
/// menu, or a script does through <c>App.Options</c>.
/// </summary>
public sealed class Subtitles
{
    /// <summary>The most on the screen at once; the oldest goes when there is one more.</summary>
    public const int MostAtOnce = 3;

    private readonly SceneStory _story;
    private readonly List<Subtitle> _shown = [];
    private readonly List<SubtitlePlayback> _playing = [];
    private readonly Dictionary<string, SubtitleTrack> _tracks = new(StringComparer.Ordinal);

    internal Subtitles(SceneStory story) => _story = story;

    /// <summary>What is on the screen, oldest first. Whether the player has turned subtitles off does not change it.</summary>
    public IReadOnlyList<Subtitle> Shown => _shown;

    /// <summary>The font size before the player's options, in logical units.</summary>
    public float FontSize { get; set; } = 20;
    /// <summary>The widest a subtitle gets, in logical units.</summary>
    public float MaxWidth { get; set; } = 820;
    /// <summary>Logical units between the last subtitle and the bottom of the screen, or the dialogue box.</summary>
    public float BottomMargin { get; set; } = 40;

    /// <summary>Seconds it takes to read a text: 15 characters a second, and never less than a second and a half.</summary>
    public static float ReadingTime(string text) => MathF.Max(1.5f, 0.6f + text.Length / 15f);

    /// <summary>Shows a subtitle.</summary>
    /// <param name="seconds">Zero shows it as long as it takes to read. Infinity shows it until <see cref="Subtitle.Hide"/>.</param>
    /// <param name="color">The speaker's colour, sRGB 0..1; null is white.</param>
    /// <param name="key">The text's key in the translations, and that of the speaker with <c>.speaker</c> after it; null shows both as they are.</param>
    public Subtitle Show(string text, float seconds = 0, string? speaker = null, Vector3? color = null, string? key = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!(seconds >= 0)) throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "The time must be zero or positive.");
        return Show((key, text), (key is null ? null : key + ".speaker", speaker ?? ""), color ?? Vector3.One, seconds);
    }

    internal Subtitle Show((string? Key, string Text) text, (string? Key, string Text) speaker, Vector3 color, float seconds)
    {
        var subtitle = new Subtitle(text, speaker, color);
        subtitle.Translate(_story.Dialogue.Say);
        subtitle.Left = seconds == 0 ? ReadingTime(subtitle.Text) : seconds;
        _shown.RemoveAll(static old => old.IsOver);
        if (_shown.Count == MostAtOnce) _shown.RemoveAt(0);
        _shown.Add(subtitle);
        return subtitle;
    }

    /// <summary>The track of an .srt or .vtt file under Assets.</summary>
    /// <exception cref="InvalidDataException">The file is not a subtitle file.</exception>
    /// <exception cref="IOException">There is no such file.</exception>
    public SubtitleTrack Load(string track)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(track);
        if (_tracks.TryGetValue(track, out var known)) return known;
        using var reader = new StreamReader(_story.App.OpenAsset(track));
        return _tracks[track] = SubtitleTrack.Parse(reader.ReadToEnd(), track.Contains('.') ? track[..track.LastIndexOf('.')] : track);
    }

    /// <summary>Shows a track from its beginning, on a clock of real seconds. Set <see cref="SubtitlePlayback.Time"/> to keep it with a sound of your own.</summary>
    public SubtitlePlayback Play(SubtitleTrack track, string? speaker = null, Vector3? color = null)
    {
        ArgumentNullException.ThrowIfNull(track);
        return Add(new(this, track) { Speaker = speaker ?? "", Color = color ?? Vector3.One });
    }

    /// <summary>
    /// Plays a sound file with its subtitles, by default from the .srt or .vtt file of the same name beside it. A sound that
    /// cannot be played is reported, and its subtitles show all the same.
    /// </summary>
    /// <param name="at">The node the sound comes from; null plays it in the listener's ears.</param>
    /// <exception cref="IOException">There is no such track.</exception>
    public SubtitlePlayback PlayClip(string audio, string? track = null, Node? at = null, string bus = AudioMixer.VoiceBus, string? speaker = null, Vector3? color = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(audio);
        var subtitles = Load(track ?? TrackOf(audio) ?? throw new FileNotFoundException($"There is no .srt or .vtt file beside '{audio}'."));
        return Add(new(this, subtitles) { Speaker = speaker ?? "", Color = color ?? Vector3.One, Voice = StoryVoice.Play(_story.App, audio, at, bus) });
    }

    private string? TrackOf(string audio)
    {
        foreach (var extension in SubtitleTrack.Extensions)
        {
            var beside = Path.ChangeExtension(audio, extension);
            if (_tracks.ContainsKey(beside)) return beside;
            try
            {
                using var _ = _story.App.OpenAsset(beside);
                return beside;
            }
            catch (Exception error) when (error is IOException or KeyNotFoundException or UnauthorizedAccessException) { }
        }
        return null;
    }

    internal SubtitlePlayback Add(SubtitlePlayback playback)
    {
        _playing.Add(playback);
        return playback;
    }

    /// <summary>Stops the tracks and takes every subtitle away.</summary>
    public void Clear()
    {
        foreach (var playback in _playing.ToArray()) playback.Stop();
        foreach (var subtitle in _shown) subtitle.Hide();
        Remove();
    }

    /// <summary>The language changed.</summary>
    internal void Refresh()
    {
        foreach (var subtitle in _shown) subtitle.Translate(_story.Dialogue.Say);
    }

    internal void Update(float seconds)
    {
        foreach (var subtitle in _shown) subtitle.Left -= seconds;
        foreach (var playback in _playing.ToArray()) playback.Update(seconds);
        Remove();
    }

    private void Remove()
    {
        _playing.RemoveAll(static playback => playback.IsOver);
        _shown.RemoveAll(static subtitle => subtitle.IsOver);
    }
}

/// <summary>Draws the subtitles at the bottom of the screen, above the dialogue box.</summary>
internal sealed class SubtitleView(SceneStory story) : Widget
{
    private readonly Dictionary<Subtitle, WrappedText> _lines = [];

    protected override Vector2 MeasureCore(Gui gui, Vector2 available) => Vector2.Zero;

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        var (subtitles, options) = (story.Subtitles, story.App.Options);
        foreach (var gone in _lines.Keys)
            if (!subtitles.Shown.Contains(gone)) _lines.Remove(gone);
        // The layer may have come since the last layout, so its own bounds do not count.
        var area = new Rect(0, 0, gui.ScreenSize.X, gui.ScreenSize.Y).Deflate(gui.SafeArea);
        var size = subtitles.FontSize * gui.TextScale * options.SubtitleSize;
        var height = gui.LineHeight(size);
        var padding = new Vector2(size * 0.5f, size * 0.2f);
        var room = MathF.Max(1, MathF.Min(subtitles.MaxWidth * MathF.Max(1, options.SubtitleSize), area.Width - 32) - padding.X * 2);
        var box = story.Dialogue.Box is { Visible: true, VerticalAlign: Align.End } open ? open.Bounds.Y : area.Bottom;
        var bottom = MathF.Min(box, area.Bottom - gui.ScreenSize.Y * story.Bars) - subtitles.BottomMargin * (box < area.Bottom ? 0.4f : 1);
        for (var index = subtitles.Shown.Count - 1; index >= 0; index--)
        {
            var subtitle = subtitles.Shown[index];
            if (subtitle.Text.Length == 0 || !options.Subtitles && !subtitle.Always) continue;
            if (!_lines.TryGetValue(subtitle, out var lines)) _lines[subtitle] = lines = new();
            var name = options.SubtitleNames && subtitle.Speaker.Length > 0 ? $"{subtitle.Speaker}: " : "";
            lines.Wrap(gui, name + subtitle.Text, size, room);
            var color = new Vector4(subtitle.Color, 1);
            var top = bottom - height * lines.Lines.Count - padding.Y * 2;
            var widest = lines.Lines.Max(line => line.Width) + padding.X * 2;
            if (options.SubtitleBackground > 0)
                gui.DrawBox(canvas, new(area.Center.X - widest / 2, top, widest, bottom - top), new(0, 0, 0, options.SubtitleBackground), default, size * 0.25f);
            var y = top + padding.Y;
            foreach (var (text, start, width) in lines.Lines)
            {
                var x = area.Center.X - width / 2;
                if (name.Length > 0 && start == 0 && text.Length > name.Length)
                {
                    var said = text[name.Length..];
                    var after = width - gui.MeasureText(said, size).X;
                    var named = text[..(name.Length - 1)];
                    // A line written from right to left begins with the name at the right.
                    Print(named, lines.RightToLeft ? x + width - gui.MeasureText(named, size).X : x, y, color);
                    Print(said, lines.RightToLeft ? x : x + after, y, Vector4.One);
                }
                // Without a name before it the text itself has the speaker's colour.
                else Print(text, x, y, name.Length > 0 ? Vector4.One : color);
                y += height;
            }
            bottom = top - size * 0.3f;
        }

        void Print(string text, float x, float y, Vector4 color)
        {
            // Without a box behind it a shadow keeps the text readable.
            if (options.SubtitleBackground < 0.5f) canvas.DrawText(text, new Vector2(x, y) + new Vector2(MathF.Max(1, size / 16)), size, new(0, 0, 0, 0.9f));
            canvas.DrawText(text, new(x, y), size, color);
        }
    }
}
