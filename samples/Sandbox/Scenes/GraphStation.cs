using System.Numerics;
using Vultured;

internal sealed class GraphStation : Behaviour
{
    public override void Start()
    {
        var graph = new SurfaceGraph([
            new(SurfaceOperator.Checker, Vector3.Zero, Factor: 7),
            new(SurfaceOperator.Constant, new(0.1f, 0.8f, 0.65f)),
            new(SurfaceOperator.Blend, Vector3.Zero, 0, 1, 0.85f),
        ], Color: 2);
        Node.MeshRenderer!.Material = App.CreateGraphMaterial(graph, Vector4.One);
    }
}
