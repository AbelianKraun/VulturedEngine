namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    public static bool IsLightProfile(string key) => key.EndsWith(LightProfile.Extension, StringComparison.OrdinalIgnoreCase);

    public string[] ListLightProfiles() => Directory.Exists(directory) ? ListFiles().Where(IsLightProfile).ToArray() : [];

    /// <summary>The profile of an <c>.ies</c> file under Assets, or one of the engine's <see cref="LightProfile.BuiltInKeys"/>.</summary>
    public LightProfile ReadLightProfile(string key)
    {
        if (LightProfile.IsBuiltIn(key)) return LightProfile.BuiltIn(key);
        if (!IsLightProfile(key)) throw new ArgumentException($"Expected an Assets path ending in {LightProfile.Extension}.");
        using var stream = Open(key);
        return LightProfile.Load(stream);
    }

    public string ImportLightProfile(string source, string? name)
    {
        if (!IsLightProfile(source)) throw new ArgumentException($"Expected a photometric file ending in {LightProfile.Extension}.");
        name ??= Path.GetFileNameWithoutExtension(source);
        Workspace.CheckName(name);
        return ImportFile(source, name: name);
    }
}
