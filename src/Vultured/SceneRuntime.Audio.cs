using System.Numerics;
using Vultured.Animation;
using Vultured.Physics;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private readonly List<RaycastHit> _soundHits = [];
    private QueryFilter _soundFilter = new();

    /// <summary>A component clip, shared by every source of the scene that plays it.</summary>
    private SoundBuffer ReadSound(string key)
    {
        if (!_sounds.TryGetValue(key, out var sound))
            _sounds[key] = sound = _assets.ReadPcm is { } read ? new SoundBuffer(_audioDevice, read(key)) : SoundBuffer.Load(_audioDevice, _assets.AssetPath(key));
        return sound;
    }

    private AudioStream OpenAudioStream(string key)
    {
        if (_assets.OpenAudioStream is { } open) return open(key);
        var path = _assets.AssetPath(key);
        return File.Exists(path) ? new(path) : throw new FileNotFoundException($"The sound '{key}' does not exist.", path);
    }

    /// <summary>
    /// Whether a body stands between the listener and a sound. Bodies of the sound's node, and those the listener is
    /// inside of, such as the player's own, do not count.
    /// </summary>
    private bool BlocksSound(Vector3 listener, Vector3 source, uint layers, Node? owner)
    {
        var way = source - listener;
        var distance = way.Length();
        if (_physics is null || distance < 1e-3f) return false;
        if (_soundFilter.LayerMask != layers) _soundFilter = new() { LayerMask = layers };
        var ray = new Ray(listener, way / distance);
        if (!_physics.RaycastAny(ray, distance, _soundFilter)) return false;
        _physics.RaycastAll(ray, distance, _soundHits, _soundFilter);
        foreach (var hit in _soundHits)
            if (hit.Distance > 0 && !(owner is not null && hit.Body.Owner is { } node
                && (ConstrainedPose.IsWithin(node, owner) || ConstrainedPose.IsWithin(owner, node)))) return true;
        return false;
    }
}
