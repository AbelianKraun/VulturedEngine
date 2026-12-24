namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    public static bool IsFracture(string key) => key.EndsWith(FractureData.Extension, StringComparison.OrdinalIgnoreCase);

    public FractureData ReadFracture(string key)
    {
        if (!IsFracture(key)) throw new ArgumentException($"'{key}' is not a fracture. Expected an Assets path ending in {FractureData.Extension}.");
        using var stream = Open(key);
        return FractureData.Read(stream);
    }

    public void WriteFracture(string key, FractureData fracture, bool overwrite)
    {
        if (!IsFracture(key)) throw new ArgumentException($"Expected an Assets path ending in {FractureData.Extension}.");
        var path = TextureFile(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporary, fracture.ToBytes());
            File.Move(temporary, path, overwrite);
        }
        finally { File.Delete(temporary); }
        _ = Metadata(key);
    }

    /// <summary>Where the pieces of a mesh go: beside its model, or in a folder of their own for a built-in shape.</summary>
    public static string FractureKey(string mesh)
    {
        if (mesh.StartsWith("glb:", StringComparison.Ordinal) && mesh.IndexOf('#') is var end && end > 4)
            return $"{Path.ChangeExtension(mesh[4..end], null)}_{Safe(mesh[(end + 1)..])}{FractureData.Extension}";
        return $"Fractures/{Safe(mesh[(mesh.IndexOf(':') + 1)..]).ToLowerInvariant()}{FractureData.Extension}";

        static string Safe(string name) => string.Concat(name.Select(static letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_' ? letter : '_')).Trim('_');
    }
}
