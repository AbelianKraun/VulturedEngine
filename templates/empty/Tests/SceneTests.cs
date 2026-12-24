using Vultured.Testing;

namespace Scripts;

/// <summary>Tests of the game. Run them from View, Tests in the editor, or with tests_run on the command line.</summary>
public sealed class SceneTests : GameTest
{
    [Test]
    public async Task The_scene_runs_for_a_second()
    {
        await Seconds(1);
        Assert.NotNull(Scene.MainCameraNode);
        Assert.NotNull(Scene.SunNode);
    }
}
