using System.Numerics;
using System.Runtime.CompilerServices;
using Vultured.Physics2D;

namespace Vultured;

public enum SurfaceEffectKind { Impact, Footstep, Slide, Break }

/// <summary>A point on something with a surface: what a ray, a shape cast or <see cref="SurfaceEffects.Under"/> found.</summary>
/// <param name="Surface">Null when what was hit names none.</param>
/// <param name="Node">The node that was hit, or null for the terrain and bodies without a node.</param>
/// <param name="Moves">Whether it can move away; a mark is only left on what stays.</param>
public readonly record struct SurfaceHit(SurfaceType? Surface, Node? Node, Vector3 Point, Vector3 Normal, bool Moves = false, bool Is2D = false)
{
    public static implicit operator SurfaceHit(RaycastHit2D hit) => new(hit.Surface, hit.Node, new(hit.Point, hit.Node?.WorldMatrix.M43 ?? 0),
        new(hit.Normal, 0), hit.Body.Motion != BodyMotion.Static, Is2D: true);

    public static implicit operator SurfaceHit(WebRaycastHit hit) => new(hit.Surface, hit.Node, hit.Point, hit.Normal,
        hit.Node.Components?.Body is { Motion: not BodyMotion.Static });

#if !VULTURED_BROWSER
    public static implicit operator SurfaceHit(Physics.RaycastHit hit) => new(hit.Surface, hit.Body.Tag as Node, hit.Point, hit.Normal, hit.Body.IsDynamic);
#endif
}

/// <summary>What a hit between two surfaces makes, before anything plays: see <see cref="SurfaceEffects.Resolve"/>.</summary>
/// <param name="Sounds">Null is silence.</param>
/// <param name="PrefabLifetime">Seconds the prefab stays.</param>
public readonly record struct SurfaceReaction(SurfaceSoundSet? Sounds, string? Prefab, float PrefabLifetime, SurfaceDecal? Decal);

/// <summary>Something <see cref="SurfaceEffects"/> played.</summary>
/// <param name="Surface">What was hit, walked on or slid over.</param>
/// <param name="Other">What hit or slid; null for a footstep.</param>
/// <param name="Speed">In m/s; infinite for a hit played at full strength.</param>
/// <param name="Clip">The sound that was chosen, or null for silence.</param>
/// <param name="Source">The voice that plays it, null without a sound or a free voice.</param>
/// <param name="Prefab">The instance that appeared; it goes back to its pool by itself.</param>
public sealed record SurfaceEffect(SurfaceEffectKind Kind, SurfaceType? Surface, SurfaceType? Other, Node? Node, Node? OtherNode, Vector3 Point,
    Vector3 Normal, float Speed, float Volume, string? Clip, AudioSource? Source, Node? Prefab, DecalHandle Decal);

/// <summary>
/// The surfaces of a running scene, from <c>App.Surfaces</c>: the types by name, footsteps and hits to play, and what the
/// scene plays by itself when bodies meet, as <see cref="Scene.SurfaceEffects"/> says.
/// </summary>
public sealed class SurfaceEffects : IDisposable
{
    private const float QuietestImpact = 0.2f;
    // A sliding body may lose its contact for a step or two.
    private const double SlideGap = 0.1;
    // What a step adds to the speed of a slide. A platform moved once a frame changes speed from step to step under its load.
    private const float SlideBlend = 0.1f;
    private const float ProbeAbove = 0.3f;

    private sealed class Slide(object a, object b, AudioSource source, float volume, float pitch)
    {
        public object A { get; } = a;
        public object B { get; } = b;
        public AudioSource Source { get; } = source;
        public float Volume { get; } = volume;
        public float Pitch { get; } = pitch;
        public double Seen { get; set; }
    }

    /// <summary>The velocity of one body over another, smoothed over the last steps.</summary>
    private struct Drift
    {
        public Vector3 Velocity;
        public double Seen;
    }

    private readonly Scene _scene;
    private readonly AppServices _app;
    private readonly Random _random = new(1);
    private readonly ConditionalWeakTable<string[], StrongBox<int>> _last = [];
    private readonly List<AudioSource> _voices = [];
    private readonly List<Slide> _slides = [];
    private readonly List<(Node Node, long Spawn, double Until)> _prefabs = [];
    private readonly Queue<double> _recent = [];
    private readonly Dictionary<(object, object), double> _pairs = [];
    private readonly Dictionary<(object, object), Drift> _drifts = [];
    private readonly List<SurfaceContact> _met = [], _hits = [];
    private bool _paused;
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
    private readonly Dictionary<(string? Albedo, string? Normal), DecalMaterial> _decals = [];
    private double _now;

    internal SurfaceEffects(Scene scene, AppServices app) => (_scene, _app) = (scene, app);

    /// <summary>The surface types by asset key or registered name.</summary>
    public SurfaceTypes Types
    {
        get;
        internal init
        {
            field = value;
            field.Resolve ??= key => _scene.ResolveSurfaceType?.Invoke(key);
        }
    } = null!;

    /// <summary>What the physics steps found since the last frame.</summary>
    internal List<SurfaceContact> Contacts { get; } = [];

    /// <summary>Finds the ground below a point for a node, past the node itself: from whoever runs the scene.</summary>
    internal Func<Vector3, float, Node, SurfaceHit?>? Probe { get; init; }

    /// <summary>Raised after an impact, a footstep, a break or the start of a slide has played, automatic or not.</summary>
    public event Action<SurfaceEffect>? Played;

    /// <summary>Footsteps and hits that sound now.</summary>
    public int PlayingVoices => _voices.Count(voice => voice.IsPlaying);

    /// <summary>The pairs of bodies whose slide sounds now.</summary>
    public int PlayingSlides => _slides.Count;

    /// <summary>
    /// What a hit makes: from the response in <see cref="Scene.SurfaceEffects"/> that fits the pair best, and for what that
    /// leaves out from the types. The sound is then the one of <paramref name="hitting"/>, else of <paramref name="struck"/>;
    /// the prefab and the decal are those of <paramref name="struck"/>, and the prefab else that of <paramref name="hitting"/>.
    /// </summary>
    public SurfaceReaction Resolve(SurfaceType? hitting, SurfaceType? struck, float speed)
    {
        var response = _scene.SurfaceEffects.Find(hitting?.Key, struck?.Key, speed);
        var sounds = response?.Sounds ?? (hitting?.Impacts is { IsEmpty: false } own ? own : struck?.Impacts);
        var (prefab, owner) = response?.Prefab is { } named ? (named, struck ?? hitting)
            : struck?.ImpactPrefab is { Length: > 0 } theirs ? (theirs, struck) : (hitting?.ImpactPrefab, hitting);
        var decal = response?.Decal ?? struck?.ImpactDecal;
        return new(sounds is { IsEmpty: false } ? sounds : null, string.IsNullOrEmpty(prefab) ? null : prefab, owner?.PrefabLifetime ?? 2,
            decal is { IsEmpty: false } ? decal : null);
    }

    /// <summary>
    /// The ground under a node, or null in the air: what its 3D or 2D character stands on, else the first thing below its
    /// position within <paramref name="distance"/> metres.
    /// </summary>
    public SurfaceHit? Under(Node node, float distance = 0.5f)
    {
        ArgumentNullException.ThrowIfNull(node);
        var feet = node.WorldMatrix.Translation;
        if (_app.GetCharacter2D(node) is { } flat)
            return !flat.IsGrounded || flat.Ground is not { IsDestroyed: false } ground ? null
                : new(ground.Surface, ground.Body.Tag as Node, new(flat.Position, feet.Z), new(flat.GroundNormal, 0), ground.Body.Motion != BodyMotion.Static, Is2D: true);
        if (_app.GetCharacter(node) is { IsDestroyed: false } character)
        {
            if (!character.IsGrounded) return null;
            feet = character.FootPosition;
        }
        return Probe?.Invoke(feet + Vector3.UnitY * ProbeAbove, distance + ProbeAbove, node);
    }

    /// <summary>
    /// Plays a step of a character, or of any node, on the ground under it. Returns null when it is in the air or the ground
    /// has no surface.
    /// </summary>
    /// <param name="volume">Multiplies the volume of the sound, for sneaking or running.</param>
    public SurfaceEffect? Footstep(Node node, float volume = 1) => Under(node) is { } ground ? Footstep(ground, node, volume) : null;

    /// <summary>Plays a step at a point a script found itself, such as a foot of a large creature.</summary>
    /// <param name="walker">The node that walks, for <see cref="Played"/>.</param>
    public SurfaceEffect? Footstep(SurfaceHit ground, Node? walker = null, float volume = 1)
    {
        if (ground.Surface is not { } surface) return null;
        return Play(SurfaceEffectKind.Footstep, surface, null, ground.Node, walker, ground,
            surface.Footsteps, surface.FootstepPrefab, surface.PrefabLifetime, null, speed: 0, volume, force: true)!;
    }

    /// <summary>
    /// Plays a hit, such as a bullet's, where a raycast or a shape cast of the 3D or 2D physics found something. It always
    /// plays: the limits of <see cref="Scene.SurfaceEffects"/> hold for the automatic ones, and the oldest sound gives way
    /// when all voices are taken. Returns null when neither side has a surface and no response covers them.
    /// </summary>
    /// <param name="by">The surface of what hits, by asset key or registered name, for the responses.</param>
    /// <param name="speed">In m/s, for the volume and the responses. Without it the hit has full strength.</param>
    /// <param name="hitter">The node that hits, for <see cref="Played"/>.</param>
    public SurfaceEffect? Impact(SurfaceHit hit, string? by = null, float? speed = null, float volume = 1, Node? hitter = null)
    {
        var fast = speed ?? float.PositiveInfinity;
        return Impact(Types.Get(by), hit, hitter, fast, volume * Loudness(fast), force: true);
    }

    private SurfaceEffect? Impact(SurfaceType? hitting, in SurfaceHit hit, Node? hitter, float speed, float volume, bool force)
    {
        var (sounds, prefab, lifetime, decal) = Resolve(hitting, hit.Surface, speed);
        if (sounds is null && prefab is null && decal is null) return null;
        return Play(SurfaceEffectKind.Impact, hit.Surface, hitting, hit.Node, hitter, hit, sounds, prefab, lifetime,
            hit.Moves || hit.Is2D ? null : decal, speed, volume, force);
    }

    /// <summary>
    /// Plays something that breaks: the <see cref="SurfaceType.Breaks"/> and <see cref="SurfaceType.BreakPrefab"/> of a surface.
    /// Breakable objects call it; a script does for what breaks in its own way. Returns null when the surface has neither.
    /// </summary>
    /// <param name="surface">Asset key or registered name.</param>
    /// <param name="direction">Where the pieces fly to; the prefab stands along it.</param>
    public SurfaceEffect? Break(string? surface, Vector3 point, Vector3 direction, float volume = 1, Node? node = null, Node? by = null) =>
        Types.Get(surface) is not { } type || type.Breaks.IsEmpty && string.IsNullOrEmpty(type.BreakPrefab) ? null
            : Play(SurfaceEffectKind.Break, type, null, node, by, new(type, node, point, direction, Moves: true), type.Breaks, type.BreakPrefab,
                type.PrefabLifetime, null, speed: 0, volume, force: false);

    private float Loudness(float speed)
    {
        var settings = _scene.SurfaceEffects;
        if (float.IsPositiveInfinity(speed) || !(settings.FullImpactSpeed > settings.MinImpactSpeed)) return 1;
        var share = Math.Clamp((speed - settings.MinImpactSpeed) / (settings.FullImpactSpeed - settings.MinImpactSpeed), 0, 1);
        return float.Lerp(QuietestImpact, 1, share);
    }

    /// <summary>An event of an animation that runs on <paramref name="node"/>: the one named in the settings is a step.</summary>
    internal void OnAnimationEvent(Node node, in AnimationEvent happened)
    {
        // While two walks blend, only the one that shows more steps.
        if (_scene.SurfaceEffects.FootstepEvent is not { Length: > 0 } name || happened.Name != name || happened.Weight < 0.5f) return;
        var walker = node;
        for (var above = node; above is not null; above = above.Parent)
            if (above.Components?.Character is not null || above.Components?.Character2D is not null)
            {
                walker = above;
                break;
            }
        Footstep(walker);
    }

    /// <summary>Once a frame, after the physics: plays what met, and lets go of what has ended.</summary>
    internal void Update(float seconds)
    {
        _now += seconds;
        Pause(!(seconds > 0));
        for (var index = _voices.Count - 1; index >= 0; index--)
        {
            if (_voices[index].IsPlaying) continue;
            _voices[index].Dispose();
            _voices.RemoveAt(index);
        }
        for (var index = _prefabs.Count - 1; index >= 0; index--)
        {
            if (_prefabs[index].Until > _now) continue;
            // A script may have despawned it, and the pool given its nodes to someone else.
            var (node, spawn, _) = _prefabs[index];
            if (_app.SpawnedPrefabs is { } prefabs && prefabs.SpawnOf(node) == spawn) prefabs.Despawn(node);
            _prefabs.RemoveAt(index);
        }
        while (_recent.TryPeek(out var time) && time <= _now - 1) _recent.Dequeue();

        var settings = _scene.SurfaceEffects;
        if (Contacts.Count > 0)
        {
            // A copy: a handler of Played may step the physics, which adds to the list.
            _met.AddRange(Contacts);
            Contacts.Clear();
            if (settings.Impacts) PlayImpacts(_met, settings);
            if (settings.Slides) PlaySlides(_met, settings);
            _met.Clear();
        }
        for (var index = _slides.Count - 1; index >= 0; index--)
            if (!settings.Slides || _now - _slides[index].Seen > SlideGap) End(index);
        foreach (var (pair, drift) in _drifts)
            if (_now - drift.Seen > SlideGap) _drifts.Remove(pair);
        if (_pairs.Count <= 256) return;
        foreach (var (pair, time) in _pairs)
            if (_now - time > settings.PairInterval) _pairs.Remove(pair);
    }

    /// <summary>A slide would sound on while the game stands still, since nothing says that it ended.</summary>
    private void Pause(bool paused)
    {
        if (paused == _paused) return;
        _paused = paused;
        foreach (var slide in _slides)
            if (paused) slide.Source.Pause();
            else slide.Source.Play();
    }

    private void PlayImpacts(List<SurfaceContact> contacts, SurfaceEffectSettings settings)
    {
        _hits.Clear();
        foreach (var contact in contacts)
            if (contact.Speed >= settings.MinImpactSpeed) _hits.Add(contact);
        if (_hits.Count == 0) return;
        _hits.Sort(static (a, b) => b.Speed.CompareTo(a.Speed));
        foreach (var contact in _hits)
        {
            if (_recent.Count >= settings.MaxImpactsPerSecond) return;
            var pair = _pairs.ContainsKey((contact.Struck, contact.Mover)) ? (contact.Struck, contact.Mover) : (contact.Mover, contact.Struck);
            if (_pairs.TryGetValue(pair, out var last) && _now - last < settings.PairInterval) continue;
            var hit = new SurfaceHit(contact.StruckSurface, contact.StruckNode, contact.Point, contact.Normal, contact.StruckMoves, contact.Is2D);
            if (Impact(contact.MoverSurface, hit, contact.MoverNode, contact.Speed, Loudness(contact.Speed), force: false) is null) continue;
            _pairs[pair] = _now;
            _recent.Enqueue(_now);
        }
    }

    private void PlaySlides(List<SurfaceContact> contacts, SurfaceEffectSettings settings)
    {
        foreach (var contact in contacts)
        {
            if (contact.Speed >= settings.MinImpactSpeed) continue;
            var speed = SlideSpeed(contact, settings);
            if (speed < settings.MinSlideSpeed) continue;
            Slide? slide = null;
            foreach (var item in _slides)
                if (contact.IsBetween(item.A, item.B)) slide = item;
            var strength = Math.Clamp(speed / settings.FullImpactSpeed, 0, 1);
            if (slide is not null)
            {
                slide.Seen = _now;
                slide.Source.Position = Heard(contact.Point, contact.Is2D, slide.Source.ReferenceDistance);
                slide.Source.Gain = slide.Volume * float.Lerp(QuietestImpact, 1, strength);
                slide.Source.Pitch = slide.Pitch * float.Lerp(0.9f, 1.1f, strength);
                continue;
            }
            if (_slides.Count >= settings.MaxSlides) continue;
            var sounds = contact.MoverSurface?.Slides is { IsEmpty: false } own ? own : contact.StruckSurface?.Slides;
            if (sounds is not { IsEmpty: false }) continue;
            var (clip, volume, pitch) = Choose(sounds);
            if (Voice(clip, sounds, contact.Point, contact.Is2D, volume * float.Lerp(QuietestImpact, 1, strength), pitch, loop: true) is not { } source) continue;
            _slides.Add(new(contact.Mover, contact.Struck, source, volume, pitch) { Seen = _now });
            Played?.Invoke(new(SurfaceEffectKind.Slide, contact.StruckSurface, contact.MoverSurface, contact.StruckNode, contact.MoverNode,
                contact.Point, contact.Normal, speed, source.Gain, clip, source, null, default));
        }
    }

    /// <summary>How fast the bodies of a contact slide on each other, over the last steps. Pairs that never did are not kept.</summary>
    private float SlideSpeed(in SurfaceContact contact, SurfaceEffectSettings settings)
    {
        var (pair, slide) = _drifts.ContainsKey((contact.Struck, contact.Mover)) ? ((contact.Struck, contact.Mover), -contact.Slide)
            : ((contact.Mover, contact.Struck), contact.Slide);
        if (!_drifts.TryGetValue(pair, out var drift) && slide.Length() < settings.MinSlideSpeed) return 0;
        drift = new() { Velocity = Vector3.Lerp(drift.Velocity, slide, SlideBlend), Seen = _now };
        _drifts[pair] = drift;
        return drift.Velocity.Length();
    }

    private void End(int slide)
    {
        _slides[slide].Source.Dispose();
        _slides.RemoveAt(slide);
    }

    private SurfaceEffect? Play(SurfaceEffectKind kind, SurfaceType? surface, SurfaceType? other, Node? node, Node? otherNode, in SurfaceHit at,
        SurfaceSoundSet? sounds, string? prefab, float lifetime, SurfaceDecal? decal, float speed, float volume, bool force)
    {
        string? clip = null;
        AudioSource? source = null;
        if (sounds is { IsEmpty: false })
        {
            (clip, var level, var pitch) = Choose(sounds);
            volume *= level;
            if (MakeRoom(force)) source = Voice(clip, sounds, at.Point, at.Is2D, volume, pitch, loop: false);
            if (source is not null) _voices.Add(source);
        }
        var effect = new SurfaceEffect(kind, surface, other, node, otherNode, at.Point, at.Normal, speed, volume, clip, source,
            string.IsNullOrEmpty(prefab) ? null : Spawn(prefab, lifetime, at), decal is null ? default : Mark(decal, at));
        Played?.Invoke(effect);
        return effect;
    }

    private bool MakeRoom(bool force)
    {
        var limit = _scene.SurfaceEffects.MaxVoices;
        while (_voices.Count >= limit)
        {
            var over = _voices.FindIndex(voice => !voice.IsPlaying);
            if (over < 0 && (!force || limit == 0)) return false;
            // The first is the oldest.
            _voices[Math.Max(over, 0)].Dispose();
            _voices.RemoveAt(Math.Max(over, 0));
        }
        return true;
    }

    /// <summary>One of the clips, not the one that played last, with a volume and a pitch.</summary>
    private (string Clip, float Volume, float Pitch) Choose(SurfaceSoundSet sounds)
    {
        var last = _last.GetValue(sounds.Clips, static _ => new(-1));
        var count = sounds.Clips.Length;
        var index = last.Value < 0 || count == 1 ? _random.Next(count) : (last.Value + 1 + _random.Next(count - 1)) % count;
        last.Value = index;
        return (sounds.Clips[index], float.Lerp(sounds.MinVolume, sounds.MaxVolume, _random.NextSingle()),
            float.Lerp(sounds.MinPitch, sounds.MaxPitch, _random.NextSingle()));
    }

    private AudioSource? Voice(string clip, SurfaceSoundSet sounds, Vector3 position, bool is2D, float volume, float pitch, bool loop)
    {
        if (_app.SceneAudio is not { } audio) return null;
        return Attempt<AudioSource?>(clip, () =>
        {
            var source = new AudioSource(audio.Device, audio.Load(clip))
            {
                Bus = sounds.Bus, Gain = volume, Pitch = pitch, Loop = loop, ReferenceDistance = sounds.ReferenceDistance,
                Position = Heard(position, is2D, sounds.ReferenceDistance),
            };
            source.Play();
            return source;
        });
    }

    /// <summary>Where a sound plays. A 2D camera stands far in front of the plane, which must not make everything quiet.</summary>
    private Vector3 Heard(Vector3 position, bool is2D, float near) => !is2D || _app.SceneAudio is not { } audio ? position
        : position with { Z = Math.Clamp(position.Z, audio.Device.ListenerPosition.Z - near, audio.Device.ListenerPosition.Z + near) };

    private Node? Spawn(string prefab, float lifetime, in SurfaceHit at)
    {
        if (_app.SpawnedPrefabs is not { } prefabs) return null;
        var (point, rotation) = (at.Point, Upright(at.Normal));
        var node = Attempt(prefab, () => prefabs.Spawn(prefab, point, rotation));
        if (node is not null) _prefabs.Add((node, prefabs.SpawnOf(node), _now + lifetime));
        return node;
    }

    /// <summary>The shortest turn that brings Y to the normal.</summary>
    private static Quaternion Upright(Vector3 normal)
    {
        if (!(normal.LengthSquared() > 1e-8f)) return Quaternion.Identity;
        var up = Vector3.Normalize(normal);
        return up.Y < -0.9999f ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI)
            : Quaternion.Normalize(new(Vector3.Cross(Vector3.UnitY, up), 1 + up.Y));
    }

    private DecalHandle Mark(SurfaceDecal decal, in SurfaceHit at)
    {
        if (!_scene.DecalsEnabled || !(at.Normal.LengthSquared() > 1e-8f)) return default;
        var key = (decal.AlbedoTexture, decal.NormalTexture);
        if (!_decals.TryGetValue(key, out var material))
        {
            material = Attempt(decal.AlbedoTexture ?? decal.NormalTexture!, () => new DecalMaterial(
                string.IsNullOrEmpty(decal.AlbedoTexture) ? null : _scene.ResolveSceneTexture?.Invoke(decal.AlbedoTexture, false),
                string.IsNullOrEmpty(decal.NormalTexture) ? null : _scene.ResolveSceneTexture?.Invoke(decal.NormalTexture, true)));
            _decals.Add(key, material);
        }
        return _scene.Decals.Spawn(material, at.Point, at.Normal, decal.Size, decal.Lifetime, new() { Tint = decal.Tint });
    }

    /// <summary>A missing sound, prefab or texture is logged once, and the rest of the effect plays.</summary>
    private T? Attempt<T>(string key, Func<T> load)
    {
        if (_failed.Contains(key)) return default;
        try { return load(); }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException or KeyNotFoundException or UnauthorizedAccessException)
        {
            _failed.Add(key);
            Log.Write(LogLevel.Warning, $"Surface effect '{key}': {error.Message}", new(LogTopic.Game));
            return default;
        }
    }

    /// <summary>Stops its sounds. The scene that owns it calls this.</summary>
    public void Dispose()
    {
        foreach (var voice in _voices) voice.Dispose();
        foreach (var slide in _slides) slide.Source.Dispose();
        _voices.Clear();
        _slides.Clear();
        Contacts.Clear();
    }
}
