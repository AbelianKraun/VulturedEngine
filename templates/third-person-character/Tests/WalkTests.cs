using System.Numerics;
using Silk.NET.Input;
using Vultured.Testing;

namespace Scripts;

/// <summary>Tests of the game. Run them from View, Tests in the editor, or with tests_run on the command line.</summary>
public sealed class WalkTests : GameTest
{
    [Test]
    public async Task Running_is_faster_than_walking()
    {
        // The character starts a little above the ground.
        await Seconds(0.5);
        Input.Press(Key.W);
        var walked = await Distance();
        Input.Press(Key.ShiftLeft);
        var ran = await Distance();
        Assert.True(walked > 0.5f, $"The character walked {walked} m in a second.");
        Assert.True(ran > walked * 1.5f, $"It ran {ran} m and walked {walked} m in a second.");
    }

    private async Task<float> Distance()
    {
        var player = Find("Player");
        var start = player.WorldMatrix.Translation;
        await Seconds(1);
        return Vector3.Distance(start, player.WorldMatrix.Translation);
    }
}
