using System.Numerics;

namespace Vultured;

/// <summary>Turns a camera without roll so that a direction falls on a chosen point of the screen.</summary>
internal static class CameraAim
{
    /// <summary>
    /// Where <paramref name="direction"/> falls on the screen, from 0,0 at the top-left to 1,1, for a camera turned by
    /// <paramref name="yaw"/> and <paramref name="pitch"/>. A direction behind the camera falls far outside, on the side to turn to.
    /// </summary>
    /// <param name="half">Half the width and height of the picture: one metre away, or at any distance when <paramref name="parallel"/>.</param>
    /// <param name="parallel">For an orthographic camera.</param>
    public static Vector2 OnScreen(Vector3 direction, float yaw, float pitch, Vector2 half, bool parallel)
    {
        var view = Vector3.Transform(direction, Quaternion.Inverse(Camera.Orientation(yaw, pitch)));
        if (parallel && view.Z < 0) return new(0.5f + 0.5f * view.X / half.X, 0.5f - 0.5f * view.Y / half.Y);
        if (-view.Z > 1e-3f * direction.Length()) return new(0.5f + 0.5f * view.X / (-view.Z * half.X), 0.5f - 0.5f * view.Y / (-view.Z * half.Y));
        return new(view.X < 0 ? -1e6f : 1e6f, 0.5f - 0.5f * view.Y / (direction.Length() * half.Y));
    }

    /// <summary>The yaw and pitch that put <paramref name="direction"/> on <paramref name="screen"/>.</summary>
    public static (float Yaw, float Pitch) At(Vector3 direction, Vector2 screen, Vector2 half, bool parallel)
    {
        // The direction through that screen point in the camera's own axes: right, up and forward.
        var (x, y) = ((screen.X - 0.5f) * 2 * half.X, (0.5f - screen.Y) * 2 * half.Y);
        var through = Vector3.Normalize(new Vector3(x, y, parallel ? MathF.Sqrt(MathF.Max(direction.LengthSquared() - x * x - y * y, 1e-6f)) : 1));
        direction = Vector3.Normalize(direction);
        var (up, forward) = (through.Y, through.Z);
        var pitch = MathF.Asin(Math.Clamp(direction.Y / MathF.Sqrt(up * up + forward * forward), -1, 1)) - MathF.Atan2(up, forward);
        pitch = Math.Clamp(pitch, -VirtualCameraSettings.MaxPitch, VirtualCameraSettings.MaxPitch);
        var ahead = forward * MathF.Cos(pitch) - up * MathF.Sin(pitch);
        return (YawOf(direction) - MathF.Atan2(through.X, ahead), pitch);
    }

    public static float YawOf(Vector3 forward) => MathF.Atan2(forward.X, -forward.Z);

    /// <summary>The angle from <paramref name="from"/> to <paramref name="to"/> the short way round.</summary>
    public static float Turn(float from, float to)
    {
        var turn = to - from;
        return turn - MathF.Tau * MathF.Round(turn / MathF.Tau);
    }

    /// <summary>The share of a distance made up in <paramref name="seconds"/> when 99% of it takes <paramref name="damping"/> seconds.</summary>
    public static float Share(float damping, float seconds) => damping <= 0 ? 1 : 1 - MathF.Exp(-4.6051702f * seconds / damping);
}
