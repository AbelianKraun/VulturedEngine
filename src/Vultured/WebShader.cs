using System.Text.RegularExpressions;

namespace Vultured;

/// <summary>
/// The WGSL twin of a shader asset, which the browser player draws it with: a file with the same functions as the GLSL
/// one, whose parameters come from there. Nothing the engine ships turns GLSL into WGSL, so the project provides it.
/// </summary>
internal static partial class WebShader
{
    /// <summary>First binding of the parameters in the browser's draw group; webgpu.js has the same number.</summary>
    internal const int FirstBinding = 160;
    /// <summary>The line of the browser's module before the first line of the twin.</summary>
    internal const string SourceMarker = "// USER_SOURCE";
    /// <summary>Put before the twin's own names, so that they never meet one of the engine's module.</summary>
    internal const string Prefix = "user_";

    /// <summary>Drawn in place of a twin that does not compile, as error_surface.glsl on desktop.</summary>
    internal const string ErrorSource = """
        fn surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>) {
            let cell = floor((*i).worldPosition * 4.0 + 0.001);
            let sum = cell.x + cell.y + cell.z;
            (*o).albedo = mix(vec3f(1.0, 0.0, 1.0), vec3f(0.01), sum - 2.0 * floor(sum * 0.5));
            (*o).emissive = vec3f(0.0);
            (*o).alpha = 1.0;
        }
        """;

    private const string SurfaceSignature = "fn surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>)",
        OffsetSignature = "fn vertexOffset(i: VertexInput) -> vec3f", UvSignature = "fn vertexUv(i: VertexInput, uv: vec2f) -> vec2f";

    /// <summary>What the browser's mesh.wgsl holds between its CUSTOM_SHADER lines to draw with this twin.</summary>
    public static string Module(ShaderAsset asset, string twin)
    {
        var names = Declarations(twin).Concat(asset.Layout.Definitions.Where(item => item.Type == ShaderParameterType.Texture)
            .SelectMany(item => new[] { item.Name, item.Name + "Sampler" })).ToHashSet(StringComparer.Ordinal);
        // Declarations of the parameters come last in the text before the twin, so that its own first line is known.
        return $$"""
            const CUSTOM_SURFACE = true;
            const CUSTOM_UNLIT = {{(asset.Unlit ? "true" : "false")}};
            fn shaderTime() -> f32 { return frame.cloud_wind.z; }
            fn custom_surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>) { {{(Has(twin, "surface") ? Prefix + "surface(i, o);" : "")}} }
            fn custom_offset(i: VertexInput) -> vec3f { return {{(Has(twin, "vertexOffset") ? Prefix + "vertexOffset(i)" : "vec3f(0)")}}; }
            fn custom_uv(i: VertexInput, uv: vec2f) -> vec2f { return {{(Has(twin, "vertexUv") ? Prefix + "vertexUv(i, uv)" : "uv")}}; }
            {{asset.Layout.WebDeclarations(FirstBinding, Prefix)}}
            {{SourceMarker}}

            """.ReplaceLineEndings("\n") + Identifier().Replace(twin.ReplaceLineEndings("\n"), word => names.Contains(word.Value) ? Prefix + word.Value : word.Value) + "\n";
    }

    /// <summary>
    /// What keeps the twin from standing in for the GLSL file, as <c>file:line: error: text</c>: a function only one of them
    /// has, brackets that do not match, a binding of its own. The WGSL compiler is the browser's, so the rest shows there.
    /// </summary>
    public static IEnumerable<string> Problems(ShaderAsset asset, string twin)
    {
        var name = ShaderAsset.WebTwin(asset.Name);
        var code = Plain(twin);
        var glsl = Plain(asset.Source);
        foreach (var (function, signature) in new[] { ("surface", SurfaceSignature), ("vertexOffset", OffsetSignature), ("vertexUv", UvSignature) })
        {
            var match = Regex.Match(code, $@"\bfn\s+{function}\s*\([^)]*\)[^{{]*");
            if (!match.Success)
            {
                if (Regex.IsMatch(glsl, $@"\b(?:void|vec2|vec3)\s+{function}\s*\("))
                    yield return $"{name}:1: error: '{asset.Name}' has {function} and its twin does not. Write '{signature}'.";
            }
            else if (Compact(match.Value) != Compact(signature))
                yield return $"{name}:{Line(match.Index)}: error: Write '{signature}', with those types.";
            else if (!Regex.IsMatch(glsl, $@"\b(?:void|vec2|vec3)\s+{function}\s*\("))
                yield return $"{name}:{Line(match.Index)}: error: The twin has {function} and '{asset.Name}' does not.";
        }
        if (Binding().Match(code) is { Success: true } binding)
            yield return $"{name}:{Line(binding.Index)}: error: A twin has no bindings of its own. Declare a parameter in '{asset.Name}'.";
        var open = new Stack<(char Bracket, int At)>();
        for (var i = 0; i < code.Length; i++)
        {
            if (code[i] is '(' or '{' or '[') open.Push((code[i], i));
            else if (code[i] is ')' or '}' or ']')
            {
                if (open.TryPop(out var last) && last.Bracket == (code[i] switch { ')' => '(', '}' => '{', _ => '[' })) continue;
                yield return $"{name}:{Line(i)}: error: '{code[i]}' closes nothing.";
                yield break;
            }
        }
        if (open.TryPop(out var left)) yield return $"{name}:{Line(left.At)}: error: '{left.Bracket}' is never closed.";

        int Line(int at) => code.AsSpan(0, at).Count('\n') + 1;
        // Parameter names are the author's to choose; the types are not.
        static string Compact(string text) => Regex.Replace(Regex.Replace(text, @"\b\w+\s*:", ":"), @"\s+|,(?=\s*\))", "");
    }

    private static bool Has(string twin, string function) => Declarations(twin).Contains(function);

    /// <summary>The names the twin declares outside its functions.</summary>
    private static IEnumerable<string> Declarations(string twin)
    {
        var code = Plain(twin);
        var (depth, at) = (0, 0);
        foreach (Match match in Declaration().Matches(code))
        {
            for (; at < match.Index; at++) depth += code[at] switch { '{' => 1, '}' => -1, _ => 0 };
            if (depth == 0) yield return match.Groups[1].Value;
        }
    }

    /// <summary>The text with every comment blank and its lines in place.</summary>
    private static string Plain(string source) =>
        ShaderAsset.Comments().Replace(source.ReplaceLineEndings("\n"), comment => " " + new string('\n', comment.Value.Count(c => c == '\n')));

    [GeneratedRegex(@"\b(?:fn|struct|const|alias|override|var(?:\s*<[^>]*>)?)\s+(\w+)")]
    private static partial Regex Declaration();
    [GeneratedRegex(@"(?<![.\w])[A-Za-z_]\w*")]
    private static partial Regex Identifier();
    [GeneratedRegex(@"@(?:group|binding|vertex|fragment|compute)\b")]
    private static partial Regex Binding();
}
