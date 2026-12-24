namespace Vultured;

public enum GltfContainer
{
    /// <summary>One binary <c>.glb</c> file.</summary>
    Glb,
    /// <summary>A <c>.gltf</c> document with its geometry in a <c>.bin</c> file and its images beside it.</summary>
    Gltf,
}

public enum GltfTextureFormat
{
    /// <summary>PNG and JPEG images stay as they are, unless they are resized. Other images become PNG.</summary>
    Keep,
    Png,
    /// <summary>Smaller, with some loss. An image with transparency stays a PNG, because JPEG has none.</summary>
    Jpeg,
}

/// <summary>Which way an exported model faces. Vultured is Y up and looks along -Z.</summary>
public enum GltfAxes
{
    /// <summary>As in the scene.</summary>
    YUp,
    /// <summary>Turned half a circle around Y, for programs that take +Z as the front, as the glTF specification does.</summary>
    YUpFrontPlusZ,
    /// <summary>Stood up for programs that read the file's axes as they are and take Z as up.</summary>
    ZUp,
}

/// <summary>What <c>App.ExportGltf</c>, the editor and the <c>model_export</c> command write.</summary>
public sealed record GltfExportSettings
{
    public GltfContainer Container { get; init; }
    /// <summary>Keeps the images inside the file, or its <c>.bin</c>, instead of files beside it. Null embeds them in a <c>.glb</c> only.</summary>
    public bool? EmbedTextures { get; init; }
    public GltfTextureFormat TextureFormat { get; init; }
    /// <summary>From 1 to 100.</summary>
    public int JpegQuality { get; init; } = 90;
    /// <summary>The longest side an image keeps, in texels; 0 keeps the full size.</summary>
    public int MaxTextureSize { get; init; }
    /// <summary>Multiplies the size of everything: 100 for a program that works in centimeters.</summary>
    public float Scale { get; init; } = 1;
    public GltfAxes Axes { get; init; }
    /// <summary>Puts the first exported node at the origin instead of its place in the scene.</summary>
    public bool AtOrigin { get; init; }
    /// <summary>Exports nodes with <see cref="Node.Visible"/> off too.</summary>
    public bool IncludeHidden { get; init; }
    public bool Skins { get; init; } = true;
    public bool Animations { get; init; } = true;
    public bool Cameras { get; init; } = true;
    public bool Lights { get; init; } = true;
    /// <summary>Exports the meshes the engine makes from other data: spline roads, tubes and deformed modules, cables and the terrain.</summary>
    public bool ApplyModifiers { get; init; } = true;
    /// <summary>Quads along each side of the exported terrain. A terrain with fewer keeps its own.</summary>
    public int TerrainResolution { get; init; } = 256;
    /// <summary>Side of the image the terrain's layers are baked into; 0 leaves the terrain in one color.</summary>
    public int TerrainTextureSize { get; init; } = 1024;

    internal bool Embeds => EmbedTextures ?? Container == GltfContainer.Glb;
    internal string Extension => Container == GltfContainer.Glb ? ".glb" : ".gltf";

    internal void Validate()
    {
        if (!Enum.IsDefined(Container) || !Enum.IsDefined(TextureFormat) || !Enum.IsDefined(Axes)) throw new ArgumentException("Unknown glTF export option.");
        if (JpegQuality is < 1 or > 100) throw new ArgumentException("The JPEG quality is between 1 and 100.");
        if (MaxTextureSize is < 0 or > 16384) throw new ArgumentException("The largest texture size is between 0 and 16384.");
        if (!float.IsFinite(Scale) || Scale is < 1e-4f or > 1e4f) throw new ArgumentException("The export scale is between 0.0001 and 10000.");
        if (TerrainResolution is < 1 or > 2048) throw new ArgumentException("The terrain resolution is between 1 and 2048.");
        if (TerrainTextureSize is < 0 or > 8192) throw new ArgumentException("The terrain texture size is between 0 and 8192.");
    }
}

/// <summary>What an export holds, and in <see cref="Notes"/> what glTF could not take.</summary>
public sealed record GltfExportReport(int Nodes, int Meshes, int Triangles, int Vertices, int Materials, int Textures, int Skins, int Animations,
    int Cameras, int Lights, long Bytes, IReadOnlyList<ModelNote> Notes);

/// <summary>An exported model in memory. <see cref="Save"/> writes it.</summary>
public sealed class GltfExport
{
    private readonly Func<string, (byte[] Main, Dictionary<string, byte[]> Files)> _named;
    private readonly string _stem;

    /// <param name="named">Writes the model with names for the files beside it that start as asked.</param>
    /// <param name="stem">How they start until <see cref="Save"/> gives the model a name.</param>
    internal GltfExport(Func<string, (byte[] Main, Dictionary<string, byte[]> Files)> named, GltfContainer container, string stem, GltfExportReport report)
    {
        (_named, _stem, Container) = (named, stem, container);
        (Main, Files) = named(stem);
        Report = report with { Bytes = Main.LongLength + Files.Values.Sum(file => file.LongLength) };
    }

    /// <summary>The <c>.glb</c>, or the JSON document of a <c>.gltf</c>.</summary>
    public byte[] Main { get; }
    /// <summary>The files that go beside <see cref="Main"/>, by the name it refers to them with. Empty for a <c>.glb</c> with embedded images.</summary>
    public IReadOnlyDictionary<string, byte[]> Files { get; }
    public GltfContainer Container { get; }
    public GltfExportReport Report { get; }

    /// <summary>
    /// Writes the model and the files beside it, replacing those with the same names, and returns their paths, the model
    /// first. The files beside it are named after it, so that exports share a folder. The browser has no file system, so there it downloads each file.
    /// </summary>
    /// <param name="path">Ends in <c>.glb</c> or <c>.gltf</c>, as <see cref="Container"/> says.</param>
    public string[] Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var extension = Container == GltfContainer.Glb ? ".glb" : ".gltf";
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"The path of this export ends in {extension}, not '{Path.GetExtension(path)}'.", nameof(path));
#if VULTURED_BROWSER
        var name = path.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        var download = Download ?? throw new PlatformNotSupportedException("This page cannot download files.");
        var (main, files) = NamedAfter(name);
        foreach (var (file, bytes) in files) download(file, bytes);
        download(name, main);
        return [name, .. files.Keys];
#else
        var full = Path.GetFullPath(path);
        var folder = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(folder);
        var (main, files) = NamedAfter(full);
        var written = new List<string> { full };
        // The model comes last, so that a file which exists is complete.
        foreach (var (file, bytes) in files)
        {
            written.Add(Path.Combine(folder, file));
            File.WriteAllBytes(written[^1], bytes);
        }
        File.WriteAllBytes(full, main);
        return [.. written];
#endif
    }

    private (byte[] Main, IReadOnlyDictionary<string, byte[]> Files) NamedAfter(string path) =>
        GltfWriter.Stem(path) is var stem && stem == _stem ? (Main, Files) : _named(stem);

    /// <summary>The paths <see cref="Save"/> writes, the model first.</summary>
    internal string[] PathsOf(string path)
    {
        var full = Path.GetFullPath(path);
        return [full, .. Files.Keys.Select(file => Path.Combine(Path.GetDirectoryName(full)!, GltfWriter.Stem(full) + file[_stem.Length..]))];
    }

#if VULTURED_BROWSER
    /// <summary>Gives the player a file to keep. Set by the browser player.</summary>
    internal static Action<string, byte[]>? Download { get; set; }
#endif
}
