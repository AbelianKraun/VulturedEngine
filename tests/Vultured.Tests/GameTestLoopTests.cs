using System.Numerics;
using Vultured.Testing;
using Assert = Xunit.Assert;
using Check = Vultured.Testing.Assert;

namespace Vultured.Tests;

public sealed class GameTestLoopTests
{
    private sealed class Sample : GameTest
    {
        [Test(Scene = "Level", TimeLimit = 5, Width = 320, Height = 200)] public async Task B() => await Frames(1);
        [Test] public void A() { }
        public void NotATest() { }
    }

    public sealed class Wrong
    {
        [Test] public void Lonely() { }
    }

    public sealed class WrongMethods : GameTest
    {
        [Test] public void WithParameter(int count) { }
    }

    public sealed class Forgotten : GameTest
    {
        [Test] public async void Nobody_waits() => await Frames(1);
    }

    private static int FramesUntilCompleted(GameTestLoop loop)
    {
        var frames = 0;
        for (; !loop.Completed && frames < 10_000; frames++) loop.Advance();
        return frames;
    }

    [Fact]
    public void Waits_count_frames_at_sixty_a_second()
    {
        var loop = new GameTestLoop();
        var seen = new List<long>();
        loop.Start(async () =>
        {
            seen.Add(loop.Frame);
            await loop.Frames(3);
            seen.Add(loop.Frame);
            await loop.Frames(GameTestLoop.ToFrames(0.5));
            seen.Add(loop.Frame);
            await loop.Frames(0);
        });
        Assert.Equal(33, FramesUntilCompleted(loop));
        Assert.Equal([0, 3, 33], seen);
        Assert.Null(loop.Failure);
    }

    [Fact]
    public void Until_ends_when_its_condition_holds_and_fails_after_its_timeout()
    {
        var loop = new GameTestLoop();
        loop.Start(async () =>
        {
            await loop.Until(() => loop.Frame == 5, 1, "frame 5");
            Assert.Equal(5, loop.Frame);
            await loop.Until(() => false, 0.1, "the door is open");
        });
        loop.Advance();
        Assert.Equal("frame 5", loop.Waiting);
        FramesUntilCompleted(loop);
        Assert.Equal(11, loop.Frame);
        Assert.Contains("0.1 s in vain until the door is open", Assert.IsType<TestFailedException>(loop.Failure).Message);
    }

    [Fact]
    public void Two_waits_run_side_by_side()
    {
        var loop = new GameTestLoop();
        loop.Start(() => Task.WhenAll(loop.Frames(4), loop.Until(() => loop.Frame == 7, 1, "")));
        Assert.Equal(7, FramesUntilCompleted(loop));
    }

    [Fact]
    public void An_exception_ends_the_test_wherever_it_comes_from()
    {
        var direct = new GameTestLoop();
        direct.Start(() => throw new InvalidOperationException("direct"));
        Assert.Equal("direct", direct.Failure!.Message);

        var condition = new GameTestLoop();
        condition.Start(async () => await condition.Until(() => condition.Frame < 2 ? false : throw new InvalidOperationException("condition"), 1, ""));
        FramesUntilCompleted(condition);
        Assert.Equal("condition", condition.Failure!.Message);

        var forgotten = new GameTestLoop();
        async void Forget()
        {
            await forgotten.Frames(1);
            throw new InvalidOperationException("forgotten");
        }
        forgotten.Start(async () => { Forget(); await forgotten.Frames(100); });
        FramesUntilCompleted(forgotten);
        Assert.Equal("forgotten", forgotten.Failure!.Message);
        Assert.True(forgotten.Frame < 5);
    }

    [Fact]
    public void Tests_are_found_by_their_attribute_with_what_it_sets()
    {
        var tests = GameTestCase.Find([typeof(Sample), typeof(string)]);
        Assert.Equal(["A", "B"], tests.Select(test => test.Method));
        Assert.Equal((null, TestAttribute.DefaultTimeLimit, 1280), (tests[0].Scene, tests[0].TimeLimit, tests[0].Width));
        Assert.Equal(("Level", 5, 320, 200), (tests[1].Scene, tests[1].TimeLimit, tests[1].Width, tests[1].Height));
    }

    [Theory]
    [InlineData(typeof(Wrong), "GameTest")]
    [InlineData(typeof(WrongMethods), "without parameters")]
    [InlineData(typeof(Forgotten), "returns Task")]
    public void A_method_that_cannot_be_a_test_says_why(Type type, string reason) =>
        Assert.Contains(reason, Assert.Throws<InvalidDataException>(() => GameTestCase.Find([type])).Message);

    [Fact]
    public void A_failed_check_shows_the_expression_and_both_values()
    {
        var speed = 3;
        Assert.Equal("Expected speed to be 4, but it is 3.", Assert.Throws<TestFailedException>(() => Check.Equal(4, speed)).Message);
        Assert.Equal("Expected speed > 5 to be true.", Assert.Throws<TestFailedException>(() => Check.True(speed > 5)).Message);
        Assert.Throws<TestFailedException>(() => Check.Near(1, double.NaN));
        Assert.Throws<TestFailedException>(() => Check.Near(Vector3.Zero, Vector3.UnitX, 0.5f));
        Assert.Throws<TestFailedException>(() => Check.InRange(speed, 4, 9));
        Assert.Throws<TestFailedException>(() => Check.NotNull<string>(null));
        Check.Equal([1, 2], new List<int> { 1, 2 }.ToArray());
        Check.Near(1, 1.005);
        Check.InRange(speed, 3, 3);
    }

    [Fact]
    public void A_tolerance_needs_both_few_differing_pixels_and_a_high_ratio()
    {
        var tolerance = new ImageTolerance(MaxFraction: 0.1, MinPsnr: 30);
        Assert.True(tolerance.Accepts(new(5, 100, 50, 31)));
        Assert.False(tolerance.Accepts(new(11, 100, 50, 31)));
        Assert.False(tolerance.Accepts(new(0, 100, 5, 29)));
        Assert.True(tolerance.Accepts(new(0, 100, 0, double.PositiveInfinity)));
    }
}
