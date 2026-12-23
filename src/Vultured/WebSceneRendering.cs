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

    /// <summary>frame.view in mesh.wgsl. A far plane in W marks an orthographic camera, whose view depth is not clip W.</summary>
    internal static Vector4 Viewport(Camera camera, int width, int height) =>
        new(width, height, camera.Near, camera.Projection == ProjectionMode.Orthographic ? camera.Far : 0);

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
    /// <remarks>
    /// Weights are 8-bit fixed point and the column taps are worked out once, because the browser interprets this loop:
    /// a cube cookie fills six layers in the frame a script assigns it.
    /// </remarks>
    internal static byte[] ResizeRgba(ReadOnlySpan<byte> rgba, int width, int height, int size)
    {
        if (width == size && height == size) return rgba.ToArray();
        var result = new byte[size * size * 4];
        var left = new int[size];
        var right = new int[size];
        var weight = new int[size];
        for (var x = 0; x < size; x++)
            (left[x], right[x], weight[x]) = Tap((x + 0.5f) * width / size - 0.5f, width);
        for (var y = 0; y < size; y++)
        {
            var (y0, y1, fy) = Tap((y + 0.5f) * height / size - 0.5f, height);
            var top = rgba.Slice(y0 * width * 4, width * 4);
            var bottom = rgba.Slice(y1 * width * 4, width * 4);
            var output = result.AsSpan(y * size * 4, size * 4);
            for (var x = 0; x < size; x++)
            {
                int a = left[x] * 4, b = right[x] * 4, fx = weight[x], o = x * 4;
                for (var c = 0; c < 4; c++)
                {
                    var upper = top[a + c] * (256 - fx) + top[b + c] * fx;
                    var lower = bottom[a + c] * (256 - fx) + bottom[b + c] * fx;
                    output[o + c] = (byte)((upper * (256 - fy) + lower * fy + 32768) >> 16);
                }
            }
        }
        return result;

        static (int Near, int Far, int Weight) Tap(float source, int length)
        {
            var clamped = Math.Clamp(source, 0, length - 1);
            var near = (int)clamped;
            return (near, Math.Min(near + 1, length - 1), (int)MathF.Round((clamped - near) * 256));
        }
    }

    /// <summary>Rewrites linear RGBA8 colour in place as sRGB-encoded bytes, alpha unchanged, for an sRGB light image layer.</summary>
    internal static void EncodeSrgb(Span<byte> rgba)
    {
        Span<byte> table = stackalloc byte[256];
        for (var i = 0; i < 256; i++)
        {
            var linear = i / 255f;
            var encoded = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
            table[i] = (byte)MathF.Round(encoded * 255f);
        }
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            rgba[i] = table[rgba[i]];
            rgba[i + 1] = table[rgba[i + 1]];
            rgba[i + 2] = table[rgba[i + 2]];
        }
    }

    /// <summary>
    /// The views of <paramref name="views"/> that render into a texture, in the order the desktop renderer draws them:
    /// lower <see cref="View.Order"/> first, ties in registration order.
    /// </summary>
    internal static void TargetViews(IEnumerable<View> views, List<View> ordered)
    {
        ordered.Clear();
        // OrderBy is stable, so views of equal order keep their registration order.
        ordered.AddRange(views.Where(view => view.Target is not null).OrderBy(view => view.Order));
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
