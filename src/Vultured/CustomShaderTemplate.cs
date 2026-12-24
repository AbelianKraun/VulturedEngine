using System.Text.RegularExpressions;
using Silk.NET.Shaderc;

namespace Vultured;

/// <summary>The place of each stage in <see cref="CustomShaderTemplate.Stages(string, ShaderLayout, bool)"/>.</summary>
internal enum CustomStage { Vertex, Surface, PrepassSurface, ShadowVertex, MaskVertex, ShadowSurface, SkinnedVertex, WeightedSurface }

internal static class CustomShaderTemplate
{
    private static readonly string Vertex = ShaderCompiler.ExpandIncludes(ShaderCompiler.ReadResource("mesh.vert"));
    private static readonly string Fragment = ShaderCompiler.ExpandIncludes(ShaderCompiler.ReadResource("mesh.frag"));
    private static readonly string Surface = ShaderCompiler.ReadResource("custom_surface.glsl");

    internal static readonly string ErrorSurface = ShaderCompiler.ReadResource("error_surface.glsl");

    public static bool HasVertexOffset(string source) => Declares(source, @"vec3\s+vertexOffset");
    public static bool HasVertexUv(string source) => Declares(source, @"vec2\s+vertexUv");
    public static bool HasSurface(string source) => Declares(source, @"void\s+surface");

    private static bool Declares(string source, string function) =>
        Regex.IsMatch(ShaderAsset.Comments().Replace(source, " "), $@"\b{function}\s*\(");

    // GLSL source number 1 is reserved for the file provided by the caller.
    private static string UserSource(string source) => $"#line 1 1\n{source}\n#line 1 0\n";

    public static string MapDiagnostics(string diagnostics, string path) =>
        Regex.Replace(diagnostics, @"(?m)^(?:ERROR: |WARNING: )?1:(?=\d+:)",
            match => match.Value[..^2] + path + ":");

    public static string MeshVertex(string source, ShaderLayout parameters, bool shadow = false, bool opaque = false, bool skinned = false)
    {
        var defines = "#define CUSTOM_VERTEX 1\n";
        if (shadow) defines += "#define CUSTOM_SHADOW 1\n";
        if (opaque) defines += "#define CUSTOM_SHADOW_OPAQUE 1\n";
        if (skinned) defines += "#define PREVIOUS_SKIN_POSITION 1\n";
        var hasOffset = HasVertexOffset(source);
        if (hasOffset) defines += "#define CUSTOM_VERTEX_OFFSET 1\n";
        // An opaque shadow reads no texture coordinates.
        var hasUv = !opaque && HasVertexUv(source);
        if (hasUv) defines += "#define CUSTOM_VERTEX_UV 1\n";
        return WithDefines(Vertex, defines).Replace("// CUSTOM_VERTEX_SOURCE",
            hasOffset || hasUv ? parameters.Declarations() + "#define shaderTime (frame.cloudWind.z)\n" + Surface + "\n" + UserSource(source) : "");
    }

    public static string MeshFragment(string source, ShaderLayout parameters, bool shadow = false, bool prepass = false, bool unlit = false, bool weighted = false)
    {
        var defines = "#define CUSTOM_SURFACE 1\n#define CUSTOM_FRAGMENT 1\n";
        if (shadow) defines += "#define CUSTOM_SHADOW 1\n";
        if (unlit) defines += "#define CUSTOM_UNLIT 1\n";
        if (prepass) defines += "#define SCREEN_PREPASS 1\n";
        if (weighted) defines += "#define WEIGHTED_TRANSPARENCY 1\n";
        return WithDefines(Fragment, defines).Replace("// CUSTOM_SURFACE_SOURCE",
            parameters.Declarations() + "#define shaderTime (frame.cloudWind.z)\n" + Surface + "\n" + UserSource(source));
    }

    /// <summary>
    /// The GLSL of every stage a surface shader draws with, in the order of <see cref="CustomStage"/>. The renderer compiles
    /// these, and an export cooks the same ones.
    /// </summary>
    public static (string Name, ShaderKind Kind, string Glsl)[] Stages(string source, ShaderLayout parameters, bool unlit) =>
    [
        ("mesh vertex", ShaderKind.VertexShader, MeshVertex(source, parameters)),
        ("surface", ShaderKind.FragmentShader, MeshFragment(source, parameters, unlit: unlit)),
        ("prepass surface", ShaderKind.FragmentShader, MeshFragment(source, parameters, prepass: true)),
        ("shadow vertex", ShaderKind.VertexShader, MeshVertex(source, parameters, shadow: true, opaque: true)),
        ("mask vertex", ShaderKind.VertexShader, MeshVertex(source, parameters, shadow: true)),
        ("shadow surface", ShaderKind.FragmentShader, MeshFragment(source, parameters, shadow: true)),
        ("skinned vertex", ShaderKind.VertexShader, MeshVertex(source, parameters, skinned: true)),
        ("weighted surface", ShaderKind.FragmentShader, MeshFragment(source, parameters, unlit: unlit, weighted: true)),
    ];

    /// <summary>What an asset draws with. <paramref name="path"/> names the file in the errors.</summary>
    /// <exception cref="VulkanException">Its declarations are wrong or it has no surface function.</exception>
    public static (string Name, ShaderKind Kind, string Glsl)[] Stages(string path, ShaderAsset asset)
    {
        if (asset.Problems.Length > 0) throw new VulkanException(string.Join('\n', asset.Problems));
        if (!HasSurface(asset.Source))
            throw new VulkanException($"{path}:1: error: A shader asset needs 'void surface(inout SurfaceInput i, inout SurfaceOutput o)'.");
        return Stages(asset.Source, asset.Layout, asset.Unlit);
    }

    /// <summary>What stands in for a shader that does not compile.</summary>
    public static (string Name, ShaderKind Kind, string Glsl)[] ErrorStages => Stages(ErrorSurface, new ShaderLayout([]), unlit: true);

    private static string WithDefines(string template, string defines) => template.Insert(template.IndexOf('\n') + 1, defines);

    public static string PostFragment(string source, ShaderLayout parameters) => """
        #version 450
        layout(location = 0) in vec2 uv;
        layout(location = 0) out vec4 outColor;
        layout(set = 0, binding = 0) uniform sampler2D sceneColor;
        layout(set = 0, binding = 1) uniform sampler2D sceneDepth;
        layout(set = 0, binding = 2) uniform sampler2D previousPass;
        layout(push_constant) uniform PostFrame { vec4 values; } postFrame;
        #define shaderTime (postFrame.values.z)
        #define resolution (postFrame.values.xy)

        """ + parameters.Declarations() + UserSource(source) + """
        void main() {
            outColor = postProcess(uv);
        }
        """;
}
