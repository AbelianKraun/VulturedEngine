using System.Numerics;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

internal sealed partial class WebMedia(PackedAssets assets, WebAudio audio, int sceneId) : IDisposable
{
    private readonly Dictionary<Node, AudioSourceSettings> _sources = [];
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
            if (node.Components?.Audio is { Clip: { Length: > 0 } key } source)
            {
                if (!_sources.TryGetValue(node, out var previous) || source != previous)
                {
                    audio.Prepare(key);
                    AddSource(id, key, source.Spatial, source.Loop, source.Gain, source.Pitch, source.ReferenceDistance,
                        source.MaxDistance, source.Rolloff);
                    _sources[node] = source;
                }
                var position = node.WorldMatrix.Translation;
                MoveSource(id, position.X, position.Y, position.Z);
            }
            else if (_sources.Remove(node)) RemoveSource(id);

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
        {
            RemoveSource(Id(node));
            _sources.Remove(node);
        }
        foreach (var node in _videos.Keys.Where(node => !_seen.Contains(node)).ToArray())
        {
            RemoveVideo(Id(node));
            _videos.Remove(node);
        }
    }

    internal static void Listen(Camera camera)
    {
        var p = camera.Position;
        var f = camera.Forward;
        var u = camera.Up;
        SetListener(p.X, p.Y, p.Z, f.X, f.Y, f.Z, u.X, u.Y, u.Z);
    }

    public void Dispose()
    {
        foreach (var node in _sources.Keys) RemoveSource(Id(node));
        foreach (var node in _videos.Keys) RemoveVideo(Id(node));
        _sources.Clear();
        _videos.Clear();
    }

    [JSImport("addAudioSource", "vulturedWeb")]
    private static partial void AddSource(string id, string key, bool spatial, bool loop, float gain, float pitch,
        float referenceDistance, float maxDistance, float rolloff);
    [JSImport("moveAudioSource", "vulturedWeb")]
    private static partial void MoveSource(string id, float x, float y, float z);
    [JSImport("removeAudioSource", "vulturedWeb")]
    private static partial void RemoveSource(string id);
    [JSImport("setListener", "vulturedWeb")]
    private static partial void SetListener(float x, float y, float z, float fx, float fy, float fz, float ux, float uy, float uz);
    [JSImport("addVideo", "vulturedWeb")]
    private static partial void AddVideo(string id, string file, byte[] bytes);
    [JSImport("setVideo", "vulturedWeb")]
    private static partial void SetVideo(string id, bool playing, bool loop, float volume);
    [JSImport("removeVideo", "vulturedWeb")]
    private static partial void RemoveVideo(string id);
}
