using Vultured.Testing;

namespace Scripts;

/// <summary>Tests of the game. Run them from View, Tests in the editor, or with tests_run on the command line.</summary>
public sealed class LanternTests : GameTest
{
    [Test]
    public async Task The_lantern_runs_and_jumps()
    {
        var lantern = Find("Lantern");
        await Seconds(0.5);
        var start = lantern.WorldMatrix.Translation;

        // Actions work whatever keys or buttons they are bound to.
        Input.Set("Move", 1);
        await Until(() => lantern.WorldMatrix.Translation.X > start.X + 2, timeout: 3);
        Input.Press("Jump");
        await Until(() => lantern.WorldMatrix.Translation.Y > start.Y + 1, timeout: 2);
    }
}
