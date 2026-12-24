using System.Numerics;

namespace Vultured.Tests;

/// <summary>What cutting a mesh ahead of time gives: closed pieces that fill the mesh, with bonds between them.</summary>
public sealed class FractureTests
{
    /// <summary>A box of any size with the UVs of the cube.</summary>
    internal static MeshData Box(Vector3 size)
    {
        var mesh = new MeshData();
        foreach (var vertex in MeshData.Cube().Vertices) mesh.Vertices.Add(vertex with { Position = vertex.Position * size });
        mesh.Indices.AddRange(MeshData.Cube().Indices);
        return mesh;
    }

    private static MeshData Together(params (MeshData Mesh, Vector3 Offset)[] parts)
    {
        var mesh = new MeshData();
        foreach (var (part, offset) in parts)
        {
            var first = (uint)mesh.Vertices.Count;
            foreach (var vertex in part.Vertices) mesh.Vertices.Add(vertex with { Position = vertex.Position + offset });
            foreach (var index in part.Indices) mesh.Indices.Add(first + index);
        }
        return mesh;
    }

    /// <summary>A thick ring around Y: a mesh with a hole through it.</summary>
    private static MeshData Ring(int around = 24)
    {
        var mesh = new MeshData();
        Vector3[] profile = [new(1, -0.25f, 0), new(1, 0.25f, 0), new(0.5f, 0.25f, 0), new(0.5f, -0.25f, 0)];
        for (var step = 0; step < around; step++)
            foreach (var corner in profile) mesh.Vertices.Add(new(Vector3.Transform(corner, Matrix4x4.CreateRotationY(MathF.Tau * step / around)), Vector3.UnitY, default, default));
        for (uint step = 0; step < around; step++)
            for (uint side = 0; side < 4; side++)
            {
                var next = (step + 1) % (uint)around;
                var (a, b, c, d) = (step * 4 + side, next * 4 + side, step * 4 + (side + 1) % 4, next * 4 + (side + 1) % 4);
                mesh.Indices.AddRange([a, b, c, c, b, d]);
            }
        return mesh;
    }

    /// <summary>The volume of the surface of a piece; it is only right when the outside and the inside close.</summary>
    private static float Volume(FracturePiece piece)
    {
        var volume = 0.0;
        foreach (var mesh in new[] { piece.Outside, piece.Inside })
            for (var index = 0; index < mesh.Indices.Count; index += 3)
            {
                var (a, b, c) = (Corner(mesh, index), Corner(mesh, index + 1), Corner(mesh, index + 2));
                volume += Vector3.Dot(a - piece.Center, Vector3.Cross(b - piece.Center, c - piece.Center)) / 6;
            }
        return (float)volume;

        static Vector3 Corner(MeshData mesh, int index) => mesh.Vertices[(int)mesh.Indices[index]].Position;
    }

    private static void AssertSolid(FractureData data, float volume)
    {
        Assert.All(data.Pieces, piece =>
        {
            Assert.True(piece.Volume > 0);
            Assert.InRange(Volume(piece), piece.Volume * 0.995f - 1e-6f, piece.Volume * 1.005f + 1e-6f);
            Assert.InRange(piece.Hull.Vertices.Count, 4, 255);
            Assert.NotEmpty(piece.Inside.Indices);
        });
        Assert.InRange(data.Volume, volume * 0.998f, volume * 1.002f);
    }

    [Fact]
    public void The_pieces_of_a_box_are_closed_and_fill_it()
    {
        var data = FractureData.Create(Box(new(2, 1, 0.5f)), new() { Pieces = 40, Seed = 3 });

        Assert.Equal(40, data.Pieces.Count);
        Assert.True(data.IsClosed);
        AssertSolid(data, 1);
        Assert.Equal(new Vector3(-1, -0.5f, -0.25f), data.Min);
        Assert.Equal(new Vector3(1, 0.5f, 0.25f), data.Max);
    }

    [Fact]
    public void Cuts_through_holes_and_hollows_are_closed_too()
    {
        var ring = Ring();
        AssertSolid(FractureData.Create(ring, new() { Pieces = 16, Seed = 5 }), Physics.ConvexDecomposition.Volume(ring));

        // A box with a smaller box missing from its middle.
        var hollow = Box(new(1));
        var cavity = Box(new(0.6f));
        cavity.Indices.Reverse();
        var data = FractureData.Create(Together((hollow, default), (cavity, default)), new() { Pieces = 12, Seed = 2 });
        AssertSolid(data, 1 - 0.216f);
    }

    [Fact]
    public void A_dense_round_mesh_is_cut_without_gaps()
    {
        var sphere = MeshData.Sphere(0.5f, 64, 32);
        AssertSolid(FractureData.Create(sphere, new() { Pieces = 60 }), Physics.ConvexDecomposition.Volume(sphere));
    }

    [Fact]
    public void The_seed_decides_the_pieces()
    {
        var box = Box(new(1));
        var first = FractureData.Create(box, new() { Pieces = 10, Seed = 7 });
        Assert.Equal(first.ToBytes(), FractureData.Create(box, new() { Pieces = 10, Seed = 7 }).ToBytes());
        Assert.NotEqual(first.ToBytes(), FractureData.Create(box, new() { Pieces = 10, Seed = 8 }).ToBytes());
    }

    [Fact]
    public void Faces_inside_face_out_of_the_piece_and_repeat_a_texture_by_the_metre()
    {
        var data = FractureData.Create(Box(new(1)), new() { Pieces = 8, InteriorTiling = 2 });
        foreach (var piece in data.Pieces)
            for (var index = 0; index < piece.Inside.Indices.Count; index += 3)
            {
                var (a, b, c) = (Corner(index), Corner(index + 1), Corner(index + 2));
                var face = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
                if (face.Length() < 1e-5f) continue;
                Assert.True(Vector3.Dot(Vector3.Normalize(face), a.Normal) > 0.99f);
                Assert.True(Vector3.Dot(a.Normal, a.Position - piece.Center) > 0);
                Assert.Equal(Vector3.Distance(a.Position, b.Position) * 2, Vector2.Distance(a.TexCoord, b.TexCoord), 2);

                Vertex Corner(int at) => piece.Inside.Vertices[(int)piece.Inside.Indices[at]];
            }
    }

    [Fact]
    public void Bonds_join_all_pieces_and_only_neighbours()
    {
        var data = FractureData.Create(Box(new(2, 1, 0.5f)), new() { Pieces = 30, Seed = 4 });

        Assert.Single(new FractureGraph(data).Islands([.. Enumerable.Range(0, 30)]));
        Assert.All(data.Bonds, bond =>
        {
            Assert.True(bond.Area > 0);
            var (a, b) = (data.Pieces[bond.A], data.Pieces[bond.B]);
            Assert.True(Vector3.Max(a.Min - b.Max, b.Min - a.Max).Length() < 1e-3f || Vector3.Max(Vector3.Zero, Vector3.Max(a.Min - b.Max, b.Min - a.Max)).Length() < 1e-3f);
        });
    }

    [Fact]
    public void Parts_that_only_touch_hang_together()
    {
        var table = Together((Box(new(1, 0.1f, 1)), new(0, 0.55f, 0)), (Box(new(0.1f, 0.5f, 0.1f)), new(-0.4f, 0.25f, 0)), (Box(new(0.1f, 0.5f, 0.1f)), new(0.4f, 0.25f, 0)));
        var data = FractureData.Create(table, new() { Pieces = 12 });

        Assert.Single(new FractureGraph(data).Islands([.. Enumerable.Range(0, data.Pieces.Count)]));
    }

    [Fact]
    public void Chunks_group_pieces_that_hang_together()
    {
        var data = FractureData.Create(Box(new(3, 2, 0.4f)), new() { Pieces = 48, Chunks = 6, Seed = 9 });

        Assert.Equal(6, data.Chunks);
        var graph = new FractureGraph(data);
        foreach (var chunk in Enumerable.Range(0, 48).GroupBy(piece => data.Pieces[piece].Chunk)) Assert.Single(graph.Islands([.. chunk]));
    }

    [Fact]
    public void A_stretched_object_is_cut_into_the_pieces_of_a_box_of_its_size()
    {
        var size = new Vector3(0.25f, 2, 4);
        var stretched = FractureData.Create(MeshData.Cube(), new() { Pieces = 30, Scale = size });
        var box = FractureData.Create(Box(size), new() { Pieces = 30 });
        AssertSolid(stretched, 1);
        Assert.Equal(box.Pieces.Count, stretched.Pieces.Count);
        for (var piece = 0; piece < box.Pieces.Count; piece++)
            Assert.True(Vector3.Distance(box.Pieces[piece].Center, stretched.Pieces[piece].Center * size) < 0.001f);
        Assert.All(stretched.Pieces.SelectMany(static piece => piece.Inside.Vertices), static vertex => Assert.Equal(1, vertex.Normal.Length(), 0.001f));
        using var file = new MemoryStream(stretched.ToBytes());
        Assert.Equal(size, FractureData.Read(file).Settings.Scale);
        Assert.Throws<ArgumentException>(() => FractureData.Create(MeshData.Cube(), new() { Scale = new(1, 0, 1) }));
    }

    [Fact]
    public void A_file_gives_the_same_pieces_back()
    {
        var colored = Box(new(1));
        for (var index = 0; index < colored.Vertices.Count; index++) colored.Vertices[index] = colored.Vertices[index] with { Color = new(1, 0.4f, 0, 1) };
        var data = FractureData.Create(colored, new() { Pieces = 9, Chunks = 3, Seed = 6, InteriorTiling = 0.5f }, "glb:Models/crate.glb#0");

        var read = FractureData.Read(new MemoryStream(data.ToBytes()));

        Assert.Equal(data.Settings, read.Settings);
        Assert.Equal("glb:Models/crate.glb#0", read.Source);
        Assert.Equal(data.Bonds, read.Bonds);
        Assert.Equal(data.Pieces.Select(piece => (piece.Center, piece.Volume, piece.Chunk, piece.Outside.Vertices.Count)), read.Pieces.Select(piece => (piece.Center, piece.Volume, piece.Chunk, piece.Outside.Vertices.Count)));
        Assert.Equal(data.Pieces[4].Outside.Vertices, read.Pieces[4].Outside.Vertices);
        Assert.Equal(data.Pieces[4].Inside.Indices, read.Pieces[4].Inside.Indices);
        Assert.Throws<InvalidDataException>(() => FractureData.Read(new MemoryStream(data.ToBytes()[..200])));
        Assert.Throws<InvalidDataException>(() => FractureData.Read(new MemoryStream([1, 2, 3, 4, 5, 6, 7, 8, 9])));
    }

    [Fact]
    public void A_mesh_without_volume_or_wrong_settings_are_refused()
    {
        Assert.Throws<ArgumentException>(() => FractureData.Create(MeshData.Plane()));
        Assert.Throws<ArgumentException>(() => FractureData.Create(new MeshData()));
        Assert.Throws<ArgumentException>(() => FractureData.Create(MeshData.Cube(), new() { Pieces = 1 }));
        Assert.Throws<ArgumentException>(() => FractureData.Create(MeshData.Cube(), new() { Pieces = 5, Chunks = 6 }));
    }
}
