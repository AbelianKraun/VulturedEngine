namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    public static bool IsTileset(string key) => key.EndsWith(Tileset.Extension, StringComparison.OrdinalIgnoreCase);

    public Tileset ReadTileset(string key)
    {
        if (!IsTileset(key)) throw new ArgumentException($"Expected an Assets path ending in {Tileset.Extension}.");
        using var reader = new StreamReader(Open(key));
        return Tileset.Parse(reader.ReadToEnd());
    }

    public void WriteTileset(string key, Tileset tileset, bool overwrite)
    {
        if (!IsTileset(key)) throw new ArgumentException($"Expected an Assets path ending in {Tileset.Extension}.");
        tileset.Validate();
        if (tileset.Texture is { Length: > 0 } texture) ValidateImage(texture);
        if (tileset.NormalMap is { Length: > 0 } normal) ValidateImage(normal);
        Workspace.Write(TextureFile(key), tileset.ToJson(), overwrite);
        _ = Metadata(key);
    }
}
