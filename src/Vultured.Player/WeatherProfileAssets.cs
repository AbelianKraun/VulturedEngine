namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    public static bool IsWeatherProfile(string key) => key.EndsWith(WeatherProfile.Extension, StringComparison.OrdinalIgnoreCase);

    public string[] ListWeatherProfiles() => Directory.Exists(directory) ? ListFiles().Where(IsWeatherProfile).ToArray() : [];

    public WeatherProfile ReadWeatherProfile(string key)
    {
        if (!IsWeatherProfile(key)) throw new ArgumentException($"'{key}' is not a weather profile. Expected a preset or an Assets path ending in {WeatherProfile.Extension}.");
        using var reader = new StreamReader(Open(key));
        return WeatherProfile.Parse(reader.ReadToEnd());
    }

    public void WriteWeatherProfile(string key, WeatherProfile profile, bool overwrite)
    {
        if (!IsWeatherProfile(key)) throw new ArgumentException($"Expected an Assets path ending in {WeatherProfile.Extension}.");
        profile.Validate();
        ValidateSounds(new() { Clips = [.. profile.Sounds.Select(sound => sound.Clip)] });
        var path = TextureFile(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, profile.ToJson(), overwrite);
        _ = Metadata(key);
    }
}
