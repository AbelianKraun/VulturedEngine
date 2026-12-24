namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    public static bool IsSurfaceType(string key) => key.EndsWith(SurfaceType.Extension, StringComparison.OrdinalIgnoreCase);

    public string[] ListSurfaceTypes() => Directory.Exists(directory) ? ListFiles().Where(IsSurfaceType).ToArray() : [];

    public SurfaceType ReadSurfaceType(string key)
    {
        if (!IsSurfaceType(key)) throw new ArgumentException($"Expected an Assets path ending in {SurfaceType.Extension}.");
        using var reader = new StreamReader(Open(key));
        return SurfaceType.Parse(reader.ReadToEnd());
    }

    public void WriteSurfaceType(string key, SurfaceType type, bool overwrite)
    {
        if (!IsSurfaceType(key)) throw new ArgumentException($"Expected an Assets path ending in {SurfaceType.Extension}.");
        type.Validate();
        foreach (var sounds in new[] { type.Footsteps, type.Impacts, type.Slides, type.Breaks }) ValidateSounds(sounds);
        ValidatePrefab(type.ImpactPrefab);
        ValidatePrefab(type.FootstepPrefab);
        ValidatePrefab(type.BreakPrefab);
        ValidateDecal(type.ImpactDecal);
        var path = TextureFile(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, type.ToJson(), overwrite);
        _ = Metadata(key);
    }

    /// <summary>Whether what the responses of a scene name is there.</summary>
    public void ValidateSurfaceEffects(SurfaceEffectSettings settings)
    {
        settings.Validate();
        foreach (var response in settings.Responses)
        {
            if (response.Sounds is { } sounds) ValidateSounds(sounds);
            ValidatePrefab(response.Prefab);
            ValidateDecal(response.Decal);
        }
    }

    private void ValidateSounds(SurfaceSoundSet sounds)
    {
        foreach (var clip in sounds.Clips)
        {
            if (!IsAudio(clip)) throw new ArgumentException($"'{clip}' is not a sound file. Use WAV, OGG, MP3, FLAC, Opus or M4A.");
            Present(clip);
        }
    }

    private void ValidatePrefab(string? key)
    {
        if (string.IsNullOrEmpty(key)) return;
        if (!IsPrefab(key)) throw new ArgumentException($"'{key}' is not a prefab.");
        Present(key);
    }

    private void ValidateDecal(SurfaceDecal? decal)
    {
        if (decal?.AlbedoTexture is { Length: > 0 } albedo) ValidateImage(albedo);
        if (decal?.NormalTexture is { Length: > 0 } normal) ValidateImage(normal);
    }

    private void Present(string key)
    {
        if (!File.Exists(TextureFile(key))) throw new FileNotFoundException($"'{key}' was not found in Assets.");
    }
}
