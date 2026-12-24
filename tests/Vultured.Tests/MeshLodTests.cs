using System.Numerics;
using Xunit;

namespace Vultured.Tests;

/// <summary>The simplifier that makes the levels of detail of a mesh, and the choice between them.</summary>
public sealed class MeshLodTests
{
    /// <summary>A round shape with a seam and poles, like the ones a modeller makes.</summary>
    private static MeshData Ball() => MeshData.Sphere(1, 64, 32);

    /// <summary>A flat grid in XZ whose height is <paramref name="height"/>.</summary>
    private static MeshData Grid(int cells, Func<float, float, float> height)
    {
        var data = new MeshData();
        for (var z = 0; z <= cells; z++)
            for (var x = 0; x <= cells; x++)
            {
                var (u, v) = ((float)x / cells, (float)z / cells);
                data.Vertices.Add(new(new(u, height(u, v), v), Vector3.UnitY, new(u, v), new(1, 0, 0, 1)));
            }
        for (var z = 0; z < cells; z++)
            for (var x = 0; x < cells; x++)
            {
                var a = (uint)(z * (cells + 1) + x);
                var b = a + (uint)cells + 1;
                data.Indices.AddRange([a, b, a + 1, a + 1, b, b + 1]);
            }
        data.ComputeNormals();
        data.ComputeTangents();
        return data;
    }

    private static HashSet<Vector3> Used(MeshData data, uint[] indices) => [.. indices.Select(index => data.Vertices[(int)index].Position)];

    /// <summary>The furthest a point in the middle of a level's triangles is from the surface <paramref name="distance"/> measures.</summary>
    private static float Deviation(MeshData data, uint[] indices, Func<Vector3, float> distance)
    {
        var worst = 0f;
        for (var i = 0; i < indices.Length; i += 3)
        {
            var (a, b, c) = (data.Vertices[(int)indices[i]].Position, data.Vertices[(int)indices[i + 1]].Position, data.Vertices[(int)indices[i + 2]].Position);
            foreach (var point in (Vector3[])[(a + b + c) / 3, (a + b) / 2, (b + c) / 2, (c + a) / 2]) worst = MathF.Max(worst, distance(point));
        }
        return worst;
    }

    [Fact]
    public void Each_level_has_about_the_asked_share_of_triangles_and_stays_near_the_surface()
    {
        var ball = Ball();
        ball.GenerateLods();

        Assert.Equal(3, ball.Lods.Count);
        var before = ball.Indices.Count / 3;
        foreach (var lod in ball.Lods)
        {
            Assert.InRange(lod.Triangles, before * 0.4, before * 0.55);
            before = lod.Triangles;
            var away = Deviation(ball, lod.Indices, point => MathF.Abs(point.Length() - 1));
            Assert.True(away < 0.06f, $"{lod.Triangles} triangles are {away} from the ball.");
        }
        Assert.True(ball.Lods.Zip(ball.Lods.Skip(1)).All(pair => pair.First.Error <= pair.Second.Error && pair.First.ScreenSize >= pair.Second.ScreenSize));
    }

    [Fact]
    public void A_closed_mesh_stays_closed()
    {
        var ball = Ball();
        ball.GenerateLods();
        foreach (var lod in ball.Lods)
        {
            var edges = new Dictionary<(Vector3, Vector3), int>();
            foreach (var triangle in lod.Indices.Chunk(3))
            {
                var corners = triangle.Select(index => Round(ball.Vertices[(int)index].Position)).ToArray();
                for (var i = 0; i < 3; i++) edges[(corners[i], corners[(i + 1) % 3])] = edges.GetValueOrDefault((corners[i], corners[(i + 1) % 3])) + 1;
            }
            Assert.All(edges, edge => Assert.Equal(1, edge.Value));
            Assert.All(edges.Keys, edge => Assert.True(edges.ContainsKey((edge.Item2, edge.Item1)), "An edge has a triangle on one side only."));
        }

        static Vector3 Round(Vector3 value) => new(MathF.Round(value.X, 4) + 0f, MathF.Round(value.Y, 4) + 0f, MathF.Round(value.Z, 4) + 0f);
    }

    [Fact]
    public void Simplifying_twice_gives_the_same_levels()
    {
        var (first, second) = (Ball(), Ball());
        first.GenerateLods();
        second.GenerateLods();
        Assert.Equal(first.Lods.Select(lod => lod.Error), second.Lods.Select(lod => lod.Error));
        foreach (var (a, b) in first.Lods.Zip(second.Lods)) Assert.Equal(a.Indices, b.Indices);
    }

    [Fact]
    public void The_error_limit_ends_the_levels()
    {
        var (strict, loose) = (Ball(), Ball());
        strict.GenerateLods(new() { Levels = 6, MaxDeviation = 0.002f });
        loose.GenerateLods(new() { Levels = 6, MaxDeviation = 0.1f });
        Assert.True(strict.Lods[^1].Triangles > loose.Lods[^1].Triangles);
        var diameter = 2 * MathF.Sqrt(3);
        Assert.All(strict.Lods, lod => Assert.True(lod.Error <= 0.002f * diameter * 1.001f));
    }

    [Fact]
    public void A_flat_sheet_keeps_its_outline_and_loses_the_triangles_inside()
    {
        var sheet = Grid(20, (_, _) => 0);
        sheet.GenerateLods(new() { Levels = 4, Reduction = 0.25f, MaxDeviation = 0.001f });
        var last = sheet.Lods[^1];
        Assert.True(last.Triangles < 40, $"{last.Triangles} triangles for a flat square.");
        var area = 0f;
        for (var i = 0; i < last.Indices.Length; i += 3)
        {
            var (a, b, c) = (sheet.Vertices[(int)last.Indices[i]].Position, sheet.Vertices[(int)last.Indices[i + 1]].Position, sheet.Vertices[(int)last.Indices[i + 2]].Position);
            area += Vector3.Cross(b - a, c - a).Y / 2;
        }
        Assert.Equal(1, area, 4);
    }

    [Fact]
    public void Locked_vertices_stay_in_every_level()
    {
        var sheet = Grid(24, (u, v) => 0.05f * MathF.Sin(u * 6) * MathF.Cos(v * 5));
        var locked = sheet.Vertices.Where(vertex => vertex.Position.X == 1).Select(vertex => vertex.Position).ToHashSet();
        sheet.GenerateLods(new() { Levels = 4, MaxDeviation = 0.05f }, locked);
        Assert.NotEmpty(sheet.Lods);
        foreach (var lod in sheet.Lods) Assert.Subset(Used(sheet, lod.Indices), locked);
    }

    [Fact]
    public void Texture_seams_keep_their_two_sides()
    {
        // Two halves of a flat sheet with other texture coordinates, joined along x = 0.5.
        var sheet = Grid(20, (_, _) => 0);
        var data = new MeshData();
        var remap = new Dictionary<(int, bool), uint>();
        for (var i = 0; i < sheet.Indices.Count; i += 3)
        {
            var right = Enumerable.Range(i, 3).Average(corner => sheet.Vertices[(int)sheet.Indices[corner]].Position.X) > 0.5;
            for (var corner = i; corner < i + 3; corner++)
            {
                var index = (int)sheet.Indices[corner];
                if (!remap.TryGetValue((index, right), out var target))
                {
                    remap.Add((index, right), target = (uint)data.Vertices.Count);
                    var vertex = sheet.Vertices[index];
                    data.Vertices.Add(right ? vertex with { TexCoord = vertex.TexCoord * new Vector2(-1, 1) + new Vector2(5, 0) } : vertex);
                }
                data.Indices.Add(target);
            }
        }
        data.GenerateLods(new() { Levels = 4, Reduction = 0.3f, MaxDeviation = 0.01f });
        var last = data.Lods[^1];
        Assert.True(last.Triangles < 60);
        for (var i = 0; i < last.Indices.Length; i += 3)
        {
            var corners = Enumerable.Range(i, 3).Select(corner => data.Vertices[(int)last.Indices[corner]]).ToArray();
            // No triangle crosses the seam or stretches the texture over it.
            Assert.True(corners.All(vertex => vertex.Position.X <= 0.5f && vertex.TexCoord.X <= 1) || corners.All(vertex => vertex.Position.X >= 0.5f && vertex.TexCoord.X >= 4));
        }
    }

    [Fact]
    public void Skin_weights_hold_the_vertices_where_the_bones_change()
    {
        // A flat strip that bends in the middle: without weights nothing would be left there.
        var (plain, skinned) = (Grid(24, (_, _) => 0), Grid(24, (_, _) => 0));
        foreach (var vertex in skinned.Vertices)
        {
            var second = Math.Clamp((vertex.Position.X - 0.4f) / 0.2f, 0, 1);
            skinned.SkinWeights.Add(new(0, 1, 0, 0, new(1 - second, second, 0, 0)));
        }
        var settings = new MeshLodSettings { Levels = 3, Reduction = 0.2f, MaxDeviation = 0.004f };
        plain.GenerateLods(settings);
        skinned.GenerateLods(settings);
        Assert.True(Middle(plain) == 0, "The flat sheet keeps vertices it does not need.");
        Assert.True(Middle(skinned) >= 4, $"{Middle(skinned)} vertices where the bones change.");

        static int Middle(MeshData data) => Used(data, data.Lods[^1].Indices).Count(position => position.X is > 0.3f and < 0.7f && position.Z is > 0.01f and < 0.99f || position.X is > 0.35f and < 0.65f);
    }

    [Fact]
    public void Small_meshes_and_loose_triangles_get_no_levels()
    {
        var cube = MeshData.Cube();
        cube.GenerateLods();
        Assert.Empty(cube.Lods);
        new MeshData().GenerateLods();
        var settings = new MeshLodSettings { Levels = 9 };
        Assert.Throws<ArgumentException>(() => Ball().GenerateLods(settings));
    }

    [Fact]
    public void Coordinates_that_are_not_numbers_do_not_spoil_the_levels()
    {
        var ball = Ball();
        for (var index = 0; index < ball.Vertices.Count; index += 5)
            ball.Vertices[index] = ball.Vertices[index] with { TexCoord = new(float.NaN), Tangent = new(float.NaN) };
        ball.GenerateLods();
        Assert.InRange(ball.Lods.Count, 2, 3);
        Assert.All(ball.Lods, lod =>
        {
            Assert.InRange(lod.Error, 0, 0.1f);
            Assert.InRange(lod.ScreenSize, 0, 100);
            Assert.InRange(Deviation(ball, lod.Indices, point => MathF.Abs(point.Length() - 1)), 0, 0.2f);
        });
        using var cooked = new MemoryStream();
        var model = new ImportedModel("Ball", [new("Ball", default, Quaternion.Identity, Vector3.One, 0, [], -1, -1)], [0], [new("Ball", [new(ball, -1)])], [], [], [], []);
        NativeAssetFile.Write(cooked, new ModelAsset(model));
        cooked.Position = 0;
        Assert.Equal(ball.Lods.Count, ((ModelAsset)NativeAssetFile.Read(cooked)).Model.Meshes[0].Primitives[0].Data.Lods.Count);
    }

    [Fact]
    public void A_mesh_does_not_change_with_the_data_it_was_made_from()
    {
        var ball = Ball();
        ball.GenerateLods();
        using var mesh = new Mesh(null, ball, MeshUsage.Static);
        ball.GenerateLods(new() { Levels = 1 });
        Assert.Equal(3, mesh.Lods.Count);
    }

    [Fact]
    public void An_editable_mesh_keeps_its_levels_until_its_triangles_change()
    {
        var ball = Ball();
        ball.GenerateLods();
        using var mesh = new Mesh(null, ball, MeshUsage.Static);
        Assert.Equal(3, mesh.Lods.Count);
        Assert.Equal((uint)ball.Indices.Count, mesh.IndexCount);
        Assert.Equal((0u, mesh.IndexCount), mesh.Range(0));
        Assert.Equal((mesh.IndexCount + (uint)mesh.Lods[0].Indices.Length, (uint)mesh.Lods[1].Indices.Length), mesh.Range(2));
        Assert.Equal(mesh.Range(3), mesh.Range(20));

        mesh.SetVertices([.. ball.Vertices.Select(vertex => vertex with { Position = vertex.Position * 2 })]);
        Assert.Equal(3, mesh.Lods.Count);
        mesh.Edit(data => data.Indices.RemoveRange(0, 3));
        Assert.Empty(mesh.Lods);
        Assert.Equal((0u, mesh.IndexCount), mesh.Range(2));
        mesh.Edit(data => data.GenerateLods(new() { Levels = 1 }));
        Assert.Single(mesh.Lods);
    }

    [Fact]
    public void The_level_follows_the_size_in_the_picture_and_does_not_swing_at_a_limit()
    {
        MeshLod[] lods = [new([0, 0, 0], 0.01f, 0.4f), new([0, 0, 0], 0.02f, 0.2f)];
        Assert.Equal(0, MeshLods.Choose(lods, 0.41f, -1));
        Assert.Equal(1, MeshLods.Choose(lods, 0.39f, -1));
        Assert.Equal(2, MeshLods.Choose(lods, 0.1f, -1));
        // Just past the limit the level stays, well past it changes, and it comes back at the limit itself.
        Assert.Equal(0, MeshLods.Choose(lods, 0.39f, 0));
        Assert.Equal(1, MeshLods.Choose(lods, 0.36f, 0));
        Assert.Equal(1, MeshLods.Choose(lods, 0.39f, 1));
        Assert.Equal(0, MeshLods.Choose(lods, 0.41f, 1));
        Assert.Equal(1, MeshLods.Choose(lods, 0.19f, 0));
        Assert.Equal(2, MeshLods.Choose(lods, 0.1f, 5));
    }
}
