using System.Numerics;
using Vultured;

namespace Scripts;

/// <summary>Turns its node. Select a node that has this script to change the speed in the inspector, also during Play.</summary>
public sealed class Rotate : Behaviour
{
    [Range(-360, 360), Tooltip("Degrees per second.")]
    public float Speed = 60;

    public override void Update(Time time)
    {
        var step = Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(Speed) * time.Delta);
        Node.Transform.Rotation = Quaternion.Normalize(Node.Transform.Rotation * step);
    }
}
