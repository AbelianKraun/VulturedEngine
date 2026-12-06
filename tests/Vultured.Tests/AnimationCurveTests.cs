using Vultured.Animation;

namespace Vultured.Tests;

public class AnimationCurveTests
{
    [Fact]
    public void Linear_curve_interpolates_and_reports_its_slope()
    {
        var curve = AnimationCurve.Linear(0, 0, 2, 4);
        Assert.Equal(1f, curve.Evaluate(0.5f), 1e-6f);
        Assert.Equal(3f, curve.Evaluate(1.5f), 1e-6f);
        Assert.Equal(2f, curve.EvaluateDerivative(1f), 1e-6f);
        Assert.Equal(2f, curve.Duration);
    }

    [Fact]
    public void Empty_and_single_key_curves_are_constant()
    {
        Assert.Equal(0f, new AnimationCurve().Evaluate(3));
        var single = new AnimationCurve([new Keyframe(1, 5)]);
        Assert.Equal(5f, single.Evaluate(-10));
        Assert.Equal(5f, single.Evaluate(10));
        Assert.Equal(0f, single.EvaluateDerivative(1));
    }

    [Fact]
    public void Ease_in_out_preset_is_a_smoothstep_with_flat_ends()
    {
        var curve = AnimationCurve.EaseInOut(0, 0, 1, 1);
        Assert.Equal(0.5f, curve.Evaluate(0.5f), 1e-6f);
        Assert.Equal(0.15625f, curve.Evaluate(0.25f), 1e-6f); // 3s^2 - 2s^3
        Assert.Equal(0f, curve.EvaluateDerivative(0f), 1e-6f);
        Assert.Equal(0f, curve.EvaluateDerivative(1f), 1e-6f);
        Assert.Equal(1.5f, curve.EvaluateDerivative(0.5f), 1e-5f);
    }

    [Fact]
    public void Constant_keys_hold_until_the_next_key()
    {
        var curve = new AnimationCurve();
        curve.AddKey(0, 1, KeyInterpolation.Constant);
        curve.AddKey(1, 3, KeyInterpolation.Constant);
        curve.AddKey(2, 7);
        Assert.Equal(1f, curve.Evaluate(0.99f));
        Assert.Equal(3f, curve.Evaluate(1f));
        Assert.Equal(3f, curve.Evaluate(1.99f));
        Assert.Equal(7f, curve.Evaluate(2f));
        Assert.Equal(0f, curve.EvaluateDerivative(0.5f));
    }

    [Fact]
    public void Auto_tangents_reproduce_a_parabola_between_interior_keys()
    {
        var curve = new AnimationCurve();
        for (var x = 0; x <= 3; x++) curve.AddKey(x, x * x);
        Assert.Equal(2.25f, curve.Evaluate(1.5f), 1e-5f);
        Assert.Equal(3f, curve.EvaluateDerivative(1.5f), 1e-5f);
        Assert.Equal(1f, curve.Evaluate(1f));
    }

    [Fact]
    public void Clamped_tangents_do_not_overshoot_where_auto_tangents_do()
    {
        AnimationCurve Build(TangentMode mode)
        {
            var curve = new AnimationCurve();
            foreach (var (t, v) in new[] { (0f, 0f), (1f, 1f), (2f, 1f), (3f, 0f) }) curve.AddKey(t, v, tangents: mode);
            return curve;
        }
        var samples = Enumerable.Range(0, 301).Select(i => i / 100f).ToArray();
        Assert.True(samples.Max(Build(TangentMode.Auto).Evaluate) > 1.01f);
        var clamped = Build(TangentMode.Clamped);
        Assert.All(samples, t => Assert.InRange(clamped.Evaluate(t), -1e-5f, 1 + 1e-5f));
    }

    [Fact]
    public void Free_tangents_set_the_slope_at_the_key()
    {
        var curve = new AnimationCurve();
        curve.AddKey(new Keyframe(0, 0, OutTangent: 2, Tangents: TangentMode.Free));
        curve.AddKey(new Keyframe(1, 1, InTangent: 0, Tangents: TangentMode.Free));
        Assert.Equal(2f, curve.EvaluateDerivative(0f), 1e-5f);
        Assert.Equal(0f, curve.EvaluateDerivative(1f), 1e-5f);
        Assert.Equal(1f, curve.Evaluate(1f), 1e-6f);
    }

    [Fact]
    public void Derivative_matches_a_finite_difference()
    {
        var curve = new AnimationCurve();
        foreach (var (t, v) in new[] { (0f, 0f), (0.7f, 2f), (1.1f, -1f), (2f, 0.5f) }) curve.AddKey(t, v);
        for (var t = 0.05f; t < 1.95f; t += 0.1f)
        {
            var numeric = (curve.Evaluate(t + 1e-3f) - curve.Evaluate(t - 1e-3f)) / 2e-3f;
            Assert.Equal(numeric, curve.EvaluateDerivative(t), 5e-2f);
        }
    }

    [Fact]
    public void Wrap_modes_extend_the_curve()
    {
        var loop = AnimationCurve.Linear(0, 0, 1, 1);
        loop.PreWrap = loop.PostWrap = WrapMode.Loop;
        Assert.Equal(0.25f, loop.Evaluate(1.25f), 1e-5f);
        Assert.Equal(0.75f, loop.Evaluate(-0.25f), 1e-5f);
        Assert.Equal(0.5f, loop.Evaluate(7.5f), 1e-5f);

        var pingPong = AnimationCurve.Linear(0, 0, 1, 1);
        pingPong.PreWrap = pingPong.PostWrap = WrapMode.PingPong;
        Assert.Equal(0.75f, pingPong.Evaluate(1.25f), 1e-5f);
        Assert.Equal(-1f, pingPong.EvaluateDerivative(1.25f), 1e-5f);
        Assert.Equal(0.25f, pingPong.Evaluate(-0.25f), 1e-5f);
        Assert.Equal(0.25f, pingPong.Evaluate(2.25f), 1e-5f);

        var clamp = AnimationCurve.Linear(0, 2, 1, 3);
        Assert.Equal(2f, clamp.Evaluate(-5));
        Assert.Equal(3f, clamp.Evaluate(5));
    }

    [Fact]
    public void Keys_stay_sorted_and_a_key_at_the_same_time_replaces_the_old_one()
    {
        var curve = new AnimationCurve();
        curve.AddKey(2, 20);
        curve.AddKey(0, 0);
        curve.AddKey(1, 10);
        curve.AddKey(1, 12);
        Assert.Equal([0f, 1f, 2f], curve.Keys.Select(k => k.Time));
        Assert.Equal(12f, curve.Keys[1].Value);
        Assert.Throws<ArgumentException>(() => curve.SetKey(1, new Keyframe(2.5f, 0)));
        Assert.Throws<ArgumentException>(() => curve.AddKey(float.NaN, 0));
    }

    [Fact]
    public void Editing_a_key_updates_the_curve()
    {
        var curve = AnimationCurve.Linear(0, 0, 1, 1);
        Assert.Equal(0.5f, curve.Evaluate(0.5f), 1e-6f);
        curve.SetKey(1, new Keyframe(1, 3, Interpolation: KeyInterpolation.Linear));
        Assert.Equal(1.5f, curve.Evaluate(0.5f), 1e-6f);
        curve.RemoveKey(1);
        Assert.Equal(0f, curve.Evaluate(0.5f));
    }

    [Fact]
    public void A_curve_works_as_a_custom_easing_in_a_tween()
    {
        var curve = AnimationCurve.EaseInOut(0, 0, 1, 1);
        var value = 0f;
        var tween = Tween.Float(0, 10, 1, v => value = v).SetEase(curve.AsEasing());
        tween.Advance(0.25f);
        Assert.Equal(1.5625f, value, 1e-4f);
        tween.Advance(0.75f);
        Assert.Equal(10f, value);
    }
}
