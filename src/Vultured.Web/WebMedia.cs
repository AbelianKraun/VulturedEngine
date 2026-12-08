using System.Numerics;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

internal sealed partial class WebMedia(PackedAssets assets, AudioDevice audio, Func<string, SoundBuffer> sound, int sceneId) : IDisposable
{
    private readonly Dictionary<Node, (AudioSourceSettings Settings, AudioSource Source)> _sources = [];
    private readonly Dictionary<Node, VideoSettings> _videos = [];
    private readonly HashSet<Node> _seen = [];

    internal string VideoId(Node node) => _videos.ContainsKey(node) ? Id(node) : "";
    private string Id(Node node) => $"{sceneId}/{node.Id}";

    internal void Update(Scene scene)
    {
        _seen.Clear();
        foreach (var node in WebPhysics.Nodes(scene.Root))
        {
            _seen.Add(node);
            var id = Id(node);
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

            if (node.Components?.Video is { File: { Length: > 0 } file } video)
            {
                if (!_videos.TryGetValue(node, out var previous) || previous.File != file)
                {
                    using var stream = assets.Open(file);
                    using var bytes = new MemoryStream();
                    stream.CopyTo(bytes);
                    AddVideo(id, file, bytes.ToArray());
                }
                if (previous != video)
                {
                    SetVideo(id, video.Autoplay, video.Loop, video.Volume);
                    _videos[node] = video;
                }
            }
            else if (_videos.Remove(node)) RemoveVideo(id);
        }

        foreach (var node in _sources.Keys.Where(node => !_seen.Contains(node)).ToArray())
            if (_sources.Remove(node, out var removed)) removed.Source.Dispose();
        foreach (var node in _videos.Keys.Where(node => !_seen.Contains(node)).ToArray())
        {
            RemoveVideo(Id(node));
            _videos.Remove(node);
        }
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
        foreach (var node in _videos.Keys) RemoveVideo(Id(node));
        _sources.Clear();
        _videos.Clear();
    }

    [JSImport("addVideo", "vulturedWeb")]
    private static partial void AddVideo(string id, string file, byte[] bytes);
    [JSImport("setVideo", "vulturedWeb")]
    private static partial void SetVideo(string id, bool playing, bool loop, float volume);
    [JSImport("removeVideo", "vulturedWeb")]
    private static partial void RemoveVideo(string id);
}
