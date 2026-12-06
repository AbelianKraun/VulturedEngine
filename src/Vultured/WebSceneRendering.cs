using System.Numerics;

namespace Vultured;

internal static class WebSceneRendering
{
    internal static Matrix4x4 ViewProjection(Camera camera, float aspect)
    {
        var projection = camera.ProjectionMatrix(aspect);
        projection.M22 = -projection.M22; // WebGPU NDC has Y up and retains the 0..1 depth range.
        return camera.ViewMatrix * projection;
    }

    internal static Matrix4x4 SunProjection(Camera camera, float aspect, Lighting lighting, int resolution)
    {
        var range = Math.Clamp(lighting.ShadowDistance, camera.Near, camera.Far);
        var sun = lighting.SunDirection;
        if (range <= camera.Near || sun.LengthSquared() < 1e-10f ||
            !Matrix4x4.Invert(ViewProjection(camera, aspect), out var inverse)) return default;
        sun = Vector3.Normalize(sun);
        Span<Vector3> corners = stackalloc Vector3[8];
        var fraction = (range - camera.Near) / (camera.Far - camera.Near);
        for (var i = 0; i < 4; i++)
        {
            var x = (i & 1) == 0 ? -1 : 1;
            var y = (i & 2) == 0 ? -1 : 1;
            var near = Vector4.Transform(new Vector4(x, y, 0, 1), inverse);
            var far = Vector4.Transform(new Vector4(x, y, 1, 1), inverse);
            corners[i] = new Vector3(near.X, near.Y, near.Z) / near.W;
            corners[i + 4] = Vector3.Lerp(corners[i], new Vector3(far.X, far.Y, far.Z) / far.W, fraction);
        }
        var center = (corners[0] + corners[7]) * 0.5f;
        var radius = 0f;
        foreach (var corner in corners) radius = MathF.Max(radius, Vector3.Distance(center, corner));
        radius = MathF.Ceiling(radius * 1.05f * 16) / 16;
        var up = MathF.Abs(sun.Y) > 0.98f ? Vector3.UnitZ : Vector3.UnitY;
        var orientation = Matrix4x4.CreateLookAt(Vector3.Zero, sun, up);
        var anchor = Vector3.Transform(center, orientation);
        var texel = 2 * radius / resolution;
        anchor.X = MathF.Round(anchor.X / texel) * texel;
        anchor.Y = MathF.Round(anchor.Y / texel) * texel;
        var view = orientation * Matrix4x4.CreateTranslation(-anchor.X, -anchor.Y, -anchor.Z - 2 * radius);
        return view * Matrix4x4.CreateOrthographic(2 * radius, 2 * radius, 0, 3 * radius);
    }

    internal static IEnumerable<Node> VisibleNodes(Node node)
    {
        if (!node.Visible) yield break;
        if (node.LayerMask != 0) yield return node;
        foreach (var child in node.Children)
            foreach (var visible in VisibleNodes(child)) yield return visible;
    }
}
