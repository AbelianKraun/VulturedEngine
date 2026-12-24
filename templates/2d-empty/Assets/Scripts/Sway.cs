using System.Numerics;
using Vultured;

namespace Scripts;

/// <summary>Turns its node to and fro. Attach it to any node, or replace it with a script of your own.</summary>
public sealed class Sway : Behaviour
{
    [Range(0, 90), Tooltip("Degrees to each side.")]
    public float Angle = 12;
    [Range(0.1, 5), Tooltip("Swings per second.")]
    public float Speed = 0.5f;

    public override void Update(Time time)
    {
        var angle = float.DegreesToRadians(Angle) * MathF.Sin((float)time.Total * Speed * MathF.Tau);
        Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);
    }
}
