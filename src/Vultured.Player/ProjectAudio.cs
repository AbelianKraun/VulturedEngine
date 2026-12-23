namespace Vultured.Player;

internal sealed partial class Workspace
{
    /// <summary>Saves the project's audio mixer; null goes back to the default buses.</summary>
    public ProjectSettings UpdateAudio(AudioMixerSettings? audio)
    {
        audio?.Validate();
        using var locked = Lock();
        var settings = Settings with { Audio = audio };
        SaveSettings(settings);
        return settings;
    }
}

internal sealed partial class ProjectAssets
{
    /// <summary>A sound file, of any format the engine plays.</summary>
    public static bool IsAudio(string key) => IsWav(key) || IsCompressedAudio(key);

    /// <summary>A sound file that only plays as a stream; a WAV can also be loaded whole.</summary>
    public static bool IsCompressedAudio(string key) => Path.GetExtension(key).ToLowerInvariant() is ".ogg" or ".mp3" or ".flac" or ".opus" or ".m4a";

    private static bool IsWav(string key) => key.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens a sound file to play it while it is decoded.</summary>
    /// <exception cref="FileNotFoundException">There is no such file.</exception>
    public AudioStream OpenAudioStream(string key)
    {
        if (!IsAudio(key)) throw new ArgumentException($"'{key}' is not a sound file. Use WAV, OGG, MP3, FLAC, Opus or M4A.");
        // Builds ship a WAV as samples, which need no decoder.
        if (HasPackedNative(key)) return new(ReadAudio(key));
        var path = TextureFile(key);
        return File.Exists(path) ? new(path) : throw new FileNotFoundException($"The sound '{key}' is not in the project or its build.", key);
    }
}
