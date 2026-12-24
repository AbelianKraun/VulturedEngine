using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>Which shape the clouds of a weather have.</summary>
public enum WeatherClouds
{
    /// <summary>The scene's own, <see cref="Lighting.CumulusClouds"/>.</summary>
    Scene,
    /// <summary>One flat, broken layer.</summary>
    Layered,
    /// <summary>Rounded towers with a flat base. The browser draws the layer.</summary>
    Cumulus,
}

/// <summary>A sound a weather plays everywhere for as long as it lasts, such as rain or wind. It loops and fades with the weather.</summary>
public sealed record WeatherSound
{
    /// <summary>Asset key of the sound.</summary>
    public string Clip { get; init; } = "";
    /// <summary>Volume while the weather is at full strength.</summary>
    public float Volume { get; init; } = 1;
    /// <summary>The mixer bus the sound plays on.</summary>
    public string Bus { get; init; } = AudioMixer.SfxBus;
}

/// <summary>
/// A named weather: every value of a <see cref="WeatherState"/> and the sounds that go with it. Saved as a <c>.weather</c>
/// asset; a script can also make one with <see cref="WeatherProfiles.Register"/>. A scene blends from one to the next
/// through <see cref="WeatherSystem"/>, and Weather region components hold one for a place.
/// </summary>
public sealed record WeatherProfile
{
    public const string Extension = ".weather";

    /// <summary>The asset key, registered name or preset name it was found by. Empty for one a script passes directly.</summary>
    [JsonIgnore]
    public string Key { get; internal init; } = "";

    /// <summary>Share of the sky with clouds, 0 to 1.</summary>
    public float CloudCoverage { get; init; } = 0.22f;
    /// <summary>How dark and dense the clouds are, 0 to 1. The sky behind them dims with it.</summary>
    public float CloudDarkness { get; init; } = 0.08f;
    public WeatherClouds Clouds { get; init; }
    /// <summary>Wind in m/s along world X and Z. The clouds drift with it, and so do their shadows.</summary>
    public Vector2 Wind { get; init; } = new(1, 0.3f);
    /// <summary>Added to the <see cref="WindSettings.Gustiness"/> of the scene.</summary>
    public float Gustiness { get; init; }
    /// <summary>Amount of rain, 0 to 1.</summary>
    public float Rain { get; init; }
    /// <summary>Amount of falling snow, 0 to 1.</summary>
    public float Snow { get; init; }
    /// <summary>How wet open surfaces are, 0 to 1.</summary>
    public float Wetness { get; init; }
    /// <summary>How much water stands on level wet surfaces, 0 to 1.</summary>
    public float Puddles { get; init; } = 1;
    /// <summary>How much snow lies on open surfaces, 0 to 1.</summary>
    public float SnowCover { get; init; }
    /// <summary>Fog in inverse metres. It only thickens the scene's own fog.</summary>
    public float FogDensity { get; init; }
    /// <summary>Share of the sunlight that comes through, 0 to 1.</summary>
    public float SunIntensity { get; init; } = 1;
    /// <summary>Multiplies the colour of the sky and its light, linear RGB.</summary>
    public Vector3 SkyTint { get; init; } = Vector3.One;
    /// <summary>Makes the picture brighter or darker, in stops.</summary>
    public float ExposureOffset { get; init; }
    /// <summary>Lightning strikes per minute around the camera.</summary>
    public float LightningRate { get; init; }
    public WeatherSound[] Sounds { get; init; } = [];

    /// <summary>The profile a preset stands for. Its <see cref="Key"/> is the preset's name.</summary>
    public static WeatherProfile From(WeatherPreset preset) => From(WeatherState.For(preset)) with { Key = preset.ToString() };

    /// <summary>A profile with the values of <paramref name="state"/> and no sounds, such as one of <see cref="WeatherSystem.Current"/>.</summary>
    public static WeatherProfile From(WeatherState state) => new()
    {
        CloudCoverage = state.CloudCoverage, CloudDarkness = state.CloudDarkness, Clouds = state.Clouds, Wind = state.Wind, Gustiness = state.Gustiness,
        Rain = state.Rain, Snow = state.Snow, Wetness = state.Wetness, Puddles = state.Puddles, SnowCover = state.SnowCover, FogDensity = state.FogDensity,
        SunIntensity = state.SunIntensity, SkyTint = state.SkyTint, ExposureOffset = state.ExposureOffset, LightningRate = state.LightningRate,
    };

    /// <summary>The values without the sounds.</summary>
    [JsonIgnore]
    public WeatherState State => new(CloudCoverage, CloudDarkness, Wind, Rain, Snow, Wetness, SnowCover, FogDensity, SunIntensity)
    {
        Clouds = Clouds, Gustiness = Gustiness, Puddles = Puddles, SkyTint = SkyTint, ExposureOffset = ExposureOffset, LightningRate = LightningRate,
    };

    /// <exception cref="InvalidDataException">The text is not a weather profile.</exception>
    public static WeatherProfile Parse(string json)
    {
        try
        {
            var profile = JsonSerializer.Deserialize(json, WeatherJson.Default.WeatherProfile) ?? throw new InvalidDataException("The weather profile is empty.");
            profile.Validate();
            return profile;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"The weather profile cannot be read. {error.Message}", error);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, WeatherJson.Default.WeatherProfile);

    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public void Validate()
    {
        if (!Enum.IsDefined(Clouds)) throw new ArgumentException("Choose a valid cloud type.");
        Share(CloudCoverage, "cloud coverage");
        Share(CloudDarkness, "cloud darkness");
        Share(Rain, "rain");
        Share(Snow, "snow");
        Share(Wetness, "wetness");
        Share(Puddles, "puddles");
        Share(SnowCover, "snow cover");
        Share(SunIntensity, "sun intensity");
        Share(Gustiness, "gustiness");
        if (!float.IsFinite(Wind.LengthSquared())) throw new ArgumentException("The wind must be finite.");
        if (!(FogDensity >= 0) || !float.IsFinite(FogDensity)) throw new ArgumentException("The fog density cannot be negative.");
        if (!(LightningRate is >= 0 and <= 600)) throw new ArgumentException("The lightning rate goes from 0 to 600 strikes per minute.");
        if (!(ExposureOffset is >= -10 and <= 10)) throw new ArgumentException("The exposure offset goes from -10 to 10 stops.");
        if (!(SkyTint is { X: >= 0, Y: >= 0, Z: >= 0 }) || !float.IsFinite(SkyTint.LengthSquared())) throw new ArgumentException("The sky tint cannot be negative.");
        if (Sounds is null || Sounds.Any(sound => sound is null || string.IsNullOrWhiteSpace(sound.Clip))) throw new ArgumentException("Every sound needs a clip.");
        if (Sounds.Any(sound => string.IsNullOrWhiteSpace(sound.Bus))) throw new ArgumentException("Every sound needs a mixer bus.");
        if (Sounds.Any(sound => !(sound.Volume >= 0) || !float.IsFinite(sound.Volume))) throw new ArgumentException("The volume of a sound cannot be negative.");

        static void Share(float value, string name)
        {
            if (!(value is >= 0 and <= 1)) throw new ArgumentException($"The {name} goes from 0 to 1.");
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true, WriteIndented = true, IncludeFields = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WeatherProfile))]
internal sealed partial class WeatherJson : JsonSerializerContext;

/// <summary>
/// The weather profiles a scene can name: assets, names a script registered, and the four presets as <c>Clear</c>,
/// <c>Rain</c>, <c>Snow</c> and <c>Storm</c>.
/// </summary>
public sealed class WeatherProfiles
{
    private readonly Dictionary<string, WeatherProfile> _registered = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WeatherProfile?> _loaded = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, WeatherProfile> Presets =
        Enum.GetValues<WeatherPreset>().ToDictionary(preset => preset.ToString(), WeatherProfile.From, StringComparer.Ordinal);

    internal WeatherProfiles() { }

    /// <summary>The scene whose host reads the assets.</summary>
    internal Scene? Scene { get; set; }

    /// <summary>Whether assets can be read yet.</summary>
    internal bool Ready => Scene?.ResolveWeatherProfile is not null;

    /// <summary>Changes when a name means something else.</summary>
    internal int Version { get; private set; }

    /// <summary>The names scripts registered.</summary>
    public IReadOnlyCollection<string> Registered => _registered.Keys;

    internal static bool IsPreset(string name) => Presets.ContainsKey(name);

    /// <summary>The profile with a registered name, an asset key or a preset's name, or null. A name that means nothing is logged once.</summary>
    public WeatherProfile? Get(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (_registered.TryGetValue(name, out var profile) || Presets.TryGetValue(name, out profile) || _loaded.TryGetValue(name, out profile)) return profile;
        // Whoever reads assets is not there yet, so nothing is known about the name.
        if (Scene?.ResolveWeatherProfile is not { } resolve) return null;
        try { profile = resolve(name); }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException)
        {
            Log.Write(LogLevel.Warning, $"Weather profile '{name}': {error.Message}", new(LogTopic.Game));
            return _loaded[name] = null;
        }
        if (profile is null) Log.Write(LogLevel.Warning, $"There is no weather profile '{name}'.", new(LogTopic.Game));
        return _loaded[name] = profile is null ? null : profile with { Key = name };
    }

    /// <summary>
    /// Gives a profile a name for schedules, regions and <see cref="WeatherSystem.SetProfile(string, float?)"/>, or replaces what a
    /// name, an asset key or a preset stands for. Weather that already shows the name changes at once.
    /// </summary>
    /// <returns>The registered copy, with its <see cref="WeatherProfile.Key"/>.</returns>
    /// <exception cref="ArgumentException">The name is empty or a value of the profile is out of range.</exception>
    public WeatherProfile Register(string name, WeatherProfile profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        Version++;
        return _registered[name] = profile with { Key = name };
    }

    /// <summary>Forgets a registered name. A name that is also an asset key or a preset means that again.</summary>
    public bool Remove(string name)
    {
        if (!_registered.Remove(name)) return false;
        Version++;
        return true;
    }

    /// <summary>Reads the assets again when they are next used.</summary>
    internal void Reload()
    {
        _loaded.Clear();
        Version++;
    }
}
