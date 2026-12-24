using System.Numerics;

namespace Vultured.Tests;

public class WorldTextTests
{
    [Fact]
    public void Distance_field_measures_axial_and_diagonal_distances()
    {
        var bitmap = new byte[7 * 7];
        for (var y = 2; y <= 4; y++)
        for (var x = 2; x <= 4; x++)
            bitmap[y * 7 + x] = 255;

        var distance = SignedDistanceField.Generate(bitmap, 7, 7, spread: 2);
        Assert.Equal(1.5f, distance[3 * 7 + 3]);
        Assert.Equal(0.5f, distance[2 * 7 + 2]);
        Assert.Equal(-0.5f, distance[3 * 7 + 5]);
        Assert.Equal(-1.5f, distance[3 * 7 + 6]);
        Assert.Equal(0.5f - MathF.Sqrt(2), distance[1 * 7 + 1], 6);
        Assert.Equal(-2, distance[0]);
    }

    [Fact]
    public void Empty_coverage_saturates_outside()
    {
        var distance = SignedDistanceField.Generate(new byte[15], 3, 5, spread: 8);
        Assert.All(distance, value => Assert.Equal(-8, value));
    }

    [Fact]
    public void Layout_matches_raster_font_and_updates_after_editing()
    {
        string path;
        try { path = SystemFonts.FindDefault(); }
        catch (FileNotFoundException) { return; }

        var data = File.ReadAllBytes(path);
        var raster = new BakedFont(data, [WorldTextFont.RasterSize]);
        var sdf = new WorldTextFont(data);
        var text = new WorldText(new Node(), sdf, "AV   café\r\n\nTo ?") { Alignment = TextAlign.Center };
        var expected = new TextBlock();
        TextLayout.Layout(expected, raster, text.Text, 1, align: text.Alignment);

        var actual = text.Layout();
        Assert.Equal(expected.Glyphs, actual.Glyphs);
        Assert.Equal(expected.Lines, actual.Lines);
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        Assert.Equal(expected.Width / 2, text.AnchorX(actual.Width));
        Assert.Equal(sdf.GetGlyph('?'), sdf.GetGlyph('\u0E5C'));
        Assert.Equal(0, sdf.GetGlyph(' ').Width);

        var glyph = sdf.GetGlyph('A');
        Assert.True(raster.TryGetGlyph(0, new('A'), out var source));
        Assert.Equal(source.OffsetX - (WorldTextFont.Spread + 1), glyph.OffsetX);
        Assert.Equal(source.OffsetY - (WorldTextFont.Spread + 1), glyph.OffsetY);
        var x = (int)(glyph.U0 * WorldTextFont.AtlasWidth);
        var y = (int)(glyph.V0 * sdf.AtlasHeight);
        var rowStart = (y * WorldTextFont.AtlasWidth + x) * 4;
        Assert.Equal(0, sdf.Pixels[rowStart]);
        Assert.Contains(Enumerable.Range(0, (int)glyph.Height), row =>
            Enumerable.Range(0, (int)glyph.Width).Any(column =>
                sdf.Pixels[rowStart + (row * WorldTextFont.AtlasWidth + column) * 4] > 127));

        text.Text = "New\nAV";
        text.Alignment = TextAlign.Right;
        TextLayout.Layout(expected, raster, text.Text, 1, align: text.Alignment);
        Assert.Equal(expected.Glyphs, text.Layout().Glyphs);
        Assert.Equal(expected.Width, text.AnchorX(expected.Width));
    }

    [Fact]
    public void Billboard_axes_face_the_camera_and_ignore_node_rotation_and_scale()
    {
        var camera = new Camera { Yaw = 0.6f, Pitch = -0.3f };
        var world = Matrix4x4.CreateScale(2, 3, 4) * Matrix4x4.CreateRotationZ(1) *
                    Matrix4x4.CreateTranslation(4, 5, 6);
        var basis = WorldTextBasis.Create(world, camera, WorldTextOrientation.Billboard, 2, 0, 800);

        Assert.Equal(world.Translation, basis.Origin);
        AssertVector(camera.Right * 2, basis.Right);
        AssertVector(-camera.Forward, Vector3.Normalize(Vector3.Cross(basis.Down, basis.Right)));
        Assert.Equal(2, basis.Down.Length(), 5);
        Assert.Equal(0, Vector3.Dot(basis.Right, basis.Down), 5);
    }

    [Theory]
    [InlineData(2, 720)]
    [InlineData(40, 1080)]
    public void Billboard_screen_height_is_constant_at_different_view_depths(float depth, int height)
    {
        var camera = new Camera { Yaw = -0.4f, Pitch = 0.5f, FieldOfView = 0.7f };
        var world = Matrix4x4.CreateTranslation(camera.Position + camera.Forward * depth + camera.Right);
        var basis = WorldTextBasis.Create(world, camera, WorldTextOrientation.Billboard, 8, 48, (uint)height);
        var viewProjection = camera.ViewProjection(1.5f);
        var top = Vector4.Transform(new Vector4(basis.At(0, 0), 1), viewProjection);
        var bottom = Vector4.Transform(new Vector4(basis.At(0, 1), 1), viewProjection);
        Assert.InRange((bottom.Y / bottom.W - top.Y / top.W) * height / 2, 47.999f, 48.001f);
    }

    [Fact]
    public void Plane_matches_the_full_node_world_transform()
    {
        var parent = new Node();
        parent.Transform.Scale = new Vector3(1, 2, 3);
        parent.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f);
        var node = parent.Add(new Node());
        node.Transform.Position = new Vector3(1, 2, 3);
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.7f);
        var basis = WorldTextBasis.Create(node.WorldMatrix, new Camera(), WorldTextOrientation.Plane, 3, 48, 720);

        AssertVector(Vector3.Transform(new Vector3(1.5f, -2.25f, 0), node.WorldMatrix), basis.At(0.5f, 0.75f));
    }

    private static void AssertVector(Vector3 expected, Vector3 actual) =>
        Assert.InRange(Vector3.Distance(expected, actual), 0, 1e-5f);
}
