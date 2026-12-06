using System.Numerics;
using Vultured;
using Vultured.Ecs;

namespace Vultured.Tests;

public class EcsTests
{
    private record struct Position(float X, float Y);
    private record struct Velocity(float X, float Y);
    private sealed class Tag { public string Name = ""; }

    private static List<Entity> Collect<T1, T2>(World w)
    {
        var list = new List<Entity>();
        foreach (var e in w.Query<T1, T2>()) list.Add(e);
        return list;
    }

    [Fact]
    public void DestroyedSlotIsReusedWithNewGeneration()
    {
        var w = new World();
        var a = w.Create();
        w.Destroy(a);
        var b = w.Create();
        Assert.Equal(a.Index, b.Index);
        Assert.NotEqual(a.Generation, b.Generation);
        Assert.False(w.IsAlive(a));
        Assert.True(w.IsAlive(b));
        Assert.Equal(1, w.EntityCount);
    }

    [Fact]
    public void StaleAndNullHandlesAreDetected()
    {
        var w = new World();
        var a = w.Create();
        w.Add(a, new Position(1, 2));
        w.Destroy(a);
        w.Create();
        Assert.False(w.IsAlive(a));
        Assert.False(w.IsAlive(Entity.Null));
        Assert.False(w.Has<Position>(a));
        Assert.Throws<InvalidOperationException>(() => w.Get<Position>(a));
        Assert.Throws<InvalidOperationException>(() => w.Destroy(a));
        Assert.Throws<InvalidOperationException>(() => w.Add(a, new Velocity()));
    }

    [Fact]
    public void ReusedEntityDoesNotInheritOldComponents()
    {
        var w = new World();
        var a = w.Create();
        w.Add(a, new Position(1, 2));
        w.Destroy(a);
        var b = w.Create();
        Assert.False(w.Has<Position>(b));
    }

    [Fact]
    public void GetReturnsWritableReferenceAndSupportsClassComponents()
    {
        var w = new World();
        var e = w.Create();
        w.Add(e, new Position(1, 2));
        w.Add(e, new Tag { Name = "x" });
        w.Get<Position>(e).X = 9;
        Assert.Equal(new Position(9, 2), w.Get<Position>(e));
        Assert.Equal("x", w.Get<Tag>(e).Name);
        Assert.Throws<KeyNotFoundException>(() => w.Get<Velocity>(e));
    }

    [Fact]
    public void QueriesSeeExactlyMatchingEntitiesAfterAddsAndRemoves()
    {
        var w = new World();
        var both1 = w.Create();
        var onlyPos = w.Create();
        var both2 = w.Create();
        var onlyVel = w.Create();
        w.Add(both1, new Position()); w.Add(both1, new Velocity());
        w.Add(onlyPos, new Position());
        w.Add(both2, new Position()); w.Add(both2, new Velocity());
        w.Add(onlyVel, new Velocity());

        Assert.Equal([both1, both2], Collect<Position, Velocity>(w).OrderBy(e => e.Index));

        w.Remove<Velocity>(both1);
        w.Add(onlyPos, new Velocity());
        w.Destroy(both2);
        Assert.Equal([onlyPos], Collect<Position, Velocity>(w));
        Assert.Equal([onlyPos], Collect<Velocity, Position>(w));
    }

    [Fact]
    public void QueryOverUnregisteredComponentIsEmpty()
    {
        var w = new World();
        w.Add(w.Create(), new Position());
        Assert.Empty(Collect<Position, Tag>(w));
    }

    [Fact]
    public void ThreeComponentQueryFiltersOnAll()
    {
        var w = new World();
        var full = w.Create();
        var partial = w.Create();
        w.Add(full, new Position()); w.Add(full, new Velocity()); w.Add(full, new Tag());
        w.Add(partial, new Position()); w.Add(partial, new Velocity());
        var found = new List<Entity>();
        foreach (var e in w.Query<Position, Velocity, Tag>()) found.Add(e);
        Assert.Equal([full], found);
    }

    [Fact]
    public void StructuralChangeDuringIterationThrows()
    {
        var w = new World();
        var e = w.Create();
        w.Add(e, new Position());
        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var x in w.Query<Position>()) w.Destroy(x);
        });
        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var x in w.Query<Position>()) w.Add(x, new Velocity());
        });
        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var x in w.Query<Position>()) w.Remove<Position>(x);
        });

        // The lock was released even though the loops threw, and in-place writes were always allowed.
        foreach (var x in w.Query<Position>()) w.Get<Position>(x).X = 5;
        w.Destroy(e);
    }

    [Fact]
    public void CommandBufferDefersChangesUntilPlayback()
    {
        var w = new World();
        var keep = w.Create();
        var doomed = w.Create();
        w.Add(keep, new Position());
        w.Add(doomed, new Position());

        var cmd = new CommandBuffer();
        foreach (var e in w.Query<Position>())
        {
            if (e == doomed) cmd.Destroy(e); else cmd.Add(e, new Velocity(1, 1));
        }

        Assert.True(w.IsAlive(doomed));
        cmd.Playback(w);
        Assert.False(w.IsAlive(doomed));
        Assert.True(w.Has<Velocity>(keep));
        Assert.Equal(0, cmd.Count);
    }

    [Fact]
    public void CommandBufferSkipsEntitiesDestroyedEarlier()
    {
        var w = new World();
        var e = w.Create();
        var cmd = new CommandBuffer();
        cmd.Destroy(e);
        cmd.Add(e, new Position());
        cmd.Playback(w);
        Assert.False(w.IsAlive(e));
    }

    [Fact]
    public void SystemsRunInRegistrationOrder()
    {
        var order = new List<int>();
        var runner = new SystemRunner().Add(new Recorder(order, 1)).Add(new Recorder(order, 2)).Add(new Recorder(order, 3));
        runner.Update(new World(), 0.1f);
        Assert.Equal([1, 2, 3], order);
    }

    [Fact]
    public void SceneNodeLinkDrivesNodeAndDestroyDetachesIt()
    {
        var w = new World();
        var scene = new Scene();
        var node = new Node("n");
        var e = w.CreateWithNode(node, scene.Root);
        w.Add(e, new Position(1, 2));

        foreach (var x in w.Query<Position, SceneNode>())
            w.Get<SceneNode>(x).Node.Transform.Position = new Vector3(w.Get<Position>(x).X, w.Get<Position>(x).Y, 0);
        Assert.Equal(new Vector3(1, 2, 0), node.WorldMatrix.Translation);

        w.DestroyWithNode(e);
        Assert.Null(node.Parent);
        Assert.DoesNotContain(node, scene.Root.Children);
    }

    private sealed class Recorder(List<int> log, int id) : ISystem
    {
        public void Update(World world, float deltaSeconds) => log.Add(id);
    }
}
