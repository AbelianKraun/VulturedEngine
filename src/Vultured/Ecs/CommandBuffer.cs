namespace Vultured.Ecs;

/// <summary>Structural changes recorded during iteration and applied afterwards with <see cref="Playback"/>.</summary>
public sealed class CommandBuffer
{
    private readonly List<Action<World>> _commands = [];

    public int Count => _commands.Count;

    public void Destroy(Entity entity) => _commands.Add(w => { if (w.IsAlive(entity)) w.Destroy(entity); });

    public void Add<T>(Entity entity, T component) => _commands.Add(w => { if (w.IsAlive(entity)) w.Add(entity, component); });

    public void Remove<T>(Entity entity) => _commands.Add(w => { if (w.IsAlive(entity)) w.Remove<T>(entity); });

    /// <summary>Applies the commands in recording order, skipping entities destroyed meanwhile, then clears the buffer.</summary>
    public void Playback(World world)
    {
        foreach (var command in _commands) command(world);
        _commands.Clear();
    }
}
