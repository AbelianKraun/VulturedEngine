using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Silk.NET.Shaderc;

namespace Vultured.Editor;

/// <summary>What a build did with its shaders.</summary>
/// <param name="Count">Custom shaders and surface graphs compiled into the package.</param>
/// <param name="Stages">Compiled stages in the package; shaders with the same text share them.</param>
/// <param name="Compiler">Whether the player still carries the GLSL compiler.</param>
internal sealed record BuildShaders(int Count, int Stages, bool Compiler);

/// <summary>
/// Compiles the custom shaders and surface graphs a build uses, so that the player finds each one ready in its package.
/// The engine's own shaders are compiled when the engine is built.
/// </summary>
internal static class ShaderCook
{
    /// <summary>The script calls that compile GLSL no build can know, and the type of the graphs scripts build.</summary>
    private static readonly HashSet<string> RuntimeCalls = new(StringComparer.Ordinal) { "CreateCustomMaterial", "CreateCustomPostPass", "CreateGraphMaterial" };
    private static readonly HashSet<string> ShaderCalls = new(StringComparer.Ordinal) { "CreateShaderMaterial", "set_Shader" };

    /// <summary>The shader assets among <paramref name="assets"/> and the graphs of the materials and Surface components, each once.</summary>
    /// <exception cref="InvalidDataException">One does not compile; the message has its file and line.</exception>
    public static BuildShaders Desktop(IEnumerable<BuildAsset> assets, IEnumerable<SceneFile> content, ProjectAssets source, byte[]? scripts,
        CookCache cache, IDictionary<string, string> entries, CancellationToken token)
    {
        var files = assets.Select(asset => asset.Key).Where(ProjectAssets.IsShaderAsset).Distinct(StringComparer.Ordinal).ToArray();
        var before = entries.Count;
        foreach (var key in files) Cook("Assets/" + key, asset => CustomShaderTemplate.Stages(asset, ShaderAsset.Parse(asset, source.ReadShader(key).Source)));
        var graphs = Graphs(assets, content, source).ToArray();
        foreach (var (graph, owner) in graphs) Cook(owner, _ => CustomShaderTemplate.Stages(graph.Compile(), new ShaderLayout([]), unlit: false));
        var calls = Calls(scripts);
        if (files.Length > 0 || calls.Overlaps(ShaderCalls)) Cook("error pattern", _ => CustomShaderTemplate.ErrorStages);
        return new(files.Length + graphs.Length, entries.Count - before, calls.Overlaps(RuntimeCalls) || calls.Contains(nameof(SurfaceGraph)));

        void Cook(string file, Func<string, (string Name, ShaderKind Kind, string Glsl)[]> stages)
        {
            try
            {
                foreach (var (name, kind, glsl) in stages(file))
                {
                    token.ThrowIfCancellationRequested();
                    using var input = new MemoryStream(ShaderCache.Input(glsl, kind));
                    entries.TryAdd(PackageEntries.ShaderEntry(ShaderCache.Key(glsl, kind)), cache.Get("Shader", input,
                        (_, output) => output.Write(ShaderCompiler.CompileSource(glsl, kind, $"{Path.GetFileName(file)} ({name})", file))));
                }
            }
            catch (Exception error) when (error is VulkanException or ArgumentException)
            {
                throw new InvalidDataException($"The build stopped at a shader that does not compile. {error.Message.TrimEnd()}", error);
            }
        }
    }

    /// <summary>
    /// What is wrong in a shader asset and in its WGSL twin: the file under the project, and its errors with their lines.
    /// Compiled stages go to <see cref="ShaderCache"/>, so a shader that did not change costs nothing.
    /// </summary>
    public static IEnumerable<(string File, string Errors)> Check(string key, ProjectAssets source)
    {
        var file = "Assets/" + key;
        var shader = ShaderAsset.Parse(file, source.ReadText(key));
        string? errors = null;
        try
        {
            foreach (var (name, kind, glsl) in CustomShaderTemplate.Stages(file, shader))
                _ = ShaderCompiler.CompileSource(glsl, kind, $"{Path.GetFileName(file)} ({name})", file);
        }
        catch (Exception error) when (error is VulkanException or ArgumentException) { errors = error.Message; }
        if (errors is not null) yield return (file, errors);
        else if (source.Has(ShaderAsset.WebTwin(key)) && WebShader.Problems(shader, source.ReadText(ShaderAsset.WebTwin(key))).ToArray() is { Length: > 0 } web)
            yield return (ShaderAsset.WebTwin(file), string.Join('\n', web));
    }

    /// <summary>Checks the WGSL twins a web build packs, and warns about each shader without one.</summary>
    /// <exception cref="InvalidDataException">A shader or its twin is wrong; the message has its file and line.</exception>
    public static IEnumerable<BuildWarning> Web(IEnumerable<BuildAsset> assets, IReadOnlyList<SceneFile> content, ProjectAssets source)
    {
        foreach (var key in assets.Select(asset => asset.Key).Where(ProjectAssets.IsShaderAsset).Distinct(StringComparer.Ordinal))
        {
            var shader = ShaderAsset.Parse("Assets/" + key, source.ReadShader(key).Source);
            var problems = source.Has(ShaderAsset.WebTwin(key)) ? [.. shader.Problems, .. WebShader.Problems(shader, source.ReadText(ShaderAsset.WebTwin(key)))] : shader.Problems;
            if (problems.Length > 0) throw new InvalidDataException($"The build stopped at a shader that does not compile. {string.Join('\n', problems)}");
        }
        foreach (var warning in WebWarnings(assets, content, source)) yield return warning;
    }

    internal static IEnumerable<BuildWarning> WebWarnings(IEnumerable<BuildAsset> assets, IReadOnlyList<SceneFile> content, ProjectAssets source)
    {
        foreach (var key in assets.Select(asset => asset.Key).Where(ProjectAssets.IsShaderAsset).Distinct(StringComparer.Ordinal))
        {
            if (source.Has(ShaderAsset.WebTwin(key))) continue;
            var (scene, node) = content.SelectMany(file => SceneEditing.Traverse(file.Scene.Root).Select(node => (file, node)))
                .FirstOrDefault(entry => ShaderOf(entry.node, source) == key);
            yield return new((scene ?? content[0]).Name, "Custom shader",
                $"The browser draws '{key}' as a plain surface. Write its functions in WGSL in '{ShaderAsset.WebTwin(key)}', beside it; the parameters come from the GLSL file.", node?.Name, node?.Id);
        }
    }

    private static string? ShaderOf(Node node, ProjectAssets source) => Surface(node, source)?.Shader;

    internal static SurfaceSettings? Surface(Node node, ProjectAssets source) => node.Components is not { } components ? null
        : components.Surface ?? (components.MeshRenderer?.Material is { } key && key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal)
            ? source.ReadMaterial(key[MaterialAssets.Prefix.Length..]) : null);

    private static IEnumerable<(SurfaceGraph Graph, string Owner)> Graphs(IEnumerable<BuildAsset> assets, IEnumerable<SceneFile> content, ProjectAssets source) =>
        assets.Where(asset => ProjectAssets.IsMaterial(asset.Key)).Select(asset => (Surface: (SurfaceSettings?)source.ReadMaterial(asset.Key), Owner: "Assets/" + asset.Key))
            .Concat(content.SelectMany(file => SceneEditing.Traverse(file.Scene.Root).Where(node => node.Components?.Surface is not null)
                .Select(node => (Surface: node.Components!.Surface, Owner: $"The surface graph of '{node.Name}' in {file.Name}"))))
            .Where(entry => entry.Surface is { Graph: not null, Shader: null })
            .Select(entry => (Graph: entry.Surface!.Graph!, entry.Owner))
            .DistinctBy(entry => Text(entry.Graph), StringComparer.Ordinal);

    // A graph that is wrong stands for itself: cooking it reports why.
    private static string Text(SurfaceGraph graph)
    {
        try { return graph.Compile(); }
        catch (ArgumentException) { return Guid.NewGuid().ToString(); }
    }

    /// <summary>The members of other assemblies the scripts use, and <c>SurfaceGraph</c> when they name that type.</summary>
    private static HashSet<string> Calls(byte[]? scripts)
    {
        var calls = new HashSet<string>(StringComparer.Ordinal);
        if (scripts is null) return calls;
        using var file = new PEReader(new MemoryStream(scripts, writable: false));
        var metadata = file.GetMetadataReader();
        foreach (var member in metadata.MemberReferences) calls.Add(metadata.GetString(metadata.GetMemberReference(member).Name));
        foreach (var type in metadata.TypeReferences)
            if (metadata.GetTypeReference(type) is var reference && metadata.StringComparer.Equals(reference.Namespace, nameof(Vultured))
                && metadata.StringComparer.Equals(reference.Name, nameof(SurfaceGraph))) calls.Add(nameof(SurfaceGraph));
        return calls;
    }
}
