using System.Numerics;
using Vultured.Animation;

namespace Vultured.Tests;

public class TweenTests
{
    [Fact]
    public void Tween_runs_linearly_and_completes_once()
    {
        var value = -1f;
        var completed = 0;
        var tween = Tween.Float(0, 10, 2, v => value = v).OnComplete(() => completed++);
        Assert.Equal(0f, tween.Advance(1));
        Assert.Equal(5f, value, 1e-5f);
        Assert.False(tween.IsFinished);
        tween.Advance(1);
        Assert.Equal(10f, value);
        Assert.True(tween.IsFinished);
        tween.Advance(1);
        Assert.Equal(1, completed);
        Assert.Equal(10f, value);
    }

    [Fact]
    public void Advance_returns_the_time_left_over_after_finishing()
    {
        var tween = Tween.Float(0, 1, 1, _ => { });
        Assert.Equal(0.5f, tween.Advance(1.5f), 1e-6f);
        Assert.Equal(2f, tween.Advance(2f));
    }

    [Fact]
    public void Ease_shapes_the_progress()
    {
        var value = 0f;
        var tween = Tween.Float(0, 8, 1, v => value = v).SetEase(EaseType.QuadIn);
        tween.Advance(0.5f);
        Assert.Equal(2f, value, 1e-5f);

        tween = Tween.Float(0, 8, 1, v => value = v).SetEase(Easing.CubicBezier(0.42f, 0, 0.58f, 1));
        tween.Advance(0.5f);
        Assert.Equal(4f, value, 1e-3f);
    }

    [Fact]
    public void Delay_postpones_the_first_update()
    {
        var updates = 0;
        var value = 0f;
        var tween = Tween.Float(0, 10, 1, v => value = v).SetDelay(0.5f).OnUpdate(_ => updates++);
        Assert.Equal(1.5f, tween.Duration);
        tween.Advance(0.4f);
        Assert.Equal(0, updates);
        tween.Advance(0.6f);
        Assert.Equal(1, updates);
        Assert.Equal(5f, value, 1e-5f); // 0.1 s of the 0.6 s step went to the delay, leaving 0.5 s of a 1 s tween over 10.
    }

    [Fact]
    public void Repeat_plays_again_and_yoyo_runs_every_other_pass_backwards()
    {
        var value = 0f;
        var plain = Tween.Float(0, 10, 1, v => value = v).SetRepeat(1);
        plain.Advance(1.25f);
        Assert.Equal(2.5f, value, 1e-4f);
        plain.Advance(0.75f);
        Assert.Equal(10f, value);
        Assert.True(plain.IsFinished);

        var yoyo = Tween.Float(0, 10, 1, v => value = v).SetRepeat(1, yoyo: true);
        yoyo.Advance(1.25f);
        Assert.Equal(7.5f, value, 1e-4f);
        yoyo.Advance(0.75f);
        Assert.Equal(0f, value, 1e-5f);
        Assert.True(yoyo.IsFinished);
        Assert.Equal(2f, yoyo.Duration);
    }

    [Fact]
    public void Endless_repeat_never_finishes()
    {
        var tween = Tween.Float(0, 1, 0.5f, _ => { }).SetRepeat(-1, yoyo: true);
        for (var i = 0; i < 1000; i++) tween.Advance(0.37f);
        Assert.False(tween.IsFinished);
        Assert.True(float.IsPositiveInfinity(tween.Duration));
    }

    [Fact]
    public void Zero_duration_tween_jumps_to_the_end_value()
    {
        var value = 0f;
        var tween = Tween.Float(0, 5, 0, v => value = v);
        Assert.Equal(0.25f, tween.Advance(0.25f));
        Assert.Equal(5f, value);
        Assert.True(tween.IsFinished);
    }

    [Fact]
    public void Reset_lets_a_tween_play_again()
    {
        var value = 0f;
        var tween = Tween.Float(0, 4, 1, v => value = v);
        tween.Advance(2);
        tween.Reset();
        tween.Advance(0.5f);
        Assert.Equal(2f, value, 1e-5f);
    }

    [Fact]
    public void Quaternion_tween_follows_the_shortest_arc_at_constant_angular_speed()
    {
        var q = Quaternion.Identity;
        var target = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var tween = Tween.Quaternion(Quaternion.Identity, target, 1, v => q = v);
        tween.Advance(0.5f);
        var angle = 2 * MathF.Acos(Math.Clamp(Math.Abs(q.W), 0, 1));
        Assert.Equal(MathF.PI / 4, angle, 1e-4f);
        Assert.Equal(1f, q.Length(), 1e-5f);
        tween.Advance(0.5f);
        Assert.True(MathF.Abs(Quaternion.Dot(q, target)) > 0.99999f);
    }

    [Fact]
    public void Vector_and_colour_tweens_blend_every_component()
    {
        var v = Vector3.Zero;
        Tween.Vector3(Vector3.Zero, new Vector3(2, 4, 6), 2, x => v = x).Advance(1);
        Assert.Equal(new Vector3(1, 2, 3), v);

        var color = Vector4.Zero;
        Tween.Color(new Vector4(1, 0, 0, 1), new Vector4(0, 0, 1, 0), 1, c => color = c).Advance(0.25f);
        Assert.Equal(new Vector4(0.75f, 0, 0.25f, 0.75f), color);
    }

    [Fact]
    public void Sequence_runs_steps_in_order_with_exact_timing()
    {
        var a = 0f;
        var b = 0f;
        var calls = 0;
        var sequence = new TweenSequence()
            .Then(Tween.Float(0, 1, 1, v => a = v))
            .Wait(0.5f)
            .Call(() => calls++)
            .Then(Tween.Float(0, 1, 1, v => b = v));
        Assert.Equal(2.5f, sequence.Duration);

        sequence.Advance(0.9f);
        Assert.Equal(0.9f, a, 1e-5f);
        Assert.Equal(0f, b);
        sequence.Advance(0.2f); // 1.1 s: first tween done, 0.1 s into the wait.
        Assert.Equal(1f, a);
        Assert.Equal(0, calls);
        sequence.Advance(0.5f); // 1.6 s: wait over at 1.5, second tween 0.1 s in.
        Assert.Equal(1, calls);
        Assert.Equal(0.1f, b, 1e-5f);
        Assert.False(sequence.IsFinished);
        Assert.Equal(0.6f, sequence.Advance(1.5f), 1e-5f); // 3.1 s total against 2.5 s.
        Assert.True(sequence.IsFinished);
        Assert.Equal(1f, b);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Sequence_starting_values_do_not_clobber_earlier_steps_on_the_same_property()
    {
        var value = -1f;
        var sequence = new TweenSequence()
            .Then(Tween.Float(0, 1, 1, v => value = v))
            .Then(Tween.Float(1, 2, 1, v => value = v));
        sequence.Advance(0.5f);
        Assert.Equal(0.5f, value, 1e-5f);
        sequence.Advance(1f);
        Assert.Equal(1.5f, value, 1e-5f);
    }

    [Fact]
    public void One_huge_step_runs_every_step_exactly_once()
    {
        var order = new List<string>();
        var sequence = new TweenSequence()
            .Call(() => order.Add("a"))
            .Wait(1)
            .Call(() => order.Add("b"))
            .Then(Tween.Float(0, 1, 1, _ => order.Add("tween")).OnComplete(() => order.Add("done")));
        Assert.Equal(8f, sequence.Advance(10f), 1e-5f);
        Assert.Equal(["a", "b", "tween", "done"], order);
    }

    [Fact]
    public void Sequence_repeats_whole_rounds()
    {
        var calls = 0;
        var sequence = new TweenSequence().Wait(1).Call(() => calls++).SetRepeat(2);
        Assert.Equal(3f, sequence.Duration);
        sequence.Advance(2.5f);
        Assert.Equal(2, calls);
        sequence.Advance(0.5f);
        Assert.Equal(3, calls);
        Assert.True(sequence.IsFinished);
    }

    [Fact]
    public void Group_plays_members_together_and_ends_with_the_longest()
    {
        float a = 0, b = 0;
        var completed = 0;
        var group = new TweenGroup()
            .With(Tween.Float(0, 10, 1, v => a = v))
            .With(Tween.Float(0, 10, 2, v => b = v))
            .OnComplete(() => completed++);
        Assert.Equal(2f, group.Duration);
        group.Advance(1.5f);
        Assert.Equal(10f, a);
        Assert.Equal(7.5f, b, 1e-5f);
        Assert.False(group.IsFinished);
        Assert.Equal(0.25f, group.Advance(0.75f), 1e-5f);
        Assert.True(group.IsFinished);
        Assert.Equal(1, completed);
    }

    [Fact]
    public void Groups_nest_inside_sequences()
    {
        float a = 0, b = 0, c = 0;
        var sequence = new TweenSequence()
            .Then(new TweenGroup().With(Tween.Float(0, 1, 1, v => a = v)).With(Tween.Float(0, 1, 2, v => b = v)))
            .Then(Tween.Float(0, 1, 1, v => c = v));
        Assert.Equal(3f, sequence.Duration);
        sequence.Advance(2.5f);
        Assert.Equal(1f, a);
        Assert.Equal(1f, b);
        Assert.Equal(0.5f, c, 1e-5f);
    }

    [Fact]
    public void Manager_ticks_by_time_and_drops_finished_tweens()
    {
        var manager = new TweenManager();
        var value = 0f;
        manager.Run(Tween.Float(0, 1, 1, v => value = v));
        Assert.Equal(1, manager.Count);

        var time = new Time { MaxDelta = 1f };
        time.Advance(0.25);
        manager.Update(time);
        Assert.Equal(0.25f, value, 1e-5f);
        manager.Update(1f);
        Assert.Equal(1f, value);
        Assert.Equal(0, manager.Count);
    }

    [Fact]
    public void Manager_time_scale_pauses_and_slows()
    {
        var manager = new TweenManager { TimeScale = 0f };
        var value = 0f;
        manager.Run(Tween.Float(0, 1, 1, v => value = v));
        manager.Update(5f);
        Assert.Equal(0f, value);
        manager.TimeScale = 0.5f;
        manager.Update(1f);
        Assert.Equal(0.5f, value, 1e-5f);
    }

    [Fact]
    public void Killed_tween_stops_without_completing()
    {
        var manager = new TweenManager();
        var completed = false;
        var value = 0f;
        var tween = manager.Run(Tween.Float(0, 1, 1, v => value = v).OnComplete(() => completed = true));
        manager.Update(0.5f);
        manager.Kill(tween);
        manager.Update(5f);
        Assert.Equal(0.5f, value, 1e-5f);
        Assert.False(completed);
        Assert.Equal(0, manager.Count);
    }

    [Fact]
    public void Callbacks_may_start_and_kill_tweens()
    {
        var manager = new TweenManager();
        var second = 0f;
        ITween? victim = null;
        manager.Run(Tween.Float(0, 1, 1, _ => { }).OnComplete(() =>
        {
            manager.Run(Tween.Float(0, 1, 1, v => second = v));
            manager.Kill(victim!);
        }));
        var neverReached = 0f;
        victim = manager.Run(Tween.Float(0, 1, 5, v => neverReached = v));

        manager.Update(1f);
        Assert.Equal(1, manager.Count); // The follow-up tween, not yet advanced.
        manager.Update(0.5f);
        Assert.Equal(0.5f, second, 1e-5f);
        Assert.Equal(0f, neverReached); // Killed before its turn in the same update.
    }

    [Fact]
    public void Node_tweens_start_from_the_value_at_the_time_they_begin()
    {
        var node = new Node("n");
        node.Transform.Position = new Vector3(1, 0, 0);
        var manager = new TweenManager();
        manager.Run(node.TweenPosition(new Vector3(11, 0, 0), 2));
        node.Transform.Position = new Vector3(3, 0, 0); // Moved before the first tick.
        manager.Update(1f);
        Assert.Equal(new Vector3(7, 0, 0), node.Transform.Position); // Halfway from 3 to 11.

        manager.Run(node.TweenScale(new Vector3(3, 3, 3), 1));
        manager.Run(node.TweenRotation(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI), 1));
        manager.Update(1f);
        Assert.Equal(new Vector3(3, 3, 3), node.Transform.Scale);
        Assert.Equal(new Vector3(11, 0, 0), node.Transform.Position);
        Assert.True(MathF.Abs(Quaternion.Dot(node.Transform.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI))) > 0.9999f);
    }
}
