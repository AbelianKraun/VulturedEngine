using Vultured.Testing;

namespace Scripts;

/// <summary>Tests of the game. Run them from View, Tests in the editor, or with tests_run on the command line.</summary>
public sealed class SwayTests : GameTest
{
    [Test]
    public async Task The_crate_sways_to_its_angle()
    {
        var crate = Find("Crate");
        var sway = Get<Sway>(crate);

        // A quarter of a swing takes it all the way to one side.
        await Seconds(0.25 / sway.Speed);

        var angle = 2 * MathF.Asin(crate.Transform.Rotation.Z);
        Assert.Near(sway.Angle, float.RadiansToDegrees(angle), tolerance: 0.5);
    }
}
