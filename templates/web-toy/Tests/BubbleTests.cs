using Vultured.Testing;

namespace Scripts;

/// <summary>Tests of the game. Run them from View, Tests in the editor, or with tests_run on the command line.</summary>
public sealed class BubbleTests : GameTest
{
    [Test]
    public async Task A_click_pops_a_bubble()
    {
        await Until(() => FindAll("Bubble").Any(node => node.WorldMatrix.Translation.Y > 1));
        var bubble = FindAll("Bubble").First(node => node.WorldMatrix.Translation.Y > 1);

        var size = App.Canvas.Size * App.Canvas.Scale;
        await Input.Click(Scene.MainCamera.WorldToScreenPoint(bubble.WorldMatrix.Translation, size).Position);

        Assert.False(FindAll("Bubble").Contains(bubble), "The bubble is still there.");
    }
}
