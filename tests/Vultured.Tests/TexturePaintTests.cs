using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class TexturePaintTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 1)]
    [InlineData(2.5f, 0.84375f)]
    [InlineData(3, 0.5f)]
    [InlineData(4, 0)]
    [InlineData(5, 0)]
    public void SoftBrushHasSolidCoreAndSmoothFalloff(float distance, float expected)
    {
        var brush = new PaintBrush(4, 0.5f, 1, Vector4.One);
        Assert.Equal(expected, brush.Coverage(distance), 5);
    }

    [Fact]
    public void HardBrushIncludesTheRadiusWithoutFalloff()
    {
        var brush = new PaintBrush(4, 1, 1, Vector4.One);
        Assert.Equal(1, brush.Coverage(4));
        Assert.Equal(0, brush.Coverage(4.01f));
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(1, 1, 7, 3)]
    [InlineData(-3, 4, 0, 3)]
    [InlineData(0.5f, 0.25f, 3.5f, 0.5f)]
    public void UvMappingClampsToTexelCenters(float u, float v, float x, float y)
    {
        Assert.Equal(new Vector2(x, y), TexturePaint.UvToPixel(new Vector2(u, v), 8, 4));
    }

    [Fact]
    public void UvMappingHandlesOneTexelAndRejectsNonFiniteCoordinates()
    {
        Assert.Equal(Vector2.Zero, TexturePaint.UvToPixel(new Vector2(0.5f, 1), 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => TexturePaint.UvToPixel(new Vector2(float.NaN, 0), 8, 4));
    }

    [Fact]
    public void FastStrokeHasNoGapsAndClipsAtTextureEdges()
    {
        const int width = 17, height = 3;
        var pixels = new byte[width * height * 4];
        var from = new Vector2(0, 0);
        var to = new Vector2(16, 0);
        var brush = new PaintBrush(1, 0.5f, 1, Vector4.One);

        Assert.Equal(32, TexturePaint.StrokeSteps(from, to, brush.Radius));
        var start = TexturePaint.Stamp(pixels, width, height, false, from, brush);
        var rest = TexturePaint.Stroke(pixels, width, height, false, from, to, brush);

        Assert.Equal(new TexelRect(0, 0, width, 1), start.Union(rest));
        for (var x = 0; x < width; x++) Assert.Equal(255, pixels[x * 4 + 3]);
        Assert.All(pixels[(width * 4)..], pixel => Assert.Equal(0, pixel));
        Assert.True(TexturePaint.Stroke(pixels, width, height, false, to, to, brush).IsEmpty);
    }

    [Theory]
    [InlineData(PaintBlendMode.Normal, 160, 96, 64, 255)]
    [InlineData(PaintBlendMode.Additive, 224, 160, 128, 255)]
    [InlineData(PaintBlendMode.Multiply, 112, 80, 64, 255)]
    [InlineData(PaintBlendMode.Erase, 128, 128, 128, 128)]
    public void BlendsKnownRgba8Pixels(PaintBlendMode mode, int r, int g, int b, int a)
    {
        byte[] pixels = [128, 128, 128, 255];
        var brush = new PaintBrush(1, 1, 0.5f, new Vector4(0.75f, 0.25f, 0, 1), mode);
        Assert.Equal(new TexelRect(0, 0, 1, 1), TexturePaint.Stamp(pixels, 1, 1, false, Vector2.Zero, brush));
        Assert.Equal(new byte[] { (byte)r, (byte)g, (byte)b, (byte)a }, pixels);
    }

    [Fact]
    public void NormalBlendUsesLinearRgbAndStraightAlpha()
    {
        byte[] transparent = [0, 0, 0, 0];
        var brush = new PaintBrush(1, 1, 0.5f, new Vector4(0.5f, 0, 0, 0.5f));
        TexturePaint.Stamp(transparent, 1, 1, true, Vector2.Zero, brush);
        Assert.Equal(new byte[] { 188, 0, 0, 64 }, transparent);

        byte[] opaque = [0, 0, 0, 255];
        TexturePaint.Stamp(opaque, 1, 1, true, Vector2.Zero, brush);
        Assert.Equal(new byte[] { 99, 0, 0, 255 }, opaque);
    }

    [Fact]
    public void UnchangedTexelsDoNotDirtyTheImage()
    {
        byte[] pixels = [255, 255, 255, 255];
        var brush = new PaintBrush(1, 1, 1, Vector4.One, PaintBlendMode.Additive);
        Assert.True(TexturePaint.Stamp(pixels, 1, 1, false, Vector2.Zero, brush).IsEmpty);
    }

    [Fact]
    public void DirtyUnionCoversDisjointAndOverlappingStamps()
    {
        var first = new TexelRect(2, 3, 2, 4);
        var disjoint = new TexelRect(7, 1, 2, 1);
        var overlap = new TexelRect(1, 4, 3, 4);
        var merged = default(TexelRect).Union(first).Union(disjoint).Union(overlap);
        Assert.Equal(new TexelRect(1, 1, 8, 7), merged);
        Assert.Equal(merged, merged.Union(default));
    }

    [Fact]
    public void The_brush_circle_covers_the_ground_that_the_stroke_paints()
    {
        // Each side of the cube shows the whole texture on 2 x 2 m once it is scaled.
        var node = new Node("Box", HostedCube(), null!);
        var scene = new Scene();
        scene.Root.Add(node);
        foreach (var scale in new[] { 1f, 2f })
        {
            node.Transform.Scale = new(scale);
            Assert.True(scene.Raycast(new Ray(new(0.1f, 0.1f, 9), -Vector3.UnitZ), out var hit));
            Assert.Equal(0.25f * scale, TextureBrush.WorldRadius(hit, 0.25f)!.Value, 4);
        }
        Assert.Null(TextureBrush.WorldRadius(default(SceneHit) with { Node = node, Triangle = -1 }, 0.25f));
    }

    private static Mesh HostedCube()
    {
        var cube = MeshData.Cube();
        return Mesh.CreateHosted([.. cube.Vertices], [.. cube.Indices], MeshUsage.Static);
    }
}
