using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

// Custom shaders on WebGPU: the WGSL twin of a shader asset goes into a copy of mesh.wgsl with pipelines of its own.
internal sealed partial class WebGpuRenderer
{
    /// <summary>The pipelines of a shader for one kind of surface. <see cref="Id"/> is 0 for the engine's own surface.</summary>
    private sealed class WebPipelines { public int Id; public bool Ready; }

    private readonly record struct SurfaceKind(bool Blended, bool Mirrored, bool Outlined);

    private static readonly Dictionary<(string Key, SurfaceKind Kind), WebPipelines> Shaders = [];
    /// <summary>The settings a custom shader draws over, without the features whose bindings it takes.</summary>
    private static readonly ConditionalWeakTable<SurfaceSettings, SurfaceSettings> PlainSurfaces = [];

    /// <summary>A shader asset and its twin in the package; the twin is null without one.</summary>
    private readonly Dictionary<string, (ShaderAsset? Asset, string? Twin)> _shaderAssets = new(StringComparer.Ordinal);

    internal ShaderAsset? ShaderAsset(string key) => ReadShader(key).Asset;

    private (ShaderAsset? Asset, string? Twin) ReadShader(string key)
    {
        if (_shaderAssets.TryGetValue(key, out var shader)) return shader;
        if (Text(key) is { } source)
        {
            var twin = Text(Vultured.ShaderAsset.WebTwin(key));
            if (twin is null)
                Log.Warning($"The browser draws '{key}' as a plain surface: it needs a WGSL twin, '{Vultured.ShaderAsset.WebTwin(key)}'.");
            shader = (Vultured.ShaderAsset.Parse(key, source), twin);
        }
        else Log.Warning($"The shader '{key}' is not in the game package.");
        return _shaderAssets[key] = shader;

        string? Text(string name)
        {
            if (!assets.Contains(name)) return null;
            using var reader = new StreamReader(assets.Open(name));
            return reader.ReadToEnd();
        }
    }

    /// <summary>
    /// The pipelines that draw a shader asset, 0 for the engine's own surface when it has no twin, or null while the browser
    /// compiles them. A twin that does not compile logs why and draws the error pattern.
    /// </summary>
    private int? CustomShader(string key, SurfaceKind kind)
    {
        if (!Shaders.TryGetValue((key, kind), out var pipelines))
        {
            Shaders[(key, kind)] = pipelines = new();
            if (ReadShader(key) is { Asset: { } asset, Twin: { } twin }) pipelines.Id = AddShader(key, WebShader.Module(asset, twin), WebShader.SourceMarker, kind.Blended, kind.Mirrored, kind.Outlined);
            else pipelines.Ready = true;
        }
        if (pipelines.Ready) return pipelines.Id;
        if (ShaderState(pipelines.Id) is not { } problem) return null;
        pipelines.Ready = true;
        if (problem.Length == 0) return pipelines.Id;
        var file = Vultured.ShaderAsset.WebTwin(key);
        Log.Write(LogLevel.Error, string.Join('\n', problem.Replace(WebShader.Prefix, "").Split('\n').Select(line => $"{file}:{line}")), new(LogTopic.Shader, File: file));
        pipelines.Ready = false;
        pipelines.Id = AddShader("error", WebShader.Module(Vultured.ShaderAsset.Parse("error", ""), WebShader.ErrorSource), WebShader.SourceMarker,
            kind.Blended, kind.Mirrored, kind.Outlined);
        return null;
    }

    private static SurfaceSettings PlainSurface(SurfaceSettings surface) => PlainSurfaces.GetValue(surface, authored => authored with
    {
        Graph = null, HeightMap = null, ToonRamp = null, Projection = TextureProjection.Uv,
    });

    private void UseShader(int shader, ShaderParameters parameters)
    {
        var textures = new int[ShaderParameters.MaxTextures];
        var set = parameters.Textures;
        for (var i = 0; i < textures.Length; i++)
            if (set[i] is { IsDisposed: false } texture) textures[i] = TextureId(assets, texture);
        UseShader(shader, parameters.Data, textures);
    }

    private static void ForgetShaders()
    {
        Shaders.Clear();
        (_terrainShader, _terrainShaderReady) = (0, false);
    }

    /// <summary>Starts compiling a module: mesh.wgsl with <paramref name="code"/> in it.</summary>
    [JSImport("addShader", "vulturedWeb")]
    private static partial int AddShader(string name, string code, string marker, bool blended, bool mirrored, bool outlined);
    /// <summary>Null while the shader compiles, empty once it draws, or its errors, a line each, from the line number on.</summary>
    [JSImport("shaderState", "vulturedWeb")]
    private static partial string? ShaderState(int shader);
    /// <summary>The next <c>drawMesh</c> draws with this shader.</summary>
    [JSImport("useShader", "vulturedWeb")]
    private static partial void UseShader(int shader, byte[] parameters, int[] textures);
}
