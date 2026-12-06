namespace Vultured.Physics;

/// <summary>
/// Collision layers are numbers 0 to 31. A body sits on one layer (<see cref="PhysicsBody.Layer"/>, 0 by default) and a
/// query takes a mask with one bit per layer it accepts.
/// </summary>
public static class PhysicsLayers
{
    public const uint All = uint.MaxValue;
    public const int Count = 32;

    /// <summary>The mask bit of one layer.</summary>
    public static uint Bit(int layer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, Count);
        return 1u << layer;
    }

    /// <summary>A mask accepting exactly the listed layers.</summary>
    public static uint Mask(params ReadOnlySpan<int> layers)
    {
        var mask = 0u;
        foreach (var layer in layers) mask |= Bit(layer);
        return mask;
    }
}
