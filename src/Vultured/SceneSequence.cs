using System.Numerics;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>Local transform key. The target's parent remains free to move.</summary>
public sealed record TransformKey(float Seconds, Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    public static TransformKey Capture(Node node, float seconds) =>
        new(seconds, node.Transform.Position, node.Transform.Rotation, node.Transform.Scale);
}

public sealed record TransformTrack(Guid Target, TransformKey[] Keys);

/// <summary>All tracks share one clock. Scrub with Seek even while paused.</summary>
public sealed record SceneSequence(TransformTrack[] Tracks, bool Loop = false, bool AutoPlay = true)
{
    [JsonIgnore] public float Duration => Tracks.Length == 0 ? 0 : Tracks.Max(t => t.Keys.LastOrDefault()?.Seconds ?? 0);
    [JsonIgnore] public float Cursor { get; private set; }
    [JsonIgnore] public bool Playing { get; set; } = AutoPlay;

    public void Seek(Scene scene, float seconds)
    {
        if (!float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        Cursor = Math.Clamp(seconds, 0, Duration);
        foreach (var track in Tracks)
        {
            if (track.Keys.Length == 0 || Find(scene.Root, track.Target) is not { } node) continue;
            var keys = track.Keys;
            var right = Array.FindIndex(keys, key => key.Seconds >= Cursor);
            if (right < 0) right = keys.Length - 1;
            var a = keys[Math.Max(0, right - 1)];
            var b = keys[right];
            var t = b.Seconds > a.Seconds ? Math.Clamp((Cursor - a.Seconds) / (b.Seconds - a.Seconds), 0, 1) : 0;
            node.Transform.Position = Vector3.Lerp(a.Position, b.Position, t);
            node.Transform.Rotation = Quaternion.Slerp(a.Rotation, b.Rotation, t);
            node.Transform.Scale = Vector3.Lerp(a.Scale, b.Scale, t);
        }
    }

    private static Node? Find(Node node, Guid id)
    {
        if (node.Id == id) return node;
        for (var i = 0; i < node.Children.Count; i++)
            if (Find(node.Children[i], id) is { } child) return child;
        return null;
    }

    internal void Advance(Scene scene, float delta)
    {
        if (!Playing) return;
        var next = Cursor + delta;
        var duration = Duration;
        if (Loop && duration > 0) next %= duration;
        else if (next >= duration) Playing = false;
        Seek(scene, next);
    }
}

/// <summary>Distances are in metres. The larger exit radius prevents rapid reloads at a boundary.</summary>
public sealed record StreamingZone(string Scene, Vector3 Center, float LoadRadius, float UnloadRadius);

public sealed partial class Scene
{
    public SceneSequence? Timeline { get; set; }
    public StreamingZone[] StreamingZones { get; set; } = [];
}

/// <summary>Only retire scenes this session requested. Never claim a manually loaded scene.</summary>
internal sealed class ZoneStreaming
{
    private readonly HashSet<string> _owned = new(StringComparer.Ordinal);
    private Task? _pending;
    private string? _failed;

    public void Update(SceneLoading loader, StreamingZone[] zones, Vector3 eye)
    {
        if (_pending is { IsCompleted: false } || loader.HasPending) return;
        if (_pending is { IsFaulted: true } error)
        {
            _ = error.Exception;
            _pending = null;
            return;
        }
        if (_pending is not null) _failed = null;
        _pending = null;
        foreach (var name in _owned)
        {
            if (zones.Any(z => z.Scene == name && Vector3.Distance(eye, z.Center) <= z.UnloadRadius)) continue;
            _owned.Remove(name);
            if (name != loader.Active && loader.Loaded.Contains(name)) _pending = loader.Unload(name);
            return;
        }
        foreach (var zone in zones)
        {
            if (zone.LoadRadius <= 0 || zone.UnloadRadius < zone.LoadRadius ||
                Vector3.Distance(eye, zone.Center) > zone.LoadRadius || zone.Scene == _failed ||
                !loader.Available.Contains(zone.Scene) || loader.Loaded.Contains(zone.Scene)) continue;
            _owned.Add(zone.Scene);
            _failed = zone.Scene;
            _pending = loader.LoadAsync(zone.Scene, SceneLoadMode.Additive);
            return;
        }
        if (!zones.Any(z => z.Scene == _failed && Vector3.Distance(eye, z.Center) <= z.UnloadRadius)) _failed = null;
    }
}
