using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Timers, waits, fixed and late update and the time scale, driven the way a host drives a scene's scripts.</summary>
public sealed class ScriptLifecycleTests
{
    private const float Step = 1f / 60f;

    /// <summary>A scene's scripts with their clock. <see cref="Frame"/> runs one frame of 1/60 s.</summary>
    internal sealed class Game : IDisposable
    {
        public Scene Scene { get; } = new();
        public Time Time { get; } = new();
        public ScriptSession Session { get; }
        public AppServices App { get; }
        public PhysicsWorld? World { get; init; }

        public Game()
        {
            App = new AppServices(null!, Scene, null!, () => World!, _ => null, _ => null, _ => null, _ => null, _ => null,
                _ => { }, key => key, () => Session!, null!, _ => null) { Time = Time };
            Session = ScriptSession.FromCompiled(Scene, null!, App, _ => throw new NotSupportedException());
        }

        public T Add<T>(T script, Node? node = null) where T : Behaviour => Session.Add(node ?? Scene.Root, script);

        public void Frame(int count = 1, float seconds = Step)
        {
            for (var frame = 0; frame < count; frame++)
            {
                Time.Advance(seconds);
                Session.Update(Time);
                Session.LateUpdate(Time);
                Time.CountFrame();
            }
        }

        public void Dispose() => Session.Dispose();
    }

    private sealed class Script(Action<Behaviour> start) : Behaviour
    {
        public List<string> Log { get; } = [];
        public Action<Time>? OnUpdate { get; set; }
        public override void Start() => start(this);
        public override void Update(Time time) => OnUpdate?.Invoke(time);
        public override void Stop() => Log.Add("stop");
    }

    /// <summary>The example of a sequence: it lights three lamps a second apart and tidies up when it is cut short.</summary>
    private sealed class Countdown : Behaviour
    {
        public List<int> Lit { get; } = [];
        public bool Tidied { get; private set; }

        public override async void Start()
        {
            try
            {
                for (var lamp = 0; lamp < 3; lamp++)
                {
                    await App.Delay(1);
                    Lit.Add(lamp);
                }
            }
            finally { Tidied = true; }
        }
    }

    [Fact]
    public void A_delay_resumes_on_the_frame_its_time_is_up()
    {
        using var game = new Game();
        var countdown = game.Add(new Countdown());

        game.Frame(59);
        Assert.Empty(countdown.Lit);
        game.Frame();
        Assert.Equal([0], countdown.Lit);
        game.Frame(60);
        Assert.Equal([0, 1], countdown.Lit);
        Assert.False(countdown.Tidied);
        game.Frame(60);
        Assert.Equal([0, 1, 2], countdown.Lit);
        Assert.True(countdown.Tidied);
    }

    [Fact]
    public void Stopping_the_behaviour_cancels_its_waits_and_timers_and_leaves_the_others()
    {
        using var game = new Game();
        var countdown = game.Add(new Countdown());
        var (mine, others) = (0, 0);
        var owner = game.Add(new Script(script => script.App.Every(0.5, () => mine++)));
        game.Add(new Script(script => script.App.Every(0.5, () => others++)));
        game.Frame(60);

        game.App.RemoveBehaviour(countdown);
        game.App.RemoveBehaviour(owner);
        Assert.True(countdown.Tidied);
        game.Frame(120);

        Assert.Equal([0], countdown.Lit);
        Assert.Equal((2, 6), (mine, others));
    }

    [Fact]
    public void NextFrame_resumes_once_per_frame_before_Update()
    {
        using var game = new Game();
        var log = new List<string>();
        game.Add(new Script(async script =>
        {
            ((Script)script).OnUpdate = _ => log.Add("update");
            for (var i = 0; i < 2; i++)
            {
                await script.App.NextFrame();
                log.Add("resumed");
            }
        }));
        Assert.Empty(log);
        game.Frame(3);
        Assert.Equal(["resumed", "update", "resumed", "update", "update"], log);
    }

    [Fact]
    public async Task NextFrame_after_work_from_outside_the_loop_lets_one_Update_pass()
    {
        using var game = new Game();
        var loaded = new TaskCompletionSource();
        var log = new List<string>();
        game.Add(new Script(async script =>
        {
            ((Script)script).OnUpdate = _ => log.Add("update");
            await loaded.Task;
            log.Add("loaded");
            await script.App.NextFrame();
            log.Add("resumed");
        }));
        await Task.Run(loaded.SetResult);

        game.Frame(2);

        Assert.Equal(["loaded", "update", "resumed", "update"], log);
    }

    [Fact]
    public void A_loop_that_catches_everything_ends_with_its_behaviour()
    {
        using var game = new Game();
        var caught = 0;
        var poll = game.Add(new Script(async script =>
        {
            // The bound keeps a regression from hanging the tests; scripts write while (true).
            while (caught < 1000)
            {
                try { await script.App.Delay(1); }
                catch (Exception) { caught++; }
            }
        }));

        game.App.RemoveBehaviour(poll);
        game.Frame(3);

        Assert.Equal(1, caught);
    }

    [Fact]
    public void Until_resumes_on_the_first_frame_the_condition_holds()
    {
        using var game = new Game();
        var (open, passed) = (false, false);
        game.Add(new Script(async script =>
        {
            await script.App.Until(() => open);
            passed = true;
        }));
        game.Frame(10);
        Assert.False(passed);
        open = true;
        game.Frame();
        Assert.True(passed);
    }

    [Fact]
    public void Timers_due_in_one_frame_run_in_order_of_time_and_a_long_frame_makes_every_call()
    {
        using var game = new Game();
        var log = new List<string>();
        GameTimer? repeating = null, single = null;
        game.Add(new Script(script =>
        {
            single = script.App.After(0.09, () => log.Add("late"));
            script.App.After(0.01, () => log.Add("early"));
            repeating = script.App.Every(0.02, () =>
            {
                log.Add("tick");
                if (log.Count(entry => entry == "tick") == 3) repeating!.Cancel();
            });
        }));
        Assert.True(single!.Active);
        game.Frame(1, 0.1f);
        Assert.Equal(["early", "tick", "tick", "tick", "late"], log);
        Assert.False(single.Active);
        Assert.False(repeating!.Active);
        game.Frame(10);
        Assert.Equal(5, log.Count);
    }

    [Fact]
    public void A_timer_that_plans_another_for_now_waits_for_the_next_frame()
    {
        using var game = new Game();
        var calls = 0;
        game.Add(new Script(script =>
        {
            void Again()
            {
                calls++;
                script.App.After(0, Again);
            }
            script.App.After(0, Again);
        }));
        game.Frame(4);
        Assert.Equal(4, calls);
    }

    [Fact]
    public void A_timer_made_outside_a_script_lives_as_long_as_the_scene()
    {
        var game = new Game();
        var calls = 0;
        var timer = game.App.Every(0.1, () => calls++);
        game.Frame(60);
        Assert.Equal(10, calls);
        game.Dispose();
        Assert.True(calls == 10 && !timer.Active);
    }

    [Fact]
    public async Task Work_from_another_thread_resumes_on_the_game_loop_and_never_after_Stop()
    {
        using var game = new Game();
        var (loaded, abandoned) = (new TaskCompletionSource<int>(), new TaskCompletionSource<int>());
        var (loop, resumedOn, resumed) = (new object(), (object?)null, false);
        object? running = null;
        game.Add(new Script(async script =>
        {
            await loaded.Task;
            resumedOn = running;
        }));
        var stopped = game.Add(new Script(async script =>
        {
            await abandoned.Task;
            resumed = true;
        }));

        await Task.Run(() => loaded.SetResult(1));
        Assert.Null(resumedOn);
        running = loop;
        game.Frame();
        Assert.Same(loop, resumedOn);

        game.App.RemoveBehaviour(stopped);
        await Task.Run(() => abandoned.SetResult(1));
        game.Frame(2);
        Assert.False(resumed);
    }

    [Fact]
    public void An_exception_in_an_async_method_reaches_the_host_like_one_from_Update()
    {
        using var game = new Game();
        game.Add(new Script(async script =>
        {
            await script.App.NextFrame();
            throw new InvalidDataException("broken");
        }));
        var error = Assert.Throws<InvalidDataException>(() => game.Frame(2));
        Assert.Equal("broken", error.Message);
        game.Frame();
    }

    /// <summary>The example of a pause menu: the script stops game time and a real-time timer starts it again.</summary>
    private sealed class Pause : Behaviour
    {
        public (int Game, int Real) Ticks;
        public float Moved;

        public override void Start()
        {
            App.Every(0.25, () => Ticks.Game++);
            App.Every(0.25, () => Ticks.Real++, unscaled: true);
            App.After(1, () => App.Time.Scale = 0);
            App.After(2, () => App.Time.Scale = 0.5f, unscaled: true);
        }

        public override void Update(Time time) => Moved += time.Delta;
    }

    [Fact]
    public void Scale_zero_stops_game_time_but_not_unscaled_timers_and_a_half_runs_at_half_speed()
    {
        using var game = new Game();
        var pause = game.Add(new Pause());
        // The scale a timer sets applies from the next frame.
        game.Frame(60);
        Assert.Equal((4, 4), pause.Ticks);
        var total = game.Time.Total;
        game.Frame(59);
        Assert.Equal((4, 7), pause.Ticks);
        Assert.Equal((0f, Step, total), (game.Time.Delta, game.Time.UnscaledDelta, game.Time.Total));
        Assert.Equal(1, pause.Moved, 3);

        game.Frame(61);
        Assert.Equal((6, 12), pause.Ticks);
        Assert.Equal(1.5, game.Time.Total, 3);
        Assert.Equal(3, game.Time.UnscaledTotal, 3);
        Assert.Throws<ArgumentOutOfRangeException>(() => game.Time.Scale = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => game.Time.Scale = float.NaN);
    }

    [Fact]
    public void Reproducible_runs_keep_their_exact_clock_until_the_scale_changes()
    {
        var time = new Time { FixedStep = Step };
        for (var frame = 0; frame < 100; frame++)
        {
            time.Advance(0.5);
            Assert.Equal(frame * (double)Step, time.Total);
            time.CountFrame();
        }
        var before = time.Total;
        time.Scale = 0;
        time.Advance(0.5);
        Assert.Equal((before, 100 * (double)Step), (time.Total, time.UnscaledTotal));
    }

    private sealed class Phases : Behaviour
    {
        public List<string> Log { get; } = [];
        public Time? Fixed { get; private set; }
        public override void Update(Time time) => Log.Add("update");
        public override void FixedUpdate(Time time)
        {
            Log.Add("fixed");
            Fixed = time;
        }
        public override void LateUpdate(Time time) => Log.Add("late");
    }

    [Fact]
    public void LateUpdate_runs_after_every_Update_and_FixedUpdate_gets_the_step()
    {
        using var game = new Game();
        var (first, second) = (game.Add(new Phases()), game.Add(new Phases()));
        var order = new List<string>();
        game.Add(new Script(_ => { })).OnUpdate = _ => order.AddRange(first.Log.Concat(second.Log));
        game.Frame();
        Assert.Equal(["update", "update"], order);
        Assert.Equal(["update", "late"], first.Log);

        game.Session.FixedUpdate(0.02f);
        game.Session.FixedUpdate(0.02f);
        Assert.Equal((0.02f, 0.04, 2L), (first.Fixed!.Delta, Math.Round(first.Fixed.Total, 6), first.Fixed.FrameCount));
        // The step's clock is not the game's, but setting its scale still slows the game.
        first.Fixed.Scale = 0.5f;
        Assert.Equal(0.5f, game.Time.Scale);
    }

    [Fact]
    public void A_script_can_remove_itself_from_any_phase()
    {
        using var game = new Game();
        var phases = game.Add(new Phases());
        var once = game.Add(new Script(script => script.App.After(0, () => script.App.RemoveBehaviour(script))));
        game.Frame(2);
        Assert.Equal(["stop"], once.Log);
        Assert.Equal(["update", "late", "update", "late"], phases.Log);
    }
}
