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
        Assert.Throws<ArgumentException>(() => graph.Pack());
    }

    [Fact]
    public void The_web_node_table_rejects_what_the_desktop_compile_rejects()
    {
        SurfaceGraph[] rejected =
        [
            new([new(SurfaceOperator.Constant, new Vector3(float.NaN, 0, 0))], Color: 0),
            new([new(SurfaceOperator.Checker, Vector3.Zero, Factor: float.PositiveInfinity)], Color: 0),
            new([new(SurfaceOperator.Constant, Vector3.One)], Roughness: 1),
            new(Enumerable.Repeat(new SurfaceGraphNode(SurfaceOperator.Constant, Vector3.One), SurfaceGraph.MaxNodes + 1).ToArray(), Color: 0),
        ];
        foreach (var graph in rejected)
        {
            Assert.Throws<ArgumentException>(() => graph.Compile());
            Assert.Throws<ArgumentException>(() => graph.Pack());
        }
    }

    [Fact]
    public void Script_graph_packs_into_the_rows_the_web_mesh_shader_evaluates()
    {
        var scene = new Scene();
        using var scripts = new ScriptSession(scene, null!, null!, null);
        scripts.Add(scene.Root, new GraphScript());
        var graph = scene.Root.Components!.Surface!.Graph!;
        scene.Root.Components = scene.Root.Components with
        {
            Surface = scene.Root.Components.Surface with
            {
                Graph = graph with
                {
                    Nodes = [.. graph.Nodes, new(SurfaceOperator.Constant, new Vector3(0.2f, 0.4f, 0.6f)),
                        new(SurfaceOperator.Blend, Vector3.Zero, 0, 1, 0.25f)],
                    Roughness = 2,
                },
            },
        };

        var rows = scene.Root.Components.Surface.Graph!.Pack();

        Assert.Equal(
        [
            new(3, 0, 2, 0), Vector4.Zero,
            new(0, 0, 0, 7), new((float)SurfaceOperator.Checker, 0, 0, 0),
            new(0.2f, 0.4f, 0.6f, 0), new((float)SurfaceOperator.Constant, 0, 0, 0),
            new(0, 0, 0, 0.25f), new((float)SurfaceOperator.Blend, 0, 1, 0),
        ], rows);
        Assert.Equal(-1, new SurfaceGraph([new(SurfaceOperator.Texture, Vector3.Zero)]).Pack()[0].Y);
    }
}
