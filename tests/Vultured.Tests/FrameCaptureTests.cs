namespace Vultured.Tests;

public sealed class FrameCaptureTests
{
    private sealed class Probe : Behaviour
    {
        public FrameCapture History = null!;
        public override void Start() => History = App.Profiler.Capture(2);
        public override void Update(Time time) => History.Paused = !History.Paused;
        public override void Stop() => History.Dispose();
    }

    [Fact]
    public void The_statistics_print_the_particles_of_every_emitter()
    {
        var text = new RenderStats(5, 4, 3) { LiveParticles = 9, ParticlesPerEmitter = new[] { 2, 7 }, LightmappedObjects = 1 }.ToString();
        Assert.StartsWith("RenderStats { Submitted = 5, Drawn = 4, ShadowCasters = 3,", text);
        Assert.Contains("ParticlesPerEmitter = [2, 7], ", text);
        Assert.EndsWith("LightmappedObjects = 1 }", text);
        Assert.Contains("ParticlesPerEmitter = [], ", default(RenderStats).ToString());
    }

    [Fact]
    public void ScriptCanPauseResumeAndStopIndependentFrameRecordings()
    {
        var scene = new Scene();
        var app = new AppServices(null!, scene, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);
        using var session = new ScriptSession(scene, null!, app, null);
        var probe = session.Add(scene.Root, new Probe());
        using var second = app.Profiler.Capture(1);
        void Push(int number) => app.Profiler.Publish(new(number, 2, [new("Light", 0, 0.3f), new("Light", 1, 0.45f)]));
        Push(1);
        session.Update(new Time());
        Push(2);
        Assert.Equal(1, probe.History[0].Number);
        Assert.Equal(2, second[0].Number);
        session.Update(new Time());
        Push(3);
        Push(4);
        Assert.Equal(3, probe.History[0].Number);
        Assert.Equal(4, probe.History[1].Number);
        Assert.Equal(0.45f, probe.History[1].Events[1].DurationMs);
        session.Remove(probe);
        Assert.Equal(0, probe.History.Count);
        second.Paused = true;
        Assert.False(app.Profiler.Recording);
    }

    [Fact]
    public void TimingChartSkipsWarmupAndReturnsNewestSamplesInOrderAcrossWrap()
    {
        var series = new FrameTimings.Series("CPU", "Update");
        var data = new float[4];
        for (var i = 0; i < 60; i++) series.Add(i);
        Assert.Equal(0, series.CopyRecent(data));
        for (var i = 0; i < 16386; i++) series.Add(i);
        Assert.Equal(4, series.CopyRecent(data));
        Assert.Equal([16382f, 16383f, 16384f, 16385f], data);
    }
}
