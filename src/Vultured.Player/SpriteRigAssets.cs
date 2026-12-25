namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    public static bool IsSpriteRig(string key) => key.EndsWith(SpriteRigAsset.Extension, StringComparison.OrdinalIgnoreCase);

    public string[] ListSpriteRigs() => Directory.Exists(directory) ? ListFiles().Where(IsSpriteRig).ToArray() : [];

    public SpriteRigAsset ReadSpriteRig(string key)
    {
        if (!IsSpriteRig(key)) throw new ArgumentException($"Expected an Assets path ending in {SpriteRigAsset.Extension}.");
        using var reader = new StreamReader(Open(key));
        return SpriteRigAsset.Parse(reader.ReadToEnd());
    }

    public void WriteSpriteRig(string key, SpriteRigAsset rig, bool overwrite)
    {
        if (!IsSpriteRig(key)) throw new ArgumentException($"Expected an Assets path ending in {SpriteRigAsset.Extension}.");
        rig.Validate();
        foreach (var image in new[] { rig.Texture, rig.NormalMap, rig.EmissionMap })
            if (image is { Length: > 0 } && !IsImage(image)) throw new ArgumentException($"'{image}' is not an image.");
        var path = TextureFile(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, rig.ToJson(), overwrite);
        _ = Metadata(key);
    }
}
