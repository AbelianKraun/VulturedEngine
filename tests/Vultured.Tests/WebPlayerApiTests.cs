using System.Numerics;

namespace Vultured.Tests;

/// <summary>The CPU halves of the browser player's audio and Canvas2D, shared with desktop.</summary>
public sealed class WebPlayerApiTests
{
    [Fact]
    public void AttenuationMatchesOpenAlInverseDistanceClamped()
    {
        Assert.Equal(1, AudioAttenuation.InverseClamped(0.5f, 2, 18, 1));
        Assert.Equal(1, AudioAttenuation.InverseClamped(2, 2, 18, 1));
        Assert.Equal(2f / (2 + 6), AudioAttenuation.InverseClamped(8, 2, 18, 1), 5);
        // Past the maximum distance the gain holds, which the Web Audio inverse model does not do on its own.
        Assert.Equal(AudioAttenuation.InverseClamped(18, 2, 18, 1), AudioAttenuation.InverseClamped(60, 2, 18, 1));
        Assert.Equal(1, AudioAttenuation.InverseClamped(40, 2, 18, 0));
    }

    [Fact]
    public void CanvasGeometryLaysOutTextLikeTheDesktopCanvas()
    {
        var font = File.ReadAllBytes(Path.Combine(RepositoryRoot(), "src", "Vultured.Editor", "Fonts", "Inter-Regular.ttf"));
        var canvas = new CanvasGeometry(font);
        canvas.BeginFrame(new Vector2(1600, 900), 2);
        Assert.Equal(new Vector2(800, 450), canvas.Size);

        const string note = "It is your handwriting, but you don't remember writing it.";
        var block = new TextBlock();
        TextLayout.Layout(block, canvas.Font, note, 22, 300);
        Assert.Equal(new Vector2(block.Width, block.Height), canvas.MeasureText(note, 22, 300));
        Assert.True(block.Lines.Count > 1, "A narrow box wraps the note.");

        canvas.DrawRect(Vector2.Zero, canvas.Size, new Vector4(0, 0, 0, 0.5f));
        canvas.PushClip(new Vector2(10, 10), new Vector2(100, 40));
        canvas.DrawText("E  read", new Vector2(20, 20), 19, Vector4.One);
        canvas.PopClip();
        Assert.Equal(2, canvas.Batches.Count);
        Assert.Equal(6, canvas.Batches[0].VertexCount);
        Assert.Equal(canvas.Vertices.Count, canvas.Batches.Sum(batch => batch.VertexCount));
        Assert.Equal((20, 20, 200, 80), canvas.Scissor(canvas.Batches[1], 1600, 900));
        Assert.Equal(0x80000000u, canvas.Vertices[0].Color);

        var version = canvas.AtlasVersion;
        canvas.BeginFrame(new Vector2(800, 450), 1);
        Assert.Empty(canvas.Vertices);
        Assert.Equal(version + 1, canvas.AtlasVersion);
    }

    [Fact]
    public void CanvasGeometryDrawsEachImageInItsOwnBatchAndTextOverTheAtlas()
    {
        var font = File.ReadAllBytes(Path.Combine(RepositoryRoot(), "src", "Vultured.Editor", "Fonts", "Inter-Regular.ttf"));
        var canvas = new CanvasGeometry(font);
        canvas.BeginFrame(new Vector2(800, 450), 1);
        using var icon = new DynamicTexture(2, 2);
        using var other = new DynamicTexture(2, 2);

        canvas.DrawRect(Vector2.Zero, new Vector2(10, 10), Vector4.One);
        canvas.DrawImage(icon, new Vector2(10, 20), new Vector2(30, 40), new Vector4(1, 0, 0, 1), new Vector4(0, 0, 0.5f, 1));
        canvas.DrawImage(icon, Vector2.Zero, Vector2.One);
        canvas.DrawImage(other, Vector2.Zero, Vector2.One);
        canvas.DrawText("A", Vector2.Zero, 16, Vector4.One);

        Assert.Equal([null, icon, other, null], canvas.Batches.Select(batch => (Texture?)batch.Image));
        Assert.Equal(12, canvas.Batches[1].VertexCount);
        var first = canvas.Vertices[canvas.Batches[1].FirstVertex];
        Assert.Equal(new Vector2(10, 20), first.Position);
        Assert.Equal(Vector2.Zero, first.Uv);
        Assert.Equal(new Vector2(0.5f, 1), canvas.Vertices[canvas.Batches[1].FirstVertex + 2].Uv);
        Assert.Equal(0xFF0000FFu, first.Color);
    }

    [Fact]
    public void CanvasGeometryDrawsTheBlurredBackgroundAtItsScreenPositionLikeTheDesktopCanvas()
    {
        var font = File.ReadAllBytes(Path.Combine(RepositoryRoot(), "src", "Vultured.Editor", "Fonts", "Inter-Regular.ttf"));
        var canvas = new CanvasGeometry(font);
        canvas.BeginFrame(new Vector2(1600, 900), 2);

        // A script's frosted panel: nothing for an empty rectangle or no opacity, then the backdrop, a tint and its title.
        canvas.DrawBlurredBackground(new Vector2(10, 10), Vector2.Zero);
        canvas.DrawBlurredBackground(new Vector2(10, 10), new Vector2(50, 50), 0);
        Assert.False(canvas.WantsBackdrop);
        canvas.PushClip(new Vector2(0, 0), new Vector2(500, 100));
        canvas.DrawBlurredBackground(new Vector2(400, 45), new Vector2(200, 90), 0.5f);
        canvas.PopClip();
        canvas.DrawRect(new Vector2(400, 45), new Vector2(200, 90), new Vector4(1, 1, 1, 0.1f));

        Assert.True(canvas.WantsBackdrop);
        Assert.Equal([true, false], canvas.Batches.Select(batch => batch.Backdrop));
        var backdrop = canvas.Batches[0];
        Assert.Equal(6, backdrop.VertexCount);
        Assert.Null(backdrop.Image);
        var first = canvas.Vertices[backdrop.FirstVertex];
        Assert.Equal(new Vector2(400, 45), first.Position);
        Assert.Equal(new Vector2(0.5f, 0.1f), first.Uv);
        Assert.Equal(new Vector2(0.75f, 0.3f), canvas.Vertices[backdrop.FirstVertex + 2].Uv);
        Assert.Equal(0x80FFFFFFu, first.Color);
        Assert.Equal((0, 0, 1000, 200), canvas.Scissor(backdrop, 1600, 900));

        canvas.BeginFrame(new Vector2(1600, 900), 2);
        Assert.False(canvas.WantsBackdrop);
    }

    private static string RepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Vultured.slnx"))) root = root.Parent;
        return root?.FullName ?? throw new DirectoryNotFoundException("Vultured.slnx was not found.");
    }
}
