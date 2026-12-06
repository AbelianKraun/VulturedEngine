using System.Numerics;

namespace Vultured;

internal readonly record struct CloudView(Matrix4x4 ViewProjection, Vector3 Position, Vector3 Forward,
    float FieldOfView, Vector4 Shape, Vector2 Drift);

internal sealed class CloudHistory
{
    private CloudView? _previous;
    private uint _frame;

    public static uint HalfExtent(uint pixels) => pixels / 2 + pixels % 2;

    public void Reset() => _previous = null;

    public (CloudView Previous, bool Valid, int WriteIndex, uint JitterFrame) Advance(in CloudView current)
    {
        var previous = _previous ?? current;
        var valid = _previous.HasValue
            && Vector3.DistanceSquared(previous.Position, current.Position) < 200 * 200
            && Vector3.Dot(previous.Forward, current.Forward) > 0.866f
            && MathF.Abs(previous.FieldOfView - current.FieldOfView) < 0.1f
            && previous.Shape == current.Shape
            && Vector2.DistanceSquared(previous.Drift, current.Drift) < 200 * 200;
        _previous = current;
        var frame = _frame++;
        return (previous, valid, (int)(frame & 1), frame & 63);
    }
}
