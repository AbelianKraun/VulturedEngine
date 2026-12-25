using System.IO.Compression;

namespace Vultured;

/// <summary>What a session starts from, so that it can start the same way again.</summary>
internal sealed record SessionStart
{
    public string Game { get; init; } = "";
    public DateTimeOffset Created { get; init; }
    /// <summary>The system and processor, such as "Windows X64".</summary>
    public string Platform { get; init; } = "";
    public string Scene { get; init; } = "";
    public string[] Additive { get; init; } = [];
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>Pixels of the size and the pointer per unit of the interface. The desktop has them in units already.</summary>
    public float Scale { get; init; } = 1;
    public int Seed { get; init; }
    /// <summary><see cref="Time.FixedStep"/> of the host.</summary>
    public float? FixedStep { get; init; }
    /// <summary>Whether the game took the settings of the player. An automated run takes those of the project.</summary>
    public bool PlayerSettings { get; init; }
    /// <summary>The language of the system.</summary>
    public string? Language { get; init; }
    public string? Quality { get; init; }
    /// <summary>A save of everything in the scenes, for a session that did not begin with the game.</summary>
    public string? State { get; init; }
    public int CheckInterval { get; init; } = 1;
    /// <summary>The nodes the checksums cover with everything below them, or none for the whole scenes.</summary>
    public Guid[] Checked { get; init; } = [];

    public void Write(SessionBuffer to)
    {
        to.Text(Game);
        to.Text(Created.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        to.Text(Platform);
        to.Text(Scene);
        to.Number(Additive.Length);
        foreach (var name in Additive) to.Text(name);
        to.Number(Width);
        to.Number(Height);
        to.Float(Scale);
        to.Number(Seed);
        to.Flag(FixedStep is not null);
        if (FixedStep is { } step) to.Float(step);
        to.Flag(PlayerSettings);
        foreach (var text in new[] { Language, Quality, State })
        {
            to.Flag(text is not null);
            if (text is not null) to.Text(text);
        }
        to.Number(CheckInterval);
        to.Number(Checked.Length);
        foreach (var id in Checked) to.Raw(id.ToByteArray());
    }

    public static SessionStart Read(SessionCursor from)
    {
        string? Optional() => from.Flag() ? from.Text() : null;
        return new()
        {
            Game = from.Text(),
            Created = DateTimeOffset.ParseExact(from.Text(), "O", System.Globalization.CultureInfo.InvariantCulture),
            Platform = from.Text(),
            Scene = from.Text(),
            Additive = Many(from.Text),
            Width = from.Number(), Height = from.Number(), Scale = from.Float(), Seed = from.Number(),
            FixedStep = from.Flag() ? from.Float() : null,
            PlayerSettings = from.Flag(),
            Language = Optional(), Quality = Optional(), State = Optional(),
            CheckInterval = Math.Max(1, from.Number()),
            Checked = Many(() => new Guid(from.Raw(16))),
        };

        T[] Many<T>(Func<T> read)
        {
            var items = new List<T>();
            for (var count = from.Number(); count > 0; count--) items.Add(read());
            return [.. items];
        }
    }
}

/// <summary>A moment that <see cref="PlaySession.Mark"/> named.</summary>
public readonly record struct SessionMark(double Seconds, string Text);

/// <summary>
/// A recorded play session: how it started and everything the player did, with the length of every frame. It holds no picture
/// and no positions, apart from a few to compare with. <see cref="PlaySession.Replay"/> plays it.
/// </summary>
public sealed class SessionRecording
{
    /// <summary>The extension of a file with a session.</summary>
    public const string Extension = ".session";

    private const byte Format = 1;
    private static ReadOnlySpan<byte> Magic => "VSES"u8;

    private readonly byte[] _bytes;

    private SessionRecording(byte[] bytes)
    {
        _bytes = bytes;
        if (bytes.Length < 5 || !bytes.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException("This is not a session recording.");
        if (bytes[4] != Format) throw new InvalidDataException("Another version of Vultured wrote this session recording.");
        try
        {
            var file = new SessionCursor(bytes, 5);
            var packed = file.Raw(file.Number()).ToArray();
            Begin = file.At;
            using var unpacked = new MemoryStream();
            using (var inflate = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress)) inflate.CopyTo(unpacked);
            Start = SessionStart.Read(new(unpacked.ToArray(), 0));
        }
        catch (Exception error) when (error is EndOfStreamException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("The start of the session recording is damaged.", error);
        }

        (Width, Height) = (Start.Width, Start.Height);
        var marks = new List<SessionMark>();
        var seconds = 0.0;
        for (var cursor = Entries(); cursor.Next() is { } entry;)
            switch (entry)
            {
                case SessionRecord.Frame frame:
                    Frames++;
                    seconds += frame.Microseconds * 1e-6;
                    break;
                // Play in the editor lays out the panel of the game in its first frames.
                case SessionRecord.Size size when Frames <= 2: (Width, Height) = (size.Width, size.Height); break;
                case SessionRecord.Mark mark: marks.Add(new(seconds, mark.Text)); break;
                case SessionRecord.Saved saved: Saves.TryAdd(saved.Name, saved.Text); break;
                case SessionRecord.SavedNames names: SaveNames.TryAdd(names.Folder, names.Names); break;
                case SessionRecord.Failure failure: Failure = failure.Text; break;
                case SessionRecord.End: IsComplete = true; break;
            }
        Duration = seconds;
        Marks = marks;
    }

    internal SessionStart Start { get; }
    internal int Begin { get; }
    /// <summary>What the save files held when the game first read them.</summary>
    internal Dictionary<string, string?> Saves { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, string[]> SaveNames { get; } = new(StringComparer.Ordinal);
    internal SessionCursor Entries() => new(_bytes, Begin);

    /// <summary>The name of the game.</summary>
    public string Game => Start.Game;
    /// <summary>When the recording began.</summary>
    public DateTimeOffset Created => Start.Created;
    /// <summary>The active scene at the start.</summary>
    public string Scene => Start.Scene;
    /// <summary>The scenes loaded with it.</summary>
    public IReadOnlyList<string> Additive => Start.Additive;
    /// <summary>The size of the picture at the start.</summary>
    public int Width { get; private set; }
    public int Height { get; private set; }
    /// <summary>The seed of <see cref="AppServices.Random"/>.</summary>
    public int Seed => Start.Seed;
    /// <summary>The system it was recorded on. Physics may take another course on a different one.</summary>
    public string Platform => Start.Platform;
    /// <summary>Whether it began in the middle of a game, from a save of that moment.</summary>
    public bool HasState => Start.State is not null;
    /// <summary>Its length in real seconds.</summary>
    public double Duration { get; }
    public long Frames { get; private set; }
    /// <summary>False when the game crashed or was ended from outside, so that the file stops at the last frame that began.</summary>
    public bool IsComplete { get; private set; }
    /// <summary>The error of a script that ended the game, or null.</summary>
    public string? Failure { get; private set; }
    public IReadOnlyList<SessionMark> Marks { get; }
    /// <summary>Its size in bytes.</summary>
    public int Bytes => _bytes.Length;

    /// <summary>Writes the recording to <paramref name="stream"/>, as a file with the <see cref="Extension"/>.</summary>
    public void Save(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Write(_bytes);
    }

    /// <summary>Reads a recording. One that a crash cut off is good up to that point.</summary>
    /// <exception cref="InvalidDataException">It is not a recording, it is damaged, or another version of Vultured wrote it.</exception>
    public static SessionRecording Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return new(bytes.ToArray());
    }

    /// <summary>The start of a file.</summary>
    internal static byte[] WriteStart(SessionStart start)
    {
        var plain = new SessionBuffer();
        start.Write(plain);
        using var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(plain.Bytes);
        var file = new SessionBuffer();
        file.Raw(Magic);
        file.Byte(Format);
        file.Number((int)packed.Length);
        file.Raw(packed.GetBuffer().AsSpan(0, (int)packed.Length));
        return file.Bytes.ToArray();
    }
}
