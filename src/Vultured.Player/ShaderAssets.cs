namespace Vultured.Player;

/// <summary>The custom shaders of a project: <c>.shader.glsl</c> files that materials pick, with their WGSL twins.</summary>
internal sealed partial class ProjectAssets
{
    public static bool IsShaderAsset(string key) => ShaderAsset.Is(key);
    public string[] ListShaders() => Directory.Exists(directory) ? ListFiles().Where(IsShaderAsset).ToArray() : [];

    /// <summary>Whether the project, or the game's package, has the file.</summary>
    internal bool Has(string key) => HasPackedNative(key) || ContainsRaw(key);

    /// <summary>The declarations of a shader asset, with what is wrong in them. Problems carry <paramref name="key"/> and the line.</summary>
    internal ShaderAsset ReadShader(string key)
    {
        if (!IsShaderAsset(key)) throw new ArgumentException($"Expected an Assets path ending in {ShaderAsset.Extension}.");
        return ShaderAsset.Parse(key, ReadText(key));
    }

    internal string ReadText(string key)
    {
        using var reader = new StreamReader(Open(key));
        return reader.ReadToEnd();
    }

    /// <summary>Writes a shader to start from and its WGSL twin.</summary>
    public string CreateShader(string key)
    {
        if (!IsShaderAsset(key)) throw new ArgumentException($"Expected an Assets path ending in {ShaderAsset.Extension}.");
        foreach (var (file, text) in new[] { (key, StarterGlsl), (ShaderAsset.WebTwin(key), StarterWgsl) })
        {
            Workspace.Write(TextureFile(file), text, overwrite: false);
            _ = Metadata(file);
        }
        return key;
    }

    private const string StarterGlsl = """
        // The surface of a material. See docs/SHADERS.md for what SurfaceInput and SurfaceOutput hold.
        #pragma parameter color tint = (1, 0.5, 0.2, 1)
        #pragma parameter float strength = 0.5 range(0, 1)

        void surface(inout SurfaceInput i, inout SurfaceOutput o) {
            o.albedo = mix(o.albedo, parameters.tint.rgb, parameters.strength);
        }

        """;

    private const string StarterWgsl = """
        // The same surface for the browser. The parameters come from the .shader.glsl file.
        fn surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>) {
            (*o).albedo = mix((*o).albedo, parameters.tint.rgb, parameters.strength);
        }

        """;

    /// <summary>Where the renderer reads a shader: the file to watch, or how to read it from the package.</summary>
    internal (string Path, Func<string>? Read) ShaderSource(string key)
    {
        key = key.Replace('\\', '/');
        return pack is null ? (CheckedPath(key), null) : (key, () => ReadText(key));
    }

    /// <summary>Checks values against what the shader declares. A shader that is missing or wrong takes any: its own problem is reported.</summary>
    /// <param name="saved">
    /// What a material file holds already. Those values pass, so that renaming a parameter in the shader does not keep its
    /// materials from being saved; they wait for the shader to declare them again.
    /// </param>
    internal void ValidateShaderParameters(string? shader, ShaderValues? values, ShaderValues? saved = null)
    {
        if (values is null) return;
        foreach (var (name, value) in values)
        {
            if (value.Type == ShaderParameterType.Texture)
            {
                if (value.Image is { Length: > 0 } image) ValidateImage(image);
            }
            else for (var i = 0; i < 4; i++) Range(value.Vector[i], name, float.MinValue);
        }
        if (shader is null || !IsShaderAsset(shader) || !ContainsRaw(shader) || ReadShader(shader) is not { Problems.Length: 0 } asset) return;
        foreach (var (name, value) in values)
        {
            if (saved is not null && saved.TryGetValue(name, out var kept) && kept == value) continue;
            if (asset.Layout.Find(name) is not { Parameter: var parameter })
                throw new ArgumentException($"'{shader}' has no parameter '{name}'. It declares {(asset.Layout.Definitions.Count == 0 ? "none" : string.Join(", ", asset.Layout.Definitions.Select(item => item.Name)))}.");
            if (!value.Fits(parameter.Type)) throw new ArgumentException($"Parameter '{name}' of '{shader}' is a {parameter.Type}, not a {value.Type}.");
        }
    }
}
