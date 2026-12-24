namespace Vultured;

/// <summary>
/// The Audio source components of a scene: one voice for each, which follows its node and its settings while the game
/// runs. A component that a script adds or removes starts or stops.
/// </summary>
internal sealed class SceneAudio(AudioDevice device, Func<string, SoundBuffer> sound, Func<string, AudioStream> stream) : IDisposable
{
    private sealed record Entry(AudioSource Source, AudioStream? Stream)
    {
        public AudioSourceSettings Settings { get; set; } = null!;

        public void Dispose()
        {
            Source.Dispose();
            Stream?.Dispose();
        }
    }

    private readonly Dictionary<Node, Entry> _entries = [];
    private readonly HashSet<Node> _seen = [];
    // Settings that failed, so that a missing clip is reported once and not every frame.
    private readonly Dictionary<Node, AudioSourceSettings> _failed = [];

    public int Count => _entries.Count;
    public AudioDevice Device => device;

    /// <summary>A clip in memory, shared with the components that play it.</summary>
    public SoundBuffer Load(string clip) => sound(clip);

    public AudioSource? Find(Node node) => _entries.GetValueOrDefault(node)?.Source;

    /// <summary>Starts the sound of <paramref name="node"/>, if it has an Audio source with a clip.</summary>
    public void Add(Node node)
    {
        if (node.Components?.Audio is not { Clip: { Length: > 0 } clip } settings) return;
        var streamed = settings.Streams ? stream(clip) : null;
        var entry = new Entry(streamed is null ? new(device, sound(clip)) : new(device, streamed), streamed);
        entry.Source.Owner = node;
        _entries[node] = entry;
        Configure(node, entry, settings);
        entry.Source.Play();
    }

    /// <summary>Stops the sound of a node that left the scene, so a pooled node that returns at once starts it again.</summary>
    public void Remove(Node node)
    {
        _failed.Remove(node);
        if (_entries.Remove(node, out var entry)) entry.Dispose();
    }

    public void Update(Scene scene)
    {
        _seen.Clear();
        Visit(scene.Root);
        // Removing from a dictionary while going through it is allowed.
        foreach (var node in _entries.Keys)
            if (!_seen.Contains(node)) Remove(node);
        foreach (var node in _failed.Keys)
            if (!_seen.Contains(node)) _failed.Remove(node);
    }

    private void Visit(Node node)
    {
        if (node.Components?.Audio is { Clip.Length: > 0 } settings)
        {
            _seen.Add(node);
            Follow(node, settings);
        }
        foreach (var child in node.Children) Visit(child);
    }

    private void Follow(Node node, AudioSourceSettings settings)
    {
        if (_entries.TryGetValue(node, out var entry))
        {
            if (!ReferenceEquals(entry.Settings, settings) && (entry.Settings.Clip != settings.Clip || entry.Settings.Streams != settings.Streams)) Remove(node);
            else
            {
                if (ReferenceEquals(entry.Settings, settings)) Place(node, entry.Source, settings);
                else
                    try { Configure(node, entry, settings); }
                    catch (ArgumentException error) { Report(node, error); }
                return;
            }
        }
        if (_failed.TryGetValue(node, out var failed) && ReferenceEquals(failed, settings)) return;
        try { Add(node); }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException or KeyNotFoundException or UnauthorizedAccessException)
        {
            _failed[node] = settings;
            Report(node, error);
        }
    }

    private static void Report(Node node, Exception error) =>
        Log.Write(LogLevel.Warning, $"Audio source on '{node.Name}': {error.Message}", new(LogTopic.Game, node));

    private static void Configure(Node node, Entry entry, AudioSourceSettings settings)
    {
        entry.Settings = settings;
        var source = entry.Source;
        source.Loop = settings.Loop;
        source.Pitch = settings.Pitch;
        source.ReferenceDistance = settings.ReferenceDistance;
        source.MaxDistance = settings.MaxDistance;
        source.RolloffFactor = settings.Rolloff;
        source.LowPass = settings.LowPass;
        source.Bus = settings.Bus;
        source.Occlusion = !settings.Occlusion ? null
            : new() { Volume = settings.OcclusionVolume, LowPass = settings.OcclusionLowPass, LayerMask = settings.OcclusionLayers };
        Place(node, source, settings);
    }

    private static void Place(Node node, AudioSource source, AudioSourceSettings settings)
    {
        source.Gain = node.VisibleInHierarchy ? settings.Gain : 0;
        source.Position = settings.Spatial ? node.WorldMatrix.Translation : null;
    }

    public void Dispose()
    {
        foreach (var entry in _entries.Values) entry.Dispose();
        _entries.Clear();
    }
}
