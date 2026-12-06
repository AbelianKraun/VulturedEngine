using System.Numerics;

namespace Vultured;

public enum WeatherPreset { Clear, Rain, Snow, Storm }

/// <summary>Normalized weather controls, except wind (m/s) and fog density (inverse metres).</summary>
public readonly record struct WeatherState(
    float CloudCoverage, float CloudDarkness, Vector2 Wind, float Rain, float Snow,
    float Wetness, float SnowCover, float FogDensity, float SunIntensity)
{
    public static WeatherState For(WeatherPreset preset) => preset switch
    {
        WeatherPreset.Clear => new(0.22f, 0.08f, new(1, 0.3f), 0, 0, 0, 0, 0, 1),
        WeatherPreset.Rain => new(0.78f, 0.54f, new(3.2f, 0.8f), 0.82f, 0, 0.88f, 0, 0.009f, 0.38f),
        WeatherPreset.Snow => new(0.67f, 0.32f, new(1.7f, 0.6f), 0, 0.86f, 0.05f, 0.94f, 0.014f, 0.63f),
        WeatherPreset.Storm => new(0.94f, 0.86f, new(6.5f, 1.8f), 1, 0, 1, 0, 0.022f, 0.17f),
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };

    internal static WeatherState Blend(WeatherState a, WeatherState b, float t) => new(
        float.Lerp(a.CloudCoverage, b.CloudCoverage, t), float.Lerp(a.CloudDarkness, b.CloudDarkness, t),
        Vector2.Lerp(a.Wind, b.Wind, t), float.Lerp(a.Rain, b.Rain, t), float.Lerp(a.Snow, b.Snow, t),
        float.Lerp(a.Wetness, b.Wetness, t), float.Lerp(a.SnowCover, b.SnowCover, t),
        float.Lerp(a.FogDensity, b.FogDensity, t), float.Lerp(a.SunIntensity, b.SunIntensity, t));
}

/// <summary>Scene-wide weather simulation. Application advances it using the simulation clock.</summary>
public sealed class WeatherSystem
{
    private readonly Random _random;
    private WeatherState _from;
    private WeatherState _target;
    private float _elapsed;
    private float _duration;
    private float _strikeCountdown = 2.5f;
    private float _flashAge = float.PositiveInfinity;
    private Vector3 _strikePosition;
    private readonly List<ElectricSegment> _bolt = [];
    private readonly List<Vector3> _thunder = [];

    public WeatherSystem(WeatherPreset preset = WeatherPreset.Clear, int seed = 127)
    {
        Seed = seed;
        _random = new Random(seed);
        Preset = preset;
        Current = _from = _target = WeatherState.For(preset);
    }

    public int Seed { get; }
    public WeatherPreset Preset { get; private set; }
    public WeatherState Current { get; private set; }
    public float TransitionSeconds { get; set; } = 3f;

    public void SetPreset(WeatherPreset preset, float? transitionSeconds = null)
    {
        _target = WeatherState.For(preset);
        _from = Current;
        if (preset == WeatherPreset.Storm && Preset != preset) _strikeCountdown = 2.5f;
        Preset = preset;
        _elapsed = 0;
        var duration = transitionSeconds ?? TransitionSeconds;
        _duration = float.IsFinite(duration) ? Math.Max(0, duration) : 0;
        if (_duration == 0) Current = _target;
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

    public void Update(float deltaSeconds, Vector3 observer)
    {
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0) return;
        var previousWind = Current.Wind;
        if (_elapsed < _duration)
        {
            _elapsed = Math.Min(_duration, _elapsed + deltaSeconds);
            var t = _elapsed / _duration;
            Current = WeatherState.Blend(_from, _target, t * t * (3 - 2 * t));
        }

        WindOffset += (previousWind + Current.Wind) * (0.5f * deltaSeconds);
        _flashAge += deltaSeconds;
        if (Preset != WeatherPreset.Storm || Current.Rain < 0.75f) return;
        _strikeCountdown -= deltaSeconds;
        if (_strikeCountdown > 0) return;
        _strikeCountdown = 5 + _random.NextSingle() * 7;
        var angle = _random.NextSingle() * MathF.Tau;
        var distance = 48 + _random.NextSingle() * 120;
        var end = new Vector3(observer.X + MathF.Cos(angle) * distance, observer.Y - 2, observer.Z + MathF.Sin(angle) * distance);
        Strike(end + new Vector3(12, 95, -9), end);
    }
}
