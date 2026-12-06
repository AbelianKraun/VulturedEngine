using System.Text.RegularExpressions;

namespace Vultured;

internal static class CustomShaderTemplate
{
    private static readonly string Vertex = ShaderCompiler.ExpandIncludes(ShaderCompiler.ReadResource("mesh.vert"));
    private static readonly string Fragment = ShaderCompiler.ExpandIncludes(ShaderCompiler.ReadResource("mesh.frag"));
    private static readonly string Surface = ShaderCompiler.ReadResource("custom_surface.glsl");

    public static bool HasVertexOffset(string source) =>
        Regex.IsMatch(Regex.Replace(source, @"/\*[\s\S]*?\*/|//[^\r\n]*", " "), @"\bvec3\s+vertexOffset\s*\(");

    // GLSL source number 1 is reserved for the file provided by the caller.
    private static string UserSource(string source) => $"#line 1 1\n{source}\n#line 1 0\n";

    public static string MapDiagnostics(string diagnostics, string path) =>
        Regex.Replace(diagnostics, @"(?m)^(?:ERROR: |WARNING: )?1:(?=\d+:)",
            match => match.Value[..^2] + path + ":");

    public static string MeshVertex(string source, ShaderParameters parameters, bool shadow = false, bool opaque = false, bool skinned = false)
    {
        var defines = "#define CUSTOM_VERTEX 1\n";
        if (shadow) defines += "#define CUSTOM_SHADOW 1\n";
        if (opaque) defines += "#define CUSTOM_SHADOW_OPAQUE 1\n";
        if (skinned) defines += "#define PREVIOUS_SKIN_POSITION 1\n";
        var hasOffset = HasVertexOffset(source);
        if (hasOffset) defines += "#define CUSTOM_VERTEX_OFFSET 1\n";
        return WithDefines(Vertex, defines).Replace("// CUSTOM_VERTEX_SOURCE",
            hasOffset ? parameters.Declarations() + "#define shaderTime (frame.cloudWind.z)\n" + Surface + "\n" + UserSource(source) : "");
    }

    public static string MeshFragment(string source, ShaderParameters parameters, bool shadow = false, bool prepass = false)
    {
        var defines = "#define CUSTOM_SURFACE 1\n#define CUSTOM_FRAGMENT 1\n";
        if (shadow) defines += "#define CUSTOM_SHADOW 1\n";
        if (prepass) defines += "#define SCREEN_PREPASS 1\n";
        return WithDefines(Fragment, defines).Replace("// CUSTOM_SURFACE_SOURCE",
            parameters.Declarations() + "#define shaderTime (frame.cloudWind.z)\n" + Surface + "\n" + UserSource(source));
    }

    private static string WithDefines(string template, string defines) => template.Insert(template.IndexOf('\n') + 1, defines);

    public static string PostFragment(string source, ShaderParameters parameters) => """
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
