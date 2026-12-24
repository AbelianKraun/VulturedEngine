using System.Numerics;
using Silk.NET.Input;
using Vultured.Testing;

namespace Scripts;

/// <summary>Tests of the game. Run them from View, Tests in the editor, or with tests_run on the command line.</summary>
public sealed class WalkTests : GameTest
{
    [Test]
    public async Task W_walks_and_space_jumps()
    {
        var player = Find("Player");
        // The player starts a little above the ground.
        await Seconds(0.5);
        var start = player.WorldMatrix.Translation;

        Input.Press(Key.W);
        await Until(() => Vector3.Distance(start, player.WorldMatrix.Translation) > 2, timeout: 3);
        Input.Release(Key.W);

        var ground = player.WorldMatrix.Translation.Y;
        await Input.Tap(Key.Space);
        await Until(() => player.WorldMatrix.Translation.Y > ground + 0.5f, timeout: 1);
    }
}
