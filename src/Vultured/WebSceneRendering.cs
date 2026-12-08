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

    internal static Matrix4x4 SunProjection(Camera camera, float aspect, Lighting lighting, Vector3 sun, int resolution)
    {
        var range = Math.Clamp(lighting.ShadowDistance, camera.Near, camera.Far);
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

    /// <summary>
    /// The local lights the web frame shades, at most <paramref name="max"/>: those whose reach meets the view frustum,
    /// ordered by how far the eye is beyond their range (zero inside it), then by the distance to the light itself.
    /// A light carried by the camera, such as a flashlight, comes first while it is lit.
    /// </summary>
    internal static void SelectLights(LightGather lights, in Matrix4x4 viewProjection, Vector3 eye, int max, List<WebLight> selected)
    {
        var frustum = new Frustum(viewProjection);
        var candidates = new List<(float Gap, float Distance, WebLight Light)>();
        for (var i = 0; i < lights.Points.Count; i++)
        {
            var light = lights.Points[i];
            Consider(new(light.Position, light.Range), light.Range, light.Position, light.Color, new(LightType.Point, i));
        }
        for (var i = 0; i < lights.Spots.Count; i++)
        {
            var light = lights.Spots[i];
            var direction = light.Direction.LengthSquared() > 1e-12f ? light.Direction : -Vector3.UnitY;
            var reach = SpotCone.BoundingSphere(light.Position, direction, light.Range, light.OuterAngle);
            Consider(new(reach.Center, reach.Radius), light.Range, light.Position, light.Color, new(LightType.Spot, i));
        }
        for (var i = 0; i < lights.Rects.Count; i++)
        {
            var light = lights.Rects[i];
            var reach = RectBounds.BoundingSphere(light.Position, light.Right, light.Up, light.Range);
            Consider(new(reach.Center, reach.Radius), reach.Radius, light.Position, light.Color * light.Intensity, new(LightType.Area, i));
        }
        candidates.Sort((a, b) => a.Gap != b.Gap ? a.Gap.CompareTo(b.Gap) : a.Distance.CompareTo(b.Distance));
        selected.Clear();
        foreach (var candidate in candidates.Take(max)) selected.Add(candidate.Light);

        // The gap is measured around the light's position, so a spot's cone tip at the eye counts as reaching it.
        void Consider(BoundingSphere reach, float range, Vector3 position, Vector3 color, WebLight light)
        {
            if (reach.Radius <= 0 || color == Vector3.Zero || !frustum.Intersects(reach)) return;
            var distance = Vector3.Distance(eye, position);
            candidates.Add((MathF.Max(0, distance - range), distance, light));
        }
    }

    /// <summary>RGBA8 pixels resampled bilinearly to <paramref name="size"/> squared, the shape of a web light image layer.</summary>
    internal static byte[] ResizeRgba(ReadOnlySpan<byte> rgba, int width, int height, int size)
    {
        if (width == size && height == size) return rgba.ToArray();
        var result = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            var sy = Math.Clamp((y + 0.5f) * height / size - 0.5f, 0, height - 1);
            int y0 = (int)sy, y1 = Math.Min(y0 + 1, height - 1);
            var fy = sy - y0;
            for (var x = 0; x < size; x++)
            {
                var sx = Math.Clamp((x + 0.5f) * width / size - 0.5f, 0, width - 1);
                int x0 = (int)sx, x1 = Math.Min(x0 + 1, width - 1);
                var fx = sx - x0;
                for (var c = 0; c < 4; c++)
                {
                    var top = float.Lerp(rgba[(y0 * width + x0) * 4 + c], rgba[(y0 * width + x1) * 4 + c], fx);
                    var bottom = float.Lerp(rgba[(y1 * width + x0) * 4 + c], rgba[(y1 * width + x1) * 4 + c], fx);
                    result[(y * size + x) * 4 + c] = (byte)MathF.Round(float.Lerp(top, bottom, fy));
                }
            }
        }
        return result;
    }

    internal static IEnumerable<Node> VisibleNodes(Node node)
    {
        if (!node.Visible) yield break;
        if (node.LayerMask != 0) yield return node;
        foreach (var child in node.Children)
            foreach (var visible in VisibleNodes(child)) yield return visible;
    }
}

/// <summary>A light the web frame shades: its kind and its index in the gathered list of that kind.</summary>
internal readonly record struct WebLight(LightType Type, int Index);
