namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>
    /// Records the play session and plays it again exactly: <c>App.Session.Record()</c>, <c>App.Session.Stop()</c>,
    /// <c>App.Session.Replay(recording)</c>. The scenes of a game share it, and it outlives them.
    /// </summary>
#if VULTURED_BROWSER
    public PlaySession Session { get; internal set; } = new();
#else
    public PlaySession Session { get => _application?.Session ?? field; internal set; } = new();
#endif

    /// <summary>
    /// Random numbers that a replay of the session draws again. A <see cref="System.Random"/> without a seed gives others
    /// each time.
    /// </summary>
    public Random Random => Session.Random;

    internal Node SceneRoot => _scene.Root;
    internal IEnumerable<Behaviour> RunningScripts => _scripts() is { } session ? session.Running : [];

    /// <summary>Reads a <c>.session</c> file of the project, to play with <see cref="PlaySession.Replay"/>. Name it in a string literal of the script, so that an export packs it.</summary>
    /// <exception cref="InvalidDataException">It is not a session recording, or it is damaged.</exception>
    public SessionRecording LoadSession(string assetPath)
    {
        using var stream = OpenAsset(assetPath);
        return SessionRecording.Load(stream);
    }

#if VULTURED_BROWSER
    /// <summary>Offers a recording to the player as a download called like <paramref name="assetPath"/>, since the browser has no project folder.</summary>
    public string SaveSession(SessionRecording recording, string assetPath)
    {
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(assetPath);
        if (!assetPath.EndsWith(SessionRecording.Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Expected a {SessionRecording.Extension} path, not '{assetPath}'.", nameof(assetPath));
        using var bytes = new MemoryStream();
        recording.Save(bytes);
        var download = GltfExport.Download ?? throw new PlatformNotSupportedException("This page cannot download files.");
        download(assetPath[(assetPath.LastIndexOf('/') + 1)..], bytes.ToArray());
        return assetPath;
    }
#else
    /// <summary>Writes a recording to <c>Assets/</c><paramref name="assetPath"/> as a <c>.session</c> file, replacing any file there, and returns the key that <see cref="LoadSession"/> reads.</summary>
    public string SaveSession(SessionRecording recording, string assetPath)
    {
        ArgumentNullException.ThrowIfNull(recording);
        var (key, file) = NewAsset(assetPath, SessionRecording.Extension);
        using var stream = File.Create(file);
        recording.Save(stream);
        return key;
    }
#endif
}
