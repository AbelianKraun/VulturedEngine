namespace Vultured.Tests;

public class IblScheduleTests
{
    [Fact]
    public void A_lighting_change_rebakes_after_the_minimum_interval() =>
        Assert.Equal([false, true], [IblSchedule.Due(true, 0.05, 0), IblSchedule.Due(true, IblSchedule.MinRebuildSeconds, 0)]);

    [Fact]
    public void Drifting_clouds_rebake_every_refresh_and_a_clear_sky_does_not()
    {
        Assert.False(IblSchedule.Due(false, IblSchedule.RefreshSeconds - 0.01, 0.9f));
        Assert.True(IblSchedule.Due(false, IblSchedule.RefreshSeconds, 0.9f));
        Assert.False(IblSchedule.Due(false, 60, 0));
    }

    [Fact]
    public void A_clock_that_went_back_rebakes() => Assert.True(IblSchedule.Due(false, -1, 0));
}
