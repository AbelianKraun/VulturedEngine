using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>Positions a perspective camera behind a world-space pivot. Angles are in radians.</summary>
public sealed class ThirdPersonCameraRig
{
    private const float CollisionPadding = 0.02f;
    private Vector3 _smoothedPivot;
    private float _boomLength;
    private bool _initialized;

    public float Yaw { get; set; }
    public float Pitch { get; set; }
    public float Distance { get; set; } = 4f;
    public float ShoulderOffset { get; set; } = 0.45f;
    public float CollisionRadius { get; set; } = 0.2f;

    /// <summary>Exponential follow rate in inverse seconds. Zero follows immediately.</summary>
    public float FollowRate { get; set; } = 16f;

    /// <summary>Exponential extension rate after an obstruction clears. Zero extends immediately.</summary>
    public float ReturnRate { get; set; } = 10f;

    /// <summary>Discards smoothing history, for example after teleporting the target.</summary>
    public void Reset() => _initialized = false;

    /// <summary>Updates the camera after movement. The optional ignored body can be the camera's target.</summary>
    public void Update(Camera camera, Vector3 pivot, float seconds, PhysicsWorld? world = null, PhysicsBody? ignoredBody = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        ArgumentOutOfRangeException.ThrowIfNegative(Distance);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(CollisionRadius);
        ArgumentOutOfRangeException.ThrowIfNegative(FollowRate);
        ArgumentOutOfRangeException.ThrowIfNegative(ReturnRate);

        camera.Yaw = Yaw;
        camera.Pitch = Pitch;
        _smoothedPivot = _initialized
            ? Vector3.Lerp(_smoothedPivot, pivot, Blend(FollowRate, seconds)) : pivot;

        var offset = _smoothedPivot - pivot - camera.Forward * Distance + camera.Right * ShoulderOffset;
        var desiredLength = offset.Length();
        if (desiredLength < 1e-5f)
        {
            camera.Position = pivot;
            _boomLength = 0;
        }
        else
        {
            var direction = offset / desiredLength;
            var clearLength = world?.CameraClearance(pivot, direction, desiredLength, CollisionRadius, ignoredBody)
                ?? desiredLength;
            if (clearLength < desiredLength) clearLength = MathF.Max(0, clearLength - CollisionPadding);

            // Retract on the current frame to avoid clipping, and smooth only the extension.
            _boomLength = !_initialized || clearLength <= _boomLength
                ? clearLength
                : float.Lerp(_boomLength, clearLength, Blend(ReturnRate, seconds));
            camera.Position = pivot + direction * _boomLength;
        }
        _initialized = true;
    }

    private static float Blend(float rate, float seconds) => rate == 0 ? 1f : 1f - MathF.Exp(-rate * seconds);
}
