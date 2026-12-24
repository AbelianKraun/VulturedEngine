namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    public static bool IsRagdoll(string key) => key.EndsWith(RagdollProfile.Extension, StringComparison.OrdinalIgnoreCase);

    public string[] ListRagdolls() => Directory.Exists(directory) ? ListFiles().Where(IsRagdoll).ToArray() : [];

    public RagdollProfile ReadRagdoll(string key)
    {
        if (!IsRagdoll(key)) throw new ArgumentException($"'{key}' is not a ragdoll. Expected an Assets path ending in {RagdollProfile.Extension}.");
        using var reader = new StreamReader(Open(key));
        return RagdollProfile.Parse(reader.ReadToEnd());
    }

    public void WriteRagdoll(string key, RagdollProfile profile, bool overwrite)
    {
        if (!IsRagdoll(key)) throw new ArgumentException($"Expected an Assets path ending in {RagdollProfile.Extension}.");
        profile.Validate();
        var path = TextureFile(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, profile.ToJson(), overwrite);
        _ = Metadata(key);
    }
}
