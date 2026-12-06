using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Shaderc;

namespace Vultured.Tests;

public sealed class CustomShaderTests
{
    [Fact]
    public void Std140AlignsEachMemberAndRoundsTheBlockTo16Bytes()
    {
        var parameters = new ShaderParameters([
            new("first", ShaderParameterType.Float),
            new("uvScale", ShaderParameterType.Vector2),
            new("axis", ShaderParameterType.Vector3),
            new("intensity", ShaderParameterType.Float),
            new("noiseMap", ShaderParameterType.Texture),
            new("tint", ShaderParameterType.Color),
            new("last", ShaderParameterType.Float),
        ]);
        parameters.SetFloat("first", 1);
        parameters.SetVector("uvScale", new Vector2(2, 3));
        parameters.SetVector("axis", new Vector3(4, 5, 6));
        parameters.SetFloat("intensity", 7);
        parameters.SetColor("tint", new Vector4(8, 9, 10, 11));
        parameters.SetFloat("last", 12);
        Assert.Equal(64, parameters.Data.Length);
        Assert.Equal(new float[] { 1, 0, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 0, 0, 0 },
            MemoryMarshal.Cast<byte, float>(parameters.Data).ToArray());
        var glsl = parameters.Declarations();
        Assert.Contains("layout(offset = 16) vec3 axis;", glsl);
        Assert.Contains("layout(offset = 28) float intensity;", glsl);
        Assert.Contains("layout(set = 2, binding = 1) uniform sampler2D noiseMap;", glsl);
        Assert.Throws<ArgumentException>(() => parameters.SetFloat("axis", 1));
        Assert.Throws<ArgumentException>(() => new ShaderParameters([
            new("same", ShaderParameterType.Float), new("same", ShaderParameterType.Color)]));
    }

    [Fact]
    public void TemplatesCompileWithTheSameSurfaceAndOffsetAcrossPasses()
    {
        const string userSource = """
            vec3 vertexOffset(VertexInput i) {
                return i.normal * textureLod(noiseMap, i.uv, 0).r * parameters.amount;
            }
            void surface(inout SurfaceInput i, inout SurfaceOutput o) {
                o.alpha = texture(noiseMap, i.uv).r;
                o.roughness = parameters.amount;
            }
            """;
        var parameters = new ShaderParameters([new("amount", ShaderParameterType.Float), new("noiseMap", ShaderParameterType.Texture)]);
        Compile(CustomShaderTemplate.MeshVertex(userSource, parameters), ShaderKind.VertexShader);
        Compile(CustomShaderTemplate.MeshVertex(userSource, parameters, shadow: true), ShaderKind.VertexShader);
        Compile(CustomShaderTemplate.MeshVertex(userSource, parameters, shadow: true, opaque: true), ShaderKind.VertexShader);
        Compile(CustomShaderTemplate.MeshFragment(userSource, parameters), ShaderKind.FragmentShader);
        Compile(CustomShaderTemplate.MeshFragment(userSource, parameters, shadow: true), ShaderKind.FragmentShader);
        Compile(CustomShaderTemplate.PostFragment(
            "vec4 postProcess(vec2 uv) { return texture(sceneColor, uv) * texture(sceneDepth, uv).r + texture(previousPass, uv); }",
            new ShaderParameters([])), ShaderKind.FragmentShader);
        Assert.False(CustomShaderTemplate.HasVertexOffset("// vec3 vertexOffset(VertexInput i) {}"));
    }

    [Fact]
    public void ShadercReportsTheOriginalUserLine()
    {
        const string source = """
            // A comment on line one.
            void surface(inout SurfaceInput i, inout SurfaceOutput o) {
                o.alpha = unknownName;
            }
            """;
        var generated = CustomShaderTemplate.MeshFragment(source, new ShaderParameters([]));
        var error = Assert.Throws<VulkanException>(() => ShaderCompiler.CompileSource(generated,
            ShaderKind.FragmentShader, "Vultured template", "Assets/dissolve.glsl"));
        Assert.Contains("Assets/dissolve.glsl:3:", error.Message);
        Assert.Contains("unknownName", error.Message);
    }

    private static void Compile(string source, ShaderKind kind)
    {
        var spirv = ShaderCompiler.CompileSource(source, kind, "template test");
        Assert.Equal(0x07230203u, BitConverter.ToUInt32(spirv));
    }
}
