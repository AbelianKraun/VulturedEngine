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

    private static string RepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Vultured.slnx"))) root = root.Parent;
        return root?.FullName ?? throw new DirectoryNotFoundException("Vultured.slnx was not found.");
    }
}
