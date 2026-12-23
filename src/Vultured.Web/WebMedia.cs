namespace Vultured.Web;

/// <summary>The scene's Audio source components, kept in step with their settings and visibility every frame.</summary>
internal sealed class WebMedia(AudioDevice audio, Func<string, SoundBuffer> sound) : IDisposable
{
    private readonly Dictionary<Node, (AudioSourceSettings Settings, AudioSource Source)> _sources = [];
    private readonly HashSet<Node> _seen = [];

    internal void Update(Scene scene)
    {
        _seen.Clear();
        foreach (var node in WebPhysics.Nodes(scene.Root))
        {
            _seen.Add(node);
            if (node.Components?.Audio is { Clip: { Length: > 0 } key } settings)
            {
                if (!_sources.TryGetValue(node, out var entry) || entry.Settings != settings)
                {
                    entry.Source?.Dispose();
                    var created = new AudioSource(audio, sound(key))
                    {
                        Loop = settings.Loop, Pitch = settings.Pitch, ReferenceDistance = settings.ReferenceDistance,
                        MaxDistance = settings.MaxDistance, RolloffFactor = settings.Rolloff,
                    };
                    _sources[node] = entry = (settings, created);
                    Place(entry.Source);
                    created.Play();
                }
                else Place(entry.Source);

                void Place(AudioSource source)
                {
                    source.Gain = Visible(node) ? settings.Gain : 0;
                    source.Position = settings.Spatial ? node.WorldMatrix.Translation : null;
                }
            }
            else if (_sources.Remove(node, out var removed)) removed.Source.Dispose();
        }

        foreach (var node in _sources.Keys.Where(node => !_seen.Contains(node)).ToArray())
            if (_sources.Remove(node, out var removed)) removed.Source.Dispose();
    }

    /// <summary>Stops the sound of a node that left the scene, so a pooled node that returns at once starts it again.</summary>
    internal void Forget(Node node)
    {
        if (_sources.Remove(node, out var removed)) removed.Source.Dispose();
    }

    private static bool Visible(Node node)
    {
        for (var current = node; current is not null; current = current.Parent)
            if (!current.Visible) return false;
        return true;
    }

    public void Dispose()
    {
        foreach (var (_, source) in _sources.Values) source.Dispose();
        _sources.Clear();
    }
}
