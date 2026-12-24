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

/// <summary>Weights of morph targets at a moment. A target that a key does not name counts as 0 there.</summary>
public sealed record MorphKey(float Seconds, MorphWeight[] Weights);

/// <summary>Keys for the morph targets of the meshes on a node and below it. They stand in for the weights of its Morph targets component.</summary>
public sealed record MorphTrack(Guid Target, MorphKey[] Keys)
{
    /// <summary>The weights at a time between the keys, for every target that a key of the track names.</summary>
    public MorphWeight[] Sample(float seconds)
    {
        if (Keys.Length == 0) return [];
        var weights = new Dictionary<string, float>(StringComparer.Ordinal);
        new KeyedMorphs(this).Sample(seconds, weights);
        return [.. weights.Select(static weight => new MorphWeight(weight.Key, weight.Value))];
    }
}

/// <summary>A track laid out for playing: a value for every target and key, so that a frame looks no name up in the keys.</summary>
internal sealed class KeyedMorphs
{
    private readonly string[] _targets;
    private readonly float[][] _values;

    public KeyedMorphs(MorphTrack track)
    {
        Track = track;
        _targets = [.. track.Keys.SelectMany(static key => key.Weights).Select(static weight => weight.Target).Distinct(StringComparer.Ordinal)];
        _values = [.. track.Keys.Select(key => _targets.Select(target => Array.Find(key.Weights, weight => weight.Target == target)?.Weight ?? 0).ToArray())];
    }

    public MorphTrack Track { get; }
    /// <summary>The face that has the weights now.</summary>
    public MorphTargets? Face { get; set; }

    public void Sample(float seconds, Dictionary<string, float> weights)
    {
        var (a, b, t) = SceneSequence.Between(Track.Keys, static key => key.Seconds, seconds);
        for (var target = 0; target < _targets.Length; target++) weights[_targets[target]] = float.Lerp(_values[a][target], _values[b][target], t);
    }
}

/// <summary>All tracks share one clock. Scrub with Seek even while paused.</summary>
public sealed record SceneSequence(TransformTrack[] Tracks, bool Loop = false, bool AutoPlay = true)
{
    /// <summary>The faces and other morphing meshes that the timeline moves.</summary>
    public MorphTrack[] MorphTracks { get => field ?? []; init; } = [];

    [JsonIgnore] public float Duration => MathF.Max(Tracks.Select(t => t.Keys.LastOrDefault()?.Seconds ?? 0).DefaultIfEmpty().Max(),
        MorphTracks.Select(t => t.Keys.LastOrDefault()?.Seconds ?? 0).DefaultIfEmpty().Max());
    [JsonIgnore] public float Cursor { get; private set; }
    [JsonIgnore] public bool Playing { get; set; } = AutoPlay;

    public void Seek(Scene scene, float seconds)
    {
        if (!float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        Cursor = Math.Clamp(seconds, 0, Duration);
        foreach (var track in Tracks)
        {
            if (track.Keys.Length == 0 || Find(scene.Root, track.Target) is not { } node) continue;
            var (from, to, t) = Between(track.Keys, static key => key.Seconds, Cursor);
            var (a, b) = (track.Keys[from], track.Keys[to]);
            node.Transform.Position = Vector3.Lerp(a.Position, b.Position, t);
            node.Transform.Rotation = Quaternion.Slerp(a.Rotation, b.Rotation, t);
            node.Transform.Scale = Vector3.Lerp(a.Scale, b.Scale, t);
        }
        foreach (var track in MorphTracks)
        {
            if (track.Keys.Length == 0 || Find(scene.Root, track.Target) is not { } node) continue;
            if (!scene.KeyedMorphs.TryGetValue(track.Target, out var keyed) || !ReferenceEquals(keyed.Track, track) || keyed.Face != node.Runtime.MorphTargets || keyed.Face.Keyed is null)
            {
                if (keyed?.Face is { } before) before.Keyed = null;
                scene.KeyedMorphs[track.Target] = keyed = new(track) { Face = node.Runtime.MorphTargets };
                keyed.Face.Keyed = new(StringComparer.Ordinal);
            }
            keyed.Sample(Cursor, keyed.Face!.Keyed!);
        }
    }

    /// <summary>The places of the keys around a time and how far it is from the first to the second.</summary>
    internal static (int From, int To, float Amount) Between<T>(T[] keys, Func<T, float> time, float seconds)
    {
        var right = 0;
        while (right < keys.Length - 1 && time(keys[right]) < seconds) right++;
        var left = Math.Max(0, right - 1);
        var (a, b) = (time(keys[left]), time(keys[right]));
        return (left, right, b > a ? Math.Clamp((seconds - a) / (b - a), 0, 1) : 0);
    }

    /// <summary>Goes back to where a recording has the clock. The nodes are part of the recording themselves.</summary>
    internal void Return(float cursor, bool playing) => (Cursor, Playing) = (cursor, playing);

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
    /// <summary>Moves nodes and faces by keys. A face that a new timeline does not key any more goes back to its Morph targets component.</summary>
    public SceneSequence? Timeline
    {
        get;
        set
        {
            field = value;
            foreach (var (target, keyed) in KeyedMorphs)
            {
                if (value?.MorphTracks.Any(track => track.Target == target && track.Keys.Length > 0) == true) continue;
                keyed.Face!.Keyed = null;
                KeyedMorphs.Remove(target);
            }
        }
    }

    /// <summary>The faces that the timeline moves, by the node that a track names.</summary>
    internal Dictionary<Guid, KeyedMorphs> KeyedMorphs { get; } = [];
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
