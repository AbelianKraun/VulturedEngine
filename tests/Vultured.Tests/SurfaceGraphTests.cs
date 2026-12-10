using System.Numerics;
using Silk.NET.Shaderc;

namespace Vultured.Tests;

public sealed class SurfaceGraphTests
{
    private sealed class GraphScript : Behaviour
    {
        public override void Start() =>
            Node.Components = new() { Surface = new() { Graph = new([new(SurfaceOperator.Checker, Vector3.Zero, Factor: 7)], Color: 0) } };
    }

    [Fact]
    public void Behaviour_creates_a_serializable_graph_that_compiles_to_a_fragment_shader()
    {
        var scene = new Scene();
        using var scripts = new ScriptSession(scene, null!, null!, null);
        scripts.Add(scene.Root, new GraphScript());
        var copy = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        var graph = copy.Root.Components!.Surface!.Graph!;
        var source = CustomShaderTemplate.MeshFragment(graph.Compile(), new ShaderParameters([]));
        Assert.NotEmpty(ShaderCompiler.CompileSource(source, ShaderKind.FragmentShader, "graph"));
    }

    [Fact]
    public void Input_must_precede_the_node()
    {
        var graph = new SurfaceGraph([new(SurfaceOperator.Multiply, Vector3.One, 0, 0)], Color: 0);
        Assert.Throws<ArgumentException>(() => graph.Compile());
    }
}
