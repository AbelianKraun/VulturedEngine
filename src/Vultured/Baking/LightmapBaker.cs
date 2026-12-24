using System.Numerics;

namespace Vultured;

public sealed record LightmapBinding(Guid Id, Matrix4x4 Transform, ulong GeometryHash, Vector2[] CornerUvs);
public sealed record LightmapBake(int Size, ushort[] RgbaHalf, LightmapBinding[] Bindings);
#if !VULTURED_BROWSER
public readonly record struct LightmapChart(int X, int Y, int Width, int Height);
public sealed record LightmapLayout(LightmapBinding[] Bindings, LightmapChart[] Charts, int[][] TriangleCharts);

public static class LightmapUvPacker
{
    private const int Padding = 2;

    private sealed record Chart(int Mesh, int FirstIndex, Vector2[] Uvs, Vector2 Extent);
    private readonly record struct UvTriangle(Vector2 A, Vector2 B, Vector2 C)
    {
        public Vector2 Min => Vector2.Min(A, Vector2.Min(B, C));
        public Vector2 Max => Vector2.Max(A, Vector2.Max(B, C));
        public bool Degenerate => MathF.Abs(Cross(B - A, C - A)) <= 1e-12f;

        public bool Separates(UvTriangle other)
        {
            var sign = MathF.Sign(Cross(B - A, C - A));
            return SeparatesEdge(A, B) || SeparatesEdge(B, C) || SeparatesEdge(C, A);

            bool SeparatesEdge(Vector2 a, Vector2 b)
            {
                var edge = b - a;
                var epsilon = edge.Length() * 1e-6f;
                return sign * Cross(edge, other.A - a) <= epsilon
                    && sign * Cross(edge, other.B - a) <= epsilon
                    && sign * Cross(edge, other.C - a) <= epsilon;
            }
        }

        private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    }

    private static bool HasDisjointTriangles(Vector2[] uvs, CancellationToken token)
    {
        var triangles = new UvTriangle[uvs.Length / 3];
        for (var i = 0; i < triangles.Length; i++)
        {
            triangles[i] = new(uvs[i * 3], uvs[i * 3 + 1], uvs[i * 3 + 2]);
            if (triangles[i].Degenerate) return false;
        }
        Array.Sort(triangles, (a, b) => a.Min.X.CompareTo(b.Min.X));
        for (var i = 0; i < triangles.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var a = triangles[i];
            for (var j = i + 1; j < triangles.Length; j++)
            {
                var b = triangles[j];
                if (b.Min.X >= a.Max.X) break;
                if (b.Min.Y >= a.Max.Y || b.Max.Y <= a.Min.Y) continue;
                if (!a.Separates(b) && !b.Separates(a)) return false;
            }
        }
        return true;
    }

    /// <summary>Packs existing UV1 islands as a group, or unwraps individual triangles into padded charts.</summary>
    public static LightmapLayout Pack(IReadOnlyList<BakeMesh> meshes, int atlasSize, int texelsPerMeter,
        CancellationToken token = default)
    {
        if (atlasSize is < 16 or > 4096 || texelsPerMeter is < 1 or > 512)
            throw new ArgumentOutOfRangeException(nameof(atlasSize));
        List<Chart> charts = [];
        LightmapBinding[] bindings = new LightmapBinding[meshes.Count];
        int[][] triangleCharts = new int[meshes.Count][];
        for (var meshIndex = 0; meshIndex < meshes.Count; meshIndex++)
        {
            token.ThrowIfCancellationRequested();
            var mesh = meshes[meshIndex];
            bindings[meshIndex] = new(mesh.Id, mesh.Transform, mesh.GeometryHash, new Vector2[mesh.Indices.Length]);
            triangleCharts[meshIndex] = new int[mesh.Indices.Length / 3];
            if (mesh.Indices.Length == 0) continue;
            if (mesh.LightmapUvs is { } uv1 && uv1.Length == mesh.Vertices.Length
                && uv1.All(uv => float.IsFinite(uv.X) && float.IsFinite(uv.Y)))
            {
                var uvs = mesh.Indices.Select(i => uv1[i]).ToArray();
                var minimum = uvs.Aggregate(Vector2.Min);
                var extent = uvs.Aggregate(Vector2.Max) - minimum;
                if (extent.X > 1e-5f && extent.Y > 1e-5f && HasDisjointTriangles(uvs, token))
                {
                    var totalArea = mesh.Triangles().Sum(t => Vector3.Cross(t.B - t.A, t.C - t.A).Length() * 0.5f);
                    var scale = MathF.Sqrt(MathF.Max(totalArea, 0.01f) / (extent.X * extent.Y)) * texelsPerMeter;
                    Array.Fill(triangleCharts[meshIndex], charts.Count);
                    charts.Add(new(meshIndex, 0, uvs.Select(uv => (uv - minimum) * scale).ToArray(), extent * scale));
                    continue;
                }
            }

            var index = 0;
            foreach (var t in mesh.Triangles())
            {
                token.ThrowIfCancellationRequested();
                var edge = t.B - t.A;
                var length = edge.Length();
                var u = length > 1e-6f ? Vector3.Dot(t.C - t.A, edge) / length : 0;
                var v = MathF.Sqrt(MathF.Max(0, Vector3.DistanceSquared(t.A, t.C) - u * u));
                var minX = MathF.Min(0, u);
                var maxX = MathF.Max(length, u);
                var uvs = new Vector2[] { new(-minX, 0), new(length - minX, 0), new(u - minX, v) };
                triangleCharts[meshIndex][index / 3] = charts.Count;
                charts.Add(new(meshIndex, index, uvs.Select(uv => uv * texelsPerMeter).ToArray(),
                    new Vector2(maxX - minX, v) * texelsPerMeter));
                index += 3;
            }
        }

        var order = Enumerable.Range(0, charts.Count).OrderByDescending(i => charts[i].Extent.Y).ToArray();
        LightmapChart[] placements = new LightmapChart[charts.Count];
        var density = 1f;
        while (!TryPack())
        {
            token.ThrowIfCancellationRequested();
            density *= 0.75f;
            if (density < 1e-4f)
                throw new InvalidOperationException("The lightmap atlas has too many charts. Increase its size or provide UV1.");
        }
        for (var i = 0; i < charts.Count; i++)
        {
            var chart = charts[i];
            var placement = placements[i];
            var corner = new Vector2(placement.X + Padding + 0.5f, placement.Y + Padding + 0.5f);
            var uvs = bindings[chart.Mesh].CornerUvs;
            for (var vertex = 0; vertex < chart.Uvs.Length; vertex++)
                uvs[chart.FirstIndex + vertex] = (corner + chart.Uvs[vertex] * density) / atlasSize;
        }
        return new(bindings, placements, triangleCharts);

        bool TryPack()
        {
            int x = 0, y = 0, rowHeight = 0;
            foreach (var i in order)
            {
                var extent = charts[i].Extent * density;
                if (extent.X > atlasSize || extent.Y > atlasSize) return false;
                var width = (int)MathF.Ceiling(extent.X) + 2 * Padding + 1;
                var height = (int)MathF.Ceiling(extent.Y) + 2 * Padding + 1;
                if (width > atlasSize || height > atlasSize) return false;
                if (x + width > atlasSize)
                {
                    x = 0;
                    y += rowHeight;
                    rowHeight = 0;
                }
                if (y + height > atlasSize) return false;
                placements[i] = new(x, y, width, height);
                x += width;
                rowHeight = Math.Max(rowHeight, height);
            }
            return true;
        }
    }
}

public static class LightmapBaker
{
    private readonly record struct Surface(BakeTriangle Triangle, Vector3 Albedo, Vector3 Emission, uint LightChannels);

    /// <summary>Bakes linear HDR diffuse irradiance divided by pi, with two cosine-weighted indirect bounces.</summary>
    public static LightmapBake Bake(BakeGeometry geometry, LightmapBakeSettings settings,
        CancellationToken token = default, IProgress<float>? progress = null)
    {
        if (settings.Samples is < 1 or > 2048) throw new ArgumentOutOfRangeException(nameof(settings));
        var size = settings.AtlasSize;
        var layout = LightmapUvPacker.Pack(geometry.Meshes, size, settings.TexelsPerMeter, token);
        progress?.Report(0.1f);

        List<Surface> surfaces = [];
        MeshData rayMesh = new();
        foreach (var mesh in geometry.Meshes)
        foreach (var t in mesh.Triangles())
        {
            token.ThrowIfCancellationRequested();
            surfaces.Add(new(t, Vector3.Clamp(mesh.Albedo, Vector3.Zero, Vector3.One), mesh.Emission, mesh.LightChannels));
            foreach (var p in new[] { t.A, t.B, t.C })
            {
                rayMesh.Indices.Add((uint)rayMesh.Vertices.Count);
                rayMesh.Vertices.Add(new(p, t.Normal, default, default));
            }
        }
        var bvh = new MeshBvh(rayMesh);
        var chosen = new int[size * size];
        Array.Fill(chosen, -1);
        var distances = new float[size * size];
        Array.Fill(distances, float.PositiveInfinity);
        var weights = new Vector3[size * size];

        var triangle = 0;
        for (var meshIndex = 0; meshIndex < geometry.Meshes.Length; meshIndex++)
        {
            var uv = layout.Bindings[meshIndex].CornerUvs;
            for (var i = 0; i < uv.Length; i += 3, triangle++)
            {
                token.ThrowIfCancellationRequested();
                var a = new Vector3(uv[i] * size, 0);
                var b = new Vector3(uv[i + 1] * size, 0);
                var c = new Vector3(uv[i + 2] * size, 0);
                if (MathF.Abs(Vector3.Cross(b - a, c - a).Z) <= 1e-8f || surfaces[triangle].Triangle.Normal == Vector3.Zero)
                    continue;
                var chart = layout.Charts[layout.TriangleCharts[meshIndex][i / 3]];
                var min = Vector3.Min(a, Vector3.Min(b, c)) - new Vector3(2);
                var max = Vector3.Max(a, Vector3.Max(b, c)) + new Vector3(2);
                for (var y = Math.Max(chart.Y, (int)min.Y); y < Math.Min(chart.Y + chart.Height, (int)MathF.Ceiling(max.Y)); y++)
                for (var x = Math.Max(chart.X, (int)min.X); x < Math.Min(chart.X + chart.Width, (int)MathF.Ceiling(max.X)); x++)
                {
                    var sample = new Vector3(x + 0.5f, y + 0.5f, 0);
                    var point = Geometry.ClosestPointOnTriangle(sample, a, b, c);
                    var distance = Vector3.DistanceSquared(point, sample);
                    var texel = x + y * size;
                    if (distance >= distances[texel] || distance > 4) continue;
                    distances[texel] = distance;
                    chosen[texel] = triangle;
                    weights[texel] = Geometry.Barycentric(point, a, b, c);
                }
            }
        }
        progress?.Report(0.2f);
        var pixels = new ushort[chosen.Length * 4];
        var completed = 0;
        var sunDirection = Unit(-geometry.Sun.Direction);
        Parallel.For(0, size, new ParallelOptions { CancellationToken = token }, y =>
        {
            for (var x = 0; x < size; x++)
            {
                token.ThrowIfCancellationRequested();
                var texel = x + y * size;
                if (chosen[texel] < 0) continue;
                var t = surfaces[chosen[texel]].Triangle;
                var w = weights[texel];
                var position = t.A * w.X + t.B * w.Y + t.C * w.Z;
                var normal = t.Normal;
                var result = Direct(position, normal, surfaces[chosen[texel]].LightChannels);
                var random = (uint)(texel + 1);
                var indirect = Vector3.Zero;
                for (var sample = 0; sample < settings.Samples; sample++)
                {
                    token.ThrowIfCancellationRequested();
                    var direction = Hemisphere(normal, ref random);
                    indirect += Trace(position + normal * 0.001f, direction, 2, ref random);
                }
                result += indirect / settings.Samples;
                pixels[texel * 4] = Encode(result.X);
                pixels[texel * 4 + 1] = Encode(result.Y);
                pixels[texel * 4 + 2] = Encode(result.Z);
                pixels[texel * 4 + 3] = Encode(1);
            }
            var count = Interlocked.Increment(ref completed);
            if ((count & 7) == 0) progress?.Report(0.2f + 0.8f * count / size);
        });
        progress?.Report(1);
        return new(size, pixels, layout.Bindings);

        Vector3 Trace(Vector3 position, Vector3 direction, int bounces, ref uint random)
        {
            var ray = new Ray(position, direction);
            if (!bvh.Raycast(ray, float.PositiveInfinity, false, out var index, out var distance, out _, out _))
                return direction.Y >= 0
                    ? Vector3.Lerp(geometry.Lighting.SkyHorizon, geometry.Lighting.SkyZenith, direction.Y)
                    : Vector3.Lerp(geometry.Lighting.SkyHorizon, geometry.Lighting.GroundColor, -direction.Y);
            var surface = surfaces[index];
            var n = surface.Triangle.Normal;
            if (Vector3.Dot(n, direction) >= 0) return Vector3.Zero;
            var hit = ray.GetPoint(distance);
            var incoming = Direct(hit, n, surface.LightChannels);
            if (bounces > 1) incoming += Trace(hit + n * 0.001f, Hemisphere(n, ref random), bounces - 1, ref random);
            return surface.Emission + surface.Albedo * incoming;
        }

        Vector3 Direct(Vector3 position, Vector3 normal, uint channels)
        {
            var origin = position + normal * 0.001f;
            var total = (geometry.Sun.Channels & channels) == 0 ? Vector3.Zero
                : Evaluate(sunDirection, float.PositiveInfinity, geometry.Sun.Color, geometry.Sun.ShadowChannels);
            foreach (var light in geometry.PointLights)
                if ((light.Channels & channels) != 0)
                    total += Local(light.Position, light.Range,
                        light.Color * Shape(light.Profile, light.Position, light.ProfileDirection, light.ProfileAxis), light.ShadowChannels);
            foreach (var light in geometry.SpotLights)
            {
                if ((light.Channels & channels) == 0) continue;
                var direction = Unit(position - light.Position);
                var cosine = Vector3.Dot(direction, Unit(light.Direction));
                var outer = MathF.Cos(light.OuterAngle);
                var cone = Math.Clamp((cosine - outer) / Math.Max(1e-4f, MathF.Cos(light.InnerAngle) - outer), 0, 1);
                total += Local(light.Position, light.Range, light.Color
                    * (cone * cone * Shape(light.Profile, light.Position, light.Direction, light.ProfileAxis)), light.ShadowChannels);
            }
            foreach (var light in geometry.RectLights)
            {
                if ((light.Channels & channels) == 0) continue;
                var cross = Vector3.Cross(light.Right, light.Up);
                var area = 4 * cross.Length();
                var facing = Unit(cross);
                for (var i = 0; i < 4; i++)
                {
                    var point = light.Position + light.Right * ((i & 1) == 0 ? -0.57735f : 0.57735f)
                        + light.Up * ((i & 2) == 0 ? -0.57735f : 0.57735f);
                    var cosine = Vector3.Dot(Unit(position - point), facing);
                    var emission = light.TwoSided ? MathF.Abs(cosine) : MathF.Max(0, cosine);
                    total += Local(point, light.Range, light.Color * (light.Intensity * area * emission * 0.25f), light.ShadowChannels);
                }
            }
            return total / MathF.PI;

            float Shape(LightProfile? profile, Vector3 point, Vector3 direction, Vector3 axis) =>
                profile?.Relative(Unit(position - point), Unit(direction), LightPacking.Across(axis, Unit(direction))) ?? 1;

            Vector3 Local(Vector3 point, float range, Vector3 color, uint shadowChannels)
            {
                var delta = point - position;
                var distanceSquared = delta.LengthSquared();
                if (distanceSquared <= 1e-8f || range <= 0 || distanceSquared >= range * range) return Vector3.Zero;
                var distance = MathF.Sqrt(distanceSquared);
                var ratio = distanceSquared / (range * range);
                var window = 1 - ratio * ratio;
                return Evaluate(delta / distance, distance - 0.002f, color * (window * window / Math.Max(distanceSquared, 1e-4f)), shadowChannels);
            }

            Vector3 Evaluate(Vector3 direction, float maximum, Vector3 radiance, uint shadowChannels)
            {
                var cosine = Vector3.Dot(normal, direction);
                if (cosine <= 0 || radiance == Vector3.Zero || Shadowed(direction, maximum, shadowChannels)) return Vector3.Zero;
                return radiance * cosine;
            }

            bool Shadowed(Vector3 direction, float maximum, uint shadowChannels)
            {
                var from = origin;
                while (bvh.Raycast(new(from, direction), maximum, false, out var index, out var distance, out _, out _))
                {
                    if ((surfaces[index].LightChannels & shadowChannels) != 0) return true;
                    // What casts no shadow from this light lets it through; look behind it.
                    var step = distance + 0.0005f;
                    from += direction * step;
                    maximum -= step;
                    if (maximum <= 0) return false;
                }
                return false;
            }
        }
    }

    private static Vector3 Hemisphere(Vector3 normal, ref uint random)
    {
        var radiusSquared = Random(ref random);
        var phi = Random(ref random) * (2 * MathF.PI);
        var tangent = Unit(Vector3.Cross(MathF.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, normal));
        var bitangent = Vector3.Cross(normal, tangent);
        var radius = MathF.Sqrt(radiusSquared);
        return radius * (MathF.Cos(phi) * tangent + MathF.Sin(phi) * bitangent) + MathF.Sqrt(1 - radiusSquared) * normal;
    }

    private static float Random(ref uint state)
    {
        state = unchecked(state * 747796405u + 2891336453u);
        var word = unchecked(((state >> (int)((state >> 28) + 4)) ^ state) * 277803737u);
        return ((word ^ (word >> 22)) >> 8) * (1f / 16_777_216f);
    }

    private static Vector3 Unit(Vector3 vector) => vector.LengthSquared() > 1e-16f ? Vector3.Normalize(vector) : Vector3.Zero;
    private static ushort Encode(float value) => BitConverter.HalfToUInt16Bits((Half)Math.Clamp(value, 0, 65504));
}

#endif
