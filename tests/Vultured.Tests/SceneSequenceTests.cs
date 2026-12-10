using System.Numerics;

namespace Vultured.Tests;

public sealed class SceneSequenceTests
{
    private sealed class Director : Behaviour
    {
        public override void Start()
        {
            var a = TransformKey.Capture(Node, 0);
            var b = a with { Seconds = 2, Position = new Vector3(8, 2, 0) };
            Scene.Timeline = new([new(Node.Id, [a, b])], AutoPlay: false);
            Scene.Timeline.Seek(Scene, 0.5f);
            Scene.StreamingZones = [new("Meadow", Vector3.Zero, 30, 45)];
        }
    }

    [Fact]
    public void Behaviour_scrubs_a_timeline_and_its_tracks_and_zones_survive_save()
    {
        var scene = new Scene();
        var target = scene.Root.Add(new Node("Camera rig"));
        using var scripts = new ScriptSession(scene, null!, null!, null);
        scripts.Add(target, new Director());
        Assert.Equal(new Vector3(2, 0.5f, 0), target.Transform.Position);
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal("Meadow", Assert.Single(loaded.StreamingZones).Scene);
        Assert.NotNull(loaded.Timeline);
        loaded.Timeline.Seek(loaded, 2);
        Assert.Equal(new Vector3(8, 2, 0), loaded.Root.Children.Single().Transform.Position);
    }

    [Fact]
    public void Streaming_loads_inside_inner_radius_and_unloads_after_leaving_outer_radius()
    {
        using var loader = new SceneLoading(["Meadow"], _ => new Scene(), (_, _, _) => { }, _ => { });
        var streaming = new ZoneStreaming();
        StreamingZone[] zones = [new("Meadow", Vector3.Zero, 30, 45)];
        streaming.Update(loader, zones, Vector3.Zero);
        Assert.True(SpinWait.SpinUntil(() => { loader.Update(); return loader.Loaded.Contains("Meadow"); }, TimeSpan.FromSeconds(30)));
        streaming.Update(loader, zones, new(40, 0, 0));
        Assert.False(loader.HasPending);
        streaming.Update(loader, zones, new(50, 0, 0));
        loader.Update();
        Assert.Empty(loader.Loaded);
    }
}
