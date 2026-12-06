using System.Numerics;

namespace Vultured.Tests;

public class WorldMatrixCacheTests
{
    private static Vector3 WorldOrigin(Node node) => Vector3.Transform(Vector3.Zero, node.WorldMatrix);

    [Fact]
    public void World_matrix_follows_a_parent_transform_change()
    {
        var parent = new Node();
        var child = parent.Add(new Node());
        child.Transform.Position = new Vector3(1, 0, 0);
        Assert.Equal(new Vector3(1, 0, 0), WorldOrigin(child), VectorComparer.Instance);

        parent.Transform.Position = new Vector3(0, 5, 0);

        Assert.Equal(new Vector3(1, 5, 0), WorldOrigin(child), VectorComparer.Instance);
    }

    [Fact]
    public void World_matrix_follows_a_grandparent_change_through_cached_levels()
    {
        var root = new Node();
        var leaf = root.Add(new Node()).Add(new Node());
        _ = leaf.WorldMatrix;

        root.Transform.Scale = new Vector3(3);
        leaf.Transform.Position = new Vector3(1, 0, 0);

        Assert.Equal(new Vector3(3, 0, 0), WorldOrigin(leaf), VectorComparer.Instance);
    }

    [Fact]
    public void World_matrix_follows_re_parenting_and_detaching()
    {
        var a = new Node();
        var b = new Node();
        a.Transform.Position = new Vector3(10, 0, 0);
        b.Transform.Position = new Vector3(0, 20, 0);
        var child = a.Add(new Node());
        Assert.Equal(new Vector3(10, 0, 0), WorldOrigin(child), VectorComparer.Instance);

        b.Add(child);
        Assert.Equal(new Vector3(0, 20, 0), WorldOrigin(child), VectorComparer.Instance);

        b.Remove(child);
        Assert.Equal(Vector3.Zero, WorldOrigin(child), VectorComparer.Instance);
    }

    [Fact]
    public void Changing_a_property_twice_uses_the_latest_value()
    {
        var node = new Node();
        node.Transform.Position = new Vector3(1, 0, 0);
        _ = node.WorldMatrix;

        node.Transform.Position = new Vector3(2, 0, 0);
        node.Transform.Position = new Vector3(3, 0, 0);

        Assert.Equal(new Vector3(3, 0, 0), WorldOrigin(node), VectorComparer.Instance);
    }

    [Fact]
    public void Unchanged_nodes_do_not_recompute_their_world_matrix()
    {
        var parent = new Node();
        var child = parent.Add(new Node());
        _ = child.WorldMatrix;
        var parentCount = parent.WorldRecomputeCount;
        var childCount = child.WorldRecomputeCount;

        for (var i = 0; i < 10; i++) _ = child.WorldMatrix;

        Assert.Equal(parentCount, parent.WorldRecomputeCount);
        Assert.Equal(childCount, child.WorldRecomputeCount);
    }

    [Fact]
    public void Changing_a_leaf_does_not_recompute_its_parent_or_siblings()
    {
        var parent = new Node();
        var changed = parent.Add(new Node());
        var sibling = parent.Add(new Node());
        _ = changed.WorldMatrix;
        _ = sibling.WorldMatrix;
        var parentCount = parent.WorldRecomputeCount;
        var siblingCount = sibling.WorldRecomputeCount;
        var changedCount = changed.WorldRecomputeCount;

        changed.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1);
        _ = changed.WorldMatrix;
        _ = sibling.WorldMatrix;

        Assert.Equal(changedCount + 1, changed.WorldRecomputeCount);
        Assert.Equal(parentCount, parent.WorldRecomputeCount);
        Assert.Equal(siblingCount, sibling.WorldRecomputeCount);
    }
}
