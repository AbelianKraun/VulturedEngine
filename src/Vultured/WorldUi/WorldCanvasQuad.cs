using System.Numerics;

namespace Vultured;

/// <summary>The rectangle of a World canvas, flat or bent around its vertical axis.</summary>
internal static class WorldCanvasQuad
{
    private const float DegreesPerColumn = 5;

    /// <param name="width">Along the curve, so a bend keeps the size of the pixels.</param>
    public static MeshData Create(float width, float height, float curvature)
    {
        var angle = curvature * MathF.PI / 180;
        var flat = MathF.Abs(curvature) < 0.01f;
        var columns = flat ? 1 : Math.Max(2, (int)MathF.Ceiling(MathF.Abs(curvature) / DegreesPerColumn));
        var data = new MeshData();
        for (var column = 0; column <= columns; column++)
        {
            var u = (float)column / columns;
            var turn = flat ? 0 : (u - 0.5f) * angle;
            var (sin, cos) = MathF.SinCos(turn);
            var x = flat ? (u - 0.5f) * width : width / angle * sin;
            var z = flat ? 0 : width / angle * (1 - cos);
            var normal = new Vector3(-sin, 0, cos);
            var tangent = new Vector4(cos, 0, sin, 1);
            data.Vertices.Add(new(new(x, height / 2, z), normal, new(u, 0), tangent));
            data.Vertices.Add(new(new(x, -height / 2, z), normal, new(u, 1), tangent));
        }
        for (var column = 0u; column < columns; column++)
        {
            var (top, bottom) = (2 * column, 2 * column + 1);
            data.Indices.AddRange([top, bottom, bottom + 2, top, bottom + 2, top + 2]);
        }
        return data;
    }
}
