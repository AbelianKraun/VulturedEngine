namespace Vultured.Ecs;

/// <summary>
/// Handle to an entity. The generation changes whenever the slot is reused, so a handle kept
/// past <see cref="World.Destroy"/> is detectable with <see cref="World.IsAlive"/>.
/// </summary>
public readonly record struct Entity(int Index, int Generation)
{
    /// <summary>The default handle; generations start at 1, so it never names a live entity.</summary>
    public static Entity Null => default;

    public bool IsNull => Generation == 0;

    public override string ToString() => IsNull ? "Entity(null)" : $"Entity({Index}v{Generation})";
}
