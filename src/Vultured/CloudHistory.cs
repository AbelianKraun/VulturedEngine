using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

internal readonly record struct CloudView(Matrix4x4 ViewProjection, Vector3 Position, Vector3 Forward,
    float FieldOfView, Vector4 Shape, Vector2 Drift, bool Cumulus = false);

/// <summary>What the temporal cloud pass reprojects with (the push constants of cloud_history.glsl).</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CloudConstants(Matrix4x4 PreviousViewProjection, Vector4 PreviousCamera, Vector4 WindDeltaAndJitter);

internal sealed class CloudHistory
{
    private CloudView? _previous;
    private uint _frame;

    public static uint HalfExtent(uint pixels) => pixels / 2 + pixels % 2;

    /// <summary>The cloud layer is drawn when it has coverage, density and thickness.</summary>
    public static bool Visible(Vector4 shape) => shape.X > 0 && shape.Y > 0 && shape.W > 0;

    /// <summary>How far the noise has drifted: the weather's integrated wind, or the scene wind times the seconds.</summary>
    public static Vector2 Drift(Vector4 wind, Vector4 weatherDrift) =>
        weatherDrift.Z > 0 ? new Vector2(weatherDrift.X, weatherDrift.Y) : new Vector2(wind.X, wind.Y) * wind.Z;

    public void Reset() => _previous = null;

    /// <summary>Starts over for another scene, with the first of the jittered samples as well.</summary>
    public void Restart() => (_previous, _frame) = (null, 0);

    public (CloudView Previous, bool Valid, int WriteIndex, uint JitterFrame) Advance(in CloudView current)
    {
        var previous = _previous ?? current;
        var valid = _previous.HasValue
            && Vector3.DistanceSquared(previous.Position, current.Position) < 200 * 200
            && Vector3.Dot(previous.Forward, current.Forward) > 0.866f
            && MathF.Abs(previous.FieldOfView - current.FieldOfView) < 0.1f
            && previous.Shape == current.Shape
            && previous.Cumulus == current.Cumulus
            && Vector2.DistanceSquared(previous.Drift, current.Drift) < 200 * 200;
        _previous = current;
        var frame = _frame++;
        return (previous, valid, (int)(frame & 1), frame & 63);
    }

    /// <summary>
    /// Advances the history by one rendered view and returns the temporal pass's constants and which of the two
    /// accumulation targets this frame writes; the other holds the history it reads.
    /// </summary>
    public (CloudConstants Constants, int WriteIndex) Prepare(Matrix4x4 viewProjection, Camera camera, Vector4 shape,
        Vector4 wind, Vector4 weatherDrift)
    {
        var drift = Drift(wind, weatherDrift);
        var current = new CloudView(viewProjection, camera.Position, camera.Forward, camera.FieldOfView, shape, drift, wind.W > 0);
        var (previous, valid, writeIndex, jitterFrame) = Advance(in current);
        var delta = previous.Drift - drift;
        return (new CloudConstants(previous.ViewProjection, new Vector4(previous.Position, valid ? 1 : 0),
            new Vector4(delta.X, 0, delta.Y, jitterFrame)), writeIndex);
    }
}
