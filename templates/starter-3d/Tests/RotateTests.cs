using System.Numerics;
using Vultured.Testing;

namespace Scripts;

/// <summary>Tests of the game. Run them from View, Tests in the editor, or with tests_run on the command line.</summary>
public sealed class RotateTests : GameTest
{
    [Test]
    public async Task The_cube_turns_at_its_speed()
    {
        var cube = Find("Cube");
        Get<Rotate>(cube).Speed = 90;
        var before = cube.Transform.Rotation;

        await Seconds(1);

        var turned = Quaternion.Conjugate(before) * cube.Transform.Rotation;
        Assert.Near(90, float.RadiansToDegrees(2 * MathF.Acos(MathF.Abs(turned.W))), tolerance: 0.5);
    }
}
