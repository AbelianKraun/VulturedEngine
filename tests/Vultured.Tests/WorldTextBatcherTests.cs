using System.Numerics;

namespace Vultured.Tests;

public sealed class WorldTextBatcherTests
{
    private static readonly Lazy<WorldTextFont> Inter = new(() => new WorldTextFont(File.ReadAllBytes(
        Path.Combine(RepositoryRoot(), "src", "Vultured.Editor", "Fonts", "Inter-Regular.ttf"))));

    [Fact]
    public void Depth_tested_labels_draw_back_to_front_before_the_labels_on_top()
    {
        var camera = new Camera();
        var near = Label("AB", camera.Forward * 4);
        var far = Label("CDE", camera.Forward * 12);
        var top = Label("F", camera.Forward * 2);
        top.DrawOnTop = true;
        var batcher = new WorldTextBatcher();

        batcher.Prepare(camera, 600, [top, near, far]);

        Assert.Equal([new(Inter.Value, 0, 5, false), new WorldTextBatcher.Batch(Inter.Value, 5, 1, true)], batcher.Batches);
        Assert.True(batcher.Glyphs[0].Origin.Z < batcher.Glyphs[3].Origin.Z, "The far label's glyphs come first.");
    }

    [Fact]
    public void A_script_edit_or_a_hidden_node_changes_the_next_batch()
    {
        var camera = new Camera();
        var sign = Label("VULTURED", camera.Forward * 6);
        var batcher = new WorldTextBatcher();
        batcher.Prepare(camera, 600, [sign]);
        Assert.Equal(8, batcher.Glyphs.Count);

        sign.Text = "HELLO, WEB";
        batcher.Prepare(camera, 600, [sign]);
        Assert.Equal(9, batcher.Glyphs.Count);

        sign.Node.Visible = false;
        batcher.Prepare(camera, 600, [sign]);
        Assert.Empty(batcher.Glyphs);
        Assert.Empty(batcher.Batches);
    }

    private static WorldText Label(string text, Vector3 position)
    {
        var node = new Node();
        node.Transform.Position = position;
        return new WorldText(node, Inter.Value, text) { Size = 0.5f };
    }

    private static string RepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Vultured.slnx"))) root = root.Parent;
        return root?.FullName ?? throw new DirectoryNotFoundException("Vultured.slnx was not found.");
    }
}
