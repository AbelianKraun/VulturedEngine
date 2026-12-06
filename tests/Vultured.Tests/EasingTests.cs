using Vultured.Animation;

namespace Vultured.Tests;

public class EasingTests
{
    public static TheoryData<EaseType> AllTypes()
    {
        var data = new TheoryData<EaseType>();
        foreach (var type in Enum.GetValues<EaseType>()) data.Add(type);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllTypes))]
    public void Every_curve_starts_at_zero_and_ends_at_one(EaseType type)
    {
        Assert.Equal(0f, Easing.Evaluate(type, 0f));
        Assert.Equal(1f, Easing.Evaluate(type, 1f));
        Assert.Equal(0f, Easing.Evaluate(type, -3f));
        Assert.Equal(1f, Easing.Evaluate(type, 7f));
    }

    [Theory]
    [MemberData(nameof(AllTypes))]
    public void Every_curve_stays_finite(EaseType type)
    {
        for (var i = 0; i <= 1000; i++) Assert.True(float.IsFinite(Easing.Evaluate(type, i / 1000f)));
    }

    [Theory]
    [InlineData(EaseType.Linear, 0.3f, 0.3f)]
    [InlineData(EaseType.QuadIn, 0.5f, 0.25f)]
    [InlineData(EaseType.QuadOut, 0.5f, 0.75f)]
    [InlineData(EaseType.CubicIn, 0.5f, 0.125f)]
    [InlineData(EaseType.CubicOut, 0.5f, 0.875f)]
    [InlineData(EaseType.QuartInOut, 0.25f, 0.03125f)]
    [InlineData(EaseType.QuintIn, 0.5f, 0.03125f)]
    [InlineData(EaseType.SineInOut, 0.5f, 0.5f)]
    [InlineData(EaseType.SineIn, 0.5f, 0.2928932f)]
    [InlineData(EaseType.ExpoOut, 0.5f, 0.96875f)]
    [InlineData(EaseType.CircOut, 0.5f, 0.8660254f)]
    [InlineData(EaseType.BackIn, 0.5f, -0.0876975f)]
    [InlineData(EaseType.ElasticOut, 0.5f, 1.015625f)]
    [InlineData(EaseType.BounceOut, 0.5f, 0.765625f)]
    [InlineData(EaseType.BounceIn, 0.5f, 0.234375f)]
    public void Known_values(EaseType type, float t, float expected) =>
        Assert.Equal(expected, Easing.Evaluate(type, t), 1e-5f);

    [Theory]
    [MemberData(nameof(AllTypes))]
    public void In_out_curves_are_point_symmetric_about_the_middle(EaseType type)
    {
        if (!type.ToString().EndsWith("InOut")) return;
        for (var i = 1; i < 20; i++)
        {
            var t = i / 40f;
            Assert.Equal(1f, Easing.Evaluate(type, t) + Easing.Evaluate(type, 1 - t), 1e-5f);
        }
    }

    [Theory]
    [InlineData(EaseType.QuadIn), InlineData(EaseType.CubicIn), InlineData(EaseType.QuartIn), InlineData(EaseType.QuintIn)]
    [InlineData(EaseType.SineIn), InlineData(EaseType.ExpoIn), InlineData(EaseType.CircIn), InlineData(EaseType.BounceIn)]
    public void Out_is_the_mirror_of_in(EaseType family)
    {
        var easeIn = Easing.Get(family);
        var easeOut = Easing.Get(family + 1); // Each family lists In, Out, InOut in that order.
        for (var i = 0; i <= 20; i++)
            Assert.Equal(1 - easeIn(1 - i / 20f), easeOut(i / 20f), 1e-5f);
    }

    [Theory]
    [InlineData(EaseType.QuadInOut), InlineData(EaseType.CubicOut), InlineData(EaseType.QuintIn), InlineData(EaseType.SineInOut)]
    [InlineData(EaseType.CircInOut), InlineData(EaseType.ExpoInOut)]
    public void Smooth_curves_never_decrease(EaseType type)
    {
        var previous = 0f;
        for (var i = 0; i <= 500; i++)
        {
            var value = Easing.Evaluate(type, i / 500f);
            Assert.True(value >= previous - 1e-6f);
            previous = value;
        }
    }

    [Fact]
    public void Back_and_elastic_overshoot_while_the_others_do_not()
    {
        float Lowest(EaseType type) => Enumerable.Range(0, 1001).Min(i => Easing.Evaluate(type, i / 1000f));
        float Highest(EaseType type) => Enumerable.Range(0, 1001).Max(i => Easing.Evaluate(type, i / 1000f));
        Assert.True(Lowest(EaseType.BackIn) < -0.05f);
        Assert.True(Highest(EaseType.BackOut) > 1.05f);
        Assert.True(Highest(EaseType.ElasticOut) > 1.05f);
        Assert.True(Highest(EaseType.BounceOut) <= 1f);
        Assert.True(Lowest(EaseType.CubicInOut) >= 0f);
    }

    [Fact]
    public void Bounce_touches_one_after_each_bounce()
    {
        Assert.Equal(1f, Easing.Evaluate(EaseType.BounceOut, 1f / 2.75f), 1e-5f);
        Assert.Equal(1f, Easing.Evaluate(EaseType.BounceOut, 2f / 2.75f), 1e-5f);
        Assert.Equal(1f, Easing.Evaluate(EaseType.BounceOut, 2.5f / 2.75f), 1e-5f);
    }

    [Theory]
    [InlineData(0.42f, 0f, 0.58f, 1f)] // CSS ease-in-out
    [InlineData(0.25f, 0.1f, 0.25f, 1f)] // CSS ease
    [InlineData(0.68f, -0.55f, 0.27f, 1.55f)] // overshooting
    [InlineData(0f, 0.9f, 1f, 0.1f)] // flat spots at both ends
    public void Cubic_bezier_follows_the_curve_it_describes(float x1, float y1, float x2, float y2)
    {
        var ease = Easing.CubicBezier(x1, y1, x2, y2);
        for (var i = 1; i < 40; i++)
        {
            var s = i / 40f;
            var r = 1 - s;
            var x = 3 * r * r * s * x1 + 3 * r * s * s * x2 + s * s * s;
            var y = 3 * r * r * s * y1 + 3 * r * s * s * y2 + s * s * s;
            Assert.Equal(y, ease(x), 1e-3f);
        }
        Assert.Equal(0f, ease(0));
        Assert.Equal(1f, ease(1));
    }

    [Fact]
    public void Cubic_bezier_symmetric_curve_crosses_the_middle_and_linear_is_identity()
    {
        Assert.Equal(0.5f, Easing.CubicBezier(0.42f, 0, 0.58f, 1)(0.5f), 1e-4f);
        Assert.Equal(0.3f, Easing.CubicBezier(0, 0, 1, 1)(0.3f), 1e-6f);
        Assert.Throws<ArgumentOutOfRangeException>(() => Easing.CubicBezier(1.5f, 0, 0.5f, 1));
    }

    [Fact]
    public void Steps_match_the_css_jump_terms()
    {
        var end = Easing.Steps(4);
        Assert.Equal(new[] { 0f, 0f, 0.25f, 0.5f, 0.75f, 1f }, new[] { end(0), end(0.24f), end(0.25f), end(0.5f), end(0.99f), end(1) });

        var start = Easing.Steps(4, StepPosition.JumpStart);
        Assert.Equal(0.25f, start(0.01f));
        Assert.Equal(0.5f, start(0.25f));
        Assert.Equal(1f, start(0.99f));

        var none = Easing.Steps(3, StepPosition.JumpNone);
        Assert.Equal(0f, none(0.2f));
        Assert.Equal(0.5f, none(0.4f));
        Assert.Equal(1f, none(0.7f));

        var both = Easing.Steps(3, StepPosition.JumpBoth);
        Assert.Equal(0.25f, both(0.1f));
        Assert.Equal(0.75f, both(0.9f));

        Assert.Throws<ArgumentOutOfRangeException>(() => Easing.Steps(0));
    }
}
