namespace Vultured.Ecs;

public interface ISystem
{
    void Update(World world, float deltaSeconds);
}

/// <summary>Runs its systems in registration order.</summary>
public sealed class SystemRunner
{
    private readonly List<ISystem> _systems = [];

    public SystemRunner Add(ISystem system)
    {
        _systems.Add(system);
        return this;
    }

    public void Update(World world, float deltaSeconds)
    {
        foreach (var system in _systems) system.Update(world, deltaSeconds);
    }
}
