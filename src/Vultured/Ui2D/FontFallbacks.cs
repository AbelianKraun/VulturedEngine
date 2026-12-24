namespace Vultured;

/// <summary>
/// The fonts that draw the characters the main font does not have, as <c>App.Fonts</c>: first the ones a project or a script
/// adds, in order, then those of the operating system. The GUI, Canvas2D, World canvases and world text all use them. A
/// character none of them has shows as a question mark. The browser has no system fonts, so a game there brings its own.
/// </summary>
public sealed class FontFallbacks
{
    /// <summary>The list every font uses that is not given another.</summary>
    internal static FontFallbacks Shared { get; } = new();

    private readonly Lock _lock = new();
    private readonly List<(string Name, FontFace Face)> _added = [];
    private readonly Dictionary<string, FontFace?> _system = new(StringComparer.Ordinal);
    private readonly Dictionary<int, FontFace?> _found = [];
    private int _version;
    private bool _useSystem = true;

    /// <summary>Goes up on every change, so fonts forget which characters are missing.</summary>
    internal int Version => Volatile.Read(ref _version);

    /// <summary>The added fonts, in the order they are asked.</summary>
    public IReadOnlyList<string> Names { get { lock (_lock) return [.. _added.Select(font => font.Name)]; } }

    /// <summary>Whether the operating system's fonts come after the added ones. Turn it off to see on any computer what a player without them sees.</summary>
    public bool UseSystemFonts
    {
        get { lock (_lock) return _useSystem; }
        set
        {
            lock (_lock)
            {
                if (_useSystem == value) return;
                _useSystem = value;
                Changed();
            }
        }
    }

    /// <summary>Adds a TrueType or OpenType font (.ttf, .otf or .ttc) at the end, or replaces the one with that name in its place.</summary>
    /// <param name="name">A name of your choice, to remove it again. <c>App.AddFont</c> uses the asset's path.</param>
    /// <exception cref="InvalidDataException">The data is not a font the engine can draw.</exception>
    public void Add(string name, byte[] data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var face = new FontFace(data, name);
        lock (_lock)
        {
            var at = _added.FindIndex(font => font.Name == name);
            if (at >= 0) _added[at] = (name, face);
            else _added.Add((name, face));
            Changed();
        }
    }

    internal void Load(string key, Func<string, Stream> open)
    {
        using var input = open(key);
        using var data = new MemoryStream();
        input.CopyTo(data);
        Add(key, data.ToArray());
    }

    /// <summary>Takes the project's fonts for a session, or drops every added one at its end.</summary>
    internal void Start(IEnumerable<string>? fonts, Func<string, Stream>? open)
    {
        Clear();
        UseSystemFonts = true;
        foreach (var key in fonts ?? [])
        {
            try { Load(key, open!); }
            catch (Exception error) when (error is IOException or InvalidDataException or KeyNotFoundException) { Log.Error($"The font '{key}' is left out: {error.Message}"); }
        }
    }

    public bool Remove(string name)
    {
        lock (_lock)
        {
            if (_added.RemoveAll(font => font.Name == name) == 0) return false;
            Changed();
            return true;
        }
    }

    /// <summary>Removes every added font.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            if (_added.Count == 0) return;
            _added.Clear();
            Changed();
        }
    }

    /// <summary>The name of the font that draws the first character of <paramref name="text"/> when the main font does not have it, or null when none can.</summary>
    public string? Find(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        return Find(char.ConvertToUtf32(text, 0))?.Name;
    }

    internal FontFace? Find(int codePoint)
    {
        lock (_lock)
        {
            if (_found.TryGetValue(codePoint, out var known)) return known;
            FontFace? face = null;
            foreach (var (_, added) in _added)
                if (added.Glyph(codePoint) != 0)
                {
                    face = added;
                    break;
                }
#if !VULTURED_BROWSER
            if (face is null && _useSystem)
                // Each file is read when a character first gets as far as it, since some have many megabytes.
                foreach (var path in SystemFonts.Fallbacks())
                    if (System(path) is { } system && system.Glyph(codePoint) != 0)
                    {
                        face = system;
                        break;
                    }
#endif
            return _found[codePoint] = face;
        }
    }

    private void Changed()
    {
        _found.Clear();
        Interlocked.Increment(ref _version);
    }

#if !VULTURED_BROWSER
    private FontFace? System(string path)
    {
        if (_system.TryGetValue(path, out var face)) return face;
        try { face = FontFace.FromFile(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Warning($"The font {path} cannot be used: {error.Message}");
        }
        return _system[path] = face;
    }
#endif
}
