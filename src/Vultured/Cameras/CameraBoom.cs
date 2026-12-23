using System.Numerics;

namespace Vultured;

/// <summary>
/// The free length from a pivot along a unit direction for a sphere, at most the distance asked for.
/// <paramref name="target"/> and what is under it do not count.
/// </summary>
internal delegate float CameraClearance(Vector3 origin, Vector3 direction, float distance, float radius, uint layers, Node? target);

/// <summary>The arm that holds a third-person camera: it shortens at once when something is in the way and grows back smoothly.</summary>
internal struct CameraBoom
{
    private const float Padding = 0.02f;
    private float _length;
    private bool _held;

    public void Reset() => _held = false;

    /// <param name="offset">From the pivot to where the camera wants to be.</param>
    /// <param name="grow">The share of the way back to full length made up this frame.</param>
    /// <param name="clear">The free length along a unit direction, or null when nothing can be in the way.</param>
    /// <returns>Where the camera goes, from the pivot.</returns>
    public Vector3 Reach(Vector3 offset, float grow, Func<Vector3, float, float>? clear)
    {
        var desired = offset.Length();
        if (desired < 1e-5f)
        {
            _length = 0;
            _held = true;
            return Vector3.Zero;
        }
        var direction = offset / desired;
        var free = clear?.Invoke(direction, desired) ?? desired;
        if (free < desired) free = MathF.Max(0, free - Padding);
        _length = !_held || free <= _length ? free : float.Lerp(_length, free, grow);
        _held = true;
        return direction * _length;
    }
}
