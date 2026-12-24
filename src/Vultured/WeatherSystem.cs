using System.Numerics;

namespace Vultured;

public enum WeatherPreset { Clear, Rain, Snow, Storm }

/// <summary>Normalized weather controls, except wind (m/s), fog density (inverse metres), exposure (stops) and lightning (strikes per minute).</summary>
public readonly record struct WeatherState(
    float CloudCoverage, float CloudDarkness, Vector2 Wind, float Rain, float Snow,
    float Wetness, float SnowCover, float FogDensity, float SunIntensity)
{
    /// <summary>Strikes per minute of the storm preset, whose strikes are 5 to 12 seconds apart.</summary>
    internal const float StormRate = 60 / 8.5f;

    /// <summary>The shape of the clouds. A change of weather switches it halfway.</summary>
    public WeatherClouds Clouds { get; init; }
    /// <summary>Added to the <see cref="WindSettings.Gustiness"/> of the scene.</summary>
    public float Gustiness { get; init; }
    /// <summary>How much water stands on level wet surfaces.</summary>
    public float Puddles { get; init; } = 1;
    /// <summary>Multiplies the colour of the sky and its light, linear RGB.</summary>
    public Vector3 SkyTint { get; init; } = Vector3.One;
    public float ExposureOffset { get; init; }
    public float LightningRate { get; init; }

    public static WeatherState For(WeatherPreset preset) => preset switch
    {
        WeatherPreset.Clear => new(0.22f, 0.08f, new(1, 0.3f), 0, 0, 0, 0, 0, 1),
        WeatherPreset.Rain => new(0.78f, 0.54f, new(3.2f, 0.8f), 0.82f, 0, 0.88f, 0, 0.009f, 0.38f),
        WeatherPreset.Snow => new(0.67f, 0.32f, new(1.7f, 0.6f), 0, 0.86f, 0.05f, 0.94f, 0.014f, 0.63f),
        WeatherPreset.Storm => new(0.94f, 0.86f, new(6.5f, 1.8f), 1, 0, 1, 0, 0.022f, 0.17f) { LightningRate = StormRate },
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };

    internal static WeatherState Blend(WeatherState a, WeatherState b, float t) => new(
        float.Lerp(a.CloudCoverage, b.CloudCoverage, t), float.Lerp(a.CloudDarkness, b.CloudDarkness, t),
        Vector2.Lerp(a.Wind, b.Wind, t), float.Lerp(a.Rain, b.Rain, t), float.Lerp(a.Snow, b.Snow, t),
        float.Lerp(a.Wetness, b.Wetness, t), float.Lerp(a.SnowCover, b.SnowCover, t),
        float.Lerp(a.FogDensity, b.FogDensity, t), float.Lerp(a.SunIntensity, b.SunIntensity, t))
    {
        Clouds = t < 0.5f ? a.Clouds : b.Clouds,
        Gustiness = float.Lerp(a.Gustiness, b.Gustiness, t),
        Puddles = float.Lerp(a.Puddles, b.Puddles, t),
        SkyTint = Vector3.Lerp(a.SkyTint, b.SkyTint, t),
        ExposureOffset = float.Lerp(a.ExposureOffset, b.ExposureOffset, t),
        LightningRate = float.Lerp(a.LightningRate, b.LightningRate, t),
    };
}

/// <summary>
/// The weather of a scene, <see cref="Scene.Weather"/>. It shows one <see cref="WeatherProfile"/> and blends to the next when
/// a script or the <see cref="Schedule"/> asks for it. Weather region components have a weather of their own inside it.
/// The game advances it with the simulation clock.
/// </summary>
public sealed class WeatherSystem
{
    private readonly Random _random;
    private readonly WeatherTimeline _timeline;
    private readonly List<(WeatherRegion Region, WeatherRegionSettings Settings)> _regions = [];
    private readonly List<(WeatherChange Change, bool Arrived)> _changes = [];
    private Scene? _scene;
    // The profile a saved scene names, until the scene finds it: a script may register it later, or a missing asset come back.
    private string? _unread;
    private int _profiles;
    private Vector3 _observer;
    private bool _started, _regionChanged;
    private WeatherChange? _running;
    private WeatherState _view;
    private WeatherSchedule? _schedule;
    private float _strikeCountdown = FirstStrike;
    private float _flashAge = float.PositiveInfinity;
    private Vector3 _strikePosition;
    private readonly List<ElectricSegment> _bolt = [];
    private readonly List<Vector3> _thunder = [];

    /// <summary>Seconds of a full storm until its first strike.</summary>
    private const float FirstStrike = 2.5f;

    public WeatherSystem(WeatherPreset preset = WeatherPreset.Clear, int seed = 127) : this(WeatherProfile.From(preset), seed) => Preset = preset;

    /// <summary>Starts with a profile of the caller's own.</summary>
    public WeatherSystem(WeatherProfile profile, int seed = 127)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        Seed = seed;
        _random = new Random(seed);
        _timeline = new(profile, seed, Profiles.Get) { Changing = (change, _) => Hear(change) };
    }

    /// <summary>Starts with a profile that the scene reads when it can.</summary>
    internal WeatherSystem(string profile, int seed) : this(WeatherPreset.Clear, seed) => _unread = profile;

    /// <summary>Decides where lightning strikes and what a random <see cref="Schedule"/> picks.</summary>
    public int Seed { get; }

    /// <summary>The preset that shows or comes in. While another profile does, the last preset that did; see <see cref="Profile"/>.</summary>
    public WeatherPreset Preset { get; private set; }

    /// <summary>The key of the profile that shows or comes in: an asset, a registered name or the name of a preset. Empty for one passed directly.</summary>
    public string Profile => _unread ?? _timeline.Blend.Target.Key;

    /// <summary>What a scene file names in place of the preset: a profile with a key of its own.</summary>
    internal string? SavedProfile => Profile is { Length: > 0 } key && !WeatherProfiles.IsPreset(key) ? key : null;

    /// <summary>Takes over what a scene file says, which reports a broken schedule instead of refusing the scene.</summary>
    internal WeatherSystem Loaded(float transitionSeconds, WeatherSchedule? schedule)
    {
        TransitionSeconds = transitionSeconds;
        try { Schedule = schedule; }
        catch (ArgumentException error) { Log.Write(LogLevel.Warning, $"Weather schedule: {error.Message}", new(LogTopic.Game)); }
        return this;
    }

    /// <summary>The profiles by name, where scripts register their own.</summary>
    public WeatherProfiles Profiles { get; } = new();

    /// <summary>The weather of the scene now, outside every region.</summary>
    public WeatherState Current => _timeline.Blend.State;

    /// <summary>The weather where the main camera is, with the regions there. The sky, light, fog, wind, lightning, sounds and exposure follow it.</summary>
    public WeatherState View => _regions.Count == 0 ? Current : _view;

    /// <summary>The region the main camera is in: the last one in blending order that counts for half or more there, or null.</summary>
    public WeatherRegion? Region { get; private set; }

    /// <summary>Seconds a change takes when nothing else says so.</summary>
    public float TransitionSeconds { get; set; } = 3f;

    /// <summary>Whether a change is on its way.</summary>
    public bool Transitioning => _timeline.Blend.Remaining > 0;

    /// <summary>A change of the scene's weather started. Raised with the scripts, at the latest one frame after.</summary>
    public event Action<WeatherChange>? Changing;

    /// <summary>A change of the scene's weather is complete.</summary>
    public event Action<WeatherChange>? Changed;

    /// <summary>The main camera came into another <see cref="Region"/>, or left the last one (null).</summary>
    public event Action<WeatherRegion?>? RegionChanged;

    /// <summary>
    /// What the weather does over time, or null while only scripts change it. Setting it starts it over; at the start of the
    /// scene its first weather is there at once, later it comes in over its transition.
    /// </summary>
    /// <exception cref="ArgumentException">A value of the schedule is out of range.</exception>
    public WeatherSchedule? Schedule
    {
        get => _schedule;
        set
        {
            value?.Validate();
            _schedule = value;
            _timeline.Follow(value);
        }
    }

    /// <summary>Whether the <see cref="Schedule"/> waits because a script set the weather. It goes on counting; see <see cref="ResumeSchedule"/>.</summary>
    public bool Overridden => _timeline.Overridden;

    /// <summary>Goes back to the weather the <see cref="Schedule"/> has now.</summary>
    /// <param name="transitionSeconds">Null for the transition of its entry.</param>
    public void ResumeSchedule(float? transitionSeconds = null) => _timeline.Resume(transitionSeconds);

    /// <summary>Blends to a preset. Shorthand for <see cref="SetProfile(string, float?)"/> with its name.</summary>
    public void SetPreset(WeatherPreset preset, float? transitionSeconds = null)
    {
        if (!Enum.IsDefined(preset)) throw new ArgumentOutOfRangeException(nameof(preset));
        SetProfile(preset.ToString(), transitionSeconds);
    }

    /// <summary>
    /// Blends from the weather that shows to another, dropping what is queued. A <see cref="Schedule"/> waits until
    /// <see cref="ResumeSchedule"/>.
    /// </summary>
    /// <param name="profile">An asset key, a registered name or the name of a preset.</param>
    /// <param name="transitionSeconds">Null for <see cref="TransitionSeconds"/>, 0 for at once.</param>
    /// <exception cref="ArgumentException">There is no such profile.</exception>
    public void SetProfile(string profile, float? transitionSeconds = null) => Set(Find(profile), transitionSeconds);

    /// <inheritdoc cref="SetProfile(string, float?)"/>
    public void SetProfile(WeatherProfile profile, float? transitionSeconds = null) => Set(Check(profile), transitionSeconds);

    /// <summary>Adds a weather that comes after the change that runs and everything queued before it.</summary>
    /// <param name="profile">An asset key, a registered name or the name of a preset.</param>
    /// <param name="afterSeconds">How long the weather before it stays once it is there.</param>
    /// <param name="transitionSeconds">Null for <see cref="TransitionSeconds"/>.</param>
    /// <exception cref="ArgumentException">There is no such profile, or the wait is negative.</exception>
    public void Queue(string profile, float afterSeconds = 0, float? transitionSeconds = null) => Enqueue(Find(profile), afterSeconds, transitionSeconds);

    /// <inheritdoc cref="Queue(string, float, float?)"/>
    public void Queue(WeatherProfile profile, float afterSeconds = 0, float? transitionSeconds = null) => Enqueue(Check(profile), afterSeconds, transitionSeconds);

    /// <summary>The keys of the queued profiles, the next one first.</summary>
    public IEnumerable<string> Queued => _timeline.Queued;

    public void ClearQueue() => _timeline.ClearQueue();

    /// <summary>
    /// What the scene's weather will be in some seconds of the game if no script changes it, from the change that runs, the
    /// queue and the <see cref="Schedule"/>. A schedule over the day counts on the speed of the <see cref="TimeOfDay"/>.
    /// </summary>
    public WeatherForecast Forecast(float seconds)
    {
        var (profile, start, duration) = (Profile, 0f, (float)_timeline.Blend.Remaining);
        var ahead = Ahead(seconds, (change, at) => (profile, start, duration) = (change.To, (float)at, change.TransitionSeconds));
        return new(profile, start, duration, ahead.Blend.State);
    }

    /// <summary>The changes of the scene's weather that start in the next seconds, each with the values it leads to.</summary>
    /// <inheritdoc cref="Forecast"/>
    public IReadOnlyList<WeatherForecast> Upcoming(float seconds)
    {
        var found = new List<WeatherForecast>();
        Ahead(seconds, (change, at) => found.Add(new(change.To, (float)at, change.TransitionSeconds, change.Target.State)));
        return found;
    }

    /// <summary>The weather at a world position: the scene's, with every region there blended over it.</summary>
    public WeatherState At(Vector3 position)
    {
        var state = Current;
        foreach (var (region, _) in _regions)
            if (region.Current is { } inside && region.WeightAt(position) is > 0 and var weight) state = WeatherState.Blend(state, inside, weight);
        return state;
    }

    /// <summary>Starts a visible discharge and queues spatial thunder at the end of the bolt.</summary>
    public void Strike(Vector3 start, Vector3 end)
    {
        var length = Vector3.Distance(start, end);
        if (!float.IsFinite(length) || length < 0.0001f) return;
        ElectricGeometry.Build(_bolt, start, end, _random, length * 0.16f, 0.16f, branches: true);
        _flashAge = 0;
        _strikePosition = end;
        if (_thunder.Count < 32) _thunder.Add(end);
    }

    internal static float ThunderDelay(Vector3 source, Vector3 listener) => Vector3.Distance(source, listener) / 343f;

    internal Vector2 WindOffset { get; private set; }

    internal float Flash => _flashAge switch
    {
        < 0.045f => 1,
        < 0.080f => 0.15f,
        < 0.125f => 0.72f,
        < 0.32f => 0.36f * (0.32f - _flashAge) / 0.195f,
        _ => 0,
    };
    internal Vector3 StrikePosition => _strikePosition;
    internal IReadOnlyList<ElectricSegment> Bolt => _bolt;
    internal List<Vector3> PendingThunder => _thunder;

    /// <summary>The regions that count, in blending order.</summary>
    internal IReadOnlyList<(WeatherRegion Region, WeatherRegionSettings Settings)> Regions => _regions;

    /// <summary>The scene whose nodes hold the regions and whose host reads the profiles.</summary>
    internal void Attach(Scene? scene) => _scene = Profiles.Scene = scene;

    /// <summary>Advances the weather and raises its events. A running game does it each frame.</summary>
    public void Update(float deltaSeconds, Vector3 observer)
    {
        Advance(deltaSeconds, observer);
        RaiseEvents();
    }

    internal void Advance(float seconds, Vector3 observer)
    {
        if (!float.IsFinite(seconds) || seconds < 0) return;
        Settle();
        var before = View;
        // The day of the scene moves on by itself, so here it stands still during the step.
        _timeline.Advance(seconds, Hour, 0, instant: !_started);
        _started = true;
        Follow(seconds, observer);
        if (seconds == 0) return;

        var view = View;
        WindOffset += (before.Wind + view.Wind) * (0.5f * seconds);
        _flashAge += seconds;
        if (view.LightningRate <= 0)
        {
            _strikeCountdown = FirstStrike;
            return;
        }
        _strikeCountdown -= seconds * (view.LightningRate / WeatherState.StormRate);
        if (_strikeCountdown > 0) return;
        _strikeCountdown = 5 + _random.NextSingle() * 7;
        var angle = _random.NextSingle() * MathF.Tau;
        var distance = 48 + _random.NextSingle() * 120;
        var end = new Vector3(observer.X + MathF.Cos(angle) * distance, observer.Y - 2, observer.Z + MathF.Sin(angle) * distance);
        Strike(end + new Vector3(12, 95, -9), end);
    }

    /// <summary>Finds the regions and the weather at the camera while the game does not run.</summary>
    internal void Refresh(Vector3 observer)
    {
        Settle();
        Follow(null, observer);
    }

    /// <summary>Raises the events since the last call. A host whose scripts can throw does it where it catches them.</summary>
    internal void RaiseEvents()
    {
        // What a handler starts is for the next time.
        var changes = _changes.ToArray();
        _changes.Clear();
        var moved = _regionChanged;
        _regionChanged = false;
        foreach (var (change, arrived) in changes) (arrived ? Changed : Changing)?.Invoke(change);
        if (moved) RegionChanged?.Invoke(Region);
    }

    /// <summary>Writes the sounds at the main camera to <paramref name="found"/>, each with the share of its weather.</summary>
    internal void Sounds(List<(WeatherSound Sound, float Share)> found)
    {
        found.Clear();
        var rest = 1f;
        for (var index = _regions.Count - 1; index >= 0; index--)
        {
            if (_regions[index].Region is not { Blend: { } inside } region) continue;
            var weight = region.WeightAt(_observer);
            inside.Sounds(rest * weight, found);
            rest *= 1 - weight;
        }
        _timeline.Blend.Sounds(rest, found);
    }

    private double Hour => _scene?.Rendering.TimeOfDay?.Hour ?? 12;

    private void Set(WeatherProfile profile, float? seconds)
    {
        _unread = null;
        _timeline.SetProfile(profile, seconds ?? TransitionSeconds);
    }

    private void Enqueue(WeatherProfile profile, float after, float? seconds)
    {
        if (!(after >= 0) || !float.IsFinite(after)) throw new ArgumentException("The wait before a queued weather cannot be negative.", nameof(after));
        _timeline.Queue(profile, after, seconds ?? TransitionSeconds);
    }

    private WeatherProfile Find(string profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        return Profiles.Get(profile) ?? throw new ArgumentException($"There is no weather profile '{profile}'. Register it, or name an asset or a preset.", nameof(profile));
    }

    private static WeatherProfile Check(WeatherProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        return profile;
    }

    private WeatherTimeline Ahead(float seconds, Action<WeatherChange, double> changing)
    {
        if (!(seconds >= 0) || !float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds), "A forecast looks ahead.");
        Settle();
        var ahead = _timeline.Copy(changing);
        ahead.Advance(seconds, Hour, Math.Max(0, _scene?.Rendering.TimeOfDay?.Speed ?? 0), instant: !_started);
        return ahead;
    }

    private void Hear(WeatherChange change)
    {
        _unread = null;
        // The change before may have arrived at this very moment, as with a queue that does not wait.
        if (_running is { } last && !Transitioning) _changes.Add((last, true));
        if (Enum.TryParse<WeatherPreset>(change.To, out var preset) && WeatherProfiles.IsPreset(change.To)) Preset = preset;
        _running = change;
        _changes.Add((change, false));
    }

    /// <summary>Reads the profile a saved scene names once it can, and follows edits of the one that shows.</summary>
    private void Settle()
    {
        if (_unread is { } name && Profiles.Ready && Profiles.Get(name) is { } profile)
        {
            _unread = null;
            _timeline.Retarget(profile);
        }
        if (_profiles == Profiles.Version) return;
        _profiles = Profiles.Version;
        if (Profiles.Get(_timeline.Blend.Target.Key) is { } edited) _timeline.Retarget(edited);
    }

    private void Follow(float? seconds, Vector3 observer)
    {
        if (_running is { } change && !Transitioning)
        {
            _running = null;
            _changes.Add((change, true));
        }
        _regions.Clear();
        if (_scene?.LoadedWith is { } scenes)
            for (var index = 0; index < scenes.Count; index++) Visit(scenes[index].Root, seconds);
        else if (_scene is not null) Visit(_scene.Root, seconds);
        _observer = observer;
        _view = At(observer);
        WeatherRegion? inside = null;
        foreach (var (region, _) in _regions)
            if (region.WeightAt(observer) >= 0.5f) inside = region;
        if (ReferenceEquals(inside, Region)) return;
        Region = inside;
        _regionChanged = true;
    }

    private void Visit(Node node, float? seconds)
    {
        if (!node.Visible) return;
        if (node.Runtime.WeatherRegion is { } region && region.Follow(Profiles, seconds))
        {
            var settings = region.Settings;
            var index = _regions.Count;
            while (index > 0 && _regions[index - 1].Settings.Priority > settings.Priority) index--;
            _regions.Insert(index, (region, settings));
        }
        var children = node.Children;
        for (var index = 0; index < children.Count; index++) Visit(children[index], seconds);
    }
}
