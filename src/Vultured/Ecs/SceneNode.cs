namespace Vultured.Ecs;

/// <summary>Links an entity to the scene <see cref="Vultured.Node"/> that renders it.</summary>
public readonly record struct SceneNode(Node Node);

public static class SceneNodeExtensions
{
    /// <summary>Creates an entity for <paramref name="node"/>, adding the node under <paramref name="parent"/> when given.</summary>
    public static Entity CreateWithNode(this World world, Node node, Node? parent = null)
    {
        parent?.Add(node);
        var entity = world.Create();
        world.Add(entity, new SceneNode(node));
        return entity;
    }

    /// <summary>Destroys the entity and detaches its node from the scene.</summary>
    public static void DestroyWithNode(this World world, Entity entity)
    {
        if (world.TryGet<SceneNode>(entity, out var link)) link.Node.Parent?.Remove(link.Node);
        world.Destroy(entity);
    }
}
