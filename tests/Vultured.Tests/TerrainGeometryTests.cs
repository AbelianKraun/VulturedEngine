using System.Numerics;

namespace Vultured.Tests;

public class TerrainGeometryTests
{
    private static TerrainGeometry Build(int chunkCells = 16, int chunks = 2)
    {
        var samples = chunkCells * chunks + 1;
        var field = Heightfield.FromNormalized(HeightmapGenerator.Fbm(samples, 1), samples, samples - 1, 20f);
        return new TerrainGeometry(field, chunkCells);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(175f, 0f)]
    [InlineData(181.25f, 0.15625f)]
    [InlineData(187.5f, 0.5f)]
    [InlineData(193.75f, 0.84375f)]
    [InlineData(200f, 1f)]
    [InlineData(250f, 1f)]
    public void Morph_ramps_over_the_final_quarter_of_the_lod_interval(float distance, float expected) =>
        Assert.Equal(expected, TerrainGeometry.MorphFactor(distance, 100f, 200f));

    [Fact]
    public void Lod_switches_at_the_end_of_each_band_and_the_coarsest_level_never_morphs()
    {
        Assert.Equal((0, 0.5f), TerrainGeometry.SelectLod(87.5f, 100f, 3));
        Assert.Equal((1, 0f), TerrainGeometry.SelectLod(100f, 100f, 3));
        Assert.Equal((1, 0.5f), TerrainGeometry.SelectLod(187.5f, 100f, 3));
        Assert.Equal((2, 0f), TerrainGeometry.SelectLod(200f, 100f, 3));
        Assert.Equal((2, 0f), TerrainGeometry.SelectLod(1000f, 100f, 3));
        Assert.Equal((0, 0f), TerrainGeometry.SelectLod(87.5f, 100f, 1));
    }

    [Theory]
    [InlineData(1, 0, 0, 0, 2, 0)]
    [InlineData(0, 1, 0, 0, 0, 2)]
    [InlineData(1, 1, 0, 2, 2, 0)]
    [InlineData(2, 2, 0, 4, 4, 0)]
    public void Morph_targets_match_the_next_coarser_edge(int x, int z, int ax, int az, int bx, int bz)
    {
        var g = Build(chunkCells: 32);
        var side = g.ChunkCells + 1;
        var a = g.Vertices[az * side + ax];
        var b = g.Vertices[bz * side + bx];
        var target = g.Vertices[z * side + x].Tangent;
        Assert.Equal((a.Position.Y + b.Position.Y) * 0.5f, target.W);
        Assert.Equal((a.Normal + b.Normal) * 0.5f, new Vector3(target.X, target.Y, target.Z));
    }

    [Fact]
    public void Rejects_a_heightfield_that_does_not_divide_into_chunks()
    {
        var field = Heightfield.FromNormalized(new float[50 * 50], 50, 49, 1f);
        Assert.Throws<ArgumentException>(() => new TerrainGeometry(field, 16));
    }

    [Fact]
    public void Every_level_is_a_valid_triangle_list_inside_the_chunk()
    {
        var g = Build();
        Assert.Equal(g.ChunksPerSide * g.ChunksPerSide, g.Chunks.Length);
        foreach (var lod in g.Lods)
        {
            Assert.Equal(0, lod.TotalIndexCount % 3);
            for (var i = lod.FirstIndex; i < lod.FirstIndex + lod.TotalIndexCount; i++)
                Assert.True(g.Indices[i] < g.VerticesPerChunk);
        }
    }

    [Fact]
    public void Coarser_levels_use_fewer_triangles()
    {
        var g = Build(chunkCells: 32);
        for (var i = 1; i < g.LodCount; i++) Assert.True(g.Lods[i].TotalIndexCount < g.Lods[i - 1].TotalIndexCount);
        Assert.Equal(32 * 32 * 6, g.Lods[0].GridIndexCount);
    }

    [Fact]
    public void Grid_triangles_face_up_and_skirt_triangles_face_outward()
    {
        var g = Build();
        var chunk = g.Chunks[0];
        var center = (g.ChunkCells + 1) * (g.ChunkCells + 1) / 2;
        var middle = g.Vertices[chunk.VertexOffset + center].Position;
        foreach (var lod in g.Lods)
        {
            for (var i = lod.FirstIndex; i < lod.FirstIndex + lod.TotalIndexCount; i += 3)
            {
                var a = g.Vertices[chunk.VertexOffset + g.Indices[i]].Position;
                var b = g.Vertices[chunk.VertexOffset + g.Indices[i + 1]].Position;
                var c = g.Vertices[chunk.VertexOffset + g.Indices[i + 2]].Position;
                var normal = Vector3.Cross(b - a, c - a);
                var isGrid = i < lod.FirstIndex + lod.GridIndexCount;
                if (isGrid)
                {
                    Assert.True(normal.Y > 0, "grid triangles must wind counter-clockwise from above");
                }
                else
                {
                    var centroid = (a + b + c) / 3;
                    var outward = new Vector3(centroid.X - middle.X, 0, centroid.Z - middle.Z);
                    Assert.True(Vector3.Dot(normal, outward) > 0, "skirt triangles must face away from the chunk");
                }
            }
        }
    }

    [Fact]
    public void Skirts_hang_below_the_edge_they_copy()
    {
        var g = Build();
        var chunk = g.Chunks[0];
        var side = g.ChunkCells + 1;
        var skirtStart = chunk.VertexOffset + side * side;
        for (var k = 0; k < side; k++)
        {
            var edge = g.Vertices[chunk.VertexOffset + k].Position; // North edge, z = 0.
            var skirt = g.Vertices[skirtStart + k].Position;
            Assert.Equal(edge.X, skirt.X);
            Assert.Equal(edge.Z, skirt.Z);
            Assert.Equal(edge.Y - g.SkirtDepth, skirt.Y, 1e-4f);
            Assert.Equal(g.Vertices[k].Tangent.W - g.SkirtDepth, g.Vertices[skirtStart + k].Tangent.W);
        }
    }

    [Fact]
    public void Level_zero_has_no_error_and_chunk_bounds_contain_the_surface()
    {
        var g = Build();
        Assert.Equal(0f, g.LodErrors[0]);
        Assert.True(g.LodErrors[^1] > 0f);
        foreach (var chunk in g.Chunks)
        {
            for (var i = 0; i < g.VerticesPerChunk; i++)
            {
                var p = g.Vertices[chunk.VertexOffset + i].Position;
                Assert.True(Vector3.Distance(p, chunk.Bounds.Center) <= chunk.Bounds.Radius + 1e-3f);
            }
        }
    }
}
